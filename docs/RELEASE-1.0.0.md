# Repository and release copy

## Repository name

**Recommend `soakpilot`.** “Soak” suggests sustained stability testing; “pilot” describes driving the GUI. It keeps OCBASE's product name out of the project identity.

GitHub public repository search, 29 December 2026. Counts are `total_count` for `in:name`; all three responses reported complete results. This checks discoverability and collisions, without reserving a name or establishing trademark clearance.

| Choice | Search | Closest collisions |
|---|---|---|
| `soakpilot` | [0](https://api.github.com/search/repositories?q=soakpilot+in:name) | None returned. |
| `soakrunner` | [0](https://api.github.com/search/repositories?q=soakrunner+in:name) | None returned. A literal description of running sustained tests, though less specific about GUI control. |
| `stresspilot` | [12](https://api.github.com/search/repositories?q=stresspilot+in:name) | `Zeann3th/StressPilot` is an exact name match ignoring case; `StressPilot/stresspilot-agent` is also close. Clear stress-testing association, high confusion risk. |

**Binary:** keep `occt-cli.exe` for these v1.0.0 assets. The README, ZIPs, hashes and client examples all use that name. For a coordinated rebrand, the exact rename would be `occt-cli.exe` → `soakpilot.exe` (`-p:ToolName=soakpilot`); update packaging, metadata, audit paths, client examples and default log references together. The MCP records path is separately hard-coded.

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

This independent project has no affiliation with or endorsement from OCBASE. Supply your own licensed OCCT installation. Free/Personal use is personal and non-commercial. See the README for the authors’ reading of the licence, including uncertainty about unattended use and local copies if hard links fail.

## Downloads

| Windows x64 asset | Size | Contents |
|---|---:|---|
| `occt-cli-1.0.0.zip` | 63.3 MiB (66,420,681 bytes) | Self-contained `occt-cli.exe` and `DirectWriteForwarder.dll`. No separate runtime needed. |
| `occt-cli-1.0.0-slim.zip` | 0.1 MiB (92,650 bytes) | `occt-cli.exe` for systems with the x64 .NET 11 Desktop Runtime installed. |

Both include `README.txt`, `LICENSE.txt`, `NOTICES.txt` and `licenses/`. Neither includes OCCT.

SHA-256:

```text
D2A392987DAD7B484CE33859BD07361767368BBC920721D038E595122945C759  occt-cli-1.0.0.zip
6429A416332D8938DF3707E3C36C50C9C057511BF88B2C60CF258188790868A5  occt-cli-1.0.0-slim.zip
```

## Install and run

On Windows 10/11 x64, open OCCT, review and accept its licence if you agree, export a schedule from **Stability Test**, then close OCCT. Check the ZIP with `Get-FileHash` before extracting it. From the download folder, run **one** PowerShell line below, replacing `C:\Tools\OCCT` with the folder containing `OCCT.exe` and `license.okl`. Use a fresh extraction directory and keep the notices.

Self-contained:

```powershell
Expand-Archive .\occt-cli-1.0.0.zip .\soakpilot-full -ErrorAction Stop; Copy-Item .\soakpilot-full\occt-cli.exe,.\soakpilot-full\DirectWriteForwarder.dll -Destination 'C:\Tools\OCCT\'
```

Slim:

```powershell
Expand-Archive .\occt-cli-1.0.0-slim.zip .\soakpilot-slim -ErrorAction Stop; Copy-Item .\soakpilot-slim\occt-cli.exe -Destination 'C:\Tools\OCCT\'
```

From the OCCT folder in an elevated terminal:

```powershell
.\occt-cli.exe cli --config "C:\Schedules\OCCT.config.json"
```

For MCP, configure the full path to `occt-cli.exe` with `args: ["mcp"]`. The seven tools cover server information, schedule inspection, start, status, wait, stop and recent runs.

## Verification

Author's checks on unmodified OCCT 18.0.4.99 Personal, one-minute Monitoring-Only schedules:

| Verified | Result |
|---|---|
| CLI without `--duration` | Exit 0, `Completed`. |
| `--duration infinite --timeout 1` | Infinite written to the schedule; Free capped the period at `01:00:00`. Exit 3 (timeout), OCCT closed. |
| No `EulaVersion` | Explanatory refusal before OCCT started, exit 2. No acceptance written or update preference changed. |
| MCP | Start → wait (exit 0), stop (exit 4 within 4 seconds), immediate restart, list runs. No OCCT window left behind. Server started from a non-elevated client. |
| Free edition | “Enjoying OCCT?” appeared before each test. The runner waited for OCCT to enable **Start**, then pressed it. Countdown, one-hour cap and locked certificates unchanged. |

**Not verified:** GPU and memory periods, multi-period schedules, `--keep-open`, `--report-dir`, `--screenshot`, other OCCT versions, non-English UI languages and the per-run UAC prompt from a non-elevated terminal (requires a click).

## Known limits

- OCCT needs an interactive desktop. Run one schedule at a time.
- English control names and status text can change with OCCT updates. Under load, progress may arrive late or skip an interval.
- A non-elevated caller gets one UAC request per run. The terminal relay has not been exercised end to end (it needs a click on the prompt); use an elevated terminal when the exit code matters.
- The profile normally uses hard links. If linking fails, the runner copies the files locally. Keep the profile private.
