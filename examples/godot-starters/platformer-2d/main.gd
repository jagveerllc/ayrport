extends Node2D

const STAGES := [preload("harbor.gd"), preload("summit.gd")]
const Challenge := preload("challenge.gd")
const SPEED := 270.0
const GOLD := Color("#ffd377")
var stage := 0
var foot := Vector2.ZERO
var velocity := Vector2.ZERO
var motes: Array[Vector2] = []
var grace := 0.0
var jump_buffer := 0.0
var clock := 0.0
var pointers: Dictionary = {}
var finished := false


func _ready() -> void:
    begin(0)


func begin(index: int) -> void:
    stage = index
    finished = false
    motes.clear()
    var platforms: Array = STAGES[stage].LEDGES
    for i in range(1, platforms.size() - 1):
        motes.append(Vector2(platforms[i].get_center().x, platforms[i].position.y - 40.0))
    respawn()
    Challenge.emit(STAGES[stage].ID, "begin")


func respawn() -> void:
    foot = Vector2(80, 432)
    velocity = Vector2.ZERO
    grace = 0.1
    jump_buffer = 0.0
    pointers.clear()


func _input(event: InputEvent) -> void:
    if event.is_action_pressed("ui_accept") or event.is_action_pressed("ui_up"):
        jump_buffer = 0.16
    if event is InputEventScreenTouch:
        if event.pressed:
            if event.position.x > 640:
                jump_buffer = 0.16
            else:
                pointers[event.index] = -1 if event.position.x < 235 else 1
        else:
            pointers.erase(event.index)
    if finished and jump_buffer > 0:
        begin(0)


func _physics_process(delta: float) -> void:
    clock += delta
    queue_redraw()
    if finished:
        return
    var axis := Input.get_axis("ui_left", "ui_right")
    if not pointers.is_empty():
        axis = pointers.values()[0]
    velocity.x = move_toward(velocity.x, axis * SPEED, 2400 * delta)
    if jump_buffer > 0.0 and grace > 0.0:
        velocity.y = -588
        grace = 0
        jump_buffer = 0
        Challenge.emit(STAGES[stage].ID, "jump")
    jump_buffer -= delta
    grace -= delta
    var last_height := foot.y
    velocity.y += 1500.0 * delta
    foot += velocity * delta
    foot.x = clampf(foot.x, 14, 946)
    for platform: Rect2 in STAGES[stage].LEDGES:
        if foot.x < platform.position.x - 9 or foot.x > platform.end.x + 9:
            continue
        if last_height <= platform.position.y and foot.y >= platform.position.y:
            foot.y = platform.position.y
            velocity.y = 0
            grace = 0.1
    if foot.y > 560:
        respawn()
    for mote in motes.duplicate():
        if (foot - Vector2(0, 22)).distance_to(mote) < 43:
            motes.erase(mote)
    var goal := gate_position()
    if motes.is_empty() and foot.distance_to(goal) < 40:
        Challenge.emit(STAGES[stage].ID, "complete")
        if stage == STAGES.size() - 1:
            finished = true
        else:
            begin(stage + 1)


func gate_position() -> Vector2:
    return Vector2(897, STAGES[stage].LEDGES.back().position.y)


func label(pos: Vector2, text: String, size: int = 20) -> void:
    draw_string(ThemeDB.fallback_font, pos, text, HORIZONTAL_ALIGNMENT_LEFT, -1, size, Color.WHITE)


func _draw() -> void:
    for line in range(54):
        draw_rect(Rect2(0, line * 10, 960, 10), STAGES[stage].SKY.lerp(Color("#ff8052"), line / 53.0))
    draw_circle(Vector2(731, 162), 80, Color("#ffda8e"))
    for i in range(60):
        var height := 150 + sin(i * 0.27) * 41.0 + sin(i * 0.6) * 29.0
        draw_rect(Rect2(i * 16, 540 - height, 16, height), Color("#52255188"))
    for ledge: Rect2 in STAGES[stage].LEDGES:
        draw_rect(ledge, Color("#16203b"))
        draw_rect(Rect2(ledge.position, Vector2(ledge.size.x, 7)), Color("#50e0ca"))
    for mote in motes:
        var center := mote + Vector2(0, sin(clock * 3 + mote.x) * 5)
        draw_circle(center, 20, Color("#ffec8166"))
        draw_circle(center, 10, GOLD)
        draw_circle(center, 5, Color.WHITE)
    var gate := gate_position()
    var open := Color("#5bfedb") if motes.is_empty() else Color("#42335b")
    draw_rect(Rect2(gate - Vector2(19, 56), Vector2(38, 56)), open)
    draw_circle(gate - Vector2(0, 56), 19, open)
    draw_circle(foot - Vector2(0, 15), 15, GOLD)
    draw_circle(foot - Vector2(0, 33), 14, Color.WHITE)
    draw_circle(foot + Vector2(6, -34), 4, Color("#2a1c3d"))
    draw_rect(Rect2(0, 0, 960, 63), Color("#142446ae"))
    label(Vector2(25, 39), "%02d    %s" % [stage + 1, STAGES[stage].NAME], 24)
    label(Vector2(455, 38), "Catch the sparks, then enter the gate   •   %d left" % motes.size())
    draw_rect(Rect2(0, 472, 960, 68), Color("#0b132cee"))
    label(Vector2(64, 514), "←  LEFT", 21)
    label(Vector2(290, 514), "RIGHT  →", 21)
    label(Vector2(727, 514), "SPACE  /  JUMP", 21)
    if finished:
        draw_rect(Rect2(175, 170, 610, 148), Color("#111932ee"))
        label(Vector2(291, 234), "Both gates are alight!", 36)
        label(Vector2(287, 277), "Press Space or tap Jump to restart")
