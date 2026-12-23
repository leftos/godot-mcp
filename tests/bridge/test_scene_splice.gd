# gdlint: disable=max-public-methods
# Each public method is a test the runner finds by its test_ prefix, one per splice case, so the
# count grows with the cases. gdlint reports the class at line 1, so the line above must be the
# first.
extends "res://gd_test.gd"
## SceneSplice.splice (headless/scene_splice.gd) on scene texts written inline: the original as a
## hand-written file has it, the saved one as Godot 4.7 writes it (no load_steps, unique_id= on
## each node, renumbered ids, properties reordered); the output is checked byte for byte.

const SCENE_SPLICE_SCRIPT := "../../headless/scene_splice.gd"

const ORIGINAL_HEADER := '[gd_scene load_steps=3 format=3 uid="uid://bplevel00000a"]'
const ENEMY_EXT := '[ext_resource type="PackedScene" path="res://enemy.tscn" id="1"]'
const HOLDER_EXT := '[ext_resource type="Script" path="res://holder.gd" id="2"]'
const SAVED_HEADER := '[gd_scene format=3 uid="uid://bplevel00000a"]'
const SAVED_ENEMY_EXT := '[ext_resource type="PackedScene" path="res://enemy.tscn" id="1_abcde"]'
const SAVED_HOLDER_EXT := '[ext_resource type="Script" path="res://holder.gd" id="2_fghij"]'
const SAVED_BOX := '[node name="Box" type="Node2D" parent="." unique_id=33]'
const MARKER := '[node name="Marker" type="Sprite2D" parent="Box" unique_id=55]'
const BOX_SCRIPT_EXT := '[ext_resource type="Script" path="res://box.gd" id="3_klmno"]'
const CONNECTION := '[connection signal="ready" from="Box" to="." method="_on_box_ready"]'
## _original's lines before its nodes, and each of its nodes' lines.
const ORIGINAL_HEAD := [ORIGINAL_HEADER, "", ENEMY_EXT, HOLDER_EXT]
const LEVEL := ['[node name="Level" type="Node2D"]']
const BOSS := ['[node name="Boss" parent="." instance=ExtResource("1")]']
const BOX := [
	'[node name="Box" type="Node2D" parent="."]', "visible = false", "position = Vector2(1, 2)"
]
const HOLDER := ['[node name="Holder" type="Node2D" parent="."]', 'script = ExtResource("2")']
## The same as Godot 4.7 saves them.
const SAVED_HEAD := [SAVED_HEADER, "", SAVED_ENEMY_EXT, SAVED_HOLDER_EXT]
const SAVED_LEVEL := ['[node name="Level" type="Node2D" unique_id=11]']
const SAVED_BOSS := ['[node name="Boss" parent="." unique_id=22 instance=ExtResource("1_abcde")]']
const SAVED_HOLDER := [
	'[node name="Holder" type="Node2D" parent="." unique_id=44]', 'script = ExtResource("2_fghij")'
]

## The rig of the carried-node cases (_rig_original): Arm moves from From to the root.
const RIG_HEADER := '[gd_scene format=3 uid="uid://bprig0000000a"]'
const RIG_MAP := {"From/Arm": "Arm"}
## Arm's lines as the pack writes them when no value changed.
const RIG_SAME := [
	"position = Vector2(5, 0)", 'remote_path = NodePath("../../Hand")', "update_rotation = false"
]

## A Label and a node after it, for the cases on a value over several lines.
const LABEL_HEAD := '[gd_scene format=3]\n\n[node name="Level" type="Node2D" unique_id=1]\n\n'
const LABEL := '[node name="Holder" type="Label" parent="." unique_id=2]\n'
const AFTER := (
	'\n[node name="After" type="Node2D" parent="." unique_id=3]\n' + "position = Vector2(3, 4)\n"
)
## One Object value as Godot 4.7.2 and as Godot 4.8 write it (4.7.2 ends it with a line break).
const OBJECT_47 := 'metadata/o = Object(RefCounted,"script":null,"title":"a, b","items":[1, 2])\n\n'
const OBJECT_48 := (
	'metadata/o = Object(RefCounted,\n"script": null,\n' + '"title": "a, b",\n"items": [1, 2]\n)\n'
)
## A text whose inner lines read like properties, and the same with two of them swapped.
const SWAP_TEXT := 'text = "x\nb = 1\na = 2\nz = 0"\n'
const SWAPPED_TEXT := 'text = "x\na = 2\nb = 1\nz = 0"\n'

var _splice: GDScript = load(
	ProjectSettings.globalize_path("res://").path_join(SCENE_SPLICE_SCRIPT).simplify_path()
)


func test_an_unchanged_scene_splices_to_the_original() -> void:
	var spliced: Dictionary = _splice.splice(_original(), _saved([], _saved_box([])), {})

	assert_eq(spliced, {"text": _original()}, "a save that only changed the form keeps the file")


func test_an_added_node_adds_only_its_section() -> void:
	var box: Array = _saved_box([]) + ["", MARKER, "position = Vector2(3, 4)"]

	var spliced: Dictionary = _splice.splice(_original(), _saved([], box), {})

	var expected: String = _original().replace(
		'[node name="Holder"', MARKER + "\nposition = Vector2(3, 4)\n\n" + '[node name="Holder"'
	)
	assert_eq(spliced, {"text": expected}, "the new node is inserted after its parent, as saved")


