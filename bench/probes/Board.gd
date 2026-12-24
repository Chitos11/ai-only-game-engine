extends SceneTree

const ACTIONS := {"L": "left", "R": "right", "D": "down", "U": "up"}


func _initialize() -> void:
    sample.call_deferred()


func sample() -> void:
    var scene = load(ProjectSettings.get_setting("application/run/main_scene"))
    var frames := []
    # A physics_frame signal is sent just before node physics callbacks.
    await physics_frame
    for moves in OS.get_cmdline_user_args():
        var game = scene.instantiate()
        root.add_child(game)
        for move in moves:
            if move in ACTIONS:
                Input.action_press(ACTIONS[move])
            await physics_frame
            if move in ACTIONS:
                Input.action_release(ACTIONS[move])
        var player: Vector2 = game.get_node("Player").position
        var enemy: Vector2 = game.get_node("Enemy").position
        frames.append([player.x, player.y, enemy.x, enemy.y, game.score, game.lives, game.won])
        game.free()
    print(JSON.stringify(frames))
    quit()
