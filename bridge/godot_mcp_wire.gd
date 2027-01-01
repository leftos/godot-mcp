@tool
extends RefCounted
## The frames on the wire, a 4-byte big-endian length followed by UTF-8 JSON: the payload a
## message is sent as, and the length a header announces. Static functions called on the script
## itself.

const HEADER_BYTES := 4
const MAX_FRAME_BYTES := 16 * 1024 * 1024
## Why a reply is not sent, its size and then the limit filled in.
const REPLY_TOO_LARGE := (
	"the reply is %d bytes, over the %d one bridge frame holds, so it was not sent and the game "
	+ "runs on; ask for less: a smaller subtree or range, fewer nodes, or named properties"
)


## The payload length the header at the start of buffer announces; buffer holds a whole header.
static func frame_length(buffer: PackedByteArray) -> int:
	return (buffer[0] << 24) | (buffer[1] << 16) | (buffer[2] << 8) | buffer[3]


## The bytes stream has ready to read now, none when it has none or the read fails.
static func received(stream: StreamPeerTCP) -> PackedByteArray:
	var available: int = stream.get_available_bytes()
	if available > 0:
		var chunk: Array = stream.get_partial_data(available)
		if chunk[0] == OK:
			return chunk[1]
	return PackedByteArray()


## The bytes to send message as: its JSON. When that is over one frame, a message with an id
## becomes an error reply to the same request and any other is not sent (empty).
static func payload_of(message: Dictionary) -> PackedByteArray:
	var payload: PackedByteArray = JSON.stringify(message).to_utf8_buffer()
	if payload.size() <= MAX_FRAME_BYTES:
		return payload
	if not message.has("id"):
		return PackedByteArray()
	var refusal: Dictionary = {
		"id": message["id"],
		"ok": false,
		"error": REPLY_TOO_LARGE % [payload.size(), MAX_FRAME_BYTES],
		"frames": message["frames"],
	}
	return JSON.stringify(refusal).to_utf8_buffer()
