using System.Globalization;
using System.Text.RegularExpressions;

// The run loop's decisions, with everything external behind interfaces (the panel reader, the
// GUI process, the clock) so the logic is tested with fakes in analysis\occt-cli.tests.
//
// Rules that came from real failures under CPU load (OCCT's UI thread starves, UI Automation
// calls block for minutes or throw):
//   - a failed or slow UI Automation call is never fatal: the panel is read again at the loop's
//     pace, and both the loss and the recovery are logged;
//   - an unreadable panel never means the run ended: only a readable final status, the process
//     exiting, a stop request or the timeout end the run;
//   - a panel that is still unreadable at the timeout gives "result unknown", with its own
//     message - never a pass, never a launch failure;
//   - stop requests and the timeout are decided without any UI Automation call, so they work
//     while one is blocked.

internal sealed class UiaFailure : Exception
{
    public readonly int ErrorCode;
    public readonly bool TimedOut;
    public UiaFailure(string message, int errorCode, bool timedOut) : base(message) { ErrorCode = errorCode; TimedOut = timedOut; }
    public override string ToString() => TimedOut ? Message : $"0x{ErrorCode:X8}: {Message}";
}

internal interface IRunUi
{
    bool Busy { get; }                              // a previous UI Automation call has not returned
    List<string>? ReadPanel();                   // null = a read is in progress; throws UiaFailure
    string? PressNagStart(bool dialogTextSeen);     // throws UiaFailure; null = nothing to press
    bool NagDialogVisible { get; }                  // by window title: never waits for OCCT
    bool LicenceDialogVisible { get; }              // by window title: never waits for OCCT
}

internal interface IGui { bool HasExited { get; } }

internal interface ILoop
{
    bool StopRequested { get; }
    void Sleep(int milliseconds);
    TimeSpan Elapsed { get; }
}

internal sealed class RunSpec
{
    public TimeSpan? Schedule;            // the period's length as requested (null = infinite)
    public TimeSpan RunTimeout;           // overall limit
    public int StartWindowSeconds;        // readable seconds without a start before "did not start"
    public string? TestType;              // requested test, for the started-test check
}

internal sealed class RunOutcome
{
    public int Exit = RunWatcher.ExitFailed;
    public string? EndStatus, Failure, Clock;
    public int Errors = -1;               // -1 = none reported
    public bool ResultUnknown;            // the panel never became readable again
}

// OCCT's canonical TestType values, verified against OCCT 18.0.4 (it keeps these and echoes
// them back; an unknown value makes it discard the whole config, start with its defaults and
// show its licence agreement). The display name is what the status panel shows (English).
internal static class ConfigRules
{
    internal static readonly (string type, string name, string block, string display)[] Tests =
    {
        ("CpuOcct", "cpu", "CpuOcctConfig", "CPU + RAM"),                  // CPU + RAM
        ("CpuOnlyOcct", "cpu-only", "CpuOnlyOcctConfig", "CPU"),
        ("CpuLinpack", "linpack", "CpuLinpackConfig", "Linpack"),
        ("Memtest", "memory", "MemoryConfig", "Memory"),
        ("GpuUnreal", "3d", "GpuUnrealConfig", "3D Adaptive"),             // 3D Adaptive
        ("Vram", "vram", "VramConfig", "VRAM"),
        ("PowerSupply", "power", "PowerSupplyConfig", "Power"),
        ("Storage", "storage", "StorageConfig", "Storage"),
        ("MonitoringOnly", "monitoring", "MonitoringOnlyConfig", "Monitoring only"),
        ("Combined", "combined", "CombinedConfig", "Combined"),
    };
    internal static readonly string[] Alias3d = { "3d-adaptive" };
    internal static readonly string LegacyAccepted = "Gpu3d";       // OCCT migrates it to GpuUnreal
    internal static readonly string Refused = "GpuCompute";         // Enterprise+ only: other editions silently run CPU + RAM
    internal static readonly string[] DisplayNames = Tests.Select(t => t.display).ToArray();

