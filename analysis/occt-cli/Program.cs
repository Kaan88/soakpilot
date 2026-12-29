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
        Console.Error.WriteLine($"{Brand.Name}: run OCCT stability schedules unattended.");
        Console.Error.WriteLine($"Usage: {Brand.Name} cli --config <OCCT.config.json> [options]   see '{Brand.Name} cli --help'");
        Console.Error.WriteLine($"       {Brand.Name} mcp                                                       MCP server over stdio");
        return 2;
    }
}
