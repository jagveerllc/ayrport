# SPDX-License-Identifier: Apache-2.0
extends Node
## Ayrport game services v2 for Godot Web exports: cloud saves, preferences, scores, achievements, rooms, live events,
## and the loading and ready signals of Ayrport's player. Register this script as the autoload "Ayrport" (enabling the
## add-on does it). Every operation is awaited and returns a Dictionary: {"ok": true, "result": ...} or {"ok": false,
## "error": {"code": ..., "message": ...}}. Outside a Web export inside Ayrport each one answers the error
## "unavailable". The trusted player owns identity, authentication, HTTP and WebSockets; the game never sees a token.
## Contract and limits: docs/game-services.md.

## A live event another player (or this one) broadcast in the connected room: {roomId, playerId, data}.
signal multiplayer_message(data: Dictionary)
## The room's live connection closed: {roomId}. Read the room, then connect again.
signal multiplayer_disconnected(data: Dictionary)

## Project setting: false to call game_ready() yourself, when your game is playable. By default the add-on calls it
## once the main scene has drawn its first frame.
const AUTO_READY_SETTING := "ayrport/lifecycle/report_ready_automatically"

class PendingRequest:
	extends RefCounted
	signal done(response: Dictionary)

## Empty during normal play. Use this slug to select an in-project challenge.
var gamelet_slug := ""
var _bridge: JavaScriptObject
var _response_callback: JavaScriptObject
var _event_callback: JavaScriptObject
var _subscription: int = 0
var _sequence: int = 0
var _pending: Dictionary = {}
var _frames_before_ready: int = 2


func _ready() -> void:
	if OS.has_feature("web"):
		_bridge = JavaScriptBridge.get_interface("AyrportGodotV2")
		if _bridge != null:
			if _bridge.gamelet is String and not _bridge.gamelet.is_empty():
				gamelet_slug = _bridge.gamelet
				_bridge = null
				return
			# Retain callbacks for the full lifetime of the JavaScript subscription.
			_response_callback = JavaScriptBridge.create_callback(_on_response)
			_event_callback = JavaScriptBridge.create_callback(_on_event)
			_subscription = int(_bridge.subscribe(_event_callback))
	if ProjectSettings.get_setting(AUTO_READY_SETTING, true):
		get_tree().process_frame.connect(_count_frame_before_ready)


func _exit_tree() -> void:
	# A signal connection, not an await: if the autoload leaves the tree (or is freed) in its first frames, nothing
	# runs later on a node that is gone.
	if get_tree().process_frame.is_connected(_count_frame_before_ready):
		get_tree().process_frame.disconnect(_count_frame_before_ready)
	if _bridge != null and _subscription != 0:
		_bridge.unsubscribe(_subscription)


## Whether this is a Web export with the Ayrport SDK loaded (inside Ayrport or not).
func is_available() -> bool:
	return _bridge != null


## Loading progress from 0 to 1 for Ayrport's loading bar, for loading the game does after the engine started (the
## engine's own download is reported for you). Fire and forget.
func loading_progress(fraction: float) -> void:
	if _bridge != null:
		_bridge.loadingProgress(fraction)


## The game can be played now: ends Ayrport's loading bar and records the play's load time. Only the first call
## counts. Called for you after the first frame unless ayrport/lifecycle/report_ready_automatically is false.
func game_ready() -> void:
	if _bridge != null:
		_bridge.ready()


func capabilities() -> Dictionary:
	return await _request("capabilities")


func player() -> Dictionary:
	return await _request("getPlayer")


func load_preferences() -> Dictionary:
	return await _request("loadPreferences")


func update_preferences(patch: Dictionary) -> Dictionary:
	return await _request("updatePreferences", {"patch": patch})


func load_save(slot: String = "main") -> Dictionary:
	return await _request("loadSave", {"slot": slot})


## An empty expected_revision creates the slot; a revision from load_save or save replaces exactly that revision.
func save(slot: String, data: Variant, expected_revision: String = "", request_key: String = "") -> Dictionary:
	return await _request("save", {
		"slot": slot,
		"data": data,
		"expectedRevision": expected_revision if expected_revision != "" else null,
		"requestKey": request_key if request_key != "" else new_request_key(),
	})


func list_slots() -> Dictionary:
	return await _request("listSlots")


func delete_save(slot: String, expected_revision: String) -> Dictionary:
	return await _request("deleteSave", {"slot": slot, "expectedRevision": expected_revision})


func submit_score(board: String, score: int) -> Dictionary:
	return await _request("submitScore", {"board": board, "score": score})


func my_score(board: String) -> Dictionary:
	return await _request("myScore", {"board": board})


func leaderboard(board: String) -> Dictionary:
	return await _request("leaderboard", {"board": board})


