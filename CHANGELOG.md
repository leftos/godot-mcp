# Changelog

What changed in each version of the godot-mcp server, newest first. The version is `VersionPrefix` in `Directory.Build.props`, and the build stamps the commit after a `+` (`0.3.1+<sha>`). Builds before 0.1.0 carry no version.

## 0.50.1 - 2027-01-01

### Fixed

- `take_screenshot` at a `scale` above 1 no longer times out while the game saves a very large picture.
- `diff_snapshots` no longer reports a node as added or removed when one of the two state reads merely left it out.

### For agents

- `diff_snapshots`: such nodes are in `notCompared`, with `notComparedCount`; raise `maxNodes`, or narrow the kept read with `node` or `keys`, to compare them.

## 0.50.0 - 2027-01-01

### Added

- `run_scratches` with `options.capture.folder` keeps each scene's log beside its screenshots, out of the 20-run prune.
- `get_game_state` can read one node's state whole up to 40,000 characters, with `options.maxStateLength`.
- `take_screenshot` and `save_screenshot` write WebP for a path ending in `.webp`, lossless or at a quality you choose.
- A project can name the Godot version it runs on, with `"godot": "4.8"` in `godot-mcp.json`; a launch on any other is refused.
- `run_scratches` can leave a scene's game running after its last step, so you can drive on from there, with `options.leaveUp`.

### Changed

- A project last saved by a newer Godot than the server's is refused instead of started on the older one.

### For agents

- `run_scratches`: with `capture.folder`, a scene's `log` names the kept copy, `<folder>/<scene>/run-<session>-<runId>.log`.
- `get_game_state`: `options.maxStateLength` (4000 by default) also holds for `diff_snapshots`' live read, so a game need not split its state over several nodes to stay under 4000 characters.
- `take_screenshot`, `save_screenshot`: `options.quality` (0 to 100) makes a `.webp` lossy; `capturePath` stays the PNG, the file `crop_screenshot` can read.
- `godot-mcp.json` takes a top-level `godot`, such as `"4.8"`; a server older than this version refuses a file that holds it.
- A refusal naming `config/features` means `GODOT_PATH` names too old a Godot for the project: point it at the right one, or set `godot` to run on the older one.
- `run_scratches`: `options.leaveUp: true` takes one scene in one batch; the result has `leftUp: true` and a live `session`, which `stop_project` ends. Its exit is not judged.

## 0.49.0 - 2027-01-01

### Added

- `crop_screenshot` reads 16-bit, palette, greyscale and interlaced PNGs, so renders and downloaded references can be cropped too.
- `run_csharp` takes a type alias in `options.usings`, such as `Timer = System.Timers.Timer`, for two types that share a name.

### Changed

- `run_scratches` plays the steps you name in the order you name them, after any setup steps, so you can replay a fault one step leaks into the next.
- A game godot-mcp starts opens windowed, even in a full-screen project, and ignores the settings file where the game saves the player's own choices.

### Fixed

- `validate` on C# files works again in a project whose builds run through a gate, in a fresh worktree too.
- A reply too large for the bridge, such as `snapshot_subtree` of a whole large scene, is refused with how to narrow it, and no longer ends the session.

### For agents

- `run_scratches`: `options.steps` and `--steps` order the run; setup steps play first, and `selected`, `stepList` and `details` follow the play order.
- `run_project`, `preview_scene`, `run_scratches` and a quiet `attach_project` or `arm_project`: the game opens windowed, whatever mode the project sets, and its `application/config/project_settings_override` file is not read.
- `run_project`: to play with the player's own settings file, pass its path as `options.projectSettings {"application/config/project_settings_override": …}`; `display/window/size/mode` is still refused.
- `validate` on `.cs` targets: its project query asks a `prepWrapper` gate for 120 s, so building the project by hand first is no longer needed.
- `snapshot_subtree` and every other call: a reply over 16 MB fails with "ask for less", and the session lives on; pass `properties` or a smaller `node`.
- Any call to a game that runs on without its bridge says so and names `stop_project`, where it used to say that no session was running.
- `crop_screenshot`: 16-bit, palette, greyscale and interlaced PNGs are read, so a separate crop script for them is no longer needed.
- `run_csharp`: `options.usings` takes an alias, `"Timer = System.Timers.Timer"`; an alias inside the snippet still does not compile.

## 0.48.0 - 2026-12-23

### Added

- Godot 4.8 projects are supported beside 4.7.2 ones: driving a game, the C# tools, scene edits and stopping work as on 4.7.
- `run_scratches` can keep a run's step screenshots in a `.tmp` folder you name, out of the 20-run prune.

### Fixed

- Text over several lines in `project.godot`, such as a long description, no longer hides the settings after it, such as a custom user data folder.
- Headless scene edits no longer lose some edits to multi-line text.
- A real-time clip keeps its true length and timing when the video encoder is slow or stalls.
- A Godot of another version than a C# project's `Godot.NET.Sdk` no longer rewrites its `.csproj`: imports and `run_editor` are refused first.
- A second `stop_project`, even one overlapping the first, no longer reports the folder free while a killed game or a process it left may still hold it.
- On a busy machine, `stop_project` and `restart_project` no longer lose the exit code of a game that quit but was slow to end.

### For agents

- `run_scratches`: `options.capture` takes `folder` (`.tmp/<name>`, one per run); each shot is `<folder>/<scene>/<index>-<step>.png`. The command line has no flag for it.
- `watch` takes Godot 4.8's `video/streaming_texture_mem_used` monitor.
- Real-time clips: `clip.seconds` and frame times come from the capture helper's clock, and a clip stalled over its stop ends at the stop.
- `stop_project`: a killed game stays in `gameStillRunning` or the could-not-be-opened warning until its handle shows it gone, and a second stop waits for it even while the first still runs.
- `stop_project` and `restart_project`: `leftRunning` and `previousLeftRunning` can come with `alreadyExited` and `previousAlreadyExited` true, for programs left by a game that had quit by itself; a run's are ended, an editor session's only waited for and listed.
- `run_editor`, and any launch or prep whose import is due, refuse a C# project whose `Godot.NET.Sdk` names another Godot minor than the one `GODOT_PATH` starts.
- The C# tools (`cs_call`, `cs_get`, `cs_set`, `cs_members`, `run_csharp`, C# state reads) work on Godot 4.8; a claim that they need 4.7 is stale.
- Godot 4.8.0 itself: a button enabled while it is pressed fires `pressed` at the release, and a dialog's `title` reads `""` unless the game set it, so match the dialog by its node or text.

## 0.47.1 - 2026-11-23

### Fixed

- A project whose `prepWrapper` is a gate no longer refuses its prep on a cold `.godot` cache: the import runs its second pass.

### For agents

- `run_project`, `validate` and every prep through a gate `prepWrapper`: a cold cache's import runs twice instead of refusing with `exited 1`, so no `import` beforehand is needed.
- `scroll`: a negative `notches` is refused with `… A negative notches does not reverse the scroll: set direction to up, down, left or right instead.`
- `crop_screenshot` and `inspect_node`: the skill now names `projectPath` as required and `node` (not `target`) as `inspect_node`'s argument.

## 0.47.0 - 2026-11-19

### Added

- `batch_drive`'s property, expression, state and wait assertions take a call, so one step can play a scratch step and wait for it.

### Changed

- Two calls that run game code on one session at once no longer overlap: the second is refused, naming the call still running.

### For agents

- `batch_drive`: `property`, `expression`, `state` and `wait` take `call` as `wait_for`'s `options.call`; the result adds `call: {value}`.
- A second `call_method`, `run_script`, `cs_call`, `call_game_tool`, `run_csharp`, or call-carrying wait, capture or watch on a busy session fails: `session '<name>' is running <what> for <n> s; …`.

## 0.46.1 - 2026-11-19

### Fixed

- `validate` under `prepare: never` with no saved C# build no longer reports its C# scripts as clean: it marks them unchecked.

### For agents

- `validate`: with no build read, each `csharp.files` entry is `{path, unchecked: true, from, scenes}`, left out of `checked`, and `csharp` has no `otherErrors`.

## 0.46.0 - 2026-11-19

### Added

- `hover` waits for a game-drawn tooltip that says when it is due, instead of giving up at Godot's tooltip delay.
- `run_scratches` takes step ranges such as `"2-5"` in `options.capture.steps`, as `options.steps` does.

### Fixed

- A summarized `batch_drive` reply keeps each passed step's call that raised, for every tool, so a drive sees which step raised.

### For agents

- `batch_drive`: a digested or left-out passed step keeps its `call` when it raised, trimmed to `{raised, valueLength}` if the reply stays over.
- `hover`: an `mcp_tooltip` node's pending state may carry `dueMs`; a `timeoutMs` left out grows to it plus 1 s, at most 10 s.
- `run_scratches`: `options.capture.steps` takes ranges; the step options say indices count from 0, and a refusal listing a scene's steps reads `its steps, numbered from 0, are …`.

## 0.45.1 - 2026-11-18

### Added

- `run_scratches`, `preview_scene` and the headless tools also note a missing or stale Debug C# assembly under `prepare: never`.

### Fixed

- A `hover` over a C# game's own tooltip no longer times out while the game first loads the C# state helper.
- A stop on a busy machine no longer kills a game that is only slow to answer: its 2 s check counts load-adjusted time.
- A `stop_project` on a folder while the first stop still waits for the quit game's leftover processes waits for them too, instead of refusing.

