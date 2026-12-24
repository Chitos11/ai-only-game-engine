extends SceneTree

func _initialize() -> void:
    var scene = load(ProjectSettings.get_setting("application/run/main_scene"))
    var frames := []
    for moves in OS.get_cmdline_user_args():
        var game = scene.instantiate()
        root.add_child(game)
        for move in moves:
            game.step(-1 if move == "L" else 1 if move == "R" else 0)
        frames.append([game.cell, game.score, game.won])
        game.free()
    print(JSON.stringify(frames))
    quit()