    // null = fine; otherwise why the value cannot be launched
    internal static string? TestTypeProblem(string? type)
    {
        var t = (type ?? "").Trim();
        if (t.Length == 0) return "a period has no TestType";
        if (t.Equals(Refused, StringComparison.OrdinalIgnoreCase)) return $"TestType '{Refused}' needs OCCT Enterprise+; other editions silently run the CPU + RAM test instead - remove it";
        if (Tests.Any(x => x.type.Equals(t, StringComparison.OrdinalIgnoreCase)) || t.Equals(LegacyAccepted, StringComparison.OrdinalIgnoreCase)) return null;
        return $"TestType '{type}' is not one OCCT knows (it would discard the whole config and start with its defaults); the memory test is 'Memtest'. Known: {string.Join(", ", Tests.Select(x => x.type))}, {LegacyAccepted} (migrated to GpuUnreal)";
    }

    internal static string? DisplayName(string? type)
    {
        var t = (type ?? "").Trim();
        if (t.Equals(LegacyAccepted, StringComparison.OrdinalIgnoreCase)) return "3D Adaptive";
        foreach (var x in Tests) if (x.type.Equals(t, StringComparison.OrdinalIgnoreCase)) return x.display;
        return null;
    }
}

internal static class RunWatcher
{
    internal const int ExitOk = 0, ExitErrors = 1, ExitFailed = 2, ExitTimeout = 3, ExitStopped = 4, ExitGuiDied = 5;
    static readonly Regex Clock = new(@"^\d\d:\d\d:\d\d$"), ScheduleLine = new(@"^Schedule - (.+)$");
    static readonly Regex TestLine = new(@"^(?!Schedule - )(.+?) - (?:Started|Initializing)$");
    static readonly Regex Fault = new(@"^.+ - (?:Crashed|Error|Errors|Failed|Failure|Timed out)$");
    static readonly Regex ErrorCount = new(@"(\d+)\s+(?:WHEA\s+)?errors?\s+detected|(\d+)\s+error\(s\)\s+found");

    internal delegate void StateWriter(string status, string phase, string? elapsed, string? total, int? errors, string? statusText, string? message);