## A score as its board reads, with no request (Ayrport.scores.format in JavaScript): pass the leaderboard answer
## (its "format" and "decimals"). integer reads 12,345; time takes milliseconds and reads 1:23.456; decimal reads
## the score over 10^decimals (1234 with 2 decimals reads 12.34).
@warning_ignore("integer_division")
static func format_score(score: float, board: Dictionary = {}) -> String:
	var whole := absi(int(score))
	var sign := "-" if score <= -1 else ""
	match str(board.get("format", "integer")):
		"time":
			var hours := whole / 3600000
			var rest := "%s.%s" % [str(whole / 1000 % 60).lpad(2, "0"), str(whole % 1000).lpad(3, "0")]
			if hours > 0:
				return "%s%s:%s:%s" % [sign, _grouped(hours), str(whole / 60000 % 60).lpad(2, "0"), rest]
			return "%s%d:%s" % [sign, whole / 60000 % 60, rest]
		"decimal":
			var decimals: Variant = board.get("decimals", 0)
			var places := clampi(int(decimals) if decimals is int or decimals is float else 0, 1, 4)
			var unit := int(pow(10, places))
			return "%s%s.%s" % [sign, _grouped(whole / unit), str(whole % unit).lpad(places, "0")]
	return sign + _grouped(whole)


static func _grouped(value: int) -> String:
	var digits := str(value)
	var grouped := ""
	while digits.length() > 3:
		grouped = "," + digits.right(3) + grouped
		digits = digits.left(digits.length() - 3)
	return digits + grouped


## Unlocks one of the game's achievements for the player, once: {id, name, unlockedAt, newlyUnlocked}.
func unlock_achievement(achievement: String) -> Dictionary:
	return await _request("unlockAchievement", {"achievement": achievement})


## The game's achievements with the player's unlocks: {achievements, unlocked, total}.
func list_achievements() -> Dictionary:
	return await _request("listAchievements")


func create_room() -> Dictionary:
	return await _request("createRoom")


func join_room(room_id: String) -> Dictionary:
	return await _request("joinRoom", {"roomId": room_id})


func read_room(room_id: String, after: int = 0) -> Dictionary:
	return await _request("readRoom", {"roomId": room_id, "after": after})


func send_message(room_id: String, data: Dictionary, request_id: String = "") -> Dictionary:
	return await _request("sendMessage", {
		"roomId": room_id,
		"data": data,
		"requestId": request_id if request_id != "" else new_request_key(),
	})


func leave_room(room_id: String) -> Dictionary:
	return await _request("leaveRoom", {"roomId": room_id})


## The room of the invitation link the player opened the game with, {roomId}, or null: join it.
func invitation() -> Dictionary:
	return await _request("getInvitation")


## Opens Ayrport's dialog with a link that opens this game and brings a friend into the room.
func invite_to_room(room_id: String) -> Dictionary:
	return await _request("inviteToRoom", {"roomId": room_id})


func connect_realtime(room_id: String) -> Dictionary:
	return await _request("realtimeConnect", {"roomId": room_id})


func broadcast(data: Dictionary) -> Dictionary:
	return await _request("realtimeSend", {"data": data})


func disconnect_realtime() -> Dictionary:
	return await _request("realtimeDisconnect")


func new_request_key() -> String:
	return Crypto.new().generate_random_bytes(16).hex_encode()


func _count_frame_before_ready() -> void:
	# Autoloads are ready before the main scene: after two frames it has been added, readied and drawn.
	_frames_before_ready -= 1
	if _frames_before_ready > 0:
		return
	get_tree().process_frame.disconnect(_count_frame_before_ready)
	game_ready()


func _request(method: String, payload: Dictionary = {}) -> Dictionary:
	if _bridge == null:
		return {"ok": false, "error": {"code": "unavailable", "message": "Open a Web export inside Ayrport to use game services."}}
	_sequence += 1
	var id := "godot_%s" % _sequence
	var ticket := PendingRequest.new()
	_pending[id] = ticket
	_bridge.request(id, method, JSON.stringify(payload), _response_callback)
	return await ticket.done


func _on_response(arguments: Array) -> void:
	if arguments.is_empty():
		return
	var response: Variant = JSON.parse_string(str(arguments[0]))
	if not response is Dictionary:
		return
	var id := str(response.get("id", ""))
	if not _pending.has(id):
		return
	var ticket: PendingRequest = _pending[id]
	_pending.erase(id)
	ticket.done.emit(response)


func _on_event(arguments: Array) -> void:
	if arguments.is_empty():
		return
	var event: Variant = JSON.parse_string(str(arguments[0]))
	if not event is Dictionary or not event.get("data") is Dictionary:
		return
	match event.get("event", ""):
		"multiplayer.message":
			multiplayer_message.emit(event.data)
		"multiplayer.disconnected":
			multiplayer_disconnected.emit(event.data)
