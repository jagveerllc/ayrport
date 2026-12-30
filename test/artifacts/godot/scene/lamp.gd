extends ColorRect


func _ready() -> void:
    color = Color("#23445a")
    print("Waiting for signal")


func _gui_input(event: InputEvent) -> void:
    if event is InputEventMouseButton and event.pressed:
        color = Color("#ffe080")
        print("Signal received")
