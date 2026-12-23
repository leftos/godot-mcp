extends "res://gd_test.gd"
## The pan scaling (bridge/godot_mcp_pan.gd) on Controls never added to the scene tree, whose bars
## get their range set directly: which Control takes a pan, and the pixels a delta of 1 becomes.

const RIGHT := Vector2(1, 0)
const DOWN := Vector2(0, 1)

var _pan: GDScript = load_bridge_script("godot_mcp_pan.gd")


## The tooltip reader's part in a pan: the hovered Control, another once it picks again.
class FakeHover:
	extends RefCounted

	var over: Control = null
	var after_repick: Control = null
	var repicks: int = 0

	func repick() -> void:
		repicks += 1
		over = after_repick

	func hovered_control(_point: Vector2) -> Control:
		return over


func test_a_delta_is_unchanged_before_4_8_and_over_no_control() -> void:
	var box := _container(160, 100)
	assert_eq(_pan.delta_for(box, Vector2(2, 3), false), Vector2(2, 3), "4.7")
	assert_eq(_pan.delta_for(null, Vector2(2, 3), true), Vector2(2, 3), "over no Control")
	box.free()


func test_a_scroll_container_moves_an_eighth_of_its_page() -> void:
	var box := _container(160, 100)
	_range(box.get_h_scroll_bar(), 80, 100)
	assert_eq(_pan.delta_for(box, DOWN, true), Vector2(0, 20), "down")
	assert_eq(_pan.delta_for(box, -DOWN, true), Vector2(0, -20), "up")
	assert_eq(_pan.delta_for(box, RIGHT, true), Vector2(10, 0), "right, by its own bar's page")
	assert_eq(_pan.delta_for(box, DOWN * 3.0, true), Vector2(0, 60), "a factor of 3 is carried")
	box.free()


func test_an_item_list_moves_an_eighth_of_its_page() -> void:
	var list := ItemList.new()
	_range(list.get_v_scroll_bar(), 160, 100)
	_range(list.get_h_scroll_bar(), 80, 100)
	assert_eq(_pan.delta_for(list, DOWN, true), Vector2(0, 20), "down")
	assert_eq(_pan.delta_for(list, RIGHT, true), Vector2(10, 0), "right")
	list.free()


func test_a_right_to_left_item_list_runs_from_a_negative_minimum_to_0() -> void:
	var list := ItemList.new()
	list.layout_direction = Control.LAYOUT_DIRECTION_RTL
	var bar: HScrollBar = list.get_h_scroll_bar()
	bar.min_value = -400
	bar.max_value = 80
	bar.page = 80
	bar.value = 0
	assert_eq(_pan.delta_for(list, -RIGHT, true), Vector2(-10, 0), "left has room at 0")
	assert_eq(_pan.delta_for(list, RIGHT, true), RIGHT, "right finds it at its end")
	bar.value = -400
	assert_eq(_pan.delta_for(list, -RIGHT, true), -RIGHT, "left ends at the minimum")
	list.free()


func test_a_tree_moves_an_eighth_of_its_page() -> void:
	var tree := Tree.new()
	_range(_child_bar(tree, "VScrollBar"), 160, 100)
	_range(_child_bar(tree, "HScrollBar"), 80, 100)
	assert_eq(_pan.delta_for(tree, DOWN, true), Vector2(0, 20), "down")
	assert_eq(_pan.delta_for(tree, RIGHT, true), Vector2(10, 0), "right")
	tree.free()


func test_a_right_to_left_tree_reads_its_end_the_other_way() -> void:
	var tree := Tree.new()
	tree.layout_direction = Control.LAYOUT_DIRECTION_RTL
	_range(_child_bar(tree, "HScrollBar"), 80, 0)
	assert_eq(_pan.delta_for(tree, -RIGHT, true), Vector2(-10, 0), "left raises the bar from 0")
	assert_eq(_pan.delta_for(tree, RIGHT, true), RIGHT, "right finds it at its end")
	tree.free()


