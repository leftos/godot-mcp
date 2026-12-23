extends "res://gd_test.gd"
## The bridge's main-window helpers (bridge/godot_mcp_window.gd) that run without a window, and
## what parking does to the root Window's own fullscreen shortcut, which Godot 4.8 added: on an
## engine without it, parking and restoring save nothing and raise no error.

const SHORTCUT := "fullscreen_shortcut_enabled"

var _window_script: GDScript = load_bridge_script("godot_mcp_window.gd")


func test_native_handle_is_zero_without_a_display() -> void:
	var handle: Variant = _window_script.native_handle()
	assert_eq(typeof(handle), TYPE_INT, "the handle is an int, which the hello writes as a number")
	assert_eq(handle, 0, "the headless display server has no window, so its handle is 0")


func test_parking_turns_the_fullscreen_shortcut_off_and_restoring_gives_it_back() -> void:
	_with_shortcut(
		true,
		"",
		func(root: Window) -> void:
			_window_script.park_window()
			_assert_shortcut(root, false, 1, "parked")
			_window_script.restore_window()
			_assert_shortcut(root, true, -1, "restored")
	)


func test_a_project_with_the_fullscreen_shortcut_off_keeps_it_off() -> void:
	_with_shortcut(
		false,
		"",
		func(root: Window) -> void:
			_window_script.park_window()
			_assert_shortcut(root, false, 0, "parked")
			_window_script.restore_window()
			_assert_shortcut(root, false, -1, "restored")
	)


func test_a_second_park_keeps_the_first_saved_fullscreen_shortcut() -> void:
	_with_shortcut(
		true,
		"",
		func(root: Window) -> void:
			_window_script.park_window()
			_window_script.park_window()
			_assert_shortcut(root, false, 1, "parked twice")
			_window_script.restore_window()
			_assert_shortcut(root, true, -1, "restored once")
	)


func test_the_hidden_desktop_leaves_the_fullscreen_shortcut_alone() -> void:
	_with_shortcut(
		true,
		"1",
		func(root: Window) -> void:
			_window_script.park_window()
			_assert_shortcut(root, true, -1, "parked")
			_window_script.restore_window()
			_assert_shortcut(root, true, -1, "restored")
	)


## The shortcut's value and the one saved, -1 for none; nothing is saved on an engine without it.
func _assert_shortcut(root: Window, enabled: bool, saved: int, when: String) -> void:
	if not SHORTCUT in root:
		assert_eq(_window_script.shortcut_before, -1, when + ": nothing to save")
		return
	assert_eq(root.get(SHORTCUT), enabled, when + ": the shortcut")
	assert_eq(_window_script.shortcut_before, saved, when + ": the saved value")


## Runs body with the root Window, never parked, its shortcut set to enabled and
## GODOT_MCP_HIDDEN_DESKTOP to hidden_desktop, then puts the window and the statics back.
func _with_shortcut(enabled: bool, hidden_desktop: String, body: Callable) -> void:
	var root: Window = (Engine.get_main_loop() as SceneTree).root
	var before: Variant = root.get(SHORTCUT)
	var statics: Array = [
		_window_script.parked,
		_window_script.vsync_before,
		_window_script.shortcut_before,
		_window_script.variables,
	]
	_window_script.parked = false
	_window_script.vsync_before = -1
	_window_script.shortcut_before = -1
	_window_script.variables = {"GODOT_MCP_HIDDEN_DESKTOP": hidden_desktop}
	if SHORTCUT in root:
		root.set(SHORTCUT, enabled)
	body.call(root)
	if SHORTCUT in root:
		root.set(SHORTCUT, before)
	_window_script.parked = statics[0]
	_window_script.vsync_before = statics[1]
	_window_script.shortcut_before = statics[2]
	_window_script.variables = statics[3]