func test_a_changed_property_replaces_only_that_node() -> void:
	var box: Array = [SAVED_BOX, "position = Vector2(5, 6)", "visible = false"]

	var spliced: Dictionary = _splice.splice(_original(), _saved([], box), {})

	var expected: String = _original().replace(
		'[node name="Box" type="Node2D" parent="."]\nvisible = false\nposition = Vector2(1, 2)\n',
		BOX[0] + "\nposition = Vector2(5, 6)\nvisible = false\n"
	)
	assert_eq(spliced, {"text": expected}, "only the changed node takes the saved properties")


func test_a_changed_nested_node_keeps_its_header_without_a_unique_id() -> void:
	var tabs: String = '[node name="Tabs" type="TabBar" parent="Layout/Top"]'
	var properties: Array = [
		"layout_mode = 2",
		"custom_minimum_size = Vector2(0, 32)",
		"clip_tabs = false",
		"max_tab_width = 120",
	]
	var saved: String = _panel(" unique_id=%d").replace(
		tabs.trim_suffix("]") + " unique_id=4]\nlayout_mode = 2\n",
		(
			tabs.trim_suffix("]")
			+ " unique_id=347304148]\n"
			+ "\n".join(PackedStringArray(properties))
			+ "\n"
		)
	)

	var spliced: Dictionary = _splice.splice(_panel(""), saved, {})

	var expected: String = _panel("").replace(
		tabs + "\nlayout_mode = 2\n", tabs + "\n" + "\n".join(PackedStringArray(properties)) + "\n"
	)
	assert_eq(spliced, {"text": expected}, "the edited node's header stays without a unique_id")


func test_a_changed_node_keeps_its_own_unique_id() -> void:
	var original: String = _text(
		[
			"[gd_scene format=3]",
			"",
			'[node name="Combat" type="Node2D" unique_id=100]',
			"",
			'[node name="Layer" type="CanvasLayer" parent="." unique_id=150]',
		]
	)
	var saved: String = _text(
		[
			"[gd_scene format=3]",
			"",
			'[node name="Combat" type="Node2D" unique_id=100]',
			"",
			'[node name="Layer" type="CanvasLayer" parent="." unique_id=999]',
			"layer = 2",
		]
	)

	var spliced: Dictionary = _splice.splice(original, saved, {})

	assert_eq(spliced, {"text": original + "layer = 2\n"}, "the edited node keeps unique_id=150")


func test_a_saved_tag_without_a_unique_id_gets_the_original_one() -> void:
	var layer: String = '[node name="Layer" type="CanvasLayer" parent="." groups=["hud"]'
	var original: String = _text(
		[
			"[gd_scene format=3]",
			"",
			'[node name="Combat" type="Node2D" unique_id=100]',
			"",
			layer + " unique_id=150]",
		]
	)
	var saved: String = _text(
		[
			"[gd_scene format=3]",
			"",
			'[node name="Combat" type="Node2D" unique_id=100]',
			"",
			layer + "]",
			"layer = 2",
		]
	)

	var spliced: Dictionary = _splice.splice(original, saved, {})

	assert_eq(
		spliced,
		{"text": original + "layer = 2\n"},
		"the original id goes before the tag's closing bracket, after the groups"
	)


func test_a_changed_node_in_a_crlf_file_keeps_its_line_endings_and_id_state() -> void:
	var head: Array = [
		"[gd_scene format=3]", "", '[node name="Combat" type="Node2D" unique_id=100]'
	]
	var layer: String = '[node name="Layer" type="CanvasLayer" parent="."'
	var hud: String = '[node name="Hud" type="Node2D" parent="."'
	var original: String = _text(head + ["", layer + " unique_id=150]", "", hud + "]"])
	var saved: String = _text(
		(
			head
			+ [
				"",
				layer + " unique_id=999]",
				"layer = 2",
				"",
				hud + " unique_id=300]",
				"visible = false"
			]
		)
	)

	var spliced: Dictionary = _splice.splice(original.replace("\n", "\r\n"), saved, {})

	var expected: String = _text(
		head + ["", layer + " unique_id=150]", "layer = 2", "", hud + "]", "visible = false"]
	)
	assert_eq(
		spliced,
		{"text": expected.replace("\n", "\r\n")},
		"each edited tag line keeps its CRLF and its own unique_id state"
	)


func test_a_deleted_node_drops_only_its_section() -> void:
	var spliced: Dictionary = _splice.splice(_original(), _saved([], []), {})

	var expected: String = _original().replace(
		'[node name="Box" type="Node2D" parent="."]\nvisible = false\nposition = Vector2(1, 2)\n\n',
		""
	)
	assert_eq(spliced, {"text": expected}, "the deleted node's section and its blank line go")


func test_a_new_ext_resource_is_added_after_the_last() -> void:
	var box: Array = _saved_box(['script = ExtResource("3_klmno")'])

	var spliced: Dictionary = _splice.splice(_original(), _saved([BOX_SCRIPT_EXT], box), {})

	var expected: String = (
		_original()
		. replace("load_steps=3", "load_steps=4")
		. replace(HOLDER_EXT + "\n", HOLDER_EXT + "\n" + BOX_SCRIPT_EXT + "\n")
		. replace(
			'[node name="Box" type="Node2D" parent="."]\nvisible = false\nposition = Vector2(1, 2)\n',
			(
				BOX[0]
				+ '\nposition = Vector2(1, 2)\nvisible = false\nscript = ExtResource("3_klmno")\n'
			)
		)
	)
	assert_eq(spliced, {"text": expected}, "the script's ext_resource follows the last one")


