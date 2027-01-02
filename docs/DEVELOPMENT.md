# Development

## Toolchain

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 10.0.401 (`global.json`, `latestFeature`) | test runner: Microsoft.Testing.Platform |
| Godot | 4.7.2 and 4.8 stable | Both are supported; the gate runs 4.7.2 (`.gate/toolchain.toml`), and CI also runs `gdtest` on 4.8. `$env:GODOT_PATH`, else the last-sorting `Godot*console*.exe` in the first `PATH` folder holding one, else a refusal; the server, `run.ps1` (`Get-GodotPath`) and the tests look it up the same way (`Session/Installation.cs`). This machine sets `GODOT_PATH` as a user variable to `F:\Godot\Godot_console.exe` (a shell started before the variable was set lacks it: set it in that shell). `run.ps1 gdtest` and `itest` take `-Engine <version>` to run on a builder's Godot instead ([Commands](#commands)) |
| Godot source | 4.7.2-stable (ed1daf0) | `F:\Godot\src-4.7.2`, a shallow clone of the tag (`git clone --depth 1 --branch 4.7.2-stable https://github.com/godotengine/godot.git`): engine behaviour is cited from it, with the class reference in `F:\Godot\docs\class-ref-xml`. Where 4.8 behaves differently, a "4.8:" note cites `F:\Godot\src-4.8-stable`. |
| cdb | Windows SDK 10 debuggers | `C:\Program Files (x86)\Windows Kits\10\Debuggers\x64\cdb.exe`, not on `PATH`. `Godot.exe` ships no symbols, so a stack from it shows addresses only |
| CSharpier | 1.3.0 (local tool) | `dotnet tool restore` |
| gdlint, gdformat | gdtoolkit 4.5.0 | `uv tool install "gdtoolkit>=4,<5"`; `gdformat bridge/ tests/fixtures/` formats (it writes CRLF on Windows, which `.gitattributes` turns back into LF for `*.gd`) |
| ffmpeg, ffprobe | 9.0.2 here; 7.0 or later | `winget install Gyan.FFmpeg`; `$env:FFMPEG_PATH`, else `PATH`. Encodes recording clips at run time (never bundled; the `dropIdle` encode passes its filters as `-/vf` and `-/af` script files, which ffmpeg reads from 7.0 on; needs libx264 and aac, which the Gyan build has, else clips fall back to `.avi` copies); a real-time recording also needs it, with `h264_nvenc`, `libx264` or `h264_mf`; `RecordingTests`, `CaptureHelperTests` and `RealtimeRecordingTests` also need `ffprobe` |
| MSVC linker | VS Build Tools 2022 17.14, VC tools | the C# helper's shim is a NativeAOT dll, and ILCompiler links it with MSVC, found through `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe` (`run.ps1` sets that variable to `C:\Program Files (x86)` when it is empty, as it can be under Git Bash, and puts vswhere's folder on `PATH`, because a batch file the link runs after `findvcvarsall.bat` calls `vswhere.exe` by bare name: without it the link fails with "'vswhere.exe' is not recognized"). VS 2026 here has no VC tools. Only `run.ps1 dotnet`, `publish` and `install` link; `build` compiles the shim without it |
| prek | any | `prek install` once per clone |
| uv | any | runs `tools/gdcomplexity.py` with gdtoolkit and pytest supplied by `--with`, and ruff through `uvx ruff@0.16.9`; no `pyproject.toml`, so `uv run` makes no project venv |

