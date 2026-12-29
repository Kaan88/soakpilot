# Soakpilot

Run OCCT stability schedules through the Windows GUI.

**Unofficial.** Soakpilot is an independent project, unaffiliated with and unendorsed by OCBASE. OCCT is distributed separately under its own licence. This tool grants no rights to OCCT or its paid features.

## What it does

Use `occt-cli.exe` from a terminal, a script or a Model Context Protocol (MCP) client. The runner:

1. Prepares a separate profile from a schedule you exported and starts your OCCT launcher.
2. Selects **Stability Test** and invokes **START** through Windows UI Automation. On Free, it waits for OCCT to enable **Start** in the “Enjoying OCCT?” window before each test, then presses it for you.
3. Reads the status panel, closes OCCT by default and returns an exit code.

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
| `occt-cli-1.0.0.zip` | 63.3 MiB | Self-contained; no separate runtime required. Keep `occt-cli.exe` and `DirectWriteForwarder.dll` together. |
| `occt-cli-1.0.0-slim.zip` | 0.1 MiB | `occt-cli.exe` only as application code. Requires the [Windows x64 .NET 11 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/11.0). |

Both ZIPs also contain `README.txt`, `LICENSE.txt`, `NOTICES.txt` and `licenses/` with .NET and System.Drawing.Common licence texts and notices.

**Check before extracting.** Run `Get-FileHash .\occt-cli-1.0.0*.zip -Algorithm SHA256` in PowerShell. Match the appropriate digest below and compare the ZIP entries with the asset list above. The [release audit](analysis/audit_cli.ps1) lists the self-contained folder allowlist. A matching hash identifies the published archive; filenames alone cannot authenticate its contents.

```text
D2A392987DAD7B484CE33859BD07361767368BBC920721D038E595122945C759  occt-cli-1.0.0.zip
6429A416332D8938DF3707E3C36C50C9C057511BF88B2C60CF258188790868A5  occt-cli-1.0.0-slim.zip
```

Extract into a separate folder. Copy the application files for your chosen ZIP **beside your `OCCT.exe` and `license.okl`**. The runner looks in its own directory for both. Keep the notices. The exported schedule can live elsewhere.

## Quick start: CLI

1. Open OCCT yourself, review and accept its licence if you agree, then export `OCCT.config.json` from **Stability Test**.
2. Close OCCT. From the folder containing `occt-cli.exe`, supply the full path to your export:

```powershell
.\occt-cli.exe cli --config "C:\Schedules\OCCT.config.json"
$LASTEXITCODE
```

