extends "res://scratch/scratch_probe.gd"
## A scene paced at 0.1 s whose last step, "arm", godot-mcp.json paces at 0.5 s: that step starts a
## 0.85 s game-time timer as it plays, which fires 0.35 s after its 0.5 s pace ends, its cut. The
## exit hold after the last step is measured in game time from that cut, and the bridge prints its
## end marker itself, so the error is the exit's whatever the server's latency; this pins that the
## wait after the last step is that step's own 0.5 s pace. Red with no failed step and the error in
## its exit; were the wait after the scene's 0.1 s instead, the game would be stopped long before
## the timer fires.

const FIRE_S := 0.85


func _init() -> void:
	add_step("note", func() -> void: set_note("noted"))
	add_step("arm", _arm)


func _arm() -> void:
	set_note("armed")
	get_tree().create_timer(FIRE_S).timeout.connect(_fire)


func _fire() -> void:
	push_error("error in the last step's pace after it")
