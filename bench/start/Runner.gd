extends Node2D

const BOARD := Rect2i(0, 0, 9, 3)
const LEFT_END := 4
const RIGHT_END := 6

@onready var player: Node2D = $Player
@onready var wall: Node2D = $Wall
@onready var battery: Node2D = $Battery
@onready var enemy: Node2D = $Enemy
@onready var goal: Node2D = $Exit

var lives: int = 2
var score: int = 0
var won: bool = false
var heading: int = 1
var has_checkpoint: bool = false
var stored_pickup: bool = false
var spawn: Vector2

signal collected(points: int)
signal caught(remaining: int)
signal finished(victory: bool)


func _ready() -> void:
    if not valid_level():
        set_physics_process(false)
        push_error("Expected unique grid cells and a clear patrol lane.")
        return
    spawn = player.position


func valid_level() -> bool:
    var occupied := {}
    for tile: Node2D in [player, wall, battery, enemy, goal]:
        var cell := Vector2i(tile.position)
        if Vector2(cell) != tile.position or not BOARD.has_point(cell):
            return false
        if occupied.has(cell):
            return false
        occupied[cell] = tile
    if enemy.position.x < LEFT_END or enemy.position.x > RIGHT_END:
        return false
    for x in range(LEFT_END, RIGHT_END + 1):
        var tile = occupied.get(Vector2i(x, int(enemy.position.y)))
        if tile == wall or tile == goal or tile == battery:
            return false
    return true


func _physics_process(_delta: float) -> void:
    if won or lives == 0:
        return

    var direction := read_direction()
    walk(direction)
    var hit := touching(enemy)
    patrol()
    if hit or touching(enemy):
        lose_life()
        return

    collect()
    remember()
    if touching(goal):
        won = true
        finished.emit(true)


func read_direction() -> Vector2:
    if Input.is_action_pressed("left"):
        return Vector2.LEFT
    if Input.is_action_pressed("right"):
        return Vector2.RIGHT
    if Input.is_action_pressed("up"):
        return Vector2.UP
    if Input.is_action_pressed("down"):
        return Vector2.DOWN
    return Vector2.ZERO


func touching(tile: Node2D) -> bool:
    return player.position == tile.position


func walk(direction: Vector2) -> void:
    var destination := player.position + direction
    if not BOARD.has_point(Vector2i(destination)):
        return
    if destination == wall.position:
        return

    player.position = destination


func patrol() -> void:
    if enemy.position.x == RIGHT_END:
        heading = -1
    elif enemy.position.x == LEFT_END:
        heading = 1
    enemy.position.x += heading


func collect() -> void:
    if not touching(battery) or not battery.visible:
        return
    battery.hide()
    score += 1
    collected.emit(score)


func remember() -> void:
    if has_checkpoint or not touching(battery):
        return
    has_checkpoint = true
    spawn = player.position
    stored_pickup = not battery.visible


func lose_life() -> void:
    lives -= 1
    caught.emit(lives)
    if lives == 0:
        finished.emit(false)
        return

    player.position = spawn
    battery.visible = not stored_pickup