func test_renumbered_ids_map_back_to_the_originals() -> void:
	var saved: String = _saved([], _saved_box([])).replace(
		'unique_id=22 instance=ExtResource("1_abcde")]\n',
		'unique_id=22 instance=ExtResource("1_abcde")]\nposition = Vector2(7, 8)\n'
	)

	var spliced: Dictionary = _splice.splice(_original(), saved, {})

	var expected: String = _original().replace(
		'[node name="Boss" parent="." instance=ExtResource("1")]\n',
		BOSS[0] + "\nposition = Vector2(7, 8)\n"
	)
	assert_eq(spliced, {"text": expected}, "the changed node refers to the original's ext id")


func test_a_sub_resource_is_matched_by_content() -> void:
	var original: String = _text(
		[
			"[gd_scene load_steps=2 format=3]",
			"",
			'[sub_resource type="RectangleShape2D" id="1"]',
			"size = Vector2(4, 4)",
			"",
			'[node name="Body" type="StaticBody2D"]',
			"",
			'[node name="Shape" type="CollisionShape2D" parent="."]',
			'shape = SubResource("1")',
			"position = Vector2(1, 1)",
		]
	)
	var saved: String = _text(
		[
			"[gd_scene format=3]",
			"",
			'[sub_resource type="RectangleShape2D" id="RectangleShape2D_ab12c"]',
			"size = Vector2(4, 4)",
			"",
			'[node name="Body" type="StaticBody2D" unique_id=1]',
			"",
			'[node name="Shape" type="CollisionShape2D" parent="." unique_id=2]',
			"position = Vector2(2, 2)",
			'shape = SubResource("RectangleShape2D_ab12c")',
		]
	)

	var spliced: Dictionary = _splice.splice(original, saved, {})

	var expected: String = original.replace(
		(
			'[node name="Shape" type="CollisionShape2D" parent="."]\nshape = SubResource("1")\n'
			+ "position = Vector2(1, 1)\n"
		),
		(
			'[node name="Shape" type="CollisionShape2D" parent="."]\n'
			+ 'position = Vector2(2, 2)\nshape = SubResource("1")\n'
		)
	)
	assert_eq(spliced, {"text": expected}, "the sub_resource is kept and referred to by its id")


func test_an_added_connection_adds_only_its_section() -> void:
	var saved: String = _saved([], _saved_box([])) + "\n" + CONNECTION + "\n"

	var spliced: Dictionary = _splice.splice(_original(), saved, {})

	assert_eq(spliced, {"text": _original() + "\n" + CONNECTION + "\n"}, "the connection is added")


func test_a_header_without_load_steps_stays_without() -> void:
	var original: String = _original().replace("load_steps=3 ", "")
	var box: Array = _saved_box(['script = ExtResource("3_klmno")'])

	var spliced: Dictionary = _splice.splice(original, _saved([BOX_SCRIPT_EXT], box), {})

	assert_true(spliced.has("text"), "the edit splices")
	var header: String = str(spliced.get("text", "")).get_slice("\n", 0)
	assert_eq(header, '[gd_scene format=3 uid="uid://bplevel00000a"]', "no load_steps is added")


func test_a_duplicate_key_falls_back() -> void:
	var original: String = _original() + '\n[node name="Box" type="Node2D" parent="."]\n'

	var spliced: Dictionary = _splice.splice(original, _saved([], _saved_box([])), {})

	assert_eq(
		spliced,
		{"fallback": "two sections have the key node parent=. name=Box"},
		"two nodes with one parent and name cannot be told apart"
	)


func test_an_unknown_id_falls_back() -> void:
	var original: String = _original().replace('ExtResource("2")', 'ExtResource("9")')

	var spliced: Dictionary = _splice.splice(original, _saved([], _saved_box([])), {})

	assert_eq(
		spliced,
		{"fallback": 'ExtResource("9") names no ext_resource'},
		"a reference to no section cannot be compared"
	)


func test_a_colliding_new_id_falls_back() -> void:
	var new_ext: String = '[ext_resource type="Script" path="res://box.gd" id="1"]'
	var box: Array = _saved_box(['script = ExtResource("1")'])

	var spliced: Dictionary = _splice.splice(_original(), _saved([new_ext], box), {})

	assert_eq(
		spliced,
		{"fallback": 'the new ext_resource\'s id "1" is already used in the file'},
		"a new resource cannot take an id the file already gives another"
	)


func test_the_self_check_falls_back_when_an_edit_would_be_lost() -> void:
	var changed: Array = [SAVED_BOX, "position = Vector2(5, 6)", "visible = false"]

	var lost: String = _splice.self_check(_original(), _saved([], changed))
	var kept: String = _splice.self_check(_original(), _saved([], _saved_box([])))

	assert_eq(
		lost,
		"the spliced text changed the section node parent=. name=Box",
		"a text that does not hold the saved change fails the check"
	)
	assert_eq(kept, "", "a text that reads as the save passes")


