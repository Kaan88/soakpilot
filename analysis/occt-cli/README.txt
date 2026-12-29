occt-cli - unofficial GUI automation for OCCT (Windows)
======================================================

An independent, open-source tool that runs OCCT stability tests unattended and reports
the outcome as an exit code - from a terminal, a script, Task Scheduler, or an AI client
through the Model Context Protocol (MCP).

This project is not affiliated with, endorsed by or supported by OCBASE. "OCCT" and
"OCBASE" are names of their respective owner. OCCT is distributed separately under its
own licence (https://www.ocbase.com/eula); this tool grants no rights to use OCCT or any
of its paid features. Use it only as your OCCT licence allows (the Free / Personal
editions are for personal, non-commercial use).

What it does
------------
It presses the same buttons you would press, through Windows UI Automation, and reads the
status panel of the OCCT window:

+
    there, and license.okl - paid editions only - if you have one), using a
    schedule exported from the OCCT GUI, with an
    optional test and duration override (--test, --duration)
  - on the Free edition, OCCT shows its "Enjoying OCCT?" window before each test. The tool
    waits until OCCT's own Start button is enabled (after OCCT's countdown) and presses it.
    The countdown is not shortened; to run a test without this tool pressing anything,
    start OCCT yourself.
  - presses START, follows the test, closes OCCT at the end and reports the result
  - a schedule with several periods is run period by period, each in its own OCCT session,
    until one fails; one aggregate result is reported

What it does not do: it never patches, attaches to or modifies OCCT, and it does not
lift any limit of your edition (the countdown stays, every period is capped at 01:00:00
on the Free edition, locked certificates stay locked). It is not headless: the OCCT
window must be able to open on your desktop (it does not take focus).

