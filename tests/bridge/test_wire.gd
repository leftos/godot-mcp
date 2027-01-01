extends "res://gd_test.gd"
## The frames on the wire (bridge/godot_mcp_wire.gd): the payload a message is sent as, and the
## error reply a reply too large for one frame turns into.

var _wire: GDScript = load_bridge_script("godot_mcp_wire.gd")


func test_a_small_message_is_sent_as_its_json() -> void:
	var message: Dictionary = {"id": 7, "ok": true, "result": {"a": "é"}, "frames": [1, 2]}
	var expected: PackedByteArray = JSON.stringify(message).to_utf8_buffer()
	assert_eq(_wire.payload_of(message), expected, "unchanged")


func test_a_reply_exactly_at_the_limit_is_sent_unchanged() -> void:
	var payload: PackedByteArray = _wire.payload_of(_reply_of_size(_wire.MAX_FRAME_BYTES))
	assert_eq(payload.size(), _wire.MAX_FRAME_BYTES, "its whole size")
	var sent: Dictionary = JSON.parse_string(payload.get_string_from_utf8())
	assert_eq(sent["ok"], true, "still the reply")


func test_a_reply_one_byte_over_the_limit_becomes_an_error_reply() -> void:
	var size: int = _wire.MAX_FRAME_BYTES + 1
	var payload: PackedByteArray = _wire.payload_of(_reply_of_size(size))
	var sent: Dictionary = JSON.parse_string(payload.get_string_from_utf8())
	assert_eq(int(sent.get("id", -1)), 7, "the request's id")
	assert_eq(sent.get("ok"), false, "an error reply")
	assert_eq(
		sent.get("error"),
		(
			"the reply is %d bytes, over the %d one bridge frame holds, " % [size, size - 1]
			+ "so it was not sent and the game runs on; ask for less: a smaller subtree or range, "
			+ "fewer nodes, or named properties"
		),
		"why"
	)
	assert_eq(JSON.stringify(sent.get("frames")), JSON.stringify([3.0, 4.0]), "the reply's frames")
	assert_true(not sent.has("result"), "without the result")


func test_an_oversized_frame_without_an_id_is_not_sent() -> void:
	var message: Dictionary = {"type": "errors", "entries": ["a".repeat(_wire.MAX_FRAME_BYTES)]}
	assert_eq(_wire.payload_of(message).size(), 0, "nothing to write")


## A reply to request 7 whose UTF-8 JSON is size bytes long.
func _reply_of_size(size: int) -> Dictionary:
	var reply: Dictionary = {"id": 7, "ok": true, "result": "", "frames": [3, 4]}
	var bare: int = JSON.stringify(reply).to_utf8_buffer().size()
	reply["result"] = "a".repeat(size - bare)
	return reply