### For agents

- `hover`: on a C# session the server waits 30 s more for the reply, as wall time even while recording; a C# tooltip node that frees itself in its state read is skipped.
- `stop_project`, `restart_project` and an attached game's stop: a game is killed as silent only after 2 s of load-adjusted time without answering its ping.
- `stop_project`: a leftover process Windows refused to open is named in `warning` as one the stop could not wait for.
- `run_scratches`, `preview_scene`, `validate`, `get_scene_file_tree`, `get_node_properties`, `get_node_signals` with `prepare: "never"`: `prep.note` says when the Debug C# assembly is missing or stale.

## 0.45.0 - 2026-11-18

### Added

- A `prepare: never` launch of `run_project`, `run_editor` or `restart_project` notes a missing Debug C# assembly, or one older than its sources.
- `crop_screenshot` takes `options.path` to write the crop to a `.png` in the checkout's `.tmp`, instead of beside the source.
- A `batch_drive` reply past 20000 characters comes back as a per-step summary, with the whole result in a file `full` names; `options.result` picks `full` or `summary`.
- `validate` checks `.gdshader` and `.gdshaderinc` targets headless and reports each shader compile error with its file and line.

### Fixed

- A scratch step whose game clock ran only part of its pace or until guard now says how much ran, instead of calling the clock stood still.
- On a busy machine the server's exit gives its games 10 s of load-adjusted time to quit, up to 20 s of wall time, before killing them.
- A tooltip still pending when the game's own `_input` handles an Escape now shows after its delay instead of being dropped.
- A second `stop_project` no longer risks killing an unrelated process that took a stopped game's pid between its check and its kill.

### For agents