func test_identical_sub_resources_splice_without_falling_back() -> void:
	var spliced: Dictionary = _splice.splice(_shapes(), _saved_shapes("Vector2(2, 2)", false), {})

	var expected: String = _shapes().replace(
		(
			'[node name="B" type="CollisionShape2D" parent="."]\nshape = SubResource("2")\n'
			+ "position = Vector2(1, 1)\n"
		),
		(
			'[node name="B" type="CollisionShape2D" parent="."]\n'
			+ 'position = Vector2(2, 2)\nshape = SubResource("2")\n'
		)
	)
	assert_eq(spliced, {"text": expected}, "both equal shapes keep their ids; only B changes")


func test_an_added_identical_sub_resource_is_added() -> void:
	var spliced: Dictionary = _splice.splice(_shapes(), _saved_shapes("Vector2(1, 1)", true), {})

	var expected: String = (
		_shapes().replace("load_steps=3", "load_steps=4").replace(
			'[node name="Body"',
			(
				'[sub_resource type="RectangleShape2D" id="RectangleShape2D_ccccc"]\n'
				+ 'size = Vector2(4, 4)\n\n[node name="Body"'
			)
		)
		+ '\n[node name="C" type="CollisionShape2D" parent="." unique_id=4]\n'
		+ 'shape = SubResource("RectangleShape2D_ccccc")\n'
	)
	assert_eq(spliced, {"text": expected}, "the third equal shape and its node are added")


func test_a_reordered_node_takes_its_saved_place() -> void:
	var saved: String = _nodes_text(
		SAVED_HEAD, [SAVED_LEVEL, SAVED_HOLDER, SAVED_BOSS, _saved_box([])]
	)

	var spliced: Dictionary = _splice.splice(_original(), saved, {})

	var expected: String = _nodes_text(ORIGINAL_HEAD, [LEVEL, HOLDER, BOSS, BOX])
	assert_eq(spliced, {"text": expected}, "Holder moves first, every node keeping its own text")


func test_a_move_and_an_add_splice_in_the_saved_order() -> void:
	var marker: Array = [MARKER, "position = Vector2(3, 4)"]
	var saved: String = _nodes_text(
		SAVED_HEAD, [SAVED_LEVEL, SAVED_HOLDER, SAVED_BOSS, _saved_box([]), marker]
	)

	var spliced: Dictionary = _splice.splice(_original(), saved, {})

	var expected: String = _nodes_text(ORIGINAL_HEAD, [LEVEL, HOLDER, BOSS, BOX, marker])
	assert_eq(spliced, {"text": expected}, "the moved node and the new one take their saved places")


func test_a_reparented_node_moves_to_its_new_parent() -> void:
	var moved_box: Array = [
		'[node name="Box" type="Node2D" parent="Holder" unique_id=33]',
		"position = Vector2(1, 2)",
		"visible = false",
	]
	var saved: String = _nodes_text(SAVED_HEAD, [SAVED_LEVEL, SAVED_BOSS, SAVED_HOLDER, moved_box])

	var spliced: Dictionary = _splice.splice(_original(), saved, {})

	var expected: String = _nodes_text(ORIGINAL_HEAD, [LEVEL, BOSS, HOLDER, moved_box])
	assert_eq(spliced, {"text": expected}, "Box leaves its old place and follows its new parent")


func test_self_check_falls_back_on_a_lost_order() -> void:
	var swapped: String = _nodes_text(ORIGINAL_HEAD, [LEVEL, BOSS, HOLDER, BOX])

	var lost: String = _splice.self_check(_original(), swapped)
	var kept: String = _splice.self_check(swapped, swapped)

	assert_eq(
		lost,
		"the spliced text put the nodes in another order than the save",
		"a text with the nodes in another order fails the check"
	)
	assert_eq(kept, "", "the same order passes")


func test_self_check_falls_back_when_two_nodes_share_a_unique_id() -> void:
	var box: String = '[node name="Box" type="Node2D" parent="." unique_id=33]'
	var holder: String = '[node name="Holder" type="Node2D" parent="." unique_id=33]'
	var spliced: String = _text(["[gd_scene format=3]", "", box, "", holder])
	var saved: String = _text(
		[
			"[gd_scene format=3]",
			"",
			box,
			"",
			'[node name="Holder" type="Node2D" parent="." unique_id=44]',
		]
	)

	var failure: String = _splice.self_check(spliced, saved)

	assert_eq(
		failure,
		"the spliced text gave two nodes the unique_id 33",
		"a text that gives two nodes one unique_id fails the check",
	)


func test_self_check_passes_distinct_and_absent_unique_ids() -> void:
	var spliced: String = _text(
		[
			"[gd_scene format=3]",
			"",
			'[node name="Box" type="Node2D" parent="." unique_id=33]',
			"",
			'[node name="Holder" type="Node2D" parent="."]',
			"",
			'[node name="Marker" type="Sprite2D" parent="Box" unique_id=44]',
		]
	)
	var saved: String = _text(
		[
			"[gd_scene format=3]",
			"",
			'[node name="Box" type="Node2D" parent="." unique_id=33]',
			"",
			'[node name="Holder" type="Node2D" parent="." unique_id=55]',
			"",
			'[node name="Marker" type="Sprite2D" parent="Box" unique_id=44]',
		]
	)

	var failure: String = _splice.self_check(spliced, saved)

	assert_eq(failure, "", "distinct ids and a node without one pass")