func test_a_rich_text_label_moves_a_sixteenth_of_its_page_down_only() -> void:
	var box := _container(160, 100)
	_range(box.get_h_scroll_bar(), 80, 100)
	var label := RichTextLabel.new()
	box.add_child(label)
	_range(label.get_v_scroll_bar(), 320, 100)
	assert_eq(_pan.delta_for(label, DOWN, true), Vector2(0, 20), "down")
	assert_eq(_pan.delta_for(label, RIGHT, true), Vector2(10, 0), "right is its container's")
	label.scroll_active = false
	_range(label.get_v_scroll_bar(), 640, 100)
	assert_eq(_pan.delta_for(label, DOWN, true), Vector2(0, 20), "not scrolling: its container's")
	box.free()


func test_a_text_edit_moves_a_line_without_its_spacing_down_and_100_px_across() -> void:
	for pair: Array in [[TextEdit.new(), TextEdit.new()], [CodeEdit.new(), CodeEdit.new()]]:
		var plain: TextEdit = pair[0]
		var spaced: TextEdit = pair[1]
		_space_lines(plain, 0)
		_space_lines(spaced, 10)
		var line: float = plain.get_line_height()
		var name: String = plain.get_class()
		assert_true(line > 1.0, name + " has a line height to scale by")
		assert_eq(spaced.get_line_height(), line + 10.0, name + ": the spacing is in effect")
		assert_eq(_pan.delta_for(plain, DOWN, true), Vector2(0, line), name + ": no spacing")
		assert_eq(_pan.delta_for(spaced, DOWN, true), Vector2(0, line), name + ": spacing 10")
		assert_eq(_pan.delta_for(spaced, RIGHT, true), Vector2(100, 0), name + ": right")
		plain.free()
		spaced.free()


func test_a_plain_child_pans_the_container_around_it() -> void:
	var box := _container(160, 100)
	var child := ColorRect.new()
	box.add_child(child)
	assert_eq(_pan.delta_for(child, DOWN, true), Vector2(0, 20), "the container's scale")
	box.free()


func test_a_container_at_its_end_leaves_the_pan_to_the_one_around_it() -> void:
	var outer := _container(320, 100)
	var inner := _container(160, 840)
	outer.add_child(inner)
	assert_eq(_pan.delta_for(inner, DOWN, true), Vector2(0, 40), "at its end: the outer's scale")
	assert_eq(_pan.delta_for(inner, -DOWN, true), Vector2(0, -20), "scrolling back: its own")
	outer.free()


func test_the_walk_skips_an_ignoring_control_and_stops_at_a_top_level_one() -> void:
	var outer := _container(320, 100)
	var inner := _container(160, 100)
	outer.add_child(inner)
	inner.mouse_filter = Control.MOUSE_FILTER_IGNORE
	assert_eq(_pan.delta_for(inner, DOWN, true), Vector2(0, 40), "IGNORE: the outer's scale")
	inner.mouse_filter = Control.MOUSE_FILTER_STOP
	var child := ColorRect.new()
	inner.add_child(child)
	child.top_level = true
	assert_eq(_pan.delta_for(child, DOWN, true), DOWN, "a top_level child: nothing takes it")
	outer.free()


func test_a_scroll_bar_and_a_graph_edit_get_the_raw_delta() -> void:
	var box := _container(160, 100)
	assert_eq(_pan.delta_for(box.get_v_scroll_bar(), DOWN, true), DOWN, "a ScrollBar")
	var graph := GraphEdit.new()
	box.add_child(graph)
	assert_eq(_pan.delta_for(graph, DOWN, true), DOWN, "a GraphEdit")
	box.free()


