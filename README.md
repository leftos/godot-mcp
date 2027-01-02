# godot-mcp

An [MCP](https://modelcontextprotocol.io) server that lets a coding agent (Claude Code, or any MCP client) run your Godot 4 game, see it, play it, inspect and change it while it runs, and edit its scenes, for GDScript and C# projects alike. It injects a small bridge into the game when it launches it, and never touches your project's tracked files.

What changed in each version is in [CHANGELOG.md](CHANGELOG.md).

## What your agent can do with it

**Run and watch the game**

- Launch the game (or one scene), restart it, stop it, open the Godot editor and drive its windows the same way, or attach to a game you started from the editor, or (once the folder is armed) to one already running; run several sessions side by side.
- Start a server or mock backend the game needs beside it, declared by name in `godot-mcp.json`; the call can wait for the line it prints before returning, read its output, restart it with the same command and ready line, and stop it with everything it started in one call.
- Launch quietly by default: off-screen, unfocused, silent and deaf to your own mouse, keyboard and pads, so the agent can play while you work.
- Preview a single scene as a picture without playing it, 2D or 3D, framing a 3D scene that has no camera.
- Play a project's scratch scenes step by step in headless games (or hidden, off-screen windows, to look, watch and take a screenshot at chosen steps), each step ending on its pace or on a condition its scene names, and get a verdict for each, with the failing step, its errors and its output.

  A long run can play in the background while the agent waits on its log, and be read or stopped at any time.

  `godot-mcp --run-scratches <projectPath>` runs the same check from a terminal or a CI step and exits 0 when it passed, 1 when it did not.
- Take screenshots, whole or cropped, save one straight to a named picture in the project, or take a series at set moments of an animation in one call, crop and enlarge a screenshot already taken to read its small print, and save baselines to catch visual regressions.
- Record a run to video and cut the marked moments into MP4 clips, with the idle time between the agent's steps left out on request; or record the game's window in real time, with the game's own sound, as a player sees it, from a start to a stop.
- Read the game's errors with file, line and stack on every call, plus its full output log.

**Play it**

- Click, drag, hover (and read the tooltip), scroll with the wheel or a trackpad pan, type text and press keys, aimed at a Control by name or by the text it shows, at a row, tab or tree item inside a list, at a dropdown or menu item (opening the dropdown first), at a 2D or 3D world node through its camera, or at viewport coordinates. A click, drag, key or typed text reports the signals it set off, with how many listeners each had.
- Press InputMap actions, and drive virtual gamepad buttons, sticks and triggers.
- Replay arbitrary input event sequences, record what a person played and replay it, and throw random input at the game to find what breaks it.
- Pause, step single frames and change the time scale, so a check lands on an exact frame.
- Wait for a condition (a node appears, a property changes, a signal fires, a caption shows, or the game prints a line) instead of sleeping.

**Look inside it while it runs**

- Browse the live scene tree, list the UI with its on-screen rects, and inspect any node's properties.
- Set properties, call methods, and run a GDScript snippet in the game.
- Watch several properties, expressions, signals and performance monitors (frame time, node and draw counts, the game's own) frame by frame while the agent plays, and get back when each one changed and its range, or which frames hitched; follow the game's audio players and get each sound's start, pause, resume and end on the same frame clock, and which buses carried sound and when; or snapshot a subtree before and after an action and diff the two.

  Every watched point, signal and sound carries its time on the drive clock, so the watches of two games (a host and a guest) line up with each other and with a wait's `metAt`.
- Look up any class's methods, properties and signals.
- Read a game's own state in one call, from the nodes it marks with the `mcp_state` group and a `_mcp_state()` method, or `_McpState()` in C#.
- In C# games: list a C# object's members (private ones and overloads included), read and set members Godot cannot reach, call any method (generics, records, async `Task`s), and run a C# snippet that uses the game's own types; list the game's own cheat and debug methods it marks with a `[GodotMcpTool]` attribute, and call them by name with named arguments.
- Run a whole scripted sequence of steps and checks in one call.

**Edit the project without running it**

- Check that scripts and scenes load and shaders compile, including a C# file through the real build, with compiler errors quoted.
- Create and save scenes; add, delete, duplicate, reorder and reparent nodes, touching only the lines an edit changes; attach scripts; load sprites; set properties; connect and disconnect signals; many edits in one batch.
- In a project with the godot-xaml addon, every scene tool takes its `.xscn` scenes (and `validate` its `.xres` resources) wherever it takes a `.tscn`, saving them through the addon so their comments and keys stay.
- Give hand-written `.tscn` and `.tres` files the uid the editor would, changing only their header line.
- Read a scene file's node tree (or an imported `.glb`, `.gltf`, `.fbx`, `.blend` or `.dae` model's, importing it first when needed), a node's properties and its signal connections.
- For C# projects, build the game's assembly and run Godot's import first when either is stale.

The full guide to every tool, with the edges that bite, is [docs/TOOLS.md](docs/TOOLS.md).

## Requirements

- Windows 10 or 11 (the server is built for win-x64).
- [Godot 4.7.2 or 4.8](https://godotengine.org/download), the console executable (`..._console.exe`); the .NET edition if your game uses C#, whose major and minor version must match the project's `Godot.NET.Sdk` for an import or `run_editor` (either is refused otherwise).
- The [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0); the installer offers to install it through winget when it is missing.
- Optional: [ffmpeg](https://ffmpeg.org) 7.0 or later on `PATH` (`winget install Gyan.FFmpeg`), to cut recordings into clips (an older one cannot read the `dropIdle` filter scripts, so those clips fall back to `.avi` copies with the idle frames kept); real-time recordings need it.

  They also need the capture helper (`capture/godot-mcp-capture.exe`), which ships in the package beside the server, and Windows 10 2004 or later; the game's sound in a real-time clip needs Windows build 20348 or later (Windows 11), else the clip has video only.
- An MCP client; the steps below use [Claude Code](https://claude.com/claude-code).

## Install it: tell your agent

Paste this into Claude Code, in the folder of the Godot game you want it to drive, with the Godot path filled in:

```text
Install the godot-mcp server for this project:
1. Run this in PowerShell (it downloads the latest release into a version folder under %LOCALAPPDATA%\godot-mcp, behind a launcher exe that stays at the same path, installs the .NET 10 runtime through winget if it is missing, copies the godot-mcp and godot-agent-sweep skills into ~/.claude/skills, and brings the server's tools to every agent marked for them):
   & ([scriptblock]::Create((irm https://github.com/leftos/godot-mcp/releases/latest/download/install.ps1))) -InstallDotNet
   It must end with "install: server at ... (version ...)" and print a `claude mcp add` line.
2. Run that `claude mcp add` line from this project's folder, with GODOT_PATH set to <path to your Godot console exe, such as Godot_v4.8-stable_win64_console.exe (4.7.2 or 4.8; the .NET build's name holds _mono)>.
3. Tell me to restart Claude Code, then check that the `mcp__godot__*` tools are listed and load the godot-mcp skill before the first call.
```

After the restart, ask for anything in the list above ("run the game and click Start", "why does the inventory close when I drag an item?"). The agent loads the `godot-mcp` skill, which teaches it the drive loop.

To update, run the same install line again. The install adds the new version beside the old and stops no running server itself: a server registered through the MCP front restarts on the new version between requests once none of its sessions is live, with no `/mcp`, and a server registered directly keeps its version until you run `/mcp` in its session; the install lists each session still on an older version.

Two godot-mcp versions cannot drive one project folder at once, so the session that finds the other version on a folder refuses and names the `/mcp` to run in the session on the older one. `-Version X.Y.Z` installs a given release instead of the latest; `-ZipPath <file>` installs a downloaded zip offline. Every release, with what changed, is on the [releases page](https://github.com/leftos/godot-mcp/releases).

### From source

To build it yourself, you need the [.NET 10 SDK](https://dotnet.microsoft.com/download), PowerShell 7 (`pwsh`), and Visual Studio Build Tools 2022 with the C++ workload (for the C# helper's native shim).

Clone the repository and run `pwsh run.ps1 install` in it: it builds the server into the same `%LOCALAPPDATA%\godot-mcp`, as a new version folder behind the launcher, and links the skill folders to that version's copy, so `git pull` and `pwsh run.ps1 install` update both. Then register it as in step 2.

## Configuration

- `GODOT_PATH`: the Godot executable the server launches. A project last saved by a newer Godot, or whose `godot-mcp.json` names another version (`"godot": "4.8"`), is refused, not started. When it is not set, the server takes a `Godot*console*.exe` from the first `PATH` folder that has one; with neither, it refuses and says how to set it. `run_project`'s result names the Godot it used.
- `FFMPEG_PATH`: ffmpeg for recordings, when it is not on `PATH`.
- A `godot-mcp.json` beside `project.godot` sets the project's launch defaults (scene, arguments, window size, quiet, project settings for one run) and named presets; see [docs/TOOLS.md](docs/TOOLS.md#project-profiles-godot-mcpjson).

## Working on godot-mcp itself

Start at [docs/README.md](docs/README.md) (the map and the glossary) and [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) (toolchain, commands, tests). Agents working in this repository follow [CLAUDE.md](CLAUDE.md).

## License

See [LICENSE](LICENSE).
