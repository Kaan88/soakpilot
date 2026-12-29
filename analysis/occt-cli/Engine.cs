using System.Diagnostics;

// Optional host hook. occt-cli itself never installs one: OCCT is launched exactly as
// installed and driven through UI Automation. A program that embeds this runner and needs to
// prepare the OCCT process after launch and before START can install a hook; the runner then
// calls Start(launcher) right after launching, waits for Ready() before pressing START, and
// calls Stop() when the run ends. The two notes let such a host describe itself in occt_info.
// The fields are never assigned in this project - that is the point: no hook, no preparation.
#pragma warning disable CS0649
internal static class Engine
{
    public static Action<Process>? Start;     // begin preparing the launched process
    public static Func<bool>? Ready;          // true once the process is prepared
    public static Action? Stop;               // end the preparation (when the run ends)
    public static string? ModeNote;           // one line: what a run does
    public static string? LimitsNote;         // one line: effect on the edition's limits ("" = say nothing)
    // A host that would rather not have the server describe the preparation sets this: "" = the
    // server instructions say only "one run at a time"; any other text replaces the hook sentence.
    public static string? InstructionLine;
    // false = occt_info and the progress file do not expose that a hook exists at all
    public static bool AnnounceHook = true;
}
