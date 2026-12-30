extends Node

var trial = "--trial" in OS.get_cmdline_user_args()
var requests = []
var game
var tick = 0
var frames = PackedStringArray()

func _ready():
    if trial:
        requests = JSON.parse_string(FileAccess.get_file_as_string("res://requests.json"))
    else:
        requests = [{"start": {}}]
    begin()

func begin():
    tick = 0
    game = preload("res://Game.gd").new()
    add_child(game)
    game.start(requests[0].start)

func _physics_process(_delta):
    if trial and tick == requests[0].steps.size():
        print("\n".join(frames))
        frames.clear()
        game.free()
        requests.pop_front()
        if requests.is_empty():
            set_physics_process(false)
            get_tree().quit()
        else:
            begin()
        return
    var input = requests[0].steps[tick] if trial else game.controls(tick + 1)
    var state = game.step(input)
    if trial:
        frames.append("@frame " + JSON.stringify(state, "", false, true))
    else:
        game.queue_redraw()
    tick += 1
