extends Node2D

@onready var player: CharacterBody2D = $Player
@onready var enemy: Node2D = $Enemy
@onready var star: Node2D = $Star
@onready var goal: Node2D = $Exit

var grounded := true
var facing := 1


func walk(delta: float) -> void:
    var horizontal := 0.0
    if Input.is_action_pressed("left"):
        horizontal = -75.0
    elif Input.is_action_pressed("right"):
        horizontal = 75.0

    if grounded and Input.is_action_pressed("up"):
        player.velocity.y = -120.0

    player.velocity.x = horizontal
    player.velocity.y += 900 * delta
    player.move_and_slide()
    player.position.x = clampf(player.position.x, 0.0, 36.0)
    # Snap at contact to remove the physics server's safe margin.
    grounded = player.is_on_floor() or player.position.y >= 39.9999
    if grounded:
        player.position.y = 40.0
        player.velocity.y = 0.0


func patrol() -> void:
    var left := goal.position.x - 10.0
    if enemy.position.x >= left + 5:
        facing = -1
    if enemy.position.x <= left:
        facing = 1
    enemy.position.x += facing * 1.25


func touches(item: Node2D) -> bool:
    return player.position.distance_to(item.position) <= 0.5


func spawn() -> void:
    player.position = Vector2(0, 40)
    player.velocity = Vector2.ZERO
    grounded = true
    enemy.position = goal.position - Vector2(10, 0)
    facing = 1
    star.show()
