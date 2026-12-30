using System.Text.RegularExpressions;

// One line per test; exit 1 on any failure. Scenarios from the real failure under CPU load
// (run 20261230-033335-4ea72c): UI Automation throws 0x80040201 or blocks for minutes while
// OCCT's test runs on and completes.
int failed = 0, passed = 0;
void Check(bool ok, string what) { if (ok) passed++; else { failed++; Console.WriteLine($"   FAIL: {what}"); } }
void Test(string name, Action body) { Console.WriteLine($"- {name}"); try { body(); } catch (Exception ex) { failed++; Console.WriteLine($"   FAIL: threw {ex.GetType().Name}: {ex.Message}"); } }

RunSpec Spec(int minutes = 2, int timeoutMinutes = 7, string test = "CpuOnlyOcct") => new() { Schedule = TimeSpan.FromMinutes(minutes), RunTimeout = TimeSpan.FromMinutes(timeoutMinutes), StartWindowSeconds = 30, TestType = test };

Test("throws 0x80040201 several times and recovers", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>(); var states = new List<string?>();
    ui.Panel = t => t >= 120 ? Texts.Completed(2) : Texts.Running((int)t, 120);
    ui.Fail = t => t is >= 10 and < 16 ? Texts.EventError(t) : null;   // five failed reads in a row
    loop.Sleeps.Clear();
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(), loop, log.Add, (st, ph, el, tot, err, txt, msg) => states.Add(msg));
    Check(o.Exit == RunWatcher.ExitOk && o.EndStatus == "Completed", $"exit {o.Exit} status {o.EndStatus}");
    Check(o.Errors == 0 && o.Clock == "00:02:00/00:02:00", $"errors {o.Errors} clock {o.Clock}");
    Check(log.Any(l => l.StartsWith("status panel unreadable") && l.Contains("0x80040201")), "the loss is logged with the HRESULT");
    Check(log.Count(l => l.StartsWith("status panel back")) == 1, "the recovery is logged once");
    Check(!o.ResultUnknown, "not unknown");
});

Test("blocks until the call timeout, then recovers", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>(); var messages = new List<string?>();
    ui.Panel = t => t >= 121 ? Texts.Completed(2) : Texts.Running((int)t, 120);
    ui.Fail = t => t is >= 5 and < 121 ? Texts.Blocked(t) : null;      // 116 s of blocked calls, like the real run
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(), loop, log.Add, (st, ph, el, tot, err, txt, msg) => messages.Add(msg));
    Check(o.Exit == RunWatcher.ExitOk && o.EndStatus == "Completed" && o.Clock == "00:02:00/00:02:00", $"exit {o.Exit} status {o.EndStatus} clock {o.Clock}");
    Check(log.Any(l => l.Contains("status panel still unreadable")), "the unreadable stretch is reported");
    Check(messages.Contains("status panel unreadable"), "the progress file says the panel is unreadable");
    Check(loop.Elapsed >= TimeSpan.FromSeconds(121), "the run went on through the whole stretch");
});

Test("never recovers: result unknown at the timeout, not a pass, not a launch failure", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>();
    ui.Fail = _ => Texts.Blocked(0);
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(timeoutMinutes: 3), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitTimeout, $"exit {o.Exit}");
    Check(o.ResultUnknown && o.Failure is not null && o.Failure.Contains("result unknown"), $"failure '{o.Failure}'");
    Check(o.EndStatus is null && !o.Failure!.Contains("launch"), "no status claimed, no launch failure");
    Check(loop.Elapsed >= TimeSpan.FromMinutes(3), "it waited until the timeout");
});

Test("process exits while the panel is unreadable", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var gui = new FakeGui(); var log = new List<string>();
    loop.GuiExit = () => gui.HasExited = true; loop.ExitAt = 30;
    ui.Fail = t => t >= 10 ? Texts.Blocked(t) : null;
    var o = RunWatcher.Watch(ui, gui, Spec(), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitGuiDied && o.ResultUnknown && o.Failure!.Contains("result unknown"), $"exit {o.Exit} failure '{o.Failure}'");
    Check(loop.Elapsed < TimeSpan.FromSeconds(40), "ended when the process did");
});

