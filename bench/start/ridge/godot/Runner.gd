extends "res://Motion.gd"

var score := 0
var stage := 1
var now := 0
var expires := 0
var won := false
var lost := false

var shield: int:
    get:
        return maxi(0, expires - now)

signal collected(total: int)
signal ended(success: bool)


func _ready() -> void:
    if not valid_route():
        push_error("Invalid spawn, patrol or beacon")
        set_physics_process(false)
        return
    spawn()


func valid_route() -> bool:
    if goal.position.x <= star.position.x + 10:
        return false
    if goal.position.x > 36 or star.position.x <= 0:
        return false
    if goal.position.y != star.position.y:
        return false
    if player.position.y != goal.position.y:
        return false
    if player.position.x != 0 or player.position.y != 40:
        return false
    if enemy.position.y != 40 or enemy.position.x != goal.position.x - 10:
        return false
    return $Wall.position.y == 42


func advance() -> void:
    now += 1


func protect() -> void:
    score += 1
    expires = now + 18
    collected.emit(score)


func pickup() -> void:
    if not star.visible:
        return
    if not touches(star):
        return
    star.hide()
    protect()


func _physics_process(delta: float) -> void:
    if won or lost:
        return
    if Input.is_action_pressed("pause"):
        return
    advance()
    walk(delta)
    patrol()
    pickup()

    if touches(enemy) and shield == 0:
        lost = true
        ended.emit(false)
        return

    if grounded and player.position.x >= goal.position.x - 0.0001:
        won = true
        ended.emit(true)
