func write_slot(path: String) -> void:
    var file := ConfigFile.new()
    file.set_value("ship", "position", player.position)
    file.set_value("ship", "turn", turn)
    file.set_value("ship", "drone", enemy.position.x)
    file.set_value("ship", "heading", heading)
    file.set_value("ship", "a", a.position.x)
    file.set_value("ship", "b", b.position.x)
    file.set_value("ship", "score", score)
    file.set_value("ship", "taken", not star.visible)
    file.set_value("ship", "won", won)
    file.set_value("ship", "lost", lost)
    if file.save(path) != OK:
        push_error("Unable to write voyage")


func read_slot(path: String) -> void:
    var file := ConfigFile.new()
    if file.load(path) != OK:
        push_error("Unable to read voyage")
        return
    player.position = file.get_value("ship", "position")
    turn = file.get_value("ship", "turn")
    enemy.position.x = file.get_value("ship", "drone")
    heading = file.get_value("ship", "heading")
    a.position.x = file.get_value("ship", "a")
    b.position.x = file.get_value("ship", "b")
    score = file.get_value("ship", "score")
    star.visible = not file.get_value("ship", "taken")
    won = file.get_value("ship", "won")
    lost = file.get_value("ship", "lost")
