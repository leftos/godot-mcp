@tool
extends RefCounted
## The godot-mcp bridge's main window: run_project's size, a quiet session's parking and the
## restores that give a parked window back. Static functions called on the script itself.

## A quiet session's frame-rate cap when the project sets none: its frames are never seen, so
## drawing at the monitor's refresh rate only burns the GPU.
const QUIET_MAX_FPS := 60
## Where a quiet session's override.cfg asks for the main window (the server's
## OverrideFile.OffScreenPosition), as an absolute initial position (type 0).
const PARK_POSITION := Vector2i(-9999, -9999)
## The setting a quiet session's override.cfg sets to create the window unfocusable.
const NO_FOCUS_SETTING := "display/window/size/no_focus"
## The root Window's property that lets ui_toggle_fullscreen (Alt+Enter) make it fullscreen, new
## in 4.8 (scene/main/window.cpp L2088-2095); read and set by name, since 4.7 has none.
const FULLSCREEN_SHORTCUT := "fullscreen_shortcut_enabled"

## Whether park_window moved the window and restore_window has not given it back since.
static var parked: bool = false
## The vsync mode the window had before park_window turned it off, -1 when park_window saved none:
## restore_window puts it back, leaving the mode alone when it is -1.
static var vsync_before: int = -1
## Whether the root Window's own fullscreen shortcut was on (1 or 0) before park_window turned it
## off, -1 when park_window saved none: restore_window puts it back, as it does vsync_before.
static var shortcut_before: int = -1
## The GODOT_MCP_* values an editor session's host read and removed from the environment, read
## in its place; empty in a game, which reads the environment.
static var variables: Dictionary = {}


## A GODOT_MCP_* variable's value: the editor host's when it read one, else the environment's.
static func variable(name: String) -> String:
	return variables.get(name, OS.get_environment(name))


## Gives the window run_project's --resolution (GODOT_MCP_WINDOW_SIZE, "WIDTHxHEIGHT") exactly.
## Windows holds a window created larger than the desktop to the desktop's size
## (platform/windows/display_server_windows.cpp _create_window L7175-7257 in 4.7.2), and a resize
## after start is not held (window_set_size's MoveWindow, L2492-2520). The root Window's size is
## set rather than the display server's, so the root's viewport follows in the same call.
static func apply_window_size(root: Window) -> void:
	var wanted: String = variable("GODOT_MCP_WINDOW_SIZE")
	if wanted.get_slice_count("x") != 2:
		return
	var size := Vector2i(wanted.get_slice("x", 0).to_int(), wanted.get_slice("x", 1).to_int())
	if size.x < 1 or size.y < 1 or DisplayServer.window_get_size() == size:
		return
	root.size = size


## A quiet session's window: its override.cfg created it unfocused, and asked for an off-screen
## position that Windows clamps onto the primary screen at creation
## (platform/windows/display_server_windows.cpp L7180-7183, L7206-7211 in 4.7.2), so it is moved
## off-screen here, where window_set_position does not clamp, and made click-through. A run the
## server started on its hidden desktop (GODOT_MCP_HIDDEN_DESKTOP) is out of sight already, so its
## window goes to (0, 0) instead: there, a window that is not embedded (a popup of a project that
## turns embed_subwindows off) opens where the game asked, at its offset from the root window.
## A hidden window has nothing to tear, so its vsync mode is saved and turned off too: a screen
## asleep through idle blocks a vsync'd present, and the frame-rate cap then paces the run.
## A window parked off-screen loses its fullscreen shortcut, which would cover the user's screen;
## on the hidden desktop no window reaches the user, so there the shortcut stays the game's.
static func park_window() -> void:
	var already_parked: bool = parked
	DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_MOUSE_PASSTHROUGH, true)
	var on_hidden_desktop: bool = variable("GODOT_MCP_HIDDEN_DESKTOP") == "1"
	DisplayServer.window_set_position(Vector2i.ZERO if on_hidden_desktop else PARK_POSITION)
	parked = true
	if not on_hidden_desktop:
		_turn_off_fullscreen_shortcut(already_parked)
	if DisplayServer.get_name() != "headless":
		vsync_before = vsync_to_save(
			already_parked, DisplayServer.window_get_vsync_mode(), vsync_before
		)
		DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)


