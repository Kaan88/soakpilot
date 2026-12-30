using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// occt-cli mcp: a Model Context Protocol server over stdio (JSON-RPC 2.0, one JSON
// object per line). Exposes the runner as tools: describe a config, start a run,
// poll it, wait for it, stop it, list runs.
//
// The server itself needs no elevation. Each run is a separate "cli" process - elevated
// when the server is not (OCCT's GUI runs elevated; a medium-integrity UI Automation
// client cannot drive it) - and its progress is read from the state file it writes.
// Nothing here modifies OCCT: the runner only presses buttons and reads the status panel.
internal static class Mcp
{
    const string ProtocolVersion = "2025-06-18";
    static readonly string RunsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "occt-cli", "runs");
    static readonly Dictionary<string, (string title, string description, JsonObject schema, Func<JsonObject, (string text, JsonObject data)> impl)> Tools = new();
    static readonly object Gate = new();

    // What a run does. occt-cli itself never touches OCCT. (A hosting tool that installed the
    // Engine hook describes itself through Engine.ModeNote / Engine.LimitsNote.)
    static readonly string ModeLine = "cli + mcp; never patches or modifies OCCT - the edition's own limits apply";
    static readonly string InstructionLine = Engine.InstructionLine is { } custom
        ? (custom.Length == 0 ? "One run at a time." : "One run at a time. " + custom)
        : Engine.ModeNote is null
            ? "One run at a time. This server never patches or modifies OCCT; the edition's own limits apply."
            : "One run at a time. Each run prepares OCCT through a host hook while it starts (" + Engine.ModeNote + ").";

    public static int Run(string[] args)
    {
        RegisterTools();
        if (args.Any(a => a is "-h" or "--help"))
        {
            Console.WriteLine($"{Brand.Name} mcp - Model Context Protocol server over stdio.{Environment.NewLine}MCP client setting: command = {Path.GetFileName(Environment.ProcessPath)}, args = [\"mcp\"]");
            return 0;
        }
        Directory.CreateDirectory(RunsDir);
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        Err($"{Brand.Name} mcp ready (pid {Environment.ProcessId}, admin={IsAdmin()}, runs={RunsDir})");
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            JsonObject? msg = null;
            try { msg = JsonNode.Parse(line) as JsonObject; } catch { }
            if (msg is null) { Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = RpcError(-32700, "parse error") }); continue; }
            var method = msg["method"]?.GetValue<string>();
            var id = msg["id"];
            if (id is null) continue;                       // notification: initialized, cancelled, ...
            var parms = msg["params"] as JsonObject ?? new JsonObject();
            if (method is null) { Write(Err(id, -32600, "invalid request: missing method")); continue; }
            try
            {
                switch (method)
                {
                    case "initialize": Write(Ok(id, Initialize(parms))); break;
                    case "ping": Write(Ok(id, new JsonObject())); break;
                    case "tools/list": Write(Ok(id, new JsonObject { ["tools"] = new JsonArray(Tools.Select(kv => (JsonNode?)ToolJson(kv.Key, kv.Value)).ToArray()) })); break;
                    case "tools/call":
                        var name = parms["name"]?.GetValue<string>();
                        if (name is null || !Tools.TryGetValue(name, out var tool))
                        {
                            var nf = new JsonObject { ["error"] = $"unknown tool '{name}'", ["available"] = new JsonArray(Tools.Keys.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()) };
                            Write(Ok(id, new JsonObject { ["content"] = Text(Pretty(nf)), ["isError"] = true, ["structuredContent"] = nf }));
                            break;
                        }
                        var (text, data) = tool.impl(parms["arguments"] as JsonObject ?? new JsonObject());
                        Write(Ok(id, new JsonObject { ["content"] = Text(text), ["isError"] = false, ["structuredContent"] = data }));
                        break;
                    default: Write(Err(id, -32601, $"method not found: {method}")); break;
                }
            }
            catch (Exception ex)
            {
                var err = new JsonObject { ["error"] = $"{ex.GetType().Name}: {ex.Message}" };
                Write(Ok(id, new JsonObject { ["content"] = Text(Pretty(err)), ["isError"] = true, ["structuredContent"] = err }));
            }
        }
        return 0;
    }

    // ---- protocol helpers ---------------------------------------------------------

    static void Write(JsonNode n) { lock (Gate) { Console.Out.WriteLine(n.ToJsonString()); Console.Out.Flush(); } }
    static void Err(string s) => Console.Error.WriteLine($"[mcp] {s}");
    static JsonObject Ok(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
    static JsonObject Err(JsonNode id, int code, string message) => new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = RpcError(code, message) };
    static JsonObject RpcError(int code, string message) => new() { ["code"] = code, ["message"] = message };
    static JsonArray Text(string s) => new(new JsonObject { ["type"] = "text", ["text"] = s });
    static string Pretty(JsonNode n) => n.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    static JsonObject Initialize(JsonObject p)
    {
        var requested = p["protocolVersion"]?.GetValue<string>();
        return new JsonObject
        {
            ["protocolVersion"] = requested is null || requested.Length == 0 ? ProtocolVersion : requested,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = Brand.Name + "-mcp", ["version"] = "1.0" },
            ["instructions"] = "Runs OCCT stability tests unattended through the OCCT GUI. Typical flow: occt_describe_config -> occt_start_run -> occt_wait / occt_get_status -> occt_stop_run if needed. " + InstructionLine,
        };
    }

    static JsonObject ToolJson(string name, (string title, string description, JsonObject schema, Func<JsonObject, (string text, JsonObject data)> impl) t)
        => new() { ["name"] = name, ["title"] = t.title, ["description"] = t.description, ["inputSchema"] = t.schema.DeepClone() };

    static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };
    static JsonObject Num(string description) => new() { ["type"] = "number", ["description"] = description };
    static JsonObject Schema(JsonObject props, params string[] required) => new() { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray()) };

    static string? S(JsonObject a, string key) => a[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static double? N(JsonObject a, string key) => a[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    static string Req(JsonObject a, string key) => S(a, key) is { Length: > 0 } s ? s : throw new ArgumentException($"'{key}' is required");

    static bool IsAdmin() => _isAdmin.Value;
    static readonly Lazy<bool> _isAdmin = new(() =>
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    });

    static string Quote(string a) => a.Contains(' ') && !a.StartsWith('"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;

    // ---- run bookkeeping ------------------------------------------------------------

    static JsonObject? ReadState(string file)
    {
        for (int i = 0; i < 3; i++)
        {
            try { return JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
            catch { Thread.Sleep(50); }   // the runner replaces the file atomically; a torn read retries
        }
        return null;
    }

    static bool Alive(int pid)
    {
        try { var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    static (string id, string dir)? Resolve(string? runId)
    {
        if (runId is { Length: > 0 })
        {
            var d = Path.Combine(RunsDir, runId);
            return Directory.Exists(d) ? (runId, d) : null;
        }
        var active = ActiveRun();
        if (active is not null) return (active, Path.Combine(RunsDir, active));
        var latest = Directory.GetDirectories(RunsDir).OrderByDescending(Path.GetFileName).FirstOrDefault();
        return latest is null ? null : (Path.GetFileName(latest), latest);
    }

    static string? ActiveRun()
    {
        foreach (var d in Directory.GetDirectories(RunsDir).OrderByDescending(Path.GetFileName))
        {
            var st = ReadState(Path.Combine(d, "state.json"));
            if (st is null) continue;
            var status = st["status"]?.GetValue<string>();
            var pid = st["pid"]?.GetValue<int>() ?? 0;
            if (status != "finished" && pid != 0 && Alive(pid)) return Path.GetFileName(d);
        }
        return null;
    }

    static (string, JsonObject) StatusOf(string id, string dir, int logLines)
    {
        var file = Path.Combine(dir, "state.json");
        var st = ReadState(file);
        var data = new JsonObject { ["run_id"] = id };
        if (st is null) data["state"] = "no state file yet (the runner has not started writing)";
        else
        {
            data["state"] = st.DeepClone();
            var pid = st["pid"]?.GetValue<int>() ?? 0;
            // "finished" is the runner's last write before it exits; liveness is only meaningful before that
            data["runner_alive"] = st["status"]?.GetValue<string>() == "finished" ? null : Alive(pid);
            data["stop_requested"] = File.Exists(file + ".stop");
        }
        var log = Path.Combine(dir, "run.log");
        if (logLines > 0 && File.Exists(log))
        {
            // the runner holds the log open while it writes: share ReadWrite|Delete, and never
            // let a log-read problem fail the tool
            try
            {
                var lines = ReadShared(log);
                data["log_tail"] = new JsonArray(lines.Skip(Math.Max(0, lines.Length - logLines)).Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
            }
            catch (Exception ex) { data["log_tail_error"] = ex.Message; }
        }
        return (Pretty(data), data);
    }

    static string[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        var list = new List<string>();
        string? l;
        while ((l = sr.ReadLine()) is not null) list.Add(l);
        return list.ToArray();
    }

    // ---- tools ----------------------------------------------------------------------

    static void RegisterTools()
    {
        if (Tools.Count > 0) return;
        Tools["occt_info"] = ("OCCT runner information", "What this server does, where runs are stored, whether a run is active, the installed OCCT version and what a run does to the edition's limits.",
            Schema(new JsonObject()), Info);
        Tools["occt_describe_config"] = ("Describe an OCCT config", "Lists the stability periods (test type, duration, infinite flag, key settings) of an OCCT.config.json without running anything. Unknown TestType values are listed under problems; occt_start_run refuses such a config, because OCCT would discard it and start with its defaults (the memory test's TestType is Memtest).",
            Schema(new JsonObject { ["path"] = Str("Path to an OCCT.config.json exported from the OCCT GUI") }, "path"), DescribeConfig);
        Tools["occt_start_run"] = ("Start a stability run", "Starts an OCCT stability schedule unattended: OCCT opens, START is pressed through UI Automation, the status panel is watched, OCCT is closed at the end. Optional test and duration override every period of the config. " + InstructionLine + " Returns at once with a run id; follow it with occt_wait or occt_get_status.",
            Schema(new JsonObject
            {
                ["config"] = Str("Path to OCCT.config.json (required)"),
                ["duration"] = Str("Override every period's duration: 90s, 30m, 2h, 1:30:00 or infinite (optional)"),
                ["test"] = Str("Set every period's test: cpu, cpu-only, linpack, memory, 3d (3d-adaptive), vram, power, storage, monitoring, combined (optional; the config's own settings block for that test is used. The Enterprise+ GPU compute test is not offered: other editions replace it with the CPU + RAM test)"),
                ["timeout_minutes"] = Num("Give up after this many minutes (optional; default schedule length + 10 min)"),
                ["screenshot"] = Str("PNG path for a picture of the monitoring window at the end (optional)"),
                ["report_dir"] = Str("Folder to copy the report files OCCT writes to (optional)"),
                ["note"] = Str("Free-text note stored with the run (optional)"),
            }, "config"), StartRun);
        Tools["occt_get_status"] = ("Status of a run", "Current state of a run: phase, elapsed/total clock, error count, final exit code, and the last log lines. Defaults to the active or most recent run.",
            Schema(new JsonObject { ["run_id"] = Str("Run id (optional; default: active or latest)"), ["log_lines"] = Num("How many log lines to return (optional, default 15)") }), GetStatus);
        Tools["occt_wait"] = ("Wait for a run", "Blocks until the run finishes or max_seconds pass, then returns its status. Default run: active or latest. Keep max_seconds well inside the client's tool timeout.",
            Schema(new JsonObject { ["run_id"] = Str("Run id (optional)"), ["max_seconds"] = Num("Maximum time to block (optional, default 60, max 300)") }), Wait);
        Tools["occt_stop_run"] = ("Stop a run", "Asks the runner to stop: OCCT is closed politely and the run ends with exit code 4. No effect on a finished run.",
            Schema(new JsonObject { ["run_id"] = Str("Run id (optional; default: active or latest)") }), StopRun);
        Tools["occt_list_runs"] = ("List recent runs", "The most recent runs with their status and exit codes.",
            Schema(new JsonObject()), ListRuns);
    }

    static (string, JsonObject) Info(JsonObject a)
    {
        string? occtVersion = null; string? occtVersionSource = null;
        // The launcher (OCCT.exe) carries no version resource; the GUI it extracts does.
        foreach (var cand in new[] { Path.Combine(AppContext.BaseDirectory, "OCCT.exe"), Path.Combine(Path.GetTempPath(), "OCCT", "Resources", "OCCTGUI.exe") })
        {
            try
            {
                if (!File.Exists(cand)) continue;
                var vi = FileVersionInfo.GetVersionInfo(cand);
                var v = vi.FileVersion is { Length: > 0 } f ? f : vi.ProductVersion is { Length: > 0 } pv ? pv : null;
                if (v is not null) { occtVersion = v; occtVersionSource = cand; break; }
            }
            catch { }
        }
        bool admin = IsAdmin();
        var data = new JsonObject
        {
            ["tool"] = Brand.Name,
            ["mode"] = Engine.ModeNote ?? ModeLine,
            ["engine_hook"] = Engine.Start is not null && Engine.AnnounceHook,
            ["admin"] = admin,
            ["uac_prompt_per_run"] = !admin,
            ["occt_version"] = occtVersion,
            ["occt_version_source"] = occtVersionSource,
            ["runs_dir"] = RunsDir,
            ["active_run"] = ActiveRun(),
            ["exit_codes"] = new JsonObject { ["0"] = "completed, no errors", ["1"] = "errors detected or failed run", ["2"] = "usage or launch failure", ["3"] = "timed out", ["4"] = "stopped by user", ["5"] = "the GUI exited during the run" },
        };
        // what a run does to the edition's limits: the host's words when it has any; the plain
        // runner's facts when there is no hook; nothing at all when the host says nothing
        if (Engine.LimitsNote is { } limits && limits.Length > 0) data["edition_limits"] = new JsonArray(limits);
        else if (Engine.Start is null)
            data["edition_limits"] = new JsonArray(
                "left in place: a 10 second countdown (\"Enjoying OCCT?\") before each test - its Start button is pressed for you once it is enabled",
                "left in place: every period is capped at 01:00:00; infinite is not available",
                "left in place: certificates Silver..Platinum stay locked");
        return (Pretty(data), data);
    }

    // short --test name for a TestType (the type itself when it is not one of the known ones)
    static string TestShortName(string? type)
    {
        foreach (var (name, t, _) in Cli.Tests) if (t.Equals(type, StringComparison.OrdinalIgnoreCase)) return name;
        return type ?? "?";
    }

    static (string, JsonObject) DescribeConfig(JsonObject a)
    {
        var path = Req(a, "path");
        if (!File.Exists(path)) throw new ArgumentException($"config not found: {path}");
        var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new ArgumentException($"'{path}' is not a JSON object");
        var sched = root["StabilitySchedule"] as JsonObject ?? throw new ArgumentException("the config has no StabilitySchedule (export it from the Stability Test tab)");
        var periods = sched["Periods"] as JsonArray ?? throw new ArgumentException("the config's StabilitySchedule has no periods");
        var list = new JsonArray();
        var total = TimeSpan.Zero; bool anyInfinite = false;
        int i = 0;
        foreach (var p in periods.OfType<JsonObject>())
        {
            var inf = p["IsInfinite"]?.GetValue<bool>() ?? false;
            var durStr = p["Duration"]?.GetValue<string>();
            var dur = TimeSpan.TryParse(durStr ?? "00:00:00", CultureInfo.InvariantCulture, out var d) ? d : TimeSpan.Zero;
            if (inf) anyInfinite = true; else total += dur;
            var entry = new JsonObject { ["index"] = i, ["test"] = TestShortName(p["TestType"]?.GetValue<string>()), ["test_type"] = p["TestType"]?.GetValue<string>(), ["duration"] = durStr, ["infinite"] = inf };
            foreach (var (key, name) in new[] { ("CpuOcctConfig", "cpu_occt"), ("MemoryConfig", "memory"), ("Gpu3dConfig", "gpu_3d"), ("VramConfig", "vram") })
            {
                if (p[key] is not JsonObject c) continue;
                var summary = new JsonObject();
                foreach (var f in new[] { "DataSet", "LoadType", "Mode", "Threads", "InstructionSet", "TestType", "MemoryInPercent", "MemoryMemUnit", "UsageLimit", "ShaderComplexity", "SelectType" })
                    if (c[f] is JsonNode n) summary[f] = n.DeepClone();
                entry[name] = summary;
            }
            list.Add(entry);
            // what the run would refuse before anything starts
            if (ConfigRules.TestTypeProblem(p["TestType"]?.GetValue<string>()) is { } problem) entry["problem"] = problem;
            i++;
        }
        var problems = list.OfType<JsonObject>().Where(e => e["problem"] is not null).Select(e => $"period {e["index"]}: {e["problem"]!.GetValue<string>()}").ToArray();
        var data = new JsonObject
        {
            ["path"] = Path.GetFullPath(path),
            ["schedule_type"] = sched["ScheduleType"]?.GetValue<string>(),
            ["periods"] = list,
            ["period_count"] = periods.Count,
            ["total_duration"] = anyInfinite ? null : total.ToString(@"hh\:mm\:ss"),
            ["any_infinite"] = anyInfinite,
            // false = occt_start_run refuses this config (OCCT would discard it and start with its defaults)
            ["launchable"] = problems.Length == 0,
            ["problems"] = new JsonArray(problems.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        };
        return (Pretty(data), data);
    }

    static (string, JsonObject) StartRun(JsonObject a)
    {
        var config = Req(a, "config");
        if (!File.Exists(config)) throw new ArgumentException($"config not found: {config}");
        if (ActiveRun() is { } act) throw new InvalidOperationException($"a run is already active ({act}); stop it with occt_stop_run or wait for it");
        // a just-finished run may still be closing its OCCT window: give it up to 20 s
        var closeDeadline = DateTime.UtcNow.AddSeconds(20);
        while (Process.GetProcessesByName("OCCTGUI").Length > 0)
        {
            if (DateTime.UtcNow > closeDeadline) throw new InvalidOperationException("OCCT is already running; close it first (the app is single-instance)");
            Thread.Sleep(500);
        }
        bool admin = IsAdmin();
        var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        var dir = Path.Combine(RunsDir, runId);
        Directory.CreateDirectory(dir);
        var state = Path.Combine(dir, "state.json");
        var log = Path.Combine(dir, "run.log");
        var args = new List<string> { "cli", "--config", config, "--state", state, "--log", log, "--no-elevate" };
        if (S(a, "duration") is { Length: > 0 } d) { args.Add("--duration"); args.Add(d); }
        if (S(a, "test") is { Length: > 0 } te) { args.Add("--test"); args.Add(te); }
        if (N(a, "timeout_minutes") is { } t) { args.Add("--timeout"); args.Add(t.ToString(CultureInfo.InvariantCulture)); }
        if (S(a, "screenshot") is { Length: > 0 } sc) { args.Add("--screenshot"); args.Add(sc); }
        if (S(a, "report_dir") is { Length: > 0 } rd) { args.Add("--report-dir"); args.Add(rd); }
        File.WriteAllText(Path.Combine(dir, "request.json"), new JsonObject
        {
            ["tool"] = Brand.Name,
            ["config"] = config, ["duration"] = S(a, "duration"), ["test"] = S(a, "test"), ["note"] = S(a, "note"),
            ["started"] = DateTime.UtcNow.ToString("o"),
            ["args"] = new JsonArray(args.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("cannot locate my own executable");
        var psi = new ProcessStartInfo(exe, string.Join(' ', args.Select(Quote))) { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory, WindowStyle = ProcessWindowStyle.Hidden };
        if (!admin) psi.Verb = "runas";
        Process p;
        try { p = Process.Start(psi) ?? throw new InvalidOperationException("the runner process could not be created"); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(ex.NativeErrorCode == 1223
                ? "the UAC prompt was declined; the run was not started"
                : $"could not start the runner: {ex.Message}");
        }
        var data = new JsonObject
        {
            ["run_id"] = runId,
            ["pid"] = p.Id,
            ["state_file"] = state,
            ["log_file"] = log,
            ["elevated_for_this_run"] = !admin,
            ["note"] = admin ? null : "Confirm the UAC prompt; the run starts once it is accepted.",
        };
        return (Pretty(data), data);
    }

    static (string, JsonObject) GetStatus(JsonObject a)
    {
        var r = Resolve(S(a, "run_id")) ?? throw new ArgumentException("no run found; start one with occt_start_run");
        return StatusOf(r.id, r.dir, (int)Math.Clamp(N(a, "log_lines") ?? 15, 0, 200));
    }

    static (string, JsonObject) Wait(JsonObject a)
    {
        var r = Resolve(S(a, "run_id")) ?? throw new ArgumentException("no run found; start one with occt_start_run");
        var max = Math.Clamp(N(a, "max_seconds") ?? 60, 1, 300);
        var sw = Stopwatch.StartNew();
        JsonObject? st;
        while (true)
        {
            st = ReadState(Path.Combine(r.dir, "state.json"));
            var finished = st?["status"]?.GetValue<string>() == "finished";
            var gone = st is not null && !Alive(st["pid"]?.GetValue<int>() ?? 0);
            if (finished || gone || sw.Elapsed.TotalSeconds >= max) break;
            Thread.Sleep(1000);
        }
        var (text, data) = StatusOf(r.id, r.dir, 15);
        data["waited_seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
        data["finished"] = st?["status"]?.GetValue<string>() == "finished";
        return (Pretty(data), data);
    }

    static (string, JsonObject) StopRun(JsonObject a)
    {
        var r = Resolve(S(a, "run_id")) ?? throw new ArgumentException("no run found");
        var file = Path.Combine(r.dir, "state.json");
        var st = ReadState(file);
        if (st?["status"]?.GetValue<string>() == "finished") { var (t, d) = StatusOf(r.id, r.dir, 5); d["stopped"] = false; d["message"] = "the run has already finished"; return (Pretty(d), d); }
        File.WriteAllText(file + ".stop", DateTime.UtcNow.ToString("o"));
        var (text, data) = StatusOf(r.id, r.dir, 5);
        data["stopped"] = true;
        data["message"] = "stop requested; the runner closes OCCT politely and ends with exit code 4";
        return (Pretty(data), data);
    }

    static (string, JsonObject) ListRuns(JsonObject a)
    {
        var list = new JsonArray();
        foreach (var d in Directory.GetDirectories(RunsDir).OrderByDescending(Path.GetFileName).Take(20))
        {
            var st = ReadState(Path.Combine(d, "state.json"));
            var req = ReadState(Path.Combine(d, "request.json"));
            list.Add(new JsonObject
            {
                ["run_id"] = Path.GetFileName(d),
                ["status"] = st?["status"]?.DeepClone(),
                ["status_text"] = st?["status_text"]?.DeepClone(),
                ["exit"] = st?["exit"]?.DeepClone(),
                ["errors"] = st?["errors"]?.DeepClone(),
                ["clock"] = st?["clock"]?.DeepClone(),
                ["config"] = req?["config"]?.DeepClone(),
                ["duration"] = req?["duration"]?.DeepClone(),
                ["note"] = req?["note"]?.DeepClone(),
                ["started"] = req?["started"]?.DeepClone(),
            });
        }
        var data = new JsonObject { ["active_run"] = ActiveRun(), ["runs"] = list };
        return (Pretty(data), data);
    }
}