func test_a_carried_node_keyed_through_the_map_keeps_its_lines() -> void:
	var spliced: Dictionary = _splice.splice(_rig_original(), _rig_saved(RIG_SAME), RIG_MAP)

	assert_eq(spliced, {"text": _rig_moved()}, "only the tag line's parent= and the from= change")


func test_a_carried_node_keeps_its_line_endings() -> void:
	var original: String = _rig_original().replace("\n", "\r\n")

	var spliced: Dictionary = _splice.splice(original, _rig_saved(RIG_SAME), RIG_MAP)

	assert_eq(spliced, {"text": _rig_moved().replace("\n", "\r\n")}, "a CRLF file stays CRLF")


func test_a_carried_node_takes_only_its_changed_lines() -> void:
	var arm: Array = [
		"position = Vector2(5, 0)", 'remote_path = NodePath("../Hand")', "z_index = 2"
	]

	var spliced: Dictionary = _splice.splice(_rig_original(), _rig_saved(arm), RIG_MAP)

	var expected: String = _rig_moved().replace(
		'update_rotation = false\nremote_path = NodePath("../../Hand")\nposition = Vector2(5, 0)\n',
		'remote_path = NodePath("../Hand")\nposition = Vector2(5, 0)\nz_index = 2\n'
	)
	assert_eq(
		spliced,
		{"text": expected},
		"a changed line in place, a line saved dropped left out, a new line appended"
	)


func test_a_new_node_at_the_path_a_carried_node_left_is_new() -> void:
	var fresh: String = '[node name="Arm" type="Node2D" parent="From" unique_id=5]'
	var saved: String = _rig_saved(RIG_SAME).replace(
		'[node name="Arm" type="RemoteTransform2D"',
		fresh + '\n\n[node name="Arm" type="RemoteTransform2D"'
	)

	var spliced: Dictionary = _splice.splice(_rig_original(), saved, RIG_MAP)

	var expected: String = _rig_moved().replace(
		'[node name="From" type="Node2D" parent="."]\n\n',
		'[node name="From" type="Node2D" parent="."]\n\n' + fresh + "\n\n"
	)
	assert_eq(spliced, {"text": expected}, "the new node is added, the carried one keeps its lines")
	assert_eq(_splice.self_check(expected, saved), "", "the spliced text reads as saved")


func test_a_carried_nodes_new_lines_go_before_and_after_its_script_as_godot_writes_them() -> void:
	var original: String = _text(
		[
			RIG_HEADER,
			"",
			'[ext_resource type="Script" path="res://arm.gd" id="1"]',
			"",
			'[node name="Rig" type="Node2D"]',
			"",
			'[node name="From" type="Node2D" parent="."]',
			"",
			'[node name="Arm" type="Node2D" parent="From"]',
			"z_index = 2",
			'script = ExtResource("1")',
			"speed = 3",
		]
	)
	var saved: String = _text(
		[
			RIG_HEADER,
			"",
			'[ext_resource type="Script" path="res://arm.gd" id="1_abcde"]',
			"",
			'[node name="Rig" type="Node2D" unique_id=1]',
			"",
			'[node name="From" type="Node2D" parent="." unique_id=2]',
			"",
			'[node name="Arm" type="Node2D" parent="." unique_id=3]',
			"z_index = 2",
			"position = Vector2(5, 0)",
			'script = ExtResource("1_abcde")',
			"speed = 3",
			"range = 9",
		]
	)

	var spliced: Dictionary = _splice.splice(original, saved, RIG_MAP)

	var expected: String = original.replace('parent="From"]', 'parent="."]').replace(
		"z_index = 2\n", "z_index = 2\nposition = Vector2(5, 0)\n"
	)
	assert_eq(
		spliced,
		{"text": expected + "range = 9\n"},
		"the new engine property before script =, the new member after it"
	)


func test_a_path_is_displaced_at_or_under_a_carried_nodes_new_path_unless_carried() -> void:
	var renames: Dictionary = {"A": "B/A", "B/A": "C"}
	var sources: Dictionary = _splice.sources_of(renames)

	var displaced := func(path: String) -> bool: return _splice.is_displaced(path, renames, sources)

	assert_true(not displaced.call("B/A"), "a carried node's own source path, though one took it")
	assert_true(displaced.call("C"), "the path a carried node took")
	assert_true(displaced.call("B/A/K"), "a path under one a carried node took")
	assert_true(not displaced.call("B/AB"), "a sibling whose name begins like that path")


func test_a_carried_nodes_new_lines_side_by_side_keep_their_saved_order() -> void:
	var hand: String = 'remote_path = NodePath("../../Hand")'
	var arm: Array = [
		hand,
		"visible = false",
		"z_index = 2",
		"position = Vector2(5, 0)",
		"update_rotation = false"
	]

	var spliced: Dictionary = _splice.splice(_rig_original(), _rig_saved(arm), RIG_MAP)

	var expected: String = _rig_moved().replace(
		hand + "\n", hand + "\nvisible = false\nz_index = 2\n"
	)
	assert_eq(spliced, {"text": expected}, "both after the line before them in saved, in order")


