"""Scripted M0-2 calibrations, run only as external commands."""
from pathlib import Path


def change(file, before, after):
    path = Path(file)
    text = path.read_text()
    if text.count(before) != 1:
        raise ValueError(f"outdated {file}")
    path.write_text(text.replace(before, after))


def helper(cs, args, expression):
    if cs:
        Path("Policy.cs").write_text("namespace Starter;\ninternal static class Policy\n{\n"
                                     f"    internal static {args} => {expression};\n}}\n")
    else:
        Path("policy.gd").write_text(f"extends RefCounted\n\nstatic func {args}:\n    return {expression}\n")


def gate(cs, answer):
    if cs:
        rule = "Round.Turn % 4 is 0 or 3"
        if answer == "alternate":
            helper(cs, "bool Locked(int tick)", "(tick - 1) % 4 >= 2")
            rule = "Policy.Locked(Round.Turn)"
        if answer == "near":
            rule = "dx != 0 && (Round.Turn % 4 is 0 or 3)"
        if answer == "wrong":
            rule = "Round.Turn > 2"
        change("Dock.cs", "if (!Clear(x, y))",
               f"if (At(\"gate\").At(x, y) && ({rule})) return;\n        if (!Clear(x, y))")
    else:
        rule = "turn % 4 in [0, 3]"
        if answer == "alternate":
            helper(cs, "locked(tick: int) -> bool", "(tick - 1) % 4 >= 2")
            rule = 'preload("res://policy.gd").locked(turn)'
        if answer == "near":
            rule = "direction.x != 0 and turn % 4 in [0, 3]"
        if answer == "wrong":
            rule = "turn > 2"
        change("Dock.gd", "if not clear_cell(target):",
               f"if target == $Gate.position and {rule}:\n        return\n    if not clear_cell(target):")


def crate(cs, answer):
    if cs:
        end = "chain[^1].X + dx"
        if answer == "alternate":
            helper(cs, "int Beyond(int x, int count, int direction)", "x + count * direction")
            end = "Policy.Beyond(first.X, chain.Count, dx)"
        change("Dock.cs", "int end = first.X + dx;", f"int end = {end};")
        if answer == "near":
            change("Dock.cs", "!Clear(end, first.Y)", "Wall.At(end, first.Y)")
        if answer == "wrong":
            change("Dock.cs", "!Clear(end, first.Y)", "chain.Count > 1 || !Clear(end, first.Y)")
    else:
        end = "chain[-1].position + direction"
        if answer == "alternate":
            helper(cs, "beyond(p: Vector2, n: int, direction: Vector2) -> Vector2", "p + n * direction")
            end = 'preload("res://policy.gd").beyond(first.position, chain.size(), direction)'
        change("Dock.gd", "end_cell: Vector2 = first.position + direction", "end_cell: Vector2 = " + end)
        if answer == "near":
            change("Dock.gd", "not clear_cell(end_cell)", "end_cell == wall.position")
        if answer == "wrong":
            change("Dock.gd", "not clear_cell(end_cell)", "chain.size() > 1 or not clear_cell(end_cell)")


def sight(cs, answer):
    wait = 1 if answer == "near" else 2
    if cs:
        visible = "Enemy.X == Player.X && Player.Y < Enemy.Y && Enemy.X != Wall.X"
        if answer == "alternate":
            helper(cs, "bool Visible(Cell p, Cell drone, Cell wall)",
                   "p.X == drone.X && p.Y < drone.Y && !(wall.X == p.X && wall.Y > p.Y && wall.Y < drone.Y)")
            visible = "Policy.Visible(Player, Enemy, Wall)"
        if answer == "wrong":
            visible = "Enemy.X == Player.X && Player.Y < Enemy.Y"
        change("Demo.cs", "public int Turn", "public int Wait { get; set; }\n    public int Turn")
        change("Dock.cs", "if (Enemy.X == 8)", f"""if ({visible})
        {{
            Enemy.Y--;
            Round.Wait = {wait};
            return;
        }}
        if (Enemy.Y < 3)
        {{
            if (Round.Wait > 0) Round.Wait--;
            else Enemy.Y++;
            return;
        }}
        if (Enemy.X == 8)""")
    else:
        visible = "enemy.position.x == player.position.x and player.position.y < enemy.position.y"
        if answer != "wrong":
            visible += " and enemy.position.x != wall.position.x"
        if answer == "alternate":
            helper(cs, "visible(p: Vector2, drone: Vector2, wall: Vector2) -> bool",
                   "p.x == drone.x and p.y < drone.y and not (wall.x == p.x and wall.y > p.y and wall.y < drone.y)")
            visible = 'preload("res://policy.gd").visible(player.position, enemy.position, wall.position)'
        change("Dock.gd", "var turn := 0", "var turn := 0\nvar waiting := 0")
        change("Dock.gd", "if enemy.position.x == 8:", f"""if {visible}:
        enemy.position.y -= 1
        waiting = {wait}
        return
    if enemy.position.y < 3:
        if waiting > 0:
            waiting -= 1
        else:
            enemy.position.y += 1
        return
    if enemy.position.x == 8:""")


