# Using the godot-mcp tools

For an agent driving a Godot project through this server: which tool fits a job, what each one does, and the edges that bite. Words such as session, quiet run, prep, baseline and headless run are defined in the [glossary](./README.md#glossary). Each tool's wire-level result shape and bridge command are in the tool table of [ARCHITECTURE.md](./ARCHITECTURE.md#tools); the tool's own schema in your client has every argument.

## Which tool for which job

| Job | Reach for | Instead of |
|---|---|---|
| Start the game and drive it | `run_project`, then the runtime tools | `attach_project`, which is for a game started some other way |
| Start a server or backend the game needs beside it | `run_process`, for a process the project declares in `godot-mcp.json` | a background shell job, or launching it by hand |
| Drive a game you (or the editor) started | `attach_project` | `run_project` |
| Open the Godot editor and drive it (dock clicks, dialogs, the editor's own output) | `run_editor`, then the runtime tools | `run_project`, which plays the game and never shows the editor |
| Open, save, close, play or stop a scene in the editor, or select a file in its FileSystem dock | `editor {action}` on an editor session | clicking the editor's menus and docks with `click` |
| Know which scenes the editor has open, which are unsaved and whether it plays one | `get_editor_state` | a screenshot of the editor, or `run_script` reading `EditorInterface` |
| Look at a game a launcher or a player already has running | `arm_project` before it starts, then `attach_project` at any time | a delayed launcher timed against `attach_project` |
| See one scene without playing | `preview_scene` | `run_project` with `scene` plus `take_screenshot` plus `stop_project` |
| Play a project's scratch scenes step by step and get a verdict each | `run_scratches` | a `Run-Scratches.ps1` script parsing a `--scratch-auto` log |
| Run scratch scenes for many minutes without holding a call open | `run_scratches` with `options.background`, then `scratch_status {waitSeconds}` in a loop (or a `Monitor` on its log) to wait, `scratch_status` to read or stop it | a foreground `run_scratches` call that outlives the client's tool timeout |
| Pick a thing to click | `get_ui_elements` (Controls, with viewport rects) | guessing coordinates from a screenshot |
| Click, drag, type | `click`, `drag`, `type_text`, `key` | `simulate_input`, which is for event sequences the gestures cannot make |
| Pick an option from a dropdown or a menu (`OptionButton`, `MenuButton`, `PopupMenu`) | `click` with `{element: <the button>, item: {text}}`, which opens the popup first | setting `selected` and emitting `item_selected` by hand; clicking the button, then coordinates read off a screenshot |
| Hover a Control, see its tooltip | `hover` (waits for the tooltip, returns its text and rect; a tooltip the game draws itself is read from a node in the `mcp_tooltip` group) | a `mouse_button` release as a hover, a `wait_for` as a sleep |
| Scroll a list or container, wheel-zoom | `scroll` (wheel notches or a trackpad pan) | a `run_script` that parses wheel events |
| Drive with a pad | `gamepad_button`, `gamepad_stick`, `gamepad_axis` | `simulate_input` joypad events |
| Land a check on an exact frame | `frame_control` (`pause`, `step`), then `wait_for` with `timeoutMs: 0` | `wait_for` with a timeout on a running game |
| Freeze the game on the frame a condition becomes true | `frame_control step {count: 1000, options: {until: <wait_for condition>}}` | a `wait_for` then a `pause`, which lands frames late |
| Watch a value change over frames | `watch {action: "run"}` with a property or expression track | a loop of `inspect_node` calls |
| See what several values did while you drive (a dialog leaving, the focus moving, a counter stepping) | `watch` `start`, then any tools, then `stop` | a sampling `run_script`, which keeps every other call from reaching the game while it runs |
| Find the frame that hitched, and what the game was doing then | `watch` with `tracks.monitors: ["frame_ms"]` (or `"frame_work_ms"` for a frame's own work) beside the signals or values of the moment | a `run_script` timing `process_frame` gaps by hand; Godot's `time/process`, which holds the last second's longest frame |
| Check that a sound played (which player, which stream, when it started and ended) | `watch` with `tracks.audio.players` (`start`, then the click or step, then `stop`), or `run` with a one-frame window for what plays now; `tracks.audio.buses` for whether it reached a bus | a `run_script` reading `playing` after the call, which misses any sound shorter than the gap between calls |
| Frames at set moments of an animation or a timed sequence | `capture_frames` | a `take_screenshot` per moment, whose timing drifts |
| Read small text or a detail in a screenshot already taken | `crop_screenshot` with a `rect` and a `scale` | taking another capture, or guessing from the 480 px preview |
| Press an InputMap action | `simulate_action` | `key` on a key bound to it |
| Find the input a game cannot survive | `stress_input` | a hand-written loop of random `simulate_input` calls |
| Wait for something to happen | `wait_for` | polling `inspect_node`, `run_script` or `get_debug_output` |
| Read or change a live node | `inspect_node`, `set_property`, `call_method` | `run_script`, which is for anything those three cannot say |
| Read a game's own state (turn, hit points, the cell a player stands on) | `get_game_state`, when the game marks nodes | a screenshot, or a sampling `run_script` |
| See everything an action changed in a subtree | `snapshot_subtree`, act, `diff_snapshots` | `inspect_node` on each node before and after |
| Learn a class's members | `describe_class` | guessing names, then reading `call_method` errors |
| Learn a C# object's or type's members, private ones and overloads included | `cs_members` | `describe_class`, which shows only what Godot's call can reach |
| Read or change a C# member Godot's `get`/`set` cannot reach (a private record field, a `List<T>`, a static) | `cs_get`, `cs_set` | `inspect_node`/`set_property`, which read such a member as null (a private field of a Godot type, such as a `float`, they do reach by name) |
| Run several C# steps in the game at once: build a record and pass it, loop, await | `run_csharp` | a chain of `cs_call`s, or `run_script`, which cannot name C# types |
| Find and call a game's own cheats and debug commands | `list_game_tools`, then `call_game_tool` | reading the game's source for its cheat methods, then `cs_call` with positional arguments |
| Call a C# method Godot's call cannot reach (overloads, generics, records, statics, an async `Task`) or construct a C# object | `cs_call` | `call_method`, which marshals only Variant types |
| Find a live node | `get_scene_tree` | `get_scene_file_tree`, which reads a scene file |
| Know what went wrong | the `errors` in each result, then `get_errors`, then `get_debug_output` | reading stdout first |
| Replay a known sequence with checks | `batch_drive` | one tool call a step |
| Turn what a person (or a drive) did into a replayable sequence | `capture_input` start, play, stop, then `simulate_input` with its `events` | writing the events by hand from a description |
| Catch a visual regression | `save_screenshot_baseline` once, `compare_screenshot` or a `screenshot` assertion after | comparing screenshots by eye |
| Keep a video of a bug | `run_project` with `options.record`, `record_mark`, `stop_project` | an OS screen recorder |
| Record the window as a player sees it, on the wall clock | `record_mark` start and stop on a not-quiet session launched without `options.record` | `options.record`, whose clock is fixed, or an OS screen recorder |
| Check scripts, scenes and shaders load | `validate` | launching the game to see if it errors |
| Edit a scene file | the headless scene tools, several edits at once through `batch_scene_operations` | writing `.tscn` text by hand |
| Set a project's launch defaults | a `godot-mcp.json` beside `project.godot` | repeating `engineArgs` on every `run_project` |

## Rules every tool shares

- **Arguments are checked by name.** An argument or options key a tool does not take is refused (`run_project has no argument 'optoins'; it takes: …`, `options has no 'prepar'; it takes: …`), as is a value of the wrong kind (`options.prepare takes a string, not true.`, followed by that option's description) and a missing required one (`run_project needs the argument 'projectPath'.`).

  Free-form values (`add_node`'s `options.properties`, `set_node_properties`' `value`) take any keys. `batch_drive` and `batch_scene_operations` steps are checked the same way, behind their step prefix.
- **Session.** Every runtime tool, and `restart_project`, `stop_project`, `detach_project` and `get_debug_output`, takes a last `session` argument; `run_process` takes it as `options.session`. Pass the session `run_project`, `run_editor`, `attach_project` or `run_process` returned on every call from the start: another agent's game can start on the same server at any time, and there is no default session.

  It may be left out while only one session exists; with several live ones and no name the call is refused and lists the live ones, with a count of the stopped. A name no session has is refused the same way.

  A new session is named after its project folder, fitted to the name rule (1 to 64 letters, digits, `.`, `_`, `-`; any other character becomes `_`, so `My Game` becomes `My_Game`). When a live session on another folder already holds that name (two worktrees of one repo), the new one takes `<name>-2`, `-3`, …, cut to fit 64 characters; read it from the result's `session`.

  A process session (`run_process`) is a third kind beside a run and an attach: it has no bridge, joins no folder bookkeeping and writes no `override.cfg`, so the folder's quiet and shut-out rules do not bind it. Only `wait_for` with an output condition, `get_debug_output`, `restart_project`, `stop_project` and `list_sessions` reach it; every other runtime tool refuses it.

  An editor session (`run_editor`) is a fourth kind: the Godot editor with the bridge inside it. It writes no `override.cfg` either, so the folder's quiet and shut-out rules do not bind it, and the runtime tools act on the editor's own windows (see `run_editor`).

  Two sessions on one folder need distinct names: pass `options.session` to `run_project`, `run_editor` or `attach_project`. The headless tools and `preview_scene` take `projectPath` instead and no session.
- **A reply holds at most 16 MB.** A command whose reply is larger fails and the game runs on: `the reply is N bytes, over the 16777216 one bridge frame holds, so it was not sent and the game runs on; ask for less: a smaller subtree or range, fewer nodes, or named properties`.
- **A lost bridge.** When a launched game's bridge connection has ended while its process still runs, a call says so in place of `No Godot session is running`: `stop_project` ends the game, then `run_project` starts it again.
- **Calls sent in one turn run at once.** A client may send a turn's tool calls together, and the server runs each as it arrives: only input tools wait for one another (one input call at a time per session). Calls whose order matters, such as a game method that must finish before the next call starts it again, go in separate turns or as the steps of one `batch_drive`, which runs them in order.

  **The call lane.** A session runs one request that runs game code through a call at a time. A second one while the first runs is refused at once, never queued: `session '<name>' is running <what> for <n.n> s; send this call after it returns, or chain both as steps of one batch_drive.`

  `<what>` names the holder, such as `call_method /root/A.f(0, 1)`, `run_script`, `cs_call <member>`, `call_game_tool <name>`, `run_csharp`, `wait_for with call /root/Main.PlayStep(0)`, `capture_frames with start.then.call …` or `watch with call …`; a description past 120 characters is cut to 119 plus `…`.

  `call_method`, `run_script`, `cs_call`, `call_game_tool` and `run_csharp` hold the lane for the request's whole life, and so do `wait_for` (`batch_drive`'s wait-backed assertions too), `capture_frames` and `watch` when they carry `call`, `then.call`, `start.call` or `start.then.call`. Not gated: `cs_get`, `cs_set`, `set_property`, the input tools, plain waits and reads, output waits, `batch_drive` itself (each step takes the lane through its tool) and `run_scratches`' own walk.

  It refuses rather than queues because the MCP SDK starts each request on the thread pool in no set order: the race decides which of two same-turn calls wins, so the refused one may be the one sent first. A fire-and-forget method, such as a `PlayStep` through `call_method` whose step's task outlives the call, is not covered: the request ends before its step does.
- **Errors ride along.** A runtime tool's result carries `errors` (file, line, stack) for every error the game raised while the call ran, and the call still succeeds, except `run_script` and `call_method` as their sections say. The key is present only when the game raised an error during the call: its absence means none. Read `errors` in every result before the next step.
- **Viewport coordinates.** Every `x`, `y` an input tool takes is in root-viewport coordinates, as `get_ui_elements` reports rects; the bridge maps them to the window whether it is stretched or letterboxed.

  A screenshot is the render target, not the window: under stretch aspect `keep` it is the window less its letterbox bars, floored (a 1366x768 window at a 1920x1080 base captures 1365x768), and its pixels differ from the viewport's when the project stretches (a 640x360 viewport in a 1000x900 letterboxed window captures 1000x562), so a point read off a screenshot is not a viewport point.

  Every capture result (`take_screenshot`, `save_screenshot`, `wait_for`'s `options.screenshot`, a `frame_control` step's shot, `capture_frames`, `preview_scene`, a `run_scratches` step shot in its `details` entry) carries `window`, the root Window's `size` when the frame was grabbed, and `viewport`, the root's visible rect then, each `{width, height}`, beside its own `width` and `height`.

  A `warning` names a capture whose size differs from the window's, except a cropped one or one taken at `scale` above 1, which differ by design.

  A `crop` is in viewport coordinates, so a rect `get_ui_elements` or `hover` reports crops as it is, at the capture's scale. Aim at `{element}` where a Control or a world node exists.
- **Paging.** Long lists come back one page at a time with `total`, `offset` and, while more remain, `next`: pass `next` as the next call's `offset`. A value longer than its budget comes back as `{valuePreview, valueLength}`.
- **Quiet by default.** `run_project` starts the game quiet: unfocused, off-screen, click-through, silent (unless `options.audible`), with no real input reaching it, with vsync off, and capped at 60 fps unless the project sets its own `application/run/max_fps` (a recording run keeps its fixed 60).

  The window of a game the server starts (`run_project`, `restart_project`, `preview_scene`, a `run_scratches` scene), quiet or not, opens windowed even when the project sets full screen; a test harness's unfocused launch still opens minimized. A quiet attach's or arm's games open windowed too.

  None of these games reads the settings file the project's `application/config/project_settings_override` names; [`projectSettings`](#run_project) can name one again. A game the user starts for a not-quiet attach or arm opens as they left it. While a session or arm of this server already holds the folder, its `override.cfg` stands, so a run beside a not-quiet arm or attach starts by that file, and the reverse.

  The engine's own pointer is not the drive's on a quiet windowed run (Windows; a quiet `run_project`, or a `run_scratches` scene with `options.windowed`): `get_viewport().get_mouse_position()`, `CanvasItem.get_global_mouse_position()` and `DisplayServer.mouse_get_position()` return leftover stack memory there, stable within a launch, different between launches, never following `click`, `hover` or `drag`, and `warp_mouse` does nothing.

  A visible run reads the real cursor and a headless run reads `Input`'s pointer, which every injected mouse event sets. Game code that must work under every run kind reads the input event's position; clicks and hovers still land, since the GUI picks at the event's own position.

  Pass `options.quiet: false` only when the user wants to watch or play along, with `options.mute: true` when they want to watch without sound. Pass `options.audible: true` for a quiet run that is heard: it stays unfocused and off-screen on the hidden desktop and keeps the project's audio driver instead of Dummy (`options.mute: true` still silences it).

  A clip of a quiet run with its sound is `options.record`; `record_mark`'s real-time recording needs `options.quiet: false`. Sessions on one folder must agree on quiet, on `shutOutRealGamepads` and on `projectSettings`, across godot-mcp servers too; a new session that differs is refused, naming the other server's pid when it is another server's, and so is one whose install injects another bridge.

  `run_scratches` sessions are exempt, being headless or hidden off-screen (`options.windowed`): they always run quiet with real pads live and unmuted, neither bind nor are bound by the agreement within their own server, and a scratch session alone never refuses that server's run, attach, restart or arm. Another server's sessions on the folder still bind and are bound through `override.cfg`'s values, scratch ones included.
- **Headless tools and live sessions.** Every headless tool (`validate`, `get_scene_file_tree` and the scene tools) runs beside a live session on the project folder, of this server or another: the game keeps running and keeps its `override.cfg`, and the headless run's bridge stays off. A running game reads a scene only when it loads it, so see a headless edit with `restart_project` or `preview_scene`. `preview_scene` is not headless and runs beside a live session too.
- **Paths.** Headless and preview paths are `res://` paths or paths relative to the project folder, inside it, and must match the case of the file on disk; a case variant is refused with the right spelling. A node path in a scene file is relative to the scene's root (`.` for the root, `Boss/Sprite`), never `/root/...`.

  A live node (runtime tools) is an absolute path (`/root/Main/Button`), a path under the root (`Main/Button`) or a bare name found breadth first, or a unique name: `%Rows` alone is looked up in every scene under `/root` (several scenes holding it is refused, naming their owners), `%Rows/Label` reads on from it, and `Glossary/%Rows` after its owner's path; the same rule in the GDScript tools, the `cs_*` tools' `{node}` and `run_csharp`'s `Node(path)`.

  A path that names no node is refused with the base it was read from, the deepest node on it that exists, the name that node lacks and up to 10 of its children (`(+n)` for the rest): `No node 'Main/Missing' in the running game: a path is read from /root, and /root/Main has no child 'Missing' (children: HUD, Board); …`; a bare name says none was found anywhere under `/root`.

  A headless node path that names no node in the scene file is refused the same way, from the scene's root: `res://hud.tscn has no node Plate/Column/Scroll: Plate has no child 'Column' (children: Rows, Title).`, or `its root has no child '<name>'` when the root lacks the first name; this covers every scene tool that takes a node path. A `%Name` segment the scene lacks is refused as `res://hud.tscn has no node %Rows: the scene has no node with the unique name '%Rows'.`, or `... Plate/%Gone: Plate's scene has no node with the unique name '%Gone'.` below the root. `get_scene_file_tree`'s `root`, a plain path (it does not take unique names), gets the has-no-child text, then `; get_scene_file_tree without root lists its nodes.`

  Every tool that names a node refuses this way, the input tools' `{element}`, `wait_for`'s signal wait, `watch`'s tracks and a `{"$node": path}` argument to the C# tools included; the closing hint points to `get_ui_elements` for an input target and to `get_scene_tree` elsewhere.
- **C# projects.**

  A launch, a restart and every headless tool run the prep first: a stale C# assembly is built and missing or outdated imports are run. An import is due for an importable source with no `.import` file on disk, named in `prep.note` as `imported because res://<path> had no .import file`, plus ` (and <n> more)` and a full stop.

  Only extensions Godot's importers recognise count (`.mp3` but not `.mp1` or `.mp2`), a file with the Windows hidden attribute or under a hidden folder is not scanned, and `.blend` counts only while project.godot does not set `[filesystem] import/blender/enabled` to a value Godot reads as false (`false`, `0`, `null` or `""`; a quoted `"false"` is true).

  Sources come from git, so a gitignored source without a sidecar makes no import due, and the sidecar is looked for on disk, so a gitignored one counts. A `.blend` the import still left without a sidecar, as with no Blender path set, is recorded in `.godot/godot-mcp/import-fingerprints.json` by path and md5 and imports again only when its bytes change.

  Any other source left without a sidecar is not recorded and stays due on the next prep, with the note `res://<path> still has no .import file after the import (and <n> more); see <import log path>.`.

  When the import's output holds Godot's `Blender path is invalid or not set`, the note adds `Godot dropped the import because Blender's path is not set: set [filesystem] import/blender/enabled=false in project.godot, or set Blender's path in the editor settings and then open the project in the editor once, or delete <project>/.godot/godot-mcp/import-fingerprints.json so the next run imports it.`

  Its `.blend` sources then leave the `imported because` note, and an import whose only errors are that line runs once, not twice.

  An import is also due for an asset whose source bytes changed since its import (read from Godot's `.godot/imported/*.md5` only when the source is newer), or whose `.import` settings changed since the server last saw them (recorded in `.godot/godot-mcp/import-fingerprints.json`; a settings change made before the server first prepped the folder needs the editor opened once).

  The result's `prep` says what was done, and `buildLog` / `importLog` name the full log of a build or import that ran (the next one overwrites it). A headless tool's result carries `prep` only when the prep ran a step (a build built, failed or stopped, or an import done); a call whose prep found nothing to do has none, and `validate` always carries it. When the project's `prepWrapper` is a gate, `buildGate` / `importGate` hold its closing verdict line (see the prepWrapper section).

  When an import ran, `prep` also lists `filesWritten` and `filesRemoved`: the `.uid` and `.import` files that were created or changed (new, or a different size or last-write time) and deleted, as sorted `res://` paths, in the folders Godot's scan visits, git-ignored ones included. Both are left out when empty or when no import ran.

  They are what changed in the tree while the import ran, so a write by another process in that time (an editor open on the project) can appear in them. A failed or stopped import's refusal ends with `Before it stopped, the import wrote <paths>; removed <paths>.` when it changed any. Every result that carries `prep` shows them.

  An import that is due while another session's game runs on the folder is refused, not run under the live game: stop those sessions, or pass `options.prepare: "never"` to go on without it. The refusal reads `the project at <dir> needs a Godot import (res://<path> has no .import file), but session(s) <names> are running on it; …`, the bracket only when a missing sidecar is a reason.

  An import that is due is also refused, before any session is asked to stop, when the server's Godot would rewrite the project's `.csproj`: see [the .csproj version check](#the-csproj-version-check).

  A headless write is refused while an editor session is open on the folder, since the editor's own copy of a scene and the file would race: `create_scene`, `save_scene`, `delete_nodes`, `attach_script`, `duplicate_node`, `move_node`, `add_node`, `set_node_properties`, `connect_signal`, `disconnect_signal`, `export_mesh_library`, `batch_scene_operations`, `load_sprite` and `stamp_uids`.

  The refusal names the session: `the editor session '<name>' is open on <dir>, so headless writes there are refused: they would race the editor's own copy of the scene. Make the change in the editor and save it with editor {action: save}, or stop the editor session with stop_project first; reads stay allowed.`

  With several editor sessions it names them all (`the editor sessions 'a', 'b' are open on <dir>, …`) and says to stop the editor sessions.

  Reads (`validate`, `get_scene_file_tree`, `get_node_properties`, `get_node_signals`, `describe_class`) run beside the editor.

  The refusal is checked under the folder's prep lock before the prep runs, counts an editor that is still starting, and stays after a save while the editor session is open: "save it" means make the change in the editor instead. It sees this server's sessions only: an editor another server holds, one opened on the folder through a junction or other alias, and one opened outside the server are not seen.

  An import is also due when a built assembly declares a `[GlobalClass]` class deriving directly from `ResourceFormatLoader` or `ResourceFormatSaver`, named after its file, that the class cache lacks (an import before the first C# build leaves the cache empty, and a build does not refresh it). A class deriving through an intermediate base is not seen, and a plain `[GlobalClass]` makes no import due.

  One that registers a new `[GlobalClass]` loader or saver runs twice, since only a later pass's scan uses the new loaders, and says so in `prep`: `The import ran twice, because its first pass registered the project's [GlobalClass] loaders or savers, which only a later pass's scan uses: <a> ms, then <b> ms; …`. A `.xres` never counts as needing an import.

  Through a gate `prepWrapper`, an import pass the gate failed only for its log's failure markers (`gate: command exited 0 but its log reports a failure`, then status 1) is judged by Godot's own exit 0. A cold first pass then runs its second pass, as it does unwrapped; any other non-zero exit, or a gate kill, still refuses.

  A failed build refuses a launch with its compiler errors, naming the configuration built (`The Debug C# build of …`).

  The headless write tools will not save a scene that uses C# scripts while the build fails (nor `attach_script` a `.cs`, nor `connect_signal` to a C# method), and the refusal quotes up to 20 compiler errors, then `(and N more)`.

  Its "Godot logged:" section leaves out the lines the missing assembly causes, counting them as `(and N lines a missing C# assembly causes, left out: the build failed)`. The `Failed to add a custom resource loader/saver, script '…cs' does not inherit …` lines of an addon's loader are among them.

  While the build fails, every headless scene tool's result carries `csharp: {build: "failed", errors, errorsOmitted?, symptomsDropped?}`, and `errors` leaves out the lines a missing project assembly causes (a C# autoload that "does not inherit from 'Node'", a C# script whose class could not be found): `csharp` is their cause, and `symptomsDropped` counts them when there were any. A GDScript autoload's failure still reports. `options.prepare: "never"` skips the prep on the tools that take it. On `run_project`, `run_editor`, `restart_project`, `run_scratches`, `preview_scene` and the headless tools that take `options.prepare` (`validate`, `get_scene_file_tree`, `get_node_properties`, `get_node_signals`), for a project with exactly one csproj, `prep.note` then says when the C# build was skipped and the assembly the run loads, `.godot/mono/temp/bin/Debug/<Name>.dll`, is older than the newest build input (`... is older than <input> (<UTC time>); a game run loads only this Debug build, never a Release one.`) or is missing (`... there is no assembly at <path>, so the project's C# scripts will not load.`); paths are project-relative, times UTC to the second. The note is left out when the assembly is within 2 seconds of the newest input, when the project has no csproj or several, or when the check itself fails (a warning goes to stderr and the launch goes on). A headless result that omits `prep` when the prep did nothing carries it when it holds only this note; `stamp_uids`, which runs no prep, never carries one.
- **Scene edits keep the file's own text.** The in-place scene tools (`add_node`, `delete_nodes`, `duplicate_node`, `move_node`, `attach_script`, `load_sprite`, `set_node_properties`, `connect_signal`, `disconnect_signal`, `batch_scene_operations`) rewrite only the sections they add, change or delete; every other line of the `.tscn` stays as it was, so the diff shows the edit.

  A `.xscn` is the exception: it is always saved whole by its addon (see "A `.xscn` goes through its addon" below), with no layout warning.

  A reparent keeps the original property lines of the moved node and of every node under it, in their order, rather than Godot's pack form of them: only the tag line's `parent=`, a rewritten `NodePath` line and a line whose value the move changed (a `keepGlobalTransform` position) differ, and a Control moved into or out of a Container is judged at its new place, so the save stays spliced.

  An edited node's header keeps its `unique_id` as it was (none in a scene that has none); only an added node gets one. The tool description says what a node that cannot be kept costs: "a node whose lines cannot be left out without changing how it loads is saved in Godot's pack form, and the warning names it".

  An in-place `save_scene` writes the full form: use it to bring a file to the running Godot's full form on purpose; a `save_scene` save-as splices against the source like an edit.

  4.8: the full form writes an `Object(...)` value one property a line, where 4.7.2 writes it on one (4.8 `core/variant/variant_parser.cpp` L2084-2109).

  No save adds a property line the source did not store for a node when the node loads the same without it (Godot's own pack writes `layout_mode = 0` on a Control subclass in position mode).

  When leaving such a line out would change the loaded scene, the save keeps Godot's pack form of that node alone, and the result's `warning` names it: `<scene>: kept Godot's pack form for <paths>, since leaving out lines the source did not store would change how they load: <path>.<prop> would load as <v>, not <v>; …`.

  Every other node keeps its source text; only a trimmed scene that cannot be loaded at all keeps the pack form throughout, and the warning then names every path.

  On a `TabContainer`, a page's tab title, icon and disabled state follow the page after an insert, move or delete among the pages, because Godot's tab bar moves them with it and the save checks every line it leaves out by loading it.

  `current_tab` follows the current page after an insert or move among the pages, and a stored `current_tab` (say 2) stays in the saved text, so the game opens on that page; a stored value out of range saves as `current_tab = 0`. The later pages' `metadata/_tab_index` lines are renumbered, as Godot does on every move; that is correct.

  A new child is a page, and is saved without `visible = false`, only when it is a Control that is not `top_level`. `duplicate_node` of a page keeps its tab title, icon, disabled and hidden state and keeps the current page current.

  The other way round, an edit or a save-as keeps a line the source stored that Godot's pack leaves out as a default (a `Label`'s `size_flags_vertical = 4`, an instance's anchors equal to its scene's) while the node still reads that value; an in-place `save_scene` drops it.

  A node that would load differently with such a line keeps none of them, and the `warning` says so: `<scene>: left out lines the source stored for <paths> that Godot's pack drops, since keeping them would change how they load: <reasons>`. A node that keeps Godot's pack form gets no restored lines.
- **A script with no `.uid` gets one.** When a scene tool writes a reference to a `.gd`, `.cs`, `.gdshader` or `.gdshaderinc` file that has no `.uid` beside it, it writes the one the editor's scan would (the same id), and the result's `uidFilesWritten` lists the `.uid` files: commit them with the scene. `uidFilesWritten` is only what the tool's own save wrote; a prep import can write `.uid` files too, and `prep.filesWritten` lists those.

  Each uid a scene tool creates (a `.uid` file's, a new scene's own) is also added to `.godot/uid_cache.bin` when the project has one, so a Godot run started outside the server knows it; if an editor open on the project drops it again, the next `run_project` imports.
- **A hand-written scene or resource has no uid.** `stamp_uids` gives it the one the editor would: in the header of a `.tscn` or `.tres`, in the `.uid` file beside a `.xscn` or `.xres`.
- **A `.xscn` goes through its addon.**

  In a project with the godot-xaml addon, the headless tools take a `.xscn` wherever they take a `.tscn` (`get_scene_file_tree`, `get_node_properties`, `get_node_signals`, `validate`, `create_scene`, `add_node`, `delete_nodes`, `duplicate_node`, `move_node`, `set_node_properties`, `attach_script`, `connect_signal`, `disconnect_signal`, `batch_scene_operations`, `save_scene`, `load_sprite`), and `.xres` where they take a `.tres` (`validate`, and `load_sprite`'s texture).

  Everything goes through Godot's `ResourceLoader` and `ResourceSaver` with the project's addon; godot-mcp never reads `.xscn` text, so it follows whatever format version the project's addon reads. The format itself (godot-xaml's [format reference](https://github.com/leftos/godot-xaml/blob/v0.1.0/docs/format/README.md) and its diagnostics) is the `godot-xaml` skill's to explain.

  A `.xscn` is always saved whole through its addon's saver, which keeps its comments and keys: no text splice, no layout warning, in either direction. `save_scene` between `.xscn` files keeps the source's comments and keys (the source is copied to the target first; a failed save restores or removes the target), and an unreadable source or existing target answers that read error and leaves the target alone.

  With godot-xaml 0.6.0 or later a save adds no `x:Uids` table and no `x:UniqueId` to a file that had none (an older addon adds both to every node). The first save of a file laid out by hand still puts it in the addon's own layout and adds the root's `x:Godot` line. Run `godot-xaml format` on such files once and commit that, and each later edit's diff is the edit alone.

  A save from `.xscn` to `.tscn` writes Godot's plain form, with no comments carried. A `.xscn` holds no uid inside: it is in a `.uid` file beside it, and `uidFilesWritten` lists one a save created.

  A scene or resource of a format no loader reads fails to load with `no loader reads .xscn files in this project: build the C# project first, then run godot --headless --path <project> --import once so Godot registers the addon's loader classes. A project without the addon cannot read this format.`, on `get_scene_file_tree`, every edit tool, `validate` and a failed save.
- **A scene that loaded with errors is not saved.** `save_scene`, every scene edit tool and `batch_scene_operations`, for any scene format, refuse with `<scene> loaded with errors, so it was not saved: saving it now would drop whatever failed to load, such as an instance whose file was not found. Fix what engineErrors names first.`

  That happens when the text loader reports a resource it could not fetch while the scene loads (a missing instance or a texture the prep's import could not produce, a ` - Parse Error: ` line from `scene/resources/resource_format_text.cpp`).

  A script the scene file itself references that does not load or cannot be instantiated, such as one with a parse error, refuses on every repeat too, with `<scene> was not saved: its script <script> does not load, so saving it now would drop the script and its values. Fix the script first.`

  The scene file is not written. A script's own `push_error`, runtime error or failed `load()` never refuses a save, and neither does a scene that instances a scene whose script has a parse error, since nothing in this file is lost.

  Engine warnings never trigger it, a failed C# build's refusal comes first with its own text, and the read tools are not affected.
- **A C# field named like an engine property does not reach the file.** Headless, a C# script runs as a real instance, so a field such as `private float scale` on a `Node2D` answers for `Node2D.scale`.

  Every headless save (the in-place tools, `create_scene`, `save_scene`) stores the engine's value instead, as the editor does, and the result's `warning` names each field (`MoteTrail.scale (a C# field) hides Node2D.scale; the file stores the engine's value`); `get_node_properties` and `set_node_properties` read and set the engine property.

  This holds for an instanced or inherited node too: its scene's override (`scale = Vector2(2, 2)` on an instance) is kept, read and duplicated, and a save adds no line the instanced scene already supplies. In the running game the field still hides it: renaming the field is the fix.
- **Timeouts are load-adjusted.** Every timeout and ceiling below, the ones you pass (`timeoutMs`, `waitSeconds`) included, counts load-adjusted time: wall time on an idle machine, slower while other work (a build, a test run, another game) loads it, so a busy machine stretches a wait instead of failing it. A `wait_for` on a game that may stall can also pass `options.maxWallMs`, a cap in wall time that ends the wait unmet however slowly the load-adjusted `timeoutMs` runs.

  Each one also ends at 5 x its value in wall time, and its error then adds `; that is 5 x its <n> s ceiling in wall time, the backstop (load-adjusted <a> s, machine free <f>% on average)`. A build, import, headless run or clip cut that neither logs a line nor uses CPU for 120 s is killed as stalled, and its error says `did not finish (<why>)`. The pings and the debugger check stay in wall time. `stop_project`'s kill wait is 5 s of load-adjusted time, with the same 5 x wall backstop.

## Start and stop a game

### `run_project`

- **Does:** launches the project with the bridge injected and returns once the bridge connects: `{session, projectPath, processId, quiet, version, recording?, prep, godot, window, log?, userDataDir?, warning?}`.

  `userDataDir` is the game's own user data folder, only when `options.userData` asks for a scratch one. `log` is the absolute path of `.godot/godot-mcp/run-<session>.log`, the game's whole output, left out when the file could not be opened; see `get_debug_output`. `window` `{width, height}` is the game window's size in pixels. `version` is the server's, `0.1.0+<sha>`, to quote in an issue.

  `godot` is the Godot executable it launched: `GODOT_PATH`, else a `Godot*console*.exe` found on `PATH`, the newest-named in the first folder that has one; with neither, the launch is refused with the `claude mcp add` line that sets `GODOT_PATH`.

  `restart_project`'s result carries `godot` and `log` too.
- **Use:** `projectPath` (the folder holding `project.godot`); `scene` for a scene other than the main one (passed as `--scene`, so a custom loader's extension such as `.xscn` runs); `userArgs` (after `--`, read with `OS.get_cmdline_user_args()`); `engineArgs` (before `--`, e.g. `["--resolution", "1280x720"]`).

  The last `--resolution`, after `godot-mcp.json`'s `resolution`, gives the window exactly that size, even one larger than the screen, 1 to 16384 pixels a side, and a window that still differs adds `warning`. The `warning` reads "--resolution asked for a WxH window and the game's window is wxh: the system did not give it the size asked for, so screenshots and input work in the window it has." A `--resolution` without a value, not `WIDTHxHEIGHT` or out of range is refused before launch.

  For a 2x capture of a project whose stretch mode is not `canvas_items`, launch at twice its size; a `canvas_items` one uses `take_screenshot`'s `scale`.

  `options {quiet, audible, shutOutRealGamepads, mute, session, prepare, preset, record, dropIdle, repickHover, env, userData, projectSettings}`: `mute: true` silences a watched run (`quiet: false`) by muting its Master bus for the whole session, again whenever the game unmutes it, and `restart_project` keeps it. `mute: false` on a quiet run is refused, since a quiet run is silent unless `audible` is true (the refusal points to `audible` and to `quiet: false`).
- **Prep:** an import that is due can be refused by [the .csproj version check](#the-csproj-version-check); `options.prepare: "never"` runs none.
- **Edges:** a live session name is refused when you pass it, or when the default name's live holder runs on the same folder; a default name held live by another folder becomes `<name>-2`, `-3`, …; a new name starts a second session alongside.

  `options.preset` names a preset from `godot-mcp.json` and fails when the file or preset is missing. By default the machine's real gamepads stay live and feed the same actions as the gamepad tools; `shutOutRealGamepads: true` keeps them out, at the cost of focus-out notifications to the game (a game that pauses on focus loss will).

  `record` changes game timing: see Recording. `dropIdle: true` (only with `record`; refused without it) makes each cut clip keep only the frames drawn while a tool call ran, a `wait_for` `gameMs` hold included, with their audio, and drop every frame drawn between calls, changed or not, so the time between tool calls leaves the clip. A game animation that runs only between calls leaves the clip too. Each call's range includes the frame its request was read in and the one it was answered in.

  A call still running when the game exits (a `wait_for` as the game quits on its own or hits the recording's frame cap) keeps its frames and audio to the end of the movie, from the last frame the server knows (the latest noted call's end or a mark's frame), so some idle time before that call can stay in the clip.

  While a clip is cut, the recordings folder briefly holds `<stem>-clip<n>.vf.txt` and `.af.txt`, the ffmpeg filter scripts, deleted after each encode.

  A script that cannot be written sends the clip to the copied `.avi` with the `error` note `The dropIdle filters for <clip> could not be written: <message>`, and one that cannot be deleted adds `The filter script <path> could not be deleted: <message>` to `warning`, leaving a clip that encoded fine unmarked by `error`. The copy a failed encode falls back to still holds the idle frames, and says so.

  `audible: true` (default false; `godot-mcp.json` takes it at the top level and in a preset, the call over the preset over the top level) keeps a quiet run's audio driver, so it plays sound while its window stays hidden; `restart_project` keeps it.

  It is refused on a run that is not quiet (which already plays sound), with `mute: true` and with `record` (Movie Maker mixes on the Dummy driver and writes the sound into the clip). `attach_project` and `arm_project` take none, and `preview_scene`, `run_editor` and `run_scratches` get none.

  `repickHover: false` (default true) stops the bridge re-picking the hover at the injected pointer every frame: see the hover section. It is a run option only, so `attach_project` and `arm_project` take none and a preset in `godot-mcp.json` cannot carry it.

  `env` (an object of variable names to string values) sets environment variables for the game's process, laid over the server's own environment; `godot-mcp.json`'s top-level `env` and the chosen preset's `env` are laid under it, per variable (the call over the preset over the top level). No variable can be removed, only set. `restart_project` keeps the run's env.

  An empty name, a name holding `=` or NUL, a `GODOT_MCP_*` name in any case (the bridge's own), two names differing only in case, a null value and a value holding NUL are refused before launch; names match case-insensitively, so the call's spelling wins; the refusal names the variable, and a value is never echoed in a result or a log. Only `run_project` takes env: scratch runs (`run_scratches`), `preview_scene`, `run_editor`, `attach_project` and `arm_project` take none.

  `userData` (`"real"`, the default; `"scratch"`; or `{"seed": "<folder in the project>"}`; `godot-mcp.json` takes it at the top level and in a preset, the call over the preset over the top level) gives the game a user data folder of its own, so a drive never reads or writes the developer's saves and settings.

  `"real"` is today's behaviour. `"scratch"` sets `APPDATA` (Windows; `XDG_DATA_HOME` on Linux and the BSDs) for the game's process, after the run's `env`, to `<system temp>/godot-mcp/userdata-<server pid>-<start ticks>-<session>-<8 hex of SHA-256 of the session name>/`, and Godot resolves `user://` under it.

  The result's `userDataDir` names the game's own folder in Godot's form (`/` separators on Windows, equal to `OS.get_user_data_dir()`), so a file the game wrote can be read before the stop; only `run_project`'s result carries it (`run_scratches` names none).

  The folder name follows the project's feature-tagged `config/name`, `config/use_custom_user_dir` and `config/custom_user_dir_name` as the game reads them (`custom_user_dir_name.editor` included, the run's `projectSettings` over project.godot). If the game still reports another folder (a tag only the game knows, such as a custom export feature), `userDataDir` is the game's and `warning` names the folder the seed was copied to.

  `{"seed": "<folder>"}` is scratch, seeded: the folder (inside the project and outside `.godot`, not the project folder itself) is copied into the game's user data folder as Godot names it (`Godot/app_userdata/<application/config/name, made safe>`, or the custom user dir with `application/config/use_custom_user_dir`) before the launch, hidden files included, links skipped.

  Refusals: `userData must be "real", "scratch" or {"seed": "<folder in the project>"}, not <value>.`, `userData.seed must be a folder inside the project and outside .godot, not <path>.`, `userData.seed names <path>, which is a link; name a real folder.`, `userData.seed names <path>, which is not a folder.`, `userData: "scratch" sets APPDATA for the game, and env sets it too; drop one.` (`XDG_DATA_HOME` on Linux; names match in any case).

  The refusals go on with `userData: "scratch" is not supported on macOS.`, `the scratch user data root <parent> is a link; remove it` and `Could not make the scratch user data folder <root>: <reason>`.

  A launch empties a folder already at that path first (unlinking a link, never following it). `restart_project` keeps the folder, so a save written before the restart is still there (a fresh, re-seeded one when the game had exited and its folder was deleted).

  A server killed before it could delete its folders leaves them; the next server's start deletes the ones whose named server (pid and start ticks) no longer runs, and leaves alone a folder whose name names no server and a root that is a link (a stderr line says which).

  Folders that earlier versions made under a project's `.godot/godot-mcp/` are not swept. It is deleted at `stop_project`, the session's retirement, a failed start, the server's exit and the game's own exit once the game process (not only Windows' console wrapper) is gone. `run_editor`, `attach_project`, `arm_project` and `preview_scene` take no `userData`; `run_scratches` takes it, with a folder per scene (see its section).

  Only `user://`, `OS.GetUserDataDir()` and `ProjectSettings.GlobalizePath("user://...")` follow the redirect: .NET's `Environment.GetFolderPath(SpecialFolder.ApplicationData)` is not redirected on Windows, since it asks the shell, not the environment.

  `projectSettings` (an object of `"section/key"` names to a string, a number, a boolean, or `{"raw": "<Godot value text>"}`, verbatim variant text such as `Vector2i(1280, 720)`) tries a `project.godot` setting for one run without editing `project.godot`.

  Godot has no command-line project-setting flag, so the values go into the bridge's marked `override.cfg`, after the bridge's own lines and under a `; godot-mcp project settings` line, one `[section]` per first name segment; Godot loads `override.cfg` after `project.godot`, so a value here replaces the project's.

  They leave with the file when the folder's last session stops. A string is quoted with Godot's escapes. `godot-mcp.json`'s top-level `projectSettings` and the chosen preset's are laid under the call's, per setting name (the call over the preset over the top level); `restart_project` keeps them, and a `preview_scene` beside such a run carries them.

  A name is refused when it is empty, holds no `/`, starts or ends with `/`, holds a character outside printable ASCII (U+0021 to U+007E, so a space, a tab or a non-ASCII letter), or holds any of `= [ ] ; " \`.

  The refusal reads `options.projectSettings "<name>" must be a "section/key" project setting name, e.g. "rendering/renderer/rendering_method".`

  A name the bridge's `override.cfg` sets is refused too.

  That refusal reads `options.projectSettings cannot set "<name>": godot-mcp's override.cfg sets it for the bridge (<the names>).` The names are `autoload/*`, `input_devices/joypads/ignore_joypad_on_unfocused_application`, `display/window/size/no_focus`, `display/window/size/initial_position_type`, `display/window/size/initial_position` and `display/window/size/mode`, each also followed by `.` and a feature tag (`display/window/size/no_focus.windows`).

  The bridge's lines also overwrite the project's own feature-tagged variants of those keys (a `window/size/no_focus.windows` or `joypads/ignore_joypad_on_unfocused_application.linux` in `project.godot`), and of `window/size/mode` and `config/project_settings_override`, so a project's per-platform setting cannot undo a quiet or unfocused run, the windowed start or the pad shut-out.

  `application/config/project_settings_override` is not refused: `{"application/config/project_settings_override": "user://window.cfg"}` has the game read the player's own settings file again (give each feature-tagged variant the project sets too).

  A string, or a raw value, holding a line break or another control character (beyond the LF, CR and TAB a string escapes) is refused, since the file takes one line per setting.

  Sessions on one folder must give the same `projectSettings`, like `quiet`: a new session that differs is refused with `Sessions on <folder> run with projectSettings=<summary>; start this one with the same value, or stop them first.`, and so is one beside another server's file with other settings, naming `projectSettings`.

  `arm_project` and `attach_project` take none, so an attach beside a run that has them is refused (`... attach_project takes no projectSettings, so stop them first.`), and so is a run with them on an armed folder (`<folder> is armed, and arm_project takes no projectSettings; disarm_project first to run with projectSettings=<summary>.`), and an arm beside such a run.

  A scratch session is exempt. Two caveats: when `project.godot` sets `application/config/disable_project_settings_override`, Godot reads no `override.cfg`, so neither the bridge nor these settings apply; and a bad raw value is a Godot parse error that stops Godot reading the rest of the file at that line, so only the settings after it are lost (the bridge's lines come first).
- **Shutdown:** once the server's exit has begun, `run_project`, `restart_project`, `preview_scene` and `run_scratches` are refused with "The godot-mcp server is shutting down; no game can start now.", before any build or import runs.

#### The Godot version a project asks for

`GODOT_PATH` names one Godot for every project the server drives, so each launch is checked against the project first:

- **`"godot": "4.8"` in `godot-mcp.json`** asks for that major.minor exactly. Any other Godot is refused.
- **Without the key,** the version in `project.godot`'s `config/features`, which an editor writes at every save, is the oldest Godot let through. An older one is refused, a newer one is not.

Patch versions are not compared. A project that states neither is not checked, and a Godot whose version cannot be read is let through with a warning on the server's stderr.

`run_project`, `restart_project` (the old game keeps running), `run_editor`, `preview_scene` (before its C# build), every headless tool, `validate`'s included, and `run_scratches` (once, before any scene) are checked, whatever `prepare` says. `attach_project`, `arm_project` and `run_process` are not: you start that program yourself, or the project declares it. The refusals read:

`{projectDir}\godot-mcp.json asks for Godot {asked} ("godot"), and the server's Godot ({godotPath}) is {server}, so Godot was not started. Point GODOT_PATH at a Godot {asked} console executable, or change "godot".`

`{projectDir}\project.godot was last saved by Godot {asked} (config/features), and the server's Godot ({godotPath}) is {server}, which is older, so Godot was not started. Point GODOT_PATH at a Godot {asked} console executable, or name the version to run on as "godot": "{server}" in godot-mcp.json.`

The check reads only that key, so a fault in another key of `godot-mcp.json` does not refuse a tool that takes nothing else from the file; a file that is no JSON object does.

#### The .csproj version check

Godot's C# editor plugin, which every import and editor open loads, sets the project's `Godot.NET.Sdk` to the editor's own version and saves the `.csproj`, a tracked file. So when the server's Godot is a C# build whose major.minor differs from the project's `Godot.NET.Sdk`, in either direction, the server refuses an import that is due and every `run_editor`, before Godot is started for either.

A different patch version is let through, and so is a project on the same major.minor whose target framework Godot would raise. A launch with nothing to import, `prepare: "never"` included, is not judged by this check. `engineArgs` that open the editor are your own request and are not judged.

The file judged is the one Godot opens, `{name}.csproj` beside `project.godot` (`[dotnet] project/assembly_name`, else `application/config/name` made a file name). Its version is read from the `Sdk` attribute, or from the nearest `global.json`'s `msbuild-sdks` when the attribute names `Godot.NET.Sdk` alone. The refusal reads:

`{csproj} is on Godot.NET.Sdk {projectVersion}, and the server's Godot ({godotPath}) is {serverMajorMinor}: {action} would rewrite the project file for {serverMajorMinor}, so Godot was not started. Point GODOT_PATH at a Godot {projectMajorMinor} console executable, or change the project's version on purpose by opening it once in the Godot {serverMajorMinor} editor.`

`{action}` is `an import` or `opening the editor`. A project file that states no `Godot.NET.Sdk` version (no `Sdk` attribute, another Sdk, or no version found) is refused with:

`{csproj} states no Godot.NET.Sdk version, and the server's Godot ({godotPath}) is {serverMajorMinor}: {action} would rewrite the project file for {serverMajorMinor}, so Godot was not started. Set the project's Sdk to Godot.NET.Sdk/{serverMajorMinor}.0, or let Godot rewrite it on purpose by opening it once in the Godot {serverMajorMinor} editor.`

The launch goes ahead unchecked when the project file is not readable XML or cannot be read, or the server's Godot version cannot be read (the last two, and a `global.json` that cannot be read or parsed, warn on the server's stderr). A Godot without the C# module rewrites nothing and is not judged.

### `run_editor`

- **Does:** opens the project in the Godot editor with the bridge inside it and returns once the editor has finished its first scan and the bridge has connected, with `run_project`'s result shape. `list_sessions` reports `kind: "editor"`.
- **Use:** `projectPath`; `scene` to open beside the scenes the editor restores (passed as `--scene`); `options {quiet, session, prepare}`. The runtime tools then act on the editor's own windows: `get_ui_elements`, `click`, `hover`, `drag`, `scroll`, `type_text`, `key`, `take_screenshot`, `wait_for`, `inspect_node`, `get_errors`, `get_debug_output`, `run_script` and `call_method`, and the editor's own `editor` and `get_editor_state`.

  Quiet (the default) runs the editor on the hidden desktop with the Dummy audio driver, as for a game; `quiet: false` shows it. The C# prep build runs as for `run_project`. The handshake waits up to 60 s of load-adjusted time, since the bridge joins only after the editor's first scan.
- **Refused on another Godot version:** every `run_editor`, whatever its `prepare`, is refused before any prep when [the .csproj version check](#the-csproj-version-check) says the editor would rewrite the `.csproj`.
- **Edges:** the server writes nothing into the project: no `override.cfg`, no git exclude. The editor does, as any editor open does: a first open of a repo that has not committed an editor-normalised `project.godot` and `.uid` files changes them.

  `run_editor` does not refuse: it reads `git status` before the launch and once the editor is ready, and when the open changed files outside `.godot/` its `warning` says `The editor's open changed files in the project: <paths, the first 10 then "and <n> more">. Commit or revert them before committing other work.` A folder git does not answer for gets no warning.

  The editor's own environment carries no `GODOT_MCP_*` variables, so a game it starts (F5) never dials with the editor's token; reach that game with `attach_project` (the order is in that tool's Use). After editing C# scripts, `editor {action: build}` builds them and waits for the editor's reload.

  The editor runs single-window (`--single-window`), so its dialogs and popups are embedded in its window and aimed clicks (`{element}`, `{text}`, an `item` on a dock's Tree) work as in a game, and a dialog's own buttons are `{text}` targets (the disk-changed dialog's "Reload from disk"); a game it starts with F5 or F6 runs in its own window, not the editor's Game tab.

  To switch the main screen on 4.7, click `{text: "Script"}` (or `2D`, `3D`), a button in the title bar. On 4.8 the screens are tabs: take the `path` that `get_ui_elements {filter: "EditorMainScreen"}` lists, click `{element: <path>, item: {text: "Script"}}`, and read `current_tab` with `inspect_node` (0 is 2D, 1 is 3D, 2 is Script); a `{text}` target finds no tab. Look the path up on each open, since the editor makes up its node numbers. The editor opens on the screen the last clean stop left.

  `get_scene_tree` without `node` refuses (the editor has no current scene): pass `node`. `preview_scene` and `frame_control` are refused (`preview_scene does not run in an editor session.`, `frame_control does not pause or step an editor session.`).

  A quiet editor never gets focus, and Godot looks for files changed on disk only when it does (`EditorNode::_notification`, `NOTIFICATION_APPLICATION_FOCUS_IN`), so the disk-changed dialog never comes up by itself. After changing a file the editor has open, send the notification yourself: `run_script` whose `execute` calls `scene_tree.root.propagate_notification(Node.NOTIFICATION_APPLICATION_FOCUS_IN)`, then `wait_for {text: "Reload from disk"}`.

  In Godot 4.7.2 each "Reload from disk" logs `Something attempted to free the root Node of a scene` (the editor guard in `Node`'s `NOTIFICATION_PREDELETE`), leaves the old root in the viewport and brings the new one back renamed (`Root2`). It is the engine's, with or without input, so expect one such error in `get_errors` per reload.

  The editor's `progress_dialog.cpp:183` (4.8: `:194`) `Parameter "current_window" is null` error and its exit leak report are left out of `get_debug_output`, the run log and `get_errors`.
- **Stop:** `stop_project` closes the editor through its own close request (10 s of load-adjusted time before a kill), and refuses while it has unsaved scenes (see `stop_project`). `restart_project` refuses an editor: stop it and run `run_editor` again.

### `editor`

- **Does:** acts on the editor of an editor session as its menus do, through `EditorInterface`, and returns the editor's state (as `get_editor_state`) with `action` and the action's own fields. A game session is refused: `editor works only in an editor session; session '<name>' is a run session. Start one with run_editor.`
- **Use:** `{action, scene?, path?, discard?, session?}`; `action` is one of:
  - `open {scene}`: an existing `res://` file that a loader of the project reads as a scene (`.tscn`, `.scn`, or a format an addon registers, as `.xscn`) becomes the edited scene; done when it is the edited scene. Replies `scene`.
  - `save {scene?}`: the edited scene by default; an open scene in another tab is switched to, saved and the previous one switched back. Done when it leaves the unsaved list and its file's modified time is at or after the call. Replies `scene` and `saved: true`.
  - `save_all`: done when nothing is unsaved. Replies `saved`, the paths saved. An untitled unsaved scene opens Save As, and the action ends in the 30 s error below.
  - `close {scene?, discard?}`: an unsaved scene is refused unless `discard: true`, which drops its changes; a non-current open scene is switched to first. Replies `scene`.
  - `play {scene?}`: `"current"` or omitted plays the edited scene, `"main"` the project's main scene, a `res://` path that scene. Done when a scene plays; it does not wait for the game's process, and the game opens in its own window (`attach_project` it to drive it, see that tool for the order). With C# scripts the editor builds before it plays and starts nothing when that build fails: run `build` first.

    When the project has a found `.csproj` and a `prepWrapper`, the server first runs `build` (through the wrapper, with its reload wait) and refuses a red build with its compiler errors, playing nothing, so the editor's own build then finds nothing to compile; the reply then also carries `build`, `reloadWaited` (when built), `log` and `buildGate`. Without either, `play` is unchanged. F5 pressed in the editor is not routed through the wrapper. Replies `scene`.
  - `stop`: stops the playing scene. Replies `wasPlaying`.
  - `select_file {path}`: selects a `res://` file or folder in the FileSystem dock. Replies `selected`.
  - `build`: builds the project's C# assembly as `run_project`'s prep does (the same `dotnet build`, `build.log`, saved diagnostics and stamp, the build step only, no import) under the folder's prep lock, and skips it when the assembly and its inputs are the ones the last green prep build recorded, or when MSBuild's own intermediate shows an assembly another builder left (the editor's or Godot's own Debug build) to be current.

    When it wrote a new assembly, the editor session answers nothing else until the editor's reload has had its time.

    Replies `build` (`"built"` or `"up-to-date"`), `reloadWaited: true` when built, `log` (the build log's path), `buildGate` (the prep wrapper's closing verdict line, as `prep.buildGate`; absent when the build ran through no wrapper or left none) and, while a scene plays, `warning: "a scene is playing; the running game keeps its old assembly until it is played again."` (the build is allowed).

  `editor` is batchable.
- **Edges:** server refusals are `action must be one of open, save, save_all, close, play, stop, select_file, build; got '<action>'.`, `build needs a C# project; <projectDir> has no .csproj.`, `the C# build failed, so the editor keeps its previous assembly: <errors>; full log: <path>` (a build that reaches its 300 s ceiling is refused the same way, saying the editor keeps its previous assembly; several `.csproj` files with none chosen give prep's `The C# build was skipped: …` note).

  Two more server refusals are `open needs scene, the res:// path of the scene to open.` and `select_file needs path, the res:// file or folder to select.`

  The bridge refuses with `The scene <path> has unsaved changes; save it first or pass discard: true.`, `<path> is not open in the editor; open it first with editor {action: open}.`, `the editor has no edited scene.`, `the edited scene has no file path; save it with Save As in the editor first.`, `scene must be a res:// path; got '<p>'.`

  The bridge also refuses with `<p> does not exist.`, `<p> is not a scene: no loader of this project reads .<ext> as one.`, `the project has no main scene (application/run/main_scene).` and `scene must be current, main or a res:// scene path; got '<scene>'.`

  An effect not shown within 30 s is an error, `editor <action> did not take effect within 30 s: expected <...>; a dialog may be open, check take_screenshot`.

  `open` adds `; the editor may have been changing scenes`, since Godot gives a script no way to see a scene change in progress and `open` does nothing during one. `play` adds `; if the project has C# scripts, the editor's own build before play may have failed: run editor {action: build} first`, since the editor shows that failure only in its MSBuild panel.

  The bridge never dismisses a dialog an action opens: `take_screenshot`, then `click` it.

  While `open`, `save`, `save_all`, `close` or `play` runs, the editor session answers no other command (`ping` included) until the effect shows or 30 s pass, because the editor's progress dialog runs whole frames inside the call; commands that arrive meanwhile run in order afterwards. A `wait_for`, `watch`, capture or gesture already in flight still runs inside those frames. The server waits 120 s for those five actions and 10 s for `stop` and `select_file`.

  `build` runs the build in the server, bounded by the prep's 300 s ceiling (load-adjusted), not by those waits. The editor's own watcher polls the assembly every 0.5 s and nothing a script can read marks a finished reload, so after a build that wrote a new assembly the bridge waits for two frames and until the dll's modified second plus 2 s, holding the session's other commands (the usual 30 s error if that does not settle).

  `reloadWaited: true` therefore says the reload was waited for, not that it succeeded; a red build never reaches the editor, which keeps its previous assembly.

### `get_editor_state`

- **Does:** reads the editor's state: `{openScenes, currentScene, unsavedScenes, playingScene, scanning, importing}`. `currentScene` is null with no edited scene and `""` for an untitled one; `playingScene` is `""` when none plays.
- **Use:** `{session?}`; batchable. A game session is refused as `editor` refuses it.

### `attach_project`

- **Does:** on an armed folder with a dormant game, joins that game as soon as no prep holds the folder, within the same `waitSeconds`; otherwise injects the bridge plus a one-use attach file and blocks until a game started on the project after that connects (a dormant game a listing missed too, since a dormant game also reads the attach file).

  It ends with a timeout once `waitSeconds` runs out, counted from the call even while a prep holds the folder. It returns `{session, projectPath, quiet, version, window, joinedPid?}`.

  `window` `{width, height}` is the game window's size in pixels; `joinedPid` is the dormant game joined.
- **Use:** for a game `run_project` does not start: a second client, a `--server` run, a smoke script, the editor's Play button. Start the launch in the background delayed a second or two (`Start-Sleep 2; godot --path <project>`) just before this call, or launch within `waitSeconds` (1 to 600, default 60, load-adjusted) after it.

  A game the editor plays (`editor {action: play}`) is a plain game with its own window, joined like any other. The call blocks while it waits, so a sequential agent cannot play during it: `arm_project` the folder, `editor {action: play}`, then this call, which joins the dormant game by pid; to end it, `editor {action: stop}` (or `stop_project` on the attached session), `detach_project`, `disarm_project`.

  The other way is this call and `editor {action: play}` in one parallel tool-call block. Give a C# project's attach a long `waitSeconds` (120 or more), since `play` builds first.

  For a game already running, `arm_project` the folder before it starts, then call this at any time. `options {quiet, shutOutRealGamepads, mute, session, pid}`: `pid` picks one of several dormant games; `mute` (left out: the arm's, else false) silences the game by muting its Master bus, and `quiet` mutes it too. After a detach the game goes back to the arm's mute, or to its own when it goes idle.
- **Edges:** with one dormant game and no `pid`, that game is joined rather than a new launch waited for; with several and no `pid`, and with a `pid` that is not dormant, the call is refused with the dormant games listed.

  A join whose dormant game another attach took, or which quit, times out saying "The dormant game (pid <pid>) on <dir> did not answer within <n> s and is no longer dormant: another attach_project took it, or it quit. The join is abandoned and its join file is removed; call attach_project again."

  An attach or join whose wait ends while another session holds the folder list (`override-folders.txt`) writes no attach or join file, and its timeout says so: "…another session held the folder list (override-folders.txt) for the whole wait, so the join file was never written and the game is still dormant. Call attach_project again." (a join), or "…so neither the attach file nor override.cfg was written. Call attach_project again." (an attach).

  Joins of different dormant games wait at once, beside each other and beside a plain attach; a second join of the same pid is refused naming the session that waits for it. A game started before `arm_project`, or on a folder not armed, has no bridge and never attaches: relaunch it while the folder is armed.

  `quiet: true` creates the window unfocused and windowed, then parks it off-screen and caps it at 60 fps, and the game does not read the project's `project_settings_override` file.

  Only a launcher can put a game on the hidden desktop, so it shows on the primary screen for a moment at start (longer when a breakpoint holds it before the bridge's `_ready`); a joined dormant game is parked at the join. On Godot 4.8 a window parked off-screen ignores the engine's Alt+Enter fullscreen shortcut until it is given back. A quiet attach shares a folder only with quiet sessions.

  On a folder this server armed, `quiet` and `shutOutRealGamepads` left out take the arm's values, and a value that differs from the arm is refused. An attached session has no captured output (`get_debug_output` refuses it), and cannot be restarted; `detach_project` ends it leaving the game running, `stop_project` ends it and quits the game. The error feed starts at the attach: errors a dormant game raised before it are not reported.

### `detach_project`

- **Does:** ends an attached session and closes the connection; removes the injected `override.cfg` unless another live session uses the folder or it is armed.

  The game keeps running: on an armed folder it goes dormant again, letting go of any key, button or action the drive left held, so a later `attach_project` joins it again (a window a quiet join parked comes back on screen); otherwise its bridge goes idle. When the `override.cfg` cannot be removed the detach still succeeds and the result gains `warning` (the text under `stop_project`; left out when none).
- **Use:** to finish with a game `attach_project` joined and leave it running; `stop_project` quits it instead.
- **Edges:** a real-time recording (`record_mark`) of the game is ended at the detach and its clip finished before the call returns, reported as `recording: {mode: "realtime", clips: [path], startedSeconds, warning?}`, or `{mode: "realtime", startedSeconds, error}` when the clip could not be finished, which does not fail the detach.

  A finish that failed or was cancelled by a fault gives `error`, `The real-time recording ended without a clip.` for a cancelled one, else the fault's message, and the session is released.

  `recording` is left out when none ran, its clip was already returned, or its `start` is in flight.

  A `start` still in flight is ended at once and reports no recording; a `start` after the end begins is refused (see `record_mark`).

### `arm_project`

- **Does:** writes the injection `override.cfg` and `.godot/godot-mcp/armed.json`, so every game with a window started on the folder from now on (by a script, a launcher, by hand) carries a dormant bridge that `attach_project` can join while it runs; a `--headless` game (a smoke, a test runner) is left alone, so it is never joined by mistake: `{projectPath, quiet, shutOutRealGamepads, mute, dormant: [{pid, startedAt}]}`.
- **Use:** before launching games you may want to look at later (a smoke, `dtd.ps1 launch`, a player reaching a state), instead of a delayed launcher. `options {quiet, shutOutRealGamepads, mute}`, all false by default; every session on the folder but a `run_scratches` one must agree with `quiet` and `shutOutRealGamepads`, while an attach's `mute` may differ. A dormant game waits muted when the arm is `mute` or `quiet`, and gets its own mute back when disarmed.
- **Edges:** a game already running at the call has no bridge and is never listed. Arming again with the same options returns the state; with different ones it is refused (disarm first), as is arming a folder another godot-mcp server armed with other options.

  The arm lasts until `disarm_project` or the server exits. A quiet arm starts every game's window unfocused and windowed and parks it off-screen, a hand-launched one included, and those games do not read the project's `project_settings_override` file; a not-quiet arm's `override.cfg` sets neither. A dormant game checks for a join twice a second, even while paused, and registers no error logger until it is joined.

### `disarm_project`

- **Does:** ends an arm: `armed.json` is removed, and `override.cfg` too unless a live session uses the folder: `{projectPath, overrideRemoved}`. Dormant games stop waiting (a window a quiet arm parked comes back on screen); attached sessions stay attached, and their games go idle at their detach. When removing `armed.json` or `override.cfg` fails, the call fails and the folder stays owed that removal: `stop_project {projectPath}` on it retries, and so does the server's exit.
- **Use:** when you are done joining games on the folder.

### `stop_project`

- **Does:** asks the game to quit, kills it after 3 s (30 s for a recording run) of load-adjusted time, or 10 s when it acknowledged the quit and closed its bridge within the 3 s (the teardown grace: it is in the engine's own teardown), so a busy machine waits longer in wall time (at most 5 x), removes the override when no other live session uses the folder and it is not armed.

  It returns `{session, projectPath, exitCode, killed, killReason?, overrideRemoved, alreadyExited, gameExitCode, leftRunning?, quitMs?, recording?, warning?, folder?, gameStillRunning?, headlessHostStopped}`.

  The game first gets `NOTIFICATION_WM_CLOSE_REQUEST` and its root's `close_requested`, as a user's window close gives them, so a game with `auto_accept_quit` off can run its own exit work and quit; one that does not quit is quit after 10 frames or 1 s.

  A game `run_project` started also quits by itself, running its exit work, when its server exits or is stopped; an attached game keeps running.

  `projectPath` in place of `session` frees a folder: it stops the warm headless host there (waiting for a headless call running on it) and the session running there, if one does; with `session` too both must name the same folder, and several live sessions there are refused, naming them.

  With no session running there, `projectPath` also clears a dead server's leftover `override.cfg` and `.godot/godot-mcp/armed.json`, and an `armed.json` or `override.cfg` that this server's own `disarm_project` failed to release (`armedRemoved: true` when it removes the former), and the result is `{projectPath, headlessHostStopped, overrideRemoved?, armedRemoved?, warning?, gameStillRunning?}`: `headlessHostStopped` can be false, and `overrideRemoved`, `armedRemoved` (booleans) and `warning` are left out when false or null.

  Each file is removed only when every godot-mcp server its owners line names has exited (a file with no owners line counts as stale; an owner entry that cannot be parsed counts as live), and an `override.cfg` without godot-mcp's marker is never touched. `attach.json`, join, dormant and scratch status files and the `.git/info/exclude` line are left alone.

  A file left in place is named in `warning`, the reasons joined with `; `.

  The first reasons are `override.cfg is the project's own (no godot-mcp marker), left in place`; `<file> is open in another process (a running Godot?), left in place` (reported, never failing the stop); `<file> names a live owner (pid <pid>), left in place` (another server's process).

  The other reasons are `<file> belongs to this server's own session or arm, left in place`; `<file> names an owner this server cannot read (<entry>), left in place`; `<file> changed while it was judged, left in place`; `the owners list could not be opened (busy, or see the server's stderr), nothing removed` (then neither file is touched).

  A release that cannot remove the file after the game stopped (a run or attached session, and `detach_project`) does not fail the call: `warning` gains "override.cfg in {projectDir} could not be removed ({ExceptionType}: {message}); this server's owner entry stays on it until stop_project {projectPath} on the folder or the server's exit."

  The server remembers such a folder: `stop_project {projectPath}` on it, when no session or arm of this server holds it, removes the file and reports `overrideRemoved: true`; when a live peer still co-owns the file it takes only this server's entry off, `overrideRemoved: false` with `warning: "this server's owner entry was taken off override.cfg, which stays for the live owner it names (pid N)"`; a retry that takes this server off an `armed.json` a live peer keeps warns "This server's owner entry was taken off armed.json, which stays for the live owner it names (pid N)." (plural: "the live owners it names (pids N, M)."), alone or beside the `override.cfg` clause. A folder owed only an `armed.json` release whose file is already gone is refused as below, falling through to the leftover clear. The server's exit releases every such folder too.

  A write or release whose owners list (`override-folders.txt`) stays busy past its 2 s budget goes ahead without the list and logs it; it is not refused.

  With nothing stopped or removed the call is refused: `No Godot session or warm headless host runs in <dir>.` followed by the same reasons, capitalised and ending in a period.

  A removal that throws is refused too, naming only what was done: `Stopped the warm headless host and removed override.cfg in <dir>, then clearing armed.json failed: <message>`, or `Clearing <file> in <dir> failed: <message>`, followed by the reasons for any file left in place, capitalised and ending in a period; the original exception is logged to the server's stderr.

  Stopping a session also stops its folder's warm host when that host is idle, and `headlessHostStopped` says whether one was stopped.

  Every result but a process session's carries `folder`, read after the stop: `{clean, holders}`. `clean` is true when neither `override.cfg` nor `.godot/godot-mcp/armed.json` is left in the folder, so a drive's last stop answers whether it left anything behind without a look at the files.

  `holders` lists the live owners of the file left, each `{file, pid, startedAt (UTC), serverVersion, thisServer}` (`serverVersion` left out when unknown); it is empty when `clean` is true, and when what keeps the file is not a running owner (the project's own `override.cfg`, a file another process holds open, an unreadable one). A failed read of the folder never turns a successful stop into an error.

  An editor session (`run_editor`) is closed through the editor's own close request, killed if it has not exited after 10 s of load-adjusted time. `discard` (default false) is for an editor only: with unsaved scenes the stop is refused, `The editor has unsaved scenes: <paths>. Save them in the editor, or pass discard: true to close without saving.`, and with `discard: true` the editor is killed at once (`killReason: "discarded"`) and its unsaved scenes are lost. Other kinds ignore it.

  A process session (`run_process`) is stopped by name only: `stop_project {session}` closes its job and ends the program and everything it started at once, returning `{session, projectPath, kind: "process", exitCode, killed, alreadyExited}` (`exitCode` the program's only when it had already exited, null when the stop had to end it; `killed` true only then), and the session stays listed as stopped.

  It returns once every process of the job is gone (or after 5 s of load-adjusted time) and its output is drained (up to 5 s more); when the wait for the processes runs out it adds `warning`.

  The `warning` reads `The ended process (pid <pid>) was still running after <spent>; the files it holds stay in use until it is gone.`

  `<spent>` is as the kill wait's: `5 s of load-adjusted time (wall 5.2 s, machine free 90% on average)`, or at the backstop `25 s of wall time, 5 x its 5 s end wait (...)`.

  A plural form names several pids, and a process the server could not open to wait for is named too.

  The killed program's exit code, as `get_debug_output` reads it, is 1.

  `stop_project {projectPath}` never stops a process session, and naming one beside `projectPath` is refused (`session '<name>' is a process; stop it by name with stop_project, without projectPath.`).

  `exitCode` is the process the server started (on Windows the `Godot_console` wrapper); `gameExitCode` is the game's own, null when it could not be read and whenever the game was killed (the code read after a kill is not the game's).

  The grace watches the game itself: a game that quits in time is not killed even when it left processes running, which `leftRunning` lists (`["PING.EXE (pid 1234)"]`). Once the game is gone the wrapper gets 1 s of load-adjusted time (5 s of wall time at the backstop) to follow, so on a busy machine `exitCode` is still the wrapper's own; one still running then is ended, and `exitCode` is -1.

  On Godot 4.8 a program the game starts, any but Godot itself, leaves the console wrapper's job, so the wrapper exits with the game and the program lives on, and `exitCode` is the wrapper's own. The stop looks for the processes the game left whether or not the wrapper has gone.

  A run's leftovers are ended. A wrapper still running is killed first, which ends what is in its job; then each leftover still running is killed with what it started, and all are waited for on the same kill wait. Only a process that started between the game's start and its listing is touched, through a handle that checked its start time, so a pid reused since is safe.

  With the wrapper already gone, the leftovers first get 1 s of load-adjusted time (5 s of wall time at the backstop) to go by themselves; one that does is neither killed nor listed, and with no process listed nothing is waited for. `warning` speaks of leftovers only when they outlast the kill wait or cannot be opened.

  An editor session's leftovers, which can be your own programs, are never killed by the server: those still in the wrapper's job end with the wrapper (on 4.7, all of them), and the others are waited for and listed. The server's exit does not wait for them.

  A run that had already quit or crashed has its leftovers ended by a stop naming it, by `restart_project` and by the server's exit, so `leftRunning` can come with `alreadyExited: true`. A `GODOT_PATH` that is no console wrapper follows the same rules on 4.7 and 4.8.

  A leftover still running after the kill wait adds to `warning`: `The game left <name> (pid <pid>) running, and it was still running after <spent>; its project folder stays in use until it is gone.` (several: `The game left <name> (pid <pid>), <name> (pid <pid>) running, and they were still running after <spent>; its project folder stays in use until they are gone.`).

  A leftover the stop could not open to wait for (Windows refused the open) adds, after that sentence, `The game left <name> (pid <pid>) running, which the stop could not open to wait for; it may keep its project folder in use.` (several: `The game left <a>, <b> running, which the stop could not open to wait for; they may keep its project folder in use.`); `leftRunning` still lists it, and a later stop on the folder tries again: it waits for it when Windows now lets it, else names it the same way.

  A kill says why in `killReason`: no answer to a ping, no answer to the quit request, still shutting down after the grace, or no bridge connection to ask.

  A game whose bridge connection is still open at 3 s is killed then, as before; one that closed it exits within the next 7 s unkilled (`killed: false`, `quitMs` set), and a recording run keeps its 30 s with no teardown phase.

  A game still running after the 10 s is killed with a `killReason` reading "the game acknowledged the quit but was still shutting down after 10 s of load-adjusted time (…); the bridge's connection had closed … ms after the quit was acknowledged, so the time went into the engine's or .NET's teardown." `restart_project` and a scratch scene's quit wait the same way.

  A kill after the grace also gives the grace in wall time and the machine's free share (`after 3 s of load-adjusted time (wall 8.4 s, machine free 36% on average)`), whether the bridge's connection was still open (the scene tree not yet freed, so a node's `_exit_tree` or the last frame held it) or had closed (the time went into the engine's or .NET's teardown), and the game process's CPU, threads and main-thread state over its last second, with its last stderr lines for a run.

  A kill ends the game's own process and the wrapper with everything each started, then waits for both together for 5 s of load-adjusted time (25 s of wall time at the backstop); a game still not gone then is waited for up to 1 s of load-adjusted time more (5 s of wall time at the backstop), and a killed game reports no code, so `gameExitCode` stays null and `exitCode` stays -1.

  A game still running after that wait adds to `warning`: `The killed game (pid <pid>) was still running after <spent>; its project folder stays in use until it is gone.` With the game gone but the wrapper not, it adds `The killed console wrapper (pid <pid>) was still running after <spent>.` instead. `<spent>` is `5 s of load-adjusted time (wall 5.2 s, machine free 90% on average)`, or at the backstop `25 s of wall time, 5 x its 5 s kill wait (load-adjusted 3 s, machine free 10% on average)`.

  Calling `stop_project` again on that folder (with `projectPath`, or naming the stopped session) waits once more for what the stop left running, all on one 5 s load-adjusted kill wait. Each killed game still running (its pid with the same start time, so a pid since reused by another process counts as gone) is killed again, through the handle that read its start time; one the process list does not give, though that handle shows it still runs, is only waited for. A pid the server is refused opening counts as gone when another program's image holds it; otherwise it is named in the could-not-be-opened warning.

  Each process the quit game left that the first stop opened and that was still running after its wait (`leftRunning`, the "... was still running after ..." warning) is waited for, and a second stop never kills it.

  It is remembered by pid, start time and image name from the moment the first stop opens it, so a `stop_project` on the folder that runs once the game's console wrapper is gone, while the first stop is still waiting for it, waits for it too and returns the folder result rather than refusing; it is reopened only with the same start time.

  What a run that quit or crashed by itself left is remembered when it exits, so a `stop_project` on the folder alone, which finds no live session there, waits for it and names it in `gameStillRunning` and `warning` if it outlasts the wait, killing nothing.

  A killed game the run could not open at its hello (or whose start time could not be read) is remembered with a start window, from the console wrapper's start to the moment the game was taken in after the hello's handshake (UTC). At the second stop a process with that pid started inside the window is killed and waited for; one started outside it, or no process with the pid, counts as gone; one whose handle or start time cannot be read is reported, never killed or waited for.

  A process still running after that wait too is listed by pid in `gameStillRunning` (in both result shapes): killed games still running, then games that could not be opened, then leftovers still running, then leftovers Windows refused to open. `warning` joins, in that order, the killed games' sentence (`The killed games (pids <a>, <b>) were still running after <spent>; their project folder stays in use until they are gone.` for several).

  Next it joins `The game's process (pid <pid>) could not be opened, so the stop could not wait for it; it may still be running and holding the project folder.` (several: `The games' processes (pids <a>, <b>) could not be opened, so the stop could not wait for them; they may still be running and holding the project folder.`).

  Last it joins the leftovers' sentences as the first stop words them: those still running, then those it could not open to wait for. A refused leftover's pid that another program now holds counts as gone.

  A process waited for (gone or not) or reported as could not be opened counts as something the call did, so the folder's "No Godot session or warm headless host runs in <dir>." refusal comes only from a call with nothing left. A restart's replaced game and an attach's killed game leave nothing for a second stop. There is no need to read pids from the first stop's warning and wait by hand. Check this before an `override.cfg` check or a worktree's removal.

  A stop that killed a game the run held no handle on (the game's process could not be opened when the run started, so the stop could not wait for it) adds `The game's process (pid <pid>) could not be opened when the run started, so the stop could not wait for it; it may still be running and holding the project folder.` It is not added when the game quit cleanly, and it applies to `restart_project`'s replaced game and the discard path too.

  `warning` joins its parts with one space, in the order debugger, kill wait or leftover children, no handle, window size (a second stop's: killed games, games that could not be opened, leftovers); a debugger's sentence never replaces the kill wait's, in a run or an attach.

  A game that quit gives `quitMs`, the wall milliseconds from the quit request until its process was gone: one near the grace is a quit about to become a kill.
- **Use:** at the end of every `run_project` or `run_editor` session, and to quit a game `attach_project` joined. An attached game is stopped the same way through its own process (from the bridge's hello): `exitCode` is null, `gameExitCode` is the game's, `leftRunning` never appears, and the session is gone afterwards, not listed as stopped. A bridge that sent no process id is only asked to quit, and `warning` says it may still be running.
- **Edges:** `alreadyExited` is true when the run had ended before the stop: the game quit, crashed or was killed from outside (a debugger's stop); the exit code, not the flag, tells a kill from a quit, and a debugger picks that code. On Godot 4.8 it is true for a game that crashed or quit leaving a program it started, where 4.7 says false, because the console wrapper has gone.

  A game that does not answer a ping in 2 s of load-adjusted time is killed at once. A game a debugger is attached to is stopped all the same, and `warning` says its debug session ended with it.
  For a recording run, `recording` holds `{mode: "movie", path}` (no marks: the full movie) or `{mode: "movie", clips}` (one H.264 `.mp4` a mark pair; the full movie deleted), plus `error` when a cut failed. A clip whose encode failed (an ffmpeg without libx264, or the encode timing out) is a stream-copied `.avi` of the same frames instead, idle kept, and `error` says which; the other clips are still `.mp4`.
  A clip whose start mark named a `path` is at that path in `clips`, or stays under `recordings/` with a `recording.warning` when its delivery failed (`record_mark`, clip destination).

  In any other session a real-time recording (`record_mark`) is ended before the game is asked to quit, so its clip ends at the stop, and `recording` holds `{mode: "realtime", clips: [path], startedSeconds, warning?}`, or `{mode: "realtime", startedSeconds, error}` when the clip could not be finished, which does not fail the stop.

  A finish that failed or was cancelled by a fault gives `error` (`The real-time recording ended without a clip.` for a cancelled one, else the fault's message) and the session is released.

  The helper gets 10 s of load-adjusted time to exit after the end; one still running is killed and `warning` says `the capture helper did not exit within 10 s of the recording's end and was killed; the clip may end earlier or later than the recording did`.
  `startedSeconds` is the whole seconds from the current game's launch (a restart resets it) or the attach to the recording's start.
  A recording that ended on its own (`maxSeconds`, or the game quitting) is returned by the next `stop_project`, unless `record_mark` `stop`, `restart_project` or `detach_project` took it first. A clip is reported once: `recording` is left out when it was already returned or its `start` is in flight. A `start` still in flight is ended at once and reports no recording; a `start` after the end begins is refused (see `record_mark`).
  Every `recording` carries `mode`, `"movie"` or `"realtime"`.

### `restart_project`

- **Does:** relaunches a run session with the scene, arguments and options it was started with, keeping its name, its error `seq` and its debug output (a marker line separates the two games). The run's `log` file goes on too: the old game's lines, then the marker `[godot-mcp] restarted: the previous game (pid N) was stopped; output below is from pid M.` once, then the new game's; the result's `log` names it.

  On a process session (`run_process`) it stops the program and starts its stored command and arguments again, waiting on the same ready line and keeping the session and its output buffers; `options.prepare` does not apply, but the process's own `prep`, when the profile declares one, runs again before the start.
  Its result is `{session, projectPath, process, processId, previousProcessId, previousExitCode?, command, log, ready?, prep?, warning?}`, `previousExitCode` left out when the kill-on-close job ended the old process, `warning` the old program's stop warning as `stop_project` words it, `ready` when the launch waited on none and `prep` (as `run_process`'s) when the process declares a prep.

  A session that never started is refused (`No process has been started in this session, so there is nothing to restart.`).

  A start that fails is refused as `run_process`'s is and leaves the session stoppable, and one whose new program would start after the server's shutdown has begun, even one already in flight, starts none and is refused with `The godot-mcp server is shutting down; no game can start now.`

  A second `restart_project`, or a same-name `run_process`, is refused until the first restart has returned.

  A restart cancelled before it stops the old program leaves that program running; one cancelled during the new program's ready wait ends the new program and returns once its process tree is gone, leaving the session stopped.
- **Use:** after editing code or scenes, to pick up the change without losing the session; `options {prepare}`.
- **Edges:** the prep runs while the old game still runs, so a failed C# build, or an import refused by [the .csproj version check](#the-csproj-version-check), is an error and leaves the old game running. To change the scene or arguments, `stop_project` then `run_project`. An attached session cannot be restarted, nor can an editor session (`restart_project does not restart an editor session; stop it with stop_project and start it again with run_editor.`).

  The old game is stopped as `stop_project` stops it, with its `warning` when a debugger was attached to it, the killed game or wrapper or a leftover child of a game that quit was still running after the kill wait, or a killed game had no handle to wait on, joined in `stop_project`'s order (debugger, kill wait or leftover children, no handle, window size).

  `previousAlreadyExited` and `previousGameExitCode` (left out when unknown) say how it had ended, as `stop_project`'s `alreadyExited` and `gameExitCode` do, and `previousKillReason`, `previousLeftRunning` and `previousQuitMs` (each left out when empty) say how it was stopped, as its `killReason`, `leftRunning` and `quitMs` do. `previousLeftRunning` can come with `previousAlreadyExited: true`, for the leftovers of a game that had gone before the restart.
  A recording run records the new game to a new file and returns the old one's outcome as `previousRecording`.
  A real-time recording of the old game is ended before it is stopped and its clip returned as `previousRecording` in `stop_project`'s real-time shape (a failed finish is its `error`, as there, and does not fail the restart); the new game does not record until `record_mark` `start`.
  `window {width, height}` is the relaunched game's window, as `run_project` reports it, and a window that differs from `--resolution` adds `run_project`'s size text to `warning`, after the debugger's.

### `run_process`

- **Does:** starts a program the project's `godot-mcp.json` declares, leaving it running: `{session, projectPath, process, processId, command, log, ready?}`.

  In it, `process` is its name in the file, `processId` the program's own pid, `command` the argv it started with, `log` the file its output is also written to, `ready` the line it waited on when the call or the profile declares one, `prep` `{command, exit, ms, log, gate?}` when the profile declares a `prep`: the argv run, its exit code, its milliseconds and its log `.godot/godot-mcp/process-<session>.prep.log`.

  It returns once the program starts, or once its ready line matches. A call cancelled during the ready wait ends the process and waits for it before the cancellation returns.
- **Use:** a game server or a mock backend a drive needs beside its games. `projectPath` is the folder holding `project.godot`, `process` a name under the file's `processes` section, and `args` are appended to its `command`. Without `options.session` the session is the process's name fitted to the name rule, as a folder name is; a live session of that name on the same folder refuses the start as a run's does, and one on another folder takes `<name>-2`, `-3`, ….

  `options {session, ready}`; `options.ready {output, timeoutMs}` gives the line to wait for, replacing the profile's `ready` whole.

  The folder must have a `godot-mcp.json` declaring the process: a missing file or an unknown name is refused, the latter listing every process it declares. `options.prepare` does not apply (`dotnet run` builds itself), but a process that declares a `prep` in the profile runs it once before the start, as a finite step through the project's `prepWrapper` (unwrapped when there is none); the process itself is never wrapped.

  A prep that exits non-zero refuses the start and leaves no session (`The prep of process <name> exited <code>, so it was not started. Its log: <path>`), and a wrapper's exit 124 is reported as the gate's stop, naming the prep's log and the wrapper's. A process with no `prep` starts as before.

  `ready` is a .NET regular expression a line is matched against before the call returns, stdout first and then stderr. `timeoutMs` is 1 to 600000 of load-adjusted time, 60000 when left out.

  The wait scans only the lines the program prints after it starts, so a restart never matches the replaced process's line, and the result's `ready` is `{line, stream, ms}`: the matched line cut as `get_debug_output` cuts it, the stream it came from, and the real elapsed milliseconds.

  The process is stopped and the start refused when it exits first (`The process '<name>' exited (code <n>) before a line matched '<pattern>'; its last stderr lines:` its last 20, or `(none)`; `The process '<name>' was stopped by stop_project before a line matched '<pattern>'.` when a `stop_project` ended it, and the shutdown text above when the server's shutdown did).

  The process is stopped and the start refused also when its timeout passes (`The process '<name>' printed no line matching '<pattern>' within <n> s of load-adjusted time, so it was stopped; its last output lines:` the last 20 of each stream).

  Either refusal ends with a paragraph of its own, `stop_project`'s process warning, when the ended process was still running after the wait.

  A line the pattern takes over 1 s to match refuses it too: `The ready pattern '<pattern>' took over 1 s to match a line; simplify the pattern.` To wait for a later line, use `wait_for`'s `output` condition.
- **A process session:** it has no bridge. `list_sessions` reports `kind: "process"`, its `processId` (the program itself) and a null `gameProcessId`, live until every process of its job has exited and its output is drained (not just until the program's exit code is set), and still listed as stopped after it ends.

  Its stdout and stderr fill the same last-500-lines buffers `get_debug_output` reads (lines cut at 1000 characters), its output is also written to `.godot/godot-mcp/process-<session>.log` (fresh on each start, and released once the session has ended, so it can then be deleted or moved), and `wait_for` with an `output` condition, `after` included, reads those buffers.

  Every other runtime tool refuses it: `Session '<name>' is a process (<program>), not a Godot game: only wait_for with an output condition, get_debug_output, restart_project, stop_project and list_sessions reach it.` `batch_drive` refuses a tool step on a process before any step of the batch runs (`{passed: false, steps: [], failedAt: {index, reason}}`), while a `wait` assertion with an `output` condition works.
- **Stop:** `stop_project {session}` terminates the process and everything it started at once and waits until they are gone (see `stop_project`), and the server's exit ends process sessions with the runs. A process session is stopped by name only; `stop_project {projectPath}` never stops it.
- **Edges:** parsing the section is strict: an unknown key, a wrong type, an empty `command`, a `prep` that is not a non-empty array of non-empty strings, a `ready.output` that is not a valid .NET regular expression, a duplicate name and a `cwd` that is absolute or leaves the project folder are each refused with the file's path and the fix. A process session needs Windows, since its process tree lives in a Windows job object; elsewhere the start is refused and nothing starts.

  A call's `options.ready` with no `output`, an invalid pattern or a `timeoutMs` outside 1 to 600000 is refused before the start.

### `list_sessions`

- **Does:** lists the live sessions by name (`includeStopped: true` adds the stopped ones): project folder, kind (`run`, `attach`, `process` or `editor`), whether it is live, and a recording's state.

  `processId` is the process `run_project` started, the `Godot_console` wrapper on Windows that `stop_project` ends; for a process session the program `run_process` started; null for an attach. `gameProcessId` is the game's own process, the one a debugger attaches to; null until the bridge has connected, and always null for a process.

  A process session is live until every process of its job has exited and its output is drained, and is still listed as stopped once it ends, so `get_debug_output` still reads it.
  `recording` is `{mode: "movie", path}` for a movie run while it runs, `{mode: "realtime", path, destination?, startedSeconds}` for a real-time recording, nothing while its `start` is in flight, and once a recording has ended on its own (the game quit) what `stop_project` will return for it, until `stop_project`, `restart_project`, `detach_project` or `record_mark` `stop` takes it.
  `armed` lists the folders `arm_project` armed, each with its `quiet`, `shutOutRealGamepads` and `dormant` games (`{pid, startedAt}`) that `attach_project` can join; `headlessHosts` lists the warm headless hosts by folder, `{projectPath, pid, startedAt, requests, idleSeconds}` (`idleSeconds` 0 while one serves a call).

  With `projectPath`, the result also carries `holders`, a read-only view of that folder that takes no lock (a snapshot, so a write under way can show as `in use`): `{projectPath, overrideCfg, armedJson, owners, sessions, armed, stopProjectWouldRemove, reason?}`.

  `overrideCfg` is `absent`, `project's own` (no godot-mcp marker), `godot-mcp`, `in use` (another process holds it without sharing it, or it is empty while a write is under way) or `unreadable` (the read failed; `reason` gives the error); `armedJson` is the same without `project's own`.

  `owners` has one entry per owners-line entry of both files, `{file, pid?, startedAt (UTC), alive, thisServer, serverVersion?, readable, entry?}`: `serverVersion` is the installed `versions\<name>` folder the owner's executable runs from, left out when unknown (a dev build); an entry that does not parse has no `pid`, counts as alive and carries its text as `entry`. `sessions` names this server's live sessions on the folder and `armed` says whether this server armed it.

  `stopProjectWouldRemove` says whether `stop_project {projectPath}` would remove a file: the owners judge it stale, or this server owes the folder a release of `armed.json` or `override.cfg` (the `reason` names the owed release). A handle another process holds open at stop time, or a busy owners list, still keeps it.

  `reason`, left out when every file there would go, says why nothing would be removed or which file is kept.

  It says one of these: the folder holds neither file; the `override.cfg` is the project's own; a file names a live owner, one this server cannot read, or this server's own session or arm; a file is open in another process or empty (godot-mcp is writing it) or could not be read; or one session of this server runs there, so the stop would end that session and release its `override.cfg` instead of clearing leftovers, or several do and the stop would be refused until one is named.

  For a folder whose earlier release by this server failed (and no session or arm of this server holds it) it is true with the reason "override.cfg still names this server, whose earlier release of it failed, so stop_project would remove it".
- **Use:** when a call is refused for want of a session name, or to find a session a previous turn started; `gameProcessId` for a debugger's attach. A stopped run is kept until its name is reused, with its last pids and output (`get_debug_output` and `restart_project` still reach it by name), and listed only with `includeStopped: true`. `projectPath` is the way to see who holds a folder's `override.cfg` before a `stop_project {projectPath}`, which is destructive; leave it out for no `holders`.
- **Edges:** while a debugger is attached to the game, every runtime call first pings it for 500 ms of wall time and fails at once when the game does not answer: "The game (pid <pid>) did not answer within 0.5 s while a debugger is attached: it is most likely paused at a breakpoint. Continue it in the debugger, or retry if it was only busy." A call that times out on such a game says it is paused under a debugger rather than stuck.

### `get_debug_output`

- **Does:** the newest stdout and stderr lines of a session's run (the current or last one under its name), whether it still runs, and its exit code. A process session's program answers too, from the output `run_process` captured: its `running` stays true until every process of its job has exited and its output is drained, while `exitCode` appears once the program itself has exited, so `running: true` with an `exitCode` can show briefly.
- **Use:** when the game crashed or quit, or a tool reports the connection ended. `limit` (1 to 500, default 100); `before` (a line number) pages back, starting from the returned `stdoutFirstLine` or `stderrFirstLine`.
- **Edges:** the server keeps the last 500 lines of each stream; lines over 1000 characters are cut. Structured errors are better read from `get_errors`. A run session's whole output is also in `.godot/godot-mcp/run-<session>.log`, both streams interleaved in arrival order, lines as-is, with no size cap; the result's `log` is its absolute path (left out for a process session, whose own `log` names its file, and when the file could not be opened) and is still reported after the run has ended.

  The file is truncated at a fresh launch and appended to on a restart. It is closed when the run's output ends, on cancel, by the time `stop_project` returns, and when the session is disposed, so a stopped session never holds a file in the project folder.

  Every run session writes one; an attached session has no output. A `run_scratches` scene writes its own per run, `run-<session>-<runId>.log` (`runId` as `<UTC yyyyMMddTHHmmss>-<4 hex>`), so repeated runs of one scene keep every log; the scene's result names it as `log`.

  A scene's replay alone appends to its first play's file. With `options.capture.folder` the result's `log` names a copy of the file in that folder, while `get_debug_output` still names this one.

  Beside the game's own lines it holds one line per played step whose status is not empty and not the step's name, `[godot-mcp] step <index> <name>: <status>`, written by the server into the file only (never into `get_debug_output`, `scratch.patterns` or a step's `lines`), so a green step's reading is there without a rerun; and each scratch run start keeps only the 20 newest such files. A process session's output is also in `.godot/godot-mcp/process-<session>.log`.

  Right after a failed step's status line, a scene's run log also holds `[godot-mcp] step <index> <name> failed: <reason>`, the reason being the text the scene's `failedAt.error` gives for that step (a hung until, a feed error, a matched pattern), in the file only too; a step that did not fail logs nothing, so a copy of the log alone says why a step stopped.

## See the game

### `take_screenshot`

- **Does:** captures the game's next drawn frame to a PNG under `.godot/godot-mcp/screenshots/` and returns its path, size, `window`, `viewport` and any letterbox `warning` (see Rules, "Viewport coordinates"), plus an image.
- **Use:** `responseMode` `path_only`, `preview` (default, at most `previewMaxWidth` wide, 480 by default) or `full`; `crop {x, y, width, height}` in viewport coordinates, mapped to the screenshot's pixels: in a window stretched to twice the project's size, the PNG is twice the rectangle's size.

  `scale` 1 to 4 (1 by default) grows the window for this one capture, so the PNG has that many times the pixels of the same frame and a crop selects the same rectangle at that scale (a `batch_drive` `take_screenshot` step takes it too; `save_screenshot` does not).

  `path` and `options {overwrite, quality}` keep the shot as a file, PNG or WebP (below).
- **A larger capture (`scale`):** above 1, the bridge sets the root Window's size to that many times its size, waits a drawn frame, grabs, restores, and waits up to 30 process frames for the restore. The window visibly resizes for a moment and the game gets two `size_changed` events. Saving so large a PNG can take seconds, so such a call waits up to 60 s for the game in place of 10 s.

  The result adds `scale` (the scale reached, two decimals; `window` and `viewport` stay the sizes before the window grew) and a `warning` when the window grew less than asked (`the window could only grow to <W>x<H>, not <w>x<h>, so the capture is <s>x, not <scale>x`) or did not return (`the window did not return to <W>x<H>; it is <w>x<h>`).

  Refused: `scale must be 1 to 4; got <x>.`; `scale needs the project's stretch mode canvas_items (it is <mode>): any other mode re-lays out the game or adds no detail; relaunch with --resolution instead`; `scale needs a windowed, not maximized or fullscreen, window: Windows does not resize it; relaunch with --resolution instead`; `scale is refused while the run records: the resize would be in the clip`. A headless game gets the headless refusal first. The engine facts are in DECISIONS.md.
- **Edges:** the crop is in viewport coordinates (see Rules); a letterboxed window crops the same content, and a crop wholly outside the viewport fails as "the crop (x, y, w, h) lies outside the (W, H) viewport". `path_only` saves context when only the file matters. To keep the shot as a project file (a tracked picture), use `save_screenshot`: this tool writes only under the ignored `.godot/` and, with `path`, into a `.tmp` folder.

  `path` (relative, `res://` or absolute, ending in `.png` or `.webp`; a relative path whose first folder is `.tmp` is taken from the project's git checkout, any other from the project folder) also copies the still to that file, which only the checkout's `.tmp` folder or the main checkout's `.tmp` folder accepts.

  It is checked as `save_screenshot` checks its path (the places below, links followed, missing folders created), then held to the two `.tmp` folders as written and by the final path of its deepest existing folder, before the shot is taken and again right before the write.

  A `.tmp` folder that is itself a junction leading elsewhere is refused, and `res://` stays in the project, so it fits only a project inside a `.tmp` folder.

  A path elsewhere is refused with "path on take_screenshot writes only into the checkout's or the main checkout's .tmp folder; use save_screenshot to write a still elsewhere in the project", and one for a project in no git checkout with "<path> is refused: take_screenshot writes only into a git checkout's .tmp folder, and <project> is in no git checkout". The result's `path` is then that file and `capturePath` the PNG under `.godot/godot-mcp/screenshots/`, beside which any preview stays.

  **PNG or WebP:** the path's ending, in any letter case, picks the format, here and on `save_screenshot`. A `.webp` is lossless unless `options.quality` (a whole number 0 to 100, 80 a common choice) makes it lossy. The game's engine encodes it beside the PNG capture, so `capturePath`, the preview and the returned image stay PNG, and `crop_screenshot`, which reads only PNGs, crops `capturePath`.

  Encoding runs on the game's main thread, and such a call waits up to 60 s for it in place of 10 s. An encode that fails fails the call and writes no file: `encoding the WebP failed: the image is <w>x<h>, and WebP takes at most 16383 pixels a side`, else `encoding the WebP failed; see get_errors`.

  Refused before the shot: `path must end in .png or .webp: <path>`, `options.quality must be 0 to 100; got <n>.` and `options.quality applies to a path ending in .webp only` (a `.png` path, or none). `wait_for`, `capture_frames`, `crop_screenshot`, scratch shots and baselines write PNG only.

  An existing file is refused ("<path> exists; pass options.overwrite true to replace it") unless `options.overwrite` is true. `scale` works beside `path`: the result then carries `scale` and any `warning` with `path` and `capturePath`. A `batch_drive` `take_screenshot` step with `path` is refused.

  The capture is the root viewport's texture with every visible popup and tooltip on it: embedded ones (Godot's default) are in the texture, and in a project that sets `display/window/subwindows/embed_subwindows=false`, where each is its own OS window, they are pasted where the window shows them, at any stretch mode and window size. Every capture (baselines, frame steps, `wait_for`, `preview_scene`) does the same.
- **A headless game:** a game started with `--headless` (a `run_scratches` session, or one the user attached) draws no frames, so this tool fails with "a headless game draws no frames, so there is nothing to capture; read state with get_game_state, get_ui_elements or run_script, or run the scene windowed." No engine error reaches `get_errors` and nothing is awaited. `save_screenshot`, `save_screenshot_baseline`, `compare_screenshot` and `capture_frames` fail the same way.
- **A before/after pair:** a game that animates (a flickering light, a moving sprite) draws a different frame each time, so two shots of one state differ outside the region under test. Pause it first: `frame_control {action: "pause"}`, shoot, make the change (`set_property`), shoot again, then `frame_control {action: "resume"}`. A paused game still draws a fresh frame for each shot, since the capture waits for the next `RenderingServer.frame_post_draw`.

  Pausing does not stop everything: a shader's `TIME` is "affected by time_scale but not by pausing" ([CanvasItem shaders](https://docs.godotengine.org/en/4.7/tutorials/shaders/shader_reference/canvas_item_shader.html)), and a node whose process mode is Always keeps processing ("Paused or not, this node will process", [Pausing games](https://docs.godotengine.org/en/4.7/tutorials/scripting/pausing_games.html)), so crop those out.

### `save_screenshot`

- **Does:** `take_screenshot`'s capture, written to `path`, a file in the project (such as a tracked picture), in the git checkout holding it or in the main checkout's `.tmp` folder (the places below), in one call. Returns `take_screenshot`'s result (`window`, `viewport` and `warning` included) with `path` the named file and `capturePath` the copy under `.godot/godot-mcp/screenshots/`, beside which any preview stays, plus the image unless `responseMode` is `path_only`.
- **Use:** `path` (relative, `res://` or absolute; a relative path starting `.tmp/` is taken from the checkout, any other from the project folder); `crop` as `take_screenshot`'s; `options {overwrite, quality, responseMode, previewMaxWidth}`, the last two as `take_screenshot`'s `responseMode` and `previewMaxWidth`, and `quality` as its `options.quality`, for a `.webp` path. Missing folders are created; a save that fails removes the ones it made, and names one it could not remove.
- **Edges:** `path` must end in `.png` or `.webp`, which picks the format, and lie in one of the places below, after every link on the way is followed; it is checked before the shot is taken and again right before the write.

  The places: the project; the project's git checkout, as a whole tree when it tracks `<project>/project.godot` and otherwise only its `.tmp` folder; and, when the project is in a linked worktree that the main checkout lists, the main checkout's `.tmp` folder only. `res://` stays project-only. The places come from git (`rev-parse --show-toplevel`, `ls-files`, `worktree list`), so a folder that merely holds a `.git` entry is not a checkout.

  Never inside a `.git` folder (any case, with a trailing `.` or space), and never under a `.godot` folder outside a `.tmp` folder, wherever in the checkout: `docs/.godot/x.png` is refused, `.tmp/.godot/x.png` is accepted.

  An existing file is refused unless `options.overwrite` is true. The write goes to a temporary `.godot-mcp-<random>.tmp` beside the destination, which is then moved over the destination's folder entry: a symlink or hard link there is replaced, never written through, and a temporary left by a failure is deleted.

  The refusals read "path must end in .png or .webp: <path>" and "path <path> resolves outside the project <project root>, its checkout <checkout> and the main checkout's .tmp folder <main>\.tmp; save inside one of them".

  In the second, clauses that do not apply are dropped: two places read "…; save inside either", and no checkout above the project, or a `res://` path, reads "path <path> resolves outside the project <project root>; save inside the project"; a checkout that does not track the project reads "the checkout's .tmp folder <checkout>\.tmp (the checkout <checkout> does not track <project root>\project.godot, so only its .tmp folder is open)" in its place.

  The refusals also read "path <path> is inside a .git folder, which git owns; save outside it", "path <path> is under .godot/, which the editor owns; pick a tracked folder", "path <path> is relative to a drive's current folder or the current drive's root; give a full path, one relative to the project folder, or one starting .tmp/ for the checkout's .tmp folder" (`X:shot.png`, `\shot.png`).

  Two more read "path <path> names the Windows device <NAME>; pick another file name" (`NUL.png`, `COM1.png`) and "<path> exists; pass options.overwrite true to replace it".

  A failed copy reads "saving the screenshot to <full path> failed: <message>", and a capture reported from outside the session's screenshots folder "the capture <capture> is not under the session's screenshots folder <folder>; it is not copied".

  A link (junction or symlink) on the way is followed hop by hop; every entry from the checkout down (the `.tmp` folder itself included, and the destination when it exists) must finally lead inside a place, and each position reached is held to the `.git` and `.godot` rules; an existing target file that is a link to outside is refused even with `options.overwrite`.

  A `:` after the drive (an NTFS stream) and an 8.3 short name (`GODOT~1`) are refused, as is a `\\?\` path, in every place.

  Those refusals read "path must not contain ':' after the drive: <path>", "path <path> uses a short (8.3) name; use the folder's full name", "path <path> leads through a link to <resolved>, outside <the places, worded as above>" (a project with no checkout: "…, outside the project; save inside the project"; ", inside a .git folder, which git owns; save outside it" or ", under .godot/, which the editor owns; pick a tracked folder" take the place of the outside clause).

  A link whose target is missing or cannot be followed reads "path <path> leads through a link at <link path> whose target <target> does not exist", "path <path> leads through a link at <link path> to the network path <target>; links to network paths are not followed" and "path <path> leads through a link at <link path> that cannot be followed: <message>" (or "…: it passes more than 63 links"; a link whose stored data is damaged reads "<message>" as "the link's reparse data is malformed").

  Links that lead somewhere the rules do not follow read "path <path> leads through a link at <link path> to the volume <target>; links to volumes are not followed" and "path <path> leads through a link at <link path> to <target>, which is not a path on a drive; such links are not followed". A link to a network path also reads "…to the network path <final path>…" when only the final path shows it.

  The network and the final path: "path <path> is on the network drive <X:>; save on a local drive", "the project <project root> is on a network path; named stills and clips are written only on a local drive", "path <path> leads to <reckoned> by Windows' reckoning but to <final> by its links; it is not written" (the walk of the links and Windows' final path disagree).

  A place that cannot be checked is refused, never assumed: "path <path> leads through <position>, whose final path Windows cannot give: <message>" and "the folder <folder> has no final path Windows can give: <message>; named outputs cannot be checked against it".
  On Windows only, a name ending in a space or a dot is refused, since Windows reads it two ways: "path <path> has a folder or file name ending in a space or a dot (<part>); Windows reads such a name two ways, so it is not written" for a name in the path as written, and "path <path> leads through a link to <target>, whose name <part> ends in a space or a dot; Windows reads such a name two ways, so it is not written" for one in a link's stored target. Elsewhere such a name passes.

  When the name is in the folder of an allowed place itself (the project or checkout lies in, or is linked into, such a folder), the refusal names the place: "path <path> lies under <the project|its checkout|its checkout's .tmp folder|the main checkout|the main checkout's .tmp folder> <folder>, whose name <part> ends in a space or a dot; Windows reads such a name two ways, so named stills and clips are not written there". A link whose reparse data names no target is refused as malformed.

  A capture that is not the copy of the session's own is refused too: "the capture <capture> resolves to <final>, not under the session's screenshots folder <folder>; it is not copied" (a link took it elsewhere) and "the capture <capture> has <n> names (hard links); it is not copied".

  It is in the `drive` class beside `save_screenshot_baseline`, not `read`, so an agent that only reads does not gain this power, and `batch_drive` refuses it as a step.

### `crop_screenshot`

- **Does:** cuts a rectangle out of a PNG already captured and enlarges it, to read small text or a detail without another capture. Needs no game, no session and no Godot launch. Returns a text block `{path, width, height, rect}` (`rect` the source rectangle after clipping) then an image/png block of the crop.
- **Use:** `projectPath`, a folder on a local drive; `image`, a PNG on a local drive (absolute or project-relative): a capture, a committed screenshot or any other, tracked by git or not, inside the project's checkout or outside it; `rect {x, y, width, height}` in the PNG's own pixels, not viewport coordinates (a capture can be a pixel short of the window); `scale`, an integer 1 to 8 (1 by default), enlarged nearest-neighbour so pixels stay sharp; `options {path, overwrite}`, where to write the crop instead of beside the source (see Edges).
- **Edges:** the crop is written as `<stem>-crop-<n>.png`, `n` the first free number from 1, named after the stem of the name the caller passed (a link `shot.png` leading to `secret.png` crops as `shot-crop-1.png`, never after its target); it never replaces a file or a folder of that name, and a writer that takes that `n` meanwhile moves this one to the next, up to 100 tries. The source is never changed.

  Where it lands: beside the source when that is an untracked file under the project's `.godot/godot-mcp/` or in the `.tmp` folder of the project's checkout or main checkout (the main checkout's only for a source outside the project's own checkout), with no `.git` file or folder and no name ending in a space or a dot in its folder or the folders above it below that root, and git saying it does not track it.

  Any other source (tracked, outside those folders, or in a folder with a `.git` of its own) is cropped into the checkout's `.tmp`, made if missing. A project in no checkout, or a checkout whose `.tmp` is a link, uses `<project>/.godot/godot-mcp/screenshots/` instead (made if missing; refused when it or a folder on its way is a link). When git cannot answer, a source is cropped beside only for a project in no checkout, under `.godot/godot-mcp/`.

  `options.path` writes the crop to that file instead: a `.png` in the `.tmp` folder of the project's checkout or main checkout, under the rule `take_screenshot`'s `options.path` follows (a relative path starting `.tmp/` is taken from the checkout), with an existing file replaced only when `options.overwrite` is true. The result's `path` is that file's full path; the image block and the rest of the result are unchanged. The path is checked before the source is read. Refusals: "options.path on crop_screenshot writes only into the checkout's or the main checkout's .tmp folder", "path must end in .png: <path>", "<path> exists; pass options.overwrite true to replace it" and "saving the crop to <path> failed: <reason>".

  A `rect` partly outside the image is clipped to it. One wholly outside is refused: "rect <x>,<y> <width>x<height> lies wholly outside <path>, which is <w>x<h>". An output edge over 4096 px is refused: "the crop would be <W>x<H>; crop_screenshot writes at most 4096 px on an edge, so use a smaller rect or scale".

  The path is checked before any I/O, and only a drive-letter path is read: a drive-relative (`X:a.png`) or root-relative (`\a.png`) path, a UNC, `\\?\`, `\\.\` or `\??\` spelling, a `:` after the drive (an alternate stream), a device name (`NUL.png`) and a mapped network drive are refused, "<label> <given> is not a path on a local drive; crop_screenshot takes only a full path that begins with a drive letter, never a network, device or \\?\ path".

  The path is then walked component by component without following links: a link is followed only when its target is a path on a local drive (a link to a network path, a volume or a name ending in a space or a dot is refused), at most 63 links, and the file opened must be the one walked ("changed while it was read").

  A name is never resolved through a network redirector, and a refusal names the path the caller gave and the link's own location ("leads to a network path"), never where a link leads.

  `projectPath` is walked and checked the same way before anything touches it, must be a folder, and is refused when its final path is not on a local drive: "projectPath <given> does not finally lie on a local drive; crop_screenshot works only there".

  The crop is written only below the project's `.godot/godot-mcp/` or the checkout's or main checkout's `.tmp`, never through a link and never under a `.git` folder; a PNG saved as a file named `<checkout>\.tmp` is refused. A checkout whose final path does not hold the project (git's `core.worktree` pointing elsewhere) is taken as no checkout.

  git runs only in the project, the checkout and the main checkout, never for a source outside them, and never in a folder below the checkout's root that holds a `.git` of its own.

  git's own repository layout (a `.git` file or link in the project or a folder above it, `commondir`, `core.worktree`, config includes, the worktree locations `git worktree list` gives) is trusted as the user's configuration, and git runs in the project before that layout is checked, so a repository configured to point at a network share is contacted.

  A folder reads "<full> is a folder, not a PNG", a missing file "<full> does not exist", and a file over 1074790400 bytes is refused. A file whose first 8 bytes are not the PNG signature is refused before it is read whole.

  It reads every PNG format, greyscale, palette, 16-bit and interlaced images included, and writes the crop as 8-bit RGB, or RGBA when the image stores alpha or a transparent colour (`tRNS`). A 16-bit sample is rounded to 8 bits, and gamma and colour-profile chunks are ignored.

  A damaged PNG, or one wider or taller than Godot's 16384 px edge, is refused with "crop_screenshot reads PNGs of up to 16384 px a side; <path> is <what it is>", as is a 16-bit image too large to hold in memory ("a PNG of <w>x<h> at 16 bits, too large to read").

  Other refusals: "scale must be 1 to 8; got <scale>" and "rect width and height must be at least 1; got <w>x<h>"; off Windows, "crop_screenshot runs only on Windows, where its link and network checks are made". It is in the `read` class and `readOnly`: it writes only its crop, in one of those folders, or at `options.path` in a `.tmp` folder.

### `get_ui_elements`

- **Does:** lists the game's Controls depth first: path, name, class, `rect` in root-viewport coordinates, visible, and where they apply `text`, `disabled` and `tooltip`.

  The `rect` is the bounding box of the Control's rect carried out through every `SubViewportContainer`, embedded window, CanvasLayer, Camera2D and rotation as an input tool's aim is, so its centre is where a click on it lands (`aimedAt`); a Control in the root viewport with no rotation or canvas offset reports its global rect.

  `text` is the text the Control shows, the one a `{text}` target matches: a Button's (CheckBox, OptionButton and MenuButton included), a Label's and a LinkButton's translated text (an `uppercase` Label upper-cased), a LineEdit's placeholder while it is empty (a `secret` one's secret character, once per character), a RichTextLabel's text without BBCode.

  An `ItemList`, `TabBar`, `TabContainer` (on its own entry) and `Tree` add `items`, the texts an `item` target matches: `{index, text, hidden?: true, disabled?: true}` for a flat list or tab bar (every entry `hidden` when its drawing list is not visible, a `TabContainer` with `tabs_visible` off included), `{path, text}` for each Tree item an `item.path` can reach (none hidden or under a collapsed item), at most 50, with `itemsTotal` beyond.

  A listed path or text can still be ambiguous to an item target when a hidden or collapsed item shares it. A RichTextLabel's tooltip spans are not listed: finding them samples the label pixel by pixel, which `item` does on demand.
- **Use:** before any click, to find a target by path or by the text it shows; `filter` keeps one engine class and its subclasses (`BaseButton`); `visibleOnly` (default true) skips hidden subtrees; `offset` and `limit` (1 to 500, default 100) page.
- **Edges:** Controls only; `get_scene_tree` lists every node. An `AcceptDialog` (a `ConfirmationDialog` included) lists the buttons of its own button bar (OK, Cancel, and added ones such as "Reload from disk" in the editor's disk-changed dialog), so `{text}` targets and `wait_for {text}` reach them; no other Control's internal children (scroll bars, popups) are listed.

  4.8: in 4.8.0 the `title` of an `AcceptDialog`, a `ConfirmationDialog` or a `FileDialog` reads `""` unless the game set it, though the window shows one (GH-105550; 4.8-stable `scene/gui/dialogs.cpp` L503, L534, `scene/main/window.cpp` L355-370).

  So `inspect_node`, an expression or C#'s `Title` gives `""`, and a `wait_for` on the `title` property never meets the shown words. Match the dialog by its node (`exists`, or its `visible`), an `AcceptDialog`'s `dialog_text`, or a button's text.

### `preview_scene`

- **Does:** starts the project quiet on one scene in its own short-lived session, pauses it before the scene's first frame, waits two drawn frames, screenshots it and stops: `{scene, path, width, height, window, viewport, warning?, previewPath?, cameraAdded, prep, errors?}` and the image, `window` and `viewport` as `take_screenshot` gives them, in every response mode.
- **Use:** after a headless scene edit, to see the result. `projectPath`, `scene` (any file inside the project that a loader of the project reads as a scene, a custom loader's extension included: it is passed as `--scene`; a file Godot cannot load as a scene fails at launch with Godot's own `Failed loading scene` line), `options {resolution, prepare}` (`resolution` as `WIDTHxHEIGHT`, given exactly as `run_project`'s `--resolution` is), `responseMode`, `previewMaxWidth`.
- **Edges:** the bridge of an editor session (`run_editor`) refuses it: `preview_scene does not run in an editor session.` The quiet and pad settings come from the folder's non-scratch sessions, else its arm, else quiet with live pads, never from a `run_scratches` session. The scene's `_ready` and the project's autoloads still run; when one changes scenes, the result's `scene` says what was shown.

  An import its prep finds due can be refused by [the .csproj version check](#the-csproj-version-check).

  A 3D scene with no current camera gets a temporary one framing its visible geometry (`cameraAdded: true`).

  `warning` appears when the capture's size differs from the window's: the project's or the scene's stretch settings draw the game at another size (letterbox bars under aspect `keep`, the base size under stretch mode `viewport`), so coordinates read off the capture are the capture's. `options.resolution` still sizes the window as asked, sizes larger than the screen included; a scene can set `content_scale_aspect` at runtime, so `project.godot` alone does not say what the capture will be.

  The scene's ending is checked case-sensitively. Prep, launch and capture share 60 s of load-adjusted time. It cannot run inside `batch_drive`.

### See why something is not drawn

There is no tool for it: Godot's own debug drawing answers, through tools that exist.

- **Launch flags:** `--debug-collisions` draws collision shapes, `--debug-paths` paths, `--debug-navigation` navigation and `--debug-avoidance` avoidance, and `--debug-canvas-item-redraw` flashes what redraws in low-processor mode.

  Pass them as `run_project {engineArgs: ["--debug-collisions"]}`, or keep them in a `godot-mcp.json` preset (see "Project profiles") and launch with `options.preset`: `"presets": {"collisions": {"engineArgs": ["--debug-collisions"], "description": "collision shapes drawn"}}` draws what the flag does.

  With the flag at launch, a shape added after the game started draws too. The class reference says the SceneTree's hints are "not designed to be changed at run-time", and `set_property` cannot reach them (`Node '/root' has no property 'debug_collisions_hint'.`), so to show shapes already in the scene, `stop_project` then `run_project` with the flag. A `run_script` that sets `get_tree().debug_collisions_hint = true` draws only the shapes added after it, not those already in the tree.
- **Draw modes:** `set_property {node: "/root", property: "debug_draw", value: 3}` sets the root viewport's `Viewport.debug_draw`: 1 unshaded, 2 lighting, 3 overdraw, 4 wireframe, 5 normal buffer, and 0 puts it back (`inspect_node` reads it). They act on 3D only: a 2D scene does not change under any value or renderer.

  Overdraw draws the meshes dark and translucent on a black clear colour, with the 2D controls unchanged, and replaces every material, custom shaders included.

  Normal buffer needs Forward+: under Compatibility it falls back to the normal draw, and `engineArgs: ["--rendering-method", "forward_plus"]` tries it on a Compatibility project. Wireframe under Compatibility draws meshes normally, not nothing, unless the game calls `RenderingServer.set_debug_generate_wireframes(true)` before its meshes load.

  Unshaded under Compatibility sticks: after `debug_draw` is set back to 0 the meshes stay unshaded, and only a restart draws them normally. Forward+ restores fully, and so does overdraw under Compatibility.
- **A node with no point on screen:** an input tool's world aim says why, with its refusals for a node off-screen, behind the camera, with no current camera or hidden (see "Drive input"); `hover` reports the point and moves the pointer.
- **Baselines:** a full-screen baseline taken in one draw mode fails in another, since overdraw and normal buffer change the clear colour (about 84% of a 3D frame); crop the baseline to a 2D region and it is unaffected.
- **Cost:** `--debug-collisions` draws every shape every frame, which can move a watch's `frame_ms`; a quiet run's 60 fps cap hides it (one shape read 16.66 ms with and without), so measure it on an uncapped run.

## Scratch scenes

### `run_scratches`

- **Does:** plays each scratch scene in its own fresh game session, headless or, with `options.windowed`, in a hidden, off-screen window, `parallel` at a time (default one after another), walking its steps itself, and gives each a verdict. The result's shape:

  ```
  {passed, green, red, known, noSteps, killed, listed?, timeScale?,
   prep: {build, buildMs?, buildLog?, buildGate?, import, importMs?, importLog?, importGate?, note?},
   scenes: [{scene, verdict, steps: {played, total}, selected?, setup?, batch?, batches?, stepList?,
             pace, paceReason?, timeScale?, seconds, session, log?,
             failedAt?: {index, name, error, status, pattern?: {pattern, reason?}},
             failures?: [{index, name, error}], alone?, aloneFailedAt?,
             details?: [{index, name, ok, gameMs?, until?: {met, gameMs, elapsedMs, frames}, status,
                         screenshot?, window?, viewport?, error?, errors?: [{message, file, line, count?}],
                         errorsOmitted?, errorsAfterCut?, lines?, cut?}],
             detailsOmitted?,
             exit: {code, leaked?, lines?, error?, killed?, killReason?, warning?, missing?}, known?}],
   full?, cut?}
  ```

  A scratch scene's root implements the **scratch protocol**: `PlayStep(int)`, `GetStepCount()`, `GetStepName(int)` and `GetStatus()`. Per step the server calls `PlayStep`, waits the scene's **pace** in game time (`wait_for {gameMs}`), then reads `GetStatus()` (its second line is `status`, or the text whole when it has one line).

  Outside `run_scratches`, `PlayStep` called with one String argument on a node that has `GetStepCount` and `GetStepName` plays the step whose `GetStepName` equals that String exactly (ordinal, case-sensitive), so a windowed look plays a step by the name `run_scratches` reports. The names are read from the game on every call; a String is always a name, so a step named `"7"` is reached by name, and an int is still an index.

  It holds for `call_method`, every `options.call` (`capture_frames`, `watch`, `wait_for`, `then.call` included, and the `{tool: "PlayStep", args}` form), `call_game_tool` and `batch_drive`'s steps; a node without `GetStepName` is called as before.

  A game tool's `PlayStep` takes a name when its method is named `PlayStep`, takes one `int` or `long`, and `args` holds that one parameter as a string. A name matching no step is refused with `PlayStep "<name>" matches no step; its steps are 0: a, 1: b` (`it has no steps` for an empty list), and one matching several with `PlayStep "<name>" names N steps (i, j); call it by index`.

  A lookup that cannot read the names refuses too, ahead of those: `PlayStep "<name>": reading its step names raised: <first error>` when `GetStepCount` or `GetStepName` raised an error, `PlayStep "<name>": GetStepCount returned <value>, not a step count`, and `PlayStep "<name>": GetStepName(<index>) returned <value>, not a name`, the value written as a GDScript value (`null`, `"text"`).

  With `options.timeScale` N the game runs N times faster, so a pace of p s of game time takes p / N s of wall time. The pace itself stays game time, except the wait after the last played step, which is measured from that step's cut and lasts the longer of that step's pace in game time and in wall time.

  Above scale 1 that is the pace in wall time, so the exit leak check gets the wall time a 1x run gives it; at 1 and below it is the pace in game time.

  A scene that needs a different wait sets its last step's pace, or `exitHold` in its pace object, which replaces that step's pace for this wait and counts the same way.

  The top-level `timeScale` is in the result when the call's scale is not 1, and a scene whose profile pace opted out carries its own `timeScale: 1`, a refused or killed scene too.

  A step's until that counts frames or physics ticks (`frames`, `settled`) sees N times fewer frames per second of game time at scale N, and at a high N one frame's delta can exceed a short span it counts: such a scene may need a longer span or the opt-out.

  A game that sets `Engine.time_scale` itself (an autoload, a scene) overrides the launch's scale, and the divided kill bound then cuts its long steps short with the "clock ran only" message below: such a scene should opt out with `"timeScale": 1` in its profile pace.

  A root that also has a public `GetStepUntil(i)` (C# or GDScript; an optional fifth method, found by `has_method`) gives each step a `wait_for` condition, as `{node, property, equals}` or `{expression}` would be written (an empty dictionary, or null, for a paced step, which plays as above).

  Such a step is played inside one `wait_for` on that condition with `PlayStep(i)` as the wait's `options.call`, so the wait's clock starts in `PlayStep`'s frame and ends when the condition holds, whatever the step's pace: the pace is ignored.

  A hang guard of 15 s of load-adjusted time (longer when the profile's `scratch.pace` gives the step or its scene a `guard`, below) fails the step as hung when the condition has not held by then. The bridge's own game-time limit on the wait is five times the guard in game time at the scene's time scale, so a loaded machine or a time scale above 1 never reaches it before the guard. Then `GetStatus()` is read as usual.

  The server reads `GetStepUntil(i)` once for each played step before the first step plays, before the scene's clock starts, and keeps the answer.

  A read that fails or logs an error is not kept and is read again when that step plays, and the errors and output of such an early read go to stderr as warnings.

  The step's own read at its play fails it at its own index when it logs the error again. An error the early read logged that the step's own read does not log again (one from another thread or a timer, say) is kept for that step and fails it too, listed in its `details[n].errors` and as `failedAt.error` when the step has no other failure.

  A `state` condition on a C# node is read through the C# helper, as `wait_for` reads one.

  A root may also have a public `GetStepHidden(i)` (optional, found by `has_method`): true marks step i hidden, false or null leaves it shown, and any other answer refuses the scene with `GetStepHidden(<i>) returned <json>, not true or false`. A hidden step keeps its index and plays by index or name like any other.

  A paced step is not waited out: the next `PlayStep` comes one pace after this one, whether or not work it started (an awaited task, a tween, a timer) is still running, with or without `options.keepGoing`. Give such a step a `GetStepUntil` condition on the state that says it is done.

  A step turns red only on a call error, an error-feed entry (`push_error`, `GD.PushError`, an exception `PlayStep` throws) or a line the scene's patterns match: `GetStatus()` text and a `printerr` or `GD.PrintErr` line never do, so a scene reports a step's failure with `push_error`.

  A step's until takes `equals: null` and `match` as `wait_for` does (a property or state key that is present and null; prefix or contains on a string `equals`), and `edge: true` (`false` sends nothing) as `wait_for`'s `options.edge`, so the until is met only on a rise. An `edge` that is not `true` or `false` is red (`GetStepUntil(<i>) returned edge "yes", not true or false`), and one on a kind `wait_for` refuses it for is refused with its text. A condition that never holds before the hang guard, one `wait_for` refuses (`options.call` included: no node, no method, bad arguments), and an answer that is not a `wait_for` condition are each red and stop the scene, even with `options.keepGoing`, since the next `PlayStep` would start on a step still running.

  An error the scene logs inside `PlayStep` does not cancel the wait: the step is red on that error, its until still runs, and `keepGoing` plays on once it is met; an unmet until whose step logged an error fails with that error.

  The step's detail carries `until {met, gameMs, elapsedMs, frames}` in place of `gameMs`: `gameMs` the game time from `PlayStep`'s frame to the met or limit frame, `elapsedMs` and `frames` as `wait_for` reports them. A step whose until's wait gave no figures (refused, or failed) carries `untilRan: false` and no `gameMs`, so `gameMs` alone always means a paced step.

  The errors read `step <i> '<name>': its until hung at its guard of 15 s of load-adjusted time (its condition never held); check the condition GetStepUntil gives` (a step with a `guard` names it: `its guard of <guard> s`), `step <i> '<name>': its until was refused: <why>`, `GetStepUntil(<i>) returned <value>, not a wait_for condition`.

  The unmet-until errors read `step <i> '<name>': its until was not met within 15 s: the game's clock stood still (is it paused?)` (the wait ended with no game time played), `step <i> '<name>': its until was not met within 15 s: the game's clock ran only <ran> of <guard game ms> game ms (paused partway, or slowed by a time scale or a starved game)` (under half the guard's game time played, but some).

  The until's wait failing reads `step <i> '<name>': its until's wait failed: <message>` (the connection or session failed).

  An until's wait refused because Godot refused `PlayStep`'s own callv reads as its feed entry, `<message> (<file>:<line>)`, as a paced step's does; a `PlayStep` that throws or logs an error inside does not refuse.

  A step's shot condition (`GetStepShotUntil`, with `options.capture`) has the same two wait errors, `step <i> '<name>': its shot condition's wait was refused: <why>` and `step <i> '<name>': its shot condition's wait failed: <message>`, and a refusal from Godot refusing `PlayStep`'s own callv reads as its feed entry too; a shot condition that never holds is a warning, not an error (see `capture` below).

  On a step with an until the shot condition rides the until's own wait, so the bridge's refusal of it is the shot's failure, not a red step: `GetStepShotUntil(<i>) was refused: <why>`.

  A step fails on an error from the call, an engine error, `push_error` or C# exception in the error feed in the step's window (never a text search), or a stdout or stderr line in the step's window matching one of the project's `scratch.patterns`; the scene stops at the first failed step unless `options.keepGoing`.

  A step's window ends at its pace's end in game time, however long the server takes to hear of it. A paced step's pace starts in `PlayStep`'s own frame (the step is one `wait_for` whose call is `PlayStep`), and the step owns every stdout or stderr line, and every error, the game printed or raised up to its last wait's end in game time: the wait's last check, met or not, which falls at `process_frame`, after the frame's physics steps and before its nodes' `_process`, timers and tweens.

  A timer that fires in the frame the clock crosses the pace therefore belongs to the next step. A shot met before the pace still ends the step at the pace; a shot step's window ends one frame later than a paced step's, since its clock is read after the frame's draw.

  Whatever the runner's own calls between steps print or raise (`GetStatus`, the shot, the next step's `GetStepUntil` read) belongs to the next step, or to the exit after the last step: a `push_error` in `GetStatus` fails the next step, or the exit.

  A step that stops the walk also lists the errors raised after its cut, as `errorsAfterCut` in its details, since no later step takes them; they are shown only, and its `error` stays its own stop reason. A line or error from another thread in the very instant the window ends may fall on either side (unspecified).

  The bridge ends the window itself: as the wait ends it prints the `[godot-mcp] scratch … end <nonce>` line to stdout and stderr and marks its error feed (`wait_for`'s `endMarker`, `endMarkerAtGameMs` and `pacedStep` params and `endMarked` result, which the runner alone sends and the MCP tool's schema never offers).

  When the wait fails, or the game closes inside it, the window falls back to a marker the runner has the game print afterwards and takes every error so far, and the server logs `scratch: step <n> window fell back to the runner's marker: the bridge did not end the wait` (or `…: the feed has no mark <marker>`; `pace` in place of `step <n>` for the exit's window) to stderr.

  A paced `PlayStep` that fails as a call reads `PlayStep failed: The bridge refused 'call_method': <why>`; a `PlayStep` that returns a coroutine is not awaited before its pace starts, as an until step's never was. A paced step's wait runs on a paused tree, so its `PlayStep` may unpause it; a tree its `PlayStep` leaves paused fails the step as a clock that stood still (`wait_for <ms> game ms was not met within <s> s: the game's clock stood still (is it paused?)`).

  A paced step whose clock ran only part of the pace reads `…: the game's clock ran only <ran> of them (paused partway, or slowed by a time scale or a starved game)`.

  `failedAt` is the first failed step and `failures` lists every failed step in order (`index`, `name`, `error`; one entry without `keepGoing`), both absent for a scene with no failed step, and each failed step in `details` carries its `error`.

  A killed scene's `failedAt` names the step the kill cut off, also the last entry of `failures`. After the last step and that step's pace once more, counted in game time from that step's cut so the last step's status call, shot and window round trips never stretch it (or the scene's `exitHold`; the longer of its game time and wall time), the game is stopped gracefully and its stderr read for the leak line (`N ObjectDB instances were leaked at exit`).

  A scene must also print each line the profile expects of it (`scratch.expect` and `scratch.expectFor`, below).

  Every line of its output, from the launch through the steps to the exit, is searched, and `exit.missing` lists one entry per pattern no line matched, as "`<pattern>` never appeared in the scene's output (<reason>)", followed by `; <n> output lines were dropped, so it may have been printed` when the output buffer dropped lines and `; it took over 1 s on a line, so simplify it` when the pattern timed out on one (a timeout counts as no match on that line).

  `exit.missing` is absent when every expected line appeared, when the scene expects none and when it was not checked. A scene whose steps are all green but whose `exit.missing` is listed is `red` with no `failedAt`; a red step keeps its `failedAt` and `exit.missing` is still listed. A killed, refused, boot-red or `no-steps` scene, and one `options.steps` plays only part of, is not checked.

  Verdicts: `green` (every step clean, exit 0, no leak, every expected line printed), `red`, `no-steps` (`GetStepCount()` is 0; red at index -1 under `options.steps`), `known` (a `known` scene that went red, or that played only some steps, all green), `known-now-green` (every step played and green; counts as red until its `known` entry goes), `killed` (past its ceiling or stuck), `listed` (an `options.listSteps` scene, booted and read with no step played; `listed` counts them, left out at 0).

  `passed` is true when nothing is red or killed. `details` comes for a red or killed scene, or for every scene with `options.details`, and lists every played step as `{index, name, ok, gameMs?, until?, status}` (`gameMs` the pace, or for a step played on an until `until` in its place); only a failing step carries `error`, `errors` and `lines`, and `options.details: true` or `"full"` adds those for the green steps too, and keeps their `[scratch]` notes (a failing step keeps its own always).

  `options.details` is `true`, `"full"` (the same), `"compact"` or `false` (left out is the same); anything else is refused with `details is <raw JSON>; it must be true, "full" or "compact".`

  `"compact"` lists every played step of every scene too, but a green step as one string, `{index} ok {name}[ {gameMs}ms][ until met|unmet {ms}ms][ | {status / notes}]`, the step's `status` (left out when empty or the same as its name) then its `[scratch]` notes, joined by ` / `, cut at `options.detailChars` and ending `… (+N chars)` when cut; a failing or killed step keeps its object.

  With `only: "red"` the compact green lines are dropped.

  A step's `errors` are folded by message, file and line into `{message, file, line, count?}` entries as `get_errors` reports them (`count` only above 1); distinct entries past the cap are counted in `errorsOmitted`, which also counts errors the size budget dropped.

  Without `options.details` a failing step carries its `error` cut at 500 characters, at most 3 `errors` (messages cut at 500) and 5 `lines` then `… N more`, within 1500 characters. With `options.details: true` or `"full"` each step gets 20 `errors` (messages cut at 2000), 20 `lines` and 4000 characters.

  Past its budget a step drops lines, then `errors` from the end, and ends with a `cut` note naming the session whose `get_debug_output` holds the full log; the first `errors` entry is always kept, and `cut` is set only when something was dropped. `failures[].error` is cut at 200 characters without full `options.details` and 500 with; `failedAt.error` and a step's `error` are cut at 500.

  A step's `status`, `failedAt.status` and each of its `lines` are cut at `options.detailChars` (1 to 20000, default 500; anything else is refused with "options.detailChars must be at least 1 and at most 20000; got <n>."), and above 500 each step's character budget (4000 with full `options.details`, 1500 without) grows by the extra characters, the `cut` note naming the grown budget.

  The failures index and the error messages keep their cuts. The limit is taken when the call runs, and a background run's stored result keeps it.

  The lines a scene's run reads are themselves cut at the larger of 1000 and `options.detailChars`, so with the default the `lines` patterns, the exit lines and the launch and pace lines see no more than their first 1000 characters, and a call with `detailChars` above 1000 sees, matches and can return lines up to that length.

  A result (or a `scratch_status` status) over 20000 characters is shrunk: scenes' `details` are replaced by `detailsOmitted: <count>` (the steps left out), green scenes first, each pass from the last scene to the first, until it fits. The result then carries `full: <path>` and `cut: "the result ran to {n} characters, past 20000; {k} scenes' steps are left out here; the whole result is in {path}"`.

  A foreground `run_scratches` writes the whole result to `<project>/.godot/godot-mcp/scratch-result-{UTC yyyyMMdd-HHmmss}-{4 hex}.json` (the newest 20 are kept), unpruned even under `only: "red"`. `scratch_status` names the run's status file, `<project>/.godot/godot-mcp/scratch-<runId>.json`, as its `full` when that file holds the result, and otherwise writes the result to a `scratch-result` file as above; a status without a result is unchanged.

  A whole result that cannot be written still comes back capped, without `full`, its `cut` ending `the whole result could not be written to {path}: {message}`.

  **From a terminal:** this command runs the same runner on the same `godot-mcp.json`, headless unless `--windowed` is given, and a game repo calls it through the installed launcher as it does `--sweep-agents`:

  ```
  godot-mcp --run-scratches <projectPath> [--scene <name-or-res-path>]... [--pace <seconds>] [--time-scale <x>]
    [--keep-going] [--parallel <n>] [--prepare <mode>] [--details <full|compact>] [--only red]
    [--user-arg <arg>]... [--engine-arg <arg>]... [--json] [--windowed] [--audible]
    [--user-data <real|scratch|seed=<folder>>] [--steps <token>]...
    [--ceiling <scene>[#<batch>]=<seconds|derived>]... [--memory-ceiling <scene>=<megabytes>]...
    [--batch <scene>=<token>[,<token>]]... [--capture [--capture-step <token>]...]
  ```

  Each option is the `options` key of the same name, and a name the command does not take is refused; `background` and `watch` are the tool's only. The run's session is `cli-<pid>`.

  `--windowed` and `--audible` set `options.windowed` and `options.audible` to true.

  `--user-data real`, `--user-data scratch` and `--user-data seed=<folder>` set `options.userData` to `"real"`, `"scratch"` and `{"seed": "<folder>"}` (the folder is everything after the first `=`), so a run picks its `user://` without editing `godot-mcp.json` (`real` keeps what a scratch writes there; a scratch one is deleted when its scene's game ends); any other value is refused as `godot-mcp: --user-data takes real, scratch or seed=<folder>, not '<value>'.`, exit 2.

  Each `--steps` adds one token to `options.steps` in its list form, so the same steps play in every scene.

  Each `--batch <scene>=<token>[,<token>]...` adds one batch to that scene in the map form of `options.steps`, so each batch plays in a fresh game, in the order given, and a scene no `--batch` names plays every step. The value splits at its first `=` and its tokens at `,`, so a step whose name holds a comma is named by its index. `--batch` with `--steps` is refused.

  `--ceiling <scene>=<seconds|derived>` and `--memory-ceiling <scene>=<megabytes>` set that scene's entry in `options.ceilings` and `options.memoryCeilings`, splitting at the last `=`; `derived` is the `null` ceiling.

  `--ceiling <scene>#<batch>=<seconds|derived>` sets one batch (numbered from 0 as the result's `batch` is) and splits the scene from its batch at the last `#`, so `Foo#2#0=5` is batch 0 of `Foo#2`; a scene given twice to either option, or given both with and without a batch, or given batches that do not run from 0 without a gap, is refused.

  A value with no `=`, an empty scene, an amount that is no finite number (or `derived` for `--ceiling`) or an empty token is refused with the form the option takes (`godot-mcp: --ceiling takes <scene>=<seconds|derived> or <scene>#<batch>=<seconds|derived>, not '<value>'.`), exit 2.

  `--capture` sets `options.capture` to `{screenshot: true}`, so every played step is shot, and each `--capture-step` adds one token to `capture.steps`, so only those are. `--capture-step` without `--capture` is refused with `--capture-step needs --capture`. No flag sets `capture.folder`. The command holds no other check: the tool's own refusals, such as `audible` or `capture` without `windowed`, a ceiling out of range or a scene not in the plan, are what it prints.

  Each `--user-arg` adds one element to `options.userArgs` and each `--engine-arg` one to `options.engineArgs`, in order. Their value is the next argument as it stands, even one that begins with `--` (`--user-arg --shadow-quality=Low`), and the tool's own checks refuse what they refuse.

  stdout holds only the result: one `<scene>: <verdict> (<played>/<total> steps, <seconds>s)` line per scene, a red one followed by `  failed at step <index> <name>: <error>` and one `  exit: <text>` line for each missing pattern, error or kill, and a `  shots: <folder>` line for a scene that took a screenshot (the folder of its first one).

  A last `scratch: passed (<green> green, <known> known, <noSteps> no steps)` or `scratch: failed (<green> green, <red> red, <killed> killed, <known> known, <noSteps> no steps)` line follows.

  With `--json` stdout is the tool's JSON instead.

  Logs go to stderr.

  The exit status is 0 when the run passed and 1 when it did not, 2 for a usage error or a call refused before anything launched (`godot-mcp: <message>` on stderr), and 130 on Ctrl+C, after the games are stopped. A load rig can wrap the command: the games it starts are its children.
- **Use:** in place of a project's `Run-Scratches.ps1`.

  `projectPath`, `scenes` (scene names in `scratch.folder`, or `res://` paths of any extension a loader of the project reads as a scene; left out: every `.tscn`, `.scn` or `.xscn` directly in `scratch.folder`, in name order, a name two of them share refused), `options {pace, timeScale, userArgs, engineArgs, ceilings, prepare, details, detailChars, parallel, session, keepGoing, steps, background, only, watch, windowed, capture, userData}`.

  Of the options, `pace` is in seconds (above 0, at most 120) for every step of every scene of this call, step paces of the profile included; a step whose scene gives a `GetStepUntil` condition ignores its pace: it waits for its condition, and fails as hung once 15 s of load-adjusted time pass without it,

  `timeScale` from 0.01 to 100 (default 1; anything else is refused with "options.timeScale must be at least 0.01 and at most 100; got <n>."): each scene's game launches with `--headless --time-scale <n>` (at 1, `--headless` alone), so a pace of p s of game time takes p / timeScale s of wall time and the kill bound scales with it.

  It applies to foreground, background, `steps` and folder runs. A scene whose profile pace entry has `"timeScale": 1` runs at normal speed whatever the option says, and `options.pace` keeps that opt-out.

  `parallel` 1 to 4 (overrides the profile's), `userArgs` appended after the profile's, `engineArgs` (an array of strings) placed on each scene's Godot command line after the runner's own `--headless` and `--time-scale` and the profile's `scratch.engineArgs`, before `--` and the user arguments, `prepare` `auto` (default) or `never`.

  `engineArgs` is checked before any scene runs, each source on its own: it refuses `--display-driver` and `--audio-driver` (Godot keeps the last driver argument it reads, so the scene would open a window or play sound), and a `--resolution` Godot cannot read, with the parser's own refusal plus `It came from <source>.`; a `--resolution` at the end of one source whose value sits in the other is refused as having no value.

  An `engineArgs` entry that, with its surrounding spaces trimmed as Godot trims every argument, equals `--` or `++` (Godot reads both as the separator), or equals or starts with `--headless`, `--time-scale` or `--scratch-auto`, is refused before any scene runs (an `options.engineArgs` null entry is refused too, naming its source).

  The refusal reads "run_scratches sets --headless and --time-scale itself and puts the scene's own arguments after --, so engineArgs cannot hold <arg>; it came from <source>.", the source being `options.engineArgs` or the profile file's path.

  Any other engine argument passes through as given, one that undoes `--headless` included: a later `--display-driver` or `--audio-driver` wins in Godot, so the scene opens a window or plays sound, which is the caller's choice.

  `ceilings {<scene>: seconds | null | [seconds | null, ...]}` gives a scene its own ceiling (see the ceiling paragraph below): a number is for every batch of the scene, `null` is the derived ceiling for every batch (it beats the profile's row), and an array has one entry per batch, each a number or `null`, refused when its length is not the scene's batch count (`ceilings for <scene>: <n> values for <m> batches.`; a scene played whole has one batch).

  Each number is above 0 and at most 3600, in load-adjusted seconds from the scene's first step (its boot is not counted), not scaled by `timeScale`.

  It replaces the ceiling derived from the paces, lower or higher (a value below the paces' sum is allowed), and wins over the profile's `scratch.ceilings` for the same scene; a scene in neither keeps the derived ceiling. One batch's ceiling is the call's array entry, else the call's value for the scene, else the profile's row for the run's mode, else derived. A key naming no scene of the run is refused before any scene runs.
  A value of the wrong kind is refused as `options.ceilings.<scene>[<i>] must be a number of seconds above 0 and at most 3600 or null; got a boolean.` (`a string`, `an array`, `an object` likewise), and `ceilings` itself as `ceilings is a boolean; it must be an object mapping a scene name to a number of seconds, null, or an array of those.`

  `memoryCeilings {<scene>: megabytes}` (at least 64, at most 1048576; 1 MB is 1048576 bytes) bounds a scene's game by its memory: while its steps play, the server reads the game process's private bytes about once a second, and a reading above the ceiling stops the game, the scene `killed`.

  Its `failedAt.error` reads `the scene's game passed its memory ceiling of <N> MB (<M> MB private), set by options.memoryCeilings, so its game was stopped` (`set by the profile's scratch.memoryCeilings` for the profile's).

  It wins over the profile's `scratch.memoryCeilings` for the same scene, a scene in neither has no memory bound, and a key naming no scene of the run is refused before any scene runs. The boot and the exit wait are not watched, only the game's own process is counted (not a child it starts), and a game that reported no process id is played unwatched with the warning `the scene's game reported no process id, so its memory ceiling of <N> MB was not watched`.

  Every scene's entry carries `peakPrivateMb`, the most private memory its game was read at, in whole MB rounded down: the largest of the reads taken about once a second while the steps play (for every scene, a memory ceiling or not) and one last read after the walk, so a short walk still reports one. It is absent when the game was never read (a scene refused before its steps, a game that reported no process id), and a scene replayed alone reports the larger of its two runs' peaks.

  A red, killed or known-red entry (a scene whose game failed to launch included) also carries the warning `the machine had {n} MB of memory free when this scene's game launched`, read just before the game launches; a green, known-now-green, no-steps or listed entry has none, nor does one whose read failed. It is a note on the failure, never a bound: no scene is stopped for the machine's free memory.

  `keepGoing` true (default false; no profile key) plays a scene's next step after one that failed on a pushed error or a matching line, so independent red steps are all reported; a step whose own call failed (the game gone or stuck) still stops the scene. Steps are usually stateful and sequential, so off is the default. With `keepGoing` the wait after the last step runs and the exit is judged too.

  `steps` (an array of tokens, or an object mapping a scene name to such an array; left out, `null` or `{}`: every step) plays only some steps, once each, in the order given. An array applies to every scene of the call; an object gives each scene it names its own list, and a scene it leaves out plays every step.

  A range plays ascending at its place, and a step selected twice plays once, at its first place. Setup steps (`scratch.setup`, below) play first. `selected`, `stepList` and `details` follow the play order, and each batch follows the same rules. A run that names no steps plays every step ascending; `options.capture.steps` orders nothing.

  A lone token (`"2-5"`, `3`, `"name"`) is a one-item list, in `options.steps`, a scene map's value and `options.capture.steps` alike.

  A number is a step index, counted from 0 (the first step is 0, the index the game's own `PlayStep(i)` takes); a refusal that lists a scene's steps numbers them from 0 too (`its steps, numbered from 0, are 0 open, 1 fight, 2 close`).

  A string is read as a plain index first (as `scratch.pace` `steps` keys are, below the scene's step count), then as an exact step name, then as an inclusive range `"2-5"` of ASCII digits; `03` and `+3` are names, `"02-05"` is a range, and a name wins over a range reading.

  A `steps` that is none of these is refused with `steps is a {kind}; it must be a step index, name or range, an array of them, or an object mapping a scene name to one or an array.`

  An object key naming no scene of the plan is refused with `options.steps scene '<key>' is not in the plan; its scenes are <names>. Pass one of those; a scene the map leaves out plays every step.` A map value that is not an array reads `steps for <Scene>: it is a <kind>; it must be an array of step indices, names or ranges.`, and each list refusal below starts with `steps for <Scene>: ` for a map.

  A map value can instead be an array of **batches**, each a list of tokens: `{"Fight": [[0, "2-4"], ["6-9"]]}` plays Fight once per batch, in order, each in a fresh game, and each batch is its own entry in `scenes` with `batch` (0-based) and `batches` (the count), its own `selected`, `setup`, ceiling, memory ceiling and verdict, and its own session `<prefix>.scratch-<Scene>.batch<i>`, so `get_debug_output` reads each batch's output after the run.

  Every batch counts as a scene in the run's totals, and the CLI prints its line as `<scene> [batch <i+1>/<n>]: ...`.

  An outer array that mixes batches and tokens is refused (`steps for <Scene>: it mixes batches (arrays) with step tokens; give one list of tokens, or an array of batches, each a list of tokens.`), as is an empty batch (`steps for <Scene>: batch <i> is empty; each batch lists at least one step.`).

  More than 100 batches are refused too (`steps for <Scene>: <n> batches; at most 100.`), as are batches outside the map form (`steps: an array of batches is taken only per scene, in the map form {"<Scene>": [[...], [...]]}.`).

  A batch's own token refusal starts with `steps for <Scene>, batch <i>: `.

  An empty array, a token that is neither a number nor a string, a negative or non-integer number, a reversed range (`"5-2"`) and a duplicate token (`3` and `"3"` are one token) are refused before launch. A token matching no step (a number past the end, an unknown name, `"١-٢"`), a range reaching past the last step and a name shared by two steps make that scene red at index -1 with no step played, the message listing the scene's steps; the other scenes still play.

  `only` (`"all"` default, or `"red"`) lists in each scene's `details` only its red steps (`ok: false`), each with its full readback, and drops `details` from a scene left with none (a green scene, or a red one with no red step, such as a boot error, a failed exit or a kill); the compact green lines of `options.details: "compact"` are dropped with the green steps, and so are a green step's `screenshot` path from `options.capture` (the file stays on disk).

  A green scene also loses its `stepList`, `selected` and `setup`, so a green partial run reads as its verdict line; every other verdict keeps them.

  Every other scene field and the counts stay, so a big run is read for its failures alone. With `background: true` it is refused with "options.only is not read by a background run; pass only to scratch_status, which returns the run's result". Any other value is refused with `only must be "all" or "red", not "<value>"`.

  Steps not named never run, except the scene's setup steps (`scratch.setup`, below), which a partial run plays ahead of the selected ones; a later step that depends on a skipped step not declared as setup is the caller's choice.

  A scene's `stepList` is one string per step, `"<index> <name>"` with ` (hidden)` after a hidden step's index (`"0 (hidden) fight setup"`). On a run that played part of the scene (`selected` present) it lists only the selected steps, in the order they play, its setup steps left out, so a one-step call on a long scene stays short; a whole run lists every step, and only when the scene has a hidden step. A step token naming no step is refused with the scene's full list.

  `options.listSteps: true` lists the steps without playing one: each scene's game boots, its steps' names (and hidden marks) are read, and it is stopped. Each scene is `listed` with `steps.played` 0 and its whole `stepList`, hidden step or not; a boot error, a missing scratch protocol or a `pace.steps` key naming two steps is still `red`, zero steps still `no-steps`, `expect` patterns are not checked, and a `known` entry does not apply.

  It is refused together with `steps`, `capture`, `watch` or `background: true` (`options.listSteps plays no step, so it takes no options.<key>`), and an all-listed run passes.

  `options.leaveUp: true` leaves the scene's game running after its last played step, so the other tools drive on from the state the steps built. The scene's result says `leftUp: true` and names its live `session`; `stop_project` on that session ends it, and so does the server's exit. It combines with `steps`, `windowed` and `background`.

  It takes a run of one scene in one batch. Refused: `options.leaveUp leaves one game running, so the run must play one scene in one batch; this one plays <n>`, `options.leaveUp needs a played step, so it takes no options.listSteps`, and `options.leaveUp takes no options.watch, whose timeline ends at the game's quit; start a watch on the session once the run has returned`. `--run-scratches` has no flag for it, since its process ends and takes the game with it.

  The game stays up after a red step too. It is stopped, with no `leftUp`, when the scene was refused or killed, played no step (red at the boot, or no steps), or its game or bridge had ended; and when a background run is stopped or fails before it reads `done`.

  A left-up scene's exit is not judged: `exit.code` is null, no leak, quit line or missing `expect` line counts, and a `known` scene that played green stays `known`. The wait after the last step still runs and its errors count. The play and memory ceilings end with the steps, and the game keeps the run's time scale, window and audio.

  With `capture.folder` its log is not copied, since the game still writes it, and `log` names the live file. Stop the game before the next `run_scratches` on the project: an import that is due is refused while it runs, and the same scene's next session is numbered `-2`.

  A scene's `selected` lists the indices the call's `steps` named, in the order given, only when `steps` is given and resolved in that scene; `setup` lists the declared setup steps the run added to that selection, ascending, and is absent when there are none; like `selected`, it says what the run set out to play, so a scene stopped earlier still lists them.

  A `scratch.setup` key is resolved only on a run with `steps`, so a bad key turns its scene red only then. `steps.played` below `steps.total` with `selected` marks a partial run. A `known` scene played in part (by `selected` alone) with every played step green stays `known` with its reason and counts as passed.

  The project's `godot-mcp.json` holds the rest in a `scratch` section, parsed strictly: `folder` (project-relative or `res://`, exact case; required when `scenes` is left out), `userArgs` (used in place of the top-level `userArgs` for scratch runs), `engineArgs` (an array of strings, read for `run_scratches` only, with no fallback to the top-level `engineArgs`; the same refusals as `options.engineArgs`),

  `pace {<Scene>: seconds | {seconds, reason, timeScale?, exitHold?, guard?}}` (default 0.5).

  The object form takes both keys and an optional `"timeScale": 1`, the opt-out from `options.timeScale` (any other value is refused: "a pace entry's "timeScale" can only be 1, which keeps the scene at normal speed"; a bare number cannot carry it).

  The object form also takes an optional `"exitHold": <seconds>` (above 0, at most 120; a bare number cannot carry it, nor can a step entry) that replaces the last played step's pace as the wait after it, so the exit wait can differ from the pace the last step would otherwise give it, and stays when `options.pace` is set.

  The object form also takes an optional `"guard": <seconds>` (above 15, at most 120; a bare number cannot carry it) that sets the hang guard of the scene's until steps.

  The object form also takes an optional `steps {<step>: seconds | {seconds, reason, optional?, guard?}}` of paces for single steps, each key a step's index written plainly (tried first; `03` or `+3` is a name) or its name, so one slow step does not make every step wait.

  The `reason` says why the scene needs that pace, and the reason comes back as `paceReason` on a `red` or `killed` scene whose pace came from the profile, the failed step's own reason when that step has a pace of its own (none when its pace is a bare number), since a step that ran into the next is usually a pace set too short,

  `ceilings {<Scene>: seconds | {headless?: seconds, windowed?: seconds}}` (a number for both modes, or an object whose key for the run's mode, windowed with `options.windowed`, is the ceiling, the other leaving it derived from the paces; each number above 0, at most 3600; a key naming a scene outside the run is ignored, and `options.ceilings` wins for the same scene; an unknown key in the object or a number out of range is refused as `<file> (scratch, ceilings of "<Scene>"): ...`).

  `memoryCeilings {<Scene>: megabytes}` (the same map as `options.memoryCeilings`, read the same way),

  `setup {<Scene>: [step, ...]}` (the steps a scene's partial run needs for the state the selected steps build on; each step is an index written plainly or a step's exact name, resolved as a `pace.steps` key is).

  With `options.steps` setup steps play first, ascending, ahead of the selected steps, even one whose index is higher than a selected step's (one also selected plays only at its given place), and a setup step is judged like any other, `keepGoing` included. Without `options.steps` every step plays and `setup` changes nothing; a duplicate entry is deduped.

  The value can instead be an object `{"always": [step, ...], "steps": {"<step>": [step, ...]}}` that keys setup per selected step: `always` is the scene-wide list (the array form's meaning), and each `steps` key, an index written plainly or a step's exact name, lists the setup steps that step needs; `always` and `steps` are each optional but one must be present, each list is non-empty, and an unknown key is refused.

  A partial run plays the scene-wide list plus the list of every selected step that has one, unioned, ascending and deduped into the same `setup` result; a range token applies the list of each step it covers, a setup step the call also selected stays out of `setup`, a step pulled in as setup brings no list of its own, and a list naming its own step is ignored.

  A full run ignores both forms; a `steps` key naming no step turns the scene red on a partial run only, and a name shared by two steps is refused with "key it by index".

  A value that is neither an array nor an object is refused at load with `scratch.setup.<Scene> must be an array of setup steps or an object {always?, steps?}, not <kind>`; an object naming neither key, an empty list, a `steps` that is not an object and a duplicate step key in `steps` are refused too.

  `known {<Scene>: reason}`, `patterns` (case-sensitive regexes, each a string or `{pattern, reason}` with both keys; a step failed by a matching line names the first matching entry as `failedAt.pattern`, with its reason; default `^SCRIPT ERROR|^ERROR:|ObjectDB instances? (was|were) leaked`; `[]` turns line matching off),

  `warnings` (only `"red"`, which judges a warning entry the game logs, a `push_warning` or an engine warning, wherever an error entry is judged: at the boot, after each step and in the wait after the last step; left out, a warning is not judged).

  A `known` scene is handled as for an error, and a failure it causes reads its `error` (`failedAt`, `failures[]`, `details[]`, `exit`) as `warning: <message> (<file>:<line>)`, and a listed step's `errors[].message` carries the same `warning: ` prefix.

  Any other value is refused at load with `<path> (scratch): scratch.warnings is <JSON value>; it takes "red", which judges a warning as an error, or is left out.`,

  `expect` (an array of lines every scene's output must print, each item a regex string or `{pattern, reason}` compiled as `patterns` are; an object item's reason must be a non-empty string saying why the scene must print the line, and `exit.missing` repeats it) and `expectFor {<Scene>: [same items]}` (a scene's own; a scene's list is `expect` then its `expectFor` entry, not deduplicated; a scene named twice is refused with `the scene "A" appears twice in "expectFor"; keep one`),

  `parallel` (1 to 4, default 1),

  `userData` (`"real"`, `"scratch"` or `{"seed": "<folder in the project>"}`, as `run_project`'s; the scratch scenes' default for `options.userData`, falling back to the top-level `userData`, then to the real `user://`).

  `userData` (as `run_project`'s: `"real"`, `"scratch"` or `{"seed": "<folder in the project>"}`) gives each scene's game a user data folder of its own, so a scene never reads or writes the developer's saves and settings.

  The value is `options.userData`, else the profile's `scratch.userData`, else `godot-mcp.json`'s top-level `userData`, else the real `user://`: a project that set only the top level to `"scratch"` gets scratch folders for its scratch scenes too, and `scratch.userData: "real"` opts them out. Presets do not apply to scratch runs.

  Each scene's game gets its own folder, `<system temp>/godot-mcp/userdata-<server pid>-<start ticks>-<session>-<hash>/`, outside the project and seeded alike from the seed and deleted when the scene's game ends (its stop, a failed start, its exit, the server's exit, its retirement); no result field names it.

  Separating each scene's `user://` also separates its `godot.log` (file logging) and the `[godot-mcp] scratch …` marker lines it prints, so two runs at once no longer rotate or cut each other's log. A bad value, a bad seed (refused as `run_project` refuses it) and macOS are refused before any scene launches. A scratch scene's game still gets no profile `env`.

  `windowed` (default false) plays each scene in a hidden, off-screen window instead of headless, still quiet and still exempt from the folder agreement, so `take_screenshot`, `capture_frames` and `watch` work on its session (name it with `options.session` in a background run); paces, untils and verdicts are the same, and the `engineArgs` rules are unchanged.

  `capture {steps?, screenshot: true, folder?}` takes a screenshot at chosen steps of each scene, and needs `windowed: true`: without it the call is refused when planned, `options.capture needs options.windowed: true, since a headless scene draws no frames`.

  `steps` is an array of step indices (counted from 0), exact step names or inclusive ranges (`"2-5"`), or an object mapping a scene name to such an array, as `options.steps` takes; an array (or a lone token) applies to every scene, and left out, every played step is shot. A scene the object leaves out has every played step shot.

  A token resolves as an `options.steps` token does (plain index, then exact name, then range, so `"1-2"` is a step's name when a step has it); a step a list covers twice is shot once, with no duplicate refusal. A reversed range (`"5-2"`) is refused when planned, and a range past a scene's last step turns that scene red before any step.

  A key that is no scene of the run is refused before launch, `options.capture.steps scene '<key>' is not in the plan; its scenes are <names>. Pass one of those; a scene the map leaves out has every played step shot.`; an empty object, and a scene's list that is empty, null or not a list, are refused naming the scene (`options.capture.steps for <scene> is empty; ...`). A name the scene lacks is not skipped: that scene turns red before any step, like an unknown `options.steps` name.

  `audible: true` keeps each scene's game on the project's own audio driver instead of Godot's Dummy one, so it is heard, and an `AudioEffectRecord` capture mixes on the real driver's small blocks: the Dummy driver mixes 4096 frames a block, about 88 ms, so a sound that changes faster than about 5 Hz is aliased in its recording and clips run short of game time.

  It needs `windowed: true`, since `--headless` forces the Dummy driver: without it the call is refused when planned, `options.audible needs options.windowed: true, since a headless scene's game always runs Godot's Dummy audio driver`. A scratch session is never muted, so an audible scene plays aloud; `--audio-driver` in a scene's engine arguments stays refused.

  The shot is taken at the step's moment: for a step with an until, the frame the until is met; for a paced step, the end of its pace; unless its scene's root has a public `GetStepShotUntil(i)` (optional, found by `has_method` only when `options.capture` is set) that gives the step a `wait_for` condition, written as `GetStepUntil`'s is, `edge` included (an empty dictionary or null leaves the step shot at its default moment). With `edge: true` a paced step's shot wait waits for a rise (its baseline is read before `PlayStep`, so a rise `PlayStep` makes counts); on a step with an until the shot condition is checked only at drawn frames with no baseline seeded, so the rise needs a drawn frame that saw the condition false first, and one `PlayStep` makes at once is missed. A non-boolean `edge` is refused as `GetStepShotUntil(<i>) returned edge "yes", not true or false`.

  A paced step is then played inside one `wait_for` on that condition with `PlayStep(i)` as its call and the screenshot taken on the first frame the condition holds, bounded as a paced step's wait is (the pace is its `timeoutMs` and its game-time limit), and the rest of the pace is waited, so the next step still plays one pace after `PlayStep`.

  A step with an until and a shot condition is shot on the first drawn frame where the condition holds before the until is met (with `edge: true`, the first rise, with no baseline seeded: one drawn frame must see the condition false first), and that shot replaces the until's met-frame shot (one file per step): the until's own wait checks the condition at each drawn frame while it polls, so the step's window and its cut are unchanged.

  The condition must be one checked at a drawn frame: a `signal`, `gameMs`, `frames`, `output` or `uiChanged` condition on such a step is refused as the shot's failure, `GetStepShotUntil(<i>) returned a <kind> condition; a step with an until is shot on a condition checked at a drawn frame, not signal, gameMs, frames, output or uiChanged`, and one the bridge refuses is `GetStepShotUntil(<i>) was refused: <why>`. A condition that never holds before the until is met leaves the step unshot (the met frame is not used in its place).

  The game resumes after each shot, so the walk goes on as without it. The file is `<project>/.godot/godot-mcp/scratch-<runId>/<scene folder>/<index>-<step>.png`, the step name made file-safe, and its absolute path is the step's `screenshot` in `details`, beside the `window` and `viewport` sizes it was taken in; no preview image comes back.

  `folder` keeps the shots out of the prune below: a folder under the checkout's `.tmp/` (`.tmp/shots`), or the main checkout's `.tmp` named by its full path. Each shot is then `<folder>/<scene folder>/<index>-<step>.png`, and nothing prunes it. It is made at the run's start and held to `take_screenshot`'s `.tmp` rule when planned, then and at each write.

  Each scene's run log is kept there too: once the scene's game has stopped, `run-<session>-<runId>.log` is copied into `<folder>/<scene folder>/`, and the scene's `log` names the copy. Its name holds the run's id, so a later run into the same folder keeps both logs. A scene that did not start and a cancelled call keep none. A scene that fails again in its replay alone names the replay's copy, which holds both plays.

  A copy that fails is the scene warning `the run log could not be kept in options.capture.folder: <reason>`, and `log` then names the original.

  Use one folder per run: a later run, or one at the same time, replaces files of the same name and leaves the others, so shots of two runs mix. In a linked worktree `.tmp/` is that worktree's own and goes when it is removed.

  Refused before launch, each starting `options.capture.folder <folder>: `: a folder outside the two `.tmp` folders (`run_scratches writes its shots only into the checkout's or the main checkout's .tmp folder`), a project in no git checkout, and a folder that is a file or lies under one (`<path> is a file, not a folder`). An empty one is refused too.

  A shot that is not its window's size adds `the screenshot at step <i> '<name>': <the letterbox warning>` to the scene's `warnings` and leaves the step green.

  The scene folder is the scene's name made file-safe. When two or more scenes of the plan reduce to the same folder (compared without case) each gets `.<plan position>` (`Fight.0`, `Fight.1`), a scene's replay alone writes to `<folder>.alone/`, and a Windows device name (`CON`, `NUL`, `COM1`) gets a trailing `_`. A replay overwrites the files of the same path.

  A scene with a shot always lists its `details`, a compact green step with a shot becoming an object. `only: "red"` drops a green step's `screenshot` path with the step, though the file exists. At each run start the project's log folder keeps the 20 newest `scratch-<runId>` shot folders, as it keeps the newest run logs, and deletes the rest (never a `capture.folder`): a folder that is a link is unlinked, never followed, and one that cannot be deleted is logged and left.

  A shot that fails is a scene warning `the screenshot at step <index> '<name>' failed: <reason>`, never a red step, and an until whose met frame could not be saved stays met.

  A shot condition that does not hold within a paced step's pace is the warning `the screenshot at step <index> '<name>' failed: its shot condition did not hold within its pace`, and the step stays green; on a step with an until it is `the screenshot at step <index> '<name>' failed: its shot condition did not hold before its until was met`.

  When no frame was drawn while the until waited (the until reply's `shotDrawn` is false), it is `the screenshot at step <index> '<name>' failed: no frame was drawn while its until waited (is the window minimized, or the game in low-processor mode?)`. A `GetStepShotUntil` answer that is not a `wait_for` condition, or one `wait_for` refuses, is that warning too.

  A script error inside `GetStepShotUntil` turns its step red as one inside `GetStepUntil` does. The bridge's refusal of the shot condition's wait (`options.call` included) is red and stops the scene even with `options.keepGoing`: `step <i> '<name>': its shot condition's wait was refused: <why>` (a refused `PlayStep` callv reads as its feed entry, as in an until), and a connection or session failure of that wait is red as `step <i> '<name>': its shot condition's wait failed: <message>`.

  `capture.steps` naming steps the run does not play (an `options.steps` selection leaving them out) adds the warning `options.capture names steps this run did not play: <index> '<name>', ...`, ascending.

  `watch {tracks, window?, options?}` is the `watch` tool's start arguments, and `options.watch` is the way to watch a scene from its first step.

  `options.watch` is armed on every scene's session after its steps are read and before its first step plays, and collected through the game's quit (or where the scene stopped, or on a kill).

  At the shutdown the server reads the timeline so far, and the bridge sends the final one as the game's tree exits, after the game's own exit work (its scene's and its autoloads' `_exit_tree`), with one last sample of the audio voices only (no track, monitor or bus point at quit), so a quit sound is listed.

  A watch still running then ends with `stopped: "quit"`; one whose window had ended gets the last voice sample and keeps no `stopped`. When the final timeline does not come (a game killed or hung in its quit), the shutdown's stands with `stopped: "shutdown"` and the warning "options.watch could not be collected at the game's exit; the timeline ends at the shutdown".

  The scene's result gains `watch`, the timeline `watch stop` returns, in the final result only, not in a background run's per-step status.

  `window` left out is `{gameMs}`: the played steps' paces plus the wait after the last, at most 120000; a walk that outlasts the window ends the timeline early, as its `stopped` says. `options.watch.options.call` is refused with "options.watch takes no options.call: the runner plays the steps", and any other refusal of the watch tool's checks is prefixed `options.watch: `.

  A watch that does not start adds the warning `options.watch did not start: <the refusal>` to the scene and one that cannot be read at the end `options.watch could not be collected: <reason>`; the scene plays on either way. Past 20000 characters a scene's `watch` is left out as its `details` are (`watchOmitted: true`), the whole result in its `full` file, and the `cut` text is unchanged.

  For a step played on an until, the pace is ignored: the step waits for its condition, up to the hang guard of 15 s of load-adjusted time (the clock `wait_for`'s timeouts run on, so a loaded machine that draws fewer frames a second gives a frame-counting until more time).

  A step measured to land later keeps a longer bound through an explicit `guard` in seconds (above 15, at most 120) on its `scratch.pace` step entry, else its scene entry, the step's replacing the scene's, and `options.pace` leaves it as it is.

  A pace above 15 s does not raise the guard.

  A `guard` outside the range is refused with `(scratch, pace of "<Scene>"[, step "<key>"]): "guard" must be a number of seconds above 15 and at most 120, not <value>; it bounds an until step whose condition never holds, and the default is 15.`

  The ceiling below counts it at its guard plus 10 s in place of its pace; when that step is the last, its pace is still the wait after it, and `exitHold` sets that wait.

  A `steps` name matching more than one step, or two keys naming one step, makes the scene red before it plays (names are known only after launch). A `setup` entry matching no step, or a name two steps share, does the same, with `setup "<key>" of <Scene> matches no step; its steps, numbered from 0, are …` or `… names 2 steps (1, 2); key it by index`; a malformed `setup` value is refused when the profile loads.

  A `steps` key that matches no step (a renamed step, an index past the last) is not refused: it sets no step's pace and the scene's `warnings` (a list of sentences, left out when empty) says `scratch.pace.steps key "<key>" matches no step of <Scene>, so it sets no step's pace`.

  A key whose object entry carries `"optional": true` (`{"seconds": 4, "reason": "settle", "optional": true}`) stays quiet when it matches no step, for a step only some runs' plans have (a user argument that drops it); one that matches a step sets its pace as any key does, and it is still red when it names two steps. A bare number cannot be optional, `optional` must be `true` or `false`, and a scene's own pace entry refuses it.

  A played step whose `GetStepUntil` gives a condition and whose pace in wall time (`seconds` divided by the time scale) is longer than its until's hang guard adds a scene warning, since the step ignores its pace and the guard ends it. The warning reads `step <index> '<name>': its pace of <pace> s is longer than its until's hang guard of <guard> s of load-adjusted time, which ends the step in its pace's place; give the step a "guard" above <pace> if its condition can take that long`.

  At a time scale other than 1 the warning reads `its pace of <pace> s at time scale <scale> (<wall> s of wall time)` and asks for a `guard` above `<wall>`.

  That warning is advisory and shown on green and red scenes, before any step plays; it changes no verdict, bound or ceiling. A red scene's `warnings` lead with the machine's free-memory warning, so a scene warning is not always the only entry.

  The wait after the last step uses the longer of that step's pace (or the scene's `exitHold`, when the profile sets one) in game time and in wall time, and the ceiling sums each step's pace (divided by the time scale) plus 10 s, plus the last step's pace (or the `exitHold`) in wall time for that wait (pace / min(1, time scale)) and 10 s for the markers; a given ceiling is not changed by an `exitHold`.

  With an `exitHold` the kill reason reads "each of its N steps' pace[ at time scale T] + 10 s, the exit hold of H s[ in wall time], and 10 s for the markers", and each scene's entry carries `exitHold: <seconds>` (only then).

  A refusal names the key: `(scratch, pace of "<Scene>"): "exitHold" must be a number of seconds above 0 and at most 120, not <value>.`; a step entry with `exitHold` is refused as an unknown key (the allowed keys are `seconds`, `reason`, `optional`, `guard`).

  With `options.steps` the last step is the last one played (setup steps included) and the ceiling sums only the played steps; the kill reason says "its 1 step's pace" or "each of its N steps' pace", N the number played.

  Scenes start `parallel` at a time: those listed in `scenes` in that order, a folder run's largest pace (a scene's or a step's) divided by the scene's time scale first (equal values in name order), so a slow scene does not start last and end the run alone; the result keeps the order given, name order for a folder run.

  `parallel` is never more than the scenes in the run, so a one-scene run plays once. With `parallel` above 1 and more than one scene, a `red` or `killed` scene (not `known`, not one red before any step played, a boot error included) is played once more alone after the others finish: `alone: true` when that replay is green (the entry is the replay's and counts as green), else `alone: false` with the first run's entry and the replay's failure as `aloneFailedAt`; `seconds` covers both runs.

  An alone replay plays the scene again with the same `keepGoing`; `aloneFailedAt` is its first failed step.
- **Background:** `options.background: true` returns `{runId, statusFile, logFile, scenes}` at once, once the plan is checked (`scenes` the names in play order), and plays the run on in the server, so a run of many minutes holds no call open. It ends only by `scratch_status {stop: true}`, by finishing, or by the server's exit, never by the call's end.

  One background run is live per project per server: while it is, every `run_scratches` on that project, background or not, is refused with "background scratch run <runId> is still running on this project; read it with scratch_status, or end it with scratch_status {stop: true}". Read and end the run with `scratch_status`.

  The run's files are in `<project>/.godot/godot-mcp/`.

  `scratch-<runId>.json` is its status, rewritten whole at each scene's start and end and each step's start; `scratch-<runId>.log` is one line per event, each starting `godot-mcp scratch run <runId> `: `scene <scene> start` (`start alone` for a replay), `scene <scene> step <i> <name> (<i+1> of <total>)` (`i` the 0-based index `options.steps`, `--steps` and `--capture-step` take, `total` the scene's step count), `scene <scene> <verdict> in <seconds> s`, and last the completion line.

  The run id is `<UTC yyyyMMddTHHmmss>-<4 hex>`.

  The log's last line is the completion line: `finished: done, passed <true|false>, green <n>, red <n>, killed <n>, known <n>`, `finished: stopped`, `finished: interrupted` or `finished: failed: <one line>`.

  Wait for it with `scratch_status {waitSeconds}` in a loop: each call holds up to `waitSeconds` (at most 600) of load-adjusted time and returns the status; call again while the status has `waited`, and stop when it has none (the run has ended).

  Or wait with a `Monitor` on the log (`timeout <limit> tail -n +1 -F` the file, matching `^godot-mcp scratch run \S+ finished:`; on Windows a bare `tail -F` outlives the Monitor's shell and runs on for good). A reader opens, reads and closes the files, never holds them open.

  The run's scene sessions are listed like a foreground run's, but an unnamed tool call never resolves to a session a live background run holds; name it (`session`) to drive or read one. The server's exit interrupts the run within the shutdown cap: the files say `interrupted`. A server killed outright writes no completion line and leaves `running` in the status file, with its `serverPid`.

  An install stops no running server directly; a server registered through the MCP front restarts on the new install between requests once none of its sessions is live (a live background run keeps it busy), and the migration of an install from before the versioned layout stops servers.

  A `Monitor` wait needs a time limit of its own (`scratch_status {waitSeconds}` carries one): the scenes' paces (each divided by the time scale, an until step's hang guard (15 s unless its `guard` says more) in place of its pace, the last step's pace of each scene (its `exitHold` when set) once more, pace / min(1, time scale); a scene with a given ceiling counts that ceiling) plus a minute or two for launch and prep.

  A game that runs slowed (a frozen process, a rig that holds it back) can outlast that sum in its exit hold, which a derived ceiling no longer cuts, so give a run with a slow game a longer limit.

  When it passes with no completion line, call `scratch_status`; `live: false` with `state: running` means the server that played the run is gone, and the run must be started again.
- **A headless session draws no frames** (a windowed one, `options.windowed`, does): a frame tool (`take_screenshot`, `save_screenshot`, `capture_frames`, a screenshot baseline or comparison, a stepped screenshot) sent to a scratch session gets the headless refusal and does not turn the step red; `get_game_state`, `get_ui_elements` and `run_script` work.
- **Edges:** the prep runs once for the whole run, so a stale C# assembly is built, and a red build, or a due import refused by [the .csproj version check](#the-csproj-version-check), refuses the whole run; `prep` is the block `run_project` reports (`build` and `import` `skipped` with `prepare: never`).

  A scratch session is exempt from the folder's agreement on quiet, `shutOutRealGamepads` and `projectSettings`: the game always runs quiet, real pads live and unmuted, copying nothing from a live session or the arm, and the scene is never refused against the arm or the folder's other sessions.

  While scratch sessions hold the folder, a non-scratch run, attach, preview or arm writes only its own values into `override.cfg`; after a windowed drive ends the file keeps its values until the scratch sessions end, so another server's quiet session is refused meanwhile.

  Each scene is a game session named `<folder>.scratch-<scene>`, or `<options.session>.scratch-<scene>` when `options.session` names the prefix (give each worktree's agent its own, so parallel runs are told apart in `list_sessions`), (numbered `-2`, `-3`, … when another session holds that name), still listed as stopped afterwards (live, when `options.leaveUp` left it up) so `get_debug_output {session}` reads its output.

  Its stdout and stderr carry the runner's own `[godot-mcp] scratch … end <nonce>` marker lines, which end each window (the bridge prints them as a step's last wait ends) and are never judged.

  The root is the game's current scene once started, whatever it renamed itself to; a root missing a protocol method, a scene with no current scene, or a launch that fails is `red` at `failedAt.index` -1, even for a `known` scene.

  The **boot** (from the launch to the first step) is judged by the error feed and by `scratch.patterns`: an engine error, `push_error` or C# exception there (in the scene's `_ready`, say) makes the scene `red` at `failedAt {index: -1, name: "boot", error: "<message> (<file>:<line>)"}` with no step played and no `details`, even with `options.details`, even for a `known` scene, and it is never played again alone; a scene with no steps that errors at the boot is `red`, not `no-steps`.

  A line printed at the boot that a `scratch.patterns` entry matches does the same, with `failedAt {index: -1, name: "boot", error: "<the line>", status: "", pattern: {pattern, reason?}}`. A warning at the boot that no pattern matches is not judged unless the profile sets `scratch.warnings` to `"red"`.

  A scene's ceiling is each step's pace / time scale + 10 s (an until step counts its own hang guard, 15 s unless it has a `guard`, in place of its pace / time scale), the last step's pace once more for the wait after it (its wall time, pace / min(1, time scale)), and 10 s for the markers, in load-adjusted time (the fixed 10 s are not divided).

  At a scale other than 1 the kill reason reads "each of its N steps' pace at time scale <n> + 10 s, the last step's pace once more ("in wall time" is added above 1), and 10 s for the markers", with ", an until step's guard of <g> s in place of its pace", g the largest guard among the played until steps, after the first 10 s when a played step has an until.

  Past the ceiling, or when the game stops answering, the scene is `killed` and its game stopped.

  A scene given a ceiling by `options.ceilings` or `scratch.ceilings` is killed at that many seconds of load-adjusted time from its first step instead, and the kill reason reads `the scene passed its ceiling of <N> s of load-adjusted time, set by options.ceilings, so its game was stopped` (`set by the profile's scratch.ceilings` for the profile's; the backstop clause comes before `, so its game was stopped` when the backstop fired). The derived ceiling's reason is unchanged.

  An error or a failed wait in the pace (or `exitHold`) after the last step, or a stop that had to kill the game, turns an otherwise green scene red, with the reason in `exit`.

  That wait is bounded as a stall guard on the game's own clock: each window is the hold's game time at the time scale + 10 s + the 5 s reply allowance, on the load clock, and when one passes the server reads how far the hold's game clock has run, so a game slowed by a frozen process or a slow rig is not failed while its clock advances.

  It fails when the clock stood still a whole window (the `exit.error` reads "the exit hold ran S of G game s, then no more for W s of load-adjusted time: the game's clock stood still (is it paused?)"), when the bridge ran no hold ("the bridge ran no exit hold, so its pace end marker never came") or when its progress could not be read ("the exit hold's progress could not be read: <message>"). A probe that finds no live run (the game already gone before the connection's end was seen) is not that failure: it is read as the game closing the connection (below), after one more read of the output, so markers that landed meanwhile still end the hold cleanly.

  Once the bridge reports the hold ended, it also fails when the pace end marker does not reach stdout and stderr both (the `exit.error` reads "the pace end marker reached stdout and stderr not both within N s", N the windows waited plus the markers' allowance, with the stdout-buffering hint).

  A scene whose ceiling is derived is no longer killed by that ceiling during the exit hold; a given ceiling, the run's cancellation and the memory ceiling still end it. The exception is a game that closes the bridge connection during that wait and exits with code 0: that is a clean exit, so the scene stays green with `exit.code` 0 and no `exit.error`. The same close with a non-zero or missing exit code, a feed error in that wait, and a close during a step stay red.

  A game that crashes at quit with exit 0xC0000005 or 0xC000001D after both pace-end markers were seen, and which the stop did not kill, is judged by its steps: the scene is green, or red for its own step, leak, pattern or missing-line failures, with a `warnings` entry naming the code and the .NET finalizer race Godot 4.7.2 has at quit.

  `exit.code` keeps the crash code and `exit.error` stays null. Every other non-zero code, a missing marker, a kill by the stop, and a connection the game closed in the wait with a crash code stay red; the prep import and the cold headless runs are judged as before.

  A pattern that takes over 1 s on a line fails that step naming the pattern. A project with `application/run/flush_stdout_on_print.debug` off buffers stdout, so the markers never arrive: the error says so. `--scratch-auto` is refused in any user arguments: the server walks the steps. It cannot run inside `batch_drive`.

### `scratch_status`

- **Does:** reads a background scratch run (`run_scratches` with `options.background`), or with `stop: true` ends it.

  Returns `{runId, state, serverPid, startedAt, updatedAt, scenes: [{scene, state, step?, stepName?, total?, elapsedSeconds?, remainingSecondsAtMost?, verdict?, log?, timeScale?}], timeScale?, result?, error?, waited?, live}`; `only: "red"` filters `result` as `run_scratches`' `options.only` does; `full?` and `cut?` come with a shrunk `result`; `timeScale` is the run's scale when not 1 and a scene's own `timeScale: 1` when its profile pace opted out.

  `state` is `running`, `done`, `stopped`, `interrupted` (the server exited) or `failed` (with `error`). `scenes` are in play order, each `queued`, `playing` (with its step index, name and the scene's step count, `remainingSecondsAtMost` the wall seconds the paces still to come take at the scene's time scale plus the last pace's wait after it, launch left out) or `done` (with its `verdict`), or the run's final word for a scene the end cut off mid-step.

  `result`, once `done`, is the object `run_scratches` returns without background; a status over 20000 characters is shrunk as `run_scratches`' result is (`detailsOmitted`, `cut`), its `full` naming the run's status file, `<project>/.godot/godot-mcp/scratch-<runId>.json`, which holds the whole result and which `scratch_status` never writes. `startedAt` and `updatedAt` are UTC ISO 8601.
- **Use:** `projectPath`, `runId` (as `run_scratches` returned it), `stop` (default false), `waitSeconds` (a whole number from 1 to 600, load-adjusted seconds: the call holds until the background run finishes or the limit passes, then returns the status either way; left out, the call returns at once), `only` (`"all"` default, or `"red"`).

  With `"red"`, `result.scenes[].details` keeps only the steps with `ok: false`, and a scene left with none drops the key. Every other field stays. A status with no `result`, a running run's, is returned as it is. The status file on disk is never changed, so a later read with `"all"` sees every step. Any other value is refused as in `run_scratches`.

  `live` is true while this server still plays the run, until its final write has ended; the status may already show the final state while `live` is still true. A run of this server is read from memory; any other run's status file is returned as it is, with `live` false: one a server killed outright left says `running`, and its `serverPid` tells whose it was.
- **Edges:** `waited` is a string present only on a call with `waitSeconds`: `the run was still running after waitSeconds <N> (within <N> s of load-adjusted time (wall <W> s, machine free <P>% on average)); call scratch_status again to keep waiting` when the limit passed with the run live, so the agent calls again; a run that ended within the limit carries none.

  A run read from its status file at `running` (`live: false`: a dead server's or another's) is never waited on and returns at once with `waited` saying `this server is not running the run (live: false), so there is nothing to wait for; a status file left at running by a server that exited means the run must be started again`.

  A `waitSeconds` outside 1 to 600 is refused (`waitSeconds must be a whole number of seconds from 1 to 600; call scratch_status again to keep waiting.`), and so is one with `stop: true` (`waitSeconds and stop: true cannot be combined: stop ends the run at once, so there is nothing to wait for.`). There is no wall cap: the load clock's backstop (5 x the limit in wall time) bounds the wait.

  `stop: true` ends a live run of this server as a cancelled call ends (its games stopped), writes `stopped` and the completion line, and returns the final status once the run has ended; the first end reason wins, so a run that has already finished is returned unchanged.

  A stop of a run read from its status file is refused, naming the process id the file gives: another server's run, or one this server no longer keeps. A `runId` not of the form `20261019T222144-3f2a` is refused, and so is one with no status file under `projectPath`. It is not read-only: it can stop a run, so it is in the drive class.

## Drive input

All input tools answer `{pointer, heldButtonMask}` once the gesture has ended and two more frames have run (after a mouse button or wheel event, first one physics tick when none has run since, so a world node's `input_event` and any error its handler raises are in that call's own reply); `click`, `drag`, `mouse_button` and `scroll` also say what they hit, each Control as `{path, class}` or null over none, a popup's included.

One input call plays at a time per session. A target is `{element}` (a node's path, name or `%UniqueName`, as under "Paths"), `{text}` (the visible Control showing that text, as `get_ui_elements` reports it: trimmed, case-sensitive; `under` names a node that scopes the search to itself and its descendants) or `{x, y}` in viewport coordinates, exactly one of them.

A `{text}` target takes `match`: `"exact"` (the default), `"prefix"` or `"contains"`. Both sides are trimmed and compared case-sensitively against the whole shown text, so `prefix` matches a multi-line label by its first line's opening words.

A bad value is refused (`match is "x"; it must be "exact", "prefix" or "contains".`), and so is `match` without `text`: on an input target `match applies only to a text condition or target; this one has no text.`, on a condition with no string `equals` either `match applies only to a text condition or target, or a string equals; this one has neither.`. `match` does not reach an `item` (`item.text`, a popup item or a tooltip span): those match exactly.

A text target that matches nothing is refused as `no visible Control shows 'Host'` (`no visible Control's text starts with 'Host'` for `prefix`, `no visible Control's text contains 'Host'` for `contains`), followed by up to five near misses (equal ignoring case, or containing) and each node named `Host` with what it shows (`…/Host is named 'Host' and shows 'New Game'`).

A text target that several Controls match, in any mode, is refused listing up to ten with their rects, `narrow it with under` (there is no nth and no first match).

A text match is aimed at as its Control would be, and `aimedAt` gains `matched {by: "text", text}`.

A matched Control with an `owner` that does nothing on a press (one that ignores the mouse, or any `Label` or `RichTextLabel`, such as a card's title, whatever its mouse filter) takes a press landing on a Control of its own scene instance in the same window (its `owner`, or a Control that owner owns that is not itself the root of another scene instanced inside, or a Control a script made with `new` under either of those), and `pressedOn` names that Control.

A match that acts on a press itself (a Button) and is covered is refused as covered, as is any match covered by a Control a script made with `new` outside the match's own instance (under the scene root, or under another instanced scene) or by a popup's Control.

Beside `element` (or `text`), `item {text | index | path, column?}` aims at an item drawn inside an `ItemList`, a `TabBar`, a `TabContainer` (its tab bar) or a `Tree`, at the item's rect centre (a Tree's column 0, for an item that folds, past the fold arrow's indent, so it is selected, not folded, and refused when the indent fills the column; a right-to-left ItemList where Godot mirrors it).

The `item` fields read as follows. `text` is the item's text as drawn (translated as the Control's auto-translate mode says; exact, trimmed, case-sensitive; in a Tree, at any depth in `column`), `index` its index (an ItemList item or a tab; not a Tree), `path` a Tree item's column-0 texts from the first shown level down, visible items only, every branch reading a step followed (only several matches at the last step are ambiguous), `column` a Tree's cell (default 0).

Exactly one of `text`, `index`, `path` is given, and a blank `text` is refused.

Before anything is pressed the point is checked back through the Control's own lookup (`get_item_at_position`, `get_tab_idx_at_point`, a Tree's item and column at the point); `aimedAt` then has `kind: item`, the list Control's `path` and `class`, and `item {index, text, path?, disabled?}` (a Tree item's `index` is its place among its siblings; a disabled item or tab is still pressed and says `disabled: true`).

Refused with nothing pressed: another class (`… is a Label; item targets take an ItemList, TabBar, TabContainer, Tree, RichTextLabel, OptionButton, MenuButton or PopupMenu`), `path` or `column` off a Tree, `index` on a Tree, no such item (listing up to ten shown texts), several items with that text (listing each index and rect, `narrow with item.index`, or each Tree path, `narrow with item.path`; Tree siblings sharing one path are told to aim with `{x, y}` inside a listed rect).

Also refused with nothing pressed: a hidden tab or Tree item (and a TabContainer whose tabs are hidden), an item under a collapsed Tree item (naming the outermost one: expand it first), an item scrolled outside its list's visible rect, which leaves out a Tree's column-title row and any visible scroll bar (both rects given: scroll the list first).

Also refused with nothing pressed: an item whose point lies outside the viewport, such as a tab past a `clip_tabs`-off bar's edge (its rect, point and the viewport's size given: bring it into view first).

Also refused with nothing pressed: a tab scrolled out of a clipped tab bar's drawn range. The refusal reads `… is scrolled out of the tab bar: tab 7 lies after the drawn tabs (0 to 2); scroll over the tab strip, scroll {target: {x, y}, direction: "down", notches: 5}, then try again`.

Follow it, repeating while the tab is not drawn, since a wheel notch moves the bar's offset by one tab. For a TabContainer the point is its tab strip's. A bar with `scrolling_enabled` off names its increment or decrement arrow's point and how many clicks instead.

Also refused with nothing pressed: a tab or item not laid out yet (`has no drawn rect`).

The press must land on the Control that draws the item (the tab bar for a TabContainer), never on one of its scroll bars.

Beside an `element` (or `text`) naming an `OptionButton`, a `MenuButton` or an open `PopupMenu` (an element names a `PopupMenu` only with `item`, and `offset` there is refused: `offset aims inside a world node; <path> is a PopupMenu.`), `item {text | index}` aims at an item of its popup.

There `index` counts separators, as `OptionButton.selected` does. `text` matches the drawn text as above, a miss listing up to ten item texts (separators left out) and several matches listing their indices (`<popup> has 2 items reading 'Save': index 1, index 4; narrow with item.index`).

There `path` or `column` is refused (`<path> is a <class>; a popup item takes text or index, not item.path`).

In the refusals below `<popup>` is the `PopupMenu`'s path, or `the popup of <button path>`, and an item is its text quoted, or `item <index>` when it has none. A `PopupMenu` exposes no item rect, so the point is found by real mouse motions over the popup's items, bisecting on y and reading `get_focused_item()` after each (at most 2 x ceil(log2(items)) + 4 motions); the pointer ends on the item, highlighted as a player's pointer leaves it.

A `click` or `mouse_button` press on an item of a closed `OptionButton` or `MenuButton` popup first clicks the button (a real press and release at its centre, hit-checked as any click), waits up to 1000 ms for the popup to show, then aims, and `aimedAt` gains `opened: true`; an open popup is never clicked again, since a press on its button would close it.

A popup item's `aimedAt` has `kind: item`, the named node's `path` and `class`, and `item {index, text, submenu?}`, with no `viewport` when the named node is the `PopupMenu` itself; `pressedOn` names the internal `PopupMenuItems` Control that draws the items.

An item with a submenu takes two calls: `click`, `hover` and a `mouse_button` press or move hold the pointer on it until the submenu shows (within its `submenu_popup_delay` plus 1000 ms), press nothing, and report the submenu `PopupMenu`'s path as `aimedAt.item.submenu`; the next call names that path as `element` with its own `item`. A `mouse_button` release on a submenu item is sent, so no button stays held.

Beside an `element` (or `text`) naming a `RichTextLabel`, `item {text | index}` aims at a tooltip span: a run of its text that answers a tooltip of its own (a `[hint=…]`, a `[url tooltip=…]` or an image's tooltip; the label's own `tooltip_text` is not a span, nor is a `[url]` without a tooltip). `text` is the span's tooltip text, not the text it shows (exact, trimmed); `index` counts the spans in reading order among the lines shown, from 0.

Godot lists no spans, so the bridge samples the label pixel by pixel to find them, which costs more on a long label; text scrolled out of the label's visible area has no span. The aim is the centre of the span's first line, and `aimedAt.item` is `{index, text, rect, rects}`: `rect` the first line's, `rects` one per line the span wraps onto, each `{x, y, width, height}` in viewport coordinates. It works for `hover` (the tooltip then shows), `click` and every tool that takes `item`.

Refused with nothing pressed: no span reading the text (`<path> has no tooltip span 'Gold'; spans: index 0 'Coins' at x,y,w,h, …`, up to ten, `none` when the label has none), an index out of range (`<path> has no tooltip span 3; it has 2: …`), several spans reading the text (`<path> has 2 tooltip spans reading 'Gold': index 0 at x,y,w,h, index 1 at …; narrow with item.index`), and `path` or `column` (`<path> is a RichTextLabel; item.path is for a Tree only`).

Spans come only from what a player sees: the label's drawn glyphs and images inside the viewport and every ancestor that clips, so a span scrolled out of a ScrollContainer or not yet revealed by a typewriter is neither listed nor indexed. A span's text is stripped of surrounding whitespace, and its aim is a point a sample confirmed.

The probe stops at 20,000 samples or 250 ms, whichever comes first, and the refusal or hover warning then ends with `the tooltip span probe of <path> stopped after <n> samples in <ms> ms, so spans past (x, y) were not looked for.`: on a very long log each sample walks the label's paragraphs, so the deepest lines may go unsearched.

Refused with nothing pressed on the item: a separator (`'---' in <popup> is a separator; Godot ignores a press on it`); a disabled item (`'Load' in <popup> is disabled; Godot ignores a press on it`), since `get_focused_item()` reads -1 over it and the aim cannot be confirmed.

Also refused with nothing pressed on the item: a native popup (`<popup> is a native menu, an OS window of its own, and input events cannot reach a native menu; a popup is embedded only while gui_embed_subwindows is on (display/window/subwindows/embed_subwindows) and its force_native is off`).

Also refused with nothing pressed on the item: a `PopupMenu` named itself that is not open (`<popup> is not open; open it first`).

Also refused with nothing pressed on the item: a popup filtered by its search bar, a submenu of a filtered popup, and a popup whose hidden search bar still holds text (`<popup> filters its items by the search 'lo'; hidden items cannot be told apart, clear the search first`, naming the popup whose search filters; a search is the only thing that hides a popup item, since `PopupMenu` binds no item visibility).

Also refused with nothing pressed on the item: a disabled `OptionButton` or `MenuButton` whose popup is closed (`<path> is disabled; it cannot open its popup`); an item of a closed popup aimed by `hover`, `scroll` or a `mouse_button` move or release (`the popup of <path> is closed; click the button first`).

Also refused with nothing pressed on the item: a closed popup while another popup is open (`the popup of <path> is closed and <open popup path> is open, so the press that would open it only closes that one; close it first`); a drag from or to a popup item (`from: an item in a popup cannot start or end a drag; click it instead`).

Also refused with nothing pressed on the item: a popup that does not show (`clicking <path> did not open its popup within 1000 ms`); a probe that does not find the item (`could not find 'Save' in <popup> within 8 motions; get_focused_item read [0, 2, -1, …]`, ending `; it may lie below the popup's visible items: scroll the popup first`, or `above`, when every item read lies before it, or after it).

Also refused with nothing pressed on the item: a popup that closes while the pointer looks (`<popup> closed while the pointer looked for 'Save'`); a popup with no items inside the viewport (`<popup> draws no items inside the viewport`); and a submenu that does not show (`'Recent' in <popup> did not open its submenu <path> within 1200 ms`).

A refusal that comes after the gesture opened the popup ends with `; the popup is open now`, and the popup stays open.

An element is a Control, aimed at its rect's centre where it shows (through its CanvasLayer, a Camera2D's canvas transform, a `SubViewportContainer` and an embedded window's offset), or a 2D or 3D world node, aimed at its origin, or at `offset {x, y}` (a 2D node, local pixels) or `offset {x, y, z?}` (a 3D node, local units) from it, through its CanvasLayer or Camera2D, or projected through its viewport's current Camera3D.

A node inside a SubViewport is carried out through its `SubViewportContainer` to the root.

Every element target adds `aimedAt {x, y, kind: control | node2d | node3d, path, class, viewport?}` (`viewport` when the node is not in the root viewport; a `drag` answers `aimedAt {from, to}`, a point end null).

A Control whose centre lies outside the viewport is refused, nothing pressed, with its rect and centre (bring it into view, or click by `{x, y}` inside its visible part), and one whose centre lies outside its SubViewport or embedded window with that level's rect; a Control in a native window is never refused so.

A world node is refused, nothing pressed, when it projects outside its viewport's visible rect or its embedded window, sits behind its camera, has no current Camera3D, lives in a SubViewport shown without a `SubViewportContainer` (only a container forwards input) or in a native window.

A world node is also refused, nothing pressed, when an embedded window, or a Control whose mouse filter is Stop on the hovered chain, would take the event before physics picking (a `scroll` passes a Control whose `force_pass_scroll_events` is on, the default).

A press, drag, scroll or `mouse_button` press or release into a SubViewport whose `gui_disable_input` is on is refused, and `hover` or a `mouse_button` move may still aim at a world node there.

Physics picking needs the node's viewport to have `physics_object_picking` on: the root takes the project setting, a SubViewport defaults to off; a project with `display/window/subwindows/embed_subwindows` off picks, and tracks the hovered Control that `hover` and the aimed tools' cover check read, only once the window system has seen the pointer over the window.

A handler that calls `accept_event()` on the way cannot be foreseen. `pressedOn` names the `SubViewportContainer` for any target inside it. An `{element}` is checked before any event is sent: a hidden node, a node being freed, or a bare name that several nodes share (listing their paths) is refused.

Then, after the gesture's first motion to the aim point, the Control Godot hovers there must be the target, one of its children or, for a target that ignores the mouse, the ancestor that takes its clicks.

Otherwise nothing is pressed and the call fails naming what covers it, with both rects. This applies to a click, a drag's start, a hover, a scroll and a `mouse_button` press or move; a drag's end may be covered. A tooltip showing over the centre counts as covering it. Aim by `{x, y}` inside the visible part instead.

`click`, `drag`, `mouse_button`, `key` and `type_text` also answer what the gesture set off, as `fired [{node, signal, args?, frame, listeners, count?}]`: the signals emitted on the pressed node's chain (the hovered Control and its ancestors up to the root's child, a popup's `PopupMenu` but not its internal Controls, a target's own chain, a pressed `ButtonGroup` button's other buttons, and the root's `gui_focus_changed`), from the press until the settle frames end, in handler order.

`frame` counts process frames since the gesture's first mouse button, wheel or key event; a signal emitted inside a game handler is listed before the signal that handler answered, so a card's own script signal comes before its button's `pressed`.

A run of one signal on one node folds into one entry with `count`, the run's first `frame` and its last `args`; `args` is left out when empty, and an argument over 200 characters of JSON becomes `{valuePreview, valueLength}`.

`listeners` counts the Godot connections the signal had besides the bridge's and the engine's own wiring, and is null for a C# `[Signal]` (its `+=` handlers are invisible to Godot); a C# `+=` on an engine signal such as `Pressed` is a Godot connection and is counted.

`listeners: 0` on an engine signal means no connection, not that nothing reacts, since a game may poll `button_pressed`. Layout, drawing and pointer signals (the noise list), signals whose names start with `_`, tree signals and an `input_event` carrying a mouse motion are not listed.

`firedDropped` is the number of entries past the first 50 (and past 200 raw ones), present only above 0; `listenedOn` always names the bottom node of each chain listened on (`[]` when none), so an empty `fired` says where nobody emitted; `leftTree` (only when non-empty) names the topmost listened nodes that left the tree, such as a screen swap.

A `drag` listens on the pressed Control's chain, refreshed from the hovered Control after each motion and at the release, so a drop target joins; a `to` target that is a world node or a text match adds its own chain, so a world `Area2D`'s release `input_event` is listed. A drop that frees the Control under the pointer is no bridge error: `releasedOn` still names it and `leftTree` lists it.

A `key` or `type_text` listens on the focus chain: the focus owner and its ancestors in the window that holds key focus (the first embedded window that has focus, else the root; the owner may sit inside a `SubViewport` under that window), refreshed after each key. When a key moves focus, even from none, the new owner's chain joins as the focus changes, so its `focus_entered` is listed, inside a dialog or a `SubViewport` too.

With nothing focused and nothing gaining focus, `listenedOn` and `fired` are `[]`.

For a key gesture `frame` counts from the first key event, no `warning` is added, and `type_text`'s `text_changed` folds into one entry with `count` and the last `args`. `simulate_input`'s raw keys list nothing.

Two things are missed: an emission inside the very dispatch that changed the hover, for the newly hovered nodes (for keys, the follow on `gui_focus_changed` catches the new owner's `focus_entered`), and anything off the chain (an autoload, a sibling screen), for which `watch` takes signal tracks around the call.

A `warning` is added after any other when the pressed Control was a disabled `BaseButton` as the press was sent, not one the game's own handler disabled after it (`<path> is disabled, so the press set off none of its own signals`) or cannot process in a paused game (`the game is paused and <path> cannot process, so it received no input; resume, or step with frame_control`; its `fired` still lists `gui_focus_changed` and `focus_entered`).

4.8: in 4.8.0 a `BaseButton` that is disabled at the press still takes it and reads `disabled` only at the release (godotengine/godot#126403; 4.8-stable `scene/gui/base_button.cpp` L60-120, L216-227, L246-294). One enabled in between fires `pressed` (a toggle flips), and `fired` can then list it beside the warning that says the press set off nothing.

A `click` releases one frame after its press; a `drag` or a held `mouse_button` leaves the game longer to enable the button. Assert on the game's own state rather than on the warning.

### `click`

- **Does:** moves the pointer to `target`, presses, releases a frame later: `pressedOn` and `releasedOn` name the Control under the press and the release (with `doubleClick`, the second click's); `fired` lists the signals it set off.
- **Use:** `target`, `button` (`left`, `right`, `middle`; default `left`), `doubleClick`.
- **Edges:** on an item of a closed `OptionButton` or `MenuButton` popup, the button is clicked first (`aimedAt.opened`), and on an item with a submenu nothing is pressed (`aimedAt.item.submenu`), as "Drive input" says. A showing tooltip is closed before the press (as `drag` and a `mouse_button` press do).

  The engine closes it on the press too (4.7.2 `viewport.cpp` L2011), but its removal lands a frame late, and the tooltip, not the Control beneath, would be reported as hit. A raw `simulate_input` press leaves the closing to the engine.

### `drag`

- **Does:** presses at `from`, moves in a straight line to `to` over `durationMs` (default 300, at least 3 frames; in a recording, clip time: 60 movie frames a second, however slowly the game runs), each motion carrying the held button, releases at `to`. With `release: false` (default true) it stops at `to` with the button still held (`heldButtonMask` shows it), and the result adds `released: false` and leaves out `releasedOn` and `dropAccepted`.

  `pressedOn` and `releasedOn` name the Control under the press and under the release point (not the one Godot sends the release to, which is always the pressed one), `guiDragStarted` whether Godot's GUI began a drag, `dropAccepted` whether a Control took the drop, `fired` the signals it set off on the pressed Control's chain and the drop target's.
- **Use:** drag and drop, sliders, panning; `button` as `click`. `release: false` to screenshot or read what only a drag in progress draws (an aiming arrow), then end it with `mouse_button` `release` of that button.
- **Edges:** Godot starts a GUI drag only once the path passes `gui/common/drag_threshold` (10 px by default); a shorter drag is a click. A drag left held ends with a `mouse_button` release of its button, or when `stop_project` or `restart_project` releases every held button, or the bridge loses its connection.

  A `click` or `drag` while its button is held is refused (`the left button is held (a drag with release: false, or a mouse_button press); release it with mouse_button action release first.`), since Godot would drop the held payload on the press; and the bridge losing its connection cancels a held GUI drag rather than dropping it.

### `type_text`

- **Does:** types `text` into the focused Control, one key press and release a character on a US layout; `\n` is Enter, `\t` Tab.
- **Use:** after a `click` on a LineEdit or TextEdit gives it focus.
- **Result:** `fired` on the focus chain, with `text_changed` folded into one entry.

### `key`

- **Does:** taps, presses or releases one key: `key` is a Godot Key constant without `KEY_` (`Enter`, `Escape`, `Space`, `A`, `F1`, `Up`), `action` `tap` (default), `press` or `release`, `modifiers` any of `shift`, `ctrl`, `alt`, `meta`.
- **Use:** shortcuts, `ui_accept`/`ui_cancel`, holding a movement key (`press`, then later `release`).
- **Edges:** a printable key carries the character it types unless `ctrl`, `alt` or `meta` is held.
- **Result:** `fired` on the focus chain; a Tab lists `gui_focus_changed` and the new owner's `focus_entered`.

### `mouse_button`

- **Does:** moves to `target`, then presses or releases `button` (`action` `press` default, or `release`), or with `action` `move` only moves, pressing nothing and closing no tooltip (`button` ignored); held buttons stay in later motions' `button_mask`. A press answers `pressedOn`, a release `releasedOn`, a move `hoveredOn`; every action answers `fired`, a separate release on the chain of the press it follows (kept until the next press, a freed node skipped).
- **Use:** a drag by hand: `mouse_button` press, `simulate_input` `mouse_motion` events, `mouse_button` release; for paths `drag` cannot draw (`drag` with `release: false` plays the motions for a straight path, leaving the button held for a `release` here). A held button stays until a `release` of it, `stop_project`, `restart_project` or the bridge losing its connection. `move` to hover without waiting for a tooltip; `hover` waits for it.

### `hover`

- **Does:** moves the pointer to `target` (an element or a point) pressing nothing, held buttons kept in the motion, then, when Godot has a tooltip to show for the pointer, waits for it to show. That tooltip is the hovered Control's, or else the nearest ancestor's, climbing no further than a Control whose mouse filter is Stop or which is top-level (4.7.2 `viewport.cpp` L1566-1596).

  Returns `{pointer, heldButtonMask, hoveredOn, tooltip, warning?}`: `hoveredOn` the Control under the pointer (`{path, class}`, null over none), `tooltip` `{text, x, y, width, height, owner}` in viewport coordinates (`text` null for a custom tooltip with no Label; `owner` the Control whose tooltip it is, `{path, class}`), or null.

  When no Control has a Godot tooltip there, or the pointer is over none (`hoveredOn` null), `hover` reads a tooltip the game draws itself: a node in the `mcp_tooltip` group reports it through its state method (`_mcp_state()`, or `_McpState()` in C#, read as `get_game_state` reads it). The state is null or `{}` for none, `{pending: true, dueMs?}` while a tooltip is due (`dueMs` the milliseconds until it shows), and `{text, x?, y?, width?, height?}` while one shows, `text` a string or null.

  `tooltip` is then `{text, x?, y?, width?, height?, owner, state}`: `owner` the node (`{path, class}`, of any class), the rect keys present only when the state gives all four as numbers, `state` the node's whole value. A Godot tooltip has no `state` key and takes precedence over a game's.
- **Use:** checking a tooltip's text or look: hover, then `take_screenshot` with the returned rect as its `crop`. `options {tooltip, timeoutMs}`: `tooltip: false` answers right after the move; `timeoutMs` 0 to 10000, by default `gui/timers/tooltip_delay_sec` plus 1 s, raised while a game tooltip's pending state names `dueMs` to that time from its read plus 1 s, at most 10000 either way; in a recording, clip time (60 movie frames a second).
- **Edges:** Godot starts a tooltip's timer only from a motion over a Control that can process (4.7.2 `viewport.cpp` L2117, L2136), so over a pausable Control in a paused game `hover` answers at once with `tooltip: null` and the warning "the game is paused and <path> cannot process, so its tooltip timer never starts; resume, hover, then pause". A timer once started fires even if the game pauses after, so hover, then `frame_control pause`, keeps the tooltip up.

  A tooltip due but not shown in time answers the warning "no tooltip showed within <n> ms". Over a Control with no tooltip, and none on the ancestors that climb reaches, it answers at once, with no warning, except over a `RichTextLabel` that has tooltip spans: the warning is then `no tooltip at (x, y) on <path>; its nearest tooltip span is index N '<text>' at x,y,w,h, D px away; aim at it with item {index: N}`.

  A game tooltip is read once, then polled each frame, paused or not, for `timeoutMs` counted from the end of that first read, so a C# helper's first load does not use it up (the server waits for the reply 10 s past `timeoutMs`, taken as 10 s when omitted, and 30 s more when the session sends the C# state helper), and the first node in tree order showing one wins; a state with both `text` and `pending: true` is showing.

  A limit left out grows to each pending check's `dueMs` (the largest among pending nodes), as above, never shrinking and at most 10000 ms; a given `timeoutMs` is never changed.

  A C# node that frees itself inside its own state read answers nothing and the check moves on to the next; a GDScript node's `free()` there is refused, since the read holds the node locked, and answers the unreadable warning below. `tooltip: false` skips the read. With no node in the group showing or pending, the hover answers at once as before.

  A node still pending at the limit answers the warning `the game tooltip of <path> was still pending after <n> ms`. A node whose state cannot be read answers `<path> is in the mcp_tooltip group but its tooltip cannot be read: <error>`, the error as `get_game_state` gives it, except that a node with no state method reads `it has no _mcp_state method`.

  A state with neither a `text` that is a string or null nor `pending: true` (only a boolean `true` counts) answers `<path> is in the mcp_tooltip group but its state is not a tooltip: it has neither text nor pending: true`. A pending state whose `dueMs` is present but not a number of milliseconds from 0 up answers `<path> is in the mcp_tooltip group but its pending state's dueMs is not a number of milliseconds from 0 up`. Each of these ends the wait.

  A `RichTextLabel` with no spans stays silent. A `MenuBar` title's tooltip and an embedded `PopupMenu` item's are read, with a point target or an item target on the open popup (a `PopupMenu`'s items are drawn by its internal `PopupMenuItems` Control, which an element target cannot name, and which `tooltip.owner` reports, the `PopupMenu` two parents up); a native, non-embedded `PopupMenu` is out of reach.

  The hover stays on the injected pointer, from `hover`, `mouse_button` or a `drag`'s end, through the game's own `update_mouse_cursor_state`, a drop's end and a scene change, until a real mouse motion hands it back; a game that re-picks every frame sees one `mouse_exited`/`mouse_entered` pair per frame, and a physics `input_event` sees the bridge's re-pick motions as it sees the engine's own hover pick.

  The re-pick starts no tooltip the engine cancelled: after an Escape (`ui_cancel`) press, a mouse-button press or a gesture, a tooltip the re-pick re-arms is hidden before it is drawn while the pointer stays on the same Control, as for a still hand. A `hover` that moves the pointer more than 5 px, or onto another Control, arms it again (a motion with a button held does not); a `hover` at the same point shows none. A tooltip showing over the pointer (placed against the window border) stays shown: the re-pick sends no motion while one is the topmost window at the pointer, so a Control that appears under it is hovered only once the tooltip goes.

  A game whose own `_input` handles the Escape keeps a tooltip already showing or still pending, as in plain Godot; one that handles a press or a gesture in its own `_input` still loses a pending one. `repickHover: false` is not needed for an Escape-over-tooltip check. A game's own `cancel_tooltip()` call is not seen.

  With `run_project`'s `options.repickHover: false` the bridge no longer re-picks every frame, so only the game's own re-picks (which pick at the OS cursor, unreadable on a quiet run's hidden desktop), a scene change and the end of a GUI drag (a drop or a cancel) move the hover. The bridge then re-picks at the injected pointer once after a scene change and once at the end of a GUI drag, and still only when it owns the pointer with no gesture playing, no button held and the mouse not captured.

### `scroll`

- **Does:** closes a showing tooltip, moves the pointer to `target` (hit-checked as a press is, held buttons kept in the motion), then plays `notches` (1 to 100, default 1) notches one frame apart in `direction` (`up`, `down` default, `left`, `right`). A negative `notches` is refused with a pointer to `direction`, since it never reverses the scroll.

  A wheel notch is a press and a release of the wheel button in the same frame, both carrying `factor`, as Godot's Windows display server sends one (4.7.2 `display_server_windows.cpp` L6472-6499, L6577-6585); the wheel never joins `heldButtonMask`. Returns `{pointer, heldButtonMask, scrolledOn}`: the Control under the point (`{path, class}`, null over none).
- **Use:** scrolling a `ScrollContainer`, a long `ItemList` or log, or a game's wheel zoom. `options {factor, via}`: `factor` more than 0 and at most 10 (default 1, one standard wheel notch); `via` `wheel` (default) or `pan`, which sends each notch as one `InputEventPanGesture` whose delta is the direction times `factor` (down and right positive), as a trackpad does.
- **Edges:** a `ScrollContainer` moves an eighth of its page per wheel notch times `factor`, and a quarter per pan notch times `factor`, because Godot delivers every gesture event twice (4.7.2 `scroll_container.cpp` L185-230, L311-320; `input.cpp` L995-1003, L1045-1049). A child with mouse filter Stop swallows wheel events unless its `force_pass_scroll_events` is on (4.7.2 `viewport.cpp` L1763), so `scrolledOn` may name that child while nothing scrolls; a pan gesture goes to the Control under the point whatever its filter.

  Godot 4.8 reads a pan's delta as pixels, so there `scroll` scales each pan notch to move a `ScrollContainer`, `ItemList`, `Tree`, `RichTextLabel` or `TextEdit` as far as 4.7 does. `simulate_input`'s raw `pan_gesture` is sent as given on both: on 4.8 a `delta_y` of 1 is one pixel per delivery.

### `simulate_action`

- **Does:** injects an InputMap action: `{pointer, heldButtonMask}` as `simulate_input` returns.
- **Use:** driving a game by its actions (`jump`, `ui_accept`) instead of the keys bound to them. `action`, `options {mode, strength}`: `mode` `tap` (default: press, a frame, release, as `key` taps), `press` or `release`; `strength` 0 to 1 (default 1), carried by the press.
- **Edges:** an action missing from the project's InputMap is refused. A pressed action stays held until released. It goes through `simulate_input`'s `action` event, so a raw sequence can still mix actions with other events there.

### `capture_input`

- **Does:** `mode: "start"` begins capturing the session's input; `mode: "stop"` ends it and returns `{events, count, truncated, ended?}`, the events in `simulate_input`'s format (`key`, `mouse_button` with wheel notches as `wheel_*` buttons and their `factor`, `mouse_motion`, `pan_gesture`, `joypad_button`, `joypad_motion`, `action`), with a `wait {ms}` before any event 20 ms or more after the one before, timed on the game's own clock. Feed `events` to `simulate_input` to replay them.
- **Use:** `options {sources, motion}` with start only: `sources` any of `real` (a person's input to the game's window) and `sent` (every event the server's input tools play, pads included), both by default; `motion` keeps mouse motions with no button held (false by default; a drag's motions are always kept, so it replays as a drag). To record a person playing, run with `options.quiet: false` or attach, start, let them play, stop.
- **Edges:** a quiet session (a run, or an attach with `quiet: true`) gets no real input, so it captures `sent` only and start's result says so in `warning`. A gesture comes back as its raw events (a `drag` as a press, motions and a release; `type_text` as keys). Capture stops at 2000 events, waits included, with `truncated: true`.

  A capture survives its game: after a stop, restart or crash, `capture_input stop` naming the session returns what was captured before, with `ended` (`stop`, `restart`, `exit`). Only one capture runs per session; a second start is refused. The extra mouse buttons and gestures other than a pan are not captured, since `simulate_input` cannot play them.

### `simulate_input`

- **Does:** sends raw `events`, one frame apart: `key`, `mouse_button` (`button` `left`, `right`, `middle`, or a wheel notch `wheel_up`, `wheel_down`, `wheel_left`, `wheel_right` with `factor?`, default 1), `mouse_motion`, `pan_gesture {x, y, delta_x?, delta_y?}` (a trackpad pan, deltas 0 when left out), `joypad_button`, `joypad_motion`, `action` (an InputMap action with `pressed?`, `strength?`; `strength` defaults to 1 on a press and 0 on a release), `click_element`, `wait {ms}`.
- **Use:** input actions directly, curved mouse paths, precise event timing. A `wait {ms}` is game time that `time_scale` does not stretch, so in a recording it lasts its length in the clip however slowly the game runs.

  An omitted `pressed` on a key, mouse or pad button or an action is a press and a release a frame apart, on a wheel button both in one frame as `scroll` sends them; a wheel button never joins the held buttons. A motion's `relative` and `button_mask` default from the pointer and held buttons.
- **Edges:** `x`, `y` are viewport coordinates as everywhere.

### `stress_input`

- **Does:** fires `count` random inputs, one a bridge call, each drawn uniformly and seeded from `pool`, and reports `{survived, seed, iterations, stoppedAt?, drawn {actions, keys, elements}, errors, skipped}`. An action is tapped as `simulate_action` taps it, a key as `key` taps it, an element clicked as `click` clicks it. `errors` lists each new error once, keyed by message, file and line, with the `iteration` it first appeared at and its `count`.
- **Use:** `pool {actions?, keys?, elements?}` (1 to 200 entries in all), `count` (1 to 1000, default 100), `seed` (0 or more; left out, one is drawn and returned), `options {gapMs}` (0 to 5000 milliseconds after each input, default 0, of game time `time_scale` does not stretch: in a recording, clip time). The same seed and pool replay the same sequence, so a failing run is reproduced by passing its `seed` back.
- **Edges:** a draw the bridge refuses (an action missing from the InputMap, an element hidden at that moment, an unknown key) does not end the run: it is counted under `skipped` with the bridge's reason, the iteration it was first refused at and its count. The run stops at the first input the game does not answer, with `survived: false` and `stoppedAt`; otherwise `survived` means the game still runs and answers a ping at the end.

  It cannot run inside `batch_drive` (a thousand inputs outrun its deadline), and its result has no ordinary `errors` key: the run's own `errors` replace it. In a recording, each input's reply is waited on in clip frames, as the input tools' is, so a slow recorded game does not end a gapped run early.

### `gamepad_button`

- **Does:** taps, presses or releases one pad button as a pad's driver would: `button` a JoyButton without `JOY_BUTTON_` (`A`, `B`, `START`, `DPAD_DOWN`, `LEFT_SHOULDER`...), `action` `tap` (default), `press` or `release`, `device` 0 to 15.

  Without `device`, all three pad tools (and `simulate_input`'s `joypad_*` events without one) inject on the lowest id no connected real pad holds, keep that id for the game's life while it stays free, and report it as `device`; claim that pad in a game's pad-selection step as a player would.
- **Use:** actions bound to pad buttons; the d-pad moves GUI focus through the default `ui_*` bindings.
- **Edges (all three pad tools):** the injected pad never shows in `Input.get_connected_joypads` (only the real pads do), so a game that waits for a connected pad needs an OS-level virtual pad. An explicit `device` a real pad holds is injected as asked, with a `warning` naming the pad; with real pads on all 16 ids and no `device`, the call is refused.

  Real pads also feed the game unless the session was started with `shutOutRealGamepads`, which costs focus-out notifications to the game (a game that pauses on focus loss will) and leaves popups (menus, `OptionButton` lists) open, as `run_project`'s edges say.

### `gamepad_axis`

- **Does:** moves one axis: `axis` (`LEFT_X`, `LEFT_Y`, `RIGHT_X`, `RIGHT_Y`, `TRIGGER_LEFT`, `TRIGGER_RIGHT`), `value` (-1 to 1 for sticks, Y down-positive; 0 to 1 for triggers), `device`, `options {durationMs, release}` to sweep and then let go.
- **Use:** triggers, analogue strength past a deadzone.

### `gamepad_stick`

- **Does:** pushes `stick` (`left` or `right`) to `position {x, y}`, both axes each frame; `device`, `options {durationMs, release}` (`durationMs` in a recording counts clip time, 60 movie frames a second, however slowly the game runs).
- **Use:** menu navigation with a stick, character movement.
- **Edges:** a push moves GUI focus once, on the change from released to pressed; the next move needs a release first (`options.release: true`, or a push to `0, 0`).

## Time

### `frame_control`

- **Does:** `action` `pause` or `resume` sets `SceneTree.paused`; `step` advances exactly `count` (1 to 1000, default 1) drawn frames, or physics ticks with `options.unit: "physics"`, and leaves the game paused; `time_scale` sets `Engine.time_scale` to `scale` (above 0, at most 100). Returns `{paused, timeScale, processFrames, physicsFrames}`, and a step adds `frame`, `Engine.get_process_frames()` where it stopped.
- **Use:** freezing the game to inspect it; `step` with `options.screenshot: true` to capture the exact frame reached (the result adds `screenshot {path, width, height, window, viewport, warning?, …}` as `wait_for`'s does); `time_scale` to fast-forward a slow sequence.

  `pause` holds only what a paused tree stops. A `SceneTreeTimer` from `get_tree().create_timer()` keeps counting while paused, since `process_always` defaults to true (Godot 4.7.2 `scene/main/scene_tree.cpp` L802, L1915), so a scene whose waits use one carries on; so does a node or tween whose process mode is Always.

  To hold such a scene, slow it with `time_scale` (a timer or tween made with `ignore_time_scale` counts on even then), or have the game create its timers with `process_always` false. No hold stops them all: the engine's suspend is not reachable from scripts.

  `step` with `options.until`, any `wait_for` condition but `frames` or `output` (a `text` one takes `match` too, and so does a `property` or `state` one with a string `equals`), stops on the first stepped frame that meets it and stays paused there, so every read tool, a screenshot included, sees that frame. With `until`, `count` is the most frames the step runs, 1000 when left out (still 1 without `until`; 1 to 1000).

  The condition is checked after each stepped frame, never before the first (so an `until: {node, stable: N}` counts stepped frames and needs a `count` above N), so a step runs at least one frame even when the condition already holds: at the frame's draw with the process unit, as the next physics tick starts with `options.unit: "physics"`.

  The result adds `met` with `value` (`args` for a signal), or `last` when not met (a signal has none), and `failedChecks` and `mutedErrors` when expression checks failed or raised muted engine errors, as `wait_for` reports them.

  An `until` never met runs `count` frames, stays paused and answers `met: false` with `last`: a result, not an error. It works from a running game too: "run until X, then freeze" is `frame_control step {count: 1000, options: {until: X}}`; a stop further than 1000 frames (about 17 s) away takes a `wait_for` on an earlier sign first.
- **Edges:** an editor session (`run_editor`) is refused: `frame_control does not pause or step an editor session.` Nodes whose `process_mode` ignores pause keep running. A step counts drawn frames, so it is refused while the window is minimized or in low-processor mode, and a step whose frames stop being drawn fails at its deadline (10 s + 100 ms a frame, load-adjusted), leaving the game paused.

  A step fails if the game pauses itself midway, unless its `until` is met on that frame or tick. While a step or a `capture_frames` runs, other steps, `pause` and `resume` are refused. On a headless game a step with `options.screenshot` fails with `take_screenshot`'s headless refusal, in place of the no-draw refusal a step without a screenshot still gets.

  `until` is refused on `pause`, `resume` and `time_scale` (`options.until applies to step only.`; `options.input` likewise, `options.input applies to step only.`), and with a `frames` condition (`frame_control step's until takes any wait_for condition but frames: count is the most frames a step runs.`) or an output one.

  The output refusal reads `frame_control step's until takes any wait_for condition but output: a step waits on the game's frames, not its printed lines.` Its other conditions are refused as `wait_for` refuses them, `uiChanged` with no pending baseline included, before any frame runs.

  A condition that cannot be met (an ambiguous unique name) fails the step with `wait_for`'s text, the game left paused at that frame. A `state` until (`until: {node, state, equals}`) reads the node's state after each stepped frame as `wait_for` does, a C# node's through the C# helper, so it stops on the frame a game's own key reaches a value. A signal `until` is connected when the request arrives, so a signal emitted before the first stepped frame is met at that first frame.

  `step` with `options.input` sends `simulate_input`'s raw events (`key`, `mouse_button`, `mouse_motion`, `pan_gesture`, `joypad_button`, `joypad_motion`, `action`; at most 100 written events and 2000 sent) inside chosen stepped frames: each entry takes `frame`, the 0-based stepped frame it is sent in (0 when left out), and runs under the session's input gate as an input tool does.

  A `wait` or a `click_element` entry is refused (a step's input is placed by frame), as is any `options.input` with `unit: "physics"`, a `frame` that is not a whole number 0 or more or lies past the step's last frame, and an unknown type (`simulate_input`'s `events[<i>] has type …`).

  Each event is sent at its frame's `process_frame`, before that frame's nodes process, so `_input`, `gui_input` and `is_action_just_pressed` in `_process` see it in that frame. `_physics_process` sees a press at the next physics tick, one frame later than a real event, which the engine flushes between frames.

  A riding click reaches a world node's `input_event` one physics tick late as well, so place a world click no later than the step's last frame minus 1. Events of one frame are sent in list order; a frame the window does not draw sends nothing and does not move the schedule on.

  A `{type: "repeat", count, every, frame?, events: [...]}` entry sends its `events` (1 to 100) `count` times (a whole number 1 to 1000), `every` frames apart (a whole number 1 or more), the first iteration starting at the entry's `frame` (0 when left out), so an action is held or an input repeated without a script. Each inner entry's `frame` is counted from its iteration's start, and an inner `pressed`-less entry presses and releases a frame apart as a plain one does.

  A repeat's inner entries may not be a `repeat` (`repeats do not nest: write the inner pattern as events`), a `wait` or a `click_element`; a refusal names the entry as `options.input[<i>].events[<j>]`. The 100 cap counts a repeat as 1 plus its inner entries, and the events it expands to count against the 2000 sent (`options.input expands to <n> events; at most 2000 are sent.`).

  A repeat whose last event falls past the step's last frame is refused whole: `options.input[<i>] repeat reaches frame <f>, past the step's last frame <last>; lower count or every, or raise the step's count.` The expanded events keep list order, and an event of a repeat shares a frame with a plain entry in the order their entries were written.

  A `key`, `mouse_button` (not a wheel notch), `joypad_button` or `action` with `pressed` left out is a press at `frame` and a release at `frame + 1` (an action's release carries no `strength`), which must fall inside the step (otherwise refused naming `pass pressed: true and a release event, or raise count`).

  With `pressed` given, the event is sent as it is. A step with input takes the `uiChanged` baseline first when none is pending, so `until: {uiChanged: true}` stops on the frame that input's effect shows; a refused step leaves no baseline pending.

  When `until` is met before the last frame, the result adds `inputNotSent`, the events left unsent (a press-and-release entry counts as two). A step with input adds `held: {keys, mouseButtons, padButtons, actions}` when anything is still pressed, presses made before the step included, all four lists present; release them with `simulate_input` or the matching tool.

  A pad event on a connected real pad adds `simulate_input`'s warning, `Device N is a connected real pad (<name>); its own input mixes with what is injected there.`, as `warning` (several are joined with a space).

  An event the game cannot play (an unknown key, an action not in the InputMap) fails the step at its frame with `event <i>: <reason>`, leaving the game paused there. Any failed step whose input leaves something held (a pause changed by the game, a stall, a condition that cannot be met, a screenshot that cannot be saved, an event failure) ends its error with `; held: ` and the `held` object.

### `capture_frames`

- **Does:** saves the game's frame at each of a list of moments in one call, with no round trip per frame: `{folder, files, width, height, window, viewport, warning?, points: [{at, frame, file, gameSeconds, late, values?, trackErrors?}], shared, stopped?, missed?, call?, start?, captureFolder?}`, paths only, no images.

  `folder` is the directory of the PNGs and `files` names each distinct one once, in the order first taken; a point's `file` is its index into `files`, `frame` the engine frame it was taken in, and `shared` counts the points that took a file an earlier point took (a game running slower than the points are spaced shares frames).

  `window` and `viewport` are the first frame's, and `warning` its letterbox warning, after a copy-failure warning below, joined with "; ". A capture stopped before its first point has empty `files` and `points` and no `folder`, `width`, `height`, `window` or `viewport`.
- **Use:** frames at set points of an animation or a timer-driven sequence. `at` (1 to 1000 ascending seconds, each 0 to 120), or `options {every, for}` for evenly spaced points, always including one at 0 (`every` 0.5 with `for` 1 gives 0, 0.5 and 1.0, and with `for` 1.2 the same; the point at 0 counts against the 1000-point cap, so 1001 is refused with "makes 1001 points", and an `every` longer than `for` is refused); `options.crop` as `take_screenshot`'s.

  `options.path`, a `.png` stem, also copies the frames to files numbered from it: frame k of the n distinct files lands at `<stem>-<k>.png`, k zero-padded to the width of n (`anim.png` gives `anim-00.png` to `anim-11.png` for 12 files). Only the checkout's `.tmp` folder or the main checkout's `.tmp` folder accepts it, checked as `save_screenshot` checks a path.

  `res://` stays in the project, so it fits only a project inside a `.tmp` folder, and a `.tmp` folder that is itself a junction leading elsewhere is refused.

  A path elsewhere is refused with "options.path on capture_frames writes only into the checkout's or the main checkout's .tmp folder", and one for a project in no git checkout with "<path> is refused: capture_frames writes only into a git checkout's .tmp folder, and <project> is in no git checkout".

  Every name the points could give is checked before the capture starts, and each file again at its write; an existing name is refused unless `options.overwrite` is true. `folder` and `files` then name the copies, and `captureFolder` the capture's own folder under `.godot/godot-mcp/screenshots/`, which keeps every frame.

  A copy that fails does not fail the call: the result stays whole, `folder` and `files` name the frames under `.godot/`, there is no `captureFolder`, the copies this call made are removed, and a top-level `warning` reads "the frames could not be copied to <frame name>: <reason>; they are kept in <captureFolder>".

  Each copy that cannot be removed adds "; the copy <copy> could not be removed: <reason>" to the warning. A capture that took no frame writes nothing. A `batch_drive` step with `options.path` is refused.

  The seconds are game time from the call's start, the sum of each frame's delta, so they follow `Engine.time_scale` as the game's own timers do. `options.call {node, method, args?}` calls a method in the clock's first frame, before the nodes process it, so the points count from the method's entry with no round trip between: capture the frames of an effect the method starts. A scratch root's `PlayStep` takes a step's name there (the scratch protocol under `run_scratches`).

  The point at 0 is taken in the clock's first frame, after `options.call` has run, so it is one frame into the motion, not the pose before the call; a frame from before the call needs `take_screenshot`, or `start.call` with the start's clock. A coroutine is not awaited (it runs to its first `await`), and the result adds `call: {value}`, its return value as `call_method` returns it (`{valuePreview, valueLength}` past 2000 characters).

  Or `options.call {tool, args?}` calls a game tool, a C# method the game marks `[GodotMcpTool]`, by its name as `list_game_tools` lists it, with `args` an object keyed by parameter name as `call_game_tool` takes it; the result's `call` is then `call_game_tool`'s `{tool, value, type, build?}`, and a tool that returns a `Task` is not awaited: `call` reads `pending: true` with a null `value`.

  A call refused as `call_method` or `call_game_tool` refuses it fails the capture with no frames. An error the method raises does not: the capture goes on, the call is `{value, raised}` with `raised` the first such error's message, and the error is in `errors`, as `call_method` answers it.

  `options.start {node, property, equals | exists | expression | signal, edge?, timeoutMs?, then?, call?}` is a condition laid out as `wait_for`'s, of kind `exists`, `property`, `expression` or `signal`, that the clock waits for: the points count from the frame it is met, not from the call, so a round trip after a `wait_for` does not shift them. `equals: null` there waits for a present null, as in `wait_for`; `start` takes no `match`.

  A `signal` start (`{node, signal}`) is met at the first check after the emission, as `wait_for`'s signal wait is, and `start.call` runs after the signal is connected, so the emission its own call causes is caught. `edge` is refused (`options.edge applies to exists, property and expression waits; this condition is signal.`), and so is `timeoutMs: 0` (`timeoutMs 0 checks once, which a signal wait cannot do; give it a timeout.`).

  `start.then {call?, timeScale?}` runs in the met frame as `wait_for`'s `options.then` does (`call` first, then `timeScale`; `record` is refused: `options.start.then.record applies to wait_for only.`), and the capture's own `options.call` runs after it, in that frame, where the clock starts. A start already true at the call starts the clock at the next process frame, as a capture without one.

  `start.call` takes `options.call`'s shape (a method call or a game tool) and makes the call that causes the change the start waits for: the bridge waits one frame, takes the start's baseline check (for an `edge` start, its first false check), then makes the call, so the start sees the rise its own call makes.

  The clock starts in the frame the start is met, which with a call can be the call's own frame, and `start.timeoutMs` counts from after the call. `start.call` is allowed without `edge`, and `options.call` still runs after the start is met.

  A change made by an earlier tool call can rise and fall before the next call's first check, since that call reaches the game 0.2 s to seconds later.

  Put the call that causes the change in the same request (`start.call`, or `wait_for`'s `options.call`).

  A `start.call` the bridge refuses fails the capture with its error and takes no frames; an error its method raises sets `start.call.raised` and lands in `errors`, and the capture goes on.

  Another kind is refused: `options.start takes an exists, property, expression or signal condition; this condition is {kind}.` (a start given `uiChanged`, `true` or `"now"`, is of kind `uiChanged`, one given `text` or `under` of kind `text`, one given `stable` of kind `settled`, one given `state` of kind `state`, and one given `output` of kind `output`, whatever else it carries)

  A bad `start.timeoutMs` or `start.then` is refused with `wait_for`'s texts (`timeoutMs must be between 0 and 120000.`, `options.then needs call, timeScale, pause, record or a mix.`).

  The result adds `start: {met: true, frame, args?, call?, then?, failedChecks?, mutedErrors?}`, `args` being a signal start's emission arguments, `call` being `{value}`, the start call's return value, reported when the start is met and when it times out; `frame` being `Engine.get_process_frames()` where the start was met.

  `start.timeoutMs` counts real time (not load-adjusted, and not clip time in a recording), defaults to 10 s (0 checks once, at the call) and is added to the capture's allowance, at most 600000 ms in all. A start that times out is still a success: `stopped: true`, empty `points` and `files`, `missed` every point, and `start: {met: false, last?, call?}` (no `last` for a signal start).

  `options.tracks {properties?, expressions?}` reads values beside the images, laid out as `watch`'s `tracks` (`properties: [{node, property, name?}]`, `expressions: [{name, expression, node?}]`; `minDelta` is refused, since every point keeps its value), 1 to 32 together.

  Each is read at the `frame_post_draw` its point's image is grabbed at, so a value is the one that image shows, and each point adds `values: {<track>: value}`, keyed as `watch` keys a track (its `name`, else `node:property` as given).

  A read that fails gives null and `trackErrors: {<track>: message}`, and the capture goes on. A missing node or property, or an expression that does not parse, refuses the capture before its clock starts. `signals`, `monitors` and `audio` are refused (`options.tracks.signals is refused: capture_frames reads property and expression tracks only; watch records signals, monitors and audio.`), as are empty tracks and two tracks keyed alike.
- **A headless game** is refused as `take_screenshot` refuses it, before the busy and paused refusals below.
- **Edges:** a point is taken in the first frame at or after it, and `late` says by how many seconds; points due in the same frame share one file. Refused while the game is paused (its game time does not advance; step it with `frame_control` and `options.screenshot` instead) and while a `frame_control` step runs; while it runs, `pause`, `resume`, a step and another capture are refused.
- **Cost:** each frame is encoded and written to PNG on a worker thread, at most 8 at once (past that, on the game's main thread), so the game clock keeps its pace; the main thread still pays the frame's read-back, about 4-11 ms at 1920x1080. The reply comes once the last file is complete, and a file is named `<UTC stamp>-<pid>-<process frame>.png`. `options.crop` makes each frame cheaper still.

  It ends at `options.timeoutMs` (default the last point + 10 s + 100 ms a point, load-adjusted; 1 to 600000) and then answers the frames taken with `stopped: true` and `missed`, the points not reached, still a success: under a small `time_scale`, raise `timeoutMs`.

  A game that pauses itself partway stops its clock, so it ends the same way.

  A call refused as `call_method` refuses it, or whose call Godot itself refuses (`Error calling method from 'callv'`, such as a vararg method like `emit_signal` given too few arguments), fails the capture with that error and no frames, as it does for `wait_for` and `watch`; a method that raises an error (a GDScript runtime error or C# exception cannot be caught, so the bridge's error feed is read across the call) does not, and the error comes back as `call.raised` and in `errors`.

### `watch`

- **Does:** samples properties and expressions of the running game once a frame over a window, beside every other tool, and returns each track's change points.

  `action` `start` begins a watch and answers after its first frame with `{startFrame, tracks, call?}` (and the signal, monitor and audio keys below), each track as resolved (`name?`, `node` as an absolute path, `property?`; a named property track keeps its `node` and `property` beside `name`); `stop` ends the watch, or collects one whose window has ended, and answers its timeline; `run` starts one, waits out its window and answers the timeline in one call.

  The timeline: `{startFrame, frames, gameMs, wallMs, clockErrorMs?, paused?: [[from, to]], stopped?, call?, warning?, tracks: [{name?, node?, property?, first, last, changes, points: [[frame, gameMs, value, at]], dropped?, cut?, min?, max?, minAt?, maxAt?}]}`, plus the signal, monitor and audio keys below when those tracks are watched.

  `startFrame` is `Engine.get_process_frames()` at the watch's first frame (`get_physics_frames()` with `unit: "physics"`), so it lines up with `get_game_state`'s `frame` and `frame_control`'s `processFrames`; every `frame` counts from 0 there, paused frames included, and a point's `gameMs` is the game time since then.

  `at` ends every point, signal event and audio voice: its time on the drive clock in ms (to 0.1), the clock `wait_for`'s `metAt` and `batch_drive`'s `startMs` and `endMs` are on, so a watch's items compare with them directly, and the watches of two games (a host and a guest) line up on `at`. A point's and a voice's `at` is the start of its frame, shared by every item of that frame; a signal event's is its own, mid-frame. `at` is null when the session's clock cannot convert it.

  `clockErrorMs` is the half-width of the clock's bounds, in ms: one value for the whole timeline, since every item is converted from one reading of them, and present only when at least one `at` converted. Before converting, a `stop` or `run` on bounds wider than 2 ms, or missing, sends one extra clock ping, as a met `wait_for` does: about a frame, up to 0.5 s if unanswered. `start`'s reply carries no `at`.

  A watch has no clip time: in a recorded session `at` is still drive time. It samples unpaused frames only, so a gap in `at` between two points includes paused wall time that `gameMs` does not. Monitor `spikes`, `minAt`/`maxAt` and `heard` ranges stay frame-only.

  `frames` and `gameMs` count the unpaused frames sampled and their game time, `wallMs` the real time from the first frame to the window's end. `stopped` is `stop` when a `stop` ended the window early and `deadline` when its deadline did; left out, the window ran full. `call` is the run's `options.call` result, which takes `{node, method, args?}` or a game tool's `{tool, args?}` and answers as `capture_frames`' does, a `PlayStep` name included.
- **Use:** to learn how values moved over a stretch of play: `run` for one value or several in one call; `start`, drive with any tools, `stop` when the stretch is your own input, a `wait_for` or a step.

  `wait_for` waits for one condition and says when it held; `capture_frames` keeps images (and, with `options.tracks`, the values of property and expression tracks at each image); a watch keeps numbers and values, every frame it runs. `tracks {properties: [{node, property, name?, minDelta?}], expressions: [{name, expression, node?, minDelta?}]}`, 1 to 32 tracks together.

  A property is a name or a path into one (`position:x`, `modulate:a`), read with `get_indexed`, so a non-exported C# field Godot can marshal reads too.

  An expression is a Godot `Expression` with `wait_for`'s inputs, `root`, `tree`, `Input`, `Engine` and, when the track names a `node`, `node` (also its base instance): `{name: "focus", expression: "root.gui_get_focus_owner()"}`, `{name: "screens", node: "Main/Safe/Screens", expression: "node.get_children()"}`; a Node in a value reads as its path. A track is keyed by its `name`, else by `node:property`; the keys must be unique.

  `window` is exactly one of `{frames}` (1 to 7200 unpaused frames, physics ticks with `unit: "physics"`) or `{gameMs}` (1 to 120000 ms of game time, the sum of each unpaused frame's scaled delta, so it follows `Engine.time_scale` as the game's own timers do); `start` defaults to `{frames: 600}`, `run` needs one.

  `options {call, unit, budgetMs}`: `call {node, method, args?}`, or `{tool, args?}` for a game tool as `capture_frames` takes it, is called in the watch's first frame, before its first sample, so the window counts from the method's entry (a coroutine is not awaited), and `start`'s and `run`'s replies add `call: {value, raised?}` (`call_game_tool`'s `{tool, value, type, build?}` for the tool form); `unit` is `process` (the default) or `physics`.

  A refused `call` ends the watch with its error; an error the method raises sets `call.raised` and lands in `errors`, and the watch starts.

  `minDelta` (above 0, numeric tracks only) keeps a sample only when it moved at least that far from the last one kept (an int or float by its difference, a vector when any component did): `minDelta: 1` on a tween's `position:y`. Between `start` and `stop` any tool runs: input, `wait_for`, `capture_frames`, `get_game_state`, `run_script`, `frame_control`'s `pause`, `step` and `resume`.

  In `batch_drive`, `start` and `stop` are steps like any other (a later step cannot read an earlier one's result), a `run` step holds the batch for its window inside its 300 s, and a watch the batch leaves running keeps running.
- **Signals:** `tracks.signals: [{node, signal, stack?} | {group, signal, stack?}]` (at most 16, connecting at most 200 nodes) records every emission as `events: [[frame, gameMs, node, signal, args, at, stack?]]`, in emission order across tracks, plus `eventCounts: {"<node>:<signal>": n}` counting all of them.

  A group is resolved once at start: a member without the signal is listed in `skipped` (in `start`'s reply and the timeline), and a node joining later is not followed.

  `start` lists `signals: [{node | group, signal, connected, stack?}]` (`stack: true` only on a track that set it); a node and signal two tracks name is connected and counted once, under the first track, so a later track can show `connected: 0`.

  A signal is stamped with the frame it fires in, so one emitted beside a value set in frame N's `_process` reads N while the value shows at sample N+1; an emission before the first sample (an `options.call`'s) is frame 0, one in a paused frame is still recorded, and a freed emitter's signals just stop.

  `stack: true` on a signal track (default false) ends each of its kept events with `stack`, the call stack of the emission: up to 10 GDScript frames then up to 10 C# frames, each language's most recent first, each `"<file>:<line> in <function>"` as the error log writes a stack, from `Engine.capture_script_backtraces` with every frame of the bridge's own scripts left out.

  A connection that two tracks share (a group and a node naming one node) captures a stack when either asks for one (`[]` when the emission has no script frame, as in a release export).
  The emitter's node path is in every event; `stack` says which code emitted it. An emission past the 300 kept is counted without one, and a track without `stack` is unchanged. A property or expression track has no stack, since it is read at the frame's start, after the write: to find who moves a value, watch its signal (`value_changed`, `item_selected`) with `stack: true`.
  `at` is the last item of every point and voice, and of an event but for its `stack`.

  `events` keeps at most 300, shared fairly across signal tracks, each keeping its earliest, with `eventsDropped` counting the rest; an argument over 200 characters comes back as `{valuePreview, valueLength}`. A C# `[Signal]` is a Godot signal and is watched by its name without the `EventHandler` suffix; a plain C# `event` is not.
- **Monitors:** `tracks.monitors: ["frame_ms", "frame_work_ms", "object/nodes", "<custom id>"]` (at most 16; monitors alone are a watch) reads performance monitors each sampled frame and answers `monitors: [{name, samples, p50, p95, p99, max, maxAt, mean, spikes?, custom?, nonNumeric?, over?}]`, summarised by the game at the end, so a 7200-frame series costs no more on the wire than a short one.

  `frame_ms` is the wall time between one frame's start and the next's (`Time.get_ticks_usec()`), in ms to 3 decimals: physics, process, draw and the frame cap's wait together, so a 60 fps quiet run idles near 16.7. Its `over: {budget, count, frames}` counts the readings over `options.budgetMs` (0 to 10000; by default 1.5 frames of the game's `max_fps`, else of 60 fps: 25 ms), `frames` being how many readings there were, and its `spikes` are the readings over budget.

  `frame_work_ms` is a frame's own work in ms to 3 decimals, from its `process_frame` (the watch's sample, before the nodes' `_process`) to `RenderingServer.frame_pre_draw`: the nodes' `_process`, deferred calls and the sampler's own cost, without the frame cap's wait, vsync, the draw or the physics ticks.

  It has no `over`; its `spikes` are its highest readings. A frame has a reading only when it was sampled and drawn, so a paused, headless, minimized or low-processor frame has none, and `samples` counts the readings. It is refused with `options.unit: "physics"`, as `frame_ms` is.

  A built-in monitor is named by Godot's own name for it (`Performance.get_monitor_name`): `object/nodes`, `object/orphan_nodes`, `raster/total_draw_calls`, `raster/total_objects_drawn`, `video/video_mem`, `pipeline/compilations_draw`, `physics_2d/active_objects`, `audio/driver/output_latency`, … (59 in all); its `spikes` are its highest readings, left out when it never changed.

  A custom monitor is the id the game gave `Performance.add_custom_monitor` (`custom: true`), and a built-in name wins over a custom id of the same name. Percentiles are nearest-rank; `maxAt` is the frame of the first maximum; `spikes` are `[frame, value]`, at most 20, highest first. `start` lists `monitors: [{name, custom?}]`.
- **Audio:** `tracks.audio: {players: {under?}}` follows every `AudioStreamPlayer`, `AudioStreamPlayer2D` and `AudioStreamPlayer3D` at or under `under` (default the root), found at start or added during the window, and answers `audio: {voices: [[frame, gameMs, event, path, {stream?, bus?, maxPolyphony?, position?, reason?}, at]], voiceCounts: {"<path>": {starts, ends}}, voiceCountsCut?, voicesDropped?, voicesCut?, playersFollowed?, playersSkipped?}`.

  `tracks.audio: {buses: ["Effects", "Music"] | ["*"], thresholdDb?}` reads bus levels instead of, or beside, `players` (see Buses below).

  `audio` with neither `players` nor `buses`, or an empty `under`, is refused, and an `under` that does not exist gets the not-found text every tool uses. `start`'s reply adds `audio: {driver, mixRate, bridgeMuted, players?: {count, playing: [{path, stream, bus, ...}]}, playersSkipped?, buses?, busesSkipped?}` (the `players` keys with a players track): what plays at that moment, so `watch run` with a one-frame window is the read of "what is playing now".
  - **Events.** `start` is a new playback (a voice), carrying its `stream` (its resource path, `res://x.tscn::<id>` for one embedded in a scene, or `{class}` when it has none), its `bus`, `maxPolyphony` when above 1, and for a 2D or 3D player its global `position`, not the playback position, null outside the tree.

    `pause` and `resume` are `stream_paused` flipping, which follows the player's oldest voice, so a new voice on a player whose oldest is paused reads no `pause` and a later `resume` can come with none before it. `end` is the player holding no playback, with `reason` `finished` (the sound ran out), `stopped` (no `finished` signal and the player still there: a `stop()`) or `freed` (the player was freed).

    A `finished` voice and a `stopped` one are told apart by the signal the player emitted since the last sample. Voices are read in paused frames too.
  - **Offsets.** With `unit: process`, a `play()` in frame N's processing reads as a `start` at N+1 and one in a physics tick at N, as a value set in frame N shows at sample N+1; an `end` is the frame that first finds no playback.

    A `start` says the game asked for the sound, not that it was heard: a quiet run mixes on the Dummy driver (`driver`; unless `options.audible` keeps the real one), where nothing reaches a speaker, and `bridgeMuted` says the bridge holds the Master bus muted.
  - **Counts.** A voice already playing at `begin` is in `start`'s `players.playing`, and its later `end` counts (`starts: 0, ends: 1`): an `end` with no `start` is a voice `start`'s `players.playing` listed. A polyphonic restart (`max_polyphony` above 1) is a second `start` with no `end` between.

    A path is fixed when the player is first followed, so a pooled player moved elsewhere keeps its first path. A player already playing that is moved into `under` from outside it, during the window, reads a `start` for its old voice.
  - **Caps.** At most 200 players are live at a time (a freed one makes room); the rest are counted in `playersSkipped`, and `playersFollowed` counts only those added during the window.

    The bridge keeps at most 300 voices per player and 1000 per watch; the server keeps 300 voices shared fairly across paths, each keeping its earliest, the earliest players first, with `voicesDropped` counting every voice left out (the bridge's cap and the share) and `voicesCut` the loss to the result's 40000-character budget.

    `voiceCounts` keeps the 100 paths with the most starts and ends and counts the rest in `voiceCountsCut` (present only above 0). A stream value over 200 characters comes back as `{valuePreview, valueLength}`. A player made, played and freed within one frame is never seen.
  - **Buses.** `buses` names the buses to read (at most 16, each once, as the Audio bus layout shows them) or `["*"]` alone for every bus at start, Master included, the first 16 by index, the rest counted in `busesSkipped` (a bus added later is not followed). Each unpaused sampled frame reads the largest left or right peak over a bus's channels, its `volumeDb` and `mute`; paused frames are not read, as property tracks are not.

    A name is resolved at every sample: a bus missing at start is listed `{name, missing: true}` in `start`'s reply and read from any sampled frame it exists in, and one removed or renamed during the window is skipped while it is gone, so `sampledFrames` counts the frames it was read.

    `start`'s reply lists each bus as `{name, index, volumeDb, mute, solo, send, effects: [class]}`. The timeline's `audio.buses` is `[{name, heard: [[fromFrame, toFrame]], heardFrames, sampledFrames, heardCut?, peakMaxDb?, peakMaxAt?, volumeDb?: {first, last, changes}, mute?: {first, last, changes}}]`, plus `busesSkipped?`; `volumeDb`, `mute`, `peakMaxDb` and `peakMaxAt` appear once the bus has been read. A buses-only watch has no `voices`, `voiceCounts` or `voiceTotal`.

    `heard` lists the runs of sampled frames whose peak was above `thresholdDb` (-100 to 0, default -60, Godot's `audio/buses/channel_disable_threshold_db`), broken by a paused frame, at most 50 a bus (the first 25 and the last 25, the rest counted in `heardCut`, which the 40000-character budget can also raise). Peaks are rounded to 0.1 dB and volumes to 0.01 dB; `peakMaxAt` is the frame of the first maximum.

    The peak is read after the bus's volume, mute and solo, so a bus that is not soloed while another is reads -200, and `heard` follows what reached the mix. With the bridge's `mute`, Master reads -200 while the buses that send to it still read their own levels: watch those by name. In a quiet or headless run audio is mixed in bursts of about 93 ms, so a sound shorter than about 81 ms may never reach a peak read: a voice's `start`, not `heard`, says whether a sound fired.
- **Edges:** each frame is sampled as it starts, before the nodes' `_process` (at `process_frame`, or `physics_frame` with `unit: "physics"`), so a value set in frame N shows at sample N+1. A frame that finds the game paused is neither sampled nor counted toward the window, and is listed in `paused`; a `frame_control` step's frames are unpaused, so a watch started on a paused game and then stepped samples exactly the stepped frames.

  `points` are the change points, each `[frame, gameMs, value, at]`: a sample is kept when it differs from the last one kept (numbers within 1e-6, or by `minDelta`; containers member by member), the first always.

  A track keeps its first 200 and last 50 change points and counts the ones between in `dropped`; `changes` counts every change point after the first, dropped and cut ones included; `first` is the first point's value (null when nothing was sampled) and `last` the last sample's; `min`, `max`, `minAt` and `maxAt` (frames) cover every sample of a numeric track, per component for a vector (`{x, y}`).

  A value over 200 characters of JSON, in a point, `first` or `last`, comes back as `{valuePreview, valueLength}`.

  A timeline over 40000 characters (`at` counted) loses points from the middle of its longest tracks first, each track counting its loss in `cut` and keeping at least its first and last point.

  A property track whose node is freed reads `{"$freed": true}` once and stops.

  An expression that fails reads `{"$error": "<text>"}` (`its node <path> was freed` once its node is gone), kept again only when the text changes, and goes on sampling, so it recovers when the thing comes back; its failures are not in the call's `errors`.

  An engine error raised directly by a native method an expression calls (`get_child(0)` before the child exists) is kept out of `errors` too (a `wait_for` or step-until expression is muted the same way, but counts what it dropped in `mutedErrors`), and the track reads the null the method returns.

  An error from game code the expression calls (a `push_error`, a script or C# error, an engine check failing inside a game method) still lands, as does any error raised outside the expression.

  A GDScript game's `push_error` lands only in a build that records call stacks (any debug build, or a release export with `debug/settings/gdscript/always_track_call_stacks`).

  Refused at start: a missing node, with the not-found text every tool uses; `'<path>' has no property '<name>'.`; `The expression of track '<name>' does not parse: <error>`; a `minDelta` track whose first read is neither a number nor a vector, `minDelta applies to a numeric track (an int, a float or a vector); track '<key>' reads <type>.` (so a `minDelta` expression runs once more at start).

  Also refused at start: `Two tracks are keyed '<key>'; give one of them a different name.`; no track, or more than 32; `window needs exactly one of frames or gameMs.`; `stop takes no tracks, window or options: it ends the watch that runs and returns its timeline.`

  A `call` refused as `call_method` refuses it, or raising an error, fails the `start` or `run` and ends the watch before it samples.

  One watch runs per game run: `A watch is already running on this game; end it with watch {action: "stop"} before starting another.`; `The last watch's window has ended and its timeline is not collected yet; collect it with watch {action: "stop"} before starting another.`

  While a `run` waits, a `start` or `stop` gets `A watch run is still running on this game; it answers when its window ends, and no other watch can start or stop until then.`

  A `stop` with nothing to collect says why: `No watch runs: none has started in this game run (restart_project and stop_project drop a watch); start one with watch {action: "start"}.`, `No watch runs: the last one's timeline has already been returned; …` or `No watch runs: the last one was dropped when the connection to the server ended; …`.

  A `stop` that lands before a starting watch's first frame makes that `start` fail with `The watch ended before its first frame; start it again.` The deadline is the window's allowance (10 s + 100 ms a frame, or `gameMs` + 10 s, at most 600 s): a started watch holds it in real time, lengthened by the time it spends paused (up to 600 s more), and a `run` is released when it passes in load-adjusted time; either way the watch ends with what it has and `stopped: "deadline"`.

  `restart_project`, `stop_project` and a `detach_project` drop a watch. Expressions and `options.call` run game code, an expression every sampled frame, so write expressions that only read; the tool is annotated destructive for that, and agents keep it in the `read` class.

  A `run_script` that holds the main thread holds the watch's frames with it. Monitors: `frame_ms` has no reading for the watch's first frame, a paused stretch does not read as one long frame, and an `options.call` that stalls its frame shows in the next reading.

  A hitch reads as one long frame (a 300 ms stall reads about 301-303) followed by one near 0, since Godot skips the next frame's wait to catch up. `frame_work_ms` excludes the physics ticks of its frame, which run before the watch's sample.

  `raster/*` counts 2D draws as well as 3D, and `memory/static` moves while a watch records because the watch's own buffers grow. `pipeline/compilations_*` are cumulative and stay 0 under the Compatibility renderer. A custom monitor whose first read is not a number is refused at start; a later non-number, or an id the game removed, counts in `nonNumeric`.

  Refused at start: `'time/fps' is set once a second, so read per frame it repeats one value and hides which frame was slow; watch 'frame_ms' (the time between frames) or 'frame_work_ms' (the frame's own work) instead.` (and `time/process`, `time/physics_process`, `time/navigation_process`).

  Also refused at start: `frame_ms measures process frames; drop options.unit "physics" or the frame_ms monitor.` (and the same for `frame_work_ms`); `options.budgetMs applies to the frame_ms monitor; add "frame_ms" to tracks.monitors or drop budgetMs.`

  Also refused at start: an unknown name, `No monitor '<name>': not one of Godot's 59 built-in monitors (such as object/nodes or raster/total_draw_calls), not frame_ms, and no custom monitor has that id; a game registers one with Performance.add_custom_monitor.`; more than 16 monitors, or one named twice.

  `warning` says when a reading misleads: frame_ms in a Movie Maker recording, however it was started (it measures rendering speed, not what a player sees), a `raster/*` monitor while no frame was drawn (minimized, headless or low-processor mode), and sampling that averaged over 2 ms a frame, which slows the frames it watches.

  An audio track adds a warning when Master was read while the bridge muted it (the buses that send to it still read) and when a sampled frame ran at an `Engine.time_scale` other than 1, which audio does not follow, so a voice's length in `gameMs` is its length in seconds times `time_scale`; the warnings are joined with `; `.

  Refused at start for audio: `tracks.audio needs players or buses: …`; an empty `buses`, an empty bus name, a bus named twice, more than 16 buses, `"*"` beside another name (`tracks.audio.buses takes "*" alone: …`); a `thresholdDb` outside -100 to 0 (`tracks.audio.thresholdDb must be between -100 and 0; got <value>.`) or without `buses`.

### `wait_for`

- **Does:** waits until `condition` holds, checked each frame (the server polls an output wait), exactly one of `{node, exists}`, `{node, property, equals, match?}`, `{node, signal}`, `{expression}`, `{uiChanged: true | "now"}`, `{gameMs}`, `{frames}`, `{text, match?, under?, exists?}`, `{node, stable: N, property?}`, `{node, state, equals, match?}` or `{output, stream?, after?}`.

  The reply is `{met, elapsedMs, frames, value}` (`args` for a signal).

  A met bridge wait adds `metAt`, the drive time of the frame whose check met, with `clockErrorMs`, the half-width of the clock's bounds. A session whose clock has none yet, or a bridge too old to send `ticksUsec`, reports neither. A met wait on clock bounds wider than 2 ms, or missing, first sends one clock ping, costing about one frame and up to 0.5 s when the game does not answer, and `metAt` and `clockErrorMs` still come back from the bounds held if it fails.

  On timeout the reply is `{met: false, ..., last}`, which adds `wallCapped: true` when `options.maxWallMs` ended it.

  An output wait has no `frames`: its `value` is `{line, stream, lineNumber, groups, at}`, `at` the server's read time of the line on the drive clock, and its timeout `last` is `{stdout, stderr}`.
- **Use:** after an input, to wait for its effect instead of sleeping; `timeoutMs` 0 to 120000, default 10000, load-adjusted: under load it waits longer in wall time.

  So a `timeoutMs` is never a pause: to hold for a span of the game's own time (a shot 0.5 s into an effect), wait `{gameMs: N}` (1 to 120000 ms of process delta over unpaused frames, so it follows `time_scale` and load does not stretch it) or `{frames: N}` (1 to 7200 unpaused process frames), each alone, counted from the first frame after the request.

  `value` is the game ms (whole) or frames reached, up to one frame past N. Left out, their `timeoutMs` is N + 10000 for `gameMs` and 10 s + 100 ms a frame for `frames`, and a settled wait's is 10 s + 100 ms for each of the `stable` + 1 frames it reads, so it grows with `stable` (10200 for 1, 70100 for 600); each is at most 600000.

  `options.maxWallMs` (an integer, 1 to 120000) caps the wait's wall time: once that much real time has passed the wait ends unmet with `wallCapped: true`, however slowly the load-adjusted `timeoutMs` runs, so pass it with every long `timeoutMs` on a game that may stall. There is no default cap, and a bridge wait and an output wait take it alike.

  It ends the wait through the same cancel as the timeout, so a wait whose condition was met just before the cancel answers `met: true` with no `wallCapped`, and when the timeout and the cap expire together the timeout wins and the result has no `wallCapped`.

  A game too stuck to answer that cancel (its main thread hung) fails the call about 5 s of wall time after the cap with the usual no-answer error, which names the cap: `The bridge did not answer 'wait_for' (request <n>) within <t> s; that is its <cap> s wall cap and 5 s to answer the cancel, <cap + 5> s of wall time (…)`.

  It counts wall time only, the same in a recording (where `timeoutMs` counts clip time). Refused: a value outside 1 to 120000 or not whole (`options.maxWallMs must be an integer from 1 to 120000: it caps the wait's wall time.`) and `timeoutMs: 0` with it (`timeoutMs 0 checks once, which leaves options.maxWallMs nothing to cap; drop it or give a timeout.`). `batch_drive`'s wait assertion and `frame_control`'s `until` take none.

  A `gameMs`, `frames`, `exists`, `property`, `expression`, `text`, `settled`, `state` or `signal` wait takes `options.call {node, method, args?}` or `{tool, args?}`, as `capture_frames` does (a `PlayStep` name too, in `then.call` as well). A wait that carries a call holds the session's call lane while it runs, so it is refused at once while another game-code call runs on the session (see "Rules every tool shares").

  The method or game tool is called in the frame the checks start (the next process frame), so a `gameMs` or `frames` count runs from the call's entry, and another wait's first check follows the call in that frame, its `frames` and `elapsedMs` counted from that check (a wait met there reports `frames: 0`).

  A `signal` wait connects before the call, so a signal the call emits at once is caught, and it does not catch an emission from the frames before the call.

  The result adds `call` as `capture_frames`' does; a refused call fails the wait, while an error the method raises sets `call.raised` and lands in `errors`, and the wait goes on. A check-once wait (`timeoutMs: 0`) with a call waits for the next frame, calls, then checks once.

  A `uiChanged` or `output` wait refuses `options.call` (`options.call is taken only by a gameMs, frames, exists, property, expression, text, settled, state or signal wait; this condition is {kind}.`), and `batch_drive`'s wait-backed assertions take it as `call`.

  In a recording (`run_project` `options.record`) a bridge wait counts clip time instead, 60 movie frames a second, however slowly the game runs, so a timed-out `expression: "false"` wait holds a still of exactly that length in the clip, and the result adds `clipMs`, the clip time waited (`elapsedMs` stays real time).

  `{uiChanged: true}` waits for a UI change nobody can name in advance: it compares the visible Controls (as `get_ui_elements` lists them), the focus owner and the top popup with the baseline the bridge snapshots when the first input gesture since launch, or since the last met `uiChanged` wait, starts.

  `{uiChanged: "now"}` takes its snapshot when the wait starts instead (as its probe is built, before the first check, a check-once wait included), replacing one a gesture left pending: for a wait in a parallel group beside an input in another session, where no gesture on this session takes a baseline.

  Any other value is refused `uiChanged takes true or "now"; got <value>.` (`got false.`, `got "later".`, `got 3.`; in a batch prefixed `step N: `), and `"now"` with a `node` is refused as `true` is.

  A check-once `"now"` (`timeoutMs` 0) is refused, `timeoutMs 0 checks once, which a {uiChanged: "now"} wait cannot meet; give it a timeout.`, since its fresh snapshot is checked in the same instant. The snapshot holds the visible Controls' paths, the focus owner and the top popup, not label text, so a text change alone does not meet either form.

  Later gestures keep that baseline, so a press and a separate release, or a batch's several inputs, all count; a met wait uses it up (a `"now"` one too) and a timeout keeps it. Its `value` is `{appeared, disappeared, appearedCount, disappearedCount}` (node paths, at most 20 in each list, the counts full), plus `focus` and `popup` `{before, after}` when those changed; on a timeout `last` is null.

  `property` takes subproperty paths (`position:x`); `equals` compares as `run_script` returns values, numbers within 1e-6.

  `equals: null` waits for a property that is present and null (a cleared reference, an unset Variant): a property the node lacks still fails the wait, and a timeout's `last` is null for a missing property and a present null alike. With a string `equals`, `match: "prefix"` or `"contains"` compares the value's start or any part, case-sensitive and untrimmed (a property is data, not shown text, so `equals: " "` does not prefix-match everything); a value read that is not a string never meets it.

  `match` with a number, boolean, object, array or null `equals` is refused (`match "prefix" compares strings; equals here is a number.`, likewise `a boolean`, `an object`, `an array`, `null`).

  An `expression` sees `node`, `root`, `tree`, `Input` and `Engine`.

  `options.screenshot: true` captures the frame the condition was met on, as `take_screenshot` does, adding `screenshot {path, width, height, window, viewport, warning?, previewPath, previewWidth, previewHeight}` (`window` and `viewport` read at the grab, so a `then` or a resize before the save does not change them) and a preview image at most 480 px wide: for a scene that changes faster than a following `take_screenshot` can catch.

  `options.crop {x, y, width, height}`, in viewport coordinates as `take_screenshot`'s `crop`, keeps that part of the met frame: the saved PNG is the crop, and the image block is the crop itself when it is at most 480 px wide, else its preview.

  `options.path` with `screenshot: true` also copies the capture to a `.png` in the checkout's `.tmp` folder or the main checkout's `.tmp` folder, as `take_screenshot`'s `path` does (`options.overwrite` replaces an existing file).

  It is checked before the wait starts and written after it meets: `screenshot.path` is then that file and `screenshot.capturePath` the copy under `.godot/godot-mcp/screenshots/`. A wait that ends with no screenshot (not met, or a crop wholly outside the viewport) writes nothing.

  A copy that fails does not fail the wait: the result stays whole, `screenshot.path` names the capture under `.godot/`, there is no `capturePath`, and `screenshot.warning` reads "the still could not be copied to <path as given>: <reason>; it is kept at <capture>".

  A path outside the two `.tmp` folders, a `.tmp` folder that is a junction leading elsewhere and a project in no git checkout are refused before the wait starts, as `capture_frames`' are ("options.path on wait_for writes only into the checkout's or the main checkout's .tmp folder"); `res://` stays in the project, so it fits only a project inside a `.tmp` folder.

   `options.path` without `screenshot: true` is refused ("options.path needs options.screenshot: true: it names the file the captured frame is written to."), and so is one in a `batch_drive` step.

  `options.crop` needs `options.screenshot: true` (`options.crop needs options.screenshot: true: it crops the captured frame.`). A crop that only partly overlaps the viewport is cut to it, and one wholly outside leaves the wait met with no screenshot and `warning` "no screenshot was taken: the crop … lies outside the … viewport".
- **A headless game:** `options.screenshot` on a headless game still returns the wait's result, with `warning` "a headless game draws no frames, so no screenshot was taken; read state with get_game_state, get_ui_elements or run_script, or run the scene windowed." and no engine error.
- **Act in the met frame:** `options.then {call?: {node, method, args?} | {tool, args?}, timeScale?, pause?, record?: {mark, path?, overwrite?}}`, taken by every condition but `output` and by a check-once wait, runs once in the frame the condition is first found true (the met frame).

  It runs `call` first, then `timeScale` (above 0, at most 100), which scales the next frame on, then `pause: true`, which pauses the game there as `frame_control pause` does and adds `paused: true` to the result's `then`.

  `frame_control resume` undoes it, and a `timeScale` set beside it applies on resume.

  `record: {mark: "start" | "stop", path?, overwrite?}` places a Movie Maker record mark in the met frame, so a clip opens on the frame the wait found (a `record_mark` sent after the wait would start frames later, with idle movie frames between). A `start` includes the met frame. `path` and `overwrite` are a start's, as `record_mark start`'s options take them (`overwrite` needs `path`); a `stop` takes neither.

  The mark, its `path` and the clip state are checked before the wait is sent, with `record_mark`'s refusals. The result's `then.record` is `record_mark`'s movie result `{mark, frame, seconds, mode: "movie", destination?}`, or `{mark, error}` when the recording refuses the mark once the wait met (a stop on its start's frame): the wait stays met.

  Refused before the wait: a real-time recording (`options.then.record places a mark in a Movie Maker recording's met frame; this session's recording is real-time, so use then: {pause: true}, then record_mark start, then frame_control resume.`), a session with no recording (`options.then.record needs a recording: start one with run_project's record option.`), a `mark` other than `start` or `stop`, `path` or `overwrite` on a `stop`, and `overwrite` without `path`.

  A `then` needs at least one of the four (`options.then needs call, timeScale, pause, record or a mix.`).

  Where a pause lands: a plain wait pauses before the met frame's `_process`, after its physics, so a read afterwards gives the values the wait met but anything the game updates in `_process` (a shader parameter, an animation) may still show the previous frame. Give `options.screenshot: true` when a picture or crop must match the values: that wait pauses after the met frame is drawn. For whole stepped frames from a paused game, `frame_control step {options: {until}}` stops on the met frame too.

  A refused `then.call` does not pause (its error says `the game was not paused`), and neither does a wait whose met frame comes while a `frame_control` step or a `capture_frames` runs: the wait fails, naming the running one. `capture_frames`' `start.then` refuses `pause` (`capture_frames' start.then cannot pause: a paused game adds no game time, so the capture would never advance.`).

  A slow-motion shot of a moment: `wait_for {condition: {expression: "…"}, options: {then: {timeScale: 0.2}}}`, then `capture_frames`, or give `capture_frames` an `options.start` that waits for the condition and counts its points from the met frame. The result adds `then: {frame, call?: {value}, timeScale?, paused?, record?}`, `frame` being `Engine.get_process_frames()` when it ran.

  A plain wait runs it at that frame's start, before the nodes process (a check met at once runs it inside the request); with `options.screenshot` it runs after the met frame is drawn and grabbed, but a check-once wait runs it before its capture, which can then show its effect; a signal wait runs it in the frame the wait notices the emission.

  A refused `then.call` fails the wait with no screenshot: `The condition was met after 12 frames (frame 4810), but then.call failed, so timeScale was not set: …`. An error the method raises does not: `then.call` is `{value, raised}`, the error is in `errors`, and `timeScale`, `pause` and `record` still run. A timeout runs nothing. A recording's 60 fps clip does not follow `timeScale`. `batch_drive`'s wait assertion takes no `then` and no `edge`: use a `wait_for` tool step.
- **Wait for a rise:** `options.edge: true`, with an `exists`, `property`, `expression`, `text` or `state` wait, is met only on a check that finds the condition true after a check that found it false.

  A first check that already finds it true is not met, so a condition already true waits for its next rise (with `options.call`, the baseline check runs in the call's frame before the call, so an effect the call makes at once is met as a rise), and one true for the whole wait times out with `met: false` and `last` the true value.

  A check whose expression fails to run does not count as false. Use it to start a `then` on the event itself, not on a state that held before the wait: a `visibility_changed` signal wait is no substitute, since it fires on hide too. Any other condition is refused (`options.edge applies to exists, property, expression, text and state waits; this condition is {kind}.`), and so is `timeoutMs: 0` (`timeoutMs 0 checks once, which an edge wait cannot meet; give it a timeout.`).
- **Wait for a caption:** `{text: "Deal"}` waits until exactly one visible Control shows that text, matched as a click's `{text}` target is: by default the shown text trimmed equals the given text trimmed, case kept; `match: "prefix"` or `"contains"` (see the input tools' targets) waits for a Control whose text starts with or contains it. Met, `value` is `{path, shown, rect}`, `rect` `{x, y, width, height}` in root-viewport coordinates as `get_ui_elements` gives it; unmet, `last` is null.

  A visible `Label3D` counts too, its shown text its translated `text`, upper-cased when `uppercase` is on, as a Label's; visible means visible in the tree, whether or not a camera sees it. A Label3D's `value` is `{path, shown, point?}`, `point` its position projected through the current camera, left out when there is none or the label is behind it.

  A text shown by a Control and a Label3D is shown by two, and the refusal then reads `'<text>' is shown by <n> Controls and Label3Ds: …`, a Label3D listed `at (x, y)` or by its path. Clicks with a `{text}` target, `get_ui_elements` and `uiChanged` still see Controls only.

  `under` names the node whose visible Controls and Label3Ds are scanned (as `node` is named; the whole tree when left out), and a text with a `node` is refused (`a text condition takes no node; scope it with under.`). `exists: false` waits for the text to go: met with `value` null, and `last` the held Control while it shows.

  Several Controls showing the text fail an appear wait (`'Deal' is shown by 2 Controls: /root/LeftBox/Deal at 20,300,120,40, /root/RightBox/Deal at 500,300,120,40; narrow it with under.`) and hold a leave wait until every copy is gone.

  An `under` that is missing or hidden shows nothing (a leave is met); one that several nodes share fails the check (`'<under>' names N nodes: <paths>; pass the full path.`). Each check walks the visible Controls and Label3Ds in scope, with no cache, and `edge` (a text's next appearing, or with `exists: false` its next going), `options.call`, `then`, `screenshot`, `timeoutMs: 0` and a `frame_control` `until` all compose with it.

  Refused: `under` without `text` (`condition.under scopes a text condition; give text with it.`), a blank `text` (`condition.text is blank; give the text a visible Control or Label3D shows.`), a blank `under` (`condition.under is blank; name the node to scope the text to, or leave under out.`).

  Also refused: a bad `match` value, a `match` on a condition with neither a `text` nor a string `equals` (`match applies only to a text condition or target, or a string equals; this one has neither.`) and a prefix or contains `match` on a property or state `equals` that is not a string.

  Wait for a caption with this rather than polling `run_script` or `get_ui_elements`.
- **Wait for a layout to settle:** `{node, stable: N, property?}` waits until the node's value has held unchanged for N process frames (1 to 600), so a press lands where a sorting container or a tween left a control: `wait_for {condition: {node: "Hand", stable: 10}, options: {then: {call: {node: "Hand/Card", method: "emit_signal", args: ["pressed"]}}}}`.

  It watches a Control's global rect (position and size), a Node2D's or Node3D's `global_transform`, or the `property` named (a path such as `position:x`, compared as the `property` condition compares: numbers within 1e-6); any other node without a `property` ends the wait with an error (`'{node}' is a {class}, which has no rect or transform to watch; name a property with stable.`), which is not listed in `failedChecks`.

  Met, `value` is `{frames, value}`, `frames` the frames held; the first reading counts 0, so N + 1 checks are needed, and any change starts the count again. Unmet, `last` shows the value still moving. A transform is compared and reported as Godot's text form (precision about 1e-6 near zero, coarser far from the origin; a structured form is a later item). 
  A frame counts once however often it is checked, and a paused frame counts too, since the process-frame counter advances while paused. A missing node is not met and resets the count.

  `then` runs in the settled frame. `options.call`, `screenshot`, `then` and a `frame_control` `until` compose with it; `until: {node, stable: N}` counts stepped frames, so its step `count` must be above N.

  Refused: `stable` outside 1 to 600 (`condition.stable must be 1 to 600 frames; got {N}.`), `equals` with it (`a settled condition takes no equals; it waits for the value to hold, whatever it is.`), `options.edge`, `timeoutMs: 0` (`timeoutMs 0 checks once, which a settled wait cannot meet; give it a timeout.`) and, as with every wait but a signal, a game that is paused. Wait for a layout with this rather than a fixed `gameMs`.
- **Wait for a state key:** `{node, state, equals}` waits until the value at the key path `state` in the node's state, the one `get_game_state` reads, equals `equals`: `wait_for {condition: {node: "Board", state: "turn", equals: 2}}` or `{node: "Board", state: "seats[0].hp", equals: 6}`, instead of a screenshot or a polling `run_script`. The node must be in the `mcp_state` group and define `_mcp_state()` (GDScript) or `_McpState()` (C#), as for `get_game_state`.

  `state` takes `get_game_state keys`' grammar: a key (`turn`), or a dotted path with list indexes (`seats[0].hp`, `[0]`, `grid[1][0]`), and `$` for the whole state. `$` is checked first, so a state member literally named `$` cannot be reached by a key path (`get_game_state keys: ["$"]` finds it). A key containing a dot or a bracket is unsupported, as for `keys`, and an index of more than 10 digits is not found.

  `equals` is compared as the `property` condition compares: numbers within 1e-6. `equals: null` is met by a key that is present and null, and a key the state lacks never meets it. `match: "prefix"` or `"contains"` with a string `equals` compares the value at the key as stored, case-sensitive and untrimmed; a value that is not a string never meets it, and `match` with another `equals` is refused as for `property`.

  The state is read at every check, each frame, as `get_game_state` reads it: the node's state method runs each time, so a side effect in it repeats. The read keeps `get_game_state`'s limits (depth 4, 5000 values), so a key deeper than that reads the cut marker and compares unequal, and a C# int above 2^53 loses precision on its way to the bridge.

  A path the state lacks is not met (`equals: null` included), with `last` null, since a state changes shape as the game moves; met, `value` is the value at the key.

  A node outside the `mcp_state` group ends the wait with an error (`'<node path>' is not in the mcp_state group; add it to the group to read its state.`), as does one whose state cannot be read (`'<node path>' has no state: <get_game_state's error for it>`, such as no state method, a raising one, a coroutine, or a C# helper that cannot run); a missing node is not met, as for `property`.

  `options.edge`, `options.call`, `then`, `screenshot`, `timeoutMs: 0` (checked once, even while paused) and a `frame_control` `until` all compose with it. A C# node's state is read through the C# helper in the same frame, which the first check loads, and the default timeout covers.

  Refused: a blank `state` (`condition.state is blank; give a key path into the node's state, such as seats[0].hp, or $ for the whole state.`), `property` or `stable` with it (`a state condition takes no property or stable; state names the key path to read.`) and `state` without `equals` (`a state condition needs equals, the JSON value the key must equal.`).
- **Wait for a printed line:** `{output: "<regular expression>"}` waits until a line the run, or a process session's program, printed matches a .NET regular expression, against the captured stdout and/or stderr (`stream`: `stdout`, `stderr` or `any`, the default, which scans stdout first).

  It sends nothing to the bridge, so it works while the game is paused, and an attached session, which captures no output, is refused (`Session '<name>' is attached: the server captures no output from a game it did not start; wait on a node, a property or an expression instead.`). It is the only wait a process session accepts.

  Met, `value` is `{line, stream, lineNumber, groups, at}`: the line as printed, cut at 1000 characters in the answer but matched whole; the stream it came from; its number in that stream, as `get_debug_output`'s totals number it; the pattern's capture groups (the whole match excluded, null for a group that did not match); and `at`, the drive time the server read the line, not when the game printed it. With `after: 0` it is the receipt time of a line that can predate the call.

  A timeout's `last` is `{stdout, stderr}`, each stream's newest line or null, both keys always present; `elapsedMs` is real time and the result has no `frames`.

  A wait given no `after` adds `before: {line, stream, lineNumber}` when it ends unmet: the newest held line printed before the call that the pattern matches (stdout first for `any`), the sign that the line came before the wait began. A wait on a session whose game has exited ends at once, once its output has been read to the end, unmet with `exited: true` unless that last read matches.

  `after` starts the scan after that line number on both streams: `after: 0` scans every line still held (the last 500 of each stream), and left out, only lines printed after the call are read: to wait from a known line (a background scratch run's step marker, say), read `get_debug_output`'s `stdoutTotalLines` first and pass it as `after`.

  Line numbers carry over a restart, as `get_debug_output`'s do, so a mark taken before one still finds the lines printed since. In a Movie Maker recording `timeoutMs` still counts load-adjusted time: no clip time is involved in a check the server makes.

  It takes no `options.call`, `options.edge`, `then` or `screenshot`: `options.call is taken only by a gameMs, frames, exists, property, expression, text, settled, state or signal wait; this condition is output.`

  An `edge` refusal reads `options.edge applies to exists, property, expression, text and state waits; this condition is output.`; `then` and `screenshot` are refused as `options.then needs a wait that meets on a game frame; an output wait meets on a printed line.` and `options.screenshot needs a wait that meets on a game frame; an output wait meets on a printed line.`, and `crop` as `options.crop needs a wait that meets on a game frame; an output wait meets on a printed line.`

  `timeoutMs` defaults to 10000 and is load-adjusted, and `options.maxWallMs` caps its wall time as above; `timeoutMs: 0` checks once, and needs `after` (`timeoutMs 0 checks once, which an output wait needs after for: without it there is nothing new to check.`). A pattern that takes over its one-second match timeout ends the wait with `condition.output took over 1 s to match a line; simplify the pattern.`

  Refused: a blank `output` (`condition.output is blank; give a regular expression to match a printed line.`), one that does not compile (`condition.output is not a valid regular expression: <reason>.`), a `stream` other than the three (`condition.stream must be stdout, stderr or any; got <value>.`), a negative `after` (`condition.after must be 0 or more; got <value>.`) and another kind's field beside `output`.
- **Edges:** a timeout is a result (`met: false`), not an error.

  While the game is paused only a signal wait, an output wait or a check-once wait (`timeoutMs: 0`) is accepted; a check-once wait is refused for a signal, `gameMs`, `frames` or settled wait; an output one needs `after` for it; and a pause during a `gameMs` or `frames` wait stops its count, so it runs to its timeout with `last` the progress.
  With `options.screenshot`, the condition is checked inside each frame's draw, so the image shows the state the check saw; a timed-out wait captures nothing, a check-once or signal wait captures the draw of the frame running when it is met, which in a running game can already show nodes that processed after the check (pause first for an exact image), and a frame not drawn (a minimized window, low-processor mode) answers a `warning` and no image.

  A property the node lacks fails the call, as does a property path whose sub-name is missing, for a `property` and a settled wait alike (`'<node path>' has no property '<path up to the missing part>'.`).

  An expression that does not parse fails it, as does one with text after a complete expression, which Godot's `Expression` would otherwise ignore (`a if b else c` would read as `a`; `x is Node` as `x`): `the expression does not parse: text follows a complete expression, and Expression would ignore it`.

  That refusal, and one whose source uses GDScript syntax `Expression` lacks (`func`, `if`, `else`, `is`, `as`, `return`, `var`, `await`, `not in`), ends with `Godot's Expression is not GDScript: …`, listing what it has.

  An expression that fails while it runs (an index past an empty array) counts as not met for that check, and its error is in `errors`; a result that follows failed checks adds `failedChecks {count, error}` (the last failure's text), so a `met: true` after them shows the expression did not hold all along. `Expression` evaluates both sides of `and` and `or`, so `a.size() > 0 and a[0] == x` fails, rather than short-circuits, on an empty `a`.

  Every other run-time failure counts as not met and the wait runs on, except one that can never change: `node.<name>` (outside string literals) failing with `Invalid named index '<name>' for base type Object` on a node with a script, no `_get`, and no such property, method or signal ends the wait at once with an error (`… the expression can never succeed: node.<name>: Invalid named index '<name>' for base type Object. '<node>' has no property '<name>'.`), which is not listed in `failedChecks`.

  The same holds for a `frame_control` `until`, a `capture_frames` `options.start` and a `batch_drive` wait. On a C# node the refusal says Godot's `Expression` reads only members Godot can marshal (a field or property of a Variant-compatible type, not a static member or a `List<T>`, record or other plain C# type), and to read it with `cs_get` or `run_csharp`, or to wait on a value the node gives in `_McpState()` with `{node, state, equals}`; a direct wait on a C# member is not offered.

  An engine error a native method the expression calls raises on the main thread (`get_child(0)` on a node with no children, which the `and` guard does not prevent) is kept out of `errors` and counted in `mutedErrors {count, error}` (`error` the first one's text), met or not; the same holds for a `frame_control` step's expression `until` and a `capture_frames` expression `start`.

  The game's own errors (a `push_error` in a game method the expression calls) and other threads' errors still land in `errors`, as does the once-per-text `godot-mcp wait_for: the expression failed: …` report.

  `uiChanged` takes no `node`, and `true` is refused when no gesture has taken a baseline since launch or since the last met `uiChanged` wait (`uiChanged has no baseline: …; send the input first, or wait for {uiChanged: "now"} in a parallel group beside an input in another session`; the paused refusal applies to both forms); a gesture the bridge refuses (an unknown element or key) still takes one.

  Tooltips, drag previews and the bridge's own nodes never count as a change; the change may already have landed during the gesture's settle frames, so the wait can be met at frame 0.

## Inspect and change the running game

### `get_scene_tree`

- **Does:** lists the live nodes depth first: path, name, class, script, groups, childCount.
- **Use:** `root` (a node to list from), `className` (with subclasses), `group`, `options {maxDepth, offset, limit}`.
- **Edges:** the bridge's own nodes are left out. `className` and `group` filter the listing, not the walk.

### `inspect_node`

- **Does:** reads a live node: `{path, class, script, properties}`, by default its script variables and the inspector's properties. For a C# script the default holds only its `[Export]` members: the editor build Godot runs leaves the others out of the property list.
- **Use:** `node`, and `properties` to read exactly those names (a name the node lacks fails). A named non-exported C# field is read too, as `set_property`, `wait_for {property}` and `watch`'s property tracks reach it; `cs_members` lists them.
- **Edges:** values over 2000 characters come back as `{valuePreview, valueLength}`.

### `set_property`

- **Does:** sets one property of a live node, converting the JSON `value` by the property's declared type, and reads it back: `{path, property, before, after, resource?}`.
- **Use:** putting the game into a state to test (`{x, y}` for a Vector2, `"#rrggbb"` or `{r, g, b, a}` for a Color). A Transform2D, Transform3D, Basis, Quaternion, AABB or Plane takes its constructor text, as a `.tscn` holds it (`"Transform3D(1, 0, 0, 0, 0, 1, 0, -1, 0, 450, 600, -210)"`: the basis rows, then the origin), and every read returns those types in that text, so a value read writes back unchanged; other text for them is refused with the form it takes.

  `property` may be a `:` path: each segment before the last an Object-valued property (a Resource, or a Node property holding one), the last a property of that Object or one component of a vector, Rect2, Color or Quaternion value (`material_override:albedo_color`, `position:x`, `material_override:albedo_color:a`, `surface_material_override/0:albedo_color`). The leaf is converted by its declared type, and `before`/`after` are the leaf's.
- **Path edges:** a sub-resource is changed in place with no ownership check, so one shared by several nodes changes for all of them; `resource` is the changed Resource's path when it has one (a file, or `scene.tscn::id` for a built-in). A path through the bridge or a node inside it is refused as naming that node is; a missing segment reads `Node '<path>' has no property '<path up to the missing segment>'.`
- **Edges:** fails, putting the old value back, when the read-back differs (a read-only property, a clamping setter). Every float in the value, each component of a vector, `Rect2` or `Color`, a whole transform, basis, quaternion, AABB or plane, and each element of an array or dictionary included, is compared as Godot's `is_equal_approx` compares it, so a value stored in 32 bits or as a rotation (`rotation_degrees`) reads back as the same; integers compare exactly.

  Typed arrays and dictionaries (`Array[int]`, `Dictionary[String, int]`), exported or not, take a JSON array or object; one whose elements, keys or values are Objects or Resources (`Array[Node2D]`, `Array[Texture2D]`) is refused, and the error says why.

### `call_method`

- **Does:** calls `method` on a live `node` with `args` converted by the parameters' declared types, awaiting a coroutine: `{path, method, value}`.
- **Use:** triggering game logic directly (spawn, damage, load a level); C# methods, `internal` ones included, are reached. `options {timeoutMs}` (1 to 120000, default 10000, load-adjusted).
- **Edges:** fails when the method is missing, the argument count does not fit, an argument does not convert (an array of Objects says why), or Godot refuses the call. A scratch root's `PlayStep` called with one string plays the step of that name (the scratch protocol under `run_scratches`). A GDScript error inside it ends it with a null `value` and comes back in `errors`; the call itself succeeds, so read `errors`.

  It holds the session's call lane for the whole request: while another game-code call runs on the session it is refused at once (see "Rules every tool shares").

  Past `timeoutMs` the call fails, `Engine.time_scale` and `SceneTree.paused` go back to their values at the call's start (the error names what it restored), and the method keeps running on its node: only `restart_project` stops it.

### `cs_members`

- **Does:** lists the C# members of a `target`, exactly one of `{node}` (a path, bare name or `%UniqueName`; the node must have a C# script), `{type}` (a full name with its namespace, e.g. `CsProbe.Tally`: statics and constructors) or `{handle}`: `{type, members: [{kind, name, signature, static}], total, offset, next?}`.

  Kinds are `constructor`, `method`, `property`, `field`, `event`; every overload is its own entry, spelled as C# declares it (`internal string Hit(int amount)`). `options {name, nonPublic, offset, limit}`: `name` a case-insensitive part of the member name, `nonPublic` true by default, paged 100 at a time (at most 500), sorted by name then signature.
- **Use:** before calling into a C# game object whose members Godot's own call cannot reach or show: private fields, overloads, generics, static classes. Reads only: no getter or constructor runs.
- **Edges:** lists the game's own types down to, not including, the first Godot class (`describe_class` lists Godot's API); accessors, backing fields, record plumbing and the members Godot's source generator adds are left out.

  A node without a C# script is refused, naming its Godot class; so are the bridge's own nodes, a type no loaded assembly has, and a handle from an earlier run. The first C# call of a game loads the helper into it (about 2 s cold); a project with no C# assembly, or an unbuilt one, is refused before the game is asked.

### `cs_get`

- **Does:** reads a C# property or field of a `target` (as `cs_members`: `{node}`, `{type}` or `{handle}`), private and internal ones included: `{value, type}`, `type` the value's runtime full name (the member's declared type for a null).

  `member` is a name or a dotted path through properties, fields, list indexes and dictionary keys (`Pending.Options[0]`, `Scores["key"]`); a `{type}` target starts at a static member. `options {maxDepth, keep}`: nested objects written 8 levels deep by default (1 to 32); `keep` also returns a `handle` usable as `{handle}` in a later C# call.
- **Use:** for game state Godot's own `get` returns null for: private fields, records, `List<T>`, statics of a plain C# class.
- **Edges:** a getter runs game code. A Godot object comes back as `{"$node": path}`, `{"$object": class, id}` off the tree, or `"<freed object>"`; a value over 20000 characters as `{valuePreview, valueLength}`.

  A lazy sequence (a LINQ `Select`/`Where`, `Enumerable.Range` or `Repeat`, an iterator, any `IEnumerable` that is neither a dictionary nor a materialised collection) is enumerated and written as an array of its items, at most 1000 of them, then one `"<size limit>"` with nothing further read; a materialised collection has no cap of its own.

  The cap counts items produced, so a sequence that never produces one (`Where` over an endless source with nothing matching) still never returns. An enumeration that throws, or whose enumerator throws as it is disposed, writes the items read so far, then one `"<threw ExceptionName: message>"` item, and stops, without failing the read. `cs_set`'s `before`/`after`, `cs_call`, `call_game_tool`, `run_csharp` and a C# node's `_McpState()` write a value the same way.

  `keep` on a null returns no handle and a `warning`; on a value type, a handle to a copy, with a `warning` that a set through it does not reach the source. Fails on a method name, on an instance member named from a `{type}`, on a `{handle}` to a freed Godot object, and when a getter throws, with the exception's type, message and stack.

### `cs_set`

- **Does:** sets a C# property or field of a `target` and reads it back: `{member, before, after}`. `member` is a name or dotted path whose last segment is a property, field, list index or dictionary key (`Pending.Count`, `Items[2]`, `Scores["key"]`); `value` is JSON converted by the member's type: a record or class from an object, an enum by name or number, a list from an array, an interface or abstract member from `{"$handle": h}` or `{"$node": path}`.

  A string is given as itself (`"value": "Normal"`), not as JSON text holding a string (`"\"Normal\""`); an enum name sent wrapped in quotes anyway reads as the name between them, and an unknown one is refused showing the value as sent. `set_property` reads its `value` the same way, except that a string's quotes are content there and are written into the property.
- **Use:** to put a C# game object into a state for a test when no method gets it there.
- **Edges:** writes what reflection allows: non-public and `init` setters and readonly instance fields; refuses a property with no setter (or no getter, since it cannot be read back), a `const`, a `static readonly` field, and a path through a struct, whose set would change a copy (set the struct whole).

  A list index or dictionary key must already exist. The read-back takes a number within 1e-5 (relative, or absolute near zero) of the one written, so a `float` or a rotation's rounding is no refusal; two whole numbers must match exactly.

  When the member reads something else after the set (a setter that clamps), the old value is put back and the call fails with both (each cut at 2000 characters); a read-back that throws puts the old value back too, and a put-back that fails says what the member now reads. `before` and `after` over 20000 characters come back as `{valuePreview, valueLength}`. A setter that throws fails with the exception's type, message and stack.

### `cs_call`

- **Does:** calls a C# method or constructor of a `target` (as `cs_members`), private and internal ones included: `{value, type}`, `type` the value's runtime full name, `System.Void` for a void. A `{node}` or `{handle}` calls an instance method, a `{type}` a static one, and `member: ".ctor"` on a `{type}` constructs one.

  `args` is a JSON array in parameter order, each converted as `cs_set` converts a value; a `params` parameter takes its array as one value, an `out` takes null, and what `ref` and `out` parameters hold after the call comes back as `outs {name: value}`. `options {signature, typeArgs, keep, timeoutMs, maxDepth}`.
- **Use:** for C# game methods `call_method` cannot reach: overloads sharing a name and count (`Hit(int)`/`Hit(float)`), generics (`typeArgs: ["int"]` or full names), records and `List<T>` arguments, interface parameters (`{"$handle": h}`), statics of plain C# classes, async methods.
- **Edges:** when several overloads fit, the call fails listing each with its ready-to-paste `options.signature` array (in `cs_members`' spelling). A returned `Task` or `ValueTask` is awaited up to `timeoutMs` (10000 ms by default, at most 120000, load-adjusted); past it the call fails and the `Task` keeps running in the game.

  `keep` returns a handle, with `cs_get`'s warnings; a `Node` made by `.ctor` is freed after the call unless kept, and a kept one is outside the tree, with a warning to free or add it. A thrown exception fails with its type, message and stack. Godot's own methods are refused, pointing to `call_method`; a property or field, pointing to `cs_get`; pointer and `Span`-like parameters are refused. Values and outs over 20000 characters come back as `{valuePreview, valueLength}`.

### `list_game_tools`

- **Does:** lists the game's own C# methods marked `[GodotMcpTool("what it does")]`, an attribute the game declares itself (any namespace; matched by the name `GodotMcpToolAttribute`, with optional `Name`, `When` and `ReadOnly` properties; parameter descriptions from `[System.ComponentModel.Description]`): `{tools: [{name, description, when?, readOnly, on, args?, returns, available, reason?}], total, offset, next?, build?, hint?}`, sorted by name.

  `on` is the owner a call would run on: an autoload's name (`Net`), the current scene root's path (`/root/HandScratch`), `static <Type>` (the full name when two static owners share a short one), or null. `args` is a JSON Schema object of the named arguments, each property with `x-csharp` (the C# type as `cs_members` spells it), `description` and `default`. `options {name, offset, limit}`: `name` a case-insensitive substring, `offset` from 0, `limit` 1 to 500 (default 100).
- **Use:** before reading a game's docs for its cheats and debug commands; a marked tool is the game's own way to jump to a room, set a value or play a scratch step, where `cs_call` would need the method's internals; `call_game_tool` then calls one by its name.
- **Edges:** owners and availability are read from the live tree at each call, so a tool on a scene root is available only while that scene is current. A tool is listed `available: false` with its `reason` when its type is neither an autoload's, the current scene root's nor static (its `args` kept), when a parameter cannot be passed by name (`out`, `ref`, pointers, delegates, a generic method; no `args`), when two marked methods share a name, or when its mark has no description string.

  `build: "stale"` says the game runs an older build than the one on disk: the list is what the running game loaded, and `restart_project` runs the new one. A game that marks nothing gets an empty list and a `hint` on declaring the attribute; a `[Conditional("DEBUG")]` attribute class leaves the marks out of a Release build. A GDScript project is refused, pointing at `call_method`; a project with no built C# assembly is refused as the `cs_*` tools refuse it.

### `call_game_tool`

- **Does:** calls one of the game's own tools, a C# method it marks `[GodotMcpTool]`, by its name as `list_game_tools` lists it, on the owner the listing names: `{name, args?, options?: {timeoutMs, maxDepth}, session?}` → `{tool, value, type, build?, errors?}`.

  `args` is an object keyed by parameter name (`{"enemy": true, "index": 0, "hp": 6}`), each value converted as `cs_set` converts one (`{"$node": path}` for a node, an enum by name or number); a parameter with a default may be left out. `type` is the value's runtime full name, `System.Void` for a void; a returned node reads as `{"$node": path}`. `timeoutMs` 1 to 120000 (10000 by default, load-adjusted), `maxDepth` 1 to 32 (8 by default).
- **Use:** for a game's cheats and debug commands once `list_game_tools` has shown them: `call_game_tool {name: "SetHp", args: {enemy: true, index: 0, hp: 6}}` in place of a positional `cs_call` whose argument meanings live in the game's source. It runs in `batch_drive` like any tool, so a cheat, a `wait_for {frames}` and a read go in one call.
- **Edges:** names match exactly (case-sensitive), and a mark's `Name` replaces the method's. Refused before any game code runs: a name no mark gives (`cs_call` reaches an unmarked member), a tool the listing shows unavailable (with its `reason` word for word), an unknown, missing or wrongly typed argument (`SetHp has no parameter 'hitpoints'; it takes enemy, index, hp.`, with a case hint), `args` that is not an object or names a key twice.

  A scratch root's marked `PlayStep` takes a step's name as well as its index, `{name: "PlayStep", args: {index: "move"}}`, by the scratch protocol's rule above, and refuses a name that matches no step or several with the same words as `call_method`.

  A returned `Task` is awaited up to `timeoutMs`; past it the call fails and the `Task` keeps running in the game. A thrown exception fails with its type, message and stack. `build: "stale"` says the game runs an older build than the one on disk; the call still runs the code the game loaded, and `restart_project` runs the new build. A value over 20000 characters comes back as `{valuePreview, valueLength}`. A GDScript project is refused, pointing at `call_method`.

### `run_csharp`

- **Does:** compiles `code`, a C# method body (statements, or one expression whose value is returned), in the server and runs it in the game on the main thread: `{value, type}` as `cs_call` answers, `type` the value's runtime full name, null for a null value. `await` works in the body, and an unfinished result is awaited up to `timeoutMs` (load-adjusted).

  In scope, unqualified: `Tree` (the `SceneTree`), `Root`, `ToSignal(source, signal)` as a node's script has it (`await ToSignal(Tree, SceneTree.SignalName.ProcessFrame)` waits one frame, in a paused game too; it takes no token, so a signal that never fires holds the snippet past its timeout).

  Also in scope, unqualified: `Node(path)` and `Node<T>(path)`, `Handle(id)` and `Handle<T>(id)`, `Get(target, path)` and `Get<T>`, `Set(target, path, value)`, `Call(target, method, args...)` (private and internal members included; `Type` forms of `Get`/`Set`/`Call` for statics).

  Also in scope, unqualified: `Keep(value)`, which answers a handle id for a later `{handle}` target, and `Cancellation`, the `CancellationToken` the call's timeout cancels.

  Also in scope, unqualified: `Log(value)`, which adds one line to the run's log (thread-safe; `null` logs as `null`; an entry is cut at 1000 characters with `… (N more characters)`; the first 200 lines are kept and the count past them comes back as `logOmitted`).

  A run that logged answers `log` (the entries) beside `value`, `logOmitted` when lines were dropped, and `errors` when the game raised any. Usings: `System`, `System.Linq`, `System.Collections.Generic`, `System.Threading.Tasks`, `Godot` and the game's root namespace, plus `options.usings`, whose entries are namespaces or aliases for types that share a name (`["System.Text", "Timer = System.Timers.Timer"]`). `options {usings, timeoutMs, keep, maxDepth}`.
- **Use:** what the `cs_*` tools cannot say in one call: building a record and passing it to a method (`t.Bind(new Update(...))`), a loop, several calls whose results feed each other, awaiting a game `Task`.

  Public and internal members of the game's assemblies (and GodotSharp's) are named directly, as code inside those assemblies would (`Node<CsTargets>("CsTargets").Hit(2)` with an `internal Hit`); a private one only through `Call`/`Get`/`Set`, and a `CS0122` compile error says so. .NET's own non-public members stay out of reach: naming one is a `CS0122` before the game is asked.
- **Edges:** a snippet that does not compile is refused with no call to the game: `run_csharp failed: the snippet does not compile:` then one `snippet(line,col): error ID: message` line per error, at most 20. A game running an older build of any of its own dlls, or of the C# helper, than the one on disk is refused, naming `restart_project` (Godot's `GodotSharp` is not checked: the game loads the engine's copy). A snippet declares no types (lambdas, local functions and anonymous types work).

  Inside the snippet `Node` names the method, so a static of Godot's type is `Godot.Node.X`. `Call` picks an overload by the arguments' runtime types with no numeric widening (`1` does not reach `Hit(float)`: pass `1f`), and refuses a generic method (use `cs_call` with `typeArgs`) and `out`/`ref` parameters. The snippet compiles against the .NET runtime the game runs (the one its target framework loads: .NET 8 or 10 on Godot 4.7), so an API newer than the game's is a compile error.

  A thrown exception fails with its type, message and a stack naming `snippet:line N`, then `Log before the failure (N lines):` (`1 line` for one) with each entry on its own line behind a two-space indent (a newline inside an entry is indented too, so a logged value never stands at column 0), then `… M more not kept` when lines were dropped, then `Godot reported:` with the game's error feed as `run_script` gives it; a stale-build or `maxDepth` refusal gets the error feed too.

  It stays an error with no partial value.

  `Log` is a member of the snippet, so a game type named `Log` is written fully qualified inside one (`global::MyGame.Log.Info(...)`), or the call fails with `CS0119`.

  Past `timeoutMs` the call fails as `cs_call`'s does and `Cancellation` is cancelled, so a snippet that passes it to its awaits or checks it in its loops stops; one that ignores it keeps running, and a loop on the main thread that never yields cannot see the cancel; what the snippet does after the timeout is not reported. `keep` and the 20000-character cut as `cs_call`'s; each run loads into its own collectible context, unloaded once its result is written.

### `get_game_state`

- **Does:** reads the game's own state in one frame: every node in the `mcp_state` group, in tree order, with what its `_mcp_state()` returns: `{frame, nodes: [{path, class, state} | {path, class, error}], total, omitted?: {count, paths}, hint?, errors?}`.

  `frame` is the engine's process frame count at the read; `total` counts every marked node (under `node` when given); `omitted` counts the nodes left out past `maxNodes` or the 40000-character budget of the list (the node that crosses it is kept whole) and names the first 20. A node's JSON keys arrive sorted. `node` reads only the marked nodes at or under it.

  `options {keys, maxNodes, maxDepth, maxStateLength, keep}`: `keys` keeps only those keys or dotted paths of each state (`seats[0].hp`), returned flat under the key as given, a missing one left out and one cut by `maxDepth` given as its depth marker.

  `maxNodes` 1 to 500 (50 by default), counted in tree order before any node is read.

  `maxDepth` 1 to 8 (4 by default), a deeper Dictionary or Array written as `"<depth limit: Dictionary>"`.

  `maxStateLength` 1 to 40000 (4000 by default), the most characters of JSON one node's state may take after `keys`. A longer state comes back as `{valuePreview, valueLength}`, the preview at most 4000 characters: raise it to read the state whole, and read one past 40000 characters in parts with `keys`.

  Past 5000 values written for one node the walk stops: the collection it is in ends with one `"<size limit>"` (a Dictionary maps its next key to it and leaves the rest out), and so does each collection around it, so shared references cannot multiply.

  `keep` (false by default) also holds the read in the session for `diff_snapshots` and adds `stateId` to the result.
- **Use:** in place of a screenshot or a sampling script, when a game opts in: a GDScript node joins the `mcp_state` group and defines `func _mcp_state() -> Dictionary` returning the few values a player would read off the screen.

  A C# node joins the group and defines `_McpState()`, an instance method with no parameters, of any accessibility, returning any value (a record, an anonymous type, a `Dictionary<string, object?>`), found on its type or a base up to the GodotSharp types and called by the C# helper in the same frame as the GDScript nodes.

  Its value is written as `cs_get` writes one (a Godot object as `{"$node": path}`, past `maxDepth` `"<depth limit: Type>"`, past 5000 values cut at one `"<size limit>"` the same way, a Godot collection counting once).

  A C# node with no `_McpState` but a Godot-visible `_mcp_state` returning a Dictionary is read through it; one with both reads `_McpState` and says so in `warning`. The helper loads only when a marked C# node is within `maxNodes`. It runs in `batch_drive` and inside `frame_control` steps. A key of a state can be waited on: `wait_for {node, state, equals}`, the same key paths as `keys`.
- **Edges:** state methods are game code and run at every read, so a side effect in one repeats.

  A node's `error` says why it has no state: `in the mcp_state group but has no _mcp_state method`, `_mcp_state raised: <the error>` (also in `errors`), `_mcp_state returned a coroutine, which is not awaited`, `_mcp_state raised an error the log no longer holds` (past the error log's 200 entries), a GDScript node with only the C# name `_McpState`.

  For a C# node it says `<Full.Type> has no _McpState() (an instance method with no parameters, any accessibility)`, or `<Exception>: <message>` when the method (or writing its value) throws (a sequence whose enumeration throws is no error: its state array carries a `"<threw ...>"` item).

  For a C# node it also says `<Full.Type>._McpState returns a Task<int>; a state method must return its value, not a task` (never awaited), `<Type> is a C# script; its _McpState is read by the C# helper, which cannot run: <why>` (several csproj files, an unbuilt assembly, a helper that failed to load or refused), or `…, which this project has no build of`.

  One C# node's failure never blanks the others.

  A `null` return reads as `state: null`. The bridge's own nodes are never read. A marked node an earlier node's state method freed is skipped, still counted in `total`. A whole-tree read that finds no marked node returns an empty list and a `hint` on opting in; `snapshot_subtree` and `get_ui_elements` read an unmarked game.

  A kept read is held flattened, one value per leaf of each node's state keyed by its dotted path (`seats[1].hp`; list elements `[i]`, a state that is itself a list from `[0]`), with `$` for a whole state that is a scalar, null or empty, an empty nested Dictionary or Array as one leaf `{}` or `[]`, cut marks and a preview's `valuePreview`/`valueLength` as leaves, and an errored node as the one leaf `error`; of the nodes in `omitted` only the paths are held, every one of them.

  A member name holding `.` or `[` reads like a path. It shares `snapshot_subtree`'s 16 held snapshots and id sequence.

### `snapshot_subtree`

- **Does:** captures a live subtree for a later `diff_snapshots`: every node under `node` (default the current scene's root), keyed by its path from that node (`.` for itself), with the properties the inspector shows and its groups (sorted, internal `_` ones left out). Returns `{snapshotId, node, nodeCount}`, not the data.
- **Use:** before an action whose effects you cannot list in advance. `options {properties, ignore, maxNodes}`: `properties` narrows each node to those names (read even when the inspector hides them; `groups` only when named), `ignore` drops names, `maxNodes` (default 2000) refuses a bigger subtree with its count.
- **Edges:** snapshots are of the running game only, held per session, the 16 most recently used, `get_game_state`'s kept reads among them; ids (`s1`, `s2`, …) never repeat in a session, and every snapshot is dropped when the run stops, exits or restarts, or when an attached game's connection ends. A capture over the 16 MB reply limit is refused ([Rules every tool shares](#rules-every-tool-shares)): take a smaller `node` or name `properties`. Inside one `batch_drive`, a later step cannot read an earlier step's `snapshotId`, since arguments are fixed before the batch runs.

### `diff_snapshots`

- **Does:** compares two held snapshots of one kind, two `snapshot_subtree` captures or two `get_game_state` reads kept with `keep`: `{added, removed, changed: [{node, property, before, after}], addedCount, removedCount, changedCount}`, each list at most 200 entries with full counts. A subtree's node paths are relative to its root; a state read's are absolute, and its properties are the leaves of each node's state (`seats[1].hp`, `$`, `error`), so one hit point changing is one `changed` entry.
- **Use:** `beforeId` from `snapshot_subtree`'s `snapshotId` or `get_game_state`'s `stateId`; without `afterId` the live game is taken again now as the before snapshot was: a subtree captured with its root and options, or a state read repeated with its `node`, `keys`, `maxNodes`, `maxDepth` and `maxStateLength`, through the C# helper when the first read was.

  So `get_game_state {options: {keep: true}}`, act, `diff_snapshots {beforeId}` shows what the action changed in the game's own state. Numbers compare within 1e-6, so a float that only round-trips differently is not a change.
- **Edges:** annotated destructive, since the live re-read of a state read runs the game's state methods (game code); agents keep it in the `read` class. A subtree snapshot and a state read are refused together: `Snapshot s1 is a subtree snapshot and s2 is a state read (get_game_state); diff two of the same kind.` Elements of a list are keyed by index, so an element inserted at the head diffs as every later element changed; key a list by id in the state method where that matters.

  A state read leaves nodes out past `maxNodes` or its 40000-character budget (`omitted`). A node that only one of the two reads holds, and that the other left out, is listed in `notCompared`, with the full count in `notComparedCount`, not as added or removed; both keys are there only when there is such a node.

  To compare them all, keep the read with a larger `maxNodes`, or narrow it with `node` or `keys`. A node left out of both reads does not show.

  A property only one side has is a change whose missing side's key (`before` or `after`) is left out, not null. An id that is not held (evicted, or from a run that stopped or restarted, or an attached game that has gone) is refused with a hint to take a new one. Two ids are not checked to share a root: nodes match by relative path.

### `run_script`

- **Does:** runs GDScript inside the game; the `script` must `extends RefCounted` and define `func execute(scene_tree: SceneTree) -> Variant` (it may await). Returns `{value}` as JSON.
- **Use:** anything `inspect_node`, `set_property` and `call_method` cannot express: loops, several nodes at once, engine singletons. `timeoutMs` default 30000, load-adjusted.
- **Edges:** fails on a compile error, or when `execute` returns null and an error is located in the script itself; a null with errors elsewhere still succeeds.

  GDScript cannot reach a C# member Godot does not marshal (a `List<T>`, a plain C# class, a private member): in a C# project such a failure (Godot's `Invalid access to property or key`, `Invalid assignment of property or key` or `Invalid call. Nonexistent function`) ends with a line pointing to `cs_get`, `cs_call` and `run_csharp`, which reach it.

  A value over 20000 characters comes back as `{valuePreview, valueLength}`. Past `timeoutMs` the script is stopped and the call fails: `execute` never resumes, and `Engine.time_scale` and `SceneTree.paused` go back to their values at the call's start (the error names what it restored), so a timed-out script cannot disturb the next call. A coroutine it awaited on another object, such as a node's own method, keeps running. A script that finishes keeps its changes.

## Errors and debug output

### `get_errors`

- **Does:** the session's logged errors and warnings, oldest first: `{errors: [{seq, type, message, file, line, function, stack}], next, dropped}`.
- **Use:** to see warnings (tool results carry errors only), or what happened between calls. Pass `since` = the previous call's `next` to read only newer entries (`next` equals `since` when nothing new arrived); `limit` 1 to 500, default 50.
- **Edges:** the server keeps the last 500; `dropped` counts those lost. See also `get_debug_output` above.

## Replay with checks

### `batch_drive`

- **Does:** plays 1 to 100 `steps` against a running game in one call and stops at the first failure: `{passed, startedAt, steps: [{index, tool | assert, ok, startMs, endMs, result | error}], failedAt?}`; a met bridge wait's `result` adds `metAt` and `clockErrorMs`, while an output wait's `value` carries `at`.
- **Use:** a regression check or a long repeatable sequence.

  A step is `{tool, args}` (any runtime tool of this server but `batch_drive` and `save_screenshot`, with its own arguments) or an assertion `{assert, ...}`: `property {node, property, equals, match?, timeoutMs?}`, `expression {expression, timeoutMs?}`, `state {node, state, equals, match?, timeoutMs?}` (the value at a key path of the node's state, as `wait_for`'s state condition reads it). `equals: null` on a property or state assertion waits for a present null, as in `wait_for`.

  A `wait` takes any `wait_for` condition, `uiChanged` (`true` or `"now"`), `gameMs`, `frames`, `text` (with `match`, `under`, `exists`), `stable` (with `property`), `state` and `output` (with `stream`, `after`) included, and `wait_for`'s own default timeout, `stable` growing it as it does there; the other assertions are `no_errors {sessions?}`, `screenshot {name, tolerance?, maxChangedRatio?}` and `fired {node, signal, equals?}`.

  A tool step's `{text}` targets take `match` through its args, and a `match` refusal in a batch is prefixed `step N: `. A `match` on a property or state assertion with a string `equals` is `wait_for`'s; on an expression assertion, or one whose `equals` is not a string, it is refused (`step N: match "prefix" compares strings; equals here is a number.`), and on a `fired` assertion with `the fired assertion takes node, signal and equals; got match.`

  `property`, `expression`, `state` and `wait` also take `call`, `{node, method, args}` or `{tool, args}`, called in the frame their checks start exactly as `wait_for`'s `options.call`, so one assertion plays a scratch step and waits for it to settle; the step's `result` adds `call: {value}`, and an error the method raises comes back as `call.raised`.

  A `call` is refused before any step runs on a `uiChanged` or `output` wait (`step <n>: call is taken only by a gameMs, frames, exists, property, expression, text, settled, state or signal wait; this condition is <kind>.`), on `no_errors` and `screenshot` (`step <n>: the <assert> assertion takes no call; only property, expression, state and wait do.`) and on `fired` (`the fired assertion takes node, signal and equals; got call.`).

  Any tool or assertion step may carry `session`; the batch's `session` is the default.

  A step may instead be a parallel group `{parallel: [steps]}`: 2 to 8 tool or assertion steps (`wait`, `property`, `expression`, `state`, `screenshot`; not `fired`, `no_errors` or another group), each on its own session.

  The members start in listed order, each once the one before has written its request (a tool's setup request, like the C# helper's first ping, does not count; an output wait counts once its scan baseline is read), so a wait listed before a click is armed when the click lands. The group ends when all members have answered, and a failed member cancels those still running. Members count toward the 100 steps, and the group's time counts once toward the 300 s.
  The result's `startedAt` and every entry's `startMs` and `endMs` are drive-clock milliseconds since the server started, to 0.1 ms. A batch stamp is exact; a converted one, a met bridge wait's `result.metAt`, carries its `clockErrorMs`. A group entry is `{index, parallel: true, ok, startMs, endMs, members: [...]}`, each member an ordinary entry whose `index` is its place in the group, and `failedAt` is `{index, member, reason}`, the member the first to fail by completion order.
  A cancelled member reads `{index, tool | assert, session, ok: false, cancelled: true, sent, startMs, endMs}` with no `result` or `error`; `sent` says whether its request reached the game, and an input gesture once sent plays to its end (input calls get no cancel). A member whose outcome arrives after the cancel reads as cancelled when it failed and keeps its result when it succeeded. A cancelled `frame_control` step leaves its game paused.
  Refusals before any step runs: `step <n>: give exactly one of tool, assert and parallel.`, `step <n>: a parallel group takes parallel alone; got <fields>.`, `step <n>: a parallel group takes 2 to 8 steps; got <k>.`, `step <n>: parallel steps cannot be nested; a group holds tool and assertion steps only.`

  Also refused before any step runs: `step <n>: parallel step <m>: <fired|no_errors> cannot run in a parallel group; put it after the group.`

  Also refused before any step runs: a member's own refusal under `step <n>: parallel step <m>: …`, and `step <n>: parallel steps <a> and <b> both address session '<name>'; each step of a group addresses its own session.`

  Two members that only resolve to one session fail at batch start: `{passed: false, steps: [], failedAt: {index, reason}}`.
- **Edges:** `property`, `expression` and `state` default to `timeoutMs: 0` (checked once, now); `wait` defaults to 10000. A `wait` with `output` is answered by the server from the session's captured run output, so it works while paused and refuses an attached session; `timeoutMs: 0` on it needs `after`, as `wait_for` does.

  On a process session a `wait` with `output` works, and a tool step is refused before any step runs: `{passed: false, steps: [], failedAt: {index, reason}}` with the process refusal as `reason`.

  A `state` assertion missing `node`, `state` or `equals` is refused at validation (`step {index}: the state assertion needs node, state and equals.`), and a failed one reads `the state assertion {...} was not met when checked; wait_for returned {...}`, `last` the value at the key.

  `no_errors` covers errors since the batch started or the previous `no_errors` that checked the same session. `sessions` checks other sessions in place of the step's own: `"all"` (every session another step of the batch addresses, except process sessions) or a list of session names.

  `"all"` covers only the sessions some other step of the batch addresses (a step, a group member or a `no_errors` list), not every live session. A pass with `sessions` returns `{errors: 0, sessions: [names checked]}`, without it `{errors: 0}`; the checks and the failure blocks go in name order, for a list too.

  `sessions` on any other assertion is refused (`step <n>: the <assert> assertion does not take sessions; only no_errors does.`).

  So is `sessions` on a tool step (`step <n>: a tool step does not take sessions; only no_errors does.`; a group member gets the `parallel step <m>:` prefix).

  So is `session` with `sessions` (`step <n>: no_errors takes session or sessions, not both; sessions replaces its own session.`).

  So is a `sessions` that is neither `"all"` nor a list of non-empty strings (`step <n>: sessions takes "all" or a list of session names; got <json>.`).

  So are an empty list (`step <n>: sessions is empty; name at least one session, or give "all".`), a repeated name (`step <n>: sessions names '<name>' twice.`) and a process session (the process refusal after `step <n>: `, at batch start).

  A `no_errors` that checks one session fails with `the game raised N error(s) since the batch started or its previous no_errors:` and the summary; one that checks several fails with one block per session that raised errors, `session '<name>' raised N error(s) since the batch started or its previous no_errors:` and the summary.

  A top-level or group entry also carries `errorsElsewhere: {"<session>": [errors]}` and `errorsElsewhereOmitted: {"<session>": n}`: the errors the batch's other sessions raised since the entry before it ended, shaped as a result's `errors` (at most 20 a session, then the omitted count), each error on one entry only; both are left out when there are none.

  A group's are for the sessions no member addresses and, for a member's session, the errors raised outside that member's own call (a cancelled member's session counts as not addressed); its members carry none. A failed entry carries them and a cancelled member does not. An error raised a frame after a step's reply lands on the next entry. A batch of one session never has them. They do not touch `no_errors`: each reads its own cursor.

  An error raised inside a member's call reaches the agent only through that member's `errors`, so a member whose result has no `errors` field (a screenshot assertion, a failed property assertion) does not show it; a final `no_errors {sessions: "all"}` still catches it.

  One gap remains: an error in the next step's own session that lands between one step's end and the next step's call can show on no entry (a short window, GMCP-211); a final `no_errors {sessions: "all"}` catches it. A session restarted mid-batch (`restart_project`) keeps its feed and numbering, so its cursor carries on; one relaunched under the same name is a new session the batch does not follow.

  `take_screenshot` and `compare_screenshot` steps are forced to `path_only` and images dropped.

  A `take_screenshot` step with `path`, or a `wait_for` or `capture_frames` step with `options.path` (the keys matched in any letter case), is refused at validation ("a batch step writes nothing into the project; call <tool> on its own to write the file"). Not batchable: the lifecycle tools, `preview_scene`, `save_screenshot` (it writes a file into the project) and the headless tools. The whole batch stops after 300 s of load-adjusted time.
  A `fired` assertion checks the `fired` list of the nearest earlier tool step (assertion steps between are skipped), so it follows a `click`, `mouse_button`, `drag`, `key` or `type_text`; with no tool step before it the batch is refused at validation (`step {index}: assert 'fired' needs a tool step before it, whose fired list it checks.`).
  `node` matches an entry whose absolute node equals it or ends with `/` + it on a segment boundary: `Ready` and `Main/Ready` match `/root/Main/Ready`, `/Main/Ready` does not (no slash trimming). `signal` is the signal name.
  `equals` is a JSON array compared as JSON with the entry's whole `args` (an entry with no `args` reads as `[]`); absent or null, any args match. A non-array `equals` is refused (`equals must be an array of the emission's arguments; got {json}.`). A folded entry with `count` matches like any other, its args being the run's last.
  A pass answers `{"fired": {node, signal, args?, frame, listeners, count?}}`, the matching entry. A failure reads `the fired assertion wanted {node}.{signal}[ with args {json}] but step {k} fired: ` then up to 10 `node.signal` entries and `, … (N more)`.

  An entry whose node and signal match but whose args did not shows as `{node}.{signal} with args {json}`. With none it says `nothing fired on {listenedOn}` or `nothing fired and nothing was listened on`.

  A checked result with `firedDropped` appends `; {firedDropped} more were dropped from the fired list`.
  When the checked step's result has no fired list the assertion fails: `step {i}: the fired assertion checks step {k} ({tool}), whose result has no fired list, so there is nothing to check.`
  Fields other than `assert`, `node`, `signal`, `equals` and `session` are refused (`step {i}: the fired assertion takes node, signal and equals; got {fields}.`), `output`, `stream` and `after` included. `session` is accepted and ignored: the assertion reads the earlier step's result.

  **Result size:** `options: {result}` is `"full"` (every step's whole result however long), `"summary"` (always the per-step summary, the whole result written to a file) or left out (the summary only past 20000 characters). Any other value is refused: `options.result must be "full" or "summary", not "<value>"`. A batch refused before any step runs returns its refusal as before, with no `full` or `cut`, even with `"summary"`.

  A summary reply's top level gains `full`, the absolute path of the whole result, `<project>/.godot/godot-mcp/batch-result-{UTC yyyyMMdd-HHmmss}-{4 hex}.json` (the newest 20 are kept, pruned apart from `scratch-result-` files), and `cut`, one sentence: past 20000 characters, `the result ran to {length} characters, past 20000; {n} steps' results are left out here; the whole result is in {path}`; under `options.result: "summary"`, `options.result is summary: {n} steps' results are left out here; the whole result is in {path}`. The project is the batch's default session's, else the first step's that resolves, chosen as the batch starts. When no file could be written `cut` ends `; the whole result could not be written: {reason}` (no session resolved, or the error) and there is no `full`; when the reply is still over 20000 characters after the second pass below, `; the reply is still over 20000 characters` comes before the file clause.

  In a summary a failed entry is kept whole. A passed result over 1000 characters is replaced and its entry gains `resultOmitted: <length>`. A `capture_frames` result keeps `{folder, files, width, height, shared, warning?, stopped?, missed?, errors?, errorsOmitted?, call?, pointsOmitted}` (`call` when it raised); other steps keep their scalar fields, `errors` and their `call` when it raised (an object holding `raised`, kept whole); a `call` that did not raise is dropped.

  While the reply is still over 20000 characters a second pass, re-measuring after each change, first replaces a `failedAt.reason` that repeats the failed step's error (and is longer than the replacement) with `the failed step's error, above`, then turns a capture digest's `files` into `filesOmitted: <count>`, drops digest strings over 200 characters (a capture digest keeps its `warning` and `folder`), and turns short passed results into `resultOmitted` alone, the last first; a result that carried `errors` keeps them, and a result whose own `call` raised keeps that call whole, beside `resultOmitted`.

  Last, while still over, each passed step's kept raised `call` is trimmed to `{raised, valueLength?}`, the last first. `errors`, `errorsOmitted`, a raised `call`'s `raised`, a failed entry's `error` and `errorsElsewhere` are never dropped; a raised call nested in another field (`start.call`, `then.call`) is not kept.

## Screenshot baselines

### `save_screenshot_baseline`

- **Does:** stores the next drawn frame as a named baseline under `.godot/godot-mcp/baselines/`: `{name, baselinePath, width, height, crop}`.
- **Use:** once the game shows the state you want to guard; `name` (1 to 64 letters, digits, `.`, `_`, `-`, starting with a letter or digit), `crop`, `options {overwrite}`.
- **Edges:** a headless game is refused as `take_screenshot` refuses it. An existing name is refused without `options.overwrite`. Crop to the region under test: a clock or particle elsewhere on screen makes every comparison fail. Pause an animating game (`frame_control`) before saving and again before comparing, or the animation counts as changed pixels; a shader driven by `TIME` keeps moving while paused (`take_screenshot`'s "A before/after pair").

### `compare_screenshot`

- **Does:** captures the next frame with the baseline's crop and counts pixels whose channel differs by more than `tolerance` (0 to 255, default 2): `{changedPixels, totalPixels, changedRatio, bbox, match, diffPath?, ...}` and a diff image (changed pixels red).
- **Use:** `name`; `options {maxChangedRatio, colors, colorsIn, responseMode, previewMaxWidth}`, `maxChangedRatio` default 0.
- **Edges:** `colors` (1 to 16 `#RRGGBB`) counts, among the changed pixels, those whose colour in the capture (`colorsIn: baseline`: in the baseline) is within `tolerance` of each colour: the result gains `colorCounts: [{color, changedPixels}]`, in the order given with each `color` as passed, and `colorsIn`.

  A pixel counts for every colour it matches, alpha takes no part in the match, and `match` still reads all changed pixels. Use it with `tolerance: 0` to tell one layer's own pixels from what it covers.

  An empty or over-long list, a malformed colour, a `colorsIn` other than `capture` or `baseline`, and `colorsIn: baseline` without `colors` are refused. A mismatch is a result, not an error. A missing baseline fails (checked after the headless refusal, which a headless game gets first), and so does a capture of another size (a different `--resolution` or window size from when it was saved). Pause the game (`frame_control`) first for a stable frame.

## Recording

### `record_mark`

- **Does:** in a session launched with `options.record` (Movie Maker), marks the `start` or `stop` of a clip at the movie frame reached: `{mark, frame, seconds, mode: "movie", destination?}`; a `start` takes only `options.path` and `options.overwrite` (see the clip destination, below), a `stop` no `options`. In any other session with a window, `start` records the window in real time and `stop` ends it (below).
- **Use:** bracket the moment worth keeping.

  A mark also closes each other tool call still open at its frame, so on a `dropIdle` run a call in flight when the mark lands is kept up to it.

  For a start exactly on the frame a condition comes true, give `wait_for` `options.then.record` rather than a `record_mark` after the wait, which would start frames later.

  When the run ends (`stop_project`, the game quitting, `restart_project`) each start-stop pair is cut to its own file with ffmpeg, and a start left open clips to the end.

  A start that names a `path` has its clip moved there once it is cut.
- **Edges:** marks alternate start, stop. A recording runs at a fixed 60 fps, so game time advances 1/60 s a frame whatever the wall clock does, and the game runs uncapped.

  Game time therefore keeps running between tool calls, faster than the wall clock on a light scene (measured 4x) and somewhat slower on a heavy one (0.8x on one game's staging scene): an effect a call starts (a 4 s tween) can finish during the agent's think time before its next call looks.

  Observe a timed effect in the request that starts it: `capture_frames` or `watch` with `options.call`, `wait_for` with `options.call` and `options.screenshot` or `options.then.pause`, or calls sent together in one turn.

  `wait_for`'s `timeoutMs` and the gesture durations (`drag`'s `durationMs`, `hover`'s tooltip wait, a gamepad sweep) count clip time, 60 frames a second, and a wait's result adds `clipMs`; a recorded wait is released after 10 s + 100 ms a frame of load-adjusted time, so a long wait in a slow game can meet `batch_drive`'s 300 s deadline.

  A game started with `--write-movie` by hand and then attached keeps wall-clock durations. Capped at 10 minutes of frames; not with `--headless`. Without ffmpeg the full movie is kept and the result reports an error. If the server exits, the movie is lost: the server's shutdown does not cut a movie's clips.
- **Clip destination:** `start`, of either kind, takes `options.path`, where the finished clip is moved: a relative (from the checkout when it starts `.tmp/`, else from the project folder), `res://` or absolute `.mp4` path in the project, in its checkout when that tracks the project, or from a linked worktree in the main checkout's `.tmp`. It follows `save_screenshot`'s places, link rules and refusals, with `.mp4` for `.png`.

  `options.overwrite` (default false) replaces an existing file at `path`; without it one is refused. `options.overwrite` without `options.path` is refused: `options.overwrite needs options.path`. Without a `path` the clip stays under `.godot/godot-mcp/recordings/`.

  The path is checked at `start` and again when the clip is delivered, against the places found at the start (no git runs at the delivery). A Movie Maker start mark takes only `path` and `overwrite`; a start that sets `fps`, `maxSeconds` or `audio` is refused: `a Movie Maker recording's start mark takes only options.path and options.overwrite; fps, maxSeconds and audio set a real-time recording`.

  A Movie Maker mark that names a path an earlier clip of the same recording goes to is refused: `path {path} is already where clip {n} of this recording goes; name another file`. The paths are compared as the files they reach, links followed, so two spellings of one file through a junction are refused too, and so is a destination that is itself a link to an earlier clip's file.

  At the cut each clip's destination is checked again, so one that now leads to the file an earlier clip was delivered to (a junction made after the marks) is kept in recordings/ with the warning `the clip could not be moved to {dest}: clip {n} of this recording was delivered to {final}; it is kept at {clip}`.

  The `start` result gains `destination`, the full path, left out without a `path`; `list_sessions.recording` of a running real-time recording shows it too. The `path` of a real-time `start` and of a running `list_sessions` entry is the `.mp4` under `recordings/` that the capture is remuxed to.

  A finished clip's path (`record_mark` `stop`'s `clip.path`, and `recording.clips` of `stop_project`, `restart_project`, `detach_project` and a game's exit) is where the file is: the destination once delivered, else the `recordings/` path. The move is a rename; across volumes it is a copy to a temporary file beside the destination, renamed into place, then the source deleted. A symlink or hard link at the destination is replaced, never written through.

  When the server exits, a real-time recording's clip is delivered by rename only: a destination on another volume keeps the clip in `recordings/` with the usual warning (`the clip could not be moved to {dest}: {clip} is on another volume than {dest}; the server's exit leaves no time to copy it; it is kept at {clip}`). The server prints each recording's warning and error to stderr as `godot-mcp: {text}`, one line each. A stop, restart, game exit or detach still copies across volumes.

  A delivery that fails is a warning, never a lost clip (a real-time `warning`, a Movie Maker `recording.warning`; several are joined with `; `): `the clip could not be moved to {dest}: {reason}; it is kept at {recordings path}`. A failed delivery removes the folders it made for the destination; one it could not remove is named in the reason (`the folder {f} it made could not be removed: {why}`).

  Two more: `the clip fell back to .avi, so it is kept at {recordings path} instead of {dest}` (a Movie Maker clip whose encode failed and was copied as recorded; the `Clip N was copied …` note stays in `error`); and `the clip was moved to {dest}, but its copy at {recordings path} could not be deleted: {reason}`.
- **Real-time recording:** `record_mark {mark: "start", options?}` on a windowed session not launched with `options.record` films its window as a player sees it, on the game's own clock (durations and `wait_for` stay real time).

  `options {fps, maxSeconds, audio, path, overwrite}` (`path` and `overwrite` as the clip destination, above): `fps` 1 to 60, default 30; `maxSeconds` 1 to 600, default 600; `audio` (default true) records the game's own sound, its process tree through Windows process loopback, as the clip's AAC audio track, aligned with the picture from its first frame; a lost audio packet leaves a gap of its own length instead of shifting the later sound.
  The picture is the client area, the size `run_project` reports with an odd side padded by a black pixel.
  It answers once ffmpeg has opened its encoder, about 0.1 to 0.3 s after the first frame, and the clip keeps those first frames, so it begins slightly before the answer: `{mark: "start", mode: "realtime", path, destination?, width, height, fps, audio, encoder, warning?}`, `path` the `.mp4` under `recordings/` the clip is remuxed to, which exists only after `stop`, and `audio` whether the clip has a track.
  `stop` answers `{mark: "stop", mode: "realtime", clip: {path, seconds, frames, averageFps, width, height, audio}, warning?}`. Each frame plays at the time it was captured, however late the encoder reads it, and `seconds` is the clip's length on the capture's clock (the server's own measure when the capture helper was killed); an encoder stalled over the stop still gives a clip that ends at the stop.
  The encoder is `h264_nvenc`, else `libx264`, else `h264_mf` (`hevc_nvenc` past 4096 px on a side), chosen once per server; one that fails as the recording starts (NVENC with no capable device, or past its session limit) falls back to the next that works, and later starts on that ffmpeg skip it for 60 s, then probe it again. The server's frame copy costs about 3% of one core at 1080p30 (measured with `h264_nvenc`).
- **Real-time edges:** one recording per session; several sessions may record at once. A recording that ended on its own (the window closed, the game quit, `maxSeconds`, a resize) is returned once, by whichever of `record_mark` `stop`, `stop_project`, `detach_project` and `restart_project` comes first, and a new `start` replaces a finished one nobody stopped. A window that closes once the `maxSeconds` or stop deadline has passed does not move the clip's end.

  A `stop` that loses a race for the clip fails with `The real-time recording's clip in session '<name>' was already returned by another call (stop_project, restart_project, detach_project or another record_mark stop).`
  The session's end ends a running capture at that call, before the game is asked to quit, and reports its clip as `recording {mode: "realtime", clips: [path], startedSeconds, warning?, error?}`: `stop_project` and `detach_project` return it as `recording`, `restart_project` as `previousRecording`, and `list_sessions` shows `{mode: "realtime", path, destination?, startedSeconds}` while it runs.
  A clip that could not be finished is the `error`, and the stop, restart or detach goes on; the session is released.

  The helper gets 10 s of load-adjusted time to exit once the end has begun (a stop, restart, detach or a game that quit; `record_mark` `stop` and the server's shutdown keep their own waits), and one still running is killed with the `warning` `the capture helper did not exit within 10 s of the recording's end and was killed; the clip may end earlier or later than the recording did`.

  A stop, restart or detach during a `start` ends it at once and reports no recording.
  From the moment the session's end begins until a launch, restart or attach, `start` is refused: `Session '<name>' is ending, so a real-time recording cannot start now; start it once the game has restarted.`
  Windows.Graphics.Capture films the window's own surface, so a window covered by another or without focus records fine, but a window minimized mid-recording holds its last frame until restored, and the stop result's `warning` names each span it spent minimized on the clip's clock, one still open at the end ending at the clip's length (a minimized one is refused at `start`).

  A window partly off the desktop is half stale (`start` warns, naming the window's rect and the desktop's), and a non-embedded popup is a separate OS window the clip does not hold. The yellow capture border shows on screen, not in the clip.
  Refused: a mark other than `start` or `stop`, `fps must be 1 to 60; got <x>.`, `maxSeconds must be 1 to 600; got <x>.`, `options belong to record_mark start; stop takes none.`, `options.overwrite needs options.path`, a `path` the clip destination refuses, a session that is not running or is headless, a window that has closed (the window reader's `window <hwnd> no longer exists.`), one already recording (naming its age), or a `stop` with none running.
  Also refused at `start`: a quiet session (a run or an attach alike: its window is on the hidden desktop or parked, which the capture cannot see; launch it with `options.quiet: false`, and `options.mute: true` to keep it silent; `options.audible` does not help, since the window stays hidden, and an off-screen clip with sound is `options.record`).

  Also refused at `start`: no ffmpeg (`FFMPEG_PATH` naming no file included), no capture helper, an embedded window, a minimized window, the helper's probe refusing the window, the recordings folder not creatable, ffmpeg that cannot be run to test its encoders, a client area that differs from the size the helper measured (`record_mark start` again).
  Also refused at `start`: no frame or an encoder that does not open within 10 s of load-adjusted time (the helper and ffmpeg are stopped, and the refusal quotes both logs).
  And no working encoder (`ffmpeg at <path> has no working encoder for a <W>x<H> clip (tried …); see <log>`, naming the logs the cached verdicts came from).
  A start that does not go ahead deletes its `.deadline` and `.mkv` and keeps its logs.
  The no-track rule: a clip whose game renders no sound has no audio track, never a silent one, and says why in the start's `warning` and the clip's. `options.audio: false` gives no track and no warning.
  Process loopback ignores the system volume and the system mute: a tone's clip peak was -31.15, -31.09 and -31.23 dBFS with the system volume at 0.08, at 0.50 and at 0.50 muted, so a muted machine still records the game's sound. Only the game's own mute (`options.mute`) or a quiet run silences the track.
  The video needs Windows 10 build 19041 (2004) or later and the audio build 20348 or later (Windows 11, Server 2022): on an older build `start` goes ahead with video only and the `no audio:` warning quotes the helper's `process-loopback audio needs Windows build 20348 or later`.

  The three warnings lead the others (joined with `; `).

  The first is `no audio: session '<name>' renders no sound (options.mute or a quiet run), so the clip has no audio track` (a muted session, `options.mute` or an attach's mute).

  The second is `no audio: the game's bridge sent no process id, so the clip has no audio track`.

  The third is `no audio: {the helper's last line without its "godot-mcp-capture: " prefix and trailing periods}, so the clip has no audio track` when process-loopback audio cannot start, which never refuses the start: the recording goes on with video only.
  A game that mutes itself after the start gives `audio: true` and a silent track: that is not detected. A late audio failure at the start retries it once without audio.

  A helper that ends with exit 5 during the recording because nothing read the audio pipe in full fails `stop` like any failed helper: `The capture helper <how it ended> during the recording: the game's audio did not reach ffmpeg in full: <last lines of its log>. The frames recorded are kept in <the .mkv>; see <capture log> and <ffmpeg log>.`
  Warnings: `the capture got <a> fps of <fps>: the machine was busy, so the clip repeats frames` (an average under 90% of `fps`) and `the window changed size at <t> s; the clip ends there`.

  A failed helper, ffmpeg or remux fails `stop` instead, naming its log and keeping the `.mkv`; the error text is the one `stop_project` and `list_sessions` show for it, and a later `stop` gets `No real-time recording is running in session '<name>'; record_mark start first.`

  The server's log gets one Warning line (`RealtimeFinishFailed`) for the failed finish. A `stop` that cannot write the deadline file kills the helper and returns the clip with a `warning` that it ends there.
  Files are in `<project>/.godot/godot-mcp/recordings/`: `<UTC yyyyMMdd-HHmmss-fff>-<session>-realtime.mkv` while recording (playable if the server dies), remuxed to `.mp4` with faststart and the `.mkv` deleted, and, per recording, the logs `<same stamp>-<session>-realtime-capture.log` and `…-realtime-ffmpeg.log` (errors and the remux's output), plus `…-realtime-probe-<guid>.log` when a probe ran.
  Ending the server ends every real-time recording and waits for its `.mp4` within the 10 s shutdown cap (load-adjusted time).

## Headless scene editing

These run a headless Godot on the project's files with no game started, beside any live session on the folder. Each carries `prep` in its result when the prep ran a build or an import (`validate` always). The write tools always run the prep, open the scene as the editor does and save it with its uids kept; each edit is all or nothing.

A tool whose prep finds an import due can be refused by [the .csproj version check](#the-csproj-version-check).

The scene edit tools write `.tscn` and `.xscn` only (a `.xscn` needs the project's godot-xaml addon, see "A `.xscn` goes through its addon" under the shared rules); a binary `.scn` can be read but not edited (`is a binary scene; the scene edit tools write .tscn and .xscn only.`). Anywhere a tool takes a `.tscn` it takes a `.xscn`.

A node inside an instanced scene is refused (edit that scene's own file), except where a tool below says an editable instance or an instance's root is allowed.

On a GDScript-only project the headless Godot stays up between calls (a warm host, one per folder and server), so consecutive calls skip Godot's start: its first call on a folder costs a start, the next ones a few milliseconds. Any change to the folder's files the host did not make (your own edit, the editor's, another server's), an import, a crash or a ceiling restarts it on the next call, which then costs a start again; nothing is retried.

While it lives it holds the folder as its working directory, so renaming or deleting the folder (removing a worktree) is refused until it stops: run `stop_project {projectPath}` on the folder first, which waits for a headless call running on it.

A host stops by itself after 5 minutes (wall time) with no call; at most 4 run per server, a fifth folder stopping the one idle longest (a busy one is never stopped); it runs at 30 fps while idle and at the engine's headless floor (about 145 iterations a second) for a second after each call; and a call after which a `res://` resource it named stays cached restarts it.

`list_sessions`' `headlessHosts` lists them. A C# project starts a fresh Godot for every call. The host's log is `.godot/godot-mcp/headless-host-<server pid>.log`; a C# project's is `.godot/godot-mcp/headless.log`.

### `describe_class`

- **Does:** lists a class's properties, methods with typed arguments, signals, constants and enums: `{className, inherits, inheritsChain, canInstantiate, isScript, scriptPath?, language?, properties: [{name, type, default?}], methods: [{name, args: [{name, type, default?}], returnType, isVirtual, isStatic}], signals: [{name, args: [{name, type}]}], constants, enums, methodCount, offset, limit, warning?}`.
- **Use:** before `call_method`, `set_property` or a headless edit on a class you do not know, engine (`Button`) or the project's own `class_name`. `projectPath`, `className`, `options {inherited, offset, limit}`: an engine class lists its own members unless `inherited`; methods are sorted by name and paged (`limit` 1 to 500, default 100, `methodCount` the total). When a game runs on the project (or `session` names one) that game answers; otherwise it is read headless.
- **Edges:** an unknown name is refused with up to 5 close names (`Did you mean: …`). Properties the editor neither shows nor stores (`Node.name`, `Node2D.global_position`) are listed without `default`, since Godot keeps none for them. A script class's lists include its base scripts' members; `inherited` adds the native base's.

  A C# script class whose lists come back empty carries a `warning` that the build may be red or stale. Engine enum members appear under `enums`, not `constants`. The editor binary's class list includes editor-only classes, so a suggestion may name one.

### `validate`

- **Does:** loads scripts, scenes and resources, and compiles shaders, without running the game and reports errors: `{valid, checked, results, notes?, engineErrors?, csharp?, prep}`; `results` lists only files with errors. It is read-only for your files, but its prep import can write `.uid` and `.import` files: `prep.filesWritten` and `prep.filesRemoved` list them.
- **Use:** after edits, before a launch. `targets` (1 to 50 files), or none for every git-versioned `.gd`, `.tscn`, `.xscn`, `.tres`, `.xres` and `.gdshader` (at most 500, one cap for all of them; `.gdshaderinc` files are not swept, their includers are); `options {prepare}`. A target is a `.gd`, `.cs`, `.tscn`, `.scn`, `.xscn`, `.tres`, `.res`, `.xres`, `.gdshader` or `.gdshaderinc`, in any letter case; any other is refused (`targets '<t>' is not a script, scene, resource or shader: validate checks .gd, .cs, .tscn, .scn, .xscn, .tres, .res, .xres, .gdshader and .gdshaderinc files.`). Too many or no targets is refused (`targets takes 1 to 50 paths; got <n>. Split the check over several calls, or leave targets out to check every versioned script, scene, resource and shader.`), and so is a sweep past the cap (`the project has <n> versioned scripts, scenes, resources and shaders; validate takes at most 500 at once: pass targets.`).
- **Shaders:** a `.gdshader` is compiled as the Dummy renderer compiles it, and reports errors only, each `{message, file, line}` with the engine's text less its `SHADER ERROR: ` prefix; `file` is the include's `res://` path for an error inside an `#include`, else the shader's own path. The engine's `Shader compilation failed.` follow-up and its internal checks (such as `Condition "!actions.custom_samplers..." is true`) are left out; the Dummy's `Shader type ... not supported in Dummy renderer.` is reported. A missing include is reported as `Shader include file does not exist: <res path>` on the `#include`'s line, and that shader is not compiled.

  A `.gdshaderinc` is checked through its includers: the `.gdshader` files that `#include` it, directly or through other `.gdshaderinc` files (an `#include` inside a `//` or `/* */` comment does not count), at most 20 by path. `notes` (`[{path, note}]`, present only when non-empty, never making `valid` false) says `no .gdshader includes <res path>, so it was not compiled` or `<n> .gdshader files include <path>; the first 20 by path were compiled, <m> left out`.
- **Edges:** Godot's parser reports only the first parse error in a file: fix it and validate again.

  The Dummy renderer cannot check some shader faults: no warnings are reported; a missing global uniform is never reported (the editor checks it); a Compatibility project's high-end-only built-ins pass (the Dummy is not low-end); and a `#error`, an unmatched `#if` or any preprocessor failure inside an include shows as `Tokenizer: Unknown character #35: '#'` on the first `#` line, since Godot logs no preprocessor error.

  A failed C# build comes back as `csharp {build: "failed", errors, symptomsDropped?}` and makes `valid` false while GDScript is still checked; `results[*].errors` and `engineErrors` leave out the lines the missing assembly causes (a C# autoload that "does not inherit from 'Node'", a C# script whose class could not be found), `csharp.symptomsDropped` counts them, and a file left with no errors is dropped from `results`.

  Autoloads' `_init` still runs. Every C# script a target reaches, through instanced scenes and resources however deep, is checked for its class.
- **C# targets:** a `.cs` target is checked through the build and through the versioned `.tscn`/`.tres` files whose `ext_resource` names it (at most 20, checked as targets): `csharp.files` gives each `.cs` target's `{path, errors, warnings, from, scenes}`, each diagnostic `{file, line, column, code, message, severity}`, and `csharp.otherErrors` the errors in the assembly's other files (each list at most 20, the rest counted).

  `scenes` lists the git-versioned `.tscn`, `.tres`, `.xscn` and `.xres` files that attach the script: a `.tscn` or `.tres` by an `[ext_resource]` path, a godot-xaml `.xscn` or `.xres` by any attribute whose whole value is the script's `res://` path (`Script="res://Scripts/Pause.cs"`). An error an addon's loader logs is grouped under the `res://` file its message names. A file that fails to load carries `Godot could not load it` only when no error was logged, or when the no-loader hint applies.

  A `.cs` target's Compile-items listing runs through the project's `prepWrapper` when it has one (see the prepWrapper section).
  Errors make `valid` false; warnings never do. With nothing stale no build runs, so the diagnostics come from the last prep build (`from: "last build at <UTC>"`); a project with no saved build is rebuilt once (`--no-incremental`). A `.cs` target is refused in a project with no `.csproj` or several, and when it is outside the csproj's `Compile` items.

  When no build was read (`options.prepare` is `never` and no earlier build was saved), each `.cs` entry is `{path, unchecked: true, from: "no build: options.prepare is never and no earlier build was saved", scenes, scenesOmitted?}` with no `errors` or `warnings`, and `csharp` has no `otherErrors`. Such a target is not counted in `checked` and never makes `valid` false.

### `get_scene_file_tree`

- **Does:** lists a scene file's nodes without running any code, instanced scenes expanded and an inherited scene's base merged: path (from the root, `.`), name, type, script, instance, groups, childCount.
- **Use:** before a scene edit, to learn node paths. `scenePath` (a `.tscn`, `.scn` or `.xscn`, or an imported model, a `.glb`, `.gltf`, `.fbx`, `.blend` or `.dae`; any other is refused: `is not a scene: get_scene_file_tree takes .tscn, .scn and .xscn files and imported .glb, .gltf, .fbx, .blend and .dae models.`), `root`, `options {maxDepth, offset, limit, prepare}`.
- **Edges:** a `root` the scene does not hold is refused as `<scene> has no node Nope: its root has no child 'Nope' (children: Boss); get_scene_file_tree without root lists its nodes.` An imported model is read as Godot imported it, so its nodes are the ones the importer made. When its `.import` is missing or out of date the prep imports it first (not with `prepare: never`), and the import shows in the result's `prep.filesWritten` as `res://<model>.import`.

  A `.blend` imports only where the editor settings name Blender. A model in a folder Godot does not scan is refused (`<res path> is in <res folder>, which Godot does not scan; move the asset out of it.`). Every other scene tool still refuses such models (`is not a scene: the scene tools take .tscn, .scn and .xscn files.`).

### `create_scene`

- **Does:** writes a new `.tscn` or `.xscn` holding one root node, with a new uid: `{scenePath, root, uid}`.
- **Use:** `scenePath`, `rootType` (default `Node2D`; a Node class or a script's `class_name`), `rootName` (default the file name in PascalCase), `options {overwrite}`.
- **Edges:** an existing file is refused without `overwrite`; a replaced file keeps its uid.

### `save_scene`

- **Does:** opens a scene and saves it again, in place or to `newPath` (save-as): `{scenePath, savedTo, uid}`. In place it writes Godot's full form (4.8: an `Object(...)` value over several lines).

  A save-as keeps the source's text (its `ext_resource` ids, its tag lines) with the new file's own header. A `.xscn` is saved whole through its addon in place, and a save-as between `.xscn` files keeps the source's comments and keys; a save-as from `.xscn` to `.tscn` writes Godot's plain form, with no comments.
- **Use:** copying a scene to a new file (`newPath` ends `.tscn` or `.xscn`); `options {overwrite}` for an existing `newPath`.
- **Edges:** a new file gets a new uid; saved over a file, the copy takes that file's uid.

### `stamp_uids`

- **Does:** gives every `.tscn`, `.tres`, `.xscn` and `.xres` with no uid yet the uid the editor would give it, in a headless Godot without running the game: `{checked, stamped: [{path, uid}], alreadyHad, uidFilesWritten?, failed?: [{path, error}], errors?}`. A `.tscn` or `.tres` gets it in its header; a `.xscn` or `.xres`, whose format has no header, gets the `<file>.uid` beside it, written by its format's saver as the editor's scan would.

  `stamped` lists the files given a uid and `uidFilesWritten` the `.uid` files written: commit them. `alreadyHad` counts the files that had a uid already, a `.xscn` or `.xres` whose `.uid` file exists among them (left alone).
- **Use:** after hand-writing scenes or resources. `projectPath`, `paths` (`.tscn`, `.tres`, `.xscn` and `.xres` files and folders, `res://` or relative to the project folder; a folder is walked deeply); left out, the whole project is walked, skipping what Godot's scan skips (a folder whose name starts with `.`, a `.gdignore`, a nested `project.godot`, the Windows hidden attribute on a file or folder).

  A folder named in `paths` that Godot's scan skips is refused whole: `paths '<path>' is a folder Godot's scan skips (<reason>), so its files get no uid from the editor either; name scanned files or folders.` The reason is `(the hidden attribute)` for a hidden folder. A header that already holds a uid is left alone whatever the uid cache says; a file the cache lists with a header that lost its uid gets the cached uid back, so references to it keep resolving.
- **Edges:** in a `.tscn` or `.tres` only the first line changes: a hand-written header's other attributes (`load_steps`) are dropped, the rest of the file is kept byte for byte; a `.xscn`'s or `.xres`'s own text never changes.

  The uid is also added to `.godot/uid_cache.bin` when the project has one. `.scn` and `.res` are not taken (`is not a scene or resource: stamp_uids takes .tscn, .tres, .xscn and .xres files and folders.`). An empty `paths`, a missing path and more than 500 files found at once are refused (pass `paths`); a file that fails is listed in `failed` while the others are still stamped.

  No build or import runs, so a `.xscn` or `.xres` is stamped only in a project whose godot-xaml addon is built and imported: otherwise its `failed` entry says `no loader reads .xscn files in this project` and names the build and the `--import` that fix it.

### `add_node`

- **Does:** adds a node named `nodeName` of `nodeType` (a Node class, a script's `class_name`, a script path, or a scene path, a `.tscn`, `.scn` or `.xscn`, added as an instance) and saves: `{path, type, index, instance?, script?}`.
- **Use:** `options {parent, properties, position}`: parent path from the root (default `.`).

  `{name: value}` set once the node is under its parent (a name may be a `:` path, as `set_node_properties` takes it), as the editor sets them (so a Control's `layout_mode` takes 0 or 1 under a Control, is 2 under a Container and 3 with no Control parent; `anchors_preset` and a non-zero `anchor_*` need `layout_mode` 1, which is applied first).

  A position among its new siblings as `move_node` takes it (default last; in 2D, sibling order is draw order).

  An instance of a format no loader reads ends with the no-loader hint.

  A script path (`res://Foo.cs`, `res://foo.gd`, no `class_name` or `[GlobalClass]` needed) makes a node of the script's base class with the script attached; `type` is that base class and `script` the path.
- **Edges:** a sibling name clash, a parent inside an instanced scene (an instance's own root may be the parent), and a scene instancing itself are refused; a property that does not take adds nothing. Under a `TabContainer`, a `position` (as `move_node`'s and `duplicate_node`'s) moves the page with its title, icon and disabled state; `options.properties` refuses `metadata/_tab_index` (see `set_node_properties`).

A script that does not compile or does not extend a Node class is refused, and a `.cs` script while the project's C# build fails, as `attach_script` refuses it.

### `delete_nodes`

- **Does:** deletes 1 to 100 `nodePaths`, with their children, and saves: `{deleted}`.
- **Edges:** the root, a node inside an instanced scene and a node an inherited scene gets from its base are refused; deleting an instance's root removes the instance. One refusal saves nothing.

### `duplicate_node`

- **Does:** copies `nodePath` and its subtree right after it, or last under `options.parent`, and saves: `{originalPath, newPath}`. The copy and every node it owns get fresh `unique_id`s, as the editor's Duplicate gives them; every other node keeps its own.
- **Use:** `newName`, else the node's name or the editor's serial name (`Sprite` gives `Sprite2`).
- **Edges:** instances stay instances; connections within the copy and out of it are kept, connections into it are not. The root is refused.

### `move_node`

- **Does:** moves `nodePath` among its siblings, or under another parent, and saves: `{path, previousPath, index, rewrittenPaths}`. In 2D, sibling order is draw order: later siblings draw on top.
- **Use:** `options {parent, position, keepGlobalTransform}`, at least one of `parent` and `position`. A position is exactly one of `{index}`, `{before: "<sibling name>"}` or `{after: "<sibling name>"}`; a negative `index` counts from the end (-1 is last). With `parent` and no position the node goes last. A reparented node keeps its global transform unless `keepGlobalTransform` is false, and its subtree stays the scene's own.
- **Edges:** refused, with the file unchanged: the root, a node inside an instance or from a base scene (the file cannot record their move), a parent that is the node or its own child, a name clash under the new parent, an `index` out of range or a sibling name that is missing or is the node itself. `Node`-typed exports and signal connections follow the node, since the save recomputes them.

  A stored `NodePath` property (an Array's or Dictionary's `NodePath`s included) of the scene's nodes, or of an instance's own nodes (editable children), that points into or out of the moved subtree is rewritten to resolve to the same node, as the editor's reparent rewrites it; a path that still resolves is left alone. Animation track paths and `NodePath`s inside resources are not rewritten.

  `rewrittenPaths` lists each rewrite as `{node, property, from, to}` (`node` is the holder's path after the move, `from` and `to` the `NodePath` text, subnames kept), `[]` when none; a value held by an instance's node is saved as an override of that node, and a node inside a non-editable instance may be listed though its write is not saved. An `AnimationPlayer`'s default `..` `root_node` under the moved node is rewritten like any other and becomes a stored value.

  In the file the moved node and every node under it keep their original property lines in their order.

  Only the tag line's `parent=`, any rewritten `NodePath` line and any line whose value the move changed (a `keepGlobalTransform` position) differ: a changed line takes the saved line in place, a line only the save has goes right after the latest saved line before it (or right after the tag line), so a new engine property lands before `script =` and a new script member after it, and one only the original has is dropped.

  The node's `[connection]` `from=`/`to=` and `[editable path=]` change in place, so the section keeps its position. A node added in the same batch at a path the moved node left is written as Godot writes a new node, with no warning.

  A node the same edit created (`add_node`, `duplicate_node`, and every node under it) and then moved is saved as a new section in Godot's form. A node moved onto the path of a node deleted in the same batch keeps its own lines; the deleted node's sections, its children's, its connections and its `editable` entries are dropped, with no full-save fallback.

### `attach_script`

- **Does:** sets `scriptPath` (`.gd` or `.cs`) on `nodePath`, replacing its script, and saves: `{path, script, previous?, kept?, dropped?, uidFilesWritten?}`. The values the previous script stored carry over as the editor carries them: a value is kept when the new script declares its name and the value's type matches (or an object fits the new export's class); `kept` and `dropped` name them.
- **Edges:** the script must compile and extend the node's class. A C# script is refused while the C# build fails. An instance's root and a node from a base scene are allowed, saved as overrides.

### `load_sprite`

- **Does:** sets the `texture` of `nodePath` (Sprite2D, Sprite3D, TextureRect, NinePatchRect, Polygon2D, or any node with a Texture2D `texture`) to `texturePath` and saves: `{path, texture}`.
- **Edges:** `texturePath` is an image, a `.tres`, `.res` or `.xres` (any other is refused: `… and .tres, .res or .xres textures.`).

  An image never imported is imported first by the editor's full scan, which writes `.import` and `.uid` files across the project: expect those in the diff.

  An image in a folder Godot does not scan (a name starting with `.`, the Windows hidden attribute, or holding `.gdignore` or a nested project's own `project.godot`) is refused: `… is in res://<folder>, which Godot does not scan; move the asset out of it.`.

  A hidden image file is refused with `res://<path> has the hidden attribute, which Godot does not scan; clear it or move the asset.`.
### `set_node_properties`

- **Does:** sets 1 to 100 `updates` `{nodePath, property, value}`, reads each back (floats compared as `set_property` compares them), and saves: `{results: [{nodePath, property, before, after}]}`.
- **Use:** values as `set_property` takes them, typed arrays and dictionaries included; a resource as a `res://` or `uid://` path, `{resource: path}`, `{type, ...properties}` or null; a Node-typed export (GDScript or C#, a `[GlobalClass]` type included) as a path from the scene's root (`"Card"`, `"Board/Card"`, not the `../Card` the saved file holds).
- **Refusals:** a Node-typed export given a non-string or absolute path, a path with no node, or a node of the wrong class is refused with the reason (`no node at "Card" from the scene root`, `"Card" is a Label; the export takes Button`; a node whose script has a class name is named by it, `"Card" is a CardView (Control); …`, and a hint listing several classes reads `takes Node2D or Control`).
- **Property paths:** `property` may be a `:` path as `set_property` takes it (`material_override:albedo_color`, `position:x`), also in `add_node`'s `options.properties` and in `batch_scene_operations` steps; the result echoes the property as written with the leaf's `before`/`after`.

  A built-in sub-resource the scene owns is set in place and saved once (shared by several nodes, it changes for all of them); one made local to scene from a base or instanced scene is saved as an override of the whole resource. A path whose head is an engine property a C# field hides sets the engine value. Within one call, an update whose path starts with or runs through a property another update sets on the same node is applied after it; results keep input order.
- **Path refusals:** each is prefixed `Property '<path>' on '<node>': `.

  Through a resource file the scene only references: `<reached> is <res path>, a resource file this scene only references; set <reached> to a {type: "<Class>", ...} value to give the node its own, or edit <res path>.`

  Through a base or instanced scene's resource: `<reached> belongs to the base scene <path>; set <reached> whole to override it.` Through a node: `<path> holds a node; set the property on that node's own path.`

  An empty Object: `<path> holds no object, so it has no property <next>.` An index: `property paths reach Object properties and one value component; <segment> indexes a <type>.`

  `resource_path` as the leaf: `<path> names a resource's file path, which a scene edit cannot change.` A missing segment: `<node> has no property <path up to the first missing segment>.`
- **Tab pages:** `metadata/_tab_index` is refused, here and in `add_node`'s `options.properties`: `metadata/_tab_index is set by Godot from the page's position in its TabContainer; move the node instead.` `metadata/_tab_name`, a page's custom title, stays settable.
- **Edges:** a node from a base scene, or inside an editable instance, may be set (saved as an override); inside another instance it is refused. A non-zero `anchor_*` on a Control in Position layout (`layout_mode` 0) is refused unless the node already holds that value: set `layout_mode` 1 first (a full rect is `layout_mode` 1, `anchors_preset` 15, `grow_*` 2); the editor cannot make a Position node with anchors.

  Under a Container, `anchor_*`, `offset_*`, `grow_*` and `anchors_preset` are refused unless unchanged, since Godot saves none of them there: set `size_flags_*` instead. All or nothing.

### `get_node_properties`

- **Does:** reads 1 to 50 `nodes` `{nodePath, properties?, changedOnly?}` of a scene file; nothing is saved: `{results: [{nodePath, type, script?, properties} | {nodePath, error}]}`.
- **Use:** `changedOnly` for just what the scene file stores for the node; `options {prepare}`. A `properties` entry may be a `:` path as `set_node_properties` takes it (`material_override:albedo_color`), keyed in the result as written; with `changedOnly` a path is kept when the scene stores its first name.
- **Edges:** the scene is instantiated to read it, so its scripts' `_init` runs (never `_ready`). A missing node fails its own entry alone.

### `get_node_signals`

- **Does:** lists a node's signals and the persistent connections the scene makes from each; nothing is saved.
- **Use:** before `connect_signal` or `disconnect_signal`; `options {prepare}`.
- **Edges:** connections made by `connect()` in code are not listed. `inherited: true` marks a connection from an instanced or base scene, which only that scene's file can change. A C# script's signals are missing while its build fails (`warning` says so).

### `connect_signal`

- **Does:** saves a persistent connection from `signal` on `nodePath` to `target {nodePath, method, binds?}`: `{from, signal, target, method}`.
- **Edges:** refused, saving nothing: a missing node, signal or method; an emitting node inside a non-editable instance; arguments plus binds that do not fit the method; a bind that does not convert (an array of Objects says why; a Node-typed parameter takes a path from the scene root and is refused for the same three reasons as `set_node_properties`); a signal already connected to that method.

### `disconnect_signal`

- **Does:** removes the connection from `signal` on `nodePath` to `target {nodePath, method}`, whatever its binds.
- **Edges:** an inherited connection is refused, naming the scene whose file makes it.

### `export_mesh_library`

- **Does:** builds a GridMap MeshLibrary from a 3D scene by the editor's Import from Scene rule and writes it to `outputPath` (`.tres` or `.res`); the scene is only read: `{outputPath, items: [{id, name, shapes, navigation}], replaced?}`.
- **Use:** `meshItemNames` to keep only some items; `options {overwrite}`.
- **Edges:** every MeshInstance3D with a mesh below the root is an item named after its node; two nodes of one name make one item (`replaced`). No previews are made. A file the scene uses is refused as `outputPath`, whether directly, through an instanced scene or a resource file, or by a node an earlier `batch_scene_operations` step changed; the refusal names the file or node (`through res://cell.tscn`, `through node Grid`).

  A replaced `.res` keeps its uid when the project has an import cache (`.godot/uid_cache.bin`) and gets a new one in a never-imported project (a `.tres` keeps its own).

### `batch_scene_operations`

- **Does:** runs 1 to 100 scene edits on one scene in a single headless Godot and saves once: `{passed, steps, failedAt?, uid?}`.
- **Use:** any change of more than one edit: each step is `{tool, args}`, `tool` one of `delete_nodes`, `attach_script`, `duplicate_node`, `move_node`, `load_sprite`, `add_node`, `set_node_properties`, `connect_signal`, `disconnect_signal`, `export_mesh_library`, `args` that tool's own arguments without `projectPath` and `scenePath`. Later steps see earlier ones (add a node, then connect its signal).
- **Shapes:** `args` by tool (`?` marks an optional key): `delete_nodes {nodePaths: [path]}`; `attach_script {nodePath, scriptPath}`; `duplicate_node {nodePath, newName?, options?: {parent?}}`; `move_node {nodePath, options: {parent?, position?: {index}|{before}|{after}, keepGlobalTransform?} (parent, position or both)}`.

  `load_sprite {nodePath, texturePath}`; `add_node {nodeType, nodeName, options?: {parent?, properties?: {name: value}, position?: {index}|{before}|{after}}}`; `set_node_properties {updates: [{nodePath, property, value}]}`.

  `connect_signal {nodePath, signal, target: {nodePath, method, binds?: [value]}}`; `disconnect_signal {nodePath, signal, target: {nodePath, method}}`; `export_mesh_library {outputPath, meshItemNames?: [name], options?: {overwrite?}}`.

  A step with an unknown or missing top-level argument is refused with the tool's shape appended (`set_node_properties has no argument 'nodePath'; it takes: updates. Its shape: {updates: [{nodePath, property, value}]}.`).
- **Edges:** every step is checked before Godot starts. At the first failed step nothing is saved and no library written. One Godot start for the lot, so it is much faster than the tools one by one.

## Project profiles: `godot-mcp.json`

A `godot-mcp.json` beside `project.godot` sets launch defaults for every `run_project` on the folder.

Top-level keys: `scene`, `userArgs`, `engineArgs`, `resolution` (`WIDTHxHEIGHT`, lowercase `x`), `quiet`, `audible` (a bool: a quiet run keeps its audio driver), `env` (an object of strings, laid over the server's environment for the game).

Also top-level keys: `userData` (`"real"`, `"scratch"` or `{"seed": "<folder>"}`, as `run_project`'s; scratch scenes fall back to it when `scratch.userData` is not set), `projectSettings` (as `run_project`'s, written into the run's `override.cfg`), `presets`, `prepWrapper`, `processes`, `godot` (the Godot version the project runs on, such as `"4.8"`; see [The Godot version a project asks for](#the-godot-version-a-project-asks-for)).

Each preset under `presets` takes the launch keys among them, plus `session` and `description` (what the preset is for; an unknown `options.preset` is refused listing each preset as `name (description)`). The file may carry `//` and `/* */` comments and trailing commas, so a value can sit beside a note on why it is set.

`run_project`'s `options.preset` layers a preset over the top level, and the call's own arguments override both: `scene`, `resolution`, `quiet`, `audible` and `userData` are replaced by the later layer, `userArgs` and `engineArgs` append, and `env` merges per variable (the call over the preset over the top level; no variable can be removed), as `projectSettings` does per setting name (a name given twice in one file's object is refused with the file's path).

In the file, a `GODOT_MCP_*` name in any case, an empty name, a name holding `=` or NUL, two names differing only in case, and a non-string value or one holding NUL are refused with the file's path. The session name is `options.session`, else the preset's `session`, else the folder's.

Parsing is strict: an unknown key, a wrong type or a bad resolution refuses the launch with the file's path and the fix. `restart_project` reuses the merged launch and does not re-read the file. The profile is not a tool and applies to `run_project` only, except `prepWrapper` and `godot`.

`prepWrapper` (an array of strings: a program, then its arguments) runs the prep's processes, the C# build, the import and a process's `prep`, through a project's own wrapper such as a gate script, for every tool that preps: launch, restart, preview and the headless tools. `validate`'s Compile-items listing (`dotnet msbuild`, for a `.cs` target) runs through it too, in a light slot; with no wrapper it runs dotnet directly.

Each runs as the wrapper followed by the process's absolute path and arguments, from the project folder.

`{log}` in any element becomes the step's log (`.godot/godot-mcp/build.log`, `import.log`), `{ceiling}` the step's ceiling in seconds: 300, and 120 for the Compile-items listing, so a gate that refuses a long run of a command it does not know still takes it.

`{slot}` in any element becomes the step's slot (`heavy` for the build, the import and a process's `prep`, `light` for the Compile-items listing).

`{cwd}` in any element becomes the step's own working directory, absolute with no trailing separator: the folder its command would run in unwrapped (the csproj's folder for the build and the listing, the project folder for the import, the process's `cwd` for a process `prep`), which a gate passes on as `--cd {cwd}`.

A wrapper without `{slot}` is filled in as before and keeps its own slot for every step.

A wrapper program with a folder in it (`./tools/x.ps1`) is relative to the project folder, a bare name is found on `PATH`. When the wrapper takes `{log}`, it writes that log and its own output goes to `build.wrapper.log` / `import.wrapper.log` beside it, and an import's second pass writes `import.2.log`.

`{log}` may hold anything the wrapper writes, such as every line prefixed, because the server reads MSBuild's own files first.

The C# build's diagnostics come from MSBuild's quiet file logger (`.godot/godot-mcp/build.diagnostics.log`, from `-fl` and `/flp:LogFile=…;Verbosity=quiet`) while the Compile-items listing reads MSBuild's result file (`compile-items-<guid>.json`, from `/getItem:Compile` and `/getResultOutputFile:…`), so `validate`'s C# errors and warnings name their source file under a prefixing wrapper.

The switches are on the command line in MSBuild's slash form: a PowerShell wrapper (`pwsh -File`) keeps `/name:value` whole where it splits `-name:value` at the colon, and a gate that routes the build to another machine sees and rewrites the path after the colon.

When MSBuild's file is missing (a routed build's diagnostics file stays on the builder) or a failed build's file logger holds no error (MSBuild's early errors such as MSB1009 reach only the console log), the server reads the captured `build.log` instead (the listing, when MSBuild wrote no result file, reads its own log), and under a prefixing wrapper those lines keep its prefix.

`build.log` and `build.diagnostics.log` are deleted before each build, so a build whose command never ran (a wrapper exiting 124) leaves no earlier build's log or diagnostics. A listing's `compile-items-<guid>.log` and `.json`, and its `.wrapper.log` when the wrapper names `{log}`, are deleted once it succeeds and kept when it fails.

The import is read differently: its `ERROR:` check reads the import log, and counts an engine `ERROR:` line whether it starts the line or follows the `<stamp> out ` or `<stamp> err ` a gate puts before each line it logs; a wrapper that prefixes lines in another shape hides an import error from it.

A wrapped process has no stall kill (a gate prints `gate: waiting for a <kind> slot …` once and `gate: still waiting for a <kind> slot (<s> s)` every 30 s, but the server cannot rely on that), the ceiling still holds, and a wrapper exit of 124 refuses the prep with `the prep wrapper stopped the build (exit 124); its log: …`.

`prep.note` says `ran through prepWrapper (<program>)`. A wrapper that stops the Compile-items listing refuses `validate` with `the prep wrapper stopped the Compile items listing of <csproj> (exit 124); its log: …; the wrapper's output: …`.

A wrapped step's ceiling does not count a gate's wait for a slot: it runs from the wrapper's start until the wrapper's console prints a `gate: waiting for a …` (or `gate: still waiting for a …`) line, stops there, and starts fresh at the `gate: took a …` line. A wrapper that prints no waiting line (a gate that got its slot at once, any other wrapper) keeps the ceiling from its start, and a waiting line after the took line is ignored.

Every wrapped step is also killed at 5 x the ceiling (1500 s) of wall time from the wrapper's start, queued or not, with the usual backstop wording; the wait and took lines are gate prose, so if the took wording stops matching the ceiling never restarts and only that backstop bounds the step.

A wrapped build, import, process prep or Compile-items listing killed while its last classified line is a waiting line says so before its log: `It was still waiting for a slot: "<the waiting line, cut to 200 characters>". Its log: …`.

A malformed `godot-mcp.json` refuses any prep that runs a process.

The wrapper's closing verdict line from its capture log is reported verbatim, cut to 200 characters, as `prep.buildGate` / `prep.importGate`, and as `prep.gate` for a process's `prep`.

The verdict line is the last `gate: passed in …` or `gate: FAILED (status …)` line, or, when the gate killed the run, its last `gate: STALLED`, `gate: TIMED OUT`, `gate: BACKSTOP` or `gate: TRANSFER …` line, never the `gate: restored …` a routed run prints after its verdict.

The capture log is `build.wrapper.log` when the wrapper takes `{log}`, else `build.log`, the import's likewise, its second pass's when it ran twice.

Each is left out when no prepWrapper ran or its log holds no such line; a capture log that cannot be read gives no field and a stderr warning, a missing one neither.

A process's `prep` (under `processes.<name>`, a non-empty array of non-empty strings: a program, then its arguments, shaped like `command`) is wrapped the same way, but its log is `.godot/godot-mcp/process-<session>.prep.log` (the wrapper's own output in `process-<session>.prep.wrapper.log` when it owns `{log}`), and a bare program is left to the wrapper's `PATH`.

It runs in the process's `cwd`. When the `prepWrapper` contains `{cwd}`, the wrapper starts in the project folder (so a project-relative wrapper script path resolves) and gets the process's `cwd` as `{cwd}`, which it passes on (a gate's `--cd {cwd}`) so the prep's command runs there.

A wrapper without `{cwd}`, like no wrapper, starts the wrapper and the command both in the process's `cwd`, so its script must then be named by an absolute path. It runs with the process's `env`, so a build reads the same variables (an MSBuild `Configuration`, a `CARGO_TARGET_DIR`) as the process it builds for. A prep that runs past its ceiling is stopped with its whole process tree and refuses the start, naming its log.

```json
{ "prepWrapper": ["gate", "run", "--log", "{log}", "--timeout", "{ceiling}", "--slot", "{slot}", "--"] }
```

```jsonc
{
  "resolution": "1280x720",
  "presets": {
    // Two Godot runs of the same game on one folder, each a session of its own;
    // both must take the same quiet and shutOutRealGamepads.
    "host": { "userArgs": ["--host"], "session": "host", "quiet": false },
    "guest": { "userArgs": ["--join=127.0.0.1"], "session": "guest", "quiet": false },
  }
}
```

### `processes`

A `processes` object declares the programs `run_process` starts, each keyed by the name a call passes as `process`:

```jsonc
"processes": {
  "server": {
    "command": ["dotnet", "run", "--project", "../Delve.Server", "--", "--dev-cheats"],
    "cwd": ".",
    "env": {"Delve__DataDir": "../../.tmp/drive-runs"},
    "ready": {"output": "Now listening on", "timeoutMs": 120000},
    "description": "the game server; pass --port <n> as args"
  }
}
```

`command` (required) is a non-empty array of non-empty strings, the program and then its arguments: a program with a folder in it is relative to the project folder, a bare name is found on `PATH`, and `run_process`'s `args` append after them.

`cwd` is the folder the program runs in, relative to the project folder (an absolute path or one that leaves it is refused); left out, the project folder. `env` sets variables over the server's environment, with no way to remove one (`run_project`'s `env`, top-level and in a preset, has the same shape, for the game). `description` says what the process is, shown when a call names one the file does not declare.

`ready {output, timeoutMs}` is the line `run_process` waits for before returning: `output` must compile as a .NET regular expression matched against stdout and then stderr, and `timeoutMs` is 1 to 600000 of load-adjusted time, 60000 when left out.

A call's `options.ready` replaces the entry whole, and `restart_project` waits on it again; to wait for a later line, use `wait_for`'s `output` condition.

The section is parsed strictly with the rest of the file: an unknown key, a wrong type, an empty `command`, a bad `ready.output`, a duplicate process name and a `cwd` that is absolute or leaves the project folder are each refused with the file's path and the fix. A process is not a preset and not a `run_project`: presets still launch Godot only.

## Worked drives

### Reproduce a UI bug and screenshot it

1. `run_project {projectPath}`: note `session`; check `prep` when the project is C#.
2. `get_ui_elements {filter: "BaseButton"}`: find the button's `path` and check `disabled` and `visible`.
3. `click {target: {element: "Main/Menu/Settings"}}`: read `errors` in the result; a handler error shows its file and line here.
4. `wait_for {condition: {node: "SettingsPanel", exists: true}, timeoutMs: 3000}`: `met: false` means the panel never appeared; `last` shows what was seen.
5. `take_screenshot {}`: look at the preview; pass the `path` to the user.
6. `get_errors {since: 0}` for warnings, then `stop_project`.

### Step physics frames and assert with `wait_for`

1. `run_project {projectPath, scene: "res://tests/jump_test.tscn"}`.
2. `frame_control {action: "pause"}`.
3. `set_property {node: "Player", property: "velocity", value: {x: 0, y: -400}}`: check `after` matches.
4. `frame_control {action: "step", count: 10, options: {unit: "physics", screenshot: true}}`: `physicsFrames` is 10; the image shows the frame after the tenth tick. The game stays paused.
5. `wait_for {condition: {node: "Player", expression: "node.position.y < 300"}, timeoutMs: 0}`: a check-once wait, accepted while paused; `met` is the assertion and `value` what the expression returned. A property equality works the same way: `{node: "Player", property: "position:y", equals: 280}`.
6. Repeat steps 4 and 5, then `frame_control {action: "resume"}`.

### Edit a scene headlessly, then preview it

1. `list_sessions`: a live session on the folder can keep running; it sees the edits only after `restart_project`.
2. `create_scene {projectPath, scenePath: "res://ui/hud.tscn", rootType: "Control"}`.
3. `batch_scene_operations {projectPath, scenePath: "res://ui/hud.tscn", steps: [{tool: "add_node", args: {nodeType: "Label", nodeName: "Score", options: {properties: {text: "0", position: {x: 16, y: 16}}}}}, {tool: "attach_script", args: {nodePath: ".", scriptPath: "res://ui/hud.gd"}}]}`: `passed: true` and a `uid`; on failure `failedAt` names the step and nothing was saved.
4. `validate {projectPath, targets: ["res://ui/hud.tscn", "res://ui/hud.gd"]}`: `valid: true`, or the first error per file.
5. `get_scene_file_tree {projectPath, scenePath: "res://ui/hud.tscn"}`: confirm the node paths.
6. `preview_scene {projectPath, scene: "res://ui/hud.tscn", options: {resolution: "1280x720"}}`: look at the image; `errors` holds anything `_ready` raised.

### Drive a gamepad menu

1. `run_project {projectPath, options: {shutOutRealGamepads: true}}`: so a pad on the desk cannot move the focus under you.
2. `get_ui_elements {filter: "Button"}`: learn the menu's buttons.
3. `gamepad_button {button: "DPAD_DOWN"}`, or `gamepad_stick {stick: "left", position: {x: 0, y: 1}, options: {release: true}}`: without `release` a second push does not move focus again.
4. `wait_for {condition: {expression: "root.gui_get_focus_owner().name == \"Options\""}, timeoutMs: 1000}`: `met: true` confirms where focus went.
5. `gamepad_button {button: "A"}`, then `wait_for` on the screen it opens.

### Record a clip around a bug

1. `run_project {projectPath, options: {record: true, dropIdle: true}}`: `recording.path` is the movie in progress. `dropIdle` keeps the clip to the tool calls (with their audio): without it the clip also holds every frame drawn while you were between calls. Leave it out when the moment you want runs between calls, such as a game animation you let play while you think.
2. Drive to just before the bug. `record_mark {mark: "start"}`: note `frame`. To open the clip on the frame a condition comes true, send `wait_for {condition, options: {then: {record: {mark: "start"}}}}` instead: its `then.record` is the same result.
3. Trigger the bug with the input tools. The run is at a fixed 60 fps, so millisecond durations no longer match game time: wait on conditions with `wait_for`, not on durations.
4. `record_mark {mark: "stop"}`.
5. `stop_project`: `recording.clips` lists one `.mp4` for the pair, and the full movie is gone; `recording.error` means ffmpeg was missing or failed and `recording.path` is kept instead.

### Record a clip as a player sees it

1. `run_project {projectPath, options: {quiet: false}}` (add `mute: true` to keep it silent), or attach to a game that is not quiet. Leave out `record`: the game keeps its own clock.
2. `record_mark {mark: "start"}`: it answers once the first frame is in, with `path`, the `.mp4` the clip becomes, and the `width` and `height` of the window.
3. Drive with the input tools; durations and `wait_for` are real time, so waits count as they play.
4. `record_mark {mark: "stop"}`: `clip` has `path`, `seconds`, `frames`, `averageFps` and `audio` (whether it has the game's sound); read `warning` for a busy machine, a resize, a minimized span or a missing audio track. Keep the window unminimized meanwhile.

### A `batch_drive` regression check against a baseline

1. Once, in a known-good build: drive to the state, `frame_control {action: "pause"}`, `save_screenshot_baseline {name: "hud-idle", crop: {x: 0, y: 0, width: 400, height: 80}}`.
2. After a change: `run_project`, then one call:

   `batch_drive {steps: [{tool: "click", args: {target: {element: "Main/Menu/Play"}}}, {assert: "wait", node: "Hud", exists: true}, {tool: "frame_control", args: {action: "pause"}}, {assert: "property", node: "Hud/Score", property: "text", equals: "0"}, {assert: "screenshot", name: "hud-idle", maxChangedRatio: 0.001}, {assert: "no_errors"}]}`

3. Read `passed`. On failure `failedAt {index, reason}` names the step; for a screenshot failure the step's error carries the comparison, and `compare_screenshot {name: "hud-idle"}` outside the batch returns the diff image to look at.

### Drive a host and a headless client

1. Pick a loopback port both runs take, and give the game an argument that names it.
2. `run_project {projectPath, scene: "res://Lobby.tscn", userArgs: ["--host=<port>"], options: {session: "host"}}`: the host is a windowed game, so it can be screenshotted.
3. `run_project {projectPath, scene: "res://Lobby.tscn", engineArgs: ["--headless"], userArgs: ["--join=<port>"], options: {session: "guest"}}`: the guest is a run like any other, driven and read by every runtime tool.

   A headless run without `--resolution` lays its Controls out at the project's window size, as a windowed run does (Godot's headless root window is 64x64, so the server has the bridge size it), and its result's `window` reports that size. Both sessions on the folder must take the same `quiet` and `shutOutRealGamepads`.
4. Wait for the join before driving: `wait_for {condition: {output: "<the line the guest prints when it joins>", stream: "stdout"}, session: "guest"}` answers once the guest prints that line, from the run's captured output; an attached session has none and is refused. Then `wait_for {condition: {node: "<the host's node>", property: "<its connected flag>", equals: true}, session: "host"}` for the host's side.
5. One `batch_drive` acts in one and checks the other: `batch_drive {steps: [{tool: "click", args: {target: {element: "Main/Lobby/Start"}}, session: "host"}, {assert: "wait", node: "Main/Hud/Status", property: "text", equals: "started", session: "guest"}]}`. `passed: true` means the host's click reached the guest's label.

   For an effect that lasts one frame, arm the wait first in a parallel group: `batch_drive {steps: [{parallel: [{assert: "wait", node: "Main/Hud/Status", property: "text", equals: "started", session: "guest"}, {tool: "click", args: {target: {element: "Main/Lobby/Start"}}, session: "host"}]}]}`. The wait has written its request before the click starts, and the group ends when both have answered; order the host's click and the guest's met wait by `metAt - startMs`, two numbers of one result.

   A wait for any UI change takes the same place: `{assert: "wait", uiChanged: "now", session: "guest"}` in the group snapshots the guest's UI as it starts, which no gesture in that session would, and is met when the host's click changes it; a plain `uiChanged: true` there is refused with no baseline.
6. `list_sessions` lists both names, and `stop_project {session: …}` stops each; the folder's `override.cfg` goes with the last one.

Wait on state that persists: a step after the other session's input misses a one-frame effect (measured 30 of 30 in the spike). A guest that must be screenshotted is a quiet windowed run instead, since a headless one has no picture and no `window` in its result.