func test_a_disabled_scroll_mode_leaves_the_pan_to_the_container_around_it() -> void:
	var outer := _container(320, 100)
	var inner := _container(160, 100)
	_range(outer.get_h_scroll_bar(), 80, 100)
	_range(inner.get_h_scroll_bar(), 160, 100)
	outer.add_child(inner)
	inner.vertical_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	_range(inner.get_v_scroll_bar(), 160, 100)
	assert_eq(_pan.delta_for(inner, DOWN, true), Vector2(0, 40), "down: the outer's scale")
	assert_eq(_pan.delta_for(inner, RIGHT, true), Vector2(20, 0), "right: its own")
	inner.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	_range(inner.get_h_scroll_bar(), 160, 100)
	assert_eq(_pan.delta_for(inner, RIGHT, true), Vector2(10, 0), "right off too: the outer's")
	outer.free()


func test_a_list_in_a_sub_viewport_takes_the_pan_or_leaves_it_to_the_outside() -> void:
	var outer := _container(320, 100)
	var port_box := SubViewportContainer.new()
	outer.add_child(port_box)
	var port := SubViewport.new()
	port_box.add_child(port)
	var list := ItemList.new()
	port.add_child(list)
	_range(list.get_v_scroll_bar(), 160, 100)
	assert_eq(_pan.delta_for(list, DOWN, true), Vector2(0, 20), "the list has room: its own")
	_range(list.get_v_scroll_bar(), 160, 840)
	assert_eq(_pan.delta_for(list, DOWN, true), Vector2(0, 40), "at its end: the outer's")
	list.top_level = true
	assert_eq(_pan.delta_for(list, DOWN, true), Vector2(0, 40), "top_level ends its viewport only")
	outer.free()


func test_a_later_notch_picks_again_before_it_looks_up_the_control() -> void:
	var stale := _container(320, 100)
	var fresh := _container(160, 100)
	var hover := FakeHover.new()
	hover.over = stale
	hover.after_repick = fresh
	assert_eq(_pan.delta_at(hover, Vector2.ZERO, DOWN, 1, false), DOWN, "4.7: raw")
	assert_eq(hover.repicks, 0, "4.7: nothing is picked again")
	assert_eq(_pan.delta_at(hover, Vector2.ZERO, DOWN, 0, true), Vector2(0, 40), "the first notch")
	assert_eq(hover.repicks, 0, "the aim's own pick serves the first notch")
	assert_eq(_pan.delta_at(hover, Vector2.ZERO, DOWN, 1, true), Vector2(0, 20), "the second")
	assert_eq(hover.repicks, 1, "the second notch picks again")
	stale.free()
	fresh.free()


func test_a_sub_viewport_container_hovering_nothing_inside_stands_for_itself() -> void:
	var outer := _container(320, 100)
	var port_box := SubViewportContainer.new()
	outer.add_child(port_box)
	port_box.add_child(SubViewport.new())
	var hover := FakeHover.new()
	hover.over = port_box
	assert_eq(_pan.delta_at(hover, Vector2.ZERO, DOWN, 0, true), Vector2(0, 40), "the outer's")
	outer.free()


## Gives edit a line spacing, and the theme change a Control outside the tree is not sent.
func _space_lines(edit: TextEdit, spacing: int) -> void:
	edit.add_theme_constant_override("line_spacing", spacing)
	edit.notification(Control.NOTIFICATION_THEME_CHANGED)
	_range(edit.get_v_scroll_bar(), 10, 5)
	_range(edit.get_h_scroll_bar(), 80, 100)


## A ScrollContainer whose vertical bar runs 0 to 1000 with page and value.
func _container(page: float, value: float) -> ScrollContainer:
	var box := ScrollContainer.new()
	_range(box.get_v_scroll_bar(), page, value)
	return box


func _range(bar: ScrollBar, page: float, value: float) -> void:
	bar.max_value = 1000
	bar.page = page
	bar.value = value


func _child_bar(control: Control, bar_class: String) -> ScrollBar:
	for child: Node in control.get_children(true):
		if child.is_class(bar_class):
			return child as ScrollBar
	return null
