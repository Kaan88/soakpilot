// Fakes for RunWatcher: a UI Automation layer that can throw, block or go silent, a GUI process
// that can exit, and a clock that advances on Sleep.

sealed class FakeLoop : ILoop
{
    public TimeSpan Elapsed { get; private set; }
    public bool StopRequested { get; private set; }
    public double? StopAt, ExitAt;
    public Action? GuiExit;
    public readonly List<double> Sleeps = new();
    public void Sleep(int milliseconds)
    {
        Sleeps.Add(milliseconds);
        Elapsed += TimeSpan.FromMilliseconds(milliseconds);
        if (StopAt is { } s && Elapsed.TotalSeconds >= s) StopRequested = true;
        if (ExitAt is { } e && Elapsed.TotalSeconds >= e) GuiExit?.Invoke();
    }
}

sealed class FakeGui : IGui
{
    public bool HasExited { get; set; }
}

sealed class FakeUi(FakeLoop loop) : IRunUi
{
    public Func<double, List<string>?> Panel = _ => new();
    public Func<double, UiaFailure?> Fail = _ => null;          // a failure at this elapsed second
    public bool Busy { get; set; }
    public bool NagDialogVisible => false;
    public bool LicenceDialogVisible => LicenceAt is { } la && loop.Elapsed.TotalSeconds >= la;
    public double? LicenceAt;
    public int Reads; public readonly List<double> PressTimes = new();

    public List<string> ReadPanel()
    {
        Reads++;
        var t = loop.Elapsed.TotalSeconds;
        if (Fail(t) is { } f) throw f;
        return Panel(t) ?? new List<string>();
    }
    public string? PressNagStart(bool dialogTextSeen) { PressTimes.Add(loop.Elapsed.TotalSeconds); return null; }
}

static class Texts
{
    // what the status panel shows while a test runs and when it has ended
    public static string Hms(TimeSpan t) => t.ToString(@"hh\:mm\:ss");
    public static List<string> Running(int elapsed, int total, string test = "CPU") => new() { $"{test} - Started", "Schedule - Started", Hms(TimeSpan.FromSeconds(elapsed)), Hms(TimeSpan.FromSeconds(total)) };
    public static List<string> Completed(int total) => new() { "Schedule - Completed", "No errors detected", Hms(TimeSpan.FromMinutes(total)), Hms(TimeSpan.FromMinutes(total)) };
    public static UiaFailure EventError(double _) => new("An event was unable to invoke any of the subscribers", unchecked((int)0x80040201), false);
    public static UiaFailure Blocked(double _) => new("reading the status panel: no answer within 8 s", 0, true);
}
