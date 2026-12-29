using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Automation;

// occt-cli: run an OCCT stability schedule unattended.
//
//   occt-cli.exe cli --config <OCCT.config.json> [--test <type>] [--duration <span>|infinite]
//                      [--timeout <minutes>] [--keep-open]
//                      [--screenshot <png>] [--report-dir <dir>] [--log <file>]
//
// The GUI process is the test engine, so a run means: launch a dedicated profile
// folder (own config, never the interactive one), press START through UI Automation
// (no focus stealing, no synthetic mouse input), watch the run status, then close
// and report an exit code. OCCT is used exactly as installed: nothing is patched,
// attached to or modified, so the edition's own limits stay in place (the
// "Enjoying OCCT?" window before each test, the 1 hour duration cap, locked
// certificates). The free edition's own Start button is pressed for you once its
// countdown has enabled it - the same button you would click.
//
// Exit codes: 0 completed without errors | 1 completed with errors / failed run
//             2 usage or launch failure | 3 timed out | 4 stopped by user
//             5 the GUI exited during the run
//
// Internal options used by the MCP server and the self-elevation relay:
//   --state <file>    write a JSON progress file every second (see WriteState)
//   --no-elevate      do not re-launch elevated (already elevated / opt-out)
// A run started with --state stops with exit code 4 when <state>.stop appears.

internal static class Cli
{
    const int Ok = 0, Errors = 1, Failed = 2, Timeout = 3, Stopped = 4, GuiDied = 5;
    const string WindowTitle = "OCCT - Stability Testing since 2003";
    static readonly string[] ReportExtensions = { ".html", ".htm", ".png", ".jpg", ".jpeg", ".pdf", ".json", ".txt", ".csv", ".xml", ".zip", ".log" };

    sealed class Options
    {
        public string? Config, Duration, Screenshot, ReportDir, Test, Diag;
        public double? TimeoutMinutes;
        public bool KeepOpen, Help;
        public string Log = Path.Combine(AppContext.BaseDirectory, Brand.LogFile);
        public string? StateFile;
        public bool NoElevate;
    }

