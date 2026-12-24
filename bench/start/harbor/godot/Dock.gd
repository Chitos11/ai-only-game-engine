extends Node2D

const BOUNDS := Rect2i(0, 0, 10, 4)
@onready var wall: Node2D = $Wall
@onready var a: Node2D = $A
@onready var b: Node2D = $B
@onready var player: Node2D = $Player
@onready var enemy: Node2D = $Enemy
var heading := 1
var turn := 0


func clear_cell(cell: Vector2) -> bool:
    return BOUNDS.has_point(Vector2i(cell)) and cell != wall.position


func crate(cell: Vector2) -> Node2D:
    if a.position == cell:
        return a
    if b.position == cell:
        return b
    return null


func walk(direction: Vector2) -> void:
    var target := player.position + direction
    if not clear_cell(target):
        return

    var box := crate(target)
    if box != null and (direction.x == 0 or not push_line(box, direction)):
        return

    player.position = target


func push_line(first: Node2D, direction: Vector2) -> bool:
    var chain: Array[Node2D] = [first]
    var next := crate(first.position + direction)
    while next != null:
        chain.append(next)
        next = crate(next.position + direction)

    var end_cell: Vector2 = chain[-1].position + direction
    if not clear_cell(end_cell):
        return false

    for box in chain:
        box.position += direction
    return true


func patrol() -> void:
    if enemy.position.x == 8:
        heading = -1
    if enemy.position.x == 4:
        heading = 1
    enemy.position.x += heading
