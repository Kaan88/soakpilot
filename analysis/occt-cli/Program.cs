using System.Diagnostics;
using System.IO;
using System.Text;

// occt-cli: run OCCT stability schedules unattended ("cli") and expose the runner as an
// MCP server ("mcp"). OCCT is driven through Windows UI Automation only; nothing here
// attaches to, patches or modifies OCCT. Entry point plus the process/log helpers the
// runner and the MCP server use.
internal static class Program
{
    static StreamWriter? _log;
    internal static volatile bool StopRequested;
    static readonly string Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "";

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint GetConsoleProcessList(uint[] processList, uint count);

    // true when started by double-click: this process is the only one attached to the console,
    // so the window would close the moment the tool exits
    static bool ConsoleOwnedOnlyByThisProcess()
    {
        try { return GetConsoleProcessList(new uint[8], 8) == 1; } catch { return false; }
    }

    // Always logged (to the file only): command-line events.
    internal static void LogFile(string msg) => LogCore(msg, console: false);

    static void LogCore(string msg, bool console)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {msg}";
        if (console) Console.WriteLine(line);
        _log?.WriteLine(line);
        _log?.Flush();
    }

    internal static void OpenLog(string path)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); _log = new StreamWriter(path, append: true) { AutoFlush = true }; } catch { }
    }

    // Starts the stock OCCT launcher (OCCT.exe) from its own folder.
    internal static Process LaunchOcct(string full)
    {
        var p = Process.Start(new ProcessStartInfo(full) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(full)! });
        LogFile($"launched {Path.GetFileName(full)} (pid {(p?.Id.ToString() ?? "?")})");
        return p!;
    }

    [STAThread]   // UI Automation clients are meant to run on an STA thread
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("cli", StringComparison.OrdinalIgnoreCase))
            return Cli.Run(args.Skip(1).ToArray());
        if (args.Length > 0 && args[0].Equals("mcp", StringComparison.OrdinalIgnoreCase))
            return Mcp.Run(args.Skip(1).ToArray());
        Console.WriteLine($"{Brand.Name} {Version} - runs OCCT stability tests unattended. Unofficial: not affiliated with OCBASE; never patches or modifies OCCT.");
        Console.WriteLine();
        Console.WriteLine("This is a command-line tool: it needs a schedule exported from OCCT.");
        Console.WriteLine();
        var dir = AppContext.BaseDirectory;
        bool hasOcct = File.Exists(Path.Combine(dir, "OCCT.exe")), hasLic = File.Exists(Path.Combine(dir, "license.okl"));
        var ownConfig = Path.Combine(dir, "OCCT.config.json");
        Console.WriteLine($"1. Keep {Brand.Name}.exe and its .dll files beside OCCT.exe.   OCCT.exe: {(hasOcct ? "found" : "NOT found")}, license.okl (paid editions only): {(hasLic ? "found" : "none")}");
        Console.WriteLine($"2. In OCCT (Stability Test tab): set up the test and export OCCT.config.json{(File.Exists(ownConfig) ? " - OCCT's own saved schedule is right here: " + ownConfig : "")}.");
        Console.WriteLine($"3. Run it from a terminal, e.g.");
        Console.WriteLine($"     {Brand.Name}.exe cli --config \"{(File.Exists(ownConfig) ? ownConfig : "C:\\path\\OCCT.config.json")}\"");
        Console.WriteLine($"   Options (test, duration, timeout, ...): {Brand.Name}.exe cli --help");
        Console.WriteLine($"For AI clients: {Brand.Name}.exe mcp");
        Console.WriteLine();
        if (ConsoleOwnedOnlyByThisProcess())
        {
            Console.WriteLine("Press any key to close.");
            try { Console.ReadKey(true); } catch { }
        }
        return 2;
    }
}