    [DllImport("user32.dll")] static extern IntPtr GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr h);
    [DllImport("kernel32.dll")] static extern void SetLastError(uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr reserved);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    static void Say(string s)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {s}";
        Console.WriteLine(line);
        Program.LogFile("cli: " + s);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryW(string name);

    // Hidden support option: writes what the launch environment looks like and whether the UI
    // Automation client's native shim loads here. Nothing else is started.
    static void Diagnose(string file)
    {
        var sb = new StringBuilder();
        void L(string s) { sb.AppendLine(s); Console.WriteLine(s); }
        try
        {
            L($"time {DateTime.Now:yyyy-MM-dd HH:mm:ss}  user {Environment.UserDomainName}/{Environment.UserName}  admin {IsAdmin()}");
            L($"exe {Environment.ProcessPath}  cwd {Environment.CurrentDirectory}");
            L($"TEMP {Environment.GetEnvironmentVariable("TEMP")}  TMP {Environment.GetEnvironmentVariable("TMP")}");
            L($"PATH {Environment.GetEnvironmentVariable("PATH")}");
            var netDir = Path.Combine(Path.GetTempPath(), ".net", Brand.Name);
            if (Directory.Exists(netDir))
                foreach (var d in Directory.GetDirectories(netDir))
                {
                    var files = Directory.GetFiles(d);
                    L($"extraction dir {d}: {files.Length} files; vcruntime140_cor3.dll present: {files.Any(f => Path.GetFileName(f).Equals("vcruntime140_cor3.dll", StringComparison.OrdinalIgnoreCase))}");
                }
            else L($"no bundle extraction dir {netDir}");
            string shim = Path.Combine(AppContext.BaseDirectory, "DirectWriteForwarder.dll");
            L($"shim exists {File.Exists(shim)}: {shim}");
            foreach (var name in new[] { "vcruntime140_cor3.dll", "msvcp140_cor3.dll", "vcruntime140.dll", "msvcp140.dll", "DirectWriteForwarder.dll" })
            {
                SetLastError(0);
                var h = LoadLibraryW(name);
                L($"LoadLibrary('{name}') -> 0x{h.ToInt64():X} lastError {Marshal.GetLastWin32Error()}");
                if (h != IntPtr.Zero) FreeLibrary(h);
            }
            try { var asm = System.Reflection.Assembly.LoadFrom(shim); L($"Assembly.LoadFrom(shim) ok: {asm.FullName} location {asm.Location}"); }
            catch (Exception ex) { L($"Assembly.LoadFrom(shim) FAILED: {ex}"); }
            try { var cr = System.Windows.Automation.CacheRequest.Current; L($"UIA CacheRequest.Current ok: {cr}"); }
            catch (Exception ex) { L($"UIA init FAILED: {ex}"); }
        }
        catch (Exception ex) { sb.AppendLine("diag failed: " + ex); }
        finally { try { File.WriteAllText(file, sb.ToString()); Console.WriteLine($"diag written: {file}"); } catch { } }
    }

    static void PrintUsage()
    {
        Console.WriteLine(
            $"""
            {Brand.Name} cli - run an OCCT stability schedule unattended (never patches OCCT: the edition's own limits apply)

              --config <file>        OCCT.config.json to run (export one from the GUI). Required.
              --duration <span>      Override every period's duration: 90s, 30m, 2h, 1:30:00 or infinite
              --test <type>          Set every period's test: cpu, cpu-only, linpack, memory, 3d (3d-adaptive),
                                     vram, power, storage, monitoring, combined. The config's own settings
                                     block for that test is used as exported (not offered: the Enterprise+
                                     GPU compute test, which other editions replace with the CPU + RAM test).
              --timeout <minutes>    Give up after this long (default: schedule length + 10 min)
              --keep-open            Leave OCCT open when the run ends
              --screenshot <png>     Save a picture of the monitoring window at the end
              --report-dir <dir>     Copy report files OCCT writes during the run there
              --log <file>           Log file (default: {Brand.Name}.log next to the tool)

            Exit codes: 0 no errors, 1 errors or failed run, 2 usage/launch failure,
                        3 timed out, 4 stopped by user, 5 GUI exited during the run
            """);
    }

    public static int Run(string[] args)
    {
        var o = new Options();
        string? err = null;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"option {args[i]} needs a value");
            try
            {
                switch (args[i])
                {
                    case "--config": o.Config = Next(); break;
                    case "--duration": o.Duration = Next(); break;
                    case "--test": o.Test = Next(); break;
                    case "--diag": o.Diag = Next(); break;
                    case "--timeout": o.TimeoutMinutes = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--keep-open": o.KeepOpen = true; break;
                    case "--screenshot": o.Screenshot = Next(); break;
                    case "--report-dir": o.ReportDir = Next(); break;
                    case "--log": o.Log = Next(); break;
                    case "--state": o.StateFile = Next(); break;
                    case "--no-elevate": o.NoElevate = true; break;
                    case "-h": case "--help": o.Help = true; break;
                    default: err = $"unknown option '{args[i]}'"; break;
                }
            }
            catch (Exception ex) { err = ex.Message; }
        }
        if (o.Diag is not null) { Diagnose(o.Diag); return Ok; }
        // OCCT's GUI runs elevated; a medium-integrity runner cannot drive it through
        // UI Automation, so the runner re-launches itself elevated - one UAC prompt per
        // run - and relays the child's result.
        if (!o.NoElevate && o.Config is not null && !IsAdmin())
            return ElevateAndRelay(args);
        Program.OpenLog(o.Log);
        if (o.Help) { PrintUsage(); return Ok; }
        if (err == null && o.Config is null) err = "--config is required";
        if (err != null) { Console.Error.WriteLine("error: " + err); PrintUsage(); return Failed; }
        try { return RunAll(o); }
        catch (Exception ex)
        {
            Say($"FAILED: {ex.GetType().Name}: {ex.Message}");
            Program.StopRequested = true;
            return Failed;
        }
    }

    // ---- helpers -------------------------------------------------------------

    static TimeSpan? ParseSpan(string s)
    {
        if (s.Equals("infinite", StringComparison.OrdinalIgnoreCase) || s is "inf" or "*") return null;
        var m = Regex.Match(s, @"^(?:(\d+):(\d{1,2}):(\d{1,2})|(\d+(?:\.\d+)?)\s*([smhd])?)$");
        if (!m.Success) throw new ArgumentException($"cannot parse duration '{s}' (use 90s, 30m, 2h, 1:30:00 or infinite)");
        if (m.Groups[1].Success) return new TimeSpan(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        double n = double.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
        return m.Groups[5].Value switch { "s" or "" => TimeSpan.FromSeconds(n), "m" => TimeSpan.FromMinutes(n), "h" => TimeSpan.FromHours(n), "d" => TimeSpan.FromDays(n), _ => throw new ArgumentException($"bad duration unit in '{s}'") };
    }

    static string EnsureFile(string source, string dest)
    {
        var need = !File.Exists(dest) || new FileInfo(dest).Length != new FileInfo(source).Length || File.GetLastWriteTime(dest) < File.GetLastWriteTime(source);
        if (!need) return dest;
        if (File.Exists(dest)) File.Delete(dest);
        // hard link: instant, no 185 MB copy (falls back to a copy across volumes)
        if (!CreateHardLinkW(dest, source, IntPtr.Zero)) File.Copy(source, dest, true);
        return dest;
    }

    // ---- elevation relay + progress state ------------------------------------------

    internal static bool IsAdmin()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }


    internal static string Quote(string a) => a.Contains(' ') && !a.StartsWith('"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;

    // Re-run this command line elevated and print the child's RESULT line. The child
    // writes a state file (its own console is not reachable from here).
    static int ElevateAndRelay(string[] args)
    {
        var state = Path.Combine(Path.GetTempPath(), $"occt-cli-{Environment.ProcessId}-{DateTime.Now:HHmmss}.state.json");
        var all = new List<string> { "cli" };
        foreach (var a in args) all.Add(Quote(a));
        all.Add("--no-elevate");
        all.Add("--state");
        all.Add(Quote(state));
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("cannot locate my own executable");
        Console.WriteLine("OCCT runs elevated: confirm the UAC prompt to start the run.");
        Process child;
        try
        {
            child = Process.Start(new ProcessStartInfo(exe, string.Join(' ', all)) { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory, WindowStyle = ProcessWindowStyle.Hidden })
                ?? throw new InvalidOperationException("ShellExecute returned no process");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Console.Error.WriteLine(ex.NativeErrorCode == 1223 ? "error: elevation was declined" : $"error: could not start elevated: {ex.Message}");
            return Failed;
        }
        // relay progress from the state file while the child runs
        string? last = null;
        while (!child.WaitForExit(1000))
        {
            var s = ReadState(state);
            if (s is not null)
            {
                var line = $"[{DateTime.Now:HH:mm:ss}] {s}";
                if (line != last) { Console.WriteLine(line); last = line; }
            }
        }
        child.WaitForExit();
        int code = child.ExitCode;
        var st = ReadStateFile(state);
        if (st?["exit"] is JsonValue exitVal && exitVal.TryGetValue<int>(out var e)) code = e;
        Console.WriteLine($"RESULT exit={code} status={(st?["status_text"]?.GetValue<string?>() ?? "none")} errors={(st?["errors"]?.ToString() ?? "unknown")} clock={(st?["clock"]?.GetValue<string?>() ?? "?")}");
        try { File.Delete(state); File.Delete(state + ".stop"); } catch { }
        return code;
    }

    static string? ReadState(string path)
    {
        var st = ReadStateFile(path);
        if (st is null) return null;
        var phase = st["phase"]?.GetValue<string?>() ?? "?";
        var elapsed = st["elapsed"]?.GetValue<string?>();
        var total = st["total"]?.GetValue<string?>();
        var errors = st["errors"]?.ToString();
        var status = st["status"]?.GetValue<string?>() ?? "?";
        if (status == "finished") return $"finished: {st["status_text"]?.GetValue<string?>() ?? "?"} exit={st["exit"]} clock={st["clock"]?.GetValue<string?>() ?? "?"}";
        return $"running: {phase}{(elapsed is null ? "" : $" elapsed={elapsed}")}{(total is null ? "" : $" total={total}")} errors={(errors is null ? "none reported" : errors)}";
    }

    static JsonObject? ReadStateFile(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; } catch { return null; }
    }

    static bool StopFlag(Options o) => o.StateFile is not null && File.Exists(o.StateFile + ".stop");

    // Progress file for the MCP server / elevation relay. Written atomically.
    static void WriteState(Options o, string status, string phase, string? elapsed = null, string? total = null, int? errors = null, int? exit = null, string? statusText = null, string? clock = null, string? message = null)
    {
        if (o.StateFile is null) return;
        var obj = new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["status"] = status,
            ["phase"] = PeriodLabel + phase,
            ["elapsed"] = elapsed,
            ["total"] = total,
            ["errors"] = errors,
            ["exit"] = exit,
            ["status_text"] = statusText,
            ["clock"] = clock,
            ["message"] = message,
            ["stop_requested"] = StopFlag(o),
            ["engine_hook"] = Engine.Start is not null,
            ["updated"] = DateTime.UtcNow.ToString("o"),
        };
        var tmp = o.StateFile + ".tmp";
        try
        {
            File.WriteAllText(tmp, obj.ToJsonString());
            if (File.Exists(o.StateFile)) File.Delete(o.StateFile);
            File.Move(tmp, o.StateFile);
        }
        catch { /* progress file is best-effort; the run itself must not depend on it */ }
    }

    // Tests selectable with --test, with OCCT's canonical TestType names (verified against
    // OCCT 18.0.4: it keeps these and echoes them back; an unknown value makes it discard
    // the whole config). Every exported period carries all the settings blocks
    // (<TestType>Config) with the user's last-used values, so only TestType has to change.
    // Not offered: GpuCompute (Enterprise+ only - on other editions OCCT silently runs the
    // CPU + RAM test instead), the legacy Gpu3d (migrated to GpuUnreal by OCCT).
    internal static readonly (string name, string type, string block)[] Tests =
    {
        ("cpu", "CpuOcct", "CpuOcctConfig"),                  // CPU + RAM
        ("cpu-only", "CpuOnlyOcct", "CpuOnlyOcctConfig"),
        ("linpack", "CpuLinpack", "CpuLinpackConfig"),
        ("memory", "Memtest", "MemoryConfig"),
        ("3d", "GpuUnreal", "GpuUnrealConfig"),               // 3D Adaptive
        ("3d-adaptive", "GpuUnreal", "GpuUnrealConfig"),
        ("vram", "Vram", "VramConfig"),
        ("power", "PowerSupply", "PowerSupplyConfig"),
        ("storage", "Storage", "StorageConfig"),
        ("monitoring", "MonitoringOnly", "MonitoringOnlyConfig"),
        ("combined", "Combined", "CombinedConfig"),
    };

    // Builds the profile config from the user's export: optional test / duration override. Returns
    // (json, reportFolder, scheduleLength). Everything else is copied exactly as the user
    // exported it - the EULA acceptance and the update preference are the user's own.
    static (string json, string? reportFolder, TimeSpan? schedule) BuildConfig(Options o)
    {
        var root = JsonNode.Parse(File.ReadAllText(o.Config)) as JsonObject ?? throw new ArgumentException($"'{o.Config}' is not a JSON object");
        if (root["EulaVersion"] is null)
            throw new ArgumentException("the config has no EULA acceptance yet: start OCCT once, accept its licence terms, then export the config again (this tool does not accept the licence for you)");

        // --test: short name (or exact TestType) -> TestType + the settings block it needs.
        (string name, string type, string block)? test = null;
        if (o.Test is not null)
        {
            var want = o.Test.Trim();
            var found = Tests.FirstOrDefault(t => t.name.Equals(want, StringComparison.OrdinalIgnoreCase) || t.type.Equals(want, StringComparison.OrdinalIgnoreCase));
            if (found == default) throw new ArgumentException($"unknown test '{o.Test}' (use: {string.Join(", ", Tests.Select(t => t.name))})");
            test = found;
        }

        TimeSpan? overrideSpan = o.Duration is null ? null : ParseSpan(o.Duration);
        bool anyInfiniteOverride = o.Duration is not null && overrideSpan is null;   // --duration infinite
        TimeSpan total = TimeSpan.Zero;
        bool anyInfinite = false;
        if (root["StabilitySchedule"] is JsonObject sched && sched["Periods"] is JsonArray periods)
        {
            foreach (var p in periods.OfType<JsonObject>())
            {
                if (overrideSpan is { } span)
                {
                    p["Duration"] = span.ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
                    p["IsInfinite"] = false;
                }
                else if (anyInfiniteOverride)
                {
                    p["IsInfinite"] = true;
                }
                if (test is { } t)
                {
                    if (p[t.block] is not JsonObject block || block.Count == 0)
                        throw new ArgumentException($"the config has no {t.block} block for the '{t.name}' test: select that test once in the OCCT GUI, then export the config again");
                    p["TestType"] = t.type;
                }
                bool inf = p["IsInfinite"]?.GetValue<bool>() ?? false;
                var dur = TimeSpan.TryParse(p["Duration"]?.GetValue<string>() ?? "00:00:00", System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : TimeSpan.Zero;
                if (inf) anyInfinite = true; else total += dur;
            }
            if (periods.Count == 0) throw new ArgumentException("the config's StabilitySchedule has no periods");
        }
        else throw new ArgumentException("the config has no StabilitySchedule.Periods (export it from the Stability Test tab)");

        var report = root["SaveReportPath"]?.GetValue<string>();
        return (root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), report, anyInfinite ? null : total);
    }

    static Dictionary<string, long> Snapshot(string? folder)
    {
        var snap = new Dictionary<string, long>();
        if (folder is null || !Directory.Exists(folder)) return snap;
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles())
            if (ReportExtensions.Contains(f.Extension.ToLowerInvariant())) snap[f.Name] = f.LastWriteTimeUtc.Ticks;
        return snap;
    }

    static int CopyNew(Dictionary<string, long> before, string? folder, string destDir)
    {
        if (folder is null || !Directory.Exists(folder)) return 0;
        Directory.CreateDirectory(destDir);
        int n = 0;
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (!ReportExtensions.Contains(f.Extension.ToLowerInvariant())) continue;
            if (before.TryGetValue(f.Name, out var ticks) && ticks == f.LastWriteTimeUtc.Ticks) continue;
            f.CopyTo(Path.Combine(destDir, f.Name), true);
            n++;
        }
        return n;
    }

    // ---- UI Automation helpers ------------------------------------------------

    static AutomationElement WaitForWindow(Process gui, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        string last = "main window handle not created yet";
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                gui.Refresh();
                if (gui.HasExited) throw new InvalidOperationException("the GUI exited during startup");
                if (gui.MainWindowHandle != IntPtr.Zero)
                {
                    var win = AutomationElement.FromHandle(gui.MainWindowHandle);
                    // the control tree is only usable once the main view is built
                    var tabs = win.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
                    last = $"{tabs.Count} navigation TabItems (need 6)";
                    if (tabs.Count >= 6) return win;
                }
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                last = $"{ex.GetType().Name}: {ex.Message}";
                if (!_windowWaitErrorLogged) { _windowWaitErrorLogged = true; Program.LogFile("cli: window-wait error detail: " + ex.ToString().ReplaceLineEndings(" | ")); }
            }
            Thread.Sleep(400);
        }
        throw new TimeoutException($"the OCCT main window did not become ready ({last})");
    }

    static List<string> Texts(AutomationElement win)
    {
        var names = new List<string>();
        try
        {
            var all = win.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            foreach (AutomationElement e in all)
            {
                string? n = null;
                try { n = e.Current.Name; } catch { }
                if (!string.IsNullOrEmpty(n)) names.Add(n);
            }
        }
        catch { /* transient COM error while the UI rebuilds; retry next tick */ }
        return names;
    }

    // The left navigation rail is a column of TabItems; the first one is "Stability Test".
    static bool SelectStabilityTab(AutomationElement win)
    {
        var wr = win.Current.BoundingRectangle;
        var tabs = win.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
        var nav = new List<AutomationElement>();
        foreach (AutomationElement t in tabs)
        {
            var r = t.Current.BoundingRectangle;
            if (!t.Current.IsOffscreen && r.Height > 40 && r.Width > 40 && r.Left - wr.Left < 190) nav.Add(t);
        }
        nav.Sort((a, b) => a.Current.BoundingRectangle.Top.CompareTo(b.Current.BoundingRectangle.Top));
        if (nav.Count == 0) return false;
        if (nav[0].TryGetCurrentPattern(SelectionItemPattern.Pattern, out var p))
        {
            if (!(nav[0].GetCurrentPattern(SelectionItemPattern.Pattern) as SelectionItemPattern)!.Current.IsSelected)
                ((SelectionItemPattern)p).Select();
            return true;
        }
        return false;
    }

    static AutomationElement? FindStartButton(AutomationElement win)
    {
        var btns = win.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "START"));
        foreach (AutomationElement b in btns)
        {
            var r = b.Current.BoundingRectangle;
            if (b.Current.ControlType == ControlType.Button && !b.Current.IsOffscreen && b.Current.IsEnabled && r.Height > 20 && r.Width > 60)
                return b;
        }
        return null;
    }

    static void CaptureWindow(Process gui, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SetProcessDPIAware();
        GetWindowRect(gui.MainWindowHandle, out var r);
        using var bmp = new Bitmap(Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top));
        using var g = Graphics.FromImage(bmp);
        var hdc = g.GetHdc();
        PrintWindow(gui.MainWindowHandle, hdc, 2);
        g.ReleaseHdc(hdc);
        bmp.Save(path, ImageFormat.Png);
    }

    // Free / Personal edition: before each test OCCT shows the "Enjoying OCCT?" window, which
    // waits for its own Start button (after the edition's countdown has enabled it). A user
    // presses that button; so does the runner. Nothing else about the window is touched.
    // The dialog is a separate top-level window, so it is looked up from the desktop root.
    static AutomationElement? FindNagDialog()
    {
        var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));
        foreach (AutomationElement w in wins)
        {
            string? n; try { n = w.Current.Name; } catch { continue; }
            if (n.StartsWith("Enjoying OCCT", StringComparison.OrdinalIgnoreCase)) return w;
        }
        return null;
    }

    // null = no dialog; otherwise what happened. Searched twice: as its own top-level window
    // (title "Enjoying OCCT?") and, failing that, as an in-tree button named exactly "Start"
    // (the main window's button is "START", so the case-sensitive match tells them apart).
    // The in-tree fallback is only used when the dialog's text is on screen, so no unrelated
    // "Start" button elsewhere in the window is ever pressed.
    static string? PressNagStart(AutomationElement win, bool dialogTextSeen)
    {
        var dlg = FindNagDialog();
        if (dlg is not null)
        {
            var r = PressStartIn(dlg);
            if (r is not null) return r;
        }
        if (!dialogTextSeen) return null;
        return PressStartIn(win, exactCase: true);
    }

    static string? PressStartIn(AutomationElement root, bool exactCase = false)
    {
        var btns = root.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, "Start", exactCase ? PropertyConditionFlags.None : PropertyConditionFlags.IgnoreCase)));
        foreach (AutomationElement b in btns)
        {
            bool enabled; string name;
            try { enabled = b.Current.IsEnabled; name = b.Current.Name; } catch { continue; }
            if (!enabled) return $"shown, waiting (button '{name}' not enabled yet)";
            if (b.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) { ((InvokePattern)ip).Invoke(); return $"pressed '{name}'"; }
            return $"shown, but '{name}' has no Invoke pattern";
        }
        return null;
    }

    // ---- main flow ------------------------------------------------------------

    // What one OCCT session produced.
    record PeriodResult(int Exit, string? Status, int Errors, string? Clock);

    // "period i/n: " prefix for the state file's phase while a multi-period config is chained
    static string PeriodLabel = "";
    static bool _windowWaitErrorLogged;

    // Entry point of a run: checks, profile, then one OCCT session per period of the config.
    // OCCT's Personal editions run one test per launch (multi-test schedules are an Enterprise
    // feature), so a config with several periods is chained here: period by period, in order,
    // each in its own OCCT session, until one fails or the run is stopped.
    static int RunAll(Options o)
    {
        var sw = Stopwatch.StartNew();
        var toolDir = AppContext.BaseDirectory;
        var launcherSrc = Path.Combine(toolDir, "OCCT.exe");
        var licenseSrc = Path.Combine(toolDir, "license.okl");
        if (!File.Exists(launcherSrc)) throw new InvalidOperationException($"{Brand.Name}.exe needs OCCT.exe in the same folder");
        // the installation's licence file is linked only when it has one (paid editions)
        if (!File.Exists(o.Config)) throw new FileNotFoundException("config not found", o.Config);
        if (Process.GetProcessesByName("OCCTGUI").Length > 0)
            throw new InvalidOperationException("OCCT is already running; close it first (the app is single-instance)");

        using var mutex = new Mutex(true, $@"Global\{Brand.Name}-Cli", out var owner);
        if (!owner) throw new InvalidOperationException($"another {Brand.Name} cli run is active");

        var (json, reportFolder, schedule) = BuildConfig(o);
        var profile = Path.Combine(toolDir, "cli-profile");
        Directory.CreateDirectory(profile);
        var launcherPath = EnsureFile(launcherSrc, Path.Combine(profile, "OCCT.exe"));
        var licenseInProfile = Path.Combine(profile, "license.okl");
        if (File.Exists(licenseSrc)) EnsureFile(licenseSrc, licenseInProfile);
        else if (File.Exists(licenseInProfile)) File.Delete(licenseInProfile);   // no stale licence from an earlier paid install

        var root = JsonNode.Parse(json) as JsonObject ?? throw new ArgumentException("the config is not a JSON object");
        var periods = root["StabilitySchedule"]?["Periods"] as JsonArray ?? throw new ArgumentException("the config's StabilitySchedule has no periods");
        int n = periods.Count;
        Say($"config: {Path.GetFullPath(o.Config)}");
        Say($"schedule: {(schedule is { } len ? len.ToString(@"hh\:mm\:ss") : "infinite")}{(o.Duration is null ? "" : $" (overridden by --duration {o.Duration})")}{(o.Test is null ? "" : $" (test overridden by --test {o.Test})")}; timeout {(o.TimeoutMinutes is { } tm ? TimeSpan.FromMinutes(tm) : (schedule is { } s ? s + TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(60))):hh\\:mm\\:ss}{(n > 1 ? " per period" : "")}");
        if (Engine.Start is null)
        {
            Say("OCCT is used as installed: nothing is patched or modified; the edition's own limits apply");
            bool capped = false;
            foreach (var p in periods.OfType<JsonObject>())
            {
                var inf = p["IsInfinite"]?.GetValue<bool>() ?? false;
                var d = TimeSpan.TryParse(p["Duration"]?.GetValue<string>() ?? "00:00:00", System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : TimeSpan.Zero;
                if (inf || d > TimeSpan.FromHours(1)) capped = true;
            }
            if (capped) Say("note: a period is longer than 1 hour or infinite; the free edition clamps every period to 01:00:00");
        }

        if (n <= 1)
            return RunPeriod(o, json, schedule, 1, 1, sw, reportFolder, out _);

        Say($"{n} periods: OCCT's Personal editions run one test per launch, so each period runs as its own OCCT session, in order; the chain stops at the first period that does not pass");
        int exit = Ok; string? lastStatus = null; int errors = 0; bool anyUnknown = false; TimeSpan elapsed = TimeSpan.Zero, total = TimeSpan.Zero; bool clocksOk = true;
        for (int i = 0; i < n; i++)
        {
            if (StopFlag(o)) { exit = Stopped; lastStatus = "Stopped by user"; Say("stop requested"); break; }
            var p = (JsonObject)periods[i]!;
            bool inf = p["IsInfinite"]?.GetValue<bool>() ?? false;
            var dur = TimeSpan.TryParse(p["Duration"]?.GetValue<string>() ?? "00:00:00", System.Globalization.CultureInfo.InvariantCulture, out var dd) ? dd : TimeSpan.Zero;
            Say($"--- period {i + 1}/{n}: {TestShortName(p["TestType"]?.GetValue<string>())} {(inf ? "infinite" : dur.ToString(@"hh\:mm\:ss"))}");
            var one = (JsonObject)root.DeepClone();
            one["StabilitySchedule"]!["Periods"] = new JsonArray(p.DeepClone());
            PeriodLabel = $"period {i + 1}/{n}: ";
            int e = RunPeriod(o, one.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), inf ? null : dur, i + 1, n, sw, reportFolder, out var r);
            lastStatus = r.Status;
            if (r.Errors < 0) anyUnknown = true; else errors += r.Errors;
            if (r.Clock is { } c)
            {
                var parts = c.Split('/');
                if (TimeSpan.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var el)) elapsed += el; else clocksOk = false;
                if (parts.Length > 1 && TimeSpan.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var to)) total += to; else clocksOk = false;
            }
            else clocksOk = false;
            if (e != Ok) { exit = e; break; }
            Thread.Sleep(2000);   // the GUI of a finished period is gone (RunPeriod waits for it); give the launcher a moment
        }
        string clock = clocksOk ? $"{elapsed:hh\\:mm\\:ss}/{total:hh\\:mm\\:ss}" : "?";
        Say($"schedule ended: status={lastStatus ?? "(none)"} errors={(anyUnknown && errors == 0 ? "unknown" : errors.ToString())} clock={clock} periods={n}");
        WriteState(o, "finished", "done", clock: clock, errors: anyUnknown && errors == 0 ? null : errors, exit: exit, statusText: lastStatus);
        Console.WriteLine($"RESULT exit={exit} status={lastStatus ?? "none"} errors={(anyUnknown && errors == 0 ? "unknown" : errors.ToString())} clock={clock} periods={n} wall={sw.Elapsed:hh\\:mm\\:ss}");
        return exit;
    }

    static string TestShortName(string? type)
    {
        foreach (var (name, t, _) in Tests) if (t.Equals(type, StringComparison.OrdinalIgnoreCase)) return name;
        return type ?? "?";
    }

    // One OCCT session for a single-period config. With several periods, index < count sessions
    // close OCCT themselves; --keep-open applies to the last one.
    static int RunPeriod(Options o, string json, TimeSpan? schedule, int index, int count, Stopwatch sw, string? reportFolder, out PeriodResult result)
    {
        bool keepOpen = o.KeepOpen && index == count;
        var profile = Path.Combine(AppContext.BaseDirectory, "cli-profile");
        File.WriteAllText(Path.Combine(profile, "OCCT.config.json"), json);
        var reportsBefore = Snapshot(reportFolder);
        var launcherPath = Path.Combine(profile, "OCCT.exe");
        var runTimeout = o.TimeoutMinutes is { } tm ? TimeSpan.FromMinutes(tm) : (schedule is { } s ? s + TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(60));

        var t0 = DateTime.UtcNow;
        var pStart = sw.Elapsed;
        WriteState(o, "starting", "launching");
        var launcher = Program.LaunchOcct(launcherPath);
        Engine.Start?.Invoke(launcher);

        Process? gui = null;
        try
        {
            // 1. GUI process
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (gui is null)
            {
                gui = Process.GetProcessesByName("OCCTGUI").FirstOrDefault(p => { try { return p.StartTime.ToUniversalTime() >= t0.AddSeconds(-1); } catch { return false; } });
                if (gui is null && launcher.HasExited) throw new InvalidOperationException($"the launcher exited early (code {launcher.ExitCode})");
                if (DateTime.UtcNow > deadline) throw new TimeoutException("OCCTGUI did not start within 90 s");
                Thread.Sleep(200);
            }
            Say($"gui pid {gui.Id}");

            // 2. a host hook, when one is installed, says when the process is prepared
            if (Engine.Ready is { } ready)
            {
                deadline = DateTime.UtcNow.AddSeconds(40);
                while (!ready())
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("the engine did not become ready within 40 s");
                    Thread.Sleep(200);
                }
                Say("engine ready");
            }
            if (StopFlag(o)) throw new OperationCanceledException("stopped before the window was ready");

            // 3. window ready, Stability Test tab, START
            WriteState(o, "starting", "waiting_window");
            var win = WaitForWindow(gui, 60);
            Say($"main window ready ({(sw.Elapsed - pStart).TotalSeconds:N0}s)");
            if (!SelectStabilityTab(win)) throw new InvalidOperationException("could not select the Stability Test tab");
            WriteState(o, "starting", "pressing_start");
            AutomationElement? start = null;
            deadline = DateTime.UtcNow.AddSeconds(15);
            while (start is null)
            {
                start = FindStartButton(win);
                if (start is null && DateTime.UtcNow > deadline)
                    throw new InvalidOperationException("no enabled START button found; on-screen texts: " + string.Join(" | ", Texts(win).Where(t => t.Length < 60).Take(12)));
                if (start is null) Thread.Sleep(300);
            }
            var runSw = Stopwatch.StartNew();
            if (!start.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) throw new InvalidOperationException("START has no Invoke pattern");
            ((InvokePattern)ip).Invoke();
            Say("START pressed");
            WriteState(o, "running", "watching");

            // 4. watch the run
            bool seenStarted = false;
            string? endStatus = null, lastClock = null;
            int errors = -1;
            int exit = Ok;
            double lastProgressAt = -100;
            // A crashing test is NOT followed by a closing "Schedule - ..." line: the log ends at a red
            // "CPU - Crashed", the headline becomes "Crashed" and the clock freezes. So a fault line or
            // error count plus a clock that stopped advancing for 8 s also ends the run.
            bool faultSeen = false, faultEnd = false;
            string? faultLine = null, lastElapsed = null;
            double lastClockChangeAt = 0;
            string? failure = null;
            int nagPresses = 0;
            string? lastNagNote = null;
            string? lastTotal = null;
            double unreadStarted = 0, lastPollAt = 0;
            while (true)
            {
                Thread.Sleep(1000);
                gui.Refresh();
                if (StopFlag(o)) { exit = Stopped; endStatus = "Stopped by user"; Say("stop requested"); break; }
                if (gui.HasExited) { exit = GuiDied; failure = "the GUI exited during the run"; break; }
                var texts = Texts(win);
                // Free edition: the "Enjoying OCCT?" window waits for its own Start button before
                // each test. Press it (once per appearance) - the edition's countdown is respected.
                var nag = PressNagStart(win, texts.Any(n => n.StartsWith("Enjoying OCCT", StringComparison.OrdinalIgnoreCase)));
                if (nag is not null)
                {
                    if (nag.StartsWith("pressed")) { nagPresses++; Say($"edition dialog: {nag} (occurrence {nagPresses})"); }
                    else if (nag != lastNagNote) { lastNagNote = nag; Say($"edition dialog: {nag}"); }
                }
                var clocks = texts.Where(n => Regex.IsMatch(n, @"^\d\d:\d\d:\d\d$")).ToList();
                foreach (var n in texts)
                {
                    var mf = Regex.Match(n, @"^.+ - (?:Crashed|Error|Errors|Failed|Failure|Timed out)$");
                    if (mf.Success || n.Equals("Crashed", StringComparison.OrdinalIgnoreCase)) { faultSeen = true; faultLine ??= n; }
                    // Any "Schedule - <status>" line proves the schedule started; a closing status
                    // ends the run. ("Started" itself may be missed while the GUI is busy.)
                    var m = Regex.Match(n, @"^Schedule - (.+)$");
                    if (m.Success)
                    {
                        if (m.Groups[1].Value.Equals("Started", StringComparison.OrdinalIgnoreCase)) seenStarted = true;
                        else { seenStarted = true; endStatus = m.Groups[1].Value; }
                    }
                    if (n.Equals("No errors detected", StringComparison.OrdinalIgnoreCase)) errors = Math.Max(errors, 0);
                    var me = Regex.Match(n, @"(\d+)\s+(?:WHEA\s+)?errors?\s+detected|(\d+)\s+error\(s\)\s+found");
                    if (me.Success) errors = Math.Max(errors, int.Parse(me.Groups[1].Success ? me.Groups[1].Value : me.Groups[2].Value));
                    if (Regex.IsMatch(n, @"^\d\d:\d\d:\d\d$")) lastClock = n;
                }
                if (endStatus is not null) break;
                // The "did not start" window only counts time the status panel was actually
                // readable without a start: a UIA read can block for tens of seconds while the
                // GUI is busy and come back empty - that is not evidence of a stalled schedule.
                var now = runSw.Elapsed.TotalSeconds;
                if (texts.Count > 0 && !seenStarted) unreadStarted += now - lastPollAt;
                lastPollAt = now;
                if (clocks.Count > 0 && clocks[0] != lastElapsed) { lastElapsed = clocks[0]; lastClockChangeAt = now; }
                if (faultSeen && seenStarted && lastElapsed is not null && now - lastClockChangeAt > 8)
                { endStatus = faultLine; faultEnd = true; break; }
                int startWindow = Engine.Ready is null ? 45 : 30;   // the free edition's own countdown delays the first test
                if (!seenStarted && unreadStarted > startWindow)
                {
                    failure = $"the schedule did not start within {startWindow} s; on-screen texts: " + string.Join(" | ", texts.Where(t => t.Length < 60).Take(40));
                    exit = Failed; break;
                }
                if (runSw.Elapsed > runTimeout) { exit = Timeout; failure = $"timed out after {runTimeout:hh\\:mm\\:ss}"; break; }
                // progress roughly every 15 s: the monitoring view shows "elapsed" and (while running) "total"
                if (clocks.Count > 0) lastClock = clocks[0];
                if (clocks.Count > 1) lastTotal = clocks[1];
                if (runSw.Elapsed.TotalSeconds - lastProgressAt >= 15)
                {
                    lastProgressAt = runSw.Elapsed.TotalSeconds;
                    Say($"running... elapsed={clocks.ElementAtOrDefault(0) ?? "?"}{(clocks.Count > 1 ? " total=" + clocks[1] : "")} errors={(errors < 0 ? "none reported" : errors)}");
                }
                WriteState(o, "running", seenStarted ? "watching" : "countdown", clocks.ElementAtOrDefault(0), clocks.Count > 1 ? clocks[1] : null, errors < 0 ? null : errors, statusText: seenStarted ? "Started" : "starting");
            }
            Thread.Sleep(2500);   // let the final status settle
            var finalClocks = new List<string>();
            foreach (var n in Texts(win))
            {
                var m = Regex.Match(n, @"^Schedule - (.+)$");
                if (m.Success && !m.Groups[1].Value.Equals("Started", StringComparison.OrdinalIgnoreCase)) endStatus = m.Groups[1].Value;
                if (n.Equals("No errors detected", StringComparison.OrdinalIgnoreCase)) errors = Math.Max(errors, 0);
                var me = Regex.Match(n, @"(\d+)\s+(?:WHEA\s+)?errors?\s+detected|(\d+)\s+error\(s\)\s+found");
                if (me.Success) errors = Math.Max(errors, int.Parse(me.Groups[1].Success ? me.Groups[1].Value : me.Groups[2].Value));
                if (Regex.IsMatch(n, @"^\d\d:\d\d:\d\d$")) finalClocks.Add(n);
            }
            if (finalClocks.Count > 0) lastClock = finalClocks[0] + (finalClocks.Count > 1 ? "/" + finalClocks[1] : "");
            else if (lastClock is not null) lastClock += lastTotal is null ? "" : "/" + lastTotal;

            if (exit == Ok)
            {
                if (endStatus.Equals("Completed", StringComparison.OrdinalIgnoreCase)) exit = errors > 0 ? Errors : Ok;
                else if (endStatus.StartsWith("Stopped", StringComparison.OrdinalIgnoreCase)) exit = Stopped;
                else exit = Errors;
            }
            if (faultEnd) exit = Errors;
            Say($"schedule ended: status={endStatus ?? "(none)"} errors={(errors < 0 ? "unknown" : errors)} clock={lastClock ?? "?"}");
            if (failure is not null)
            {
                Say($"failure: {failure}");
                try { var shot = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(o.Log)) ?? ".", Path.GetFileNameWithoutExtension(o.Log) + ".failed.png"); CaptureWindow(gui, shot); Say($"failure screenshot: {shot}"); } catch { }
            }
            // "finished" is only reported once OCCT is gone, so a caller can start the next run
            WriteState(o, "running", "closing", clock: lastClock, errors: errors < 0 ? null : errors, statusText: endStatus, message: failure);

            if (o.Screenshot is not null) { CaptureWindow(gui, o.Screenshot); Say($"screenshot: {o.Screenshot}"); }

            // 5. close
            if (!keepOpen)
            {
                try
                {
                    if (win.TryGetCurrentPattern(WindowPattern.Pattern, out var wp)) ((WindowPattern)wp).Close();
                    else gui.CloseMainWindow();
                }
                catch { }
                if (!gui.WaitForExit(20000)) { gui.Kill(); Say("GUI did not close politely; terminated"); }
                else Say("OCCT closed");
            }
            if (o.ReportDir is not null)
            {
                var n = CopyNew(reportsBefore, reportFolder, o.ReportDir);
                Say($"report files copied: {n} -> {o.ReportDir}");
            }
            if (exit != Ok || index == count) WriteState(o, "finished", "done", clock: lastClock, errors: errors < 0 ? null : errors, exit: exit, statusText: endStatus, message: failure);
            else WriteState(o, "running", "period done");
            if (count == 1)
                Console.WriteLine($"RESULT exit={exit} status={endStatus ?? "none"} errors={(errors < 0 ? "unknown" : errors.ToString())} clock={lastClock ?? "?"} wall={sw.Elapsed:hh\\:mm\\:ss}");
            else
                Console.WriteLine($"PERIOD {index}/{count} exit={exit} status={endStatus ?? "none"} errors={(errors < 0 ? "unknown" : errors.ToString())} clock={lastClock ?? "?"} wall={sw.Elapsed:hh\\:mm\\:ss}");
            if (keepOpen)
            {
                Say("--keep-open: waiting until OCCT is closed");
                gui.WaitForExit();
            }
            result = new PeriodResult(exit, endStatus, errors, lastClock);
            return exit;
        }
        catch (Exception ex)
        {
            Program.StopRequested = true;
            // do not leave a GUI behind on a failed launch
            try { if (gui is { HasExited: false } && !keepOpen) gui.Kill(); } catch { }
            try { if (!launcher.HasExited) launcher.Kill(); } catch { }
            Say($"FAILED: {ex.Message}");
            Program.LogFile("cli: failure detail: " + ex.ToString().ReplaceLineEndings(" | "));
            int code = ex is OperationCanceledException ? Stopped : Failed;
            WriteState(o, "finished", "failed", exit: code, statusText: code == Stopped ? "Stopped by user" : "failed", message: ex.Message);
            if (count == 1) Console.WriteLine($"RESULT exit={code} status={(code == Stopped ? "Stopped by user" : "failed")} errors=unknown wall={sw.Elapsed:hh\\:mm\\:ss}");
            else Console.WriteLine($"PERIOD {index}/{count} exit={code} status={(code == Stopped ? "Stopped by user" : "failed")} errors=unknown wall={sw.Elapsed:hh\\:mm\\:ss}");
            result = new PeriodResult(code, code == Stopped ? "Stopped by user" : "failed", -1, null);
            return code;
        }
        finally
        {
            Program.StopRequested = true;
            Engine.Stop?.Invoke();
        }
    }
}