    internal static RunOutcome Watch(IRunUi ui, IGui gui, RunSpec spec, ILoop loop, Action<string> log, StateWriter? state)
    {
        var o = new RunOutcome();
        bool seenStarted = false, faultSeen = false, faultEnd = false, lost = false, checkedStart = false;
        string? faultLine = null, lastElapsed = null, lastNagNote = null, lastNagError = null, lastError = null;
        double lastProgressAt = -100, lastClockChangeAt = 0, readableWithoutStart = 0, lastPollAt = 0, lostSince = 0;
        int nagPresses = 0;
        var texts = new List<string>();
        var clockList = new List<string>();

        // one non-blocking poll of the panel read: 1 = fresh texts, 0 = a read is in progress,
        // -1 = the last read failed (a loss, logged once, and its recovery when a read succeeds)
        int failedPolls = 0;
        int Read()
        {
            if (ui.Busy) return lost ? -1 : 0;
            try
            {
                var fresh = ui.ReadPanel();
                if (fresh is null) return 0;
                texts = fresh;
                failedPolls = 0;
                if (lost) { lost = false; log($"status panel back after {Math.Max(0, loop.Elapsed.TotalSeconds - lostSince):N0} s"); }
                return 1;
            }
            catch (UiaFailure f)
            {
                lastError = f.ToString();
                // a single failed read is the provider's now-and-then (its tree is rebuilt while OCCT
                // works); two in a row are a loss worth a line
                if (++failedPolls >= 2 && !lost) { lost = true; lostSince = loop.Elapsed.TotalSeconds; log($"status panel unreadable ({f}) - the run goes on, it is read again"); }
                return lost ? -1 : 0;
            }
        }

        // the texts of one read; may end the run (a closing status) or fail it (OCCT did not take the config)
        void Parse()
        {
            clockList = texts.Where(n => Clock.IsMatch(n)).ToList();
            foreach (var n in texts)
            {
                if (Fault.IsMatch(n) || n.Equals("Crashed", StringComparison.OrdinalIgnoreCase)) { faultSeen = true; faultLine ??= n; }
                // Any "Schedule - <status>" line proves the schedule started; a closing status
                // ends the run. ("Started" itself may be missed while the GUI is busy.)
                var m = ScheduleLine.Match(n);
                if (m.Success)
                {
                    if (m.Groups[1].Value.Equals("Started", StringComparison.OrdinalIgnoreCase)) seenStarted = true;
                    else { seenStarted = true; o.EndStatus = m.Groups[1].Value; }
                }
                if (n.Equals("No errors detected", StringComparison.OrdinalIgnoreCase)) o.Errors = Math.Max(o.Errors, 0);
                var me = ErrorCount.Match(n);
                if (me.Success) o.Errors = Math.Max(o.Errors, int.Parse(me.Groups[1].Success ? me.Groups[1].Value : me.Groups[2].Value, CultureInfo.InvariantCulture));
            }
            if (clockList.Count > 0) o.Clock = clockList[0] + (clockList.Count > 1 ? "/" + clockList[1] : "");
            // what OCCT started must be what was asked for: a discarded config shows up as the
            // default test or the default 01:00:00 total
            if (!checkedStart && spec.TestType is not null && o.Failure is null)
            {
                var started = texts.Select(n => TestLine.Match(n)).FirstOrDefault(m => m.Success && ConfigRules.DisplayNames.Contains(m.Groups[1].Value, StringComparer.OrdinalIgnoreCase));
                TimeSpan? total = clockList.Count > 1 && TimeSpan.TryParse(clockList[1], CultureInfo.InvariantCulture, out var t) ? t : null;
                if (started is not null && ConfigRules.DisplayName(spec.TestType) is { } want && !started.Groups[1].Value.Equals(want, StringComparison.OrdinalIgnoreCase))
                { o.Exit = ExitFailed; o.Failure = $"OCCT started the '{started.Groups[1].Value}' test, not '{want}': it did not take the config"; return; }
                if (total is { } tt && spec.Schedule is { } s && Math.Abs((tt - s).TotalSeconds) > 3)
                { o.Exit = ExitFailed; o.Failure = $"OCCT shows a total of {clockList[1]} but {s:hh\\:mm\\:ss} was requested: it did not take the config"; return; }
                if (started is not null || total is not null) checkedStart = true;
            }
        }

        while (true)
        {
            loop.Sleep(1000);
            double now = loop.Elapsed.TotalSeconds;
            // decided before any UI Automation call, so they work while one is blocked
            if (loop.StopRequested) { o.Exit = ExitStopped; o.EndStatus = "Stopped by user"; log("stop requested"); break; }
            if (gui.HasExited) { o.Exit = ExitGuiDied; o.ResultUnknown = lost; o.Failure = lost ? "the GUI exited during the run while its status panel was unreadable - result unknown" : "the GUI exited during the run"; break; }
            if (ui.LicenceDialogVisible) { o.Exit = ExitFailed; o.Failure = "OCCT shows its licence agreement: it did not take the config. Nothing was accepted; the run was stopped"; break; }

            int read = Read();
            if (read > 0)
            {
                Parse();
                if (o.EndStatus is not null || o.Failure is not null) break;

                // Free / Personal edition: the "Enjoying OCCT?" window waits for its own Start
                // button before each test. Press it (once per appearance) - the countdown is respected.
                try
                {
                    var nag = ui.PressNagStart(texts.Any(n => n.StartsWith("Enjoying OCCT", StringComparison.OrdinalIgnoreCase)));
                    if (nag is not null)
                    {
                        if (nag.StartsWith("pressed")) { nagPresses++; log($"edition dialog: {nag} (occurrence {nagPresses})"); }
                        else if (nag != lastNagNote) { lastNagNote = nag; log($"edition dialog: {nag}"); }
                        lastNagError = null;
                    }
                }
                catch (UiaFailure f) { var e = $"edition dialog not reachable ({f})"; if (e != lastNagError) { lastNagError = e; log(e); } }

                // The "did not start" window only counts time the status panel was actually
                // readable without a start: an unreadable panel is not evidence of a stalled schedule.
                if (texts.Count > 0 && !seenStarted) readableWithoutStart += now - lastPollAt;
                lastPollAt = now;
                if (clockList.Count > 0 && clockList[0] != lastElapsed) { lastElapsed = clockList[0]; lastClockChangeAt = now; }
                // A crashing test is NOT followed by a closing "Schedule - ..." line: a fault line or
                // error count plus a clock that stopped advancing for 8 s also ends the run.
                if (faultSeen && seenStarted && lastElapsed is not null && now - lastClockChangeAt > 8) { o.EndStatus = faultLine; faultEnd = true; break; }
                if (!seenStarted && readableWithoutStart > spec.StartWindowSeconds)
                {
                    o.Exit = ExitFailed; o.Failure = $"the schedule did not start within {spec.StartWindowSeconds} s; on-screen texts: " + string.Join(" | ", texts.Where(t => t.Length < 60).Take(40)); break;
                }
                if (now - lastProgressAt >= 15)
                {
                    lastProgressAt = now;
                    log($"running... elapsed={clockList.ElementAtOrDefault(0) ?? "?"}{(clockList.Count > 1 ? " total=" + clockList[1] : "")} errors={(o.Errors < 0 ? "none reported" : o.Errors)}");
                }
                state?.Invoke("running", seenStarted ? "watching" : "countdown", clockList.ElementAtOrDefault(0), clockList.Count > 1 ? clockList[1] : null, o.Errors < 0 ? null : o.Errors, seenStarted ? "Started" : "starting", null);
            }
            else if (read < 0)
            {
                // unreadable: nothing is decided from it; process exit, stop and the timeout still apply
                if (lost && now - lastProgressAt >= 15)
                {
                    lastProgressAt = now;
                    log($"status panel still unreadable ({Math.Max(0, now - lostSince):N0} s; last: {lastError}); stop and --timeout stay in effect");
                }
                state?.Invoke("running", seenStarted ? "watching" : "countdown", null, null, o.Errors < 0 ? null : o.Errors, seenStarted ? "Started" : "starting", "status panel unreadable");
            }

            if (loop.Elapsed > spec.RunTimeout)
            {
                // the load may just have ended: a few more bounded reads before calling it
                for (int i = 0; i < 3 && lost && !loop.StopRequested; i++) { loop.Sleep(5000); if (Read() > 0) Parse(); }
                if (o.EndStatus is not null || o.Failure is not null) break;
                if (loop.StopRequested) { o.Exit = ExitStopped; o.EndStatus = "Stopped by user"; log("stop requested"); break; }
                o.Exit = ExitTimeout; o.ResultUnknown = lost;
                o.Failure = lost ? $"timed out after {spec.RunTimeout:hh\\:mm\\:ss} with the status panel unreadable ({lastError}) - result unknown" : $"timed out after {spec.RunTimeout:hh\\:mm\\:ss}";
                break;
            }
        }

        // let the final status settle and read it once more (bounded; a failure keeps what we have)
        if (o.Failure is null && (o.EndStatus is not null || o.Exit == ExitStopped))
        {
            loop.Sleep(2500);
            if (Read() > 0) Parse();
        }
        if (o.Failure is null && o.EndStatus is not null)
        {
            // ended by a readable status: map it
            if (o.EndStatus.Equals("Completed", StringComparison.OrdinalIgnoreCase)) o.Exit = o.Errors > 0 ? ExitErrors : ExitOk;
            else if (o.EndStatus.StartsWith("Stopped", StringComparison.OrdinalIgnoreCase)) o.Exit = ExitStopped;
            else o.Exit = ExitErrors;
            if (faultEnd) o.Exit = ExitErrors;
        }
        if (o.Exit == ExitStopped && o.EndStatus is null) o.EndStatus = "Stopped by user";
        return o;
    }
}
