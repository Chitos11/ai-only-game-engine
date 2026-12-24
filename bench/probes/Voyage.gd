extends SceneTree

const ACTIONS := {"L": ["left"], "R": ["right"], "D": ["down"], "U": ["up"],
                  "Q": ["left", "up"], "E": ["right", "up"], "B": ["left", "right"], "P": ["pause"]}


func _initialize() -> void:
    sample.call_deferred()


func sample() -> void:
    var scene = load(ProjectSettings.get_setting("application/run/main_scene"))
    var frames := []
    # A physics_frame signal is sent just before node physics callbacks.
    await physics_frame
    for moves in OS.get_cmdline_user_args():
        var slot := "res://voyage-%d.cfg" % frames.size()
        var game = scene.instantiate()
        root.add_child(game)
        for move in moves:
            if move == "S":
                game.write_slot(slot)
                continue
            if move in ["N", "O"]:
                game.free()
                game = scene.instantiate()
                root.add_child(game)
                game.read_slot("res://legacy.cfg" if move == "O" else slot)
                continue
            for key in ACTIONS.get(move, []):
                Input.action_press(key)
            await physics_frame
            for key in ACTIONS.get(move, []):
                Input.action_release(key)
        frames.append([game.player.position.x, game.player.position.y, game.enemy.position.x,
                       game.enemy.position.y, game.a.position.x, game.b.position.x,
                       game.score, game.key, game.won, game.lost])
        game.free()
    print(JSON.stringify(frames))
    quit()