func test_a_carried_nodes_new_first_line_goes_right_after_its_tag_line() -> void:
	var arm: Array = ["z_index = 2"] + RIG_SAME

	var spliced: Dictionary = _splice.splice(_rig_original(), _rig_saved(arm), RIG_MAP)

	var expected: String = _rig_moved().replace(
		'parent="."]\nupdate_rotation', 'parent="."]\nz_index = 2\nupdate_rotation'
	)
	assert_eq(spliced, {"text": expected}, "the first line saved has stays first")


func test_an_edit_beside_a_multi_line_object_value_changes_only_its_own_node() -> void:
	var original: String = LABEL_HEAD + LABEL + OBJECT_48 + AFTER
	var saved: String = original.replace("Vector2(3, 4)", "Vector2(30, 40)")

	assert_eq(_splice.splice(original, saved, {}), {"text": saved}, "only After changes")


func test_an_object_value_4_7_wrote_on_one_line_stays_when_4_8_saves_it_over_several() -> void:
	var original: String = LABEL_HEAD + LABEL + OBJECT_47 + AFTER
	var saved: String = (LABEL_HEAD + LABEL + OBJECT_48 + AFTER).replace("(3, 4)", "(30, 40)")
	var expected: String = original.replace("(3, 4)", "(30, 40)")

	assert_eq(_splice.splice(original, saved, {}), {"text": expected}, "Holder keeps its lines")
	assert_eq(
		_splice.splice(original.replace("\n", "\r\n"), saved, {}),
		{"text": expected.replace("\n", "\r\n")},
		"and in a CRLF file"
	)


func test_a_connection_whose_binds_4_8_writes_over_several_lines_stays() -> void:
	var tag: String = '\n[connection signal="ready" from="After" to="." method="m" binds= [%s]]\n'
	var one: String = 'Object(RefCounted,"script":null)\n'
	var several: String = 'Object(RefCounted,\n"script": null\n)'
	var before: String = LABEL_HEAD + LABEL + AFTER

	var spliced: Dictionary = _splice.splice(before + tag % one, before + tag % several, {})

	assert_eq(spliced, {"text": before + tag % one}, "the connection is the same one")


func test_a_tag_like_line_in_a_string_opens_no_section() -> void:
	var text: String = 'text = "a\n[node ]\nb\n[node ]\nc"\n'
	var original: String = LABEL_HEAD + LABEL + text + AFTER
	var saved: String = original.replace("(3, 4)", "(30, 40)")

	assert_eq(_splice.splice(original, saved, {}), {"text": saved}, "the text is one value")


func test_a_text_whose_property_like_lines_swap_takes_the_saved_text() -> void:
	var original: String = LABEL_HEAD + LABEL + SWAP_TEXT + AFTER
	var saved: String = LABEL_HEAD + LABEL + SWAPPED_TEXT + AFTER

	assert_eq(_splice.splice(original, saved, {}), {"text": saved}, "the edit is kept")
	assert_eq(
		_splice.splice(original.replace("\n", "\r\n"), saved, {}),
		{"text": saved.replace("\n", "\r\n")},
		"and in a CRLF file"
	)


func test_a_carried_nodes_property_like_text_line_stays_in_its_text() -> void:
	var body: String = 'position = Vector2(1, 2)\ntext = "a\nposition = 9\nb"\n'
	var original: String = LABEL_HEAD + LABEL + body + AFTER
	var moved: String = LABEL.replace('parent="."', 'parent="After"') + body
	var saved: String = LABEL_HEAD + AFTER.substr(1) + "\n" + moved

	var spliced: Dictionary = _splice.splice(original, saved, {"Holder": "After/Holder"})

	assert_true(not spliced.has("fallback"), "no fallback: %s" % spliced.get("fallback", ""))


func test_a_text_whose_white_space_changes_takes_the_saved_text() -> void:
	var original: String = LABEL_HEAD + LABEL + 'text = "a\n  b\nc"\n' + AFTER
	var saved: String = original.replace("  b", " b")

	assert_eq(_splice.splice(original, saved, {}), {"text": saved}, "a string's spaces count")


func test_a_value_spaced_another_way_keeps_the_originals_line() -> void:
	var original: String = LABEL_HEAD + LABEL + "position = Vector2(1,2)\n" + AFTER
	var saved: String = original.replace("(1,2)", "(1, 2)")

	assert_eq(_splice.splice(original, saved, {}), {"text": original}, "spaces outside strings")


func test_an_array_over_several_lines_is_one_property() -> void:
	var list: String = 'metadata/list = [\n"a",\n["x\n\\"a\\" = 5\nb = 1\na = 2\nc = 0"]\n]\n'
	var original: String = LABEL_HEAD + LABEL + list + "z_index = 1\n" + AFTER
	var swapped: String = original.replace("b = 1\na = 2", "a = 2\nb = 1")
	var reordered: String = LABEL_HEAD + LABEL + "z_index = 1\n" + list + AFTER

	assert_eq(_splice.splice(original, swapped, {}), {"text": swapped}, "its inner lines swapped")
	assert_eq(_splice.splice(original, reordered, {}), {"text": original}, "moved as a whole")


func test_a_value_does_not_run_into_a_next_name_that_starts_with_a_digit() -> void:
	var original: String = LABEL_HEAD + LABEL + "1:0/0/z_index = 1\n12:0/0 = 0\n" + AFTER
	var saved: String = LABEL_HEAD + LABEL + "1:0/0/z_index = 11\n2:0/0 = 0\n" + AFTER

	assert_eq(_splice.splice(original, saved, {}), {"text": saved}, "the edit is kept")