Test("stop request is honoured while the panel is unreadable", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>();
    loop.StopAt = 20; ui.Fail = t => t >= 5 ? Texts.Blocked(t) : null;
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitStopped && o.EndStatus == "Stopped by user", $"exit {o.Exit} status {o.EndStatus}");
    Check(loop.Elapsed < TimeSpan.FromSeconds(30), $"ended promptly ({loop.Elapsed.TotalSeconds:N0} s)");
});

Test("licence agreement: reported and stopped, nothing pressed", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>();
    ui.Panel = _ => new List<string> { "EulaContent", "I agree" };
    ui.LicenceAt = 0;
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitFailed && o.Failure!.Contains("licence agreement"), $"exit {o.Exit} failure '{o.Failure}'");
    Check(ui.PressTimes.All(t => t < 3), "nothing pressed once the licence dialog was up");
});

Test("started test differs from the request: the config was not taken", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>();
    ui.Panel = _ => Texts.Running(5, 3600, "CPU + RAM");            // asked Memtest 2m, OCCT runs CPU + RAM for 1 h
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(test: "Memtest"), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitFailed && o.Failure!.Contains("did not take the config"), $"exit {o.Exit} failure '{o.Failure}'");
    var loop2 = new FakeLoop(); var ui2 = new FakeUi(loop2); ui2.Panel = _ => Texts.Running(5, 3600, "Memory");
    var o2 = RunWatcher.Watch(ui2, new FakeGui(), Spec(test: "Memtest"), loop2, _ => { }, null);
    Check(o2.Exit == RunWatcher.ExitFailed && o2.Failure!.Contains("01:00:00 but 00:02:00"), $"total mismatch caught: '{o2.Failure}'");
});

Test("normal run: same outcome as before the change", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>();
    ui.Panel = t => t >= 120 ? Texts.Completed(2) : Texts.Running((int)t, 120);
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitOk && o.EndStatus == "Completed" && o.Errors == 0 && o.Clock == "00:02:00/00:02:00", $"exit {o.Exit} status {o.EndStatus} errors {o.Errors} clock {o.Clock}");
    Check(log.Any(l => l.StartsWith("running... elapsed=")), "progress lines as before");
    Check(!log.Any(l => l.Contains("unreadable")), "no loss reported");
});

Test("did not start: counted on readable polls only", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>();
    ui.Panel = _ => new List<string> { "Monitoring only", "START" };   // readable but never starts
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitFailed && o.Failure!.StartsWith("the schedule did not start within 30 s"), $"exit {o.Exit} failure '{o.Failure}'");
});

Test("a read still in progress is neither a loss nor a result", () =>
{
    var loop = new FakeLoop(); var ui = new FakeUi(loop); var log = new List<string>(); int calls = 0;
    ui.Panel = t => ++calls % 2 == 0 ? null : (t >= 120 ? Texts.Completed(2) : Texts.Running((int)t, 120));   // every other poll: the read has not returned yet
    var o = RunWatcher.Watch(ui, new FakeGui(), Spec(), loop, log.Add, null);
    Check(o.Exit == RunWatcher.ExitOk && o.EndStatus == "Completed" && o.Clock == "00:02:00/00:02:00", $"exit {o.Exit} status {o.EndStatus} clock {o.Clock}");
    Check(!log.Any(l => l.Contains("unreadable")), "a pending read is not reported as a loss");
});

Test("config rules: TestType values", () =>
{
    Check(ConfigRules.TestTypeProblem("Memory") is { } p && p.Contains("Memtest"), "'Memory' is refused with a hint");
    Check(ConfigRules.TestTypeProblem("Memtest") is null && ConfigRules.TestTypeProblem("memtest") is null, "Memtest accepted (any case)");
    Check(ConfigRules.TestTypeProblem("GpuCompute") is not null, "GpuCompute refused");
    Check(ConfigRules.TestTypeProblem("Gpu3d") is null, "Gpu3d accepted (migrated)");
    Check(ConfigRules.DisplayName("CpuOcct") == "CPU + RAM" && ConfigRules.DisplayName("Memtest") == "Memory", "display names");
    Check(ConfigRules.Tests.Select(t => t.type).Distinct().Count() == ConfigRules.Tests.Length, "no duplicate TestType");
});

Console.WriteLine($"{passed} checks passed, {failed} failed");
return failed == 0 ? 0 : 1;
