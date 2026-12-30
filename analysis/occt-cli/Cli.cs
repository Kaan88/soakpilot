using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Windows.Win32.UI.Accessibility;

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

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr reserved);

    static void Say(string s)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {s}";
        Console.WriteLine(line);
        Program.LogFile("cli: " + s);
    }

    // Hidden support option: writes what the launch environment looks like and whether the UI
    // Automation client can be created here. Nothing else is started.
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
            try { var root = Uia.Element.Root(); L($"UI Automation ok: desktop root '{root.Name}', {root.FindAll(TreeScope.TreeScope_Children, Uia.True(), Uia.Cache(new[] { UIA_PROPERTY_ID.UIA_NamePropertyId, UIA_PROPERTY_ID.UIA_NativeWindowHandlePropertyId }, null, full: false)).Count} top-level elements"); }
            catch (Exception ex) { L($"UIA init FAILED: {ex}"); }
        }
        catch (Exception ex) { sb.AppendLine("diag failed: " + ex); }
        finally { try { File.WriteAllText(file, sb.ToString()); Console.WriteLine($"diag written: {file}"); } catch { } }
    }

    static void PrintUsage()
    {
        Console.WriteLine(
            $"""
            {Brand.Name} cli - run an OCCT stability schedule unattended{(Brand.NoPatch ? " (never patches OCCT: the edition's own limits apply)" : "")}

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
            ["engine_hook"] = Engine.Start is not null && Engine.AnnounceHook,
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
    internal static readonly (string name, string type, string block)[] Tests = ConfigRules.Tests.Select(t => (t.name, t.type, t.block)).ToArray();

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
            if (found == default && ConfigRules.Alias3d.Contains(want.ToLowerInvariant())) found = Tests.First(t => t.type == "GpuUnreal");
            if (found == default) throw new ArgumentException($"unknown test '{o.Test}' (use: {string.Join(", ", Tests.Select(t => t.name))})");
            test = found;
        }

        TimeSpan? overrideSpan = o.Duration is null ? null : ParseSpan(o.Duration);
        bool anyInfiniteOverride = o.Duration is not null && overrideSpan is null;   // --duration infinite
        TimeSpan total = TimeSpan.Zero;
        bool anyInfinite = false;
        int periodNo = 0;
        if (root["StabilitySchedule"] is JsonObject sched && sched["Periods"] is JsonArray periods)
        {
            foreach (var p in periods.OfType<JsonObject>())
            {
                periodNo++;
                // OCCT discards a config with a TestType it does not know and silently starts
                // with its defaults (and its licence agreement): refuse it here, before anything starts
                if (ConfigRules.TestTypeProblem(p["TestType"]?.GetValue<string>()) is { } problem)
                    throw new ArgumentException($"period {periodNo}: {problem}");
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

    // ---- window side helpers -----------------------------------------------------
    // (the UI Automation calls themselves live in RunUi.cs / Uia.cs; every one is bounded)

    static Uia.Element WaitForWindow(Process gui, int seconds)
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
                    var win = Uia.Element.FromHandle(gui.MainWindowHandle);
                    // the control tree is only usable once the main view is built
                    var tabs = new UiSession(win).CountNavTabs();
                    last = $"{tabs} navigation TabItems (need {UiSession.NavTabItems})";
                    if (tabs >= UiSession.NavTabItems) return win;
                }
            }
            catch (UiaFailure f)
            {
                last = f.ToString();
                if (!_windowWaitErrorLogged) { _windowWaitErrorLogged = true; Program.LogFile("cli: window-wait error detail: " + f.ToString()); }
            }
            Thread.Sleep(400);
        }
        throw new TimeoutException($"the OCCT main window did not become ready ({last})");
    }

    // a bounded UI Automation step that may fail while OCCT's UI thread is busy: retried, not fatal
    static bool Retry(Func<bool> step, int attempts, int delayMs, string what)
    {
        for (int i = 1; ; i++)
        {
            try { if (step()) return true; }
            catch (UiaFailure f) { if (i >= attempts) Program.LogFile($"cli: {what}: {f}"); }
            if (i >= attempts) return false;
            Thread.Sleep(delayMs);
        }
    }

    static void CaptureWindow(Process gui, string path) => Capture.Window(gui.MainWindowHandle, path);

    // the TestType of the single period a session runs (for the started-test check)
    static string? TestTypeOf(string json) => (JsonNode.Parse(json) as JsonObject)?["StabilitySchedule"]?["Periods"]?[0]?["TestType"]?.GetValue<string>();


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
        // The runner only polls, so above-normal priority for the runner's own process keeps its
        // timing reliable while OCCT loads every core. OCCT is started by the shell with its
        // normal priority class (only idle / below-normal parents are inherited), so the test's
        // own scheduling - and its measurement - is untouched.
        var before = ProcessPriorityClass.Normal;
        try { var proc = Process.GetCurrentProcess(); before = proc.PriorityClass; proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        try { return RunAllCore(o); }
        finally { try { Process.GetCurrentProcess().PriorityClass = before; } catch { } }
    }

    static int RunAllCore(Options o)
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
        UiSession? ui = null;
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

            // 3. window ready, Stability Test tab, START. Every UI Automation call is bounded and
            //    retried: a busy UI thread delays the start, it does not fail the launch.
            WriteState(o, "starting", "waiting_window");
            var win = WaitForWindow(gui, 60);
            ui = new UiSession(win);
            Say($"main window ready ({(sw.Elapsed - pStart).TotalSeconds:N0}s)");
            if (!Retry(ui.SelectStabilityTab, 10, 500, "selecting the Stability Test tab")) throw new InvalidOperationException("could not select the Stability Test tab");
            WriteState(o, "starting", "pressing_start");
            Uia.Element? start = null;
            deadline = DateTime.UtcNow.AddSeconds(15);
            string lastStartError = "";
            while (start is null)
            {
                try { start = ui.FindStartButton(); lastStartError = ""; }
                catch (UiaFailure f) { lastStartError = $" ({f})"; }
                if (start is null && DateTime.UtcNow > deadline)
                {
                    string shown;
                    try { shown = string.Join(" | ", ui.ReadPanel().Where(t => t.Length < 60).Take(12)); }
                    catch (UiaFailure f) { shown = $"(the panel is unreadable: {f})"; }
                    throw new InvalidOperationException("no enabled START button found; on-screen texts: " + shown);
                }
                if (start is null) Thread.Sleep(300);
            }
            var runSw = Stopwatch.StartNew();
            if (!Retry(() => { ui.PressStart(start); return true; }, 3, 500, "pressing START")) throw new InvalidOperationException("START could not be pressed (UI Automation gave no answer)");
            Say("START pressed");
            WriteState(o, "running", "watching");

            // 4. watch the run. RunWatcher never takes an unreadable status panel for the end of
            //    the run: under CPU load OCCT's UI thread starves and UI Automation calls block
            //    or fail, while the test itself runs on. Only a readable final status, the process
            //    exiting, a stop request or the timeout end it.
            var spec = new RunSpec { Schedule = schedule, RunTimeout = runTimeout, StartWindowSeconds = Engine.Ready is null ? 45 : 30, TestType = TestTypeOf(json) };
            var outcome = RunWatcher.Watch(ui, new GuiView(gui), spec, new LoopControl(o, runSw), Say,
                (st, ph, el, tot, err, txt, msg) => WriteState(o, st, ph, el, tot, err, statusText: txt, message: msg));
            int exit = outcome.Exit, errors = outcome.Errors;
            string? endStatus = outcome.EndStatus, lastClock = outcome.Clock, failure = outcome.Failure;
            if (outcome.ResultUnknown) Say("RESULT UNKNOWN: the status panel stayed unreadable to the end, so no result is claimed");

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
                    ui.Close();
                    if (!gui.WaitForExit(3000)) gui.CloseMainWindow();
                }
                catch { try { gui.CloseMainWindow(); } catch { } }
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

    // what RunWatcher sees of the GUI process and of time / stop requests
    sealed class GuiView(Process gui) : IGui
    {
        public bool HasExited { get { gui.Refresh(); return gui.HasExited; } }
    }
    sealed class LoopControl(Options o, Stopwatch runSw) : ILoop
    {
        public bool StopRequested => StopFlag(o);
        public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
        public TimeSpan Elapsed => runSw.Elapsed;
    }
}