- `crop_screenshot`: `options {path, overwrite}`; `options.path` writes the crop to a `.png` in the checkout's or main checkout's `.tmp` instead of beside the source (`overwrite` to replace a file there); the result's `path` is that file.
- `batch_drive`: a reply past 20000 characters comes back as a per-step summary with `full` (the path of `.godot/godot-mcp/batch-result-*.json`, the whole result) and `cut` (what was left out); `options.result: "full"` never cuts, `"summary"` always does. Failed steps stay whole; a passed result over 1000 characters becomes a digest that keeps its `errors`, with `resultOmitted`.
- `validate`: takes `.gdshader` and `.gdshaderinc` targets; each compile error comes back as `{message, file, line}` (an include's own path and line for an error inside it); a missing include reads `Shader include file does not exist: <path>` on its `#include` line; an include is checked through the shaders that include it, and a new `notes` field says when none does. The no-target sweep includes `.gdshader` files.
- `run_project`, `run_editor`, `restart_project` with `prepare: "never"`: `prep.note` says when the Debug C# assembly the run loads is missing or older than the project's sources, naming both times.
- `run_scratches`: a step whose game clock ran only part of its pace or until guard now says `the game's clock ran only <n> of ...`; `stood still (is it paused?)` means it ran 0 ms.
- `hover`: a tooltip still pending when the game's own `_input` handles an Escape now shows after its delay.
- `stop_project`: a second stop on a stopped game's folder names a pid it could not open only when no other program holds it.

## 0.44.0 - 2026-11-17

### Added

- A scratch step's `GetStepUntil` or `GetStepShotUntil` answer can ask for an edge, met only on a rise.

### Changed

- A scratch step with an until also refuses `output` and `uiChanged` shot conditions.
- `call_method` and `options.call` no longer fail when the called method's own `propagate_call` or C# `Callv` is refused for another method.
- A headless node path missing a `%Name` names the unique name, and `get_scene_file_tree`'s missing `root` names the nearest node and its children.

### Fixed

- A scratch step with an until whose shot failed because no frame was drawn now says so instead of calling the condition unheld.
- A disarm or failed arm whose release of `override.cfg` or `armed.json` fails now leaves it owed, retried by `stop_project` and at the server's exit.
- A native tooltip that hugs the window border over a still driven pointer stays shown instead of blinking every tooltip delay.
- A scratch scene whose game quits with code 0 just as its exit hold's wait expires no longer fails as an unreadable hold.

### For agents

- `run_scratches`: `GetStepUntil` and `GetStepShotUntil` answers take `edge: true`, met only on a rise; a non-boolean `edge` is red (`GetStepUntil(<i>) returned edge "yes", not true or false`).
- `run_scratches`: on a step with an until, an `output` or `uiChanged` shot condition is refused as the shot's failure, as `signal`, `gameMs` and `frames` are.
- `run_scratches`: an until step whose game drew no frame warns `the screenshot at step <index> '<name>' failed: no frame was drawn while its until waited (is the window minimized, or the game in low-processor mode?)`.
- `run_scratches`: a scene whose game quits as its exit hold ends reads as a clean close, no longer as an unreadable hold.
- `call_method` and `options.call`: a refused `propagate_call` or C# `Callv` of another method inside the called one no longer fails the call; only a refusal of the called method does.
- Scene tools: a missing `%Name` segment is refused as `<scene> has no node %Rows: the scene has no node with the unique name '%Rows'.`
- `get_scene_file_tree`: a `root` the scene lacks names the nearest node and its children, then `; get_scene_file_tree without root lists its nodes.`
- `disarm_project`: a failed removal of `armed.json` or `override.cfg` fails the call and leaves the folder owed; `stop_project {projectPath}` retries it (`armedRemoved: true`), as does the server's exit.
- `hover`: a tooltip shown over the pointer against the window border stays shown; a Control appearing under it is hovered once the tooltip goes.

## 0.43.1 - 2026-11-16

### Changed

- A method that `wait_for`, `capture_frames` or `watch` calls no longer fails the tool when it logs an error; the error comes back in `errors`.

### For agents

- `options.call` and `then.call` (`wait_for`, `capture_frames` and its `start`, `watch`): a logged error adds `call.raised` and lands in `errors`; only a refused call fails. `options.maxWallMs` states its 1 to 120000 bound.

## 0.43.0 - 2026-11-16

### Added

- `hover` reports a tooltip the game draws itself, with its text, place and the game's own fields, once the game marks the node that knows it.

### For agents

- `hover`: a node in the `mcp_tooltip` group reports a game-drawn tooltip through its state method: null or `{}` none, `{pending: true}` due, `{text, x?, y?, width?, height?}` showing; `tooltip` then adds `owner` and `state`.

## 0.42.2 - 2026-11-14

### Fixed

- A native tooltip dismissed with Escape or a click no longer comes back while the driven pointer stays still.

### For agents

- Hover re-pick: after a `ui_cancel` press, a mouse-button press or a gesture, a tooltip stays hidden until the pointer moves more than 5 px or leaves its Control, as for a still hand; `repickHover: false` is no longer needed for an Escape-over-tooltip check.

## 0.42.1 - 2026-11-13

### Added

- `run_scratches` warns when an until step's pace is longer than its hang guard, naming the step, both numbers and the `guard` it needs.
- A scratch scene's run log says why each failed step failed, right after that step's status line.

### Fixed

- A `run_scratches` scene whose game runs slowed no longer fails its exit hold while the game's own clock still advances.

### For agents

- `run_scratches`: an until step whose pace, in wall time at the time scale, is longer than its hang guard adds a scene warning naming the `guard` to set; a pace never lengthened an until, the guard ends it.
- `run_scratches`: a scene's run log (its `log`) carries `[godot-mcp] step <index> <name> failed: <reason>` right after a failed step's status line, the reason being the step's `failedAt.error`, so a copy of the log alone says why a step stopped.
- `run_scratches`: a game slowed on an otherwise idle machine (a suspended or starved Godot) no longer fails its exit hold with `the pace end marker reached stdout and stderr not both within N s` while its game clock still advances, and a derived scene ceiling no longer cuts the exit hold; a `Monitor` limit summed from the paces can now be outrun by such a game, so give it room.
- `run_scratches`: an exit hold that stands still for a whole window now fails with `the exit hold ran <s> of <g> game s, then no more for <W> s of load-adjusted time: the game's clock stood still (is it paused?)`; the other new exit failures are `the bridge ran no exit hold, so its pace end marker never came` and `the exit hold's progress could not be read: <message>`.

## 0.42.0 - 2026-11-12

### Added

- `godot-mcp --run-scratches` takes `--user-data real|scratch|seed=<folder>`, as `run_scratches` takes `userData`.

### For agents

- A terminal or gate run of scratches picks its `user://` with `--user-data` (`real`, `scratch` or `seed=<folder>`), so a scratch whose files under `user://` must outlive its game runs with `--user-data real` instead of editing `godot-mcp.json`'s `scratch.userData` and reverting it.

## 0.41.1 - 2026-11-12

### Fixed

- A second `stop_project` on a folder also waits for processes a quit game left and a game it could not open, listing any still running.
- A scene tool's node path that names no node now names the deepest node that exists and its children.

### For agents

- `stop_project` called again on a folder waits once more for the processes the first stop's warning named as left running (never killing them) and for a killed game the run could not open; any still running are listed by pid in `gameStillRunning`, so reading pids from the first warning and waiting by hand is no longer needed.
- Headless scene tools (`get_node_properties`, `set_node_properties`, `add_node`, `move_node`, `delete_nodes`, the signal tools, …): a node path the scene does not hold is refused as `<scene> has no node <path>: <deepest node> has no child '<name>' (children: …).`, so the right path is one call away instead of a read of the scene file.

## 0.41.0 - 2026-11-12

### Added

- `run_scratches` `options.capture.steps` takes a per-scene map, `{"<Scene>": steps}`, so each scene shoots its own steps.
- `run_scratches` capture shoots a step with an until at its `GetStepShotUntil` condition, so a page open mid-step can be shot before the step closes it.

### Fixed

- Load-adjusted timeouts no longer run at wall speed when the server itself is starved on a busy machine.
- `stop_project` and `detach_project` succeed with a warning when `override.cfg` cannot be removed, and the server removes its entry later.
- `stop_project` waits for a quit game's console wrapper on load-adjusted time, so a busy machine no longer turns its exit code into -1.
- `stop_project` waits for the processes a quit game left running, and names in its warning any still holding the project folder.
- `stop_project` warns when it killed a game whose process it could not open, which may still hold the project folder.

### For agents

- `run_scratches`: `options.capture.steps` also takes `{"<Scene>": steps}`, so each scene shoots its own steps; a scene the map leaves out has every played step shot, and a key that is no scene of the run is refused before launch. Step indices every scene shares are no longer needed as a workaround.
- `run_scratches`: a captured step with a `GetStepUntil` condition is shot at the root's `GetStepShotUntil(i)` condition when it gives one, on the first drawn frame where it holds before the until is met, in the same `<index>-<step>.png`.

  A condition that never holds leaves the step unshot with the warning "its shot condition did not hold before its until was met"; a `signal`, `gameMs` or `frames` shot condition on such a step is refused as the shot's failure. The rule that an until step never reads `GetStepShotUntil` no longer holds.
- `stop_project` / `detach_project`: when `override.cfg` cannot be removed after the game was stopped, the call succeeds with `warning` "override.cfg in <dir> could not be removed (...); this server's owner entry stays on it until stop_project {projectPath} on the folder or the server's exit." instead of failing with "A file operation failed"; `detach_project`'s result can now carry `warning`.
- `stop_project {projectPath}` on such a folder removes this server's entry (`overrideRemoved: true`), or, when a live peer co-owns the file, takes the entry off with a `warning`; `list_sessions {projectPath}` reports `holders.stopProjectWouldRemove: true` for it.
- `stop_project` / `restart_project`: after a clean quit, `exitCode` is the console wrapper's own on a busy machine instead of -1; a new `warning` names processes the game left running that outlast the kill wait ("The game left <name> (pid N) running, and it was still running after ..."), and another says when the stop killed a game whose process it could not open. The server no longer kills a quit game's leftover processes itself.

## 0.40.3 - 2026-11-11

### Fixed

- A warm headless host that connects the moment it starts is accepted, instead of failing the scene tool with "ended before its warm headless host connected".
- A launch or restart that fails once Godot is running, such as when its output cannot be read, ends that Godot instead of leaving it running.
- An `attach_project` whose wait ends while another session holds the folder list writes no attach or join file, and its timeout says so.
- A process start or restart in flight when the server shuts down starts no program, and says the server is shutting down.
- A `stop_project` during a process's ready wait now ends the start with a "stopped by stop_project" refusal, without an error from the stop.
- A second `restart_project` or a same-name `run_process` is refused until a process restart has returned.
- A process `restart_project` reports the old program's stop warning in its `warning`.
- A process session's `process-<session>.log` is released once the session has ended, so it can be deleted or moved.
- A `run_scratches` exit hold is measured in game time from the last step's cut, so a slow server no longer stretches the window that judges late errors.

### For agents

- Headless scene tools (`get_scene_tree`, `batch_scene_operations` and the rest): a warm host that connects the moment it starts is accepted; the "ended (Godot exited N) before its warm headless host connected" failure no longer needs a retry.
- `attach_project`: a wait that ends while another session holds the folder list writes no attach or join file and says so: "...another session held the folder list (override-folders.txt) for the whole wait, so the join file was never written and the game is still dormant." for a join, "...so neither the attach file nor override.cfg was written." for an attach.
- `run_process` / `restart_project`: a ready wait cut short by `stop_project` fails with "The process '<name>' was stopped by stop_project before a line matched '<pattern>'." instead of the "exited (code n)" text, and the stop returns normally.
- `run_process` / `restart_project`: a start whose program would begin after the server's shutdown has begun, even one already in flight, starts nothing and fails with "The godot-mcp server is shutting down; no game can start now."
- `restart_project` on a process session: a second `restart_project`, or a same-name `run_process`, is refused with "session '<name>' is still starting or restarting" until the first restart has returned, and the result gains `warning`, the old program's stop warning as `stop_project` words it.
- `run_process`: `.godot/godot-mcp/process-<session>.log` is released once the session has ended, so it can be deleted or moved without stopping the server.
- `run_scratches`: the exit hold (`exitHold`, or the last step's pace) is measured in game time from the last step's cut, so an error raised past the hold is no longer judged because the server was slow; a hold whose end marker never comes (a game paused through it) gives `exit.error` "the pace end marker reached stdout and stderr not both within N s".

## 0.40.2 - 2026-11-11

### Fixed

- A dormant game's leave or re-dormant no longer fails while a server is listing dormant games or reading an attach or join file.
- A real-time clip of seven frames with a pause in it reports its full length, instead of 0.231 s.
- A launch or restart whose game connects the moment it starts is accepted, instead of failing at the handshake timeout.
- A `restart_project` of a process session cancelled before it stops the old program leaves that program running.
- `attach_project`'s `waitSeconds` bounds a join of a dormant game even while a build or import holds the folder.

### For agents

- `record_mark`'s real-time recording: a short clip with a pause in it now reports its true length through `ffprobe`, instead of 7 frame times (0.231 s) when it held exactly seven frames.
- `run_project` / `restart_project`: a game whose bridge connects the moment Godot starts is accepted, instead of the launch failing at the handshake timeout.
- `attach_project` joining a dormant game: `waitSeconds` now bounds the whole call even while a build or import holds the folder. A join that times out that way says the join file was never written and the game is still dormant; call again once the prep is done.
- `restart_project` of a `run_process` session: a cancel that lands before the old program is stopped leaves it running; one during the new program's ready wait ends the new program before the call returns.
- Dormant games: a game's leave or re-dormant no longer fails silently while a server lists dormant games or reads an attach or join file.

## 0.40.1 - 2026-11-11

### Fixed

- An install replaces its `current` pointer even while a reader holds the file open, instead of retrying 20 times and failing.
- A `run_scratches` shot step whose clock passes its pace while its frame is captured still ends its window at the pace.

### For agents

- `run.ps1 install` (and the release's `install.ps1`) replaces its `current` pointer even while a reader holds the file open, instead of retrying 20 times and failing with "Access to the path is denied".
- `run_scratches`: a shot step whose game clock passes its pace while its frame is being captured still ends its window at the pace, instead of falling back to the runner's marker (and its stderr warning).

## 0.40.0 - 2026-11-11

### Added

- `list_sessions` with `projectPath` reports who holds that folder's `override.cfg` and `armed.json`, and whether `stop_project` would remove them.
- `stop_project` results carry `folder`: whether the folder is clean afterwards, and the running owners of any file left.
- `run_scratches` takes a ceiling per batch (an `options.ceilings` array, or `--ceiling <scene>#<batch>=<seconds>`), and the profile's `scratch.ceilings` one per headless or windowed run.
- Every `run_scratches` scene entry reports `peakPrivateMb`, its game's peak private memory, and a failed entry's warnings name the machine's free memory at launch.
- A `run_scratches` step that stops the walk lists the errors raised after its window ended as `errorsAfterCut`.

### Changed

- `run_scratches` and `--run-scratches` play up to 100 batches of a scene in one call.
- A scratch `userData` game's throwaway `user://` lives under the system temp folder, outside the project, and the server deletes ones a killed server left behind.
- A project keeps only its 20 newest `run_scratches` shot folders, as it already does its run logs.
- `crop_screenshot` reads any PNG on a local drive, tracked or outside the checkout, and crops a tracked or outside one into the checkout's `.tmp`.
- What a scratch scene's `GetStatus` prints or raises belongs to the next step, or the exit, so a `push_error` there fails that one.
- A paced scratch step's pace starts in its `PlayStep`'s own frame, and a coroutine `PlayStep` is no longer awaited before it.

### Fixed

- A real-time clip whose encoder stalled over its stop reports its full length: nvenc now encodes without B-frames, which cut a gap at the clip's end.
- A `run_scratches` step fails on an error another thread or a timer logs while its `GetStepUntil` is read before the walk, instead of staying green.
- `crop_screenshot` never follows a link to a network path or reads a network drive, which could hand the user's network credentials to that host.
- A line or error a game prints just after a `run_scratches` step's pace belongs to the next step whatever the server's load.

### For agents

- `list_sessions` with `projectPath` reports who holds that folder's `override.cfg` and `armed.json`, and whether `stop_project` would remove them.
- `stop_project` results carry `folder`: whether the folder is clean afterwards, and the running owners of any file left.
- `run_scratches` takes a ceiling per batch (`options.ceilings`, or `--ceiling <scene>#<batch>=<seconds>` on the CLI), and a profile's `scratch.ceilings` takes one per headless or windowed run.
- `run_scratches` and `--run-scratches` play up to 100 batches of a scene in one call, not 20.
- `run_scratches` scene entries carry `peakPrivateMb`, and a failed entry's warnings name the machine's free memory at launch.
- `run_scratches` with `userData: "scratch"` puts the game's `user://` under the system temp folder, no longer inside the project's `.godot/godot-mcp/`.
- `run_scratches` keeps only a project's 20 newest shot folders, so an older run's shots are gone.
- `run_scratches` cuts a step's lines and errors at its pace's end in game time, whatever the server's load: what `GetStatus`, the shot or the next `GetStepUntil` read prints or raises belongs to the next step, or the exit, so a `push_error` in `GetStatus` fails the next step. A game-time margin a scene kept so a late line stayed in its own step is no longer needed.
- `run_scratches`: a timer that fires in the frame the clock crosses a step's pace belongs to the next step; a paced step's pace starts in its `PlayStep`'s own frame, and a coroutine `PlayStep` is not awaited before it.
- `run_scratches`: a step that stops the walk lists the errors raised after its window ended as `errorsAfterCut`, shown only; its `error` stays its own.
- `run_scratches`: an error another thread or a timer logs while a step's `GetStepUntil` is read before the walk fails that step.
- `crop_screenshot` reads any PNG on a local drive, tracked or outside the checkout, and crops a tracked or outside one into the checkout's `.tmp`; it refuses a network path, a mapped network drive and a link that leads to one, and runs only on Windows.
- `record_mark`: a real-time clip whose encoder stalled over its stop reports its full length.

## 0.39.0 - 2026-11-10

### Added

- A `scratch.pace` scene or step entry takes `guard` (above 15, at most 120 s), lengthening its until steps' hang guard for an event measured to land later.
- A paced scratch step can be shot at its own moment: when the root's `GetStepShotUntil(i)` gives a condition, `options.capture` shoots the first frame it holds.
- Every screenshot and captured frame reports the `window` and `viewport` sizes it was taken in, and warns when a letterboxed window made it smaller.
- A project's `scratch.warnings: "red"` makes `run_scratches` fail a boot, step or exit on a warning the game logs, as on an error.
- A `prepWrapper` takes `{cwd}`, the step's own folder, so a process prep's wrapper can name its script relative to the project.

### Changed

- A background scratch run's progress line names the step index `--capture-step` and `--steps` take, then its position: `step 20 open (21 of 72)`.

### Fixed

- A headless scene edit keeps a TabContainer's saved `current_tab`, so the game still opens on that page instead of the first.
- A `run_scratches` scene that quits itself with exit code 0 after its last step is green instead of red.
- A prep step behind a `prepWrapper` gate no longer runs out its 300 s ceiling while the gate waits for a slot; a stop says what it waited on.
- The prep takes a Debug assembly Godot's own build just wrote as up to date instead of building it again.
- `validate` lists a `.cs` target's Compile items through the `prepWrapper`, whose new `{slot}` token is `light` for that listing.
- Two games stopped together, a stop, or the server's exit no longer hang when the games' exits are seen at once.
- A `run_scratches` scene whose C# game crashes at quit in .NET's finalizer after its last step is judged by its steps, with a warning.
- `attach_project` accepts a game that dials at once, even while a prep holds the folder, and ends at its `waitSeconds`.
- A `run_process` session stays live until every process it started is gone, and a stop warns of one still running after 5 s.

## 0.38.0 - 2026-11-10

### Changed

- A `run_scratches` step with a `GetStepUntil` condition waits for it instead of its pace, failing as hung after 15 s of load-adjusted time.

### Added

- `get_scene_file_tree` reads an imported `.glb`, `.gltf`, `.fbx`, `.blend` or `.dae` model as Godot imported it, importing it first when needed.
- A `frame_control` step's `options.input` takes a `repeat` entry that sends its inputs every N frames, holding or repeating input across the step.

### Fixed

- A launch or headless tool imports an asset that has no `.import` file yet, instead of leaving it for the editor.
- An insert, move, duplicate or delete among TabContainer pages keeps the rest of the `.tscn` text, and tab titles follow their pages.
- A headless save keeps Godot's pack form only for a node that needs it, named in the warning, instead of rewriting the whole scene.
- A Godot start that crashes at boot with 0xC06D007F, before any request reaches it, is started once more instead of failing the call.
- An import error behind a gate's line stamp now runs the import's second pass, as a bare `ERROR:` line does.
- A quiet run turns vsync off, so a sleeping screen no longer slows its game to a third of real time.
- A `wait_for` expression on a member its node's script lacks, such as an unreadable C# property, fails at once instead of running out its timeout.

## 0.37.0 - 2026-11-05

### Added

- `--run-scratches` takes `--ceiling`, `--memory-ceiling` and `--batch <scene>=<tokens>`, giving a terminal run the per-scene ceilings and fresh-game step batches `run_scratches` has.

## 0.36.1 - 2026-11-05

### Changed

- An `action` event with `pressed` left out is a tap in `simulate_input` and `frame_control` step, as a key is, instead of a held press.
- An action release with no `strength` given carries strength 0, so `capture_input` records releases as `strength: 0`.

### Fixed

- `validate`'s Compile-items listing runs dotnet directly, not through the `prepWrapper`, so a gate queued for a slot no longer times it out.

## 0.36.0 - 2026-11-05

### Added

- `run_scratches` takes `options.memoryCeilings` and the profile takes `scratch.memoryCeilings`, killing a scene whose game's private memory passes its megabytes.
- An `options.steps` map value can list batches, `{"Fight": [[0, "2-4"], ["6-9"]]}`, each played in a fresh game as its own result entry.
- A `scratch.pace` step entry takes `"optional": true`, so a key matching no step of a run's plan no longer warns.
- `run_scratches` takes `options.listSteps`, which boots each scene and returns its whole step list without playing a step.
- `godot-mcp --run-scratches` takes `--windowed`, `--audible`, `--steps` and `--capture`, so a capture run works from a terminal, hook or gate job.

### Changed

- A `run_scratches` step's until now waits its pace in load-adjusted time, so a loaded machine drawing fewer frames no longer turns a frame-counting until red.

### Fixed

- `validate` on a `.cs` target lists the godot-xaml `.xscn` and `.xres` files that attach it in `scenes`, as it lists `.tscn` files.

## 0.35.0 - 2026-11-04

### Added

- `run_scratches` takes `options.audible` on a windowed run, so a scene's game keeps the project's audio driver and records audio unaliased.

### Changed

- A `run_scratches` result read with `only: "red"` drops a green scene's `stepList`, `selected` and `setup`.
- A scratch scene's log holds each step's status as a `[godot-mcp] step` line, so a green step's reading needs no rerun.

## 0.34.1 - 2026-11-04

### Changed

- A `run_scratches` call given `options.steps` lists only the selected steps in a scene's `stepList`.
- A green step's `options.details: "compact"` line carries the step's status before its `[scratch]` notes.

## 0.34.0 - 2026-11-04

### Changed

- `run_scratches` takes a lone step token, such as `options.steps: "2-5"`, as a one-item list.
- A stopped game first gets the close request a user's window close sends, so it can run its own exit work; one that ignores it quits within a second.

### Fixed

- Prep builds a C# assembly another tool copied over, whatever its write time, instead of calling it up to date and launching old code.

## 0.33.2 - 2026-11-04

### Fixed

- A scratch step that logs an error inside `PlayStep` still runs its until, and `keepGoing` plays on; a step whose until never ran says `untilRan: false`.

## 0.33.1 - 2026-11-04

### Fixed

- A scratch `userData` run's folder and seed follow the project's feature-tagged user data name, such as `custom_user_dir_name.editor`, as the game resolves it.

## 0.33.0 - 2026-11-03

### Added

- `run_scratches` takes `userData`, and `godot-mcp.json`'s `scratch.userData`, giving each scene's game a throwaway `user://`; the top-level `userData` applies too.

## 0.32.1 - 2026-11-03

### Added

- A prep's `prep` result lists the `.uid` and `.import` files its Godot import wrote or deleted, as `filesWritten` and `filesRemoved`, on `validate` too.

## 0.32.0 - 2026-11-03

### Added

- `scratch_status` takes `waitSeconds`, holding the call until a background scratch run finishes or that many seconds pass.
- `run_project` and `godot-mcp.json` take `userData: "scratch"` (or a seed folder), giving a driven game a throwaway `user://` instead of real saves.

### Changed

- Headless scene edits are refused on a project while an editor session from `run_editor` is open on it; reads still work.

### Fixed

- A quiet run stays unfocused and off-screen, and the pad shut-out holds, even when the project sets per-platform variants of those settings.
- `validate` leaves out the errors a failed C# build causes in Godot, as the other headless tools do, and counts them.

## 0.31.0 - 2026-11-03

### Added

- `godot-mcp --run-scratches` takes repeatable `--user-arg` and `--engine-arg`, the terminal form of `run_scratches`' `options.userArgs` and `options.engineArgs`.
- `call_game_tool`'s `PlayStep` on a C# scratch root takes a step's name as well as its index, as `call_method` does.
- `stamp_uids` takes `.xscn` and `.xres` too, writing the `.uid` file beside one that has none.

## 0.30.0 - 2026-11-03

### Added

- `run_project` takes `options.projectSettings`, and godot-mcp.json a `projectSettings` key, to set `project.godot` settings for one run.
- `godot-mcp --run-scratches <project>` runs a project's scratch scenes from a terminal with the same verdict, exiting 0, 1, 2 or 130.
- `editor {action: play}` on a C# project with a `prepWrapper` builds through it first, and `play` and `build` replies carry `buildGate`.
- `drag` takes `release: false` to stop with the button held; `click` and `drag` refuse while their button is held.
- `watch` signal tracks take `stack: true`, adding each emission's call stack (GDScript then C# frames) to its event.
- `stamp_uids`, a headless tool, gives hand-written `.tscn` and `.tres` files without a header uid the uid the editor would give them.
- `run_project` takes `options.audible`, and godot-mcp.json an `audible` key, so a quiet off-screen run keeps its sound.
- `run_project` takes `options.env`, and godot-mcp.json an `env` key, to give the game environment variables; bridge variables are refused.
- `compare_screenshot` takes `options.colors` and returns `colorCounts`: how many changed pixels match each colour, in the capture or the baseline.
- `watch` gains the `frame_work_ms` monitor: a frame's own work time, without the frame cap's wait, vsync or the draw.

### Changed

- `crop_screenshot` reads a PNG in the project's `.godot/godot-mcp/` or the checkout's `.tmp`, not only the screenshots folder; tracked files stay refused.

### Fixed

- `prep.buildGate`, `importGate` and `gate` report a routed gate run's verdict or kill line, not the `gate: restored …` line printed after it.
- `run_scratches` finds a scratch folder's `.xscn` and `.scn` scenes beside its `.tscn` ones, and refuses two scene files sharing one name.

## 0.29.0 - 2026-11-02

### Added

- The headless scene tools take `.xscn` wherever they take `.tscn`, and `validate` and `load_sprite` take `.xres`, in a project with the godot-xaml addon.

### Changed

- `save_scene`, the scene edit tools and `batch_scene_operations` refuse to save a scene whose linked file or own script failed to load, leaving it untouched.
- `editor {action: open}` takes any project file a loader reads as a scene, `.xscn` included.

### Fixed

- The C# prep rebuilds a project kept in a gitignored folder after its sources change, instead of reporting it up to date.
- `click {text}`, `wait_for {text}` and `get_ui_elements` reach a dialog's own buttons, such as "Reload from disk" in the editor's disk-changed dialog.
- The prep imports when a built `[GlobalClass]` resource loader or saver is missing from the class cache, so a custom format loads after a fresh build.

## 0.28.0 - 2026-11-02

### Added

- `editor {action: build}` builds an open editor's C# project, quoting compiler errors when it fails, and waits for the editor to load the new assembly.

## 0.27.0 - 2026-11-02

### Added

- `editor` opens, saves, closes, plays and stops scenes and selects files in an editor session; `get_editor_state` reads its open, unsaved and playing scenes.

## 0.26.1 - 2026-11-02

### Added

- Run through claude-config's MCP front, the server reports itself busy while a session is live, so a new install reaches open sessions without `/mcp` and never mid-drive.

### Changed

- `run_editor` warns, naming the files, when the editor's first open of a project changed files in it.

## 0.26.0 - 2026-11-01

### Added

- `run_editor` opens the Godot editor on a project with the bridge inside, so the input and read tools drive the editor's own windows.
- `stop_project` takes `discard` to close an editor that has unsaved scenes; without it the stop is refused, naming them.

## 0.25.2 - 2026-11-01

### Added

- Property tools accept a Transform2D, Transform3D, Basis, Quaternion, AABB or Plane as its `.tscn` text, `"Transform3D(1, 0, 0, …)"`, and reads return that text.

### Fixed

- `run_scratches` reports a step's status when the scene's `GetStatus` returns one line, instead of an empty status.

## 0.25.1 - 2026-11-01

### Fixed

- `run_project`, `preview_scene` and `run_scratches` run a scene of a custom loader's extension, such as `.xscn`, instead of the main scene.
- `click` no longer warns that a button is disabled when the game's own `pressed` or `toggled` handler disabled it after the press.

## 0.25.0 - 2026-11-01

### Added

- `crop_screenshot` cuts a rectangle out of a screenshot already captured and enlarges it up to 8 times, with no game running.
- `set_node_properties`, `add_node`, `get_node_properties` and `set_property` take a `:` path to a sub-resource's property or a value's component, like `material_override:albedo_color`.
- A prep run through a `prepWrapper` reports the gate's verdict line as `buildGate`, `importGate` or `gate`, and headless tools report a prep that built.
- `scratch.setup` takes `{always, steps}` per scene, so a step's own setup plays only on partial runs that select that step.
- `run_scratches` `options.capture` screenshots chosen steps of a windowed run at their met until or pace end, listing each file in the step's `details`.

### Changed

- An output path starting `.tmp/` is taken from the project's git checkout, not the project folder, so a project in a subfolder can use it.
- `wait_for` text conditions also match a visible `Label3D`, its value carrying the label's projected `point`.
- `preview_scene` reports the `window` and `viewport` sizes beside the capture, with a `warning` when stretch settings make the capture another size.

### Fixed

- A set no longer fails on float rounding: `set_node_properties`, `add_node`, `set_property` and `cs_set` take `rotation_degrees` and other 32-bit values.
- Repeated `run_scratches` runs of one scene keep each game log, named per run and given as the scene's `log`.
- A `run_scratches` scene's `options.watch` now runs through the game's quit, so a sound played in its exit work is listed.

## 0.24.0 - 2026-10-30

### Added

- An unmet `wait_for` output wait names in `before` the newest matching line printed before it began.
- `capture_frames` `options.start` takes a signal, counting its points from the frame the emission is seen, and reports the emission's `args`.
- `capture_frames` takes `options.tracks`, reading property and expression values in the very frame each point's image shows.
- `run_scratches` takes `options.watch`, armed on each scene before its first step, returning the timeline as the scene's `watch`.
- `run_scratches` takes `options.windowed`, playing scenes in a hidden off-screen window so screenshots, `capture_frames` and `watch` work on them.
- `wait_for` takes `options.then.record`, placing a Movie Maker `record_mark` start or stop in the very frame the wait is met.
- `take_screenshot`, `wait_for` and `capture_frames` take a destination `path` in a `.tmp` folder, keeping their result with a warning if the copy fails.
- `take_screenshot` takes `scale` (1 to 4), growing the window for one capture so it has that many times the pixels.
- `wait_for` takes `options.crop` with `options.screenshot`, keeping that part of the met frame at full size up to 480 px wide.

### Changed

- `dropIdle` clips keep each tool call's frames and audio, `wait_for` holds and calls the game quits during included, and drop only frames between calls.
- Installing a new version stops no running server; each keeps its version until `/mcp`, and the install names sessions still on an older one.
- A real-time recording start refused because the game exited names the game's exit code and its last stderr lines.
- Calling `stop_project` again on a folder waits once more for a killed game still running, listing any that outlive it in `gameStillRunning`.

### Fixed

- At the server's exit a real-time clip is moved, never copied across volumes; one bound for another volume stays in `recordings/` with a warning.
- The server's exit prints each real-time recording's warnings to stderr instead of dropping them.
- Two `record_mark` clips of one recording can no longer reach the same file through a junction or link and overwrite each other.
- A `save_screenshot` or `record_mark` destination of 260 characters or more is written, not refused as a path Windows cannot give.
- A `save_screenshot` or `record_mark` clip write that fails no longer leaves behind the empty folders it made for its path.
- A headless `run_project` or `run_scratches` game lays out at the project's window size, not 64x64, without `--resolution`.
- A one-scene `run_scratches` call no longer plays its red scene a second time alone.
- A `run_scratches` scene whose boot prints a line matching `scratch.patterns` is red at the boot.
- A `scratch.pace.steps` key matching no step is a scene warning, not a refusal of the whole scene.
- A `{text}` target covered by a Control its own scene instance made in code is pressed through it, not refused as covered.
- A `wait_for` output wait on a game that has exited ends at once with `exited: true`, instead of running out its stretched timeout.
- A stop no longer reports a game killed, or a scratch scene red, when the game had already exited by itself as its grace ran out.
- `save_screenshot` and `record_mark` refusals name the project or checkout folder itself, not a link, when that folder's name ends in a space or a dot.

## 0.23.0 - 2026-10-27

### Added

- `run_scratches` `steps` takes a map from scene name to that scene's steps, and each scene reports `stepList` with hidden steps marked.
- `wait_for`, `frame_control`, `batch_drive` and the text targets of `click`, `hover`, `drag` and `type_text` take `match: "prefix"` or `"contains"`, also on a string `equals`.
- `wait_for`, `frame_control`, `batch_drive` and `capture_frames` take `equals: null`, met by a property or state key that is present and null.
- `run_scratches` takes `expect` and `expectFor` in the profile's `scratch` section: lines a scene must print, else it is red with `exit.missing`.
- `wait_for` takes `options.maxWallMs`, a wall-time cap: the wait ends unmet with `wallCapped: true` however slowly the load-adjusted timeout runs.
- A scene's `scratch.pace` takes `exitHold`, the wait after its last step, so an `until` step keeps a long limit while the scene quits soon after.
- `run_scratches` takes `options.details: "compact"`, listing each green step as one line with its pace or until figures and its `[scratch]` notes.
- `save_screenshot` writes into the checkout holding the project, or from a linked worktree into the main checkout's `.tmp`, refusing links that lead outside.
- `record_mark start` takes `options.path` and `options.overwrite`, delivering the finished clip there under `save_screenshot`'s rules, or warning and keeping it in `recordings/`.

### Changed

- A `run_scratches` result or `scratch_status` past 20000 characters leaves scenes' steps out, green scenes first, and names a file holding the whole result.
- `run_csharp`, `cs_get`, `cs_call` and C# `inspect_state` write a lazy sequence's items, up to 1000, instead of its type name.
- `run_project` and `restart_project` fail at once when Godot says it cannot create an ANGLE OpenGL window, instead of waiting out the bridge timeout.

### Fixed

- A launch, restart, attach or arm no longer spends seconds reading a long list of override folders; each one drops listed folders that no longer exist.
- A real-time `record_mark` start on a busy machine no longer fails because the capture helper ran out its own first deadline.
- A real-time start whose helper ended after sending frames no longer says it ended before its first frame.
- `run_scratches` refuses `--display-driver` and `--audio-driver` in `engineArgs`, which would give a headless scene a window or sound.
- `run_scratches` refuses a `--resolution` Godot cannot read before any scene runs, instead of failing every scene at launch.
- A real-time recording whose game window was minimized partway warns at stop, naming each span the clip holds a frozen frame.
- The skill's wait on a background `run_scratches` log wraps its `tail -F` in `timeout`, so a finished wait leaves no `tail` running.

## 0.22.0 - 2026-10-25

### Added

- `PlayStep` called through `call_method` or an `options.call` takes a scratch step's name, as `run_scratches` reports it, in place of its index.
- `stop_project` with a `projectPath` and no session clears a dead server's leftover `override.cfg` and `armed.json`, reporting what it removed and why any file stayed.
- `run_scratches` takes `engineArgs` in its options and the profile's `scratch` section, placed on each scene's command line before `--`.
- `run_scratches` takes `ceilings` in its options and the profile's `scratch` section, giving a scene its own kill ceiling in place of the one its paces derive.
- `run_project`, `restart_project` and `get_debug_output` return `log`, a file holding the run's whole output past the 500-line buffers.
- The profile's `scratch.setup` declares a scene's setup steps, which a partial `run_scratches` run always plays and reports as `setup`.
- A process profile takes `prep`, a build command `run_process` and `restart_project` run through the project's `prepWrapper` before starting the process.
- `scratch_status` and `run_scratches` take `only: "red"` to list only each scene's red steps, keeping every scene's verdict line.
- `run_scratches` takes `detailChars` in its options, keeping up to 20000 characters of a step's status and each of its lines.

### Changed

- `move_node` rewrites NodePaths into and out of the moved nodes so they still name the same node, listing them in `rewrittenPaths`.

### Fixed

- A windowed, pads-shut or armed drive is no longer refused beside a background `run_scratches` run, whose scenes always run quiet with live pads.
- `move_node` keeps the moved nodes' own scene-file lines instead of rewriting them in Godot's own form.
- A released `call_method`, `run_script`, `wait_for` or watch whose server stalled now returns the game's answer to its cancel, not a hang report.
- `cs_set` reads an enum name sent wrapped in JSON quotes as the name, and `cs_set` and `set_property` say a string value is given as itself.

## 0.21.2 - 2026-10-25

### Fixed

- `run_scratches` waits the last step's pace in wall time before quitting a faster-scaled game, so its exit leak check matches a 1x run's.
- `validate` reads `.cs` diagnostics through a `prepWrapper` that rewrites or prefixes the command's output, or is a PowerShell script.
- `stop_project` and scratch runs give a game that closed its bridge after the quit 10 s to finish its teardown before killing it.

## 0.21.1 - 2026-10-24

### Changed

- `save_screenshot` is in the `drive` class beside `save_screenshot_baseline`, so agents that drive the game get it without the scene-editing tools.

## 0.21.0 - 2026-10-21

### Added

- `run_scratches` takes `options.timeScale` to run the scenes' games faster or slower, dividing the kill bound; a scene's pace entry can opt out.

### Fixed

- `stop_project` waits for a killed game on load-adjusted time and warns when it still runs, instead of returning while it holds the project folder.
- A stop's `warning` keeps its kill or unkillable text when a debugger was attached, instead of showing only the debugger's.
- `get_ui_elements` reports a Control's rect in root-viewport coordinates inside SubViewports, windows and canvas layers, centred where a click on it lands.
- A `wait_for` with `screenshot` no longer keeps its state alive in the game after it ends.
- A real-time recording no longer fails to start, or kills its capture helper at a stop, when the helper is reading its deadline file at that moment.
- `run_scratches` no longer marks a step red with a marker timeout when a busy machine delays reading the step's end lines.
- A background `run_scratches` run's status file no longer misses an update while another process is reading it.
- Servers starting together on a busy machine no longer write a project's `override.cfg` without holding the shared folder list.

## 0.20.0 - 2026-10-20

### Added

- `run_project` takes `options.repickHover: false` to stop re-picking the hover every frame, so a drive sees whether the game's own re-pick moves it.

### Fixed

- A scene edit whose splice would give two nodes one `unique_id` now falls back to the full save with a warning.
- `get_game_state` stops at the 5000-value budget, ending a cut collection with one `"<size limit>"`, and a C# Godot collection counts once.
- Mouse moves, drags and hovers now carry a velocity, so a game reading `event.velocity` sees the pointer move.
- `capture_frames` encodes its PNGs on worker threads, so capturing no longer slows the game's clock; files carry the frame number.

## 0.19.0 - 2026-10-20

### Added

- `run_scratches` takes `options.background`: it returns a run id at once and plays on, writing a status file and a log ending in a completion line.
- `scratch_status` reads a background scratch run's progress and result, or stops it.
- `batch_drive` entries carry `errorsElsewhere`, the errors the batch's other sessions raised meanwhile, and `no_errors` takes `sessions: "all"` or a list.
- `wait_for` results carry `metAt` and `clockErrorMs` on the drive clock, re-pinging a loose clock first; an output wait reports when the server read its line.
- `watch` points, events and voices end with `at`, their time on the drive clock, with one `clockErrorMs`, so two games' watches line up.

### Changed

- A tool call that names no session never picks a session a background scratch run is playing.

## 0.18.0 - 2026-10-19

### Added

- `wait_for` and `batch_drive` waits take `output`: a regex matched against a run's printed lines, with `stream` and `after`, working while paused.
- `run_process` starts a process a project's profile declares, a game server or mock backend, and `stop_project` ends it and everything it started.
- `run_process` takes `options.ready`: it returns once the process prints a matching line, and refuses a start whose process exits first or misses its timeout.
- `restart_project` restarts a process session, stopping the program and starting its stored command again, waiting on its ready line.
- `batch_drive` takes parallel groups: up to 8 steps on different sessions at once, each sent before the next starts, a failure cancelling the rest.
- `batch_drive` results carry `startedAt`, and every step's `startMs` and `endMs`, on one clock across sessions.
- `wait_for {uiChanged: "now"}` takes its UI snapshot when the wait starts, so a parallel group's wait sees another session's input change it.
- `run_scratches` ends a step once the condition its scene's `GetStepUntil(i)` gives holds, within the step's pace of game time.
- `wait_for` signal waits take `options.call`, connecting before the call, so a signal the call emits at once is caught.

## 0.17.1 - 2026-10-17

### Fixed

- The installed godot-mcp skill carries its own `TOOLS.md`, matching the installed server, instead of pointing agents at a source checkout's path.

## 0.17.0 - 2026-10-13

### Added

- `click`, `mouse_button`, `drag`, `key` and `type_text` answer `fired`, the signals the gesture set off on its node or focus chain, with listener counts.
- `record_mark` records a windowed session without `options.record` in real time into an MP4 clip with the game's sound, which `stop`, `stop_project`, `restart_project` or `detach_project` returns.
- `frame_control` step takes `options.input`, raw events sent inside chosen stepped frames, and reports what stays held and what went unsent.
- `capture_frames` takes `options.start.call`, run after the start's first check, so an edge start sees the change its own call makes.
- `run_scratches` takes `options.steps`, indices, names or ranges, and plays only those steps, reporting them as `selected`.
- `watch` takes `tracks.audio`: `players` reports each sound's start, pause, resume and end, and `buses` reports when each bus carried sound.
- `batch_drive` takes a `fired` assertion, checking that the nearest earlier gesture step set off a node's signal, optionally with given arguments.
- `run_csharp` snippets take `Log(value)`, returned as `log` with the result and inside a thrown exception's error, beside the game's errors.
- `wait_for`, `frame_control` until and `batch_drive` waits take `{text, under?}`, met when exactly one visible Control shows that text, or none with `exists: false`.
- `wait_for`, `frame_control` until and `batch_drive` waits take `{node, stable}`, met once the node's rect, transform or named property has held still that many frames.
- `wait_for`, `frame_control` until and `batch_drive` take `{node, state, equals}`, met when a key of the node's `get_game_state` state equals the value.

### Changed

- `capture_frames` with `every` always takes a point at 0, which counts against the 1000-point cap.
- `run_scratches` lists every step by its status line and keeps a failing step's detail short and folded unless `options.details` is set.
- A refused node-typed export in `add_node` or `set_node_properties` now says why: not a path from the scene root, no such node, or the wrong class.
- `batch_scene_operations` describes each step's argument shape, and an unknown step argument's refusal ends with that tool's shape.
- Every recording result, movie or real-time, carries `mode`, and a real-time one carries `startedSeconds` and any `warning` or `error`.
- `save_screenshot` also accepts a path in the git checkout's `.tmp` folder above the project.

### Fixed

- An error raised in a world node's `input_event` handler now lands in the gesture's own reply, even when frames outrun physics ticks.
- Engine errors from a `wait_for` or `frame_control` until expression's unguarded call stay out of `errors`, counted in `mutedErrors` instead.
- A `wait_for` property condition whose path names a missing sub-property, such as `position:q`, now fails naming it instead of timing out.

## 0.16.0 - 2026-10-09

### Added

- `wait_for` takes `options.edge`, met only when its condition turns true after a false check, so a condition already true waits for its next rise.
- `run_scratches` paces single steps from the profile's `steps` map, by index or name, so one slow step no longer slows every step.
- `wait_for`'s `exists`, `property` and `expression` waits take `options.call`, run in the frame their checks start, so a step and its wait share one clock.
- `save_screenshot` writes a shot straight to a named PNG in the project, such as a tracked picture, in one call.
- `run_scratches` takes `options.keepGoing`, playing on past a step that pushed an error and listing every red step in `failures`.
- `capture_frames` takes `options.start`, a condition whose met frame starts the capture's clock, so shots count from an event rather than the call.
- `wait_for`'s `options.then` takes `pause`, holding the game on the met frame for later reads until `frame_control resume`.
- `frame_control` step takes `options.until`, a `wait_for` condition, and stops paused on the first frame that meets it; step results carry `frame`.
- `hover`, `click` and every `item` target reach a RichTextLabel's tooltip spans by tooltip text or index; a hover just off one warns naming the nearest.

### Fixed

- A quiet run started by a server under ssh or a service no longer fails before its game starts; the hidden desktop is named in the server's own window station.
- A headless scene edit no longer writes a `unique_id` into an edited node's header in a scene that has none; an edited node keeps its own id.
- An engine error raised by a method a `watch` expression calls no longer lands in the call's `errors`; the track reads null.
- A screenshot or capture tool on a headless game, such as a `run_scratches` session, now refuses with a reason instead of breaking the scratch replay.
- A game `run_project` started now quits with its exit work when its server exits or dies, instead of being killed or left running.

## 0.15.0 - 2026-10-06

### Added

- `watch` records signals of a node or a group as `tracks.signals`, returning every emission with its frame, game time and arguments.
- `watch` reads performance monitors as `tracks.monitors`: frame time, Godot's built-in monitors and the game's custom ones, summarised with percentiles and the frames that spiked.
- `wait_for` takes `options.then`, a method call and a time scale run once in the frame its condition is met.
- `options.call` in `capture_frames`, `wait_for` and `watch` takes a C# game tool by name with named arguments, as `{tool, args}`.
- A `run_csharp` snippet can `await ToSignal(source, signal)`, so it can wait a frame or a game signal mid-snippet.
- `run_scratches` takes `options.session`, the prefix of its scenes' session names, so parallel runs from several worktrees are told apart.

### Changed

- A `batch_drive` wait refused at its timeout names the wall time that passed beside its load-adjusted budget.
- `monitor_property` is removed: `watch {action: "run"}` with a property track samples one value or several, beside every other tool.
- `take_screenshot`, `save_screenshot_baseline` and `compare_screenshot` say to pause an animating game with `frame_control` for a before/after pair.
- A click on a tab scrolled out of a tab bar is refused naming the `scroll` call, or arrow clicks, that bring the tab into view.

### Fixed

- The launch prep reimports an asset whose source changed since its import, or whose import settings changed since the server last saw them.
- `stop_project` waits its quit grace in load-adjusted time, and a kill after it says whether the scene tree was freed and what the process was doing.

## 0.14.0 - 2026-10-04

### Added

- `watch` records property and expression tracks frame by frame while other tools drive the game, returning each track's change points, range and paused frames.
- Item targets reach `OptionButton`, `MenuButton` and `PopupMenu` items by text or index, opening the popup first and following submenus in two calls.
- `run_scratches` reports its `prep` block (build, import and their logs) as `run_project` does.
- `get_ui_elements` lists the tabs and items of an `ItemList`, `TabBar`, `TabContainer` or `Tree` as `items`, the texts an `item` target matches.
- `wait_for` and `batch_drive` waits report `failedChecks` when the expression errored on earlier checks, so a late `met: true` shows it.

### Changed

- A `run_scratches` folder run starts its slowest-paced scenes first, so a long scene no longer ends the run alone.

### Fixed

- `run_scratches` turns a scene red when it errors before its first step, at `failedAt` boot, instead of passing it.
- Condition expressions in `wait_for`, `batch_drive` and `watch` refuse text that Godot's `Expression` would silently ignore, such as `a if b else c`, and name the GDScript syntax it lacks.
- A `{text}` target on a `RichTextLabel` or a mouse-stopping `Label` now presses through a Control of its own scene instance covering it.
- A hover from `hover` or `mouse_button` now survives the game's own cursor re-picks, a drop's end and scene changes, instead of dropping to the hidden cursor.
- With `shutOutRealGamepads`, a `PopupMenu`, `OptionButton` list or other popup now stays open instead of closing as it opens.
- An item target whose point lies outside the viewport is refused as off-screen, naming the item and its rect, instead of as covered.
- An element or `{text}` target whose Control's centre lies outside the viewport is refused as off-screen, naming its rect, instead of as covered.

## 0.13.1 - 2026-10-01

### Fixed

- Headless scene edits keep a property line the file stored at its default, such as a `Label`'s `size_flags_vertical = 4`, instead of rewriting that node.

## 0.13.0 - 2026-10-01

### Added

- `get_game_state {options: {keep: true}}` holds the read for `diff_snapshots`, which reports each changed state leaf, such as `seats[1].hp`.
- `scratch.pace` entries take `{seconds, reason}`, and `run_scratches` reports the reason as `paceReason` on a red or killed scene.
- `godot-mcp.json` takes `//` and `/* */` comments and trailing commas.
- A `godot-mcp.json` preset takes `description`, listed beside its name when `options.preset` names an unknown preset.
- `scratch.patterns` entries take `{pattern, reason}`, and a step failed by a matching line names the entry as `failedAt.pattern`.

### Changed

- `diff_snapshots` is annotated destructive, since re-reading a kept state read runs the game's state methods; agents keep it as a read tool.

## 0.12.0 - 2026-09-30

### Added

- `prep` in `run_project`, `restart_project`, preview and headless tool results names `buildLog` and `importLog`, the full log of a build or import that ran.
- `godot-mcp.json`'s `prepWrapper` runs the prep's build and import through the project's own wrapper, such as its gate script, with `{log}` and `{ceiling}` tokens.
- Live node paths take `%UniqueName`, alone (looked up in every scene, refused when several hold it) or after its owner's path, in every node-taking tool.
- Input tools aim `element` at 2D and 3D world nodes through their camera, with an optional `offset`, and report the point as `aimedAt`.
- Input tools aim at a Control by the text it shows, `{text}` with an optional `under`, naming near misses when nothing matches.
- Input targets take `item` to press a row, tab or tree item inside an `ItemList`, `TabBar`, `TabContainer` or `Tree` by text, index or path.
- `stop_project {projectPath}` frees a folder by stopping its warm headless host, as stopping a session does when idle; `list_sessions` lists hosts as `headlessHosts`.
- `list_game_tools` lists a C# game's own methods marked `[GodotMcpTool]`, with each one's owner, argument schema and whether it can be called now.
- `get_game_state` reads, in one frame, what each `mcp_state` group node returns from `_mcp_state()` or, in C#, `_McpState()`, with `keys` to narrow it.
- `call_game_tool` calls one of those marked methods by name with named arguments, checked against its schema before any game code runs.
- `run_scratches` plays a project's scratch scenes step by step in fresh headless games, in parallel if asked, with a verdict per scene.

### Changed

- Consecutive headless tool calls on a GDScript-only project answer from one Godot kept running per folder, stopped after 5 minutes idle, at most 4 per server.
- `get_ui_elements` reports each Control's shown text: translated, a LineEdit's placeholder while empty, a RichTextLabel without BBCode, and a LinkButton's too.
- `capture_frames` returns a folder, each distinct file once and points indexing them, with `shared` counting points that shared a frame.

### Fixed

- An `element` inside a `SubViewportContainer`, or in a window opened from one, is now aimed where the root viewport shows it.
- A plain `attach_project` ending on a folder no longer deletes an attach file another server's waiting attach wrote since.
- A value holding a Dictionary or Array that contains itself now reads as `"<cycle: Dictionary>"` instead of leaving the call without a reply.
- `run.ps1 install` links the skills from the installed build, so the skill never documents tools the installed server lacks.
- A headless refusal under a red C# build no longer quotes the errors the missing assembly causes, such as a C# autoload's, under "Godot logged:".

## 0.11.1 - 2026-09-30

### Changed

- `attach_project` joins of different dormant games on one folder now wait at once; a second join of the same pid is refused, naming the waiting session.
- A call to an attached game that closed its connection now names `stop_project` or `detach_project` to end the session.
- A session or arm on a folder another godot-mcp server uses with other `quiet`, `shutOutRealGamepads`, `mute` or bridge is refused, naming that server's pid.

### Fixed

- Two servers ending sessions on one folder at once no longer lose an owner of its `override.cfg`, leaving the other's game without a bridge.
- A headless tool call on a folder this server armed no longer deletes its `override.cfg`, so games started later still get the bridge.
- A game going dormant again after `detach_project` now lets go of keys and input actions a drive left pressed, as it already did mouse and pad buttons.

## 0.11.0 - 2026-09-29

### Added

- `run_project`, `attach_project` and `arm_project` take `options.mute`, muting the game's Master bus so a watched or joined game plays no sound.

### Changed

- A quiet `attach_project` or `arm_project` now mutes the game too, as a quiet run always has.
- `stop_project` ends a session `attach_project` joined and quits its game, killing it after 3 s; `detach_project` still leaves the game running.
- `arm_project` leaves `--headless` games alone, so `attach_project` never joins a smoke or test runner started on the armed folder.

### Fixed

- `duplicate_node` gives the copy and its children fresh `unique_id`s, so a scene never holds two nodes with one id.

## 0.10.0 - 2026-09-29

### Added

- `arm_project` prepares a folder so every game started on it can be joined later by `attach_project` while it runs; `disarm_project` ends that.
- `list_sessions` lists armed folders and the games on them waiting to be joined.

### Changed

- `attach_project` takes `quiet`, `shutOutRealGamepads` and `session` in `options`, beside a new `pid` choosing which waiting game to join.
- A game detached on an armed folder waits to be joined again instead of going idle.

## 0.9.0 - 2026-09-29

### Added

- `scroll` sends mouse wheel notches or trackpad pan gestures at a target, with `notches` and `options.factor` for how far.
- `simulate_input` plays wheel notches as `wheel_*` mouse buttons with `factor`, and trackpad pans as `pan_gesture` events.

### Changed

- `capture_input` records wheel notches and trackpad pans, so a captured scroll replays through `simulate_input`.

## 0.8.1 - 2026-09-29

### Changed

- Headless tools run beside a live session on the project folder instead of refusing; the game keeps running and sees edits after `restart_project`.
- `run_project` and `attach_project` without a session name take `<name>-2`, `-3`, … when a live session on another folder holds the default name.

### Fixed

- A killed server's `override.cfg` is removed at the next server start, and a game run by hand from it meanwhile opens its window on screen.
- One server no longer deletes the `override.cfg` that another server's live session on the same folder still uses.

## 0.8.0 - 2026-09-29

### Added

- `wait_for` and `batch_drive`'s wait take `{gameMs}` and `{frames}`, a pause in the game's own time or frames that machine load does not stretch.
- `capture_frames` and the `gameMs` and `frames` waits take `options.call`, a method called in the frame their clock starts, so they count from it.

### Changed

- `restart_project`'s result reports the relaunched `window` and, in `warning`, a window that differs from `--resolution`, as `run_project`'s does.

### Fixed

- `hover` over an item of an embedded `PopupMenu` reads the item's tooltip instead of null.
- `stress_input` in a recorded run waits for each input in clip time, so a gapped run in a slow recorded game is no longer cut short.

## 0.7.0 - 2026-09-29

### Added

- The install brings the server's tools to every agent file marked with its godot tool classes, through `godot-mcp --sweep-agents`; `--list-tools` prints each tool's class.

### Changed

- `crop` on `take_screenshot`, `capture_frames` and the screenshot baselines is in viewport coordinates, so a window launched at 2x crops at 2x.

### Fixed

- `run_project` gives a `--resolution` larger than the screen exactly, and its result and `attach_project`'s report the window's size.
- In a recorded run, `wait_for` timeouts and drag, hover and gamepad durations count clip time, and a wait adds `clipMs`.
- `hover` reads and waits for the tooltip Godot shows when it belongs to an ancestor of the hovered Control, naming it in `tooltip.owner`.
- `add_node` and `set_node_properties` refuse anchors, offsets, grow and `anchors_preset` under a Container, which Godot drops at save, and take an unchanged anchor.

## 0.6.1 - 2026-09-28

### Changed

- The several-sessions refusal and every `session` description tell agents to pass the session `run_project` returned on every call from the start.
- `add_node` and `set_node_properties` refuse a non-zero `anchor_*` on a Control in Position layout, saying to set `layout_mode` 1 first.

### Fixed

- `load_sprite` refuses a texture inside a nested project folder, which Godot never scans, instead of importing on every request.
- Scene tools record the uids they create in Godot's uid cache, so a run started outside the server no longer logs `invalid UID`.
- `inspect_node`, `set_property`, `wait_for` and `monitor_property` read a named non-exported C# field instead of refusing it as missing.

## 0.6.0 - 2026-09-28

### Added

- A `run_csharp` snippet gets `Cancellation`, a token its timeout cancels, so a snippet that awaits with it stops once the call times out.
- Scene tools write the `.uid` the editor would for a script that has none, list it in `uidFilesWritten`, and `run_project` imports so Godot's cache learns it.

### Fixed

- `attach_script` keeps the values the previous script stored when the new script declares them, as the editor does, and lists them in `kept` and `dropped`.
- Headless saves add no property line the source lacked when the node loads the same, such as `layout_mode = 0`, and a `save_scene` save-as keeps the source's text.
- Headless scene saves store the engine's value when a C# field shares an engine property's name, such as `scale`, on plain and instanced nodes alike, and warn naming the field.

## 0.5.1 - 2026-09-28

### Changed

- `stop_project` gives `quitMs`, how long a game that quit took after the quit request, and `restart_project` gives `previousQuitMs`.
- Every tool, and each `batch_drive` and `batch_scene_operations` step, refuses an argument or options key it does not take, naming the keys it does.

### Fixed

- An argument of the wrong kind or a missing one names the argument, the kind it takes and the value given, instead of a bare "An error occurred".

## 0.5.0 - 2026-09-28

### Added

- `capture_frames` saves frames at set moments of game time (`at`, or `every` and `for`) in one call, following `time_scale`.
- `move_node` reorders a node among its siblings or moves it under another parent; `add_node` takes the same `options.position`.

### Changed

- `add_node` and `batch_scene_operations` take a `.gd` or `.cs` script path as `nodeType`, making a node of its base class with the script attached.
- Headless scene edits rewrite only the sections they add, change or delete, keeping the rest of the `.tscn` as it was; a `warning` says when they cannot.
- `restart_project` says how it stopped the old game in `previousKillReason` and `previousLeftRunning`, as `stop_project` does.

### Fixed

- `add_node` takes a Control's `layout_mode` and `anchors_preset` as the editor sets them, and a value the parent forbids says which it allows.
- A timed-out `run_script` is stopped in the game, and `run_script` and `call_method` timeouts restore `Engine.time_scale` and `SceneTree.paused`.
- Screenshots, baselines, frame steps and previews include popups and tooltips, in place at any stretch, in projects that turn `embed_subwindows` off, quiet runs included.
- `stop_project` no longer reports a kill for a game that quit but left processes running; it lists them in `leftRunning`, and a real kill gives `killReason`.

## 0.4.0 - 2026-09-28

### Added

- A build, import, headless run or clip cut idle and silent for 120 s is stopped as stalled; such errors now name the limit reached.
- A frame step, monitor, wait or C# call the server gives up on is cancelled in the game, freeing the bridge for the next call.

### Changed

- Timeouts and ceilings, caller-set ones included, run on load-adjusted time that slows while other work loads the machine, and end at 5x in wall time.
- A git call that runs past 30 s is stopped and treated as a failed git call instead of holding up the tool.

### Fixed

- `stop_project` returns only once a killed game has let go of its project folder, so the folder can be moved or deleted at once.

## 0.3.5 - 2026-09-27

### Changed

- Without `GODOT_PATH`, Godot is found as a console executable on `PATH`, or the refusal says how to set it; `run_project` names the Godot used.
- The installer stops running servers itself and names each Claude session and project to reconnect with `/mcp`.

## 0.3.4 - 2026-09-27

### Added

- A prebuilt download on each GitHub release, with a one-line installer that also offers to install the .NET 10 runtime.

### Changed

- Input targets, `wait_for` signal waits, `monitor_property` and `{"$node"}` arguments that name no node refuse with the base, deepest node and its children.

## 0.3.3 - 2026-09-27

### Fixed

- A `run_csharp` snippet that names a non-public .NET member is refused at compile time instead of failing inside the game.

## 0.3.2 - 2026-09-27

### Fixed

- A headless scene edit refused over a failed C# build quotes the compiler errors and names the configuration built, as a failed launch does.
- Headless scene tools under a failed C# build report the build, not misleading C# autoload errors, in a `csharp` block.

## 0.3.1 - 2026-09-27

### Changed

- A live node path that finds nothing names the base it was read from, the deepest node that exists, and up to ten of its children.
- `run_csharp` snippets call the game's `internal` members directly; private members still go through `Get`, `Set` or `Call`, and a compile error says so.

## 0.3.0 - 2026-09-27

### Added

- The `dropIdle` run option cuts the idle time between tool calls out of each recorded clip, so the clip plays just the action, silently.

### Changed

- Recorded clips are H.264 MP4s instead of MJPEG AVIs; a clip whose encode fails is kept as an AVI copy, and the result says so.

## 0.2.0 - 2026-09-27

### Added

- `validate` on a `.cs` file reports that file's own compiler errors and warnings and loads the scenes that attach it.

## 0.1.2 - 2026-09-27

### Fixed

- An `{element}` input target that is hidden, being freed, shared by several nodes or covered by another control is refused before any press.
- An `{element}` target is aimed correctly inside a CanvasLayer, under a Camera2D and in an embedded popup.

## 0.1.1 - 2026-09-27

### Fixed

- In a C# project, a `run_script` that cannot reach a C# member points to `cs_get`, `cs_call` and `run_csharp`.

## 0.1.0 - 2026-09-27

### Added

- Every build carries a version, reported at the handshake and in `run_project`, `restart_project` and `attach_project` results, to quote in an issue.