func test_digit_named_properties_in_another_order_keep_the_originals_lines() -> void:
	var original: String = LABEL_HEAD + LABEL + "2:0/0 = 0\n1:0/0 = 0\n" + AFTER
	var saved: String = LABEL_HEAD + LABEL + "1:0/0 = 0\n2:0/0 = 0\n" + AFTER

	assert_eq(_splice.splice(original, saved, {}), {"text": original}, "order alone is no change")


func test_quoted_names_open_properties_of_their_own() -> void:
	var original: String = LABEL_HEAD + LABEL + '"my prop" = 1\n"a=b" = 2\n' + AFTER
	var saved: String = LABEL_HEAD + LABEL + '"a=b" = 2\n"my prop" = 1\n' + AFTER

	assert_eq(_splice.splice(original, saved, {}), {"text": original}, "order alone is no change")


func test_a_carried_node_keeps_its_digit_named_and_quoted_lines() -> void:
	var at: String = "position = Vector2(5, 0)\n"
	var lines: String = at + '"a=c" = 2\n1:0/0 = 0\n"a=b" = 1\n'
	var arm: Array = RIG_SAME + ["1:0/0 = 0", '"a=b" = 1', '"a=c" = 2']

	var spliced: Dictionary = _splice.splice(
		_rig_original().replace(at, lines), _rig_saved(arm), RIG_MAP
	)

	assert_eq(spliced, {"text": _rig_moved().replace(at, lines)}, "each line in its own place")


func test_a_digit_name_like_line_in_a_value_opens_no_property() -> void:
	var object: String = 'metadata/o = Object(RefCounted,\n"t": "a\n2:0/0 = 1\n1:0/0 = 2\nb"\n)\n'
	var original: String = LABEL_HEAD + LABEL + object + "1:0/0 = 0\n" + AFTER
	var swapped: String = original.replace("2:0/0 = 1\n1:0/0 = 2", "1:0/0 = 2\n2:0/0 = 1")
	var reordered: String = LABEL_HEAD + LABEL + "1:0/0 = 0\n" + object + AFTER

	assert_eq(_splice.splice(original, swapped, {}), {"text": swapped}, "its inner lines swapped")
	assert_eq(_splice.splice(original, reordered, {}), {"text": original}, "moved as a whole")


func test_the_mask_hides_a_strings_text() -> void:
	var text: String = 'a = "q\\"[\n;=\\\\"]\nb = 1'
	var mask: String = _splice.mask_of(text)

	assert_eq(mask.length(), text.length(), "a position in the mask is one in the text")
	assert_eq(mask, 'a = "xxxxxxxxx"]\nb = 1', "both escapes, the line break, bracket and ;")


func test_the_mask_hides_a_comments_quote() -> void:
	var text: String = 'a = 1 ; an "odd [\nb = "z=[" ]'
	var mask: String = _splice.mask_of(text)

	assert_eq(mask.length(), text.length(), "a position in the mask is one in the text")
	assert_eq(mask, 'a = 1 ;xxxxxxxxxx\nb = "xxx" ]', "the next line's string is its own")


func test_the_mask_keeps_what_follows_an_unclosed_quote() -> void:
	var text: String = 'a = "z"\nb = "open [1\nc = 2'
	var mask: String = _splice.mask_of(text)

	assert_eq(mask.length(), text.length(), "a position in the mask is one in the text")
	assert_eq(mask, 'a = "x"\nb = "open [1\nc = 2', "only the closed string is hidden")


## head's lines, then each node's lines, a blank line before each.
func _nodes_text(head: Array, nodes: Array) -> String:
	var lines: Array = head.duplicate()
	for node: Array in nodes:
		lines += [""] + node
	return _text(lines)


## A body with two collision shapes, A and B, whose rectangles are equal.
func _shapes() -> String:
	return _text(
		[
			"[gd_scene load_steps=3 format=3]",
			"",
			'[sub_resource type="RectangleShape2D" id="1"]',
			"size = Vector2(4, 4)",
			"",
			'[sub_resource type="RectangleShape2D" id="2"]',
			"size = Vector2(4, 4)",
			"",
			'[node name="Body" type="StaticBody2D"]',
			"",
			'[node name="A" type="CollisionShape2D" parent="."]',
			'shape = SubResource("1")',
			"",
			'[node name="B" type="CollisionShape2D" parent="."]',
			'shape = SubResource("2")',
			"position = Vector2(1, 1)",
		]
	)


## _shapes as Godot 4.7 saves it, with B at b_position, and with a third equal shape on a new node C
## when third.
func _saved_shapes(b_position: String, third: bool) -> String:
	var lines: Array = ["[gd_scene format=3]", ""]
	for id: String in ["aaaaa", "bbbbb", "ccccc"] if third else ["aaaaa", "bbbbb"]:
		lines += ['[sub_resource type="RectangleShape2D" id="RectangleShape2D_%s"]' % id]
		lines += ["size = Vector2(4, 4)", ""]
	lines += ['[node name="Body" type="StaticBody2D" unique_id=1]', ""]
	lines += ['[node name="A" type="CollisionShape2D" parent="." unique_id=2]']
	lines += ['shape = SubResource("RectangleShape2D_aaaaa")', ""]
	lines += ['[node name="B" type="CollisionShape2D" parent="." unique_id=3]']
	lines += ["position = " + b_position, 'shape = SubResource("RectangleShape2D_bbbbb")']
	if third:
		lines += ["", '[node name="C" type="CollisionShape2D" parent="." unique_id=4]']
		lines += ['shape = SubResource("RectangleShape2D_ccccc")']
	return _text(lines)