## Saves the root Window's fullscreen shortcut, by vsync_to_save's rule, and turns it off; nothing
## on an engine without one.
static func _turn_off_fullscreen_shortcut(already_parked: bool) -> void:
	var root: Window = (Engine.get_main_loop() as SceneTree).root
	if not FULLSCREEN_SHORTCUT in root:
		return
	shortcut_before = vsync_to_save(
		already_parked, int(root.get(FULLSCREEN_SHORTCUT)), shortcut_before
	)
	root.set(FULLSCREEN_SHORTCUT, false)


## Puts back the fullscreen shortcut a park saved, once.
static func _give_back_fullscreen_shortcut() -> void:
	if shortcut_before >= 0:
		var root: Window = (Engine.get_main_loop() as SceneTree).root
		root.set(FULLSCREEN_SHORTCUT, shortcut_before == 1)
	shortcut_before = -1


## The vsync mode a park saves: the mode the window has on a first park, and the one an earlier park
## saved on a second (park_window runs twice for one game on the dormant path, and a second save
## would record VSYNC_DISABLED).
static func vsync_to_save(already_parked: bool, current: int, saved: int) -> int:
	if already_parked:
		return saved
	return current


## A game started without a server from a quiet session's override.cfg (one a killed server
## left): the file created its window unfocusable and asked for it at PARK_POSITION, which Windows
## clamps onto the primary screen (see park_window). The window is made focusable again, centred
## on its screen's usable area and brought to the front. Returns whether it restored the window;
## a headless run has none.
static func restore_parked_window() -> bool:
	if DisplayServer.get_name() == "headless" or not parked_by_override():
		return false
	DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_NO_FOCUS, false)
	centre_window()
	DisplayServer.window_move_to_foreground()
	return true


## Whether the project settings place the main window as a quiet session's override.cfg does:
## at PARK_POSITION, absolute. The window's own position cannot tell, since Windows clamped it.
static func parked_by_override() -> bool:
	return (
		ProjectSettings.get_setting("display/window/size/initial_position_type", -1) == 0
		and (
			ProjectSettings.get_setting("display/window/size/initial_position", Vector2i.ZERO)
			== PARK_POSITION
		)
	)


## Gives back a window park_window moved (nothing when it is not parked): click-through off, the
## vsync mode and the fullscreen shortcut it had before it was parked, focusable again when the
## override created it unfocusable, and centred on its screen. The saved mode is read and cleared
## first, so a headless run clears it too; only a windowed run is given the mode back.
static func restore_window() -> void:
	if not parked:
		return
	parked = false
	var vsync: int = vsync_before
	vsync_before = -1
	_give_back_fullscreen_shortcut()
	if DisplayServer.get_name() == "headless":
		return
	DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_MOUSE_PASSTHROUGH, false)
	if vsync >= 0:
		DisplayServer.window_set_vsync_mode(vsync as DisplayServer.VSyncMode)
	if ProjectSettings.get_setting(NO_FOCUS_SETTING, false):
		DisplayServer.window_set_flag(DisplayServer.WINDOW_FLAG_NO_FOCUS, false)
	centre_window()


## The main window's native handle, an HWND on Windows, which the hello reports as hwnd for the
## server's real-time recording; 0 under the headless display server, which has no window
## (servers/display/display_server_headless.h L146 in 4.7.2).
static func native_handle() -> int:
	return DisplayServer.window_get_native_handle(DisplayServer.WINDOW_HANDLE)


## Centres the main window on its screen's usable area, the primary screen's when it is on none.
static func centre_window() -> void:
	var screen: int = DisplayServer.window_get_current_screen()
	if screen == DisplayServer.INVALID_SCREEN:
		screen = DisplayServer.get_primary_screen()
	var usable: Rect2i = DisplayServer.screen_get_usable_rect(screen)
	var window_size: Vector2i = DisplayServer.window_get_size()
	DisplayServer.window_set_position(usable.position + (usable.size - window_size) / 2)