Package versions live in `Directory.Packages.props`: ModelContextProtocol 2.2.0, Microsoft.Extensions.Hosting 10.0.12, xunit.v3 4.0.1 (MTP v2 by default; no Microsoft.NET.Test.Sdk or xunit.runner.visualstudio, which serve only VSTest), GodotSharp 4.7.2 (the C# helper compiles against it, `PrivateAssets=all`, `ExcludeAssets=runtime`: at run time it binds the game's own).

The versions continue with Microsoft.CodeAnalysis.CSharp 5.9.0 (2026-08-17; the server compiles `run_csharp` snippets with it; `SatelliteResourceLanguages` keeps its 13 culture folders out of the publish), Microsoft.Extensions.TimeProvider.Testing 10.10.0 (the unit tests only: `FakeTimeProvider` drives the load-adjusted clock), Vortice.Direct3D11 and Vortice.DXGI 3.8.3 (the capture helper only: the D3D11 device and the staging texture that read a captured frame back).

The capture helper targets `net10.0-windows10.0.26100.0`, so the Windows SDK 10.0.26100 projections come with the target framework (no separate SDK install), and its `SupportedOSPlatformVersion` is 10.0.19041.

## Commands

Everything runs from the repo root through `run.ps1`, and every command but `itest -InGate`, `itest-groups`, `itest-csharp` and `itest-capture` (which run inside their caller's gate) runs under the installed gate, through the repo's wrapper `tools/gate.ps1`.

The form is `pwsh -NoProfile -File tools/gate.ps1 run --log <path> --timeout <n> --slot heavy|light [--stall <n>] [--tail <n>] [--no-markers] -- <command>`; `gate --help` prints every option, and `--no-markers` skips the scan for failure markers, so the command's own status is the verdict.

The log, the ceiling, the slot kind and the command are all required: a missing one is named, with the usage, and the gate exits 2 before anything runs.

`--slot heavy` is for a command that keeps many threads busy (a build, `dotnet publish`, `dotnet format`, csharpier, an unfiltered unit run, an itest group that builds C#, one of `$itestHeavyGroups` (prep, headless, scene, nodes, csharp, scratchpace, editorcs), `pytest` (its tests run in parallel), and a filtered itest that selects a class of one).

`--slot light` is for one that keeps one or two busy (a filtered unit run, any other itest group and a filtered itest of their classes only, one headless Godot run, `drive`, `install`, `package`).

`run.ps1` passes the kind for each command itself and prints it as `slot: <kind>` beside the log and ceiling.

The gate is developed and self-tested in its own repo, never here. Nothing here calls `gate.exe` directly: every gated call, the itest lanes' processes and stop-tree included, runs `tools/gate.ps1` in the running pwsh, which hands it to the installed `gate.exe`.

A machine without one installs it from the gate repo (`X:\dev\gate`) with `pwsh tools/install.ps1`; until it has, the wrapper prints `gate: no gate.exe found; running the command without slots or watchdog` and runs the command with no log, slot or ceiling.

The one exception is GitHub Actions (`GITHUB_ACTIONS=true`), whose hosted runner has no gate: there `run.ps1` runs a command ungated itself, its output still in `.tmp/<command>.log` with the tail printed, and the job's `timeout-minutes` bounds it.

A gate writes `.tmp/<name>.log`, each line stamped `<ISO ts> <gat|out|err>` (`gat` the gate's own lines, `out` and `err` the command's; a routed run's inner gate lines come through as `out` or `err`, and `run.ps1`'s kill and no-run readers read all three), prints the tail and ends with `gate: passed in <w> s (load-adjusted <a> s, ceiling <n> s).` or `gate: FAILED (status n).`.

The command runs in a Windows job object, so a kill takes every process it started, and the gate kills it for one of three reasons, each exit 124 with its own line in the log.

`gate: STALLED`: the log did not grow and no process of the run (nor an MSBuild or compiler server started during it) used CPU for `--stall` (default 120 s), so the run has hung; read its log. `gate: TIMED OUT`: the run used up its ceiling on a load-adjusted clock, which keeps wall time on an idle machine and slows while other work loads it, so the run kept working past its ceiling even allowing for load (a busy loop, or a ceiling set too tight: read the log before raising it).

`gate: BACKSTOP`: five times the ceiling passed in wall time; with a low "machine free" figure the machine was busy, so re-run it once alone. `run.ps1` reports a kill as `<Title> was killed by the gate: <kill line> <reading>`, the reading being what that kind of kill means for the next step.

A `STALLED` capture holds no managed stacks, so a hung test host is read with `dotnet-trace collect -p <pid> --profile dotnet-sampled-thread-time` (this `dotnet-trace` version refuses `cpu-sampling`), which gives the managed stacks of every thread.

A gate holds one slot of its kind from two machine-wide pools that never wait on each other: at most `(logical processors - 1) / 4` heavy gates (`heavy` in `%LOCALAPPDATA%\gate\slot-counts.json` overrides it, live) and `(logical processors - 1) / 2` light gates (`light` in `%LOCALAPPDATA%\gate\slot-counts.json` overrides it, live) run at once.

A gate that finds every slot of its kind held logs `gate: waiting for a heavy slot` (or `a light slot`) and starts its clocks once it has one, and a gate run inside another gate takes no slot of its own, though it still needs `--slot`.

The command runs at below-normal priority, so a gated command needs no `nice` or priority line of its own, and its builds start their own MSBuild worker nodes (`MSBUILDDISABLENODEREUSE=1`, `DOTNET_CLI_USE_MSBUILD_SERVER=0`) so the nodes die with a kill, while the compiler server stays shared. The tests carry no MTP `--timeout` of their own: the gate's stall kill and load-adjusted ceiling catch a hung test.

`run.ps1 test` widens its gate's stall window to 420 s (`$testStallSeconds`), above the unit tests' longest hang guard (300 s, `RegistryHarness.HangGuard`), so a hung unit test fails on its own guard's message first; the itest runs keep the default 120 s, since their guards outlast their ceilings.

`run.ps1 gdtest -Engine 4.8.0` and `run.ps1 itest -Engine 4.8.0 [-Filter|-Since|-Groups]` choose the Godot of one run: `-Engine` adds `--godot <version>` to the outer gate, so the run goes to a builder that has that version and never runs on this PC, an explicit 4.7.2 included. Without `-Engine` nothing changes.

The outer log's name then carries the version: `.tmp/gdtest-gate-<version>.log`, `.tmp/itest-gate-<version>.log` and `.tmp/itest-capture-gate-<version>.log`. `-Engine` with any other command, with `itest -InGate`, or with a value that is not three dot-separated numbers is refused with status 2.

The gate routes `gdtest -Engine` only while the PC's `%LOCALAPPDATA%\gate\remote.json` lists `pwsh -NoProfile -File run.ps1 gdtest` under `repos` (`gate remote add repos godot-mcp 'pwsh -NoProfile -File run.ps1 gdtest'`), else it refuses the run with `nothing routes it`.

Both engines share a worktree's folder on the builder, so use a worktree per engine to keep `.godot` and the group logs apart. A CsProbe copy follows the engine: `EngineSdk.Adjust` (`tests/GodotMcp.TestSupport`) gives its csproj the `Godot.NET.Sdk` version and framework that engine writes, while the checked-in fixture stays on 4.7.2.

| Command | What it runs | Ceiling | Measured |
|---|---|---|---|
| `pwsh run.ps1 build` | `dotnet build GodotMcp.slnx -c Release -warnaserror` | 300 s | 1-4 s warm |
| `pwsh run.ps1 test [-Filter "*Class" [-Method <Name>]]` | unit tests (`tests/GodotMcp.Tests`), one test method of the filtered classes with `-Method` (refused without `-Filter`, status 2): the project built in Release (`.tmp/test-build.log`, 300 s), then `dotnet test -c Release --no-build` | 600 s (stall window 420 s) | 894 tests, 18-27 s on a loaded machine (2026-09-28) |
| `pwsh run.ps1 itest [-Engine <version>]` | one heavy gate run (`.tmp/itest-gate.log`, 1800 s) that the gate routes to the builder, which runs `pwsh -NoProfile -File run.ps1 itest -InGate -Groups <comma list>` on gate's hidden desktop (every group but `capture` for a bare `itest`, else `-Groups`' or `-Since`'s groups but `capture`): the inner form does what follows in its caller's process, and the lane gates inside it run without slots. When the run takes the `capture` group, a second heavy gate run follows whatever the first's status, `pwsh -NoProfile -File run.ps1 itest-capture` (`.tmp/itest-capture-gate.log`, 420 s), routed to the builder's locked visible desktop; the status is the first non-zero of the two. `itest -InGate` refuses a `capture` group or class with status 2, since it runs on a hidden desktop. Lane logs (`.tmp/itest-<group>.log` and the rest) stay on the builder; the verdicts and tails come back in `.tmp/itest-gate.log`. The builder has a virtual audio output, so `QuietTests` and `RealtimeRecordingTests` pass there. When the builder's desktop stays busy, the gate does not run it at all (`gate: not routed: the builder's desktop stayed busy for <n> s`; a desktop run never runs here), and `itest` ends with `itest: no test ran: <that line>` and a non-zero status; a gate log with no verdict of a run (passed, `FAILED` or a kill line) ends the same way, with status 1 where the gate's was 0. The inner run: integration tests against the real Godot (`tests/GodotMcp.IntegrationTests`) in the class groups of `run.ps1`'s `$itestGroups` table (lifecycle, stopping, watchdog, sessions, attach, input, reads, time, prep, recording, capture, headless, scene, nodes, csharp, scratch, scratchsteps, scratchpace, scratchfolder, scratchparallel, scratchuntil, scratchbackground, editor, editorcs): the table checked against the declared `*Tests` classes (a class in no group, or a listed class that is gone, stops the run before anything runs), one build (`.tmp/itest-build.log`), then one gate per group (`.tmp/itest-<group>.log`, `dotnet test -c Release --no-build` after the Release build; the `csharp` group's gate runs `itest-csharp` instead, below), each its own process, in the lanes of `run.ps1`'s `$itestLanes` table (`timing`: lifecycle, watchdog, input, time, recording, capture; `scratch`: scratch, scratchfolder, scratchparallel; `build`: prep, scene, csharp, editorcs, scratchpace; `untimed`: sessions, attach, headless, nodes, editor; `runtime`: reads, stopping, scratchsteps, scratchbackground, scratchuntil), a lane's groups one at a time and the lanes at once, each group's console output kept in `.tmp/itest-<group>.console` and printed when it ends, followed by `itest <group>: slowest tests:` and its 5 slowest with their seconds; every group run, a summary line each in the groups table's order and the run's wall time (a group the gate killed reads the kind of kill, `STALLED`, `TIMED OUT` or `BACKSTOP`); on Windows each test gate runs `dotnet test` through `tools/hidden-desktop.ps1`, on a desktop of its own (`godot-mcp-itest-<pid>`, the tree in a job object killed with the launcher), so the not-quiet and attach tests' windows never show either. The groups of `run.ps1`'s `$itestVisibleGroups` table (`capture`) run only through `itest-capture`, on the desktop it starts on, because Windows.Graphics.Capture cannot see a hidden one, so their Godot windows are there, started minimized, restored without activation and pushed behind that desktop's windows; a plain `dotnet test` or an IDE run shows them | 300 s per group, 420 s for `csharp` and `capture` | 19 min wall for every group but `capture` on a busy build box, which then took 6 min; the lanes hold 377 s (`runtime`) to 507 s (`scratch`) of load-adjusted work, so on a free machine the longest lane sets the wall time (GMCP-697) |
| `pwsh run.ps1 itest -Filter "*Class" [-Method <Name>] [-Engine <version>]` | one integration test class (the filter matches classes only, as `--filter-class`: a method name selects zero tests and exits 8; `-Method <Name>` adds `--filter-method *.<Name>` to run one method of the classes, logged to `.tmp/itest-filter-<Class>-<Method>.log`, refused with status 2 without `-Filter` and with `-Since` or `-Groups`), as the same routed run (`.tmp/itest-gate.log`, 1800 s; a filter selecting classes of both the visible-desktop group and a hidden-desktop one is refused with status 2 before that run). Inside it: the Release build (`.tmp/itest-build.log`), then one gate, `.tmp/itest-filter-<Class>.log`, which runs `itest-csharp -Filter` when the filter selects a `csharp` class. A filter that selects a `capture` class is routed instead as `pwsh -NoProfile -File run.ps1 itest-capture -Filter <filter>` (`.tmp/itest-capture-gate.log`) to the builder's visible desktop; a filter selecting classes of both kinds is refused, so `-Filter "*RecordingTests"` (it matches `RecordingTests` and `RealtimeRecordingTests`) is run as two filters, one class each | 300 s, 420 s for a `csharp` or `capture` class | |
| `pwsh run.ps1 itest-capture [-Filter "*Class"]` | the command the `capture` group's routed gate runs, refused with status 2 when typed by hand: publishes the capture helper into `bin/capture` with plain `dotnet publish` (no gate of its own; `.tmp/capture.log`, with `itest-capture: dotnet publish of capture done in <n> s`), then the test project's Release build (`.tmp/itest-capture-build.log`, skipped when the itest run that started it built the project), then `dotnet test -c Release --no-build` of the group's classes (`-Filter`'s when given) on the desktop it runs on, not through `tools/hidden-desktop.ps1`. A failed publish prints its log's last lines and `itest-capture: dotnet publish of capture failed (status <n>); its log is <path>` | its gate's: 420 s, the tests' 300 s plus the publish | unmeasured |
| `pwsh run.ps1 itest-csharp [-Filter "*Class"]` | the command the `csharp` group's gate runs, refused with status 2 when typed by hand: the three publishes of `dotnet` (below) with plain `dotnet publish`, no gate of their own, each to `.tmp/dotnet-<name>.log` with `itest-csharp: dotnet publish of <name> done in <n> s`, then `bin/dotnet` laid out, then `dotnet test -c Release --no-build` of the group's classes (`-Filter`'s when given). Before the test it builds the test project, plain `dotnet build -c Release -warnaserror` to `.tmp/itest-csharp-build.log`, when it runs on its own and on the build box (which an `itest` run's `GMCP_ITEST_BUILT` does not reach); inside an `itest` run that built the project first it skips that build and prints `itest-csharp: the test project was built by this itest run; not building it again`, because rebuilding the shared Release output while another lane's test host has it loaded fails with MSB3027. All of it runs in the one process its gate runs, so the group needs nothing laid out beforehand and runs wherever the gate runs it, the build box included (where `bin/` and `.tmp/` never arrive). A failed publish or build prints its log's last lines and `itest-csharp: dotnet <step> failed (status <n>); its log is <path>` (`publish of <name>` or `build of the test project`), and exits with its status | its gate's: 420 s, the tests' 300 s plus 120 s for the publishes and the build | the whole group cold from a fresh clone (no `bin/` or `obj/`; NuGet cache and compiler server warm): 91 s wall, 35 s load-adjusted, the publishes 12 s (shim 8 s, loader 2 s, helper 2 s), the build 5 s, the tests 72 s; an earlier cold run of the publishes 31 s (shim 17 s, loader 3 s, helper 11 s); on the build box 98 s, and the gate fails a run there whose tests all passed when a local test process holds `godot-mcp.dll`, since the outputs cannot be brought back |
| `pwsh run.ps1 itest -Since <ref> [-Engine <version>]` | only the groups the changes since `<ref>` touch, as `itest-groups` chooses them, in their lanes; none touched prints `itest: no group touched by the changes since <ref>` and exits 0 with no gate call; refused with `-Filter` or `-Groups` (status 2), as is a `<ref>` git cannot resolve. The groups are chosen here, their `itest-groups:` lines printed, and passed to the routed run as `-Groups <comma list>`, since the builder's checkout has none of the repo's history. `itest -InGate -Groups <list>` runs those groups and is the inner form, refused with status 2 when typed by hand. A landing runs the groups that exercise its change (`-Groups`, `-Filter`), and only a release the full `itest` | 300 s per group, 420 s for `csharp` | |
| `pwsh run.ps1 itest-groups -Since <ref>` | prints the itest groups the changes since `<ref>` touch (what differs from the merge base of `<ref>` and HEAD, plus untracked files, so what landed on `<ref>` meanwhile does not count), one `itest-groups: <group> (from <file>)` line each, mapped by `run.ps1`'s `$itestRules` table (first match wins; a rule that selects every group leaves out the visible `capture` group, which runs only for a change to recording or capture code, the window hello (`bridge/godot_mcp_window.gd`, `godot_mcp_bridge.gd`), `tools/hidden-desktop.ps1`, `Installation.cs`, the integration fixtures and test support, or its own classes, so a landing rarely puts a window on the user's desktop; any other change under `bridge/` runs every other group, since the bridge preloads every module); a file no rule maps is named `unmapped` and runs every group, `capture` included; not gated, since it only reads git and the tables | none | |
| `pwsh run.ps1 format` | `dotnet format style --severity info`, then CSharpier | 180 s per pass | |
| `pwsh run.ps1 format-check` | three checks that change nothing, all run even when an earlier one fails: `dotnet csharpier check` on the repo (`.tmp/format-check.log`, heavy slot), `dotnet format style` at info severity with `--verify-no-changes` (`.tmp/format-check-style.log`, heavy) and the C# line length over the tree (`tools/linelength.py --tree`, `.tmp/format-check-length.log`, light); the first non-zero status is the exit status, and a tree that passes is one `format` leaves unchanged | 180 s, 180 s, 60 s | |
| `pwsh run.ps1 dotnet` | the C# helper into `bin/dotnet/`: the NativeAOT shim `godot_mcp_dotnet.dll` and `godot_mcp_dotnet.gdextension` at the top, `loader/` (the loader dll and its runtimeconfig, rolling forward to the latest major) and `helper/` (the helper and `GodotMcp.Dotnet.Core.dll`, which the loader resolves from that folder); each project publishes into `.tmp/dotnet-publish/<name>` under its own gate (`.tmp/dotnet-shim.log`, `dotnet-loader.log`, `dotnet-helper.log`), then `bin/dotnet` is rebuilt from the named files only (no pdb, no `GodotSharp.dll`) | 300 s per project | |
| `pwsh run.ps1 publish` | framework-dependent win-x64 to `bin/publish/godot-mcp.exe`, with `bridge/` and `headless/` beside it, then the skills (`tools/copy-skills.ps1`: `skill/` with `docs/TOOLS.md` as `skill/TOOLS.md`, and `agent-sweep-skill/`; refused when a `SKILL.md` or `TOOLS.md` is missing or a shipped skill names an absolute drive path), then `dotnet`, whose `bin/dotnet` is copied to `bin/publish/dotnet/`, then the capture helper (`src/GodotMcp.Capture`, framework-dependent win-x64) into an emptied `bin/capture` (`.tmp/capture.log`), copied to `bin/publish/capture/`, then the launcher (`src/GodotMcp.Launcher`, NativeAOT win-x64) to `bin/publish/launcher/godot-mcp.exe` with its pdb (`.tmp/launcher.log`), which install places as the install folder's `godot-mcp.exe` and package zips as `godot-mcp-launcher.exe` | 300 s, plus `dotnet`'s, plus 300 s for the capture helper and for the launcher | |
| `pwsh run.ps1 install` | the publish (which includes the launcher at `bin/publish/launcher/godot-mcp.exe`), then `tools/install.ps1` through `tools/InstallLayout.psm1`, into `%LOCALAPPDATA%\godot-mcp` (`GODOT_MCP_INSTALL_DIR` overrides) under `install.lock`: it copies `bin/publish` (all but `launcher/`) into a new version folder `versions\<semver>-<sha>` (`.2`, `.3` when taken), requires its `godot-mcp.exe --list-tools` to exit 0, points the `current` file at it by one rename, copies the published dll's product version to `VERSION` beside the launcher, and places the launcher as the folder's `godot-mcp.exe`. It stops no running server itself (a server behind the MCP front restarts on its own, see "CI and releases"): it prints `install: <session> still runs <old version>; /mcp it to use <new version>` for each Claude session whose server runs an older version (the session from the `claude.exe` above the launcher, via `tools/InstalledServers.psm1`, and the project from that session's transcript under `~/.claude/projects`), and removes the version folders other than the current and the previous one that nothing runs from. Only an install from before the launcher is migrated by stopping the servers running as the folder's `godot-mcp.exe` (`install: stopped the godot-mcp server (pid <n>) of Claude session <uuid> in <project>; run /mcp there to reconnect it` for each). It links `~/.claude/skills/godot-mcp` to the new version's `skill/` as a directory junction (`GODOT_MCP_SKILLS_DIR` overrides the folder; a junction into a checkout, which older installs made, is replaced), then links `~/.claude/skills/godot-agent-sweep` to its `agent-sweep-skill/` the same way and runs the new version's `--sweep-agents` (the `godot-agent-sweep` skill), printing its lines: a sweep that cannot start is reported and the install still succeeds, one that exits non-zero fails it; `.tmp/publish.log`, `.tmp/install.log`. The game repos register the installed exe, so it runs only when a release is cut (see "CI and releases") | 300 s publish, 300 s copy, link and sweep (a heavy slot: the sweep's commits run other repos' hooks, which can build) | |
| `pwsh run.ps1 package` | the release download: deletes `bin/publish`, runs the publish, then `tools/package.ps1` zips it (the publish already holds the skills as `skill/` and `agent-sweep-skill/`; the launcher goes to the zip's root as `godot-mcp-launcher.exe`, without its pdb) with a `VERSION` file (the published product version) into `.tmp/package/godot-mcp-<X.Y.Z>-win-x64.zip`, writes `.tmp/package/install.ps1` (`tools/install-release.ps1` with `tools/InstalledServers.psm1` and `tools/InstallLayout.psm1` spliced into their regions, since the release installer runs alone from `irm`), and prints `package: <install.ps1>` then `package: <zip> (version <full version>)`; `.tmp/package.log`. The release workflow runs this command, so a local zip is the one CI publishes | 300 s publish, 60 s zip | |
| `pwsh run.ps1 gdtest [-Engine <version>]` | the GDScript unit tests: `godot --headless --path tests/bridge --import` when the last import was another Godot executable's or version's or did not finish, or a `tests/bridge` script is newer than it (`.tmp/gdtest-import.log`; its stamp sits in the ignored `tests/bridge/.godot/`), then `godot --headless --path tests/bridge --script res://run_tests.gd`, whose tests write their fixtures under `user://gdtest-<pid>/` (`tests/bridge/run_dir.gd`, made before the first test file and removed after the last, so runs from two worktrees at once never share a file; `test_run_dir.gd` refuses a test file that names a `user://` path itself); a failed run prints, after the tail, `gdtest: FAIL lines from .tmp/gdtest.log:` and every `FAIL ` line of the log without the gate's `<timestamp> out ` stamp, or `gdtest: no FAIL line in .tmp/gdtest.log; read the log for the cause` when a non-zero run has none (a crash, a gate kill, a missing log). The gate runs with `--no-markers`: `run_tests.gd`'s exit status alone is the verdict, since a test can make the engine log an error on purpose | 120 s import, 60 s tests; 300 s for the routed `-Engine` run | 639 tests, about 2 s, plus the import when stale |
| `pwsh run.ps1 pytest` | the Python tools' tests in parallel, `uv run --with pytest --with pytest-xdist --with "gdtoolkit>=4,<5" pytest -q -n auto tests/tools` (`.tmp/pytest.log`, heavy slot) | 120 s | 137 tests, about 20 s load-adjusted |
| `pwsh run.ps1 drive -Calls <file.json>` | drives this tree's own server against a game without installing it (a worktree's build included): builds the server project (`.tmp/drive-build.log`), then `tools/drive.py` starts `src/GodotMcp.Server/bin/Debug/net10.0/godot-mcp.exe` over stdio and runs the file's calls in order, a JSON array of `{"tool": "<name>", "arguments": {...}}`; each result prints under `== <n> <tool>` (text as is, an image saved to `.tmp/drive/<n>-<i>.png`), the first failed call stops the run with status 1, a malformed file stops it with 2 before the server starts; the server's stderr goes to `.tmp/drive-server.log`; the printed tail cuts each result line at about 4000 characters, so read a large result from `.tmp/drive.log`. Every run is a fresh server, so a scenario (`run_project` … `stop_project`) fits in one file. The gate runs with `--no-markers`: a tool result may quote a game's error lines. A fresh worktree has no C# helper, so its drive's `cs_*` tools and `run_csharp` are refused until `run.ps1 dotnet` has run there | 300 s build, 300 s drive | |
| `uv run --with "gdtoolkit>=4,<5" tools/gdcomplexity.py [--no-baseline] <files>` | the GDScript complexity (≤ 8) and length (≤ 100 lines) check | | |
| `uv run python tools/linelength.py <files>` | lines over 150 characters (`.editorconfig`'s `max_line_length`): CSharpier wraps C# code at 150 but never a comment or a string literal, so this catches what it lets through; `--tree <folder>` checks every C# file there that git tracks or would add, as `format-check` does | | |
| `prek run --all-files` | CSharpier check, the C# line length (`tools/linelength.py`), `gdformat --check` on `bridge/`, `headless/`, `tests/fixtures/` and `tests/bridge/`, gdlint on `bridge/`, `headless/` and `tests/bridge/`, gdcomplexity on `bridge/` and `headless/`, for `tools/*.py` ruff format and ruff check (`ruff.toml`), and the Agent Mail lease guard (`tools/agent-mail-guard.ps1`: a commit touching a file another Claude Code session holds an exclusive lease on is blocked, and on a machine without `~/.claude/tools/agent-mail/guard-check.ps1` it passes with a one-line note); `dotnet build -warnaserror` runs at pre-push instead (`prek run --hook-stage pre-push --all-files`; a push of any branch but `main` and `feat/*` skips it); no hook runs a test, so `run.ps1 test`, `gdtest` and `pytest` stay a landing's own gates; the build runs through `run.ps1`, so it takes its gate slot and ceiling, while the CSharpier check runs on the staged files directly, with no gate and no log | | sees tracked files only |

`-Filter` becomes `--filter-class`; a class filter needs the full name or a wildcard. `-Method <Name>` becomes `--filter-method *.<Name>`, the runner matching the fully qualified name, so a bare name matches that method of any class `-Filter` names and a name holding `*` is used as it is; `-Method` with no `-Filter` is refused with status 2 (`test -Method needs -Filter: …`, `itest -Method needs -Filter: the method is looked up in the classes -Filter names.`), and `itest -Method` with `-Since` or `-Groups` with `itest takes -Method with -Filter only.`

## Tests

- **Unit** (`tests/GodotMcp.Tests`): `SessionShutdownTests` (the server's exit leaves an attached game running and asks it nothing; `ALaunchAfterTheShutdownBeganIsRefused`; `ASessionAttachedAfterAPassIsTakenByTheNextPass`).

  It also covers `KillAndWaitTests` (`RunKill`'s kill of a wrapper and its game on one load-adjusted deadline, on fake clocks: a game outside the wrapper's tree is killed, a game held past the wait is reported while its wrapper is gone, both held give the game's sentence after one wait, a wrapper alone gives the wrapper's, a kill slower than its budget in wall time but not in load-adjusted time is waited for, and a process already gone or let go of does not throw).

  `SessionAttachTests` covers an attach's stop saying a killed game still running after its kill wait, silent or after the grace.

  The held process is `ExitHold` in `GodotMcp.TestSupport`: the test's own debugger attached to a child, which holds the child's exit after a kill until `Release()`, so it stays not gone with no clock involved. Its `Killed` task completes on the first exit event after the attach, which may be an idle thread's, not the kill's.

  `ExitHoldTests` covers `AttachAsync` failing fast with "pid N exited (code 0x...) before the debugger's break-in" when the child exits first or the debug loop ends first, instead of waiting out its hang guard, and its `onFirstEvent` seam run while the first debug event is held.

  It also covers the warm host, where `ProjectFingerprintTests` covers what the fingerprint counts and leaves out.

  `HeadlessHostsTests`, a fake host dialling a real listener, covers reuse, restart on a fingerprint change, C# cold, a crash or ceiling mid-request, a stop, two servers on one folder, a release awaited before a relaunch, the idle limit on fake time and its re-check, the cap under concurrent starts, a stale reply, `list_sessions`' hosts, a session stop and `stop_project {projectPath}` stopping a host, and `Shutdown` waiting on a stop under way.

  `SessionResolutionTests` covers the `stop_project` refusals.

  It also covers prep (`ProjectPrepChecksTests`: finding the csproj and assembly, compiler-error parsing; `ProjectStalenessTests`: staleness against sources, the stamp and ignored folders).

  `SdkUpgradeGuardTests` covers the `.csproj` version check: the versions refused and let through, where the project's version is read from, which project file is judged and what an unreadable file logs. `ProjectPrepChecksTests` covers its refusal of a due import and the registry's version reader reaching a prep, and `EditorLaunchSdkGuardTests` its refusal of an editor launch. `EngineRequirementTests` covers the version a project asks for (the `godot` key, the `config/features` floor, a broken profile), and the two launch classes its refusal of a launch, a restart, a preview and a due import.

  For prep, `ProjectImportTests` covers the import trigger, the uid cache compared by contents with `.uid` files and scene header uids, folders the scan skips left out, and the `uid://` decoding pinned to values the engine printed.

  For prep, `ToolProcessOutputTests` covers stdin closed, the log and exit code, the output grace; `ToolProcessCeilingTests` the ceiling's tree kill, a grandchild's CPU counted; and `ToolProcessStallTests` the stall kill of a silent child and not of a chatty one or of a tree that cannot be measured.

  It also covers the load-adjusted clock (`LoadClockTests`, `LoadMathTests` and `StallWatchTests` on `FakeTimeProvider` and `FakeLoadSource`: wall time on an idle machine, a deadline stretched under load, the server's own work not slowing it, the 5% floor, the backstop, a wall cap ending a deadline at its wall time on a saturated machine and a ceiling reached first ending it on the ceiling; `GitRunnerTests`: a hung git killed at its ceiling).

  It also covers the clock offsets (`SessionClockTests`: a pong's bounds around the offset, the rounded midpoint and error, a hello tightening only the upper bound, an empty intersection starting over, no conversion before both bounds).

  For the clock offsets, it also covers the extra ping before a met wait's stamp: one on wide bounds converted on its pong, none on tight bounds or a timed-out wait, an unanswered one, a closed connection and a cancel during it each still returning the met wait on the held bounds.

  `SessionClockOffsetTests` covers no offset before both bounds, the offset as the midpoint and the error as the half-width, a conversion through the offset equal to `TryToDriveMs` bit for bit.

  It also covers the bridge's cancel (`BridgeConnectionTests`: the reply timeout is load-adjusted, a released request sends `cancel` and takes the late answer, an abandoned one sends `cancel`, both carry `backstopMs`, a ping stays on wall time, a wall cap before the release cancels once and marks the unmet answer `wallCapped`, a release before the cap sends one cancel and no mark, a met answer after the cap's cancel is not marked).

  For the bridge's cancel, `HangProbeTests` covers that a backstop timeout says so.

  For the bridge's cancel, `tests/bridge/test_time.gd`, `test_step.gd`, `test_dotnet.gd` and `test_bridge.gd` cover that a cancel ends a running step, stops a poll, forgets a pending C# call, ignores another request's params and answers false for an answered request, a lost connection forgets the running requests, and `backstopMs` replaces the deadline.

  `test_bridge.gd` also pins that a lost connection quits a launched game and not an attached or joined one: `test_welcome_marks_the_connection_accepted_and_replies`, and `test_a_launched_game_never_welcomed_does_not_quit_on_a_lost_connection`.

  It also covers frame encoding and reassembly.

  It also covers the error feed (`ErrorFeedTests`: sequence numbers, ring eviction and the dropped count, the cursor, malformed frames ignored; `BridgeConnectionTests`: an errors frame before the session's handler is replayed, errors sent before a reply delivered before `SendAsync` completes, a throwing errors handler not stopping replies).

  It also covers the error feed's result shaping (`ErrorReportTests`: repeats collapsed with a count, the 20 cap, the 2000-character cut).

  It also covers the compact outputs (`OutputBufferTests`: debug-output pages by `before` and the 1000-character line cut; `ResultShapeTests`: `get_ui_elements` pages and the `run_script` value preview; `DebugOutputTests`: `before: 0` refused).

  It also covers the listener routing each hello by token to its own waiter over real loopback sockets (`BridgeListenerTests`: both dial orders, an unknown token closed, a cancelled waiter, a silent client not blocking another bridge, a hello delayed past 5 s accepted while its waiter is pending, a silent connection refused once no waiter is pending and after 5 s when none was; `FakeBridge` dials like a bridge).

  It also covers the session registry's rules without launching Godot (`SessionNameTests`, `SessionResolutionTests` and `SessionAttachTests` on a shared `RegistryHarness`, a waiting attach standing in for a live session; one restart test parks a launch on the folder's prep lock, which a launch takes before it looks Godot up, so it needs no Godot).

  For the session registry it covers the folder-name default, the name rule, resolution with none, one or several sessions, a live name refused, a second waiting attach on a folder refused, a mismatched shut-out refused, a timed-out attach leaving no session and no override, a detach leaving another waiting attach's file in place.

  It also covers the handshake's refusals (`HandshakeExpectationTests`: a wrong token, a wrong project path, a first frame that is not a hello; the hello's `pid` read as a whole or integral float, and ignored when absent or not positive).

  It also covers the no-GL refusal (`NoGlLineTests`: the ANGLE window error line matches, the OpenGL 3.3 warning alone and an unrelated line do not, the match is case-sensitive; `LaunchRefusesNoGlTests`, a fake `IRunProcess` through `SessionRegistry.RunProcessFactory`: the line on stderr or on stdout fails the launch before the timeout, and the warning alone with a bridge that connects still launches).

  It also covers the hang watchdog's messages over an attached session (`HangProbeTests`: a bridge that answers pings but not the command is busy, one that answers nothing is stuck, and a stuck game whose hello had no pid says so).

  With a debugger attached, it also covers a call to a silent game failing within 2 s, one to a game that answers going through, no extra ping without a debugger, a timeout reported as paused, and a game that has exited never reported paused.

  `DebuggerPresenceTests` covers the Win32 check, false for a plain child and true once the test attaches to it as its debugger.

  It also covers `override.cfg` write/refuse/replace/remove, the `.git/info/exclude` line in a repo, in a worktree and under 8.3 short names (`git rev-parse --show-prefix`), and Godot command-line building (`GODOT_MCP_QUIET` and `--audio-driver Dummy` before the engine arguments by default, neither when not quiet).

  It also covers the quiet override's `[display]` section and the unfocused one's (`no_focus` and `mode=1`), a mismatched `quiet` on a live folder refused, and the attach file (write, replace, remove).

  It also covers the input tools' server-side checks (`InputTargetTests`, `InputValidationTests`: target shape, button, modifier, event type, action, duration, empty text, no session, and the gamepad checks: button and axis names in any case, stick and trigger ranges, device 0-15).

  It also covers the override's `[input_devices]` joypad setting in both modes, `GODOT_MCP_SHUT_OUT_REAL_GAMEPADS` set only when asked, `GODOT_MCP_NO_REPICK_HOVER` set only for `repickHover: false` and kept by a restart (`GodotCommandLineTests`), and `attach.json`'s `shutOutRealGamepads`.

  `tests/GodotMcp.Tests/Dotnet/` covers the C# helper's Godot-free core (`GodotMcp.Dotnet.Core`): `ValueReaderTests` (JSON to CLR by type: primitives with range checks, enums by name or number, collections, records by constructor then setters, `$handle`/`$node` markers, the refusals).

  It also covers `ValueWriterTests` (CLR to JSON: cycles, the depth limit, a throwing getter, lazy sequences enumerated, the 1000-item lazy cap and LINQ's own iterators held to it, a throwing enumeration or dispose as a `<threw ...>` item).

  It also covers `MemberPathTests` (walks from an instance and from a type's statics, a method name and an instance member refused, a throwing getter or setter with its stack, sets through non-public, `init` and readonly members, the setter-less, `const`, `static readonly` and struct-step refusals, list and dictionary sets).

  It also covers `MemberSetterTests` (`cs_set`'s order and put-back: `before` read before the write, a mismatch put back, a put-back or read-back that throws, long values cut in the message) and `SignaturesTests`.

  It also covers `OverloadResolverTests` (`Hit(int)`/`Hit(float)` ambiguity and `signature`, generic arity, defaults and `params`, a bad handle failing only its candidate, `out` placeholders and `ref` conversion, pointer and `Span` refusals, the ambiguity error's signature arrays, keyword and full-name `typeArgs`).

  It also covers `CallCandidatesTests` (a `{type}` refusing an instance method, a property name pointing to `cs_get`, an override not ambiguous with its base) and `HandleTableTests` (epochs, least-recently-used eviction).

  `SnippetCompilerTests` covers the `run_csharp` compiler against a globals assembly each test builds with Roslyn: an internal member of a reference compiled and run while a private one stays out of reach (`CS0117`), a framework internal (`string.CreateFromChar`) refused as `CS0122` while public BCL calls (`string.Join`, `Path.Combine`, LINQ, `List<int>`) still compile.

  It also covers a `CS0122` with access checks on carrying the Get/Set/Call hint, an expression's value, statements with and without `return`, a void call, `await`, an error placed on the snippet's own line, a missing globals type, a bad and an honoured `using`, two compilations loaded side by side, a non-PE `.dll` skipped from the framework references, and a portable PDB beside a successful compile.

  `SnippetReferencesTests` covers the reference set (a framework-named dll dropped, a sibling kept, `GodotSharp` referenced but not checked for staleness), MVIDs and the root namespace. `ClrOverloadResolverTests` covers the CLR-argument overload choice (exact over assignable, null, `params`, optional parameters, ambiguity and no match, generic, `out` and `ref` refusals).

  The agent sweep (`tests/GodotMcp.Tests/Agents`): `ToolClassesTests` every tool's class and the overrides; `AgentSweepTests` on temp folders the marker's adds and removals, other entries, order, line endings and BOM kept, unmarked and erroring files, the dry run, the one commit in a `git init`ed repo, a repo with an uncommitted agent file skipped, and root discovery.

  `FiredSignalsTests` (`Tools/FiredSignals.cs`): runs of one signal folded with `count`, the first `frame` and the last `args`, the 50-entry cap with the bridge's overflow added into `firedDropped`, the 200-character argument cut, order kept, and the bridge's other keys passed through.

  `TempDirectoryTests` cover the test folders' owner markers and the stale-folder sweep: the marker written beside the folder before it is made, `Dispose` removing the folder then the marker, and `SweepStale` taking a dead owner's folder (read-only git files included), an unmarked folder older than 24 h and a dangling marker of a dead owner, while `import-*.log`, `run-*.log`, `unused-dotnet-cache`, non-hex names, a live owner's folder and a folder whose marker cannot be read stay.

  A refused delete is logged to stderr and the sweep goes on.

  `RegistryHarnessTests.AFailedTeardownStillRemovesItsFolder` pins that `RegistryHarness.DisposeAsync` (as `HangProbeTests.DisposeAsync` does) deletes its folder in a `finally`, last, even when the teardown before it throws.
- **Integration** (`tests/GodotMcp.IntegrationTests`): each test copies `tests/fixtures/InputProbe` to a `git init`ed temp folder under `%TEMP%\godot-mcp-tests\`, launches the real Godot and checks the tree is clean after stop.

  A passing itest prints only its `Running tests from …` line until its summary, so a killed group whose log holds about 145 B of output means no test had failed yet, not that none started.

  Each group of the `lifecycle`, `stopping`, `watchdog`, `sessions` and `attach` family is many short Godot launches in sequence, so it is kept small enough to finish well inside its 300 s ceiling when other test hosts load the machine (alone, its classes take 45-105 s).

  `RuntimeReadTests`, `InspectionTests`, `StateTests`, `TimeTests`, `BatchTests`, `InputTests`, `WorldTargetTests`, `TextTargetTests`, `FiredSignalsTests`, `BaselineTests`, `CaptureTests`, `GamepadTests` and `StressTests` instead share one quiet InputProbe run per class, launched with `shutOutRealGamepads: true` so this machine's real pads cannot move focus or re-press an action the reset released (`Fixtures/SharedProbeSession`, an xUnit class fixture).

  Its `ResetAsync`, run from each test's `InitializeAsync`, frees every non-autoload root child and reloads the main scene, unpauses, sets `Engine.time_scale` to 1, turns drawing back on, and restores `emulate_touch_from_mouse` to its launch value.

  It releases held keys and actions first through the bridge (its input player's held keys and the raw event player's held actions, so a step's `held` is empty after a reset), then any still pressed in `Input`, and the mouse and pad state the bridge holds (read from its `_held_mask`, `_held_buttons` and `_axes`).

  It returns the bridge's `_pointer` to the origin (a raw `mouse_motion` with no `relative` steps from it), clears the input module's `uiChanged` baseline (again after releasing held input, itself a gesture), moves the error cursor past everything logged, and relaunches a run that is no longer live.

  The tree is checked clean after the class's last test.

  A test that stops its game (the full screenshot, the tree filters, `ABaselineOutlivesItsRunAndAnotherSizeFails`), needs another launch (Input's two letterboxed tests at `--resolution 1000x900`, `ClickReportsAControlInsideAPopup` with real pads live since shut-out closes popups, `ADefaultRunSendsNoFocusOutAndTakesTheInjectedPad`) or another project (the CsProbe calls) launches its own.

  `BaselineTests` delete `<probe>/.godot/godot-mcp/baselines` after each reset, since three of them save `probe_full` without overwrite.

  `AResetUndoesPauseTimeScaleHeldInputAndSceneChanges` proves the reset, `ARawMouseMotionAfterAResetStartsFromTheOrigin` its pointer and `AResetRelaunchesAStoppedGame` its relaunch (measured: RuntimeReadTests 24 s to 5 s, InspectionTests 41 s to 9.5 s, TimeTests 66 s to 32 s, InputTests 24.7 s to 11.1 s, GamepadTests 33.9 s to 6.8 s, BaselineTests 13.2 s to 7.4 s; a full `itest` 591 s to 429 s).

  `BatchTests` builds its server per test over the shared registry.

  `SessionLifecycleTests` covers launch, arguments, a refused `override.cfg`, a quiet run's handshake, and several sessions: two on one project running together (the override survives the first stop and goes with the last), a game that quits on its own leaving the override for the other session, a name reused after its session stops, a live name refused, a different gamepad shut-out on the same project refused, and a runtime tool without a name refused while several are live.

  `MultiSessionTests` networks two runs over loopback and drives them in one call: a quiet windowed host and a headless guest launched with `--resolution`, whose `NetProbe` fixture (in InputProbe) prints `[net] joined`, both prints and mirrors the host's press count, and shows a hidden `Flash` label `press <n>` for one frame per count received.

  It covers a guest's property wait on `Flash` armed in a parallel group before the host's click, and a guest's `uiChanged: "now"` wait met by that click while a plain `uiChanged: true` one is refused with no baseline.

  It also covers a guest's mirrored-label wait beside the host's click, which reports `metAt` after the click's `startMs`, within 500 ms, with its `clockErrorMs`.

  With the host launched `--net-fault`, each `Send` makes the guest `push_error` and, a frame later, acknowledge it (`acked_count`).

  It covers a batch of a guest property check, the host click, the ack wait, a two-frame wait, then `no_errors {sessions: "all"}`: the error shows as `errorsElsewhere` on at most one host step (on a busy machine it can land after the last one and show on none), and the final check fails with the guest's block.

  The guest's join line is waited on with `wait_for {output}`, and one `batch_drive` clicks in the host, waits in the guest on the mirrored label, then waits on the printed count with an output assertion; both are listed and stopped one at a time. A second test runs parallel groups: a guest wait beside a host click on a missing element fails and the wait comes back cancelled and sent in under its 10 s, then the guest's wait for the mirrored label beside the host's real click passes.

  `ProfileTests` launches with a `godot-mcp.json` preset and checks the session takes the preset's name and the window its `resolution`.

  `PreviewTests` covers `preview_scene`: a 2D scene's pixels at its swatch, a 3D scene without a camera getting one that shows its box (a large-range `OmniLight3D` beside it not widening the framing), a scene's own camera kept, a preview beside a live not-quiet run leaving it running, nothing left behind and a headless tool running right after, and a `.gd` refused before launch; `PreviewValidationTests` (unit) its scene, resolution, mode and width refusals and the preview session's name.

  `RuntimeReadTests` covers screenshots (full, crop, preview, path_only, the 480 px default preview), `get_ui_elements`, `run_script` values, parse errors and runtime errors with their location, a pushed error returned beside the value, an engine error raised by a script located at the script with its `engine` site, a null value with an unrelated error still succeeding, an error on a worker thread reaching the feed, and `get_errors` returning errors and warnings from a cursor.

  `WorldTargetTests` aims at 2D and 3D world nodes under Camera2D, CanvasLayer and Camera3D, through nested `SubViewportContainer`s and embedded windows, with every refusal and `aimedAt`, in one InputProbe run (and `AnErrorRaisedInAnAreaInputEventHandlerIsInTheClicksOwnReply`, a click whose world node's `input_event` handler raises an error that must be in that click's reply with frames uncapped).

  `FiredSignalsTests` checks the `fired` list of a button, a toggle and its listener count, a disabled button's warning, a `ButtonGroup`, a `TabBar`, a card's text target, an `OptionButton` pick without the popup's internals, a world `Area2D` (uncapped frames included), a separate press and release and a paused game's warning.

  `CSharpFiredSignalsTests` (the `csharp` group, on `Fixtures/SharedCsProbeSession`) clicks the CsProbe fixture's `CsFiredButton` and checks its C# `[Signal]` is listed with `listeners: null` before the engine `pressed` with its C# `+=` counted, a second distinct `+=` making two.

  `TextTargetTests` clicks and drags by shown text, with the near-miss, name-hint and ambiguity refusals, `under`, a LineEdit placeholder, the same-instance landing of a card title that ignores the mouse and `get_ui_elements` reporting the text a target matches.

  `InputTests` covers a missing `{element}` path refused with the deepest node and the `get_ui_elements` hint, and what `click`, `drag` and `mouse_button` report they hit (a button, nothing once the root ignores the mouse, a Control inside a popup, a drag and drop, a short drag that starts no GUI drag).

  It also covers a click inside a showing tooltip reporting the Control beneath and a second click after it, `simulate_action` pressing, releasing and tapping `probe_jump` and refusing an unknown action, a drag that drops, a drag under the 10 px threshold that does not, and a drag and clicks (by element and by point) in a letterboxed window (`--resolution 1000x900`).

  It also covers `type_text "Hello World!"`, Shift held and released, a drag assembled from `mouse_button` and raw `simulate_input` motions, a drag that still drops under a stream of real-mouse motions, and a real click's touch twins kept from the GUI during a drag (with `emulate_touch_from_mouse` on).

  It also covers a click whose handler error lands in the result's `errors` with the fixture script's file, line and stack, a click whose press is lost when an injected pad moves the focus between its press and release (the engine fact behind the real-pads footgun), `mouse_button` `move` hovering without a press, and `hover` returning a tooltip's text, warning over a paused Control, and answering at once over a Control with no tooltip.

  `GamepadTests` covers button press, release and tap (raw state and the `probe_jump` action), axis strength past the 0.2 deadzone, a trigger sweep, d-pad and stick focus moves through the fixture's `Menu` column, device separation and raw `joypad_*` events.

  It also covers injected pad state surviving a focus-out and focus-in, a defaulted call injecting on the lowest id no real pad holds and keeping it, a raw event without `device` on the same id, and an explicit real pad's id warned about (skipped with no real pad connected).

  `ADefaultRunSendsNoFocusOutAndTakesTheInjectedPad` shows that the default sends no focus-out and writes the setting false, and that the injected pad still works.

  `StressTests` (in the `input` group) covers `stress_input`: one seed and pool drawing the same counts twice, each matching the presses and jumps the probes counted, the small button's script error reported at iteration 1 with its count, and a draw of an action the InputMap lacks counted under `skipped` without ending the run.

  `SeededDrawTests` (unit) pins SplitMix64's reference outputs, a seed's sequence and an even spread, and `StressValidationTests` (unit) the pool, count, seed and gap refusals.

  `CaptureTests` (in the `input` group) covers `capture_input`: a click and a drag captured as sent and replayed to the same presses and drop, real input (a `run_script` `Input.parse_input_event`, outside the bridge's dispatch) captured beside a sent key in order in a run that is not quiet, and a quiet run capturing sent only with its warning.

  It also covers a capture surviving a restart with `ended: "restart"`, plain motions dropped by default while a drag's are kept, and pad input sent by the gamepad tools captured and replayed (its own quiet run with real pads shut out).

  `CaptureStoreTests` and `CaptureValidationTests` (unit) cover the store's order, cap, ended captures outliving their session and replacement, and the argument refusals. `BridgeConnectionTests` covers a `captured` frame reaching its hook while other id-less frames are dropped, and `tests/bridge/test_capture.gd` covers the event conversion, the motion filter, the 20 ms wait rule, the cap, and real told from sent.

  `AttachTests` starts Godot itself with no `GODOT_MCP_*` variables: attach, ping, `run_script`, the refusals of `get_debug_output` and `stop_project`, an attached game reporting errors through the feed, its snapshots dropped once the game is gone, detach leaving the game running and no files, and a timeout leaving no files. `ArmTests` arms the probe folder and starts games the same way.

  A test that starts a game this way stops it with `ProcessTree.KillAndWaitAsync(process, hangGuard)`: it kills the wrapper and every process under it and waits on each one's handle, because the wrapper's own handle returns while the Godot.exe child still holds the project folder; `ProcessTreeTests` pins it (in the `attach` group), and the guard is minutes, never a wait a passing run must beat.

  It covers a dormant game joined with no options, a detached game joined again, two dormant games (a refusal with no pid, the one `options.pid` names), a disarm ending the wait while the game runs on, a game started before the arm never listed, a quiet arm's join parking the window, and a pid that is not dormant being refused.

  The game's pid is read from its dormant file, since the process the test starts is the console wrapper.

  `SessionHarness` holds a `SessionRegistry` (`Sessions`) and is `IAsyncDisposable`: disposing it detaches every attached session and stops every live run, then kills and waits on every game's own process it can still verify (`OpenGame`, the footgun on the game's pid below) until Windows signals it, because a killed Godot holds the probe folder for tens of ms after its exit code is set (the footgun below).

  Parallelism is off in `xunit.runner.json` (`"parallelMode": "none"`): the xUnit 4.0.1 assembly attributes the docs name do not compile (`CollectionBehavior` is CS0619, `Parallelization` does not exist). The value is right for xunit.v3.runner.common 4.0.1, which parses `"none"` to `ParallelMode.None` (verified by decompiling); the published schema's `"off"` would be silently ignored and turn class parallelism back on, so do not change it to match the schema.

  `QuietTests` covers a default run being unfocused, off-screen, on the Dummy audio driver and capped at 60 fps (a not-quiet run and a project's own `max_fps` left alone), vsync off in a quiet run of a project asking for vsync and on in a not-quiet one, and a quiet run showing no window on the test's desktop at any moment of its launch (Windows).

  It also covers a not-quiet run on-screen with a real driver and its window found there, and `type_text`, `key` and a raw `simulate_input` key all reaching a LineEdit in a quiet run.

  Every other test runs quiet too.

  `SessionLifecycleTests` also refuses an attach on a folder with a live quiet run.

  `SessionStopTests` (the `stopping` group, with the helpers it shares with `SessionLifecycleTests` in `Fixtures/ProbeRuns.cs`) covers a stop and a restart (a game slow to quit killed with the reason, the time the quit took, what a restart's old game left running) and the server's exit.

  At the server's exit it asks a game to quit so it runs its exit work (the marker file InputProbe's `--exit-marker` argument names), and kills games that never finish quitting after their one shared grace.

  `AtServerExitARestartInFlightSettlesBeforeTheRegistryIsDisposed` pins that a restart under way at the exit finishes before the registry is disposed, and `AtServerExitOneSessionsFailedStopIsReportedAndTheOthersStillStop` pins that one session's failed stop is reported and the others still stop.

  `InspectionTests` covers a missing node's refusal (the deepest node that exists and ten of its twelve children with `(+2)`, an absolute path, a bare name), `get_scene_tree` (class and group filters, paging, the bridge left out), and `inspect_node` (script variables and a color, named properties).

  It also covers `set_property` (a color that changes the pixels, a position from `{x,y}`, a typed int from a float, `Array[int]`, an exported `Array[int]` and `Dictionary[String, int]`, an exported `Array[Node2D]` refused with the reason, `PackedVector2Array`, an untyped property keeping its type, a clamped value put back, unknown and unconvertible values refused).

  It also covers `call_method` (int arguments, a defaulted parameter, varargs, a typed-array argument, a node returned as its path, an awaited coroutine, a long value cut, a wrong count refused, a failed `callv` inside the method not failing the call, and on the `CsProbe` C# fixture a public and an `internal` method).

  It also covers `snapshot_subtree`/`diff_snapshots` (a `set_property` found by a live re-diff, a child added found between two ids, the scene root and its groups by default, an unknown id and a subtree over `maxNodes` refused).

  `SnapshotStoreTests`, `SnapshotDiffTests` and `SnapshotValidationTests` (unit) cover the 16-entry LRU and never-repeating ids, added, removed and changed with the 1e-6 tolerance and the 200 cap, nodes not compared because a state read left them out, and the argument refusals. `BatchTests.SnapshotAndDiffRunAsSteps` covers both tools as batch steps.

  `InspectionTests` also covers `describe_class` answered by the running game (an engine class, and a `class_name` script the test writes into its own project copy and launches, since one in the fixture would make every InputProbe launch import), `HeadlessTests` the headless route, and `DescribeValidationTests` (unit) its argument refusals.

  `TimeTests` covers a signal wait on a missing node refused with the deepest node, pause (pausable nodes stop, the bridge still answers), steps of exact process frames and physics ticks, and a step from a running game.

  It also covers a step-until (from paused and from running stopping paused on the met frame with a counter node read back, one never met answering `met: false` with `last` after `count` frames, a signal until, a screenshot on the met frame, a watch around it ending at the step's `frame`).

  For the step-until, `TimeValidationTests` (unit) covers its refusals on other actions and for a `frames` or otherwise refused condition, the default count of 1000 and the 1 to 1000 range.

  For the step-until, `tests/bridge/test_step.gd` covers the check order, never before the first frame, at least one frame, met ending the loop at the draw or tick that met, never met, and `frame` on every result.

  `TimeTests` also covers a screenshot at frame N (a swatch that changes colour every frame), time scale on delta, a second step refused while one runs, a game pausing itself mid-step failing the step, and a step whose frames stop being drawn (`RenderingServer.render_loop_enabled = false`) ending at its deadline and freeing the next call.

  It also covers `wait_for` on each condition kind (a node appearing, a property, an int matched by a JSON number, a signal with its arguments and while paused, an expression), its parse error, its timeout with `last`, a signal timeout without it, a node freed mid-wait, and a missing property refused.

  It also covers an expression on a member the script lacks refused at once, a property wait while paused refused, a check-once wait (`timeoutMs: 0`) met and unmet while paused, and a wait past its `options.maxWallMs` ending unmet with `wallCapped: true`.

  It also covers `uiChanged` (refused with no gesture, a panel a click opened reported and the baseline then used up, a press and a separate release still compared with the UI before the press, a tooltip not counted, a focus move by key). The fixture's `time_probe.tscn` is added by `run_script` after each reset.

  `StepInputTests` (the `time` group, on `SharedProbeSession`, with `Engine.max_fps` capped at 20 and restored so every frame runs a physics tick) covers a step's riding input: a `probe_jump` action riding frame 3 just-pressed in that frame's `_process` and at the next frame's first tick, and the same action sent while paused never just-pressed.

  It also covers a riding key opening a panel under `until: {uiChanged: true}`, `inputNotSent` and `held` after an early `until`, and an unknown key failing the step at its frame with `held` in the error.

  `StepInputValidationTests` (unit) pins its refusals, the press-and-release expansion, the sort and the 100-event cap, and `tests/bridge/test_step.gd` the schedule by frame, `_gesture_playing` on every ending and `held`.

  `BatchTests` covers a passing batch (input, a property assertion, `no_errors`, a path-only screenshot), a stop at the first failed assertion and at a tool error, an assertion checked once while paused, `no_errors` failing on a raised error, expression, wait and screenshot assertions, and the deadline ending a batch while the session still answers.

  `BatchValidationTests` and `BatchDispatchTests` (unit) cover every pre-run refusal, the batchable tool set, a wrong-typed argument, an unexpected exception keeping earlier steps, session precedence and client cancellation.

  They also cover parallel groups (the size, nesting, member and shared-session refusals, start order by write, a failed member cancelling the rest with `sent`, the group's entry and `failedAt`, the deadline and a client cancel inside a group, and `startMs`/`endMs`).

  They also cover `no_errors` over several sessions (the `sessions` refusals, on a tool step or member included and with `session`; `"all"` covering the sessions another step addresses; a pass listing the sessions it checked; one block per failing session).

  They also cover `errorsElsewhere` (each error on one entry, a group's for the sessions no member addresses and the errors outside a member's own call, a cancelled member's session counting as not addressed, none on a member or in a one-session batch, the cap of 20 with the omitted count, a cursor above its feed's mark reading from 0). `ErrorReportTests` covers `ErrorReport.Shape` beside `AddTo`.

  `RecordingTests` (needs ffmpeg and ffprobe on `PATH`) covers a recorded run leaving an AVI with 60 fps video and audio, marks cutting h264/aac `.mp4` clips of exactly the marked frame count and deleting the full file, and `dropIdle` keeping exactly the frames drawn during calls (the clip's video packets equal the call ranges' frame sum, with aac audio).

  It also covers, in `ADropIdleClipKeepsAHoldInsideACallAndDropsTheGapsBetweenCalls`, a hold inside a call kept and the gaps between calls dropped.

  It also covers the full file kept when `FFMPEG_PATH` names a missing file, a game that quits itself being cut, a restart finishing the old recording, `record_mark` on a quiet session that does not record refused with the fix, and a movie run's mark reporting `mode: "movie"` and `options` refused there.

  `RecordingMarksTests` and `GodotCommandLineTests` (unit) cover mark ordering, a mark closing the requests the bridge lists as open, the encode, the dropIdle filter text and the scripts' arguments with their write and delete around a passing and a failing encode, the copy arguments, and the cut ceiling's scaling.

  They also cover a failed encode falling back to a copied `.avi` (through `CutClipsAsync`'s runner seam), `dropIdle` refused without `record`, the refused engine flags and a killed or missing movie never reported as a good path.

  `WarmHeadlessTests` covers the warm host: two ops answered by one pid, a file written outside between them answered by a new pid that reads it, a host killed between requests replaced, the fixture folder deletable once the harness disposes, and a C# project run cold.

  `HeadlessTests` covers `validate` (a parse error with its line, the versioned sweep, a red C# build still checking GDScript, a new `class_name` known after the import and a newer one re-imported once, an autoload freed before its `_ready`, an autoload `_init` error reported, an error grouped under the file it names).

  For `validate` it also covers a missing C# class under its script, and one reached only through an instanced scene, reported once however many targets reach it, no request or result file and no marked `override.cfg` left behind, a scene read and edit beside a live session, and a C# rebuild beside a live C# game.

  It also covers `get_scene_file_tree` (no script run, an instanced and an inherited scene expanded, `root`, paging, a broken scene refused with its parse error under `Godot logged:`).

  `HeadlessSceneTests` covers a red C# build (a save and a batch `attach_script` refused quoting `CsProbeNode.cs:10: CS1002` and `Debug`; `create_scene` and `get_scene_file_tree` under a `.cs` autoload reporting `csharp.build == "failed"` and no symptom lines, while a GDScript autoload that is not a Node still reports), and `create_scene` (the root's name and uid, overwrite, a non-Node type).

  It also covers the uids `attach_script` and `create_scene` create known to a plain run outside the server (appended to an imported project's uid cache, its earlier entries kept; no cache made in a project never imported), and `save_scene` (header and `ext_resource` uids kept, the source's own ext uids kept, an inherited scene kept inherited, save-as uids, a scene instancing a C# scene refused under a red build with the file unchanged).

  It also covers `delete_nodes` (the root, a node inside an instance or inherited from the base refused with the file unchanged, an instance root, an ancestor and its descendant together, a red C# build) and `attach_script` (the previous script, a base type that does not fit, a script class base, a parse error quoted, an inherited override, C# with a green and a red build).

  It also covers `duplicate_node` (an instance kept an instance, an editable instance, groups, outbound connections, names, parents) and `load_sprite` (a `.tres`, a new PNG imported first, a node or texture of the wrong kind, a missing texture importing nothing).

  `HeadlessValidationTests` (unit) covers the argument refusals, the 500-file cap and a sweep outside git, and `HeadlessSceneValidationTests` (unit) the node-path, new-file, extension, case, unscanned-folder and list-size refusals and the import-needed rule.

  `HeadlessPropertyTests` covers `add_node` (classes, script classes, instanced scenes not baked, properties set first, an editable instance's child as parent, the refused names, types and self-instancing).

  It also covers `set_node_properties` (read-back, an exported `Array[int]`, a texture by path, a Node export by path, null clearing, inherited and editable-instance overrides, all-or-nothing in both phases, an `Array[Node2D]` export refused as an array of an Object type, a non-zero anchor in Position layout refused by both tools while a zero one and one after `layout_mode` 1 take).

  It also covers `get_node_properties` (paths, `changedOnly` through instances, a missing node, an `_init` value). `HeadlessPropertyValidationTests` (unit) covers its argument refusals.

  `HeadlessSignalTests` covers `get_node_signals` (persistent connections, binds, inherited connections, C# signals, the unbuilt-C# warning) and `connect_signal` (the saved line, binds converted by parameter type, the arity and conversion refusals, an Object-array bind refused with the reason, an existing connection, a source inside an instance refused and a target there saved, an editable instance's child, a C# method under a red build).

  It also covers `disconnect_signal` (a bound connection, an inherited one refused naming its scene, a missing one). `HeadlessSignalValidationTests` (unit) covers its argument refusals.

  `HeadlessMeshTests` covers `export_mesh_library` (the editor's walk, local transforms, the composed navigation mesh, a non-Node3D parent, shadow casting, duplicate names reported in `replaced`, a surface override copied, an external shape kept a reference, `.res` output, the uid kept on a `.tres` overwrite).

  For `export_mesh_library` it also covers the refusals, a library used through an instanced scene or a resource file refused, and a cyclic project with a missing dependency exporting an unrelated library. `HeadlessMeshValidationTests` (unit) covers its argument refusals.

  `HeadlessBatchTests` covers `batch_scene_operations` (three edits saved once, a failing step saving and writing nothing, a library export before a failure writing nothing, an export over a library an earlier step attached refused, an export seeing an earlier step's node, an export-only batch leaving the scene untouched, a never-imported PNG imported first).

  `HeadlessXscnTests` (the `scene` group) covers the `.xscn` format through a stand-in C# loader and saver (create, edit and save-as keeping the comment and the `.uid` file, a refused save-as leaving no file, `validate`, the build-first hint, a scene that loaded with errors refused).

  `HeadlessLoadErrorTests` (the `scene` group, on the warm host) covers the load-error refusal. `HeadlessBatchValidationTests` (unit) covers the batch's step count, tool, key, type, duplicate-output and per-tool refusals, and each step's args pinned to its tool's schema.

  `HeadlessRunnerTests` (unit) covers a failed op's message carrying Godot's logged errors (warnings left out, the 20 cap).

  `DesktopProcessTests` (unit, Windows) covers the quiet start's command line (read back through `CommandLineToArgvW`) and environment block.

  `SessionAttachTests` covers a headless run leaving a live session's override in place and removing one no live session holds, and an attach waiting for the prep lock before it writes the override.

  `WatchdogTests` covers a `run_script` stuck in `OS.delay_msec` reported as stuck with the game's own pid (Godot.exe, not the wrapper) and near-zero CPU, a script awaiting a timer past its timeout reported as busy, `stop_project` killing a stuck game in under 4 s, and a healthy game still quitting gracefully.

  `PrepTests` covers an unbuilt `CsProbe` copy built by `run_project` and then reported up to date, a red build's refusal naming the `Debug` configuration, `prepare: "never"` launching it unbuilt, a broken `.cs` refusing the launch with its error and leaving no session, InputProbe needing no import, a deleted import cache re-imported, and two launches at once on a folder needing an import importing once.

  It also covers an import refused while another session's game runs on the folder, and the Compile-items listing running through a prepWrapper, and a wrapper that stops it (exit 124) refusing it.

  `RestartTests` covers an edited C# method rebuilt under the same session with its error `seq` continuing and a second restart reporting up to date, a broken `.cs` leaving the old game running, the scene and arguments kept (the window size for `--resolution`, since Godot strips the engine options it reads from `OS.get_cmdline_args()`) with the output marker, the override kept across a restart and gone after stop, a game that quit started again, and an attached session refused.

  `BaselineTests` covers a saved baseline matching itself, a colour change counted with its bounding box and diff, a cropped baseline compared without a crop argument, the tolerance edge, a missing baseline, overwrite refused and allowed, and a size mismatch after a relaunch at another resolution (a letterboxed 1000x900 window captures 1000x562: the 640x360 viewport scaled, without the bars).

  `McpServerSmokeTests` drives the built server over stdio with the SDK's `McpClient`, and pins every tool's annotations; it also kills the server and sees its game quit by itself.

  `HelperCacheTests` (unit) cover the C# helper's cache copies (named by content hash and reused, a changed byte giving a new copy, an incomplete copy rebuilt, a complete one that appears not deleted, the prune and a locked folder it skips).

  `CSharpBridgeTests` (unit) cover the refusals before the bridge is asked, the reply parsing and the cached copy (found again per build stamp without reading the build, a new copy when the build changes).

  `tests/bridge/test_dotnet.gd` covers the bridge's `dotnet` module with a fake loader (the argument refusals, a failed load named and remembered, the error variable, a missing callable, one load per process, the reply passed through byte for byte).

  `GameToolTests` (the `csharp` group, on `Fixtures/SharedCsToolsSession`, which adds the fixture's `Tools` autoload to its copy at run time, since a C# autoload would change the red-build scene tests' logged errors) covers each owner kind, every unavailable reason, paging, a stale build, owners re-read after the tree changes, and a game built without marks on `SharedCsUnmarkedSession`.

  `CSharpToolTests` (the `csharp` group, on `Fixtures/SharedCsProbeSession`: a CsProbe built and launched once per class, its helper copies in a temp cache rather than `%LOCALAPPDATA%`) covers the helper in a running game: loaded into the load context holding the game's `GodotSharp` and reading the scene root's C# type by instance id, a second call not loading the extension again, and a GDScript project refused before the bridge is asked (its own InputProbe launch).

  It also covers `cs_members` on it (both `Hit` overloads and a private field of `CsTargets`, added at run time, with the generator's and Godot's members left out; a static class by type name; the name filter; `nonPublic: false`; a script-less node, an unknown type and an old handle refused; paging).

  It also covers `cs_get`/`cs_set` on it (a private record field Godot reads as null, a dotted path into a list, an enum set by name and read back, a kept handle used as a target, a static read and set by type name, a method name refused, a clamping setter's value put back, a handle set into an interface member, `keep`'s null and value-type warnings, a Godot dictionary's absent key refused).

  It also covers `cs_call` on it (`Hit` by signature, `Echo<T>` with `typeArgs`, an awaited `Task<int>`, a handle into an interface parameter, a thrown exception with its stack, an ambiguous call listing each signature, a `Task` past its `timeoutMs`, a static by type name, a Godot method refused, a node made by `.ctor` freed without `keep`).

  It also covers a `wait_for` expression on an unregistered `List<int>` property refused naming `cs_get`.

  It also covers `run_csharp` building a record for a public method, reaching an internal one through `Call` and calling one directly, a missing `Node(path)` and a missing `cs_get` node naming the base as `inspect_node` does, and a path and a bare name finding the same node in C# and GDScript.

  It also covers `run_csharp` awaiting across frames, a compile error naming the snippet's line, a stale build refused (the dll moved aside for an MVID-patched copy and restored), and a thrown exception whose stack names `snippet:line`.

  `tests/bridge/test_dotnet.gd` also covers a pending reply polled until done, one past its deadline forgotten, and a finished reply not polled.

  `MemberListingTests` (unit) cover Core's listing rules and `CSharpValidationTests` (unit) the C# tools' target, page, member, `maxDepth` and `timeoutMs` refusals.
- Shared helpers are in `tests/GodotMcp.TestSupport` (a library, not a test project), among them `RecordingLogger` (a logger a test reads back) and `Links` (`MakeJunction`, `MakeHardLink`); a helper a second test file needs moves there rather than being copied.
- **GDScript unit** (`tests/bridge`, `pwsh run.ps1 gdtest`): a minimal Godot project with no autoloads whose `run_tests.gd` (a SceneTree script) runs every `test_*` method of every `test_*.gd` in one headless process.

  Tests extend `gd_test.gd` (`assert_eq`, `assert_true`, `assert_approx`, each with a message) and load bridge scripts with `load_bridge_script`; the bridge's `_init` finds no endpoint there and stays off, so its helpers can be called without the tree. An engine error logged during a test fails it; a test that makes the engine log one on purpose takes it from the runner's recorder (`Engine.get_main_loop().get("_recorder").take()`, as `test_call_now_answers_the_callv_refusal_string_when_the_engine_refuses_the_call` in `test_capture_frames.gd` does), which returns the errors and clears them. An `emit_signal` `callv` with no arguments pushes two errors: `_emit_signal`'s `ERR_INVALID_PARAMETER` in `object.cpp`, then `callv`'s refusal.

  It covers the JSON module (`to_json`, its Node paths and Resource shapes, and `from_json` with each converter and its refusal (typed arrays and dictionaries in both hint forms, a parameter's `ARRAY_TYPE`/`DICTIONARY_TYPE` and an export's `TYPE_STRING` spec, enum element hints kept, Object and Resource elements refused with the reason), Resource input and script-class resources included).

  It also covers `from_json` finding a script class, or one derived from the hinted class, through the global class list, which the import before a stale run fills; the `.uid` files that import writes beside the scripts are committed.

  It also covers `_parse_button` (`test_input.gd`, the input module), the target module's carry-out of SubViewports and embedded windows, its Stop walk, offsets and embedded-window grab rects (`test_targets.gd`, with the same-instance hit), and shown text per class, text matching, near misses, name hints and ambiguity (`test_text_targets.gd`).

  It also covers the scale of a `scroll`'s pan notch on Godot 4.8 (`test_pan.gd`: each class that takes a pan, one at its end, one inside a SubViewport) and the fullscreen shortcut a park turns off (`test_window.gd`).

  It also covers `describe_class`'s reader (`test_class_info.gd`: the edit distance, suggestions, own and inherited members, method paging, properties of usage none listed without a default, and `JsonTestResource` read as a script class) and the `uiChanged` snapshot diff (`test_ui_snapshot.gd`: appeared and disappeared, the 20-path cap with full counts, focus and popup only when changed).

  It also covers the preview's width guard, `headless/operations.gd`'s request parsing and error grouping (`test_operations.gd` loads it from `../../headless/`), the warm host's frames, replies and start slice (`test_host.gd`), the logger's entry shaping and script location, and the gamepad's names and ranges.

  It also covers the preview camera's framing (`test_preview.gd`), the baseline compare (tolerance edges, alpha, the bounding box, format conversion, a size mismatch, the diff image), `headless/scene_mesh.gd`'s deferred write (`pending_writes` leaves no file until `write_pending`), and `headless/scene_files.gd`'s `dependency_closure` (a chain, a cycle, a missing file; `test_scene_files.gd`).

  It also covers the dormant bridge (`test_dormant.gd`: the mode choice, the attach and join file parse, the dormant file (written to `.tmp` and renamed), a poll taking an attach file written after the game went dormant (each token once, the join file preferred, a malformed one warned about once, a read racing the delete silent), whether a game goes dormant again, and the held input and parked window it gives back).

  The fired listener is covered by `test_fired.gd`: the noise and `_` names left out, the kept names cached per class and script, the chain's end and the root's `gui_focus_changed`, the bridge's and a popup's internal nodes left out, a `ButtonGroup`'s buttons, `leftTree` keeping the topmost, the 200-entry cap, a motion `input_event` left out, listener counting, a nested emission's order and when the physics wait is due.

  Pure bridge logic belongs here rather than in an integration test, which costs a Godot launch each. The runner's root is not yet in a tree while `_initialize` runs the tests, so a path through `Node.get_path()` logs an engine error there and fails; such a path is tested in an itest.
- **Headless capture** (`HeadlessCaptureTests` in the `reads` itest group, and `tests/bridge/test_frame.gd`): the itest runs the InputProbe with `--headless` and proves `take_screenshot`, `capture_frames` and `compare_screenshot` refuse with no engine error in `get_errors` and the game still answering; the gdtest covers the frame module's refusal, the null `grab_frame`, a stepped screenshot's refusal and a wait's warning.
- **Watch bus tracks** (`tracks.audio.buses`): `tests/bridge/test_watch_buses.gd` (gdtest; peaks come through the watch's `bus_peak` seam, since gdtest mixes nothing): heard ranges and their breaks, the threshold edge, the first maximum, change points, a bus removed or renamed mid-window, `"*"` and `busesSkipped`, the Master mute warning, the `time_scale` warning and a buses-only watch.

  `WatchAudioValidationTests` covers the bus checks, `WatchAudioTimelineTests` the heard cut (the ranges themselves are built in the bridge), and itest `WatchAudioTests` reads an added bus while a tone plays, at -80 dB and muted, Master under `mute`, a missing bus and a buses-only watch, asserting `heard` with inequalities only. `SharedProbeSession`'s reset script also restores audio: it turns the bridge's mute off, removes every bus past Master and resets Master's volume, mute and solo.
- **UI-change wait** (`wait_for {uiChanged}`): `tests/bridge/test_conditions.gd` covers the `true` and `"now"` probes (`"now"` replacing a pending baseline and met by a change after it, `true` refused with none pending); `TimeValidationTests`, `BatchValidationTests` and `CaptureFramesValidationTests` (unit) cover the value refusal (`false`, `"later"`, `3`; the `step N: ` prefix in a batch), `"now"` with a node, and `options.start` refusing either value.
- **Text wait** (`wait_for {text}`): `tests/bridge/test_conditions.gd` covers the pure decision `text_answer` through stand-ins (an appear met with its value, a leave held then met, case kept, trimmed, two matches failing an appear and holding a leave, a missing `under`); `TimeTests` covers the live walk (a hidden Control, a hidden or missing `under`, `under` scoping); `TimeValidationTests`, `BatchValidationTests` and `CaptureFramesValidationTests` (unit) cover the refusals.
- **Settled wait** (`wait_for {node, stable}`): `tests/bridge/test_conditions.gd` covers the pure count `settled_answer` (met after `stable` held frames and not before, a change resetting it, two checks in one frame counting once, a missing reading resetting it), `missing_subname` and the no-rect failure.

  `TimeTests` covers the live wait (a moving Control met with its final rect, `then.call` pressing it where it settled, a wait that keeps moving timing out with its count, a property path, a missing sub-name failing naming it, a Node2D or Node3D's `global_transform`, a node with no rect refused, a `frame_control` `until`).

  `TimeValidationTests`, `BatchValidationTests` and `CaptureFramesValidationTests` (unit) cover the range, `equals`, check-once and `options.start` refusals and the default timeout that grows with `stable`.
- **Walks of a `%Name` wait** (`wait_for` on a unique name): `tests/bridge/test_unique_conditions.gd` counts the scene walks through a counting inspector subclass (a missing `%Name`, a settled check and a property check of a found one each walk once; `_tree_root` is the seam that stands in for the tree).

  `TimeTests` covers a `%Shared` two scenes hold failing an exists, property, state, expression, stable and text-under wait with the ambiguity text, and a wait on `%Shared` failing once a second scene holds it mid-wait.
- **State wait** (`wait_for {node, state, equals}`, a `frame_control` `until` and `batch_drive`'s `state` assertion): `tests/bridge/test_conditions.gd` covers the key-path reader `state_at` (the grammar of `get_game_state keys`, `$`, indexes, a missing key not met, a cut marker ending the walk) and the probe's answers (a node outside the `mcp_state` group, a node with no state), `test_state.gd` covers `read_one`.

  `TimeValidationTests`, `BatchValidationTests` and `CaptureFramesValidationTests` (unit) cover the refusals (blank `state`, `property` or `stable` with it, no `equals`, a capture `start`), edge, call and check-once being accepted, and the assertion's missing-field text and default `timeoutMs` of 0.

  `TimeValidationTests` also covers `options.maxWallMs` refused out of range, not whole, or with `timeoutMs: 0`, and accepted in range without being sent to the bridge, and an output wait past its cap ending unmet with `wallCapped: true`.

  Itest `TimeTests` covers the live wait on a GDScript node (met when the key changes, a missing key timing out with `last` null, a node outside the group, edge, check-once while paused, a step `until`), `StateTests` the `batch_drive` assertion's pass and failure text, and `CSharpStateTests` a wait and a step `until` on a C# node through the helper.
  The CsProbe fixture's `Counter` node (`CounterState`, an anonymous-type `_McpState` of `Turn` and `Seats[{Name, Hp}]`) changes only when the test calls its `Arm()`, which raises the turn three process frames later, so a wait has a change to meet and nothing else moves it.

  A scratch step's `GetStepUntil` wait: `ScratchUntilTests` (unit) covers the answer turned into one `wait_for` (a null or empty answer a paced step, the pace as `timeoutMs` and five times the hang guard in game time at the scene's time scale as `limitGameMs`, `PlayStep` as the call), the early read before the walk and its cache, and the ceiling counting an until step at its guard.

  It also covers the step errors for a refused, hung or non-condition until and a clock that stood still or ran only part of its guard, a refused `PlayStep` callv reading as its feed entry, the figures of a wait reply, and an unmet until stopping the scene under `keepGoing`.

  It also covers `ScratchRun.Unreproduced`, which leaves over the early-read entries a step's own window does not log again (a multiset match on type, message, file, line and function, a new sequence number not counting).

  A background scratch run: `ScratchBackgroundTests` (unit) covers the end races (a stop and a finish leaving one completion line, last; the first end reason winning), nothing running or playing after the completion line, the log's line breaks stripped so a step name cannot form a completion line, a run id of the wrong form refused before any path is built, and a status write blocked by an open reader skipped.

  It also covers a stop of a finished run writing nothing, the finished list keeping the last twenty, a registration refused after the exit has begun, and an unnamed call finding no session a background run holds while its name still does.

  Itest `ScratchBackgroundTests` (its own `scratchbackground` group, in the runtime lane) runs a background run from its immediate return through its playing scene to the completion line and the synchronous result's shape, a stop mid-run (completion line, no game left running), a second run refused while one is live, and the server's exit interrupting a run mid-way.

  Itest `EditorTests` (its own `editor` group, in the untimed lane) runs `run_editor` on the `OpenedProbeProject` fixture, a copy of InputProbe the editor has opened once so later opens leave `git status` clean.

  It covers the quiet open listing the FileSystem dock, a click and a screenshot reaching the editor window, a stop closing the editor with the tree unchanged, a stop refused for unsaved scenes unless `discard`, the editor's environment holding no `GODOT_MCP_*` variable, and `restart_project` refused.

  Itest `EditorCSharpTests` (its own `editorcs` group, in the build lane and `$itestHeavyGroups` since it builds C#; the `RuntimeTools.Editor*.cs` rule selects it and `editor`) runs `editor {action: build}` on the `OpenedCsProbeProject` fixture, a built CsProbe copy the editor has opened once: a new member reaching the editor's script after the build with the open scenes unchanged, an unchanged tree answering `up-to-date`, and a red build refused with its errors.

  `EditorTests` covers the refusal of `build` on a project with no `.csproj` and a game the editor plays driven through an attached session (the attach, `play`, a scene-tree read, `stop`, a clean `git status` and no `override.cfg`).

  Unit `EditorSessionTests` and `EditorOutputNoiseTests` and the bridge test `tests/bridge/test_editor_mode.gd` cover the session kind, the output filter and the bridge's editor mode.

  Itests `ScratchFolderTests` (the `scratchfolder` group) and `ScratchFolderParallelTests` (the `scratchparallel` group) play the whole `tests/fixtures/InputProbe/scratch/` folder to its verdicts, one scene at a time and three at a time.

  They are split from `scratch` and from each other because each makes some 20 to 26 Godot launches in sequence, and launches slow under other work on the machine, so one group of both ran out its 300 s ceiling. A new scene in `tests/fixtures/InputProbe/scratch` must also be added to `ScratchFolderTests`' scene, verdict and pace lists and to its counts, since those facts must match the folder.

  Itest `ScratchExpectRunTests` (also in the `scratchfolder` group, on the same folder, which holds 21 scenes) plays `ScratchExitLine`, whose `_exit_tree` prints `[scratch] store folder removed: exit-line`, under `scratch.expect` and `scratch.expectFor`: the expected line keeps it green, and one it never prints turns it red with the pattern in `exit.missing`.

  Itest `ScratchUntilRunTests` (its own `scratchuntil` group, with its scenes in `tests/fixtures/InputProbe/scratch_until/` so the folder facts never play them) plays scenes whose steps end on a signal or an expression until, an until slower than its pace that still passes, an until that never holds and hangs at a guard of seconds, and a `GetStepUntil` that raises on its early read.

  It also plays one that logs an error from a joined thread inside its first read (`ScratchUntilReadThreadError`) and an unmet until whose first read does the same (`ScratchUntilUnmetThreadError`, whose failure text stays the unmet one), and an until the bridge refuses or that is no condition.

  `ScratchCSharpStateTests` (the `csharp` group) plays a C# scene whose step ends on a `state` until read through the helper.

  Itest `ScratchLookRunTests` (also the `scratch` group) covers `options.watch` (a watch armed before the first step sees the note before it and every step's note; a track naming a node the scene lacks is a warning and the scene still passes) and `options.windowed` (a windowed background scene's session takes a screenshot while it walks).

  It also covers a step's `GetStepShotUntil` shot condition with scenes in `tests/fixtures/InputProbe/scratch_shot/` (a paced step shot on the condition's first frame within the pace, an until step shot on its condition's first drawn frame before the until is met, an until step with no shot condition keeping its met-frame shot, a condition that never holds as the warning, and no `has_method` ask without `options.capture`).

  `tests/bridge/test_mid_shot.gd` (gdtest) covers the bridge's `shotWhen` check on a wait.

  Itest `ScratchCommandRunTests` (the `scratch` group) runs `--run-scratches` over the probe's green and push-error scenes for its exit codes and verdict lines, a `--steps` run that plays only the selected step, a `--batch` run whose batches come back as entries of their own, a `--ceiling` that kills a scene past it, and a `--windowed --capture` run whose `shots:` folder holds the shots; unit `ScratchCommandTests` pins its parser and its lines.

  Itest `ScratchRunnerTests` (the `scratch` group) covers a scene's verdict (boot errors, a root without the protocol, a step that pushes an error, a timer's line, a leak at exit), the ceilings that kill a step or a scene, the exit, the sessions a run names and leaves, and a scene red only beside another being played again alone and passing.

  The last uses `tests/fixtures/InputProbe/scratch_beside/`: `ScratchHolder` and `ScratchBesideHeld` rendezvous through marker files in `res://.godot/` (`scratch_held.marker`, `scratch_looked.marker`, `scratch_beside_held.plays`), so the second is red only while the first runs, whatever order the engines boot in.

  Itests `ScratchStepsRunTests` (the `scratchsteps` group, runtime lane) and `ScratchPaceRunTests` (the `scratchpace` group, build lane, heavy because it builds C#) share the abstract `ScratchRunBase` (the probe copy, the dispose and `RunAsync`) with `ScratchRunnerTests`.

  The first covers `keepGoing`, `only: "red"`, `details`, `detailChars`, step selection (`steps`, a steps map, a hidden step's mark) and the partial run playing the scene in `tests/fixtures/InputProbe/scratch_setup/` (copied in as the probe's `scratch` folder, so the folder facts never play it) under `scratch.setup`.

  The second covers a step's own pace, the time scale and its opt-out, the wait after the last step (and `exitHold`, on `ScratchExitHold`), a pace key matching no step, and the C# scratch fact.

  That fixture, `ScratchQuitInHold`, `ScratchHoldFromCut` and the feed-window fixtures `scratch_late_error.gd` and `scratch_step_pace_after.gd` start their timers in their last step's own step function, so the hold they land in is measured from that step's cut and server latency does not move it. `TheExitHoldIsMeasuredFromTheLastStepsCut` pins that through a warning judged only under `warnings: "red"`.

  A scene script extending `scratch_probe.gd` must not name a member `_note`, `_names`, `_steps` or `_current`: they are the base's own, and a step method named `_note()` made the scene fail to parse (`Parse Error: Member "_note" is not a function`), so it came back red at the boot with no steps.
- **Output wait** (`wait_for {output}`, a `batch_drive` `wait` assertion): `OutputWait.Scan` (unit `WaitOutputValidationTests`) matches a held line above its stream's mark, uncut, and reports its stream, number, capture groups (null for one that did not match) and `at`, the drive time it was received (`OutputBufferTests` covers the times rolling with the ring), scanning stdout first for `any`, with a pattern over its one-second match timeout failing the wait.

  `TimeTests` covers a line a later script prints, a check-once wait from an `after` mark, and a timeout with both `last` streams; `MultiSessionTests` waits for the guest's `[net] joined` line and has a batch output assertion wait on the count it prints.

  `WaitOutputValidationTests` and `BatchValidationTests` (unit) cover the refusals (blank or invalid `output`, a bad `stream`, a negative `after`, check-once without `after`, `screenshot`, `then`, `call` and `edge`) and a `fired` assertion refusing `output`, `stream` and `after`.
- **Output destinations** (`save_screenshot`'s `path`; unit, `tests/GodotMcp.Tests/Tools`): `ScreenshotPathValidationTests` covers the project rules (relative, absolute and `res://` paths, `.png`, `.godot`, streams, short names, junctions, overwrite, saving and the file that appeared since the check) and the project's checkout `.tmp` folder.

  `OutputDestinationTests` builds a real main checkout with `git worktree add` and covers the whole worktree opening when it tracks the project, the main checkout's `.tmp` only, `.git` and another `.godot` refused, drive-relative and device names, and junctions (into the main checkout, to a missing target, into `.git`).

  It also covers a hard link and a symlink planted since the check left alone, a forged worktree the main checkout does not list, a checkout that does not track the project, and a capture from outside the screenshots folder.
- **Process sessions** (`run_process`, and `stop_project` and `restart_project` on one): unit `RunProcessValidationTests` (`tests/GodotMcp.Tests/Tools`) covers the refusals (no `godot-mcp.json`, an empty `projectPath`, an unknown name listing every declared process or `none`), the default session name fitted from the process's key, the call's `args` appended after the command, and a program with a folder in it resolved against the project folder while a bare one is left to `PATH`.

  It covers the call's `ready` too: replacing the profile's whole, the profile's used when the call gives none, a missing or empty `output`, an invalid pattern, a timeout outside 1 to 600000, and the 60000 default.

  `ProjectProfileTests` covers the `processes` section: every field and the 60000 ms default, an unknown key, a wrong type, an empty `command`, a duplicate name, an absolute or escaping `cwd`, a bad `ready.output`, a `timeoutMs` outside 1 to 600000, and `IsInsideFolder`'s edges.

  Itest `ProcessSessionTests` (the `sessions` group) runs on an InputProbe copy that takes the fixture's top-level `ticker.ps1`, which prints a line a second and starts `ticker-child.ps1`, `ticker-once.ps1`, which prints one line and exits, and `ticker-fails.ps1`, which prints a stderr line and exits 1.

  It covers a start's `{session, processId, log, command}`, a `ready` line met at launch with its stream and milliseconds, a `ready` timeout quoting the pattern and load-adjusted seconds and stopping the tree, and a process that exits before its line quoting its last stderr lines.
  It also covers `list_sessions`' `kind: "process"` with a null `gameProcessId`, the ticker's line through `get_debug_output` and `wait_for {output}`, a runtime tool's refusal, and a passing `batch_drive` output assertion beside a tool step refused before any step runs.

  `stop_project` returns `{kind: "process", killed: true, alreadyExited: false, exitCode: null}` and ends the child with the job, and a process that exits on its own stays listed as stopped while its child still ends.

  `restart_project` starts the stored command and arguments again, keeps the output buffer numbering (an `after` mark reads the new process's line), leaves `previousExitCode` out when the job ended the old process, and waits on the new process's ready line; a start failure leaves the session stoppable, and one after the server's shutdown is refused.

  `SessionArmTests` pins that a live process session binds neither a folder's arm nor a preview's quiet and shut-out settings; `McpServerSmokeTests` and `ToolClassesTests` count the tool and its class.
- **Watch audio tracks** (`tracks.audio.players`): `tests/bridge/test_watch_audio.gd` (gdtest, stub players only, since `run_tests.gd` runs inside `_initialize` before the root is in the tree and a real player cannot play).

  The gdtest covers a start per greater playback id, a revert to an older voice reading none, the end reasons in their order, `stream_paused` as pause and resume, no event and no error for an idle player, paused-frame reads, a player followed once however often it enters, the 200-player and 1000-voice caps, a freed player making room, a 3D player outside the tree, the start reply, the disconnects at finish and drop, an `under` that does not exist).

  `WatchAudioValidationTests` (unit: the shape, `players` or `buses` required, an empty `under`, audio counted as a track) and `WatchAudioTimelineTests` (unit: fair shares, counts, drops, previews, the cuts).

  Itest `WatchAudioTests` (the `time` group, on the shared InputProbe session) plays real tones on a `click`, a `queue_free`, a `stop`, a `frame_control` pause, a fire-and-forget player, a polyphonic player and 2D and 3D players. A `bridge/` change selects every itest group, so the module needs no `$itestRules` row.
- **Watch drive time** (`at`, `clockErrorMs`): `tests/bridge/test_watch.gd` and `test_watch_audio.gd` pin the tick each item carries (a point's and a voice's the frame's start, shared by every track in it, a voice's in paused frames too; an event's its own, last).

  `WatchStampsTests` (unit) covers the conversion of a point's, event's and voice's tick to `at`, one read of the bounds giving every item one offset and the timeline `clockErrorMs` once, null `at` and no `clockErrorMs` with no bounds, an item one short getting a null appended, no raw tick left anywhere, and a monitors-only reply getting no `clockErrorMs`.

  `WatchStampWireTests` (unit, over a fake bridge) covers a `run` converting points and events and an extra clock ping on wide bounds converted on its pong. `WatchTimelineTests` and `WatchAudioTimelineTests` cover that `at` survives a value preview, the thinning cut and the fair share.

  Itest `WatchTests` reads that every point and the event end with `at`, the stamps never decrease, the event's `at` falls between its frame's point and the next, and `clockErrorMs` is present.
- **Capture helper** (`src/GodotMcp.Capture`): `CaptureArgsTests` (unit, `tests/GodotMcp.Tests/Capture`) covers the arguments (every one parsed, the probe needing no deadline, a missing `--hwnd`, a missing value, a non-positive number, the dropped flags refused as unknown, audio needing both its arguments).

  It also covers the crop (malformed forms refused, one outside the item refused naming both rectangles, one past the int range refused rather than wrapped) and the even padding with the probe line.

  `AudioTimelineTests` (unit) covers the placement of loopback packets by device timestamp (a gap, a late packet, an overlap, the 2 ms continuation, an uncertain timestamp appended, the silence floor). `InstallationTests` covers the helper's lookup beside the server, in the checkout and null.

  `FrameStreamTests` (unit) covers the stream's header and frame records, the count of whole frames, the strictly increasing stamps, the closing frame, a passed deadline winning over a closed window and the clip's length; `MinimizedSpansTests` the minimized spans, an open one ending with the clip.

  `CaptureHelperTests` (itest, the `capture` group in the `timing` lane, light slot, on the visible desktop) runs the helper alone against a not-quiet InputProbe window.

  The window is launched unfocused through the `SessionRegistry.LaunchesUnfocused` test seam (the override's `window/size/no_focus=true` and `window/size/mode=1` without the park, so the window is created minimized with `WS_EX_NOACTIVATE`; what keeps the user's foreground is that flag together with Windows' foreground lock, since `SW_SHOWMINIMIZED` is documented as activating).

  Windows.Graphics.Capture still records the window covered or behind, as measured for GMCP-119. `TheFirstFrameLeavesWithTheAudioClocksStart` (at fps 1, under 250 ms of audio before the first frame; the pipe connect is asserted first) keeps the sound starting with the picture.

  The harness (`SessionHarness`, `CaptureWindows`) finds the game's window (the launch's child other than `conhost.exe`, checked against the hello's pid and window), restores it without activating it (`ShowWindowAsync(SW_SHOWNOACTIVATE)`), then pushes it behind other windows (`SetWindowPos(HWND_BOTTOM)`, async). The order is fixed: pushing first left the window on top in 1 run of 3.
  Measured, the window is above the user's foreground window for about 4 ms, against about 222 ms for a push alone and the whole launch with no push.
  Before a test gets its session, the harness asserts the window is restored at the project's size (640x360); the restore and z-order waits are 60 s hang guards that end at once if the game exits or the restore loop fails.
  The restore loop checks the session's hello only once a launch or restart has returned, since a restart's new run is the session's before its hello is and the pid read until then is the old game's. The capture group and `RealtimeRecordingTests` are the only classes that set `launchesUnfocused`.

  `CaptureHelperTests`: `--probe` names the size, and the helper captures until its 2 s deadline by its own clock (its `N frames in S s` and `the clip lasts S s` lines). Its ffmpeg runs with `RealtimeEncode.EncodeArguments`.

  The frames it wrote, piped into ffmpeg, make a clip at that size holding between one and that many frames (read back with `ffprobe -count_packets`, never the clip's length, which an encoder that reorders frames can understate; see the footgun on `stream=duration`).

  An offset crop with odd sides is padded to even and its middle frame, chosen by index, is not black, and a crop larger than the window exits 2 with its refusal on stderr and nothing on stdout.

  No timer armed at the helper's start may bound a reader of its stdout or stderr: a pipe write blocks until the reader makes room, so a slow run whose reader stopped wedges the helper in a frame write, where it never sees its window close. Each wait after the kill is a hang guard that names its step (the game's exit, the helper's window-closed line, the helper's exit) and quotes the helper's stderr.

  A window closed mid-capture, and one closed after the deadline while the reader is stopped, each leave a closing frame that repeats the one before it at the clip's end; `AWindowClosedAfterTheDeadlineLeavesTheClipsEndAtTheDeadline` pins that the deadline ends that clip.

  `AVisibleLaunchEndsBehindTheWindowInFront` fails when the window that had the foreground closes after the launch. It skips when that window is topmost (an always-on-top overlay), or is the shell's desktop or taskbar (class `Progman`, `WorkerW` or `Shell_TrayWnd`, or a window of `explorer`), since the game's window cannot end behind either, and when the foreground changes during it, since a re-activation cannot be told from the push. It needs ffmpeg and ffprobe on `PATH`.
- **Real-time recording** (`record_mark` on a session without `options.record`): unit `RealtimeRecordingTests` (`tests/GodotMcp.Tests/Session`, fake helper and ffmpeg processes on a fake `RealtimeEnvironment`) covers the start order (ffmpeg before the helper), the deadline file, the encoder choice and fallback, the end however it comes, the clip's numbers from bytes, the warnings, each failure keeping the `.mkv` and naming its log, and concurrent probes with their own logs.

  It also covers the clip's seconds coming from the helper's line, and from the server's own measure for a killed helper.
  `RealtimeSessionEndTests` (same folder) covers the session's end: a stop ends the capture before the game is told to quit and returns the clip, a detach waits for the clip and reports it (or none), a game that quits keeps its clip for one stop, and a clip that could not be finished, or whose finish a fault cancelled, is an error that does not fail the call.

  It also covers a `record_mark` `stop` and a `stop_project` at once returning the clip once, a `record_mark` `stop` on a finish that threw refused with its error once, a `start` while the end runs refused, a helper still running 10 s after the capture ended killed with a warning, `list_sessions`' running state and its absence while a start is in flight, and the result shapes.
  `RecordValidationTests` (`tests/GodotMcp.Tests/Tools`, fake games on a real registry) the option ranges and every refusal's text before a process starts; `RecordingMarksTests` a movie mark's `mode`; `ToolProcessPipeTests` the stdio modes on pwsh children (stdout kept, stdin kept and closed, the public wait still killing at the ceiling, a log not opened twice).

  Itest `RealtimeRecordingTests` (the `capture` group, visible desktop, light slot) records a not-quiet InputProbe window: the hello's handle is the game's main window, a `drag` of known `durationMs` between the marks makes a clip within `gap - 0.2 s` to `gap + 0.45 s` (the helper reads its deadline every 200 ms), the clip is the size `run_project` reported with an odd side rounded up to even,
  a frame matches a `take_screenshot` of the same moment within a mean channel difference of 6 (lossy H.264 cannot meet the baseline's 2),
  a quiet run is refused with the fix, and the `.mkv` is gone and the path an `.mp4`.

  Each end of the session returns the clip: `stop_project`, `restart_project` (as `previousRecording`), a game that quits, a `maxSeconds` end and `detach_project`.

  `AnEncoderStalledOverTheStopKeepsTheClipToTheStop` (file `RealtimeRecordingTests.EncoderStall.cs`) suspends ffmpeg over the stop, holds the clip and its last frame to at least the moments the test observed and the reported `seconds` to the file's own, which fails when nvenc reorders frames.
  The audio track: InputProbe's `ToneButton` plays `TonePlayer` (a 440 Hz tone built in code, `volume_db` -12). A visible run that clicks it records a clip with an audio stream whose `volumedetect` `max_volume` is above -60 dB (a tone sent at about -18 dBFS came back at -31.1 dB) and `audio: true` in the start and the clip; a `Mute` run gives `audio: false`, the no-audio warning and no audio stream; `options.audio: false` gives no stream and no warning.

  Unit `RealtimeAudioTests` covers the choice (not requested, muted, no pid, a pid), `RealtimeEncodeTests` the arguments with and without the pipe input per encoder, and unit `RealtimeRecordingTests` the helper's `--audio-pid` and `--audio-pipe` only with audio, the pipe input to ffmpeg, and the muted, no-pid and exit-4 warnings.

  `RealtimeRemuxTests` runs ffmpeg with the recording's arguments on a written `FrameStream`: the frames keep their capture times though read at once, their colours and their orientation.

  It needs ffmpeg and ffprobe on `PATH`. `run.ps1`'s `$itestRules` row for `RuntimeTools.Record*.cs` selects the `recording` and `capture` groups.
- **C# line length** (`tools/linelength.py`, tested by `tests/tools/test_linelength.py`): a line's characters without its ending (`\n` or `\r\n`), a byte-order mark not counted; a file that is not UTF-8 fails the check.
- **GDScript complexity** (`tools/gdcomplexity.py`, tested by `tests/tools/test_gdcomplexity.py`): cyclomatic complexity over gdtoolkit's parse tree, 1 plus each `if`/`elif`, loop, match branch after the first, `when` guard, ternary and `and`/`or`, lambdas counted in their function; length from the `func` line to its last line.

  `tools/gdcomplexity-baseline.txt` lists the `file:function` entries still over the limits (none today; a new function over a limit is split, never listed); it can only shrink, since an entry within the limits fails the check until it is deleted.
- **Drive** (`tools/drive.py`, tested by `tests/tools/test_drive.py` against the stand-in server `tests/tools/fake_mcp_server.py`): calls run in order, images saved, the first failure stopping the run, malformed calls files refused before a server starts, the server's stderr kept in its own file, a server that outlives its input killed, and the gate taking a drive by its exit status alone under `--no-markers`.
- **Engine switch** (`run.ps1 -Engine`, tested by `tests/tools/test_engine.py`): the refusals with no gate call; the gate options and log names of a routed `gdtest` and `itest`; and the `gdtest` import stamp, stale for another executable or version and removed before an import that then fails.
- **Shipped skills** (`tools/copy-skills.ps1`, tested by `tests/tools/test_copy_skills.py`): both skills copied and a stale copy replaced, `docs/TOOLS.md` shipped as `skill/TOOLS.md` with its sibling-doc links made GitHub URLs, a missing `SKILL.md` or `TOOLS.md` refused, an absolute drive path in a shipped file refused with its file and line while a URL passes, and the real tree shipping clean.
- **Install** (`tools/install.ps1`, tested by `tests/tools/test_install.py`, Windows only): a fresh layout (the launcher, the `current` pointer, one version folder, `VERSION`), a second install of one build getting the next suffix and keeping the previous version, a junction pointing elsewhere replaced, and a real folder at the link refused and left alone.

  It also covers a missing `SKILL.md`, launcher or published dll refused before the install folder is touched, a versionless dll refused, a version that fails its start check never named by `current`, and the `godot-agent-sweep` junction.

  A sweep that cannot start reported without failing the install while one exiting non-zero fails it.

  A running server left running, and its version folder kept until it stops; a file held open in an old version keeping its folder whole; a held `install.lock` waiting, then refusing; a running launcher renamed aside, replaced and its `.old-*` file removed once it stops; and the `current` pointer replaced under a concurrent reader (under both shells) never read missing or partial, counted and not timed.

  A flat install's running server stopped and named (session and project, a known session with no transcript, an unknown client), through `tests/tools/fake_installed_server.py`, which runs a copied `PING.EXE` as `godot-mcp.exe` under a parent carrying `--session-id` and writes a transcript under a temp `USERPROFILE`.

  The junctions point into the new version folder, a junction into the checkout is replaced, and a checkout edit to `SKILL.md` after an install is not seen through the junction.
- **Launcher** (`src/GodotMcp.Launcher`, tested by `tests/tools/test_launcher.py` against the published launcher in a temp layout with stand-in servers, and by xUnit for the pointer's validation and argument quoting): stdout carrying only the server's bytes, the exit code passing through, a bad pointer giving one stderr line and exit 1 with empty stdout, and killing the launcher ending the server but not its child.
- **Release install** (`tools/install-release.ps1`, the release's `install.ps1`, tested by `tests/tools/test_install_release.py` under pwsh 7 and, when present, Windows PowerShell 5.1): an install from `-ZipPath` into temp install and skills folders (the launcher, the `current` pointer, a version folder, `VERSION`, both skills as real folders, the sweep run as in the from-source install).

  It also covers a junction at the skill path removed without touching its target, a zip from before the launcher refused, a flat install migrated, the published installer carrying both modules inline and the package putting the launcher at the zip's root without its symbols.

  A missing .NET 10 runtime (`DOTNET_ROOT` at an empty folder, stdin redirected) stopping with `-InstallDotNet` named before the install folder exists.

  A running server stopped and named as in the from-source install, and the published `install.ps1` from `tools/package.ps1` run as a scriptblock with no file beside it. Not covered: the network download, the y/N prompt, a real winget install. `tools/release-check.ps1` (the tag against `VersionPrefix` and the changelog section as release notes) is covered there too.

## CI and releases

- **CI** (`.github/workflows/ci.yml`, every push and pull request to `main`) has two jobs on `windows-2025` (Visual Studio 2022 with the C++ tools, for the NativeAOT shim, per the runner image's readme). The first runs the gates: `.github/actions/gates` sets up the SDK from `global.json`, gets Godot 4.7.2, then runs `run.ps1 build`, `test` and `gdtest`.

  The second, `gdtest on Godot 4.8`, gets Godot 4.8 and runs `run.ps1 gdtest` alone. Both get Godot through `.github/actions/godot`, which downloads a release, checks its sha256 and reports the console exe for `GODOT_PATH`. No itests: they need a desktop and time the hosted runner does not give.
- **A landing** never bumps `VersionPrefix` and never installs: its bullets go under `## Unreleased` at the top of `CHANGELOG.md` (no number, no date; opened above the last tagged version when absent), under `### Added` / `### Changed` / `### Fixed`, per the `changelog-and-commit` skill's rules; a landing with no behaviour change takes no bullet. The sha is stamped by the build.
- **A release** is a pushed tag, and only a release installs, so the game repos run released builds only.

  The release decides the version by what an agent can now do: the minor for a new capability an agent would reach for, a new tool, option or mode; the patch for everything else, a fix, a clearer refusal or error, a new field in an existing result, a wider reach of an existing tool.

  The release also writes a `### For agents` subsection, the last under the version's heading: one bullet per change an agent driving a game will notice, each opening with the tool or CLI command it concerns. That covers a new or changed result field, a new refusal, a rule that no longer holds, and a workaround or hand-written script that is no longer needed. A fix or change an agent cannot see takes no bullet there, and a release with none says `None.`.

  Game repos' `godot-mcp-docs-sync` runs diff their driving docs against this subsection alone, so a claim it would make stale in their docs is named there.

  Choose the version, set `VersionPrefix` to it, rename `CHANGELOG.md`'s `## Unreleased` to `## X.Y.Z - <date>` and write its `### For agents` subsection, land it on `main`, then `git tag vX.Y.Z` and `git push origin vX.Y.Z`.

  Then run `uv run --project ~/.claude/tools/linear python -m linear release complete godot-mcp --version vX.Y.Z --sha $(git rev-parse vX.Y.Z^{commit}) --repo-root .` (the shipped Landed issues go to Done and move from Linear's `vNext` into a new completed release `vX.Y.Z`; the rest stay in `vNext`, and every `vNext+1` issue moves up into it).

  Then run `pwsh run.ps1 install` from the main checkout: the release is the only time the local install is updated.

  Then announce it, on every release, patches included: send an inbox request (`inbox.ps1 send -To <repo>`) to every Godot repo on this machine. Those are the repos that register the `godot` server and the repos that hold a `project.godot`, this one left out; run this in Git Bash to list them:

  ```bash
  { jq -rb '.projects | to_entries[] | select(.value.mcpServers["godot"]) | .key' ~/.claude.json | xargs -n1 basename
    for d in /x/dev/*/; do [ -d "$d.git" ] && [ -n "$(git -C "$d" ls-files '*project.godot')" ] && basename "$d"; done; } | sort -u | rg -vx godot-mcp
  ```

  The note gives the version, a sentence on what changed and the version's `### For agents` bullets. A repo whose `godot` entry does not run through the MCP front is also asked to have its session put `/mcp` reconnect of the godot server to the user with `AskUserQuestion`.

  The release is not finished until every listed repo's send has printed its request id, and the reply to the user says which repos were told.

  On this machine every game repo registers `godot` through claude-config's MCP front (`~/.claude/tools/mcp-front/`): `claude mcp add --scope local godot -e GODOT_PATH=<path> -- uv run --project <home>/.claude/tools/mcp-front python -m mcp_front --watch <install dir>/current -- <install dir>/godot-mcp.exe`.

  The front watches the current pointer and, once the install flips it, restarts the server between requests, so a running session picks up the new version with no `/mcp`. It defers the restart while the server reports busy (`FrontBusy`: a live session of any kind), since a restart ends the games the server launched; the release's announcement then only says what changed.

  `.github/workflows/release.yml` checks the tag against `VersionPrefix` and pulls that section as the notes (`tools/release-check.ps1`), runs the gates, `run.ps1 package`, and `gh release create` with the zip as `godot-mcp-win-x64.zip` (a fixed name, so `releases/latest/download/` finds it) and `tools/install-release.ps1` as `install.ps1`.
- Dependabot (`.github/dependabot.yml`) bumps the pinned action SHAs weekly, after a 7-day cooldown.

## Footguns

- **The hovered Control follows injected motion only while the root window embeds its subwindows.** A root that does not embed updates `gui_get_hovered_control()` only after the OS reports the real pointer entering the window (4.7.2 `scene/main/viewport.cpp` `_update_mouse_over`), and otherwise keeps a stale one, so `hover`, `pressedOn` and the aimed tools' cover check all fail there while a press still lands.

  A game embeds by default; the editor embeds only single-window, which is why `run_editor` passes `--single-window`.
- **Every itest group but `scene` and `nodes` needs a Compatibility-renderer (OpenGL) window that draws.** InputProbe and CsProbe are `gl_compatibility` (`tests/fixtures/InputProbe/project.godot`, `tests/fixtures/CsProbe/project.godot`), and a quiet run on a hidden desktop still makes a real GL window, so `prep`, `csharp`, `headless` (whose `HeadlessTests` launch quiet games) and the rest fail without GL; they do not skip.

  On a machine with no GPU, Godot falls back to ANGLE on Direct3D 11 WARP, which makes a window only in a logged-on console session: in an ssh session 0 it logs `Failed to create ANGLE OpenGL window.` and the bridge never connects; a launch watches for that line and fails at once, naming it, instead of after the handshake wait. The itests still fail there, so the footgun stands.

  `.gate/desktop.toml` declares the commands that need a desktop on the build box. Under `hidden`, run on a hidden desktop of its console session, lock-free beside other desktop runs: `itest` and `itest -InGate` with its arguments (what the routed `itest` runs, every group but `capture`), `itest-csharp`, and the `tools/hidden-desktop.ps1` runs of `PrepTests`, `RestartTests` and the `headless` group's classes, each proven there.

  Under `patterns`, run on the locked visible console desktop: `itest-capture` and `itest-capture -Filter`, the `capture` group's own routed run.

  `.gate/local.toml` lists the commands that always run on this PC: `tools/drive.py`, which drives a game here, and `tools/install.ps1`, which changes this PC's install. Without the entry the gate can refuse them as long runs no routing pattern covers.

  The `capture` group fails on a hidden desktop (the harness's `EnumWindows` fails, and Windows.Graphics.Capture sees a 0x0 item), while every group that goes through `tools/hidden-desktop.ps1` passes there. The gate routes a declared command to the builder only while the PC's `%LOCALAPPDATA%\gate\remote.json` lists the pattern under both `repos` and `desktop`, else it runs on this machine (an `-Engine` run is refused instead).

  A change to those commands' text updates the file, whose patterns must equal `remote.json`'s letter for letter; a file the gate cannot read keeps every routed godot-mcp command on this machine.

  The recording and capture groups also need the window's picture to reach the screen. When the graphics driver drops a Compatibility-renderer window's presents, every real-time clip is a flat grey window and `AFrameMatchesATakeScreenshotOfTheSameMoment` fails saying the frame is one flat colour.

  Check by running plain `Godot_console.exe --path <probe> --position 100,100` and looking at the window; a graphics-driver reset (Win+Ctrl+Shift+B) or a reboot is the usual cure. A scratch project on Forward+ (the default renderer) still records its picture, so measure video timing with one.
- **"The bridge did not connect within 15 s" with only Godot's banner in the log means Godot was stopped before its scripts ran.** Usually by a modal alert that nobody on a hidden desktop or in session 0 can answer: ".NET assemblies not found" when Godot .NET cannot open `GodotSharp\Api\Debug` (a deny entry on the Godot folder that also denied SYNCHRONIZE, gate GATE-400). The ANGLE failure above no longer waits out the 15 s: the launch refuses at once on its line.

  Look for the alert's window on that desktop, or in the build box's session, before suspecting the bridge.

  A backstop clause with a low machine-free figure ("that is 5 x its 15 s ceiling in wall time, the backstop … machine free 8% on average") is a starved gated run instead: the launch waited 75 s of wall time while other work kept the cores busy. The itest harness avoids it with a 2-minute handshake (`SessionRegistry.HandshakeTimeout`, a 600 s backstop), so a launch that fails there is a modal alert or a real hang.
- **A launched game raises itself to AboveNormal while creating its display server, but under the gate its early boot is BelowNormal.** Godot does so in `platform/windows/display_server_windows.cpp` (4.7.2, about L8369-8374), not under `--headless`.

  Until then the test host, the console wrapper and the game run at BelowNormal, and a Normal-priority load on every core stops them rather than slowing them (measured over 100 s: the wrapper 0 s of CPU, the game 0.5 s, against about 1.1 s a launch needs). The server under Claude Code runs at Normal, where a launch on a saturated machine took at most 8.7 s.

  `load-burn` runs its command at Normal priority, so a launch under it is only slowed. To reproduce the gate's starvation the command must lower itself to BelowNormal; burning every core then freezes it, its own deadline timers included, so no backstop text appears within a 120 s burn.

  A 120 s burn cannot hold a `dotnet test` run: starting the test host alone took 90 s at Normal priority with 16 burners, and nothing started within 120 s at BelowNormal with 15; reproduce a load-only itest failure from its log's timestamps and a fake-clock unit test instead. To burn one case, run it alone: `run.ps1 test -Filter <Class> -Method <Name>`.
- **The drive gate runs the game, the helper and ffmpeg at BelowNormal priority.** On a busy machine they drop audio and video more than real use would, so a recording measured through the gate under load reads worse than a player's.
- **`run.ps1 itest -Filter` takes a class name.** A full test name runs zero tests (exit 8); one method runs as `-Filter <Class> -Method <Name>`.
- **A fresh worktree may need a local `dotnet restore` of the itest project.** The build can run on the remote build box and leave no restore output on this machine. A worktree whose build went to the build box gets `bin/` back but not `obj/`, so `run.ps1 itest -Filter …` can fail with "No test projects were found" until that restore has run.
- **A folder renamed right after its files are written can be refused.** An on-write scanner (Defender real-time protection) holds a fresh file for 5-55 ms, longer under load, invisibly to an exclusive open or the Restart Manager, and NTFS refuses the folder's rename meanwhile; .NET reports it as `IOException` "Access to the path … is denied", not `UnauthorizedAccessException` (measured: 2-7.6% of copies of `bin/dotnet`).

  `HelperCache` retries its rename and its delete every 20 ms for 2 s, and the tests' `TempDirectory` its delete, which a killed game's folder also needs. `handle.exe` unelevated takes about 160 s a call here, too slow to catch such a hold.
- **A killed test process leaves its `%TEMP%\godot-mcp-tests` folders until the next test process's sweep.** A test process killed by its gate (exit 124) or a background shell the user stopped runs no `Dispose` and no `ProcessExit`. Each `TempDirectory` writes an owner marker (`<folder>.owner`, `pid@startTicks` of its process) beside its folder, and the first one a process makes sweeps the root: a folder whose owner has exited goes, an unmarked one after 24 h.
- **An empty project folder left in `%TEMP%\godot-mcp-tests` means a game or its child outlived the teardown.** A recursive delete of a folder another process holds as its working directory (every game does) removes every entry and leaves the empty folder (measured).
- **The daily `Clean build outputs` task can delete a running test's fixture files (inferred, not measured).** At 06:00 `~/.claude/tools/clean-builds.ps1` purges `%TEMP%` files older than 7 days by last write time, and fixture copies keep their source's file times, so a test running then can lose its fixture files mid-run.
- **A playback's instance id is negative in GDScript.** `AudioStreamPlayback` is a `RefCounted`, whose id has bit 63 set, so `get_instance_id()` reads as a negative int64 that grows with creation order; the watch's voice poll starts from `NO_VOICE` (INT64_MIN), because 0 sits above every playback id and no voice would ever read as new.

  A 3D player outside the tree has no global position (`global_position` logs an engine error there), so the bridge checks `is_inside_tree()` first.
- **`SendMappedAsync`'s `IOException` catch is the bridge socket's.** File-system work inside a delegate it guards must throw `InvalidOperationException`, or its failure reads as "the connection to the game ended"; `CSharpBridge` rethrows the helper cache's errors so.
- **The C# helper has three limits of its own.** A game holds the shim and helper dlls locked until it exits, so the server loads them from a copy under `%LOCALAPPDATA%\godot-mcp-cache\dotnet\<content hash>\` and prunes stale copies at its first copy; never point a game at `bin/dotnet` itself.

  The helper compiles against the oldest `GodotSharp` it supports (4.7, `Directory.Packages.props`) and binds to the game's own at run time: a build against an older minor runs on a newer one, never the other way round. The loader accepts the minors `SupportedGodotSharp` names (4.7 and 4.8) and refuses any other ("GodotSharp <v> is loaded; this helper supports Godot 4.7 and 4.8"), so a new engine minor is added there once the `csharp` itest group passes on it, with the package left as it is. Every helper op runs on the game's main thread, from the bridge's `dotnet` handler: a call that blocks on work queued for a later frame deadlocks, which is why an unfinished `Task` answers `pending` and is polled each frame.
- **`APruneSkipsAFolderItCannotDelete` prints "could not remove the stale C# helper copy … used by another process" to stderr by design**: it is the prune's own log, not a failure.
- **The process the server starts is not the game.** On Windows it is `Godot_console.exe`, which puts the game in a job object and exits only once every process in the job has (`platform/windows/console_wrapper_windows.cpp`, its wait for `JOB_OBJECT_MSG_ACTIVE_PROCESS_ZERO`), so on 4.7 a child the game started (`OS.create_process`) keeps the wrapper up after the game has quit; wait on the game's own handle (`GodotRun.Game`) to know the game quit.

  4.8: the job allows breakaway (`platform/windows/console_wrapper_windows.cpp` L128), and a game under the wrapper starts every program but its own executable outside it (`platform/windows/os_windows.cpp` L1373, L1480, L1592), so the wrapper exits with the game and the program lives on.

  Ending the wrapper closes the job, and a game killed that way still reads exit code 0 (measured), so an exit code read after a kill is not the game's.
- **A killed process reports exited before it lets go of its files.** `Process.HasExited` and `WaitForExitAsync` read the exit code, set 0.1-2 ms after `TerminateProcess`; a killed `Godot.exe` keeps its project folder as its current directory for another 18-38 ms, and the process handle is signalled only after that (measured 2026-09-28).

  Wait with the synchronous `WaitForExit(timeout)`, which waits for the signal (`ProcessExit.WaitUntilGoneAsync` runs it off the caller's thread), before touching the folder. A test that started a game outside the server kills it with `ProcessTree.KillAndWaitAsync`, since killing the console wrapper and waiting on its handle alone returns while the Godot.exe child still holds the folder.

  To decide whether a game has exited, as the stop's last check before a kill does, read `HasExited`: `WaitForExit(0)` still sees a game whose code is set as running until the signal comes.
- **A `Process.Exited` handler on a process the server owns only hands its work off.** .NET raises `Exited` synchronously inside the process's own lock, and inline in whichever `HasExited`, `ExitCode` or `WaitForExit(ms)` call first observes the exit, under that caller's locks.

  A handler that takes a lock beyond a leaf lock, blocks, or reads another process's state therefore runs inside someone else's lock order: the run wrapper's handler took the owners-list hold and the registry's `_lock` (`SessionRegistry.ReleaseFolder`) while a thread holding `_lock` read another session's `IsLive` (`Process.HasExited`, which takes that process's lock), and two exits killed together deadlocked, hanging a stop or the server's exit (measured with a debugger).

  `GodotSession.StartProcess` queues the handler (`Task.Run` into `OnRunExitedAsync`), so it never runs under the runtime's process lock or its observer's locks; a handler that runs late, after a replace by name, finds the gate disposed and skips it (`ReleaseGateAfterExit`), and `ExitHandled` always completes. A new `Exited` handler does the same: queue, then work. Reading a process's state under a registry lock is the same hazard from the other side, and is still open (GMCP-529).
- **A listed child is not yet a running one.** A Toolhelp snapshot lists a process from its creation; a child whose parent dies in its first ~5-14 ms dies too, with exit code 0xC0000022 or 0xC000010A, within a millisecond of the parent. A test that orphans a child waits for a sign the child is running (`LeftBehindTests` reads the ping's first output line) before it kills the parent.

  A `Process` from `GetProcessById` was not started by this object, so its `ExitCode` throws `InvalidOperationException`; read `HasExited`, and hold that handle to end the process rather than looking its pid up again, since pids are reused within a run.

  On a starved machine that gap stretches (a killed game measured gone 4,475 ms after the kill), so a stop's kill wait counts load-adjusted time (5 s, a 25 s wall backstop), not wall time, and reports a game or wrapper still running when it ends.

  To find what holds a folder, read each process's current directory from its PEB (`handle.exe` takes about 160 s a call here); to test whether one is held without deleting it, `Directory.Move` it. `GodotRun.IsRunning` and `ExitCode` keep reading the exit code on purpose: the handshake tells an early crash from a timeout, and a stop a self-exit from a kill, by them, and a signal-based read would misreport both in that window.
- **A new itest group goes into a lane by what it is sensitive to, and its slot by what it runs.** Groups that assert wall-clock timings (a deadline, a frame count over a wait, a sub-second answer) go in the `timing` lane, so no two of them run at once; the others go in `scratch`, `build`, `untimed` or `runtime`, whichever keeps the lanes' times closest.

  A group whose tests build C# is listed in `$itestHeavyGroups` and takes a heavy gate slot wherever its lane is; the rest take a light one. A new source folder or file kind gets a rule in `$itestRules`, else `itest-groups` names it `unmapped` and every group runs for it.
- **No test asserts a time.** A test waits on what the product leaves (a log line, a file, a state, a signal, a count), and a product timeout under test runs on an injected clock (`FakeTimeProvider`, `FakeLoadSource` with `LoadClock`). The only wall-clock bound is a hang guard of minutes that fails as "hung" (`TestTimeouts.OwnLaunchMs`, `RegistryHarness.HangGuard`).

  A budget asserts measured work (thread CPU time, an operation count). A test that cannot be written so is rewritten or deleted, never given a longer timeout or the machine alone. Older tests that still break the rule are GMCP-299's to convert.
- **A test's wall-clock bound fails under the full suite, not under machine load alone.**

  A lone below-normal process sees timers about 30 ms late on a 75%-busy machine, but the hook's full unit run, its classes in parallel, has shown 2.5 s. A timer the code owns runs on its `LoadClock`'s `Time` so the test drives a `FakeTimeProvider` (the listener's hello timeout does); a latency the test cannot fake is bounded by the slow path it rules out (a call's own timeout, a graceful stop's waits), never by a small multiple of the fast one.
- **`ffprobe -show_entries stream=duration` on an .mp4 reports the sum of decode-order steps, not the display span.** An encoder that reorders frames (nvenc with its default B-frames) can under-report a clip with a gap among its last frames, though no frame is lost; read the last packet's pts plus its duration (`-show_packets`) for the display end.

  A stream copy from Matroska has the same effect on an H.264 stream of under eight frames, whose decode times libavformat never guesses, so the remux fills them one frame apart and drops any gap: `RealtimeEncode.RemuxArguments` sets each decode time to its presentation time with `-bsf:v setts=pts=PTS:dts=PTS`, exact since no real-time encoder reorders frames, and `RealtimeRemuxTests` pins a seven-frame clip with a gap.
- **ffmpeg 9.0.2's Matroska reader refuses raw BGRA as `V_UNCOMPRESSED`,** so `FrameStream` writes its track as `V_MS/VFW/FOURCC` with a `BITMAPINFOHEADER` of negative (top-down) height; ffmpeg 7.0 is not measured with it.
- **The encode passes `-fpsprobesize 0`** so ffmpeg does not hold frames back at the start to measure a rate the stream already names.
- **A capture itest class run through `run.ps1 itest` goes to the build box,** so freezing its ffmpeg by hand (suspending the process over a stop) needs a local `dotnet test --no-build` of the class, after publishing `bin/capture`.

  Any thread that reads a `FakeTimeProvider` (`GetUtcNow`, `GetTimestamp`, so `LoadClock.AdjustedNow`, a `LoadDeadline`'s end or dispose, `FakeLoadSource.Read`) may become the one that runs its due timer callbacks, and while it does, `Advance` on the test thread moves the time but fires nothing; a deadline re-armed on that thread is measured from the later time and can fall past the test's last step.

  A fixed `Run(span)` that must end on a deadline is safe only while no other thread reads the clock: first wait on the observation that the other reader is done (the bridge reading the cancel a released request sends), or use `RunUntilAsync`.

  A `ToolProcess` stall guard's quiet window ("no output and no CPU") is wall time, in production too (only the ceiling is load-adjusted), so a child starved of CPU for the window reads as stalled whether it is frozen at spawn or mid-output.

  A test of a child that must not be killed runs the guard on a `FakeTimeProvider` `LoadClock` that moves only after the guard has seen the child's next line (`ToolProcessStallTests`), never on `PwshRunner.Clock`'s wall clock; under the suspend rig, `-Freeze pwsh -FreezeMs 300 -RunMs 10` catches short-lived pwsh children.

  The rig cannot hold the server's gits, which live about 40 ms: hold each new `git.exe` whose parent is the test host with `NtSuspendProcess` for a fixed time, in a `--local` run beside it.

  An itest that launches its own game, or restarts or resets one, takes a 15-minute xUnit `Timeout` (`TestTimeouts.OwnLaunchMs`), a hang guard a passing run never reaches: the launch handshake (2 minutes in the harness) and the scratch runner's ceilings are load-adjusted in production and may take five times their budget in wall time, and xUnit's timeout is not.

  xUnit v3's `Timeout` also counts the class's `IAsyncLifetime.InitializeAsync`, so a shared-session class's reset (which can relaunch its game) sits inside every test's guard, and a call that names an output path runs three synchronous gits through `OutputPlaces.Find` before it acts, even when it is refused.

  So every itest `Timeout` is `TestTimeouts.OwnLaunchMs`, and `HangGuardTests` fails on any shorter one.

  A hung test therefore ends with its whole group killed (by the gate's stall kill, about 120 s with no output and no CPU, or the group's ceiling), never by its own guard. So `run.ps1` names it from Microsoft Testing Platform's diagnostic file.

  Every itest run and every unit run passes `--diagnostic-output-directory` a fresh per-run folder (`Get-ItestArgumentList`), and xUnit writes `[Long Running Test]` lines there (`xunit.runner.json`, one for the itests and `tests/GodotMcp.Tests/xunit.runner.json` for the unit project: `longRunningTestSeconds` 30, and `diagnosticMessages`, without which the line is never written).

  A run the gate killed (status 124 only) prints the last one as `itest <name>: still running when it was killed: …` (`test: …` for the unit verb).

  Under `dotnet test`, MTP's pipe-mode output device drops every informational message, and a killed test host's own stdout and stderr, so neither reaches the console or the group log while a test runs; the diagnostic file is the only live sink. xUnit's first report can come up to twice the threshold after a test starts.

  The routed `.tmp/itest-gate.log` also carries every process's spawn and exit line, which names a killed group's hung test by launch order. xUnit v3's `Timeout` covers the test class's constructor, `InitializeAsync` and `DisposeAsync`, but not a class fixture's. MTP's help is `dotnet test --project <p> --no-build --help`; the `-- --help` form crashes SDK 10.0.403.

  The diagnostic folder is `.tmp/<name>.diag/<32-hex run id>`, new for every run because `dotnet test` refuses an existing one; a local run clears `.tmp/<name>.diag` first, and the csharp group's parent clears and reads `.tmp/itest-csharp.diag` recursively. A routed run's folders stay in the build box's work folder, one folder per run with its report's beside it, since its `.tmp` is not cleaned.

  Beside it every run writes xUnit's XML report, `.tmp/<name>.diag/<run id>-results/tests.xml` (`--report-xunit-xml`), from which `Show-ItestSlowest` prints a group's 5 slowest tests; a test's time includes its class's constructor, so a launch there counts. A killed run has no report.

  A routed unit run's folder comes back after a failure only because `failureOutputs.godot-mcp` in `%LOCALAPPDATA%\gate\remote.json` lists `.tmp/test.diag/**` (`gate remote add failureOutputs godot-mcp '.tmp/test.diag/**'`): a PC without that entry silently loses the line for routed unit runs.

  In the itests the listener's clock is plain wall time, so every bound started on `registry.Clock` counts wall time there, except the ones the harness floors and the launch handshake and attach wait, which are load-adjusted through `LaunchClock`.

  The harness floors a warm headless host's request ceiling (`HeadlessCeilingFloor`), a stop's two graces and its silence wait (`SilenceWait`, 1 minute: the load-adjusted time its ping gives the game to answer before the game is killed as stuck, a function of the session's name; `productionGraces` leaves it at the minute, and only a session whose game is stuck on purpose gets `HangProbe.PingTimeout`, the server's 2 s), and a scratch scene's bounds (`ScratchBoundFloor`, 10 minutes: its call timeouts, step-marker waits, pace-wait releases, the exit hold's windows (so its walk itests never probe the hold), the server's release of an until wait and the ceiling its paces give).

  The hang guard itself (`ScratchUntilGuard`, 10 minutes in the harness unless a test gives seconds) and so the bridge's game-time limit on an until wait are not floored, and a ceiling the call or profile gives is never floored, so `ScratchRunnerTests` still sees a given ceiling kill a scene.

  A test whose game is stuck on purpose (`WatchdogTests`, `ScratchRunnerTests.AStepPastItsCeilingIsKilledAndItsGameStopped`) passes `silenceWait: _ => HangProbe.PingTimeout` to the harness, so its stop's ping still gives up at the server's 2 s and the game is killed.

  The scratch folder runs (`ScratchFolderTests.NewFolderHarness`) give that 2 s to `ScratchBusy` alone, whose step never lets its game answer: the minute for it would be waited out at every play, and a short wait for the other scenes could kill a starved healthy game.

  Still on wall time in the scratch walk: the watch collection's reply allowance on the kill path (GMCP-366).

  A server limit that encloses a launch (preview_scene's 60 s) starts on the registry's `LaunchClock`, never its `Clock`: the itest harness sets `Clock` to wall time on purpose and only `LaunchClock` to load-adjusted time, so a wall-time limit around a launch cuts it off under load in the itests while production, where both are the same clock, passes.

- **The MCP C# SDK client does not order a notification's handler against the response after it.** `McpSessionHandler` (ModelContextProtocol 2.2.0) handles each incoming message as its own fire-and-forget thread-pool item, so a notification handler's side effect is not ordered against the return of the call whose response followed it on the wire. The server's wire order is guaranteed (one writer, the response written only after the call's filters return).

  A test that needs "notification before response" reads the wire: a recorder stream under `StreamClientTransport` over the server's stdout (`WireRecorder` in `McpServerSmokeTests`). A test that only needs "the notification came" waits on a `TaskCompletionSource` its handler completes, with the test's `Timeout` as the hang guard, never a poll window.

- **A failure at one instant is reproduced by suspending Godot, not with the suspend rig.** The rig (`~/.claude/tools/suspend-rig`) slows a whole process evenly and cannot aim at a moment. To reproduce a failure at one instant (a request, a quit), suspend Godot (`NtSuspendProcess`) when its log shows a marker (`[godot-mcp] request <id> <op>` in the headless host log; `scratch pace end` in a scratch run log) and resume it after a hold.

  A stop-time ping is reproduced by an aimed freeze: suspend the game from the last `scratch step {n} end` marker in 2 to 3 s freezes with 2 ms run slices. An even suspend-rig freeze lands the ping in the game's run window and does not reproduce it.

  The test host is aimed the same way: freeze it when the helper's process appears, for longer than a start-armed timer, to see what a starved host does to the helper's readers.

  A server's own start is the same case: the rig catches a newly started `godot-mcp` only by chance, so hold it from birth instead, matched by its image path so other worktrees' servers are left alone (GMCP-547 reproduced the MCP client's 60 s initialization timeout that way).

  Under the rig, freeze `Godot` as well as `Godot_console`: `GODOT_PATH` names the console wrapper, and the game runs in its child `Godot.exe`. The rig takes `-StopAfterSeconds` up to 600. To see a scratch run's per-scene reasons under the rig, drive the server with `tools/drive.py`, giving the server path as an absolute path. To put a whole scratch run under the rig, wrap `godot-mcp.exe --run-scratches <project>` in it: the server and the games are its children.
- **Godot can crash at boot (0xC06D007F).** Godot 4.7.2 on Windows has exited with 0xC06D007F (-1066598273, a delay-load "procedure not found") about 0.4 s after it started, before the project or any script loaded.

  The cause is Godot's own start-up race, not the GPU driver: the `OS_Windows` constructor hooks dinput8's import of `GetProcAddress` (`install_iat_hook`) before it saves the real function (`Original_GetProcAddress`), and dinput8's threadpool work item (`InitializeInputHost`) that calls it in that gap gets NULL, so its delay-load of `CreateInputHostForProcess` raises the exception.

  Every Windows start takes this path, headless or not, and load widens the gap.
  `SessionRegistry.RetryBootCrashOnce` is on in production and the itests: a start that exits that way before any request reached it (a launch before its bridge connected, a warm headless host before its hello, a cold C# headless run, the prep's import) is started once more and logs a Warning "Godot crashed at boot with 0xC06D007F; retrying <the start> once".

  A launch's session output also says so (`[godot-mcp] Godot (pid N) crashed at boot with 0xC06D007F; retried, output below is from pid M`). A second crash, any other early exit and anything after the hello fail as before, and no request is ever retried (DECISIONS.md decision 50).
  Windows writes a full dump of such a crash to `C:\CrashDumps\Godot` on both machines. Read one with `cdb -z <dump> -c ".ecxr; kn"`, then `da poi(<Parameter[0]>+0x18)` and `da poi(<Parameter[0]>+0x28)` for the DLL and procedure names, with `Parameter[0]` from the exception record `.ecxr` prints. WER's module list is a later snapshot and cannot place the faulting thread.
- **A failed itest group prints its failed tests.** After a failed group, `run.ps1 itest` prints each failed test's block (the `failed` line, its message and frames, at most 40 lines, 5 tests) from the lane's log, so the message reaches `.tmp/itest-gate.log` even when the lane log stays on the builder, where a rerun overwrites it. The process lines just before a group's tail in the outer log belong to its last test, not to the failure.

  A failed `run.ps1 test` prints its failed tests' blocks the same way, from `.tmp/test.log`, each line prefixed `test:`, so a red unit run on GitHub Actions names its failing test in the job log.
- **A flaky itest failure's log goes with its worktree.** A worktree's returned itest logs are removed with the worktree, so copy the failure's block into its issue before removing the tree.
- **An itest that asserts on a refusal's text keeps the whole text in its failure.** xunit's `Assert.Contains(expected, actual)` truncates both strings in its failure message; use `Assert.True(message.Contains(expected, StringComparison.Ordinal), message)` or a helper such as `HeadlessXscnTests`' `AssertLoadedWithErrors`.

  A test whose project is deleted at dispose also puts any log it would need (the prep's `.godot/godot-mcp/import.log`) into the failure text, since the folder is gone afterwards.
- **An itest group is sized by its time.** A group's wall time on this machine varies up to 1.8x with other worktrees' builds and tests; the gate's 300 s ceiling counts load-adjusted time, and keep a group's idle-machine time well under it and split a group that nears it. Time a class with `--filter-class`, or get per-test times as TRX: `--output Detailed --results-directory <dir>` before the `--`, and `--report-xunit-trx --report-xunit-trx-filename <file>` after it, works for every group.

  The gate's `%LOCALAPPDATA%\gate\v1\durations.json` keeps each group's wall time, load-adjusted time and average cores per run: a run with a low core count spent its time waiting, not working. Slow runs cluster in time, so a timing question needs runs inside a slow stretch, not only more runs.
- **A test's own git can stall about 20 s with the machine idle.** In two stretches of one day every `git status` the tests ran right after stopping a game sat idle about 20 s, while the server's own gits stayed fast; 16 runs outside those stretches never showed it, and the cause is unfound.

  This machine's antivirus is ESET (Defender is off; `Get-CimInstance root/SecurityCenter2 -ClassName AntiVirusProduct` names the active one), which submits each new `gate.exe` and test host to its lab, and both stretches began just after such a submission.

  `Git.Run` (TestSupport) gives every git its own `GIT_TRACE2_PERF` file in `%TEMP%\godot-mcp-slow-git` and keeps it, with a `.txt` line naming the call, only when the git took 5 s or more, so a stall leaves its trace there (a trace2 file is read with `FileShare.ReadWrite`). The gate starts its command with stdin from `NUL`, and `Git.Run` closes git's stdin as `GitRunner` does: a git that inherits a pipe someone else reads stalls about 10 s in Git for Windows' console detection.
- **gdformat and gdlint disagree on a long string.** gdformat joins a string literal split with `+` back into one line, which can pass gdlint's 100-character limit; neither has a config file here, so such a line carries `# gdlint: ignore=max-line-length` with a comment saying why (`CALL_FORGOTTEN` in the bridge).
- **gdlint caps a file at 1000 lines** (its default `max-file-lines`; no config file here sets it). `bridge/godot_mcp_input.gd` is at the cap and `bridge/godot_mcp_bridge.gd` is close to it, so a line added to either needs an equal cut: move a self-contained block into a module (as the editor actions went to `godot_mcp_editor.gd` and the hello to `hello_frame` in `godot_mcp_dormant.gd`).
- **gdformat writes CRLF on Windows.** A file it reformats comes back with CRLF endings, which dirties it against the repo's LF: convert it back (`perl -pi -e 's/\r$//' <file>`; Git Bash's `sed -i` keeps a file's line endings here, so it leaves CRLF in place) and check `git ls-files --eol <file>` shows `w/lf`.
- **A `git commit` whose hooks all passed can hang forever on Windows: prek deadlocks in its own exit.**

  `main` calls `runtime.shutdown_background()` and returns, and `ExitProcess` can kill a waking tokio blocking thread while it holds the `thread_local` crate's `THREAD_ID_MANAGER` lock; the main thread's thread-local destructor then waits on it for good (stack measured with `cdb -pv`: `LdrShutdownProcess` → `ThreadGuard::drop` → `WaitOnAddress`; exit code already 0, process handle never signalled).

  `Get-Process` calls such a process exited; `Get-CimInstance Win32_Process -Filter "Name='prek.exe'"` still lists it, and the hook's `sh` and git wait on it. A rare race (none in 443 runs), not caused by the build servers, worktrees or the gate.

  The prek itself cannot be killed: `taskkill` and `Stop-Process` answer that no such process runs, and it lingers until a reboot. Kill the hook's `sh` instead, which releases git (prek restores the tree before it exits), then check `git log -1` and commit again if the commit did not land.
- **A launched game quits one frame after its bridge connection drops.** A test that drops a run's connection without stopping it ends the game; an attached or joined game does not. `InputProbe`'s `main.gd` writes the file named by the user argument `--exit-marker=<path>` as the main scene leaves the tree, which the tests read to see the game's exit work ran.
- **The games' part of the server's exit is bounded at 10 s of load-adjusted time and 20 s of wall time, the whole exit at about 58 s.** The figures are derived from the bounds, not measured (ARCHITECTURE.md, Shutdown bound). The 58 s is 20 s (the wall cap) + 10 s (the kill wait's wall cap) + 8 s (a host's 3 s plus up to 5 s on a kill) + 20 s (`ReleaseLimit`); a game's 7 s teardown grace runs inside the cap, so the sum is unchanged.

  `SessionRegistry.Shutdown` runs from `ApplicationStopping`, `ProcessExit` and `Dispose`, and a later call takes only the sessions an earlier one did not cover (one whose launch is in flight included, which a pass waits for inside its 10 s before asking any game to quit), while a start after the first call began is refused.

  A test of it calls `Shutdown` more than once on purpose (`SessionShutdownTests`, `SessionStopTests`), and `McpServerSmokeTests` kills a real server to see its game quit by itself.
- **A headless game's teardown, from its bridge closing to its process exit, is spent before the exit code is set.** Measured over 194 runs on an idle machine in every scene: p50 about 100 ms, p99 under 1 s, max 2.9 s. A stop therefore gives a game that acknowledged the quit and closed its bridge a 7 s teardown grace past the 3 s exit grace (`SessionRegistry.TeardownGrace`) before killing it.
- **A game being torn down cannot be examined.** `cdb` fails to attach with `0x80004002` and `MiniDumpWriteDump` with `0x80070005`, so a stack of a slow exit has to be taken early, while the game is still running its quit.
- **The capture helper outlives one suspend-rig cycle only barely, and its exit is slow in the kernel.** The rig's default 2.5 s cycle freezes nothing of it, so freeze it with `-Freeze godot-mcp-capture -FreezeMs 250 -RunMs 10` or shorter.

  A process inside `ExitProcess` can be neither suspended (`0xC000010A`, `STATUS_PROCESS_IS_TERMINATING`) nor attached to by a debugger (Win32 error 5). `Process.HasExited` turns true when the exit code is set, seconds before the handle signals for a helper whose capture started, and its stderr's end waits for the handle.
- **A running server holds the files of its version folder, and install never writes there.** Every Claude session in a game repo runs the server from `%LOCALAPPDATA%\godot-mcp\versions\<name>\`, behind the launcher at `godot-mcp.exe`; `install` adds a new version folder and replaces the launcher by renaming the running one aside, and a folder a process runs from cannot be renamed, so an old version is removed only once nothing runs from it. `publish` alone never touches the installed copy.

  Install stops no server itself: a session behind the MCP front restarts onto the new version between requests once it has no live session, and a directly registered one keeps its version until the user runs `/mcp` there, which the install output says per session.

  Only the migration of a flat install stops servers (`Stop-Process -Force`, since a server's stdin belongs to its MCP client), and each game a stopped server launched quits by itself and runs its exit work; an attached game keeps running. Install from the main checkout: an install from a linked worktree installs that worktree's server and skills.
- **A child process of the server must not inherit its stdin.** stdin is the MCP pipe; on Windows a child started while the server blocks reading it stalls until the read returns (`run_project` hung until stdin closed). Godot and git are started with their own stdin, closed at once.

  A quiet run on Windows inherits exactly its three pipe handles (`PROC_THREAD_ATTRIBUTE_HANDLE_LIST`), made inheritable only around its `CreateProcessW`; every other child start in the server goes through `ChildProcesses.Start`, under the same `StartLock`, because a child started meanwhile would inherit the game's pipe ends and hold its output open.

  `ToolProcess` keeps a child's stdin open only when its request says so (`KeepStandardInput`, for ffmpeg's frames), never the server's own, and hands a child's stdout to the caller only for `PipeStandardOutput` (the capture helper's frames), logging stderr alone then.
- **A process session's tree is in a kill-on-close job, so the program is joined before it runs.** `ToolProcess` gives the job `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` (`OwnWork.TreeCpu`), starts the program through `DesktopProcess.StartSuspended` (`CreateProcessW` with `CREATE_SUSPENDED`), joins it to the job while it is suspended, and only then resumes its main thread.

  A child it spawns joins the job by default, so even one started on the program's first line ends with it: `stop_project` and the server's exit end the job and so the whole tree. A job that cannot be made or joined refuses the start instead of falling back to a tree kill, since nothing would then end the descendants. `run_process` is refused on non-Windows before the log is opened or anything starts.
- **A process has let go of its files only when its handle's signal says so, never its exit code.** .NET's `HasExited`, `GetProcessById` and an already-exited `WaitForExitAsync` answer on the exit code, and reading `HasExited` raises `Exited`.

  Only a wait on the handle's signal (`WaitForExit(timeout)`, `ProcessExit.WaitUntilGoneAsync`) means the process has let go of its files and folders: a dying process's folder stayed in use 5-50 ms after its exit code was set. A process session's end therefore waits on every job process's signal (`ProcessEnd`), not on the program's exit code.

  The suspend rig cannot hold a process being killed, since termination force-resumes it; `ExitHold` can. Attach `ExitHold` to a `cmd.exe` stand-in only once it runs its command (`RegistryHarness.StartStandInGame` reads its `ready` line first), since an attach at spawn can crash it (0xC0000005).

  `ExitHold` needs a 64-bit host (it reads the x64 `DEBUG_EVENT` layout), and a debug wait that fails other than by timing out fails both its attach and its `Killed` task, naming the Windows error, instead of retrying.

  A test program's child gets its own stdout (`Start-Process ... -RedirectStandardOutput NUL`), never the program's: a child writing into the same pipe splits the program's lines mid-write, so a line the test waits for (`child=<pid>`) can arrive broken and never match.
- **Only an `McpException`'s message reaches the client.** Any other exception becomes "An error occurred invoking '<tool>'.", so tools rethrow session errors as `McpException`. That wrapping is the server pipeline's: `McpServerTool.InvokeAsync`, which `batch_drive` calls, rethrows the tool's exception as it is, an argument of the wrong type as a raw `JsonException`.

  Argument binding happens before a tool's body runs, so the server's call-tool filter (`ArgumentErrors.Filter`) names a binding failure against the tool's input schema, and `batch_drive` and `batch_scene_operations` call the same helper for their steps; every tool binds with `ToolJson.Options`, which refuses an unmapped key, so a binding test builds the tool collection with those options too.
- **Logging goes through `[LoggerMessage]` methods in `Log.cs`**: CA1848 and CA1873 are errors under `latest-recommended`. Everything logs to stderr; stdout is the protocol.
- **GDScript's JSON parser reads every number as a float**, so the bridge echoes `int(id)` and the server accepts integral floats as ids.
- **Cyclomatic complexity is capped at 8** by CA1502, a warning and so a build error. The threshold is in `CodeMetricsConfig.txt` at the root, which `Directory.Build.props` passes to every project as AdditionalFiles: the analyzer reads that file, not `.editorconfig`.
- **The error feed needs debug builds for stacks and for GDScript runtime errors.** Godot routes GDScript runtime errors to loggers in debug builds only, and fills script backtraces only in debug builds or with `debug/settings/gdscript/always_track_call_stacks` (cited from 4.7.2's source in the plan's "error feed" section).

  Errors raised before the bridge's `_init`, and with `application/run/disable_stderr` on, never reach it. A `run_script` source has no path, so its frames read `gdscript://<n>.gd`.
- **Errors are attributed by a sequence window**, so two calls in flight on one session at once may each report the other's errors, and an error a worker thread raises just after a reply is flushed goes out on the next frame and may land on the next call; `get_errors` has them all in order. Errors raised after the `shutdown` reply (in `_exit_tree` during quit) never reach the feed: a run still has them on stderr, an attached game does not.
- **Screenshots are saved under `<project>/.godot/godot-mcp/screenshots/`**, which both projects already ignore, as `<UTC stamp>-<process id>.png` (plus `_preview.png` when scaled), so two games on one folder never write the same file.

  A crop is in viewport coordinates, which the frame module's `crop` maps to the frame's pixels through `_viewport_to_frame` (the stretch transform times the global canvas transform, without the window transform that places the frame between the bars). A capture's pixels are the render target's: the window less its letterbox bars under `canvas_items`, the base size under `viewport`.

  `get_screen_transform().affine_inverse()` gives viewport units, which are frame pixels only at 1:1 or in `viewport` mode, and for the root viewport `ViewportTexture.get_size()` is the render target multiplied by the stretch scale again (4.7.2 `viewport.cpp` L173-183), so a frame's size is its `Image`'s (under stretch the root's `ViewportTexture.get_size()` read 1794x943 for a 1920x1009 image); read a render target's size with `get_texture().get_image().get_size()`.

  Under stretch aspect `keep`, Godot cuts the render target to the base aspect and rounds down (4.7.2 `scene/main/window.cpp` L1355-1377, the render target at L1408): a 1500x843 window captures 1498x843. A scene can set `content_scale_aspect` at runtime, so `project.godot` alone does not tell what a capture will be; `preview_scene` reports the window and viewport sizes beside the capture and warns when they differ.

  Baselines live beside them in `baselines/` (`<name>.png` and its `<name>.json` sidecar) and a compare's diff is saved beside its capture as `_diff.png`; `.godot/` is ignored, so baselines are not versioned.
- **Input points are viewport coordinates**, converted to window coordinates in one place (`to_window` in the input module, `godot_mcp_input.gd`) through `get_viewport().get_screen_transform()`. For the root window it equals `get_final_transform()`; measured in a 1000x900 window over 640x360 content: `[X: (1.5625, 0), Y: (0, 1.561111), O: (0, 169)]`, a 169 px bar above and below.
- **Godot delivers every gesture event twice**: `Input` dispatches an `InputEventGesture` once in its own block and again with every other event (4.7.2 `input.cpp` L995-1003, L1045-1049; 4.8 L1078-1086, L1128-1132), so one pan notch reaches a Control's `gui_input` twice in a frame.
- **An injected mouse motion carries only the `velocity` the bridge sets**: `Input.parse_input_event` fills none (4.7.2 `input.cpp` L865-890), and `PopupMenu` ignores a zero-velocity motion (`popup_menu.cpp` L750). Every gesture's motion gets it from `motion_event` (`godot_mcp_input.gd`): its `relative` over the last process frame's time; the per-frame hover re-pick's internal motion carries none.
- **Every injected event is a new object followed by `Input.flush_buffered_events()`**, so accumulated input neither merges nor delays it (Godot merges consecutive motions with the same mask, `input_event.cpp` L1031-1075, and warns when one object is sent twice in a frame, `input.cpp` L1540).
- **Injected mouse events carry the mark `device = 0x6D6370`**, and while a gesture plays or injected input holds a button, the bridge swallows unmarked (real) mouse buttons and motions in `_input`. `_input` runs before the GUI (`viewport.cpp` L3527-3537), and Godot filters only on `DEVICE_ID_INTERNAL` (-2), so the mark changes nothing else.

  Its limits: a real motion still moves the hover, tooltips and `Input`'s own mouse state, because `push_input` updates them before `_input` (L3521-3524). A real button release still clears that button from the GUI's focus mask (L2462-2471). Real mouse events in 4.7.2 carry device 32, not 0.
- **Godot's own hover re-picks read the OS cursor, not the injected pointer.** `update_mouse_cursor_state` (which games call), a drop's end and a scene change pick at `Viewport.get_mouse_position`, which reads `GetCursorPos` and is garbage on a quiet run's hidden desktop (4.7.2 `window.cpp` L935-950, `viewport.cpp` L1483-1500, L2459, `scene_tree.cpp` L1692).

  The garbage has a cause: off the input desktop `GetCursorPos` fails with access denied (error 5), and `DisplayServerWindows::mouse_get_position` ignores the failure and returns an uninitialized `POINT`, leftover stack memory.

  It is stable at one call site within a launch, differs from launch to launch and never follows the drive, and `Input.warp_mouse` and `Viewport.warp_mouse` do nothing there. It reaches every pointer getter of the root viewport (`get_viewport().get_mouse_position()`, `CanvasItem.get_global_mouse_position()`) and `DisplayServer.mouse_get_position()`.

  What those getters read depends on the run. A visible run reads the real cursor. A headless run has no `FEATURE_MOUSE` on its display server, so they read `Input`'s pointer, which every injected mouse event sets, and they follow `click`, `hover` and `drag`. A quiet windowed run on Windows (a quiet `run_project`, or a `run_scratches` scene with `options.windowed`) never follows.

  Game code that must work under every run kind reads the input event's position: the GUI picks at the event's own position and the bridge's per-frame re-pick covers hover, so clicks and hovers still land. The real fix is in the engine (check `GetCursorPos`'s return and fall back to `Input`'s last position); godot-mcp runs the stock engine and cannot ship it.

  So while injected input owns the pointer (`_owns_pointer`, set by every injected mouse event), the input module (`_take_repick`) re-picks at the bridge's pointer on `RenderingServer.frame_pre_draw`, after the whole SceneTree process, with a motion of device `DEVICE_ID_INTERNAL` (-2, which GDScript has no constant for) through `push_input` (`repick` in `godot_mcp_hover.gd`, which a `scroll`'s pan notches after the first also call on Godot 4.8): no game `_input`, `_unhandled_input` or `gui_input` sees it, a physics `input_event` does.

  The re-pick would also bring back a tooltip the engine cancelled: `_gui_cancel_tooltip` (a `ui_cancel` press, a mouse-button press or a gesture) nulls `gui.tooltip_control`, so the next motion, even of zero distance, sees `over != gui.tooltip_control` and starts a new tooltip timer (4.7.2 `viewport.cpp` L1553-1564, L2011, L2246, L2297-2299, L2138, L2142-2146). `Viewport.cancel_tooltip` is not bound to scripts, so a drive cannot ask for the cancel.

  4.8: a `ui_cancel` press that hides a shown tooltip keeps `gui.tooltip_control` (4.8 `viewport.cpp` L2317-2331), so the motion after it starts no new timer for that Control.

  So the hover module (`godot_mcp_hover.gd`) marks the cancel in `note_input`, called first from the input module's `_on_window_input`, and `_repick` first runs `drop_rearmed_tooltip`, which hides and frees the re-armed tooltip at `frame_pre_draw`, before it is drawn, while the pointer stays on the same Control. Only the popup the engine parented to the hovered Control's tooltip owner is dropped, and the cancel mark's hover read, not the re-pick, skips tooltip windows.

  The re-pick itself sends no motion while the topmost embedded window at the pointer is a visible tooltip popup not queued for free (`tooltip_covers_pointer`): a border-hug placement can leave the panel over the pointer, and a motion would route into that window, so the root drops its hover and cancels the tooltip whatever its kind (4.7.2 `viewport.cpp` L3283-3320, L3297-3299, L3453; the default panel's `mouse_entered`, L1671, is a second cancel), and it would blink once per tooltip delay. A still hand leaves it shown. While such a tooltip covers the pointer, a root Control that appears under it is not hovered until the tooltip goes (a press, an Escape, a move), as for a still hand.

  The mark clears on a real mouse motion, on an injected no-button motion more than 5 px from where the cancel stood (L2117, L2138), and when the hover leaves the Control or is on none; a held-button motion or a smaller move keeps it.

  A real event the bridge swallows during a gesture marks nothing, and on the first frame a still-standing tooltip (not queued for free, so the engine never cancelled it, as when a game's `_input` handles Escape) clears the mark. A tooltip whose delay was still running when the game's `_input` kept an Escape is kept: the root's `is_input_handled()` read at `frame_pre_draw`, with no tooltip popup standing when the event came, says the GUI never ran its cancel; a kept press or gesture is not told apart (the GUI marks those handled itself), so its pending tooltip is still dropped, and the last event pushed in a frame decides.

  The drop runs only while the bridge owns the pointer and `repickHover` is on; then a re-arm by the game's own re-pick at the OS cursor is dropped too. A game's own `cancel_tooltip()` call or a focus loss is not seen.

  A real motion with no injected input in play hands the hover back, caught on the root's `window_input` before any game node can stop it.

  `run_project`'s `options.repickHover: false` (the game's `GODOT_MCP_NO_REPICK_HOVER=1`, carried in the endpoint as `repickHover`) turns the per-frame re-pick off, because 4.7.2 gives a script no hook for the game's own re-pick (decision 39).

  `_take_repick` then fires only for the one re-pick `_arm_repick` arms on a scene change and on `NOTIFICATION_DRAG_END` (the end of any GUI drag, a drop or a cancel, which the engine follows with its own re-pick), only while the bridge owns the pointer, under the same conditions; a real mouse taking the pointer back clears it.

  The tests: `tests/bridge/test_input.gd` (the `_take_repick` one-shots and the `note_input` cancel mark), `tests/bridge/test_dormant.gd` (the endpoint's `repickHover` from the environment and from attach and join files, true when missing), `GodotCommandLineTests` (the variable) and `InputTests` (`AHugTooltipOverThePointerStaysShown`, `TheEveryFrameRepickMovesTheHoverOntoACoverNobodyRepickedFor` on the shared run, `WithoutTheEveryFrameRepickOnlyTheGamesRepickMovesTheHover` on its own launch with `RepickHover = false`).

  The cancelled-tooltip tests are in `InputTests` too: `EscapeOverAShowingTooltipKeepsItHidden` and `AClickOnATooltipOwnerKeepsItsTooltipHidden` for a tooltip that stays hidden, and `AGameThatHandlesEscapeKeepsTheTooltip`, `AClickThenACoverWithATooltipShowsTheCoversTooltip` and `AClickThenAFreedOwnerLeavesTheNextControlsTooltip` for one that must stay or show.
- **With `emulate_touch_from_mouse` on, every left-button mouse event has a touch twin** (`InputEventScreenTouch`/`ScreenDrag`) with device `DEVICE_ID_EMULATION` (-1), injected events' twins included (`input.cpp` L850-861, L876-891). It is dispatched just before its mouse event, and Controls receive it in `gui_input` (`viewport.cpp` L2213-2287); a Button does not press from it.

  The mark cannot reach a twin, so the bridge tells its own twins apart by a flag set while the input module's `dispatch` runs, and swallows every other twin while a gesture plays or an injected button is held. Real touchscreen events are left alone, as real keys are. The project setting is dropped on a machine with a touchscreen (`main.cpp` L3662-3668), so tests turn on `Input.emulate_touch_from_mouse` instead.
- **Injected keys cannot carry the mark.** A key event's device is 16 (`input_event.cpp` L669-671) and the built-in `ui_*` actions match only device 16 or -1 (`input_map.cpp` L147-153), so a marked key would stop driving Enter, focus moves and LineEdit's editing keys. Real keys are therefore never swallowed; a quiet run keeps them out by never having focus.
- **A recorded run is uncapped and off wall time.** `--write-movie` sets `fixed_fps` (4.7.2 `main/main.cpp` L1961-1968), which skips `add_frame_delay` (L5170-5178), so the quiet 60 fps cap does nothing: InputProbe records at about 240 fps and a heavy game below 60, one movie frame per iteration at 1/60 s of game time.

  A real-millisecond bound in the bridge (`Time.get_ticks_msec`) therefore lasts fps/60 as long in the clip; a played duration counts movie frames instead (`clip_fps`, `GODOT_MCP_MOVIE_FPS`).

  A `SceneTreeTimer` (`create_timer`, with or without `ignore_time_scale`) already counts clip time, since it subtracts the process step (`scene_tree.cpp` L793-812), which `fixed_fps` pins at 1/60 (`main_timer_sync.cpp` L432-435): a 2000 ms timer ran 120 frames at both 240 and 20 fps (measured 2026-09-29), so `simulate_input`'s `wait` and `stress_input`'s gaps need no `clip_fps`.

  So does the Time module's step and capture deadline (`_begin` in `godot_mcp_time.gd`), which therefore fires after a quarter of its length in wall time at 240 fps and three times it at 20 fps.
- **A wait whose `elapsedMs` is exactly 5 x its timeout ended at the bridge's `backstopMs`**, not the server's cancel: the load clock was at or near its 5% floor. To time a call under `drive`, bracket it with `run_script` reads of `Time.get_ticks_msec()` and `Engine.get_process_frames()`, and read a clip's length with `ffprobe -count_packets`.
- **A quiet run cannot be muted by the game's buses or deafened by swallowing.** Swallowing in the bridge's `_input` misses scene `_input` handlers (they run first) and `Input` polling (updated before dispatch, `input.cpp` L1005-1041), and kills input the game synthesises itself; muting bus 0 hides the game's own mute and can leak into its saved settings.

  So quiet is made at launch: `window/size/no_focus` in the override (`project_settings.cpp` L1735, `main.cpp` L2723-2724: the window is shown with `SW_SHOWNA` and never focused, `display_server_windows.cpp` L1964-1966) and `--audio-driver Dummy`, whose thread still runs the mixer so playback advances (`audio_driver_dummy.cpp` L49-78).

  Windows clamps a new window's position onto the primary screen (`display_server_windows.cpp` L7180-7183, L7206-7211), so on Windows a quiet run starts on a hidden desktop through `DesktopProcess` (`CreateProcessW` with `lpDesktop`, since `Process.Start` cannot choose a desktop).

  The hidden desktop is `HiddenDesktop.Path`, `<station>\godot-mcp-<server pid>`, created at the first quiet launch and kept for the server's life. `CreateDesktopW` creates it in the server's own window station, `WinSta0` in an interactive session and a service station under ssh or a service, and the child's `lpDesktop` names that station, since a child named on `WinSta0` from session 0 fails its user32 start with 0xC0000142.

  Its windows never reach the user's desktop, and screenshots, input, recording and frame steps work there.

  There the bridge leaves the window at (0, 0) of that desktop (`GODOT_MCP_HIDDEN_DESKTOP`), since a native popup of a parked root is clamped to (0, 0) and loses its offset.

  Elsewhere the bridge moves the window off-screen in `_ready`, and it shows on the primary screen, unfocused, until then (measured on Windows before the hidden desktop: about 300 ms at (0,0)). Measured and rejected: `--position` (clamped), `--wid` (takes focus, and Godot treats itself as editor-embedded), minimized (nothing draws), `--headless` (never draws).

  Godot creates its main window without `WS_VISIBLE` and shows it in `Main::setup2` before any autoload runs (`main.cpp` L3459, `show_window` L1947-1978 in 4.7.2), about 0.9 s after `Godot.exe` starts, so no override or script can hide it.

  `STARTUPINFO.wShowWindow = SW_HIDE` does hide a window that still draws, but only when `Godot.exe` is started directly: `Godot_console.exe` builds a fresh `STARTUPINFOW` for the child (`console_wrapper_windows.cpp` L139-150) and drops it. Measured with a 5 ms window poller: gdtest, filtered itests and the `--import` prep put no window on the user's desktop; a not-quiet run started outside `run.ps1` (a plain `dotnet test`, or `quiet: false`) shows one, by design.
- **Injected pad events carry the pad's own device id** (0-15), not the mouse's injected mark.
- **By default a machine's real pads feed the same all-device actions and `ui_*` bindings as the injected pad.** This machine has four (`get_connected_joypads()` gave `[0,1,2,3]`), so `device=0` is a real pad's id too; they moved the fixture's menu focus within two frames of start.

  Device 3 (a Winwing MCDU) rests its left stick at about -0.98 and jitters every few seconds; after any `Input.action_release` (the shared reset does one per test) its next jitter is "just pressed" again and moves GUI focus (4.7.2 `viewport.cpp` L2340-2380, `input.cpp` L1033-1037, L1428-1444), and a focus move between a click's press and release drops the press (`base_button.cpp` L193-197, L270-272).

  So every shared test session launches shut out of real pads (measured: `StressTests` lost one press in twenty about 3 runs in 20 with the pads live, and none in 549 clicks with the pad out of play), and a test that needs them live launches its own game. The pad tools' default id skips every connected real pad's.
  - `options.shutOutRealGamepads` (`run_project`) and `options.shutOutRealGamepads` (`attach_project`, `arm_project`) keep them out.

    The override writes `joypads/ignore_joypad_on_unfocused_application=true`, and the bridge (`bridge/godot_mcp_gamepad.gd`) marks the application unfocused at startup and after every application focus change (`scene_tree.cpp` L934-947), never on the root Window's focus signals, which an embedded popup also fires and a focus-out then would close (`popup.cpp` L114-121). Godot then drops the driver's pad input (`input.cpp` L1652, L1684) while injected events get through.
  - Its costs are why it is opt-in. Game nodes receive application focus-out notifications: delve mutes on them. Held injected keys release on a real focus change (`input.cpp` L1600-1623). Held injected pad buttons and axes are sent again after it, and again when the OS takes focus from the window (Windows clears pressed input once more then), so their actions fire again.
- **An injected pad never shows as connected.** `get_connected_joypads`, `is_joy_known` and `get_joy_name` are filled only by the platform's pad driver; a game that waits for a connected pad needs an OS-level virtual pad.
- **Input calls to one session run one at a time** (a second waits; two sessions play input at once).
- **Physics picking (a `CollisionObject`'s `input_event`) lands in the next physics tick, not the frame the event is pushed**, so it can fall after a gesture's two settle frames (`SETTLE_FRAMES` and `play` in `bridge/godot_mcp_input.gd`). The GMCP-43 spike measured a click's release `input_event` after the settle frames in 5 of 5 clicks at 20 Hz physics and 60 fps, and in 6 of 6 clicks uncapped at 60 Hz physics (245 fps).

  So `play` awaits one `physics_frame` before the settle frames when the gesture sent a mouse button or wheel event and no tick has run since (`Fired.stamp_button` and `physics_wait_due`, in `bridge/godot_mcp_fired.gd`); at 60 fps and 60 Hz that costs nothing, otherwise at most one tick.

  A test that must reproduce the fast-frames case sets `Engine.max_fps = 0` and turns vsync off (`DisplayServer.window_set_vsync_mode(VSYNC_DISABLED)`), since vsync alone paces frames near the physics rate (`WorldTargetTests.AnErrorRaisedInAnAreaInputEventHandlerIsInTheClicksOwnReply`, `FiredSignalsTests.AWorldClickListsItsReleaseWhenFramesOutrunPhysicsTicks`), and restores both afterwards.
  - An error raised in such a handler then misses the click's error feed and shows up on a later call (GMCP-84).
- **A paused game starts no tooltip.** Godot starts a tooltip's timer only from a motion with no button held over a Control that can process (4.7.2 `viewport.cpp` L2117, L2136), and a pausable Control in a paused tree cannot, while `gui_get_hovered_control` still names it; a timer already running fires paused, since it is `process_always` and ignores the time scale (L2144-2146).

  The engine cancels a tooltip on a mouse press (L2011), never on the release. The tooltip shown need not be the hovered Control's: `_gui_get_tooltip` (L1566-1596) climbs the parent Controls to the first with text, stopping after a Stop-filter or top-level one, and the popup becomes a child of that owner (L1687), not of the hovered Control.
- **Headless, a C# field named like an engine property hides it from `Object.get` and `set`.**

  The headless tools run C# scripts as real instances (the editor gives a non-tool script a placeholder, `object.cpp` L985-990, `csharp_script.cpp` L2349), `Object::get` asks the script instance first (`object.cpp` L319-326), and the C# generator writes a getter for every non-static field, private ones too (`ScriptPropertiesGenerator.cs` L214-239); so `PackedScene::pack` stores a `private float scale` as `scale = 1.0`, which loads as `(0.00001, 0.00001)` (`node_2d.cpp` L191-201).

  `SceneEdit.pack_native` rewrites the packed `_bundled` records to hold the engine's value, and `scene_props.gd` reads and sets engine properties through `ClassDB`.

  An instanced node is worse: its scene is built whole, script included (`packed_scene.cpp` L266, L233 for an inherited root), before the instancing record's overrides are set with `Object::set` (L494), which the script instance answers first (`object.cpp` L239-245), so an override lands on the field (a `Vector2` set into a `float` field reads back `0.0`) and the engine keeps the base value.

  So every headless instantiation for editing goes through `SceneEdit.instantiate_native`, which re-sets each hidden engine property through `ClassDB` from the SceneState stack, inner scenes first, skipping Object values (a `local_to_scene` resource would be shared); and `pack_native` drops a non-plain record's pair when the engine value equals what the instanced or base scenes give the node, walking their states (`SceneState.get_node_instance(0)` of an inherited scene is its base, L1921-1924).
- **Godot's `pack` compares a plain node's properties with the ClassDB default, which is not always what the node reads in a scene.**

  `ClassDB` builds a class's defaults from a parentless instance (`class_db.cpp` L2184-2196), so every Control subclass has a `layout_mode` default of 3 (uncontrolled, `control.cpp` L978-982), while `Control` itself registers 0 (L4911-4912); a `ColorRect` under a Control in position mode reads 0 and `pack` stores `layout_mode = 0`, which the editor writes too and which loads identically.

  So `SceneEdit.keep_source_set` drops, after the native-value rewrite, each pair the source's record did not store whose value equals what the source node reads (instantiating the source again, so its scripts' `_init` runs once more).

  It then instantiates the result and, for each node where a dropped property would load differently, keeps Godot's pack form of that node alone with a `warning` naming its path and the values (`<path>.<prop> would load as <v>, not <v>`). Only a trimmed scene that cannot be instantiated keeps the pack form of the whole scene. Object values are never dropped: a dropped one would stay among the packed variants and still be written.

  The put-back of a line the source stored that the pack drops reverts the same way, per node, with the restore warning (`<scene>: left out lines the source stored for <paths> that Godot's pack drops, since keeping them would change how they load: <reasons>`); a node that kept the pack form gets no restored lines.

  A `TabContainer` stores `tab_N/title`, `icon`, `disabled` and `hidden` by page position, but Godot's tab bar moves them with the page and the keep logic loads every dropped or put-back line, so after an insert, move or delete they follow their pages. The later pages' `metadata/_tab_index` lines are renumbered, as Godot sets them on every `move_child`, and `current_tab` follows the current page after an insert or move among pages.

  Out of the tree `TabContainer.set_current_tab` only keeps the value for entering the tree, its getter reads the tab bar, and the bar's first `add_tab` makes tab 0 current, so `pack` would save `current_tab = 0`.

  `SceneEdit._restore_hidden` (every headless open of packed text: the edit ops, `batch_scene_operations` and the check's re-opens) calls `SceneTabs.restore_current`, which sets the bar's current tab from the SceneState's stored value when in range and different from the bar's. It blocks the bar's signals: out of the tree a `tab_changed` runs the TabContainer's repaint at once and changes the pages' stored visibility.

  `metadata/_tab_index` is refused as a property to set. A new child is a page, and is saved without `visible = false`, only when it is a Control that is not `top_level`: Godot hides every page it adds, so the loaded page reads hidden anyway.

  `duplicate_node` of a page puts its tab title, icon, disabled and hidden state and the current page back after the pack under the holder, since a page taken out of its container loses them (`SceneNodes._tab_state`, `_restore_tab_state`).

  The editor writes that `layout_mode = 0` too (measured with a headless 4.7.2 editor, an `EditorPlugin` and `EditorInterface.save_scene()`, about 5 s: a quick way to learn what the editor writes).

  Anchors set on a Control left in Position mode read back as set, but the node keeps reporting the top-left preset (`control.cpp` L1071-1075) and saves `layout_mode = 0` beside `anchor_right = 1.0`, a node the editor cannot make since its inspector shows `anchor_*` only in Anchors mode (L630-637); so the headless tools refuse a non-zero anchor there.

  Godot itself keeps such a node through load and save, script and editor alike, and lays it out by its anchors; a `layout_mode = 0` node with anchors in a scene was written by godot-mcp before 0.6.1, never by the editor (delve's scratch Backdrops are that).

  Under a Container, `anchor_*`, `offset_*`, `grow_*` and `anchors_preset` lose their storage flag (L568-571), so a set there reads back and is lost at save: the tools refuse it. A report calling a scene "editor-written" is checked against the Claude transcripts under `~/.claude/projects/*/*.jsonl` (with `subagents/`), which hold the tool call that wrote a node.
- **The editor binary lists only a C# script's `[Export]` members, while `get` reads every field.** The server runs Godot's .NET editor binary, a tools build, whose `CSharpInstance::get_property_list` reads `exported_members_cache` (4.7.2 `csharp_script.cpp` L1519-1527, L2725-2750), while `get` calls the generated getter for any field (L1500-1514; `ScriptPropertiesGenerator.cs` L122-127, L233-237).

  So a tool that asks the property list whether a name exists refuses a private C# field it could read. `godot_mcp_json.gd`'s `has_property` also accepts a name `in` the object that is not a method, signal or class constant, since `in` is true for those three as well (measured).
- **Godot converts a property's or argument's value silently**, so the `Inspect` module converts JSON by the declared type itself and reads the value back: a native setter given the wrong type fails with no log (`class_db.cpp` L1569-1610), a typed GDScript member that cannot construct the value is a silent false (`gdscript.cpp` L1536-1557), and C# turns a Dictionary into `Vector2()` (`variant.cpp` L1745-1761).

  A read-back that differs (a clamping setter, a read-only property) is put back and fails.

  The declared type has two forms: a method parameter or a variable not exported carries `PROPERTY_HINT_ARRAY_TYPE`/`PROPERTY_HINT_DICTIONARY_TYPE` with type names (`"int"`, `"String;int"`), an exported one `PROPERTY_HINT_TYPE_STRING` with numeric specs (`"2:"` for `Array[int]`, `"24/34:Node2D"`, `"4:;2:"` for `Dictionary[String, int]`; 4.7.2 `gdscript_parser.cpp` L4866-4985), so a converter that reads only the first silently passes an exported container untyped.
- **A property's declared type is not always the type it reads back.**

  `get_property_list()` reports the `ADD_PROPERTY` declaration, not the getter's return type, and in 4.7.2 the two differ for 85 Node properties: `Control.theme_type_variation` is declared a String and reads a StringName (`control.cpp` L5033, L3670), while `TouchScreenButton.action`, `AnimatedSprite2D.autoplay` and `BoneAttachment3D.bone_name` go the other way.

  Six declare a Packed array and read an `Array` (`CodeEdit`'s `line_length_guidelines`, `delimiter_strings`, `delimiter_comments`, `code_completion_prefixes`, `indent_automatic_prefixes`, and `SoftBody3D.pinned_points`).

  So the read-back check (`same` in the JSON module) compares a String and a StringName by their text, and two kinds of array element by element by the same rule, an int never equal to a float.
- **`call_method` reaches C# `internal` methods too**: Godot's C# source generator exposes every method with a Godot-compatible signature, with no accessibility filter (`ScriptMethodsGenerator.cs` L128-135), and calls one only when the argument count matches exactly, so optional parameters are passed.

  A refused call is recognised only when the error feed has placed Godot's `callv` error in the `Inspect` module's `call_method` and its message names the called method (`::<method>': `), which needs script backtraces (debug builds, or `always_track_call_stacks`); without them the call returns null with the error in `errors`.
- **A fixture copy is a committed git repository without a `git init` of its own**: `CommittedFixture.CopyTo` (used by `ProbeProject`, `CsProbeProject` and `ProjectImportTests`) commits each fixture folder once per test process in a template under the temp root, deleted at process exit, and each copy takes the template's top-level files and its `.git`; git re-checks the copied index's stale stat info on the first status, so the copy reads clean.

  Nothing may run a server or Godot in a template, since the server writes `.git/info/exclude`. The two imported templates (`CsProbeProject.ImportedWithAsync`, `ImportedIcon`) are copies of their own, which Godot imports once per test process before anything copies them.
- **The `CsProbe` fixture is a C# project built by the tests**: `CsProbeProject` copies it to a temp folder and runs `dotnet build -c Debug -p:GodotTargetPlatform=windows` there (node reuse and the shared compiler off, the parent's MSBuild variables removed, stdin closed, a 15-minute hang guard that fails as hung, since on a loaded machine a build outran two minutes).

  It builds per test for `new CsProbeProject()`, and once per test process for each distinct set of extra sources (none for `SharedCsProbeSession`) through `CsProbeProject.BuiltWith`, whose copies take the built `bin/Debug` with every source older than the dll, so prep finds them built (`PrepHasBuilt` asserts no prep build ran).

  `CsProbeProject.ImportedWithAsync` gives such a copy the state of a Godot import too, and `ImportedIcon` gives an InputProbe copy an imported PNG, with or without its imported file; both keep file times, which the prep compares. A test about the build or the import itself starts from `CsProbeProject.Unbuilt()` or a project never imported.

  A headless readback that only checks structure after an op that wrote a `.uid` passes `prepare: "never"`: with no uid cache yet, the new `.uid` would make its prep import (about 4 s). Its own `Directory.Build.props` and `Directory.Packages.props` stop the repo's from applying.
- **Frame control shares the game's own pause.** `pause` sets `SceneTree.paused`, the one flag a game's pause menu uses, so a game can undo it; results report the state read afterwards.

  Nodes with `PROCESS_MODE_ALWAYS` or `WHEN_PAUSED` keep running while paused and during a step, and every step sends the game `NOTIFICATION_UNPAUSED` then `NOTIFICATION_PAUSED`. The bridge is `ALWAYS`, and `process_frame`/`physics_frame` fire regardless of pause (`scene_tree.cpp` L649, L713), which is what keeps it answering.
- **A probe node's `PROCESS_MODE_ALWAYS` is inherited by its children.** A node `run_script` adds with `PROCESS_MODE_ALWAYS` makes every child it holds ALWAYS too (INHERIT), so a probe that owns the nodes under test hides the tree pause. Give test nodes `PROCESS_MODE_PAUSABLE` explicitly.
- **A probe's samples can go to a file, and a `quiet: false` run is uncapped.** A probe driven through `drive` can write its samples with `FileAccess` to an absolute path under `.tmp/`, which gets past `run_script`'s 20,000-character value cap. A `quiet: false` run is not frame-capped (about 240 fps measured), so a schedule counted in frames must scale with it.

  A `preview_scene` run has no session to read from; to see inside one, give the scene a `PROCESS_MODE_ALWAYS` probe that appends JSONL to an absolute `.tmp/` path.
- **A gdtest cannot read a viewport.** `run_tests.gd` runs from `SceneTree._initialize`, where the root is not yet in the tree, so `get_viewport()` is null for a node added to it; the `Parameter "t" is null` print of a headless `get_image()` is therefore covered by `HeadlessCaptureTests` only, and `test_frame.gd` keeps its nodes out of the tree.
- **A gdtest that reaches a bridge path stamped with `Time.get_ticks_msec()` sees real gaps.** The input capture records a `wait` between two events 20 ms or more apart, and a scheduler stall on a busy machine can put one between two back-to-back sends. Such a test filters `wait` items out, or passes fixed timestamps through `record_sent` / `record_real`, as `test_capture.gd`'s other cases do.
  For the same reason it cannot walk live Controls: outside the tree `is_visible_in_tree()` is always false and `get_path()` errors (`canvas_item.h` L118, `scene_tree.cpp` L589-590), so a check that scans visible Controls (`wait_for {text}`) keeps its decision in a pure static function a gdtest feeds stand-ins, and its live-walk cases go in an itest.
  For the same reason it cannot play audio: a player played inside `_initialize` logs `Playback can only happen when a node is inside the scene tree`, which `run_tests.gd`'s `ErrorRecorder` counts as a failure (`scene_tree.cpp` L586-591).
- **A gdtest's printed tail names no failure.** The tail ends with the watch test's expected `ERROR: shout` backtrace on every run, green or red; read a failure from the `FAIL` lines (printed on a failed run, or `rg ' FAIL ' .tmp/gdtest.log`, each line behind the gate's stamp).
  On CI the log is lost with the runner, so the job log's printed `FAIL` lines are the only record. A CI gdtest step that ends near 60 s means a test's hang guard ran out, not that the suite is slow: a worker-pool starvation in `test_capture_frames.gd` gave runs of about 62 s.
- **A step counts drawn frames.** It waits on `frame_post_draw`, which never fires while the window cannot draw (minimized) or, in low-processor mode, while nothing changed (`main.cpp` L5071-5087); both are refused up front, and a step whose frames stop mid-way ends at its deadline.

  Physics ticks per drawn frame vary with frame time (`main_timer_sync.cpp` L355-356) unless `--fixed-fps`, so a process step's `physicsFrames` varies while a physics step's is exact; a physics step's pause lands after the next tick has already flushed input and run the physics servers' `sync()`/`flush_queries()` callbacks (`main.cpp` L4972-4999). A quiet off-screen window is not held to 60 fps (about 170 measured).
- **`wait_for` expressions see only their inputs** (`node`, `root`, `tree`, `Input`, `Engine`), not autoloads or other singletons (`expression.cpp` L707-734): reach an autoload through `root.get_node`. An expression naming `node` without a `node` in the condition parses and then fails each check, counting as not met with one error in the feed.
- **`Expression.parse` answers OK for a source with text after a complete expression and ignores that text** (4.7.2 `expression.cpp` L1043-1046, L1480-1491), and its keywords are only `in null true false PI TAU INF NAN not or and self` (L444-474), so `a if b else c` parses as `a` and `x is Node` as `x`.

  Every condition parse goes through `parse_condition` in the conditions module (`godot_mcp_conditions.gd`), which re-parses the source wrapped as `(%s)` and `[%s, 0]` (each catches trailing text the other misses: `1)` and `1]`) and refuses when either fails. Both sides of `and` and `or` are always evaluated (L1264-1277), and `execute` keeps the last error text after a successful run (L1497-1505): read `get_error_text()` only when `has_execute_failed()` is true.
- **The bridge dials once and says hello late.** It connects in its `_ready` and sends the hello in its first `_process`, after every `_ready`/`_Ready`, and never redials; so a game frozen at a startup breakpoint keeps its connection only because `BridgeListener` holds a hello read open while a session waits for a bridge (5 s when none does).

  A run still stops Godot at its 15 s handshake timeout (load-adjusted, so a loaded machine gives it longer in wall time): startup code is debugged through `attach_project`.
- **The process the server starts is not the game.** On Windows it is the `Godot_console.exe` wrapper, so `run_project`'s `processId` and `GodotSession.ProcessId` are the wrapper's; the game (Godot.exe) reports its own pid in the hello (`GodotSession.GameProcessId`), and the hang watchdog samples that one.

  The wrapper's exit code is not the game's to trust (after an outside kill both read -1), so the run opens a handle on the game's pid at the hello (`GodotRun.KeepGameHandle`): a pid opened after the game is gone gives no code, and could name another process.

  A stopped session keeps its game's pid, so a test kills a game by pid only through a handle held since the game was known live, or one whose process creation time matches the `GameStartTime` the server read at the hello (`SessionHarness.OpenGame`). `Process.GetProcessById` opens no handle, and a later `Kill` opens one by pid: on a busy machine, the shared build box included, that kills whatever process Windows has since given the pid, with its tree.
- **A timed-out call fails up to 3 s later than its timeout**: the watchdog's 2 s ping, plus a 1 s CPU sample when the ping goes unanswered. It never uses `Process.Responding`, which asks the window through `SendMessageTimeout` and counts a thread as hung only after 5 s; `ProcessThread.WaitReason` throws unless the thread waits, so it is read only in the Wait state.
- **An attached session has no process and no captured output.** Its game must start after `attach_project` has written `override.cfg` and the one-use `.godot/godot-mcp/attach.json`: a game already starting when the call comes has read its settings without them. The exception is a game started on an armed folder, which `attach_project` joins while it runs; a game started before `arm_project` has no bridge at all, since an autoload is read only at start.
- **An empty native Object property is not a GDScript null**: a native getter's null Ref is `TYPE_OBJECT`, equals `null` and fails `is_instance_valid` like a freed object; only `str()` tells them apart (`<Object#null>` against `<Freed Object>`). The JSON module reads it as null and the read-back comparison treats it as null.
- **Outside the editor, `ResourceLoader.get_resource_uid` reads only the uid cache** (`core/io/resource_loader.cpp` L1412-1416 in 4.7.2), so in a project never imported it is -1 for every file, even one whose header carries a uid; and a `--script` save writes no uid at all. `scene_edit.gd` therefore reads uids from the source file, the file's header, its `.uid` or its `.import`, and writes them back after each save.

  A script or shader with none of those gets the `.uid` the editor's scan would write (`ResourceUID.create_id_for_path`, `editor_file_system.cpp` L1384-1394; measured identical to an import's), since only that scan creates one (`should_create_uid_file`, `resource_loader.cpp` L1428-1440).

  Until the cache records a uid, each load outside the editor logs `invalid UID … using text path instead` (`resource_format_text.cpp` L491-506), and no script API saves the cache (`resource_uid.cpp` L417-427).

  `FileAccess` can append to it in the engine's layout (a little-endian 32-bit entry count, then per entry a 64-bit id, a 32-bit length and the UTF-8 `res://` path; `load_from_cache` L305-341, `update_cache` L343-375), which `SceneFiles.cache_uid` does for each uid a headless run creates, never creating a missing cache.

  An editor open on the project rewrites the cache from its own list on its next save and can drop those entries, so prep compares the cache's ids with every scanned `.uid` file and `.tscn`/`.tres` header uid rather than file times, and skips folders the scan never reaches (a "." name, a `.gdignore`, a nested `project.godot`: `editor_file_system.cpp` L1179-1183, L3494-3505), where an import would never record the uid and so would be due on every run.

  A scratch project inside an ignored folder (the repo's `.tmp/`) gets an empty `git ls-files --exclude-standard` list, so the prep walks the project folder as it would outside git and builds and imports for it. A first headless run's import writes a `.uid` for every script, so a test of a missing uid creates its script after that. A binary `.scn` has no readable uid, so the edit tools refuse it; a `.xscn` keeps its uid in a `.uid` file beside it, so they take it.
- **An edit of a node inside an instanced scene, or a delete of a node an inherited scene gets from its base, is lost at save**: `pack` stores only nodes the root owns and the instance re-creates the rest (`packed_scene.cpp` L799, L1142). The headless edit tools refuse both, naming the scene to edit instead, as the editor does. A connection is lost only when its source is inside the instance; its target may be (it is saved by path: `packed_scene.cpp` L1142-1143).
- **A C# node whose class is missing from the assembly has no script**: while the build is red, `get_script()` returns null even though the scene stores `script = (res://X.cs)`, so the headless tools read the script from the scene state when they need to know a node is C#, and for an instance root follow its scene file's dependencies (and theirs) to a `.cs` script.
- **On a `--script` run, a C# addon's resource loaders and savers register after the script's `_init` and before its `_initialize`**, so a load from `_init` cannot read an addon's format; and an import that registers a new `[GlobalClass]` loader or saver scans without it, so prep runs the import twice (`ProjectPrep.SecondPassReason`).
- **A resource's scene loaded by a C# loader stays cached after it is released**, so a reload after a save in the same request needs `CACHE_MODE_REPLACE`, else it returns the old object.
- **A `push_error` reports `core/variant/variant_utility.cpp`, not the calling script**, so the file of a logged error does not tell a script's own error from the engine's.
- **A GDScript parse failure logs only `gdscript_resource_format.cpp`, and the loader still returns the script**, so a failed script stays cached and a later load logs nothing: the load-error check judges a scene's own scripts by whether they load and instantiate, not by what a load logs.
- **A tool method has at most five schema parameters**, plus a `CancellationToken`. The SDK builds a tool's flat schema from the method signature, so flags beyond five go into an `options` object: `run_project(projectPath, scene, userArgs, engineArgs, options {quiet, shutOutRealGamepads, session, prepare, preset, record, dropIdle})`, and `gamepad_axis` / `gamepad_stick` take `options {durationMs, release}` (`SweepOptions`) before `session`.
- **Prep's `dotnet build` runs without the server's MSBuild environment**: the parent's MSBuild variables are removed, `MSBUILDDISABLENODEREUSE=1` is set and `-p:UseSharedCompilation=false` passed, because a leftover MSBuild node or compiler server holds the redirected output pipes open.

  `ToolProcess` stops reading 5 s after the process exits if a grandchild still holds them, and logs that it did. Never `--build-solutions`: the editor dies on a cold cache. An import writes a `.uid` file beside every script, which is why prep imports only when an imported file is missing, never merely because `.godot/` is.
- **Several sessions can share one project folder** (delve's server and clients).

  They share its one `override.cfg`, which is removed only when the last live session on the folder ends, across servers too (its owners line lists each server with a live session there, and a killed server's file is swept at the next server start), so they must agree on `shutOutRealGamepads`; and only one plain attach per folder can wait at a time, since the attach file is one per folder, while joins of different dormant games each have their own `join-<pid>.json` and wait at once.
- **A missing project DLL shows first as an autoload error**: a headless `--script` run binds C# exactly as a normal run does, loading `.godot/mono/temp/bin/Debug/<assembly>.dll` at module init, before autoloads (Godot 4.7.2 `gd_mono.cpp` `_try_load_project_assembly`).

  When that DLL is missing (a fresh worktree, a red build) the load fails silently unless `--verbose` (`.NET: Failed to load project assembly`), every `.cs` binds no class, and the first line logged is `Failed to instantiate an autoload, script '….cs' does not inherit from 'Node'` (`main.cpp`), then `Cannot instantiate C# script because the associated class could not be found` for each C# script loaded (measured on an opening-hand copy, #18).

  Read that line as a build that did not produce the DLL, never as a `--script` limitation. The headless scene tools know this: under a failed prep build they report the `csharp` block and drop those two lines from `errors` (`HeadlessTools.AddBuildAndErrors`).
- **`run_csharp` and the other C# tools under `pwsh run.ps1 drive` need `pwsh run.ps1 dotnet` first in a fresh worktree.** `drive` builds the server project only, and the server finds the C# helper's extension beside its exe or in its checkout's `bin/dotnet/` (`Installation.FindDotnetExtension`), which only `run.ps1 dotnet` (or a publish) puts there.
- **A drive cannot show what an agent's think time does.** `pwsh run.ps1 drive` sends its calls milliseconds apart, while an agent's next call comes seconds later, and under `record: true` the game clock runs on between calls; to reproduce a report that turns on the gap, put the gap in the calls file by hand (an `output` wait that times out).
- **A project in an ignored folder is walked, but its ignored sibling projects are not.** `PrepScan` lists sources with `git ls-files --exclude-standard`, and a project folder under which git lists nothing (the repo's `.tmp/`) is walked like a project outside git, so an edited `.tmp/` copy of a fixture is rebuilt.

  A sibling project its csproj references that is also ignored stays unseen, so an edit there never reads as stale: build it by hand, locally, since a routed gate build leaves its `.godot/` on the build box and brings no DLL back.
