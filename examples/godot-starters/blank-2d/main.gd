extends Node2D

# Keep any drawing you add in _draw. Godot handles viewport scaling.
var spots: Array[Vector2] = []
var clock := 0.0
var cursor := Vector2(480, 305)


func _input(event: InputEvent) -> void:
    if event is InputEventMouseButton and event.pressed:
        cursor = event.position
        add_spot()
    elif event.is_action_pressed("ui_accept"):
        add_spot()


func add_spot() -> void:
    spots.append(cursor)
    if spots.size() > 24:
        spots.pop_front()


func _process(delta: float) -> void:
    clock += delta
    cursor += Input.get_vector("ui_left", "ui_right", "ui_up", "ui_down") * 290 * delta
    cursor = cursor.clamp(Vector2(35, 145), Vector2(925, 495))
    queue_redraw()


func _draw() -> void:
    for ring in range(24, 0, -1):
        var tint := Color("#026378").lerp(Color("#07152c"), ring / 24.0)
        draw_circle(Vector2(480, 330), ring * 26, tint)
    for i in range(spots.size()):
        var point := spots[i] + Vector2(0, 9 * sin(clock + i))
        draw_circle(point, 31, Color("#7ce4de"))
        draw_circle(point, 28, Color("#167375"))
        draw_circle(point, 16, Color("#fdb787"))
        draw_circle(point + Vector2(0, -5), 9, Color("#fff7ea"))
    draw_arc(cursor, 24 + 6 * sin(clock * 2), 0, TAU, 64, Color.WHITE, 2, true)
    draw_string(ThemeDB.fallback_font, Vector2(42, 62), "Tide pool", HORIZONTAL_ALIGNMENT_LEFT, -1, 38)
    draw_string(ThemeDB.fallback_font, Vector2(42, 99),
        "Tap the water to plant a lily, or use the arrow keys and Space.", HORIZONTAL_ALIGNMENT_LEFT, -1, 21)