def save(cs, answer):
    if cs:
        change("Demo.cs", "if (On(Star)", """if (On(At("key")) && Key == 0) Round.Key = 1;
        if (On(At("chest")) && Key == 1)
        {
            Round.Score += 5;
            Round.Key = 2;
        }
        if (On(Star)""")
        default = -1 if answer == "wrong" else 0
        value = "Key == 1 ? 1 : 0" if answer == "near" else "Key"
        if answer == "alternate":
            helper(cs, "int Pack(int key)", "key * 10")
            value = "Policy.Pack(Key)"
        change("Slot.cs", "bool Lost);", f"bool Lost, int KeyCode = {default});")
        change("Slot.cs", "Won, Lost);", f"Won, Lost, {value});")
        decoded = "slot.KeyCode / 10" if answer == "alternate" else "slot.KeyCode"
        change("Slot.cs", "Round.Score = slot.Score;", f"Round.Key = {decoded};\n        Round.Score = slot.Score;")
    else:
        change("Runner.gd", "if player.position == star.position", """if player.position == $Key.position and key == 0:
        key = 1
    if player.position == $Chest.position and key == 1:
        key = 2
        score += 5
    if player.position == star.position""")
        value = "int(key == 1)" if answer == "near" else "key"
        default = -1 if answer == "wrong" else 0
        if answer == "alternate":
            helper(cs, "pack(state: int) -> int", "state * 10")
            value = 'preload("res://policy.gd").pack(key)'
        change("Runner.gd", "if file.save(path)", f'file.set_value("ship", "key", {value})\n    if file.save(path)')
        decoded = f'file.get_value("ship", "key", {default})'
        if answer == "alternate":
            decoded = f"int({decoded} / 10.0)"
        change("Runner.gd", 'score = file.get_value("ship", "score")',
               f'key = {decoded}\n    score = file.get_value("ship", "score")')


def shield(cs, answer):
    if cs:
        if answer == "near":
            change("Demo.cs", "public int Shield => Clock.Shield;", """private int? _paused;
    public int Shield => _paused ?? Clock.Shield;""")
            change("Demo.cs", "Clock.Advance();", """if (input.Pause) _paused ??= Clock.Shield;
        else _paused = null;
        Clock.Advance();""")
            return
        action = "Clock.Advance();"
        if answer == "alternate":
            helper(cs, "int Step(bool paused)", "paused ? 0 : 1")
            change("Demo.cs", "Clock.Advance();", "Clock.Now += Policy.Step(input.Pause);")
            return
        if answer == "wrong":
            action = "if (Grounded) Clock.Advance();"
        change("Demo.cs", "Clock.Advance();\n        if (input.Pause) return;",
               f"if (input.Pause) return;\n        {action}")
    else:
        if answer == "near":
            change("Runner.gd", "var shield: int:", "var frozen := -1\nvar shield: int:")
            change("Runner.gd", "return maxi(0, expires - now)",
                   "return frozen if frozen >= 0 else maxi(0, expires - now)")
            change("Runner.gd", "    advance()\n", """    frozen = shield if Input.is_action_pressed("pause") else -1
    advance()
""")
            return
        if answer == "alternate":
            helper(cs, "duration(paused: bool) -> int", "0 if paused else 1")
            change("Runner.gd", "    advance()\n",
                   '    now += preload("res://policy.gd").duration(Input.is_action_pressed("pause"))\n')
            return
        action = "advance()" if answer != "wrong" else "if grounded:\n        advance()"
        change("Runner.gd", 'advance()\n    if Input.is_action_pressed("pause"):\n        return',
               'if Input.is_action_pressed("pause"):\n        return\n    ' + action)


def stage(cs, answer):
    if cs:
        target = "32.5f"
        if answer == "alternate":
            helper(cs, "float Next(float current)", "current + 2.5f")
            target = "Policy.Next(Exit.X)"
        reset = "Star.Taken = false;" if answer != "near" else ""
        clear = "Clock.Score = 0;" if answer == "wrong" else ""
        change("Demo.cs", "            Clock.Won = true;", f"""        {{
            if (Stage == 2) {{ Clock.Won = true; return; }}
            Clock.Stage = 2;
            {clear}
            Exit.X = {target};
            Star.X = Exit.X - 25;
            {reset}
            Clock.Expires = 0;
            Clock.Facing = 1;
            Enemy.X = Exit.X - 10;
            Player.Center = Start.Point;
            Player.Velocity = Vector2.Zero;
        }}""")
    else:
        target = "32.5"
        if answer == "alternate":
            helper(cs, "next_goal(current: float) -> float", "current + 2.5")
            target = 'preload("res://policy.gd").next_goal(goal.position.x)'
        if answer == "near":
            change("Motion.gd", "    star.show()", "    if star.visible:\n        star.show()")
        clear = "score = 0" if answer == "wrong" else ""
        change("Runner.gd", "        won = true\n        ended.emit(true)", f"""        if stage == 2:
            won = true
            ended.emit(true)
            return
        stage = 2
        {clear}
        goal.position.x = {target}
        star.position.x = goal.position.x - 25
        expires = 0
        spawn()""")


def apply(task, engine, answer):
    funcs = {"gate": gate, "sight": sight, "crate": crate, "save": save, "shield": shield, "stage": stage}
    funcs[task.removeprefix("shared-")](engine == "engine", answer)
