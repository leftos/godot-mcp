@tool
extends RefCounted
## The delta a scroll's pan notch carries. A delta of 1 moves a ScrollContainer, an ItemList and a
## Tree by an eighth of the bar's page, a RichTextLabel by a sixteenth, and a TextEdit by one line
## down or 100 px across in 4.7.2 (scene/gui/scroll_container.cpp L311-318, item_list.cpp
## L1171-1175, tree.cpp L4326-4336, rich_text_label.cpp L3134-3139, text_edit.cpp L2518-2526);
## 4.8 reads it as pixels (scroll_container.cpp L323-330, item_list.cpp L1202-1207, tree.cpp
## L4480-4490, rich_text_label.cpp L3180-3184, text_edit.cpp L3007-3023), so there the delta is
## scaled to move as far as in 4.7.2. Static functions called on the script itself.


## delta_at on the running engine.
static func notch_delta(hover: Object, point: Vector2, delta: Vector2, notch: int) -> Vector2:
	return delta_at(hover, point, delta, notch, Engine.get_version_info().hex >= 0x040800)


## The delta to send for a scroll's pan notch (0 the first) at a viewport point: delta_for over the
## innermost Control there, which Godot finds anew for every gesture (scene/main/viewport.cpp L2270
## in 4.8), while the one it reports as hovered dates from the last pick. So a notch after the
## first, which may have scrolled another Control under the point, has hover (godot_mcp_hover.gd)
## pick again first. Before 4.8 the delta goes out as it is and nothing is picked.
static func delta_at(
	hover: Object, point: Vector2, delta: Vector2, notch: int, on_4_8: bool
) -> Vector2:
	if not on_4_8:
		return delta
	if notch > 0:
		hover.repick()
	return delta_for(_innermost(hover.hovered_control(point)), delta, true)


## The Control a gesture reaches first from the one the root hovers: through a
## SubViewportContainer, which forwards it to each of its SubViewports that takes input
## (scene/gui/subviewport_container.cpp L207-243 in 4.8), the one hovered inside.
static func _innermost(under: Control) -> Control:
	var inside: Control = under
	while inside != null:
		under = inside
		inside = _hovered_inside(under as SubViewportContainer)
	return under


## The Control hovered in a SubViewportContainer's SubViewport, or null for none or no container.
static func _hovered_inside(container: SubViewportContainer) -> Control:
	if container == null:
		return null
	for child: Node in container.get_children():
		var port := child as SubViewport
		if port != null and not port.gui_disable_input and port.gui_get_hovered_control() != null:
			return port.gui_get_hovered_control()
	return null


## The delta to send for a pan of delta over under, the Control under the point: unchanged before
## 4.8 and over no Control, else each axis times the scale of the Control that takes it (_taker).
## Input dispatches every gesture event twice (core/input/input.cpp L995-1003, L1045-1049 in 4.7.2,
## L1078-1086, L1128-1132 in 4.8), so in both versions a pan moves its taker twice this distance.
## Known limits: an ItemList, a RichTextLabel and anything inside a SubViewport leave the pan they
## moved by to a ScrollContainer around them, which moves too, by the same pixels on 4.8 rather than
## by its own page. A container's second SubViewport and a window embedded in one are not asked.
static func delta_for(under: Control, delta: Vector2, on_4_8: bool) -> Vector2:
	if not on_4_8 or under == null:
		return delta
	return Vector2(
		delta.x * _scale(_taker(under, delta.x, true), true),
		delta.y * _scale(_taker(under, delta.y, false), false)
	)


## The first Control from under up its parents that takes a pan of amount on an axis, or null for
## none, in the order Viewport::_gui_call_input asks them (scene/main/viewport.cpp L1759-1807 in
## 4.8): one that ignores the mouse is skipped, and nothing above a top_level one is asked in its
## viewport.
static func _taker(under: Control, amount: float, across: bool) -> Control:
	var item: CanvasItem = under
	while item != null:
		var control := item as Control
		if control != null and _hears(control) and _takes(control, amount, across):
			return control
		item = _next(item)
	return null


## What a pan nothing has taken yet is asked of after item: its parent, else, from the last one in
## a SubViewport, the SubViewportContainer that forwarded the pan, which does not accept it.
static func _next(item: CanvasItem) -> CanvasItem:
	var parent: Node = item.get_parent()
	if parent is CanvasItem and not item.top_level:
		return parent as CanvasItem
	while parent != null and not parent is Viewport:
		parent = parent.get_parent()
	return parent.get_parent() as SubViewportContainer if parent != null else null


static func _hears(control: Control) -> bool:
	return control.get_mouse_filter_with_override() != Control.MOUSE_FILTER_IGNORE


## Whether control takes a pan of amount on an axis: a ScrollBar and a GraphEdit always, one with
## a bar on the axis while the bar has room in the pan's direction, which a right-to-left Tree
## reverses across.
static func _takes(control: Control, amount: float, across: bool) -> bool:
	if _reads_raw(control):
		return true
	var bar: ScrollBar = _bar(control, across)
	if bar == null:
		return false
	var toward: float = amount
	if across and control is Tree and control.is_layout_rtl():
		toward = -amount
	if toward < 0.0:
		return bar.value > bar.min_value
	return bar.value < bar.max_value - bar.page


## Whether control reads a pan the same way in both versions.
static func _reads_raw(control: Control) -> bool:
	return control is ScrollBar or control is GraphEdit


## What a delta of 1 on an axis becomes for its taker, in 4.8's pixels.
static func _scale(taker: Control, across: bool) -> float:
	if taker == null or _reads_raw(taker):
		return 1.0
	if taker is TextEdit:
		return 100.0 if across else _line_height(taker as TextEdit)
	return _bar(taker, across).page / (16.0 if taker is RichTextLabel else 8.0)


## The height 4.8 divides a TextEdit's pan by (text_edit.cpp L3016-3017): a line's without the line
## spacing that get_line_height adds (L4757-4758).
static func _line_height(edit: TextEdit) -> float:
	return float(edit.get_line_height() - edit.get_theme_constant(&"line_spacing"))


## The bar a pan on an axis moves in control, or null when it moves none there.
static func _bar(control: Control, across: bool) -> ScrollBar:
	if control is Tree:
		return _tree_bar(control as Tree, across)
	if not _scrolls(control, across):
		return null
	return control.call(&"get_h_scroll_bar" if across else &"get_v_scroll_bar")


## Whether control is of a class with accessors for its bars that a pan on an axis moves.
static func _scrolls(control: Control, across: bool) -> bool:
	if control is RichTextLabel:
		return (control as RichTextLabel).scroll_active and not across
	if control is ScrollContainer:
		return not _axis_off(control as ScrollContainer, across)
	return control is ItemList or control is TextEdit


static func _axis_off(box: ScrollContainer, across: bool) -> bool:
	var mode: int = box.horizontal_scroll_mode if across else box.vertical_scroll_mode
	return mode == ScrollContainer.SCROLL_MODE_DISABLED


## A Tree's bar, which it has no accessor for: its own bars come first among its children.
static func _tree_bar(tree: Tree, across: bool) -> ScrollBar:
	for child: Node in tree.get_children(true):
		if (across and child is HScrollBar) or (not across and child is VScrollBar):
			return child as ScrollBar
	return null
