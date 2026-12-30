extends Node3D

var stone := MeshInstance3D.new()
var hue := 0.05
var clock := 0.0
var material := StandardMaterial3D.new()


func _ready() -> void:
    var camera := Camera3D.new()
    add_child(camera)
    camera.position = Vector3(0, 1, 6)
    camera.look_at(Vector3.ZERO)
    var sun := DirectionalLight3D.new()
    sun.rotation_degrees = Vector3(-40, -25, 0)
    sun.light_energy = 1.8
    add_child(sun)

    var gem := SphereMesh.new()
    gem.radial_segments = 6
    gem.rings = 3
    gem.radius = 1.1
    gem.height = 2.7
    stone.mesh = gem
    stone.material_override = material
    add_child(stone)
    var ring := MeshInstance3D.new()
    var shape := TorusMesh.new()
    shape.outer_radius = 2.1
    shape.inner_radius = 2.03
    ring.mesh = shape
    ring.rotation_degrees.z = 25
    add_child(ring)
    var hint := Label.new()
    hint.position = Vector2(35, 35)
    hint.add_theme_font_size_override("font_size", 22)
    hint.text = "Orbit    /    Tap or press Space to switch the color."
    add_child(hint)


func _input(event: InputEvent) -> void:
    if event.is_action_pressed("ui_accept") or (event is InputEventMouseButton and event.pressed):
        hue = fmod(hue + 0.17, 1.0)


func _process(delta: float) -> void:
    clock += delta
    material.albedo_color = Color.from_hsv(hue, 0.8, 1)
    stone.rotate_y(delta * 0.85)
    stone.position.y = 0.35 * sin(clock * 1.6)
