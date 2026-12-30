# Repository and release copy

## Repository name

**Recommend `soakpilot`.** “Soak” suggests sustained stability testing; “pilot” describes driving the GUI. It keeps OCBASE's product name out of the project identity.

GitHub public repository search, 29 December 2026. Counts are `total_count` for `in:name`; all three responses reported complete results. This checks discoverability and collisions, without reserving a name or establishing trademark clearance.

| Choice | Search | Closest collisions |
|---|---|---|
| `soakpilot` | [0](https://api.github.com/search/repositories?q=soakpilot+in:name) | None returned. |
| `soakrunner` | [0](https://api.github.com/search/repositories?q=soakrunner+in:name) | None returned. A literal description of running sustained tests, though less specific about GUI control. |
| `stresspilot` | [12](https://api.github.com/search/repositories?q=stresspilot+in:name) | `Zeann3th/StressPilot` is an exact name match ignoring case; `StressPilot/stresspilot-agent` is also close. Clear stress-testing association, high confusion risk. |

**Binary:** keep `occt-cli.exe` (v1.0.0 assets). The README, ZIPs, hashes and client examples all use that name. For a coordinated rebrand, the exact rename would be `occt-cli.exe` → `soakpilot.exe` (`-p:ToolName=soakpilot`); update packaging, metadata, audit paths, client examples and default log references together. The MCP records path is separately hard-coded.

## GitHub About

Independent Windows GUI automation for OCCT stability schedules. Run an exported schedule from a terminal or MCP client, follow progress and collect an exit code. Requires your own OCCT installation and an interactive desktop.

Topics: `windows` `occt` `stability-testing` `ui-automation` `cli` `mcp-server` `dotnet`

## Visual identity

The open circular arrow traces an automated run around a signal line. Its broad strokes and two contrasting shapes keep the arrow and pulse distinct at small sizes. The filled tile separates the mark from light and dark pages.

1. Use indigo `#202650` for the tile and midnight `#111533` for the preview background.
2. Draw the arrow and title in `#F5F7FF`; reserve cyan `#56DFED` for the signal and description.
3. Set Soakpilot in Segoe UI Bold and the description in Segoe UI Regular, with Arial as fallback.
4. Keep the rounded tile, open arrow and single signal together; leave room around the icon.
5. Avoid square grids, red/green pairings, OCBASE marks and OCCT product styling.

---

# Soakpilot v1.0.0 — Windows GUI automation for OCCT

Run an exported OCCT stability schedule from PowerShell or an MCP client. `occt-cli.exe` starts OCCT, operates its controls through Windows UI Automation, reads the status panel and returns an exit code. It closes OCCT by default.

This independent project has no affiliation with or endorsement from OCBASE. Supply your own licensed OCCT installation. Free/Personal use is personal and non-commercial. See the README for the authors' reading of the licence, including uncertainty about unattended use and local copies if hard links fail.

## What it does

- Runs a schedule exported from the OCCT GUI unattended (`cli --config`), with optional `--test` (`cpu`, `cpu-only`, `linpack`, `memory`, `3d`, `vram`, `power`, `storage`, `monitoring`, `combined`) and `--duration` overrides.
- Multi-period schedules run period by period, one OCCT session each, with one aggregate result (OCCT's Personal editions run one test per launch).
- Serves the same runner over MCP (`occt-cli.exe mcp`): start, status, wait, stop, list runs.
- Operates the OCCT window through Windows UI Automation only; never patches, attaches to or modifies OCCT; edition limits stay in place.
- Double-clicking the executable shows a short how-to and waits for a key; the executable carries the project icon.

## Downloads

| Windows x64 asset | Size | Contents |
|---|---:|---|
| `occt-cli-1.0.0.zip` | 33.3 MiB (34,952,188 bytes) | Self-contained `occt-cli.exe`: one file, no DLLs, no separate runtime needed. |
| `occt-cli-1.0.0-slim.zip` | 0.2 MiB (158,300 bytes) | `occt-cli.exe` for systems with the x64 .NET 11 Runtime installed. |

Both include `README.txt`, `LICENSE.txt`, `NOTICES.txt` and `licenses/`. Neither includes OCCT.

SHA-256:

```text
F3060DA745A01319CAEB4F4801F7159AFCA6344D3C931851258C06890A70D894  occt-cli-1.0.0.zip
6F3053E064F223F194F33554407B98F4813810980046A05B41CE3D87D1B9CF59  occt-cli-1.0.0-slim.zip
```

## Install and run

On Windows 10/11 x64, open OCCT, review and accept its licence if you agree, export a schedule from **Stability Test**, then close OCCT. Check the ZIP with `Get-FileHash` before extracting it. From the download folder, run **one** PowerShell block below, replacing `C:\Tools\OCCT` with the folder containing `OCCT.exe` (and `license.okl` - paid editions only - if you have one). Use a fresh extraction directory and keep the notices.

Full package:

```powershell
Expand-Archive .\occt-cli-1.0.0.zip .\soakpilot-full -ErrorAction Stop; Copy-Item .\soakpilot-full\occt-cli.exe -Destination 'C:\Tools\OCCT\'
```

Slim:

```powershell
Expand-Archive .\occt-cli-1.0.0-slim.zip .\soakpilot-slim -ErrorAction Stop; Copy-Item .\soakpilot-slim\occt-cli.exe -Destination 'C:\Tools\OCCT\'
```

From the OCCT folder in an elevated terminal (from a normal terminal you get one UAC prompt per run):

```powershell
.\occt-cli.exe cli --config "C:\Schedules\OCCT.config.json"
.\occt-cli.exe cli --config "C:\Schedules\OCCT.config.json" --test memory --duration 30m
```

For MCP, configure the full path to `occt-cli.exe` with `args: ["mcp"]`. The seven tools cover server information, schedule inspection, start, status, wait, stop and recent runs.

## Verification

Author's checks on unmodified OCCT 18.0.4.99 Personal, one-minute periods, light settings (memory 5 %, 3D 20 %, VRAM 10 %, Monitoring-Only):

| Verified | Result |
|---|---|
| Exported schedule, no overrides | Exit 0, `Completed`. |
| `--test monitoring`, `memory`, `3d`, `vram` | Exit 0; OCCT's own saved config echoes the test type. |
| Two-period schedule | Two sessions in order, both exit 0, aggregate `RESULT ... periods=2`. |
| `--screenshot`, `--report-dir`, `--keep-open` | PNG written; folder created; OCCT left open until closed, then exit 0. |
| Non-elevated terminal | One UAC prompt; progress relayed; run completed. |
| Clean `PATH` (no developer tools on it) | UI Automation initialises and the run completes with the full package. |
| MCP | Start → wait (exit 0), stop (exit 4 within 4 seconds), restart, list. No OCCT window left behind. |
| Free edition | Countdown honoured, one-hour cap and locked certificates unchanged. |

**Not verified:** `cpu-only`, `linpack`, `power`, `storage`, `combined`; other OCCT versions; non-English UI languages.

## Known limits

- OCCT needs an interactive desktop. Run one schedule at a time.
- English control names and status text can change with OCCT updates.
- A CPU-heavy test can starve OCCT's own UI thread, so the status panel cannot be read for a while. The runner keeps the run going, reads again, and ends only on a readable final status, the OCCT process exiting, a stop request or the timeout; if the panel is still unreadable at the timeout it reports `result unknown` (exit 3). Stop requests and `--timeout` work while a read is blocked.
- A config with a `TestType` OCCT does not know (the memory test is `Memtest`) is refused before launch (exit 2); a run whose started test or total time differs from the request is failed, and OCCT's licence agreement is reported, never accepted.
- A non-elevated caller gets one UAC request per run.
- The profile normally uses hard links. If linking fails, the runner copies the files locally. Keep the profile private.