Requirements
------------
  - OCCT installed by you (https://www.ocbase.com), started at least once, its licence
    terms accepted by you, and a schedule exported from the Stability Test tab
    (OCCT.config.json). This tool does not accept the licence for you.
  - Windows 10/11 x64. The full package needs nothing else; the slim package needs the
    .NET 11 Desktop Runtime (https://dotnet.microsoft.com/download/dotnet/11.0).

Files
-----
Full package (nothing else to install - keep these files together):
  occt-cli.exe, DirectWriteForwarder.dll, ijwhost.dll, vcruntime140_cor3.dll,
  PresentationNative_cor3.dll, wpfgfx_cor3.dll, D3DCompiler_47_cor3.dll, PenImc_cor3.dll
  (the seven .dll files are Microsoft's UI Automation / WPF native components, see
  NOTICES.txt), README.txt, LICENSE.txt, NOTICES.txt, licenses\
Slim package (.NET 11 Desktop Runtime required): occt-cli.exe plus the text files.
Put the application files beside your OCCT.exe (and license.okl - paid editions only - if you have one).

Command line
------------
      occt-cli.exe cli --config <OCCT.config.json> [options]

  --config <file>        OCCT.config.json to run. Required. Must sit next to OCCT.exe
                         (your installation folder, with license.okl beside it for paid editions), or the tool must be
                         copied there.
  --test <type>          Set every period's test: cpu (CPU + RAM), cpu-only, linpack,
                         memory, 3d (3D Adaptive), vram, power, storage, monitoring,
                         combined. The config's own settings block for that test is used
                         as exported. Not offered: the Enterprise+ GPU compute test,
                         which other editions replace with the CPU + RAM test.
  --duration <span>      Override every period's duration: 90s, 30m, 2h, 1:30:00 or
                         infinite. (The Free edition still caps each period at 1 h.)
  --timeout <minutes>    Give up after this long, per period. Default: period length + 10 min.
  --keep-open            Leave OCCT open when the run ends.
  --screenshot <png>     Save a picture of the monitoring window at the end.
  --report-dir <dir>     Copy the report files OCCT writes during the run there
                         (a clean run writes none; reports appear on errors).
  --log <file>           Log file. Default: occt-cli.log next to the tool.
  -h, --help             Show this help.

  Without --test and --duration the schedule runs exactly as exported.

  Output: a progress line about every 15 s while a test runs, then

      RESULT exit=<code> status=<text> errors=<n> clock=<elapsed>/<total> wall=<h:mm:ss>

  For a multi-period schedule each period prints a PERIOD line and the final RESULT
  sums them (clock = total elapsed / total length, periods = count).

  Exit codes
    0   completed, no errors
    1   failed: a test crashed, errors were detected, or the schedule did not complete
    2   usage or launch failure (bad arguments, config missing or not yet licence-accepted,
        OCCT already running, another run active)
    3   timed out
    4   stopped by user
    5   the OCCT window was closed during the run

  Elevation: OCCT's GUI runs elevated, so the runner must too. Started from a normal
  terminal, occt-cli.exe shows one Windows elevation prompt (UAC) per run and relays the
  elevated run's progress lines and RESULT line; the exit code is kept.

MCP server
----------
      occt-cli.exe mcp

  Speaks the Model Context Protocol over stdio (JSON-RPC, one message per line) so an
  AI client can run schedules. Client setting:

      command:  C:\path\to\occt-cli.exe
      args:     ["mcp"]

  Tools
    occt_info            what this server does, installed OCCT version, active run,
                         the limits that stay in place
    occt_describe_config lists the periods (test, duration, infinite flag, key settings)
                         of an OCCT.config.json without running anything
    occt_start_run       starts a schedule (config, optional test, duration,
                         timeout_minutes, screenshot, report_dir, note); returns at once
                         with a run id
    occt_get_status      phase, elapsed/total clock, error count, exit code, log tail
    occt_wait            blocks until the run finishes or max_seconds pass
                         (default 60, max 300)
    occt_stop_run        asks the runner to stop; OCCT is closed politely, the run
                         ends with exit code 4
    occt_list_runs       the most recent runs with their results

  Typical flow: occt_describe_config -> occt_start_run -> occt_wait (or occt_get_status
  in a loop) -> occt_stop_run if needed. One run at a time (OCCT is single-instance).

  When the MCP client itself is not elevated, every occt_start_run shows one elevation
  prompt; the run starts once it is accepted, and declining it returns an error and
  starts nothing. Run records (request incl. config path and notes, state, log) are
  kept under %LOCALAPPDATA%\occt-cli\runs\<id>\ and are returned to the MCP client.

What the tool writes
--------------------
  - cli-profile\ next to the tool: the generated schedule config plus links to your
    OCCT.exe and license.okl (paid editions only, when present) are linked (hard links: no second copy of the data; on another volume
    a copy is made). Delete the folder any time; it is rebuilt per run.
  - occt-cli.log next to the tool (append-only), and on a failed run a screenshot of the
    OCCT window next to the log (<log name>.failed.png).
  - the run records above when started through MCP.
  Your own OCCT.config.json is never modified.

Notes and limits
----------------
  - The runner reads OCCT's status panel text to follow a run. An OCCT upgrade that
    changes those strings needs a matching runner update. Verified with OCCT 18.0.4.99;
    the --test names are OCCT's own TestType values of that version.
  - While a heavy test runs, the GUI's automation tree can be slow to read; a progress
    line may be late or missing. The final result is always read after the test ends.
  - A crash is reported as soon as the run's clock stops; you do not wait for the full
    test length.
  - Keep the full package's files together: the seven .dll files beside the exe are Microsoft's UI Automation native components, resolved from the application directory.

Verified on OCCT 18.0.4.99 (Personal, unpatched; light settings: memory 5 %, 3D 20 %,
VRAM 10 %, Monitoring-Only; never the CPU test at full load):
  CLI: exported schedule unchanged (exit 0); --test monitoring / memory / 3d / vram
  (exit 0, OCCT's own saved config echoes the TestType); --duration infinite (edition
  clamps to 1 h); config without EULA acceptance refused (exit 2); unknown --test refused
  (exit 2); two-period schedule chained (exit 0, both periods Completed); --screenshot
  (PNG written); --report-dir (folder created); --keep-open (OCCT left open until closed,
  then exit 0); the elevation relay from a normal terminal.
  MCP: start -> wait (exit 0), stop (exit 4 within 4 s), immediate restart, list runs.
  Not verified: cpu-only, linpack, power, storage and combined tests; --test on other OCCT
  versions; non-English UI languages.

Licences: this tool is MIT-licensed (LICENSE.txt). Bundled runtime components and their
notices are listed in NOTICES.txt and licenses\.
