# Soakpilot

Run OCCT stability schedules through the Windows GUI.

**Unofficial.** Soakpilot is an independent project, unaffiliated with and unendorsed by OCBASE. OCCT is distributed separately under its own licence. This tool grants no rights to OCCT or its paid features.

## What it does

Use `occt-cli.exe` from a terminal, a script or a Model Context Protocol (MCP) client (double-clicking it only shows a short how-to and waits for a key). The runner:

1. Prepares a separate profile from a schedule you exported, optionally overriding the test (`--test`) and the duration (`--duration`), and starts your OCCT launcher.
2. Selects **Stability Test** and invokes **START** through Windows UI Automation. On Free, it waits for OCCT to enable **Start** in the “Enjoying OCCT?” window before each test, then presses it for you.
3. Reads the status panel, closes OCCT by default and returns an exit code. A schedule with several periods is run period by period, each in its own OCCT session (OCCT's Personal editions run one test per launch), and one aggregate result is reported.

The runner never attaches to or modifies OCCT. It leaves the countdown, Free's one-hour limit per period and locked certificates in place. It neither accepts the EULA for you nor changes your update preference. OCCT needs an interactive Windows desktop where its window can open.

## Why we think this use is compatible with the OCCT licence

**This is the authors’ reading of personal stability testing, not legal advice.** You remain bound by the OCCT EULA you accepted. Free/Personal use is personal and non-commercial; sections 2.1 and 2.5 also limit who may use the software.

The quotations below come from the EULA supplied with the installed OCCT 18.0.4.99. The [online EULA](https://www.ocbase.com/eula) differs in section IX: the installed text includes an additional immediate-termination provision.

**Scope (2.2).**

> License grants. Subject to the terms defined below and the License subscribed as further defined in the Order Form, OCBASE hereby grants You, during the Term, a worldwide revocable, non-exclusive, personal, non-sublicensable, non-transferable, limited right to:
> - (i) download, install and use OCCT,
> - (ii) access and use the Software through the SaaS Service;
> - (iii) copy OCCT to make a backup copy.

We read running your own exported test on your own licensed installation as ordinary use under 2.2(i). The grant is limited. It does not expressly address external UI automation.

**Restrictions (2.6).** The following clauses share this introduction:

> Except as expressly permitted in Sections 2.1 and 2.2, You agree not to, and You will not permit Users to:

**2.6(i) — modification and reverse engineering**

> (i) modify, translate, reverse engineer, decompile, disassemble, make derivative works of, attempt to reconstruct, identify or otherwise derive any source code underlying ideas, underlying user interface techniques or algorithms of the Software or Documentation, in whole or in part, by any means whatever, or disclose any of the foregoing, except as specifically authorized in this Agreement;

The runner uses the control names, enabled states and text exposed by Windows UI Automation. It does not reverse engineer OCCT, attach to its process or change its code. We see invoking exposed controls and reading their results as operating the interface, without deriving its underlying implementation.

**2.6(ii) — technical restrictions**

> (ii) create, develop, license, install, use, or deploy any software or services to circumvent, enable, modify, or provide access, permissions, or rights which violate the technical restrictions of the Software;

OCCT decides when **Start** becomes available and which durations and certificates your edition permits. Even an `infinite` request is capped by Free. In our reading, automating the click after the countdown leaves those technical restrictions intact.

**2.6(iv) — intended purpose**

> (iv) use the Software for development or any other non-intended purpose;

This is the main uncertainty. We understand the purpose here to be testing the stability of your hardware. The runner changes how you operate the controls. OCBASE offers [automation in paid editions](https://www.ocbase.com/enterprise) and could consider unattended operation itself a “non-intended purpose” for a particular edition. The text does not settle that question. Our reading covers running personal tests and does not extend to using OCCT for development.

**2.6(vii) — copying**

> (vii) copy, reproduce, republish, upload, post, or transmit the Software or its Documentation as well as OCBASE’s database;

The downloads contain no OCCT software, documentation or database. Normally the profile adds a hard link to your launcher, another name for the same file. We see no separate reproduction in that case. **If a hard link fails, the runner makes a local copy.** That working copy serves a different purpose from the backup expressly allowed by 2.2(iii). We cannot conclude that the backup provision covers it. If your use depends on this distinction or on permission for unattended operation, seek clarification from OCBASE before running.

## Install

You need **Windows 10 or 11 x64**, an interactive desktop and [your own OCCT installation](https://www.ocbase.com/download-personal). Choose one v1.0.0 asset from GitHub Releases:

| Asset | Size | Runtime and application files |
|---|---:|---|
| `occt-cli-1.0.0.zip` | 33.3 MiB | Self-contained: a single `occt-cli.exe`, no separate runtime and no DLLs. |
| `occt-cli-1.0.0-slim.zip` | 0.2 MiB | `occt-cli.exe` only as application code. Requires the [Windows x64 .NET 11 Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/11.0). |

Both ZIPs also contain `README.txt`, `LICENSE.txt`, `NOTICES.txt` and `licenses/` with the .NET runtime's licence texts and notices.

**Check before extracting.** Run `Get-FileHash .\occt-cli-1.0.0*.zip -Algorithm SHA256` in PowerShell. Match the appropriate digest below and compare the ZIP entries with the asset list above. The [release audit](analysis/audit_cli.ps1) lists the self-contained folder allowlist. A matching hash identifies the published archive; filenames alone cannot authenticate its contents.

```text
F3060DA745A01319CAEB4F4801F7159AFCA6344D3C931851258C06890A70D894  occt-cli-1.0.0.zip
6F3053E064F223F194F33554407B98F4813810980046A05B41CE3D87D1B9CF59  occt-cli-1.0.0-slim.zip
```

Extract into a separate folder. Copy `occt-cli.exe` from your chosen ZIP **beside your `OCCT.exe`** (and `license.okl` - paid editions only - if you have one). The runner looks in its own directory for both. Keep the notices. The exported schedule can live elsewhere.

## Quick start: CLI

1. Open OCCT yourself, review and accept its licence if you agree, then export `OCCT.config.json` from **Stability Test**.
2. Close OCCT. From the folder containing `occt-cli.exe`, supply the full path to your export:

```powershell
.\occt-cli.exe cli --config "C:\Schedules\OCCT.config.json"
$LASTEXITCODE
```

OCCT runs elevated. From a non-elevated terminal the runner requests one UAC confirmation per run. Declining cancels launch. The relay prints the elevated run's progress lines and `RESULT` line and keeps its exit code.

| Option | Effect |
|---|---|
| `--config <file>` | Required export with `EulaVersion` and a nonempty `StabilitySchedule.Periods`. |
| `--test <type>` | Set every period's test: `cpu` (CPU + RAM), `cpu-only`, `linpack`, `memory`, `3d` (3D Adaptive), `vram`, `power`, `storage`, `monitoring`, `combined`. The config's own settings block for that test is used as exported. Not offered: the Enterprise+ GPU compute test, which other editions replace with the CPU + RAM test. |
| `--duration <span>` | Override every period in the generated profile: `90s`, `30m`, `2h`, `1:30:00` or `infinite`. Omit to preserve exported durations. |
| `--timeout <minutes>` | Per period. Default: period length plus 10 minutes, or 60 minutes if the period is infinite. Starts at **START**, including countdown time. |
| `--keep-open` | Leave OCCT open after the result and wait for you to close it. |
| `--screenshot <png>` | Capture the monitoring window at the end. |
| `--report-dir <dir>` | Copy new or changed report-format files from the export's `SaveReportPath`. Existing names can be overwritten. There may be no files to copy. |
| `--log <file>` | Append to this file instead of `occt-cli.log` beside the executable. |
| `-h`, `--help` | Show usage. |

The direct runner prints progress roughly every 15 seconds and normally ends with:

```text
RESULT exit=<code> status=<text> errors=<n> clock=<elapsed>/<total> wall=<hh:mm:ss>
```

The clock can be partial or `?`; errors can be `unknown`. Early failures can omit the result line. With several periods each one prints a `PERIOD i/n` line and the final `RESULT` carries `periods=<n>` with the summed clock; the chain stops at the first period that does not pass. The elevation relay uses a shorter format without `wall`.

| Exit | Meaning |
|---:|---|
| 0 | Schedule completed with no positive error count observed. |
| 1 | Errors detected, test crashed or schedule failed to complete successfully. |
| 2 | Usage, configuration or launch failure, including missing acceptance, OCCT already open or another active run. |
| 3 | Run timed out. |
| 4 | Stopped by user. |
| 5 | OCCT GUI exited during the run. |

## MCP

`occt-cli.exe mcp` serves JSON-RPC over standard input and output, one message per line. Example for clients using `mcpServers`:

```json
{
  "mcpServers": {
    "soakpilot": {
      "command": "C:\\Tools\\OCCT\\occt-cli.exe",
      "args": ["mcp"]
    }
  }
}
```

Replace the example path with your installation path. The server can start without elevation. When it runs unelevated, each start requests UAC confirmation for a separate runner. Declining returns an error and starts no test.

| Tool | Purpose |
|---|---|
| `occt_info` | Show version if available, elevation, run directory, active run and edition limits. |
| `occt_describe_config` | Read `path` and list periods (test, duration, infinite flag, selected settings) without starting OCCT. |
| `occt_start_run` | Supply `config`; optional `test`, `duration`, `timeout_minutes`, `screenshot`, `report_dir`, `note`. Returns a `run_id` after launch. |
| `occt_get_status` | Read phase, clock, errors, exit and log tail (`log_lines` defaults to 15). |
| `occt_wait` | Wait for completion or `max_seconds` (default 60, maximum 300), then return status. |
| `occt_stop_run` | Request closure and exit 4. A finished run is left alone. |
| `occt_list_runs` | List up to 20 recent records, including config paths, notes and outcomes. |

Describe the export, start it, then pass `run_id` to `occt_wait` until `finished` is true. Use `occt_get_status` for a snapshot or `occt_stop_run` to stop early. Without an ID these tools select the active or latest run. The client can read stored run details and log excerpts; keep sensitive information out of notes.

## What it writes

- Beside the executable: `cli-profile\OCCT.config.json`, generated for each run. The original export is left alone. `cli-profile\OCCT.exe` and, for paid editions, `cli-profile\license.okl` are hard links where possible, copies if linking fails. Never edit linked files or share the profile. You can delete the folder when OCCT is closed.
- CLI: append-only `occt-cli.log` by default. On timeout, failure to start the schedule or unexpected GUI exit, the runner attempts `<log-stem>.failed.png` beside the log, e.g. `occt-cli.failed.png`. A nonzero result alone does not trigger a screenshot.
- Optional: the PNG and report copies at the paths you specify.
- MCP: `%LOCALAPPDATA%\occt-cli\runs\<id>\` holds `request.json` (arguments, paths and note), `state.json` and `run.log`. Stop requests create `state.json.stop`. The request is recorded before elevation.
- The CLI elevation relay uses a temporary `occt-cli-<pid>-<time>.state.json` under `%TEMP%` and attempts cleanup after the run. State updates use a temporary `.tmp` file.

## Limits and known issues

Only one run can be active. The runner relies on English status text and window layout; OCCT updates can break recognition. A fault indication with a clock stalled for over eight seconds can end a run early. By default the runner can terminate the GUI if it fails to close within 20 seconds. OCCT's Personal editions run one test per launch, so the runner itself chains the periods of a multi-period schedule, one OCCT session each.

**Under heavy load.** A CPU-heavy test can starve OCCT's own UI thread, so reading the status panel through UI Automation fails or blocks for minutes while the test itself runs on. The runner treats that as temporary: every UI Automation call is bounded (short connection and transaction timeouts, and a caller-side wait), a failed read is logged and retried, and an unreadable panel never counts as the end of the run or as "did not start". The run ends only on a readable final status, the OCCT process exiting, a stop request or the timeout — stop requests and `--timeout` are checked without UI Automation, so they work while a read is blocked. If the panel is still unreadable when the timeout passes, the outcome is `result unknown` (exit 3) with its own message: never a pass, never a launch failure. During a run the runner raises its own process to above-normal priority; OCCT's processes keep the priority the shell gives them, so the measurement is untouched.

**Configs OCCT would not take.** A `TestType` OCCT does not know (the memory test is `Memtest`) makes OCCT discard the whole config, start with its defaults and show its licence agreement. The runner refuses such a config before anything starts (exit 2; MCP's `occt_describe_config` lists the problems), never accepts the licence agreement, and fails a run whose started test or total time differs from what was requested.

UI Automation is provided by Windows itself, so the full package is a single executable with no DLLs and no separate runtime.

### Verification matrix

Author's checks: OCCT **18.0.4.99**, Personal, unmodified; one-minute periods; light settings (memory 5 %, 3D at 20 %, VRAM 10 %, Monitoring-Only), never the CPU test at full load.

| Verified | Observed |
|---|---|
| CLI, exported schedule without overrides | Exit 0, status `Completed`. |
| `--test monitoring` on a CPU + RAM export | Monitoring-only ran (OCCT's own test log names it), exit 0. |
| `--test memory`, `--test 3d`, `--test vram` | Exit 0; OCCT's saved config echoes `Memtest`, `GpuUnreal`, `Vram`. |
| Unknown `--test` value | Refused with the list of valid names, exit 2. |
| Two-period schedule (monitoring, then memory) | Two OCCT sessions in order, `PERIOD 1/2` and `PERIOD 2/2` exit 0, aggregate `RESULT exit=0 ... periods=2`. |
| `--duration infinite --timeout 1` | Infinite written to the schedule; Free capped the period at `01:00:00`. Exit 3 (timeout); OCCT closed. |
| Missing `EulaVersion` | Explanatory refusal before OCCT started, exit 2. No acceptance written or update preference changed. |
| `--screenshot`, `--report-dir`, `--keep-open` | PNG written; report folder created (0 files on a clean run); OCCT and the runner stayed open until OCCT was closed, then exit 0. |
| Terminal from a non-elevated prompt | One UAC prompt; the elevated run's progress was relayed and the run completed (`Completed`, exit 0 path; an earlier failing run showed the relay returning its exit code). |
| Clean `PATH` (no developer tools on it) | UI Automation initialises and the run completes with the full package. |
| MCP | Start → wait (exit 0), stop (exit 4 within 4 seconds), immediate restart and list runs. No OCCT window left behind. Server started from a non-elevated client. |
| Run-loop unit tests (`analysis/occt-cli.tests`, fake UI Automation layer) | 11 scenarios, 33 checks: repeated `0x80040201` then recovery, blocked until the call timeout, never recovers → `result unknown` (exit 3), process exit while unreadable, stop while unreadable, licence agreement, started test / total mismatch, pending read, did-not-start counting, TestType rules. |
| Free edition | “Enjoying OCCT?” before each test. The runner waited for OCCT to enable **Start**, then pressed it. Countdown, one-hour cap and locked certificates unchanged. |

**Not verified:** the `cpu-only`, `linpack`, `power`, `storage` and `combined` tests; other OCCT versions; non-English UI languages.
## FAQ

**Does it patch or modify OCCT?** No. It operates the GUI and prepares a separate schedule profile.

**Does it lift edition limits?** No. OCCT enforces them.

**Can it run without a window?** No. OCCT must be able to open its window on your desktop.

**Does it work with Free?** Yes, within Free's limits and the verification scope above.

**Is this OCCT's command-line edition?** No; Soakpilot is independent, and OCBASE offers [its own automation options in paid editions](https://www.ocbase.com/enterprise).

## Development

In `analysis/occt-cli/`, `Program.cs` dispatches commands and handles logging and launch; `Cli.cs` prepares the profile and drives a session's phases; `Watcher.cs` holds the run loop's decisions (what ends a run, what an unreadable panel means, the started-test check) and OCCT's `TestType` rules, with everything external behind small interfaces; `RunUi.cs` and `Uia.cs` are the window side — every UI Automation call bounded, the status panel read with one cached FindAll per second, the edition and licence dialogs found by window title; `Capture.cs` writes screenshots; `Mcp.cs` implements the server and run records; `Brand.cs` derives the executable and log names; `Engine.cs` declares optional callbacks that remain unset in this project.

`analysis/occt-cli.tests/` exercises the run loop with a fake UI Automation layer, a fake GUI process and a fake clock — no OCCT, no packages: `dotnet run -c Release` prints one line per scenario (a read that throws `0x80040201` several times and recovers, one that blocks until the call timeout, one that never recovers, the process exiting while the panel is unreadable, a stop request while it is unreadable, the licence agreement, a started test or total that differs from the request) and exits 1 on any failure.

From the repository root on Windows with the .NET 11 SDK, publish either variant:

```powershell
dotnet publish .\analysis\occt-cli\occt-cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o .\out\full
dotnet publish .\analysis\occt-cli\occt-cli.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o .\out\slim
```

The pre-release [audit script](analysis/audit_cli.ps1) reports source markers, native imports, dependencies, uncompressed binary strings (and, when `-ControlProject` points at another build of the same runner, against that control, which must light up), bundle entries and the self-contained release folder allowlist. Review the reported matches; the script does not certify both ZIPs. The project's only direct native imports are the window-capture calls (`GetWindowRect`, `PrintWindow`, `SetProcessDPIAware`, `CreateCompatibleDC`, `CreateDIBSection`, `SelectObject`, `DeleteObject`, `DeleteDC`), the window-title lookups (`EnumWindows`, `GetWindowTextW`, `IsWindowVisible`) and `CreateHardLinkW`; UI Automation itself is reached through COM.

For contributions, include the OCCT version, UI language, expected result and observed exit code. Remove personal paths and notes from logs. Keep OCCT files, licence files and profiles out of submissions.

## Licence

Soakpilot's runner is [MIT-licensed](analysis/occt-cli/LICENSE.txt), copyright 2026 occt-cli contributors. See [NOTICES.txt](analysis/occt-cli/NOTICES.txt) and the ZIP's `licenses/` directory for runtime and library terms. OCCT is excluded from both downloads and remains subject to its own licence.
