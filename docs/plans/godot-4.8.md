# Godot 4.8 support

The design for GMCP-665 (Support Godot 4.8), in vNext. Godot 4.8-stable came out on 2026-12-10. The owner asked for the plan; airport-life asked for confirmed support and corrected docs.

## Goal

One godot-mcp build drives games on Godot 4.7.2 and on Godot 4.8, and says so. 4.7 stays supported, since most of the game repos are on it. A game is never upgraded by being driven.

## What the audit found

Every engine behaviour godot-mcp relies on was compared between the 4.7.2 and 4.8-stable sources. The tables are in [research/2026-12-22-godot-4.8-bridge.md](../research/2026-12-22-godot-4.8-bridge.md) (bridge and headless scripts), [research/2026-12-22-godot-4.8-server.md](../research/2026-12-22-godot-4.8-server.md) (server, C# helper, tooling) and [research/2026-12-22-godot-4.8-notes.md](../research/2026-12-22-godot-4.8-notes.md) (release notes and open regressions).

The wire, the command line, `override.cfg`, input injection, the `Logger` class and the scene file's records are unchanged; how a value is laid out in a file is not (the last row). These break:

| On 4.8 | Item |
|---|---|
| Every C# tool is refused: the helper's loader accepts only GodotSharp 4.7 | GMCP-668 (the helper loader accepts GodotSharp 4.8) |
| The import a prep runs would rewrite a 4.7 game's `.csproj` to 4.8.0 and net10.0 (measured), so the server refuses it | GMCP-669 (stop an import from upgrading the .csproj) |
| A process the game started outlives the console wrapper, and a stop misses it | GMCP-670 (find the processes a 4.8 game started) |
| A headless edit of a TabContainer's pages saves another page as the current one | GMCP-673 (headless edits change the current page) |
| Every editor session reports a known noise line as an error | GMCP-671 (the progress dialog's noise line) |
| `scroll` by pan moves 1 px a notch; Alt+Enter can make a parked quiet game fullscreen | GMCP-672 (scroll by pan and the parked window) |
| Item targets in a right-to-left ItemList aim at the wrong place | GMCP-674 (right-to-left ItemList) |
| `watch` refuses the new streaming texture monitor | GMCP-675 (the new monitor) |
| `Object(...)` values span several lines in saved files, so an edit on 4.8 rewrote untouched parts of a 4.7 scene | GMCP-676 (files with multi-line Object values) |

## Decisions

Each is an orchestrator decision, open to the owner.

- **Both versions, one build.** The C# helper stays on net8.0 against GodotSharp 4.7.2, because a build against the older version binds to the newer one and not the reverse. GDScript tells the versions apart by `Engine.get_version_info()`, or by whether ClassDB has the property or constant.
- **Never upgrade a game by driving it.** When the server's Godot and a project's Godot.NET.Sdk differ in major.minor, in either direction, a prep that has to import, and `run_editor`, are refused before Godot starts for them. The refusal names both versions and the two ways on.
- **Pan scrolling keeps its meaning.** The `scroll` tool scales its delta on 4.8, so a notch moves what it moves on 4.7. A raw `simulate_input` pan stays as given.
- **Children are ended and reported** on 4.8 as on 4.7, whether or not the console wrapper has gone.
- **Citations stay pinned to 4.7.2**, with a "4.8:" note only where the behaviour differs.

## Order

1. Now, side by side, each green on 4.7.2 with a test for each version's behaviour: GMCP-668 (helper loader), GMCP-669 (.csproj guard), GMCP-673 (tabs), GMCP-671 (editor noise), GMCP-672 (scroll and window), GMCP-674 (right-to-left lists), GMCP-675 (monitor) and GMCP-676 (multi-line values).
2. GMCP-670 (child processes) after GMCP-645 (keep a refused leftover's wait-rights handle), which rewrites the same code.
3. GMCP-667 (run the tests on a chosen Godot version). Its first full run on 4.8 decides what else is needed.
4. GMCP-677 (messages, README, skill and decisions) last, when both versions are green, with the reply to airport-life.

## Tests

The GDScript tests run on this PC, so a bridge or headless fix is seen red on 4.8 first: `GODOT_PATH` set to the 4.8 console build, then `pwsh run.ps1 gdtest`. The integration tests run on a builder; both builders hold 4.7.2 and 4.8.0, and `-Engine` picks one per run (`pwsh run.ps1 itest -Engine 4.8.0`; [DEVELOPMENT.md](../DEVELOPMENT.md#commands)).

A change to the bridge, the headless scripts, the C# helper or launching runs its integration tests on both versions. A release runs the full suite on both.

## Risks

- **4.8.0 may crash in headless editor runs of C# projects** (godotengine/godot#126525, open). Our import command exited cleanly twice on a copy of CsProbe. A 4.8.1 is being prepared, with no date.
- **The class methods GodotSharp generates are not in the source tree**, so only the C# integration tests prove the helper on 4.8.
- **Movie and real-time recording** changed underneath (shutdown order, HDR conversion, the display server). No break was found by reading; the first 4.8 run covers them.