OCCT runs elevated. From a non-elevated terminal the runner requests one UAC confirmation per run. Declining cancels launch. The terminal relay is unverified; see [Limits and known issues](#limits-and-known-issues).

| Option | Effect |
|---|---|
| `--config <file>` | Required export with `EulaVersion` and a nonempty `StabilitySchedule.Periods`. |
| `--duration <span>` | Override every period in the generated profile: `90s`, `30m`, `2h`, `1:30:00` or `infinite`. Omit to preserve exported durations. |
| `--timeout <minutes>` | Default: schedule length plus 10 minutes, or 60 minutes if any period is infinite. Starts at **START**, including countdown time. |
| `--keep-open` | Leave OCCT open after the result and wait for you to close it. |
| `--screenshot <png>` | Capture the monitoring window at the end. |
| `--report-dir <dir>` | Copy new or changed report-format files from the export's `SaveReportPath`. Existing names can be overwritten. There may be no files to copy. |
| `--log <file>` | Append to this file instead of `occt-cli.log` beside the executable. |
| `-h`, `--help` | Show usage. |

The direct runner prints progress roughly every 15 seconds and normally ends with:

```text
RESULT exit=<code> status=<text> errors=<n> clock=<elapsed>/<total> wall=<hh:mm:ss>
```

The clock can be partial or `?`; errors can be `unknown`. Early failures can omit the result line. The elevation relay uses a shorter format without `wall`.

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
| `occt_describe_config` | Read `path` and list periods, durations, infinite flags and selected settings without starting OCCT. |
| `occt_start_run` | Supply `config`; optional `duration`, `timeout_minutes`, `screenshot`, `report_dir`, `note`. Returns a `run_id` after launch. |
| `occt_get_status` | Read phase, clock, errors, exit and log tail (`log_lines` defaults to 15). |
| `occt_wait` | Wait for completion or `max_seconds` (default 60, maximum 300), then return status. |
| `occt_stop_run` | Request closure and exit 4. A finished run is left alone. |
| `occt_list_runs` | List up to 20 recent records, including config paths, notes and outcomes. |

Describe the export, start it, then pass `run_id` to `occt_wait` until `finished` is true. Use `occt_get_status` for a snapshot or `occt_stop_run` to stop early. Without an ID these tools select the active or latest run. The client can read stored run details and log excerpts; keep sensitive information out of notes.

## What it writes

- Beside the executable: `cli-profile\OCCT.config.json`, generated for each run. The original export is left alone. `cli-profile\OCCT.exe` and `cli-profile\license.okl` are hard links where possible, copies if linking fails. Never edit linked files or share the profile. You can delete the folder when OCCT is closed.
- CLI: append-only `occt-cli.log` by default. On timeout, failure to start the schedule or unexpected GUI exit, the runner attempts `<log-stem>.failed.png` beside the log, e.g. `occt-cli.failed.png`. A nonzero result alone does not trigger a screenshot.
- Optional: the PNG and report copies at the paths you specify.
- MCP: `%LOCALAPPDATA%\occt-cli\runs\<id>\` holds `request.json` (arguments, paths and note), `state.json` and `run.log`. Stop requests create `state.json.stop`. The request is recorded before elevation.
- The CLI elevation relay uses a temporary `occt-cli-<pid>-<time>.state.json` under `%TEMP%` and attempts cleanup after the run. State updates use a temporary `.tmp` file.

## Limits and known issues

Only one run can be active. The runner relies on English status text and window layout; OCCT updates can break recognition. Under load, UI reads can delay progress and timeout checks. A fault indication with a clock stalled for over eight seconds can end a run early. By default the runner can terminate the GUI if it fails to close within 20 seconds.

The terminal elevation relay (one UAC prompt per run, then the result is relayed back) has not been exercised end to end, because that needs a click on the prompt. Until it has, use an elevated terminal when the exit code matters.

### Verification matrix

Author's checks: OCCT **18.0.4.99**, Personal, unmodified, one-minute **Monitoring-Only** schedules.

| Verified | Observed |
|---|---|
| CLI, exported schedule without `--duration` | Exit 0, status `Completed`. |
| `--duration infinite --timeout 1` | The profile requested infinite; Free capped the period at `01:00:00`. Exit 3 (timeout); OCCT closed. |
| Missing `EulaVersion` | Explanatory refusal before OCCT started, exit 2. No acceptance written or update preference changed. |
| MCP | Start → wait (exit 0), stop (exit 4 within 4 seconds), immediate restart and list runs. No OCCT window left behind. Server started from a non-elevated client. |
| Free edition | “Enjoying OCCT?” before each test. The runner waited for OCCT to enable **Start**, then pressed it. Countdown, one-hour cap and locked certificates unchanged. |

**Not verified:** GPU and memory periods, multi-period schedules, `--keep-open`, `--report-dir`, `--screenshot`, other OCCT versions, non-English UI languages and the per-run UAC prompt from a non-elevated terminal (requires a click).

## FAQ

**Does it patch or modify OCCT?** No. It operates the GUI and prepares a separate schedule profile.

**Does it lift edition limits?** No. OCCT enforces them.

**Can it run without a window?** No. OCCT must be able to open its window on your desktop.

**Does it work with Free?** Yes, within Free's limits and the verification scope above.

**Is this OCCT's command-line edition?** No; Soakpilot is independent, and OCBASE offers [its own automation options in paid editions](https://www.ocbase.com/enterprise).

## Development

In `analysis/occt-cli/`, `Program.cs` dispatches commands and handles logging and launch; `Cli.cs` prepares the profile and operates the GUI; `Mcp.cs` implements the server and run records; `Brand.cs` derives the executable and log names; `Engine.cs` declares optional callbacks that remain unset in this project.

From the repository root on Windows with the .NET 11 SDK, publish either variant:

```powershell
dotnet publish .\analysis\occt-cli\occt-cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o .\out\full
dotnet publish .\analysis\occt-cli\occt-cli.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o .\out\slim
```

The pre-release [audit script](analysis/audit_cli.ps1) reports source markers, native imports, dependencies, uncompressed binary strings (and, when `-ControlProject` points at another build of the same runner, against that control, which must light up), bundle entries and the self-contained release folder allowlist. Review the reported matches; the script does not certify both ZIPs. The project's only direct native imports are `GetWindowRect`, `PrintWindow`, `SetProcessDPIAware` and `CreateHardLinkW`.

For contributions, include the OCCT version, UI language, expected result and observed exit code. Remove personal paths and notes from logs. Keep OCCT files, licence files and profiles out of submissions.

## Licence

Soakpilot's runner is [MIT-licensed](analysis/occt-cli/LICENSE.txt), copyright 2026 occt-cli contributors. See [NOTICES.txt](analysis/occt-cli/NOTICES.txt) and the ZIP's `licenses/` directory for runtime and library terms. OCCT is excluded from both downloads and remains subject to its own licence.