## An ActionPanel-shaped scene with no resources: Layout holding Top (holding Tabs, a TabBar) and
## Bottom. id_format is "" for a file with no unique_id, or " unique_id=%d" for each node's id as
## Godot 4.7 saves it, numbered from 1 in file order.
func _panel(id_format: String) -> String:
	var nodes: Array = [
		['name="ActionPanel" type="Control"', "layout_mode = 3", "anchors_preset = 0"],
		['name="Layout" type="VBoxContainer" parent="."', "layout_mode = 0"],
		['name="Top" type="HBoxContainer" parent="Layout"', "layout_mode = 2"],
		['name="Tabs" type="TabBar" parent="Layout/Top"', "layout_mode = 2"],
		['name="Bottom" type="HBoxContainer" parent="Layout"', "layout_mode = 2"],
	]
	var header: String = '[gd_scene format=3 uid="uid://bppanel00000a"]'
	var lines: Array = [header]
	for index in nodes.size():
		var id: String = id_format % (index + 1) if not id_format.is_empty() else ""
		lines += ["", "[node %s%s]" % [nodes[index][0], id]] + nodes[index].slice(1)
	return _text(lines)


func _original() -> String:
	return _text(
		[
			ORIGINAL_HEADER,
			"",
			ENEMY_EXT,
			HOLDER_EXT,
			"",
			'[node name="Level" type="Node2D"]',
			"",
			'[node name="Boss" parent="." instance=ExtResource("1")]',
			"",
			'[node name="Box" type="Node2D" parent="."]',
			"visible = false",
			"position = Vector2(1, 2)",
			"",
			'[node name="Holder" type="Node2D" parent="."]',
			'script = ExtResource("2")',
		]
	)


## The original as Godot 4.7 saves it, with new_exts after its ext_resources and box (the Box
## section's lines, none to leave it out) between Boss and Holder.
func _saved(new_exts: Array, box: Array) -> String:
	var lines: Array = [SAVED_HEADER, "", SAVED_ENEMY_EXT, SAVED_HOLDER_EXT] + new_exts
	lines += ["", '[node name="Level" type="Node2D" unique_id=11]', ""]
	lines += ['[node name="Boss" parent="." unique_id=22 instance=ExtResource("1_abcde")]', ""]
	if not box.is_empty():
		lines += box + [""]
	lines += ['[node name="Holder" type="Node2D" parent="." unique_id=44]']
	lines += ['script = ExtResource("2_fghij")']
	return _text(lines)


## The Box section as Godot 4.7 saves it, its properties reordered, then extra lines.
func _saved_box(extra: Array) -> Array:
	return [SAVED_BOX, "position = Vector2(1, 2)", "visible = false"] + extra


func _text(lines: Array) -> String:
	return "\n".join(PackedStringArray(lines)) + "\n"


## Rig holding Hand, From with Arm (a RemoteTransform2D whose lines are not in the pack's order)
## and a connection from Arm, as a hand-written file has it before Arm moves to the root.
func _rig_original() -> String:
	return _text(
		[
			RIG_HEADER,
			"",
			'[node name="Rig" type="Node2D"]',
			"",
			'[node name="Hand" type="Node2D" parent="."]',
			"",
			'[node name="From" type="Node2D" parent="."]',
			"",
			'[node name="Arm" type="RemoteTransform2D" parent="From"]',
			"update_rotation = false",
			'remote_path = NodePath("../../Hand")',
			"position = Vector2(5, 0)",
			"",
			'[connection signal="ready" from="From/Arm" to="Hand" method="hide"]',
		]
	)


## _rig_original with Arm at the root: only its tag line's parent= and the connection's from=.
func _rig_moved() -> String:
	return _rig_original().replace('parent="From"]', 'parent="."]').replace(
		'from="From/Arm"', 'from="Arm"'
	)


## The rig as Godot saves it once Arm is at the root, Arm's property lines being arm.
func _rig_saved(arm: Array) -> String:
	var lines: Array = [
		RIG_HEADER,
		"",
		'[node name="Rig" type="Node2D" unique_id=1]',
		"",
		'[node name="Hand" type="Node2D" parent="." unique_id=2]',
		"",
		'[node name="From" type="Node2D" parent="." unique_id=3]',
		"",
		'[node name="Arm" type="RemoteTransform2D" parent="." unique_id=4]',
	]
	lines.append_array(arm)
	lines.append_array(["", '[connection signal="ready" from="Arm" to="Hand" method="hide"]'])
	return _text(lines)


func test_a_name_that_starts_with_a_bracket_opens_a_property() -> void:
	var original: String = LABEL_HEAD + LABEL + "(x = 1\n12 = {}\n"
	var saved: String = LABEL_HEAD + LABEL + "(x = 11\n2 = {}\n"

	assert_eq(_splice.splice(original, saved, {}), {"text": saved}, "the edit is kept")
