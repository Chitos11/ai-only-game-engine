extends "res://Dock.gd"

@onready var star: Node2D = $Star
@onready var goal: Node2D = $Exit

var score := 0
var key := 0
var won := false
var lost := false

signal collected(total: int)
signal ended(success: bool)


func _ready() -> void:
    if not valid_lane():
        push_error("A dock needs space for the patrol and both crates")
        set_physics_process(false)
        return
    var occupied := {}
    for item in get_children():
        if item is Node2D:
            if not BOUNDS.has_point(Vector2i(item.position)) or occupied.has(item.position):
                push_error("Overlapping or invalid dock cell")
                set_physics_process(false)
                return
            occupied[item.position] = true


func valid_lane() -> bool:
    if enemy.position.y != 3 or wall.position.y == 3:
        return false
    if enemy.position.x < 4 or enemy.position.x > 8:
        return false
    return a.position.y == 2 and b.position.y == 2


func _physics_process(_delta: float) -> void:
    if won or lost:
        return

    turn += 1
    walk(direction())
    if not contact():
        patrol()
    if contact():
        lost = true
        ended.emit(false)
        return

    collect()
    if player.position == goal.position:
        won = true
        ended.emit(true)


func contact() -> bool:
    return player.position == enemy.position


func direction() -> Vector2:
    if Input.is_action_pressed("left"):
        return Vector2.LEFT
    if Input.is_action_pressed("right"):
        return Vector2.RIGHT
    if Input.is_action_pressed("up"):
        return Vector2.UP
    if Input.is_action_pressed("down"):
        return Vector2.DOWN
    return Vector2.ZERO


func collect() -> void:
    if player.position == star.position and star.visible:
        star.hide()
        score += 1
        collected.emit(score)
