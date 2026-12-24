extends Node

var cell: int = 0
var score: int = 0
var won: bool = false

func step(direction: int) -> void:
    if won:
        return
    cell = clampi(cell + direction, 0, 8)
    if cell == 2 and score == 0:
        score += 1
    won = cell == 8
