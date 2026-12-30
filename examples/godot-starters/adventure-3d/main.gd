extends Node3D

const MAPS := [preload("channel.gd"), preload("delta.gd")]
const Challenge := preload("challenge.gd")
var camera := Camera3D.new()
var boat := Node3D.new()
var shore := Node3D.new()
var lights: Array[MeshInstance3D] = []
var status := Label.new()
var destination := Vector2.ZERO
var level := 0
var lit := 0
var clock := 0.0
var complete := false


func box(parent: Node3D, pos: Vector3, size: Vector3, tint: Color) -> MeshInstance3D:
    var result := MeshInstance3D.new()
    var mesh := BoxMesh.new()
    mesh.size = size
    result.mesh = mesh
    var material := StandardMaterial3D.new()
    material.albedo_color = tint
    result.material_override = material
    result.position = pos
    parent.add_child(result)
    return result


func _ready() -> void:
    add_child(camera)
    camera.projection = Camera3D.PROJECTION_ORTHOGONAL
    camera.size = 9.4
    camera.position = Vector3(0, 13, 12)
    camera.look_at(Vector3.ZERO)
    var sun := DirectionalLight3D.new()
    sun.rotation_degrees = Vector3(-55, -25, 0)
    sun.light_energy = 1.65
    add_child(sun)
    var fill := DirectionalLight3D.new()
    fill.rotation_degrees = Vector3(-10, 145, 0)
    fill.light_color = Color("#aadfff")
    fill.light_energy = 0.9
    add_child(fill)
    add_child(boat)
    box(boat, Vector3.ZERO, Vector3(0.65, 0.3, 1.2), Color("#ff6c3d"))
    box(boat, Vector3(0, 0.28, 0.15), Vector3(0.49, 0.29, 0.47), Color("#ffe1a3"))
    box(boat, Vector3(0, 0.5, 0.15), Vector3(0.29, 0.21, 0.23), Color("#193c54"))
    add_child(shore)
    status.position = Vector2(30, 25)
    status.add_theme_font_size_override("font_size", 24)
    status.add_theme_constant_override("outline_size", 7)
    add_child(status)
    start_chart(0)


func start_chart(index: int) -> void:
    level = index
    lit = 0
    complete = false
    lights.clear()
    for old in shore.get_children():
        old.queue_free()
    box(shore, Vector3(0,-0.21,0), Vector3(20,0.4,20), MAPS[level].COLOR)
    for i in range(43):
        var point := Vector3((i * 11 % 17) - 8, 0, 5 * sin(i * 1.21))
        box(shore, point, Vector3(0.33,0.035,0.057), Color("#80dace"))
    for point: Vector2 in MAPS[level].LIGHTS:
        var loc := Vector3(point.x, 0, point.y)
        box(shore, loc, Vector3(1.35,0.23,1.35), Color("#efbe77"))
        box(shore, loc + Vector3.UP * 0.52, Vector3(0.4,0.87,0.4), Color("#ffe7db"))
        box(shore, loc + Vector3.UP * 0.66, Vector3(0.45,0.25,0.45), Color("#eb472c"))
        lights.append(box(shore, loc + Vector3.UP * 1.21, Vector3.ONE * 0.5, Color("#ffd72b")))
    destination = Vector2(-6.4,3.6)
    boat.position = Vector3(destination.x,0.2,destination.y)
    Challenge.emit(MAPS[level].ID,"begin")


func _input(event: InputEvent) -> void:
    var pressed: bool = event is InputEventMouseButton and event.pressed
    if complete and (pressed or event.is_action_pressed("ui_accept")):
        start_chart(0)
    elif pressed:
        var position_3d := camera.project_ray_origin(event.position)
        var direction := camera.project_ray_normal(event.position)
        var point := position_3d - direction * (position_3d.y / direction.y)
        destination = Vector2(point.x,point.z)


func _physics_process(delta: float) -> void:
    clock += delta
    if complete:
        status.text = "All lights restored!    /    Tap or press Space to sail again."
        return
    var axis := Input.get_vector("ui_left","ui_right","ui_up","ui_down")
    var current := Vector2(boat.position.x,boat.position.z)
    if not axis.is_zero_approx():
        destination = current + axis * 0.14
    destination = destination.clamp(Vector2(-7.5,-4.0),Vector2(7.5,4.7))
    var next := current.move_toward(destination, delta * 4.2)
    if not next.is_equal_approx(current):
        boat.rotation.y = atan2(current.x - next.x, current.y - next.y)
    boat.position = Vector3(next.x,0.19 + 0.055 * sin(clock * 4.2),next.y)
    for i in range(lights.size()):
        var light := lights[i]
        if light.has_meta("lit"):
            continue
        light.rotation.y += delta * 2.2
        if next.distance_to(MAPS[level].LIGHTS[i]) < 1.65:
            light.set_meta("lit",true)
            var material := light.material_override as StandardMaterial3D
            material.albedo_color = Color("#80ffcb")
            material.emission_enabled = true
            material.emission = Color("#28efbb")
            lit += 1
    status.text = "%s    /    Sail near each light    %d of %d    /    Arrows or tap" % [
        MAPS[level].NAME, lit, lights.size()]
    if lit == lights.size():
        Challenge.emit(MAPS[level].ID,"complete")
        if level + 1 == MAPS.size():
            complete = true
        else:
            start_chart(level + 1)
