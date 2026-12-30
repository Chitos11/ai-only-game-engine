extends Node2D

const PATH = "user://station.save"
var live = false
var saved = null
var paid = false
var warning = false
var reward = 0
var display = {}

func start(s):
    restore(s)
    warning = s.get("warning", false)

func step(input):
    reward = 0
    var op = input.get("op", "")
    match op:
        "save":
            saved = snapshot()
            warning = false
            paid = false
        "corrupt": saved = "?"
        "reset":
            restore({})
            warning = false
        "load":
            if saved != null:
                var data = JSON.parse_string(saved)
                if data is Dictionary:
                    restore(data)
                    if not paid:
                        reward = clampi(int(input.get("away", 0)), 0, 28800) * rate()
                        gain(reward)
                    paid = true
                    saved = snapshot()
                else:
                    warning = true
        _: transact(op, input)
    if live and saved != null and not warning and op in ["load", "save"]:
        var f = FileAccess.open(PATH, FileAccess.WRITE)
        f.store_string(saved)
        f.close()
    display = state()
    display.merge({"reward":reward, "warning":warning, "rate":rate()})
    return display

# MODEL

var previous = []
func controls(tick):
    live = true
    if tick == 1 and FileAccess.file_exists(PATH):
        saved = FileAccess.get_file_as_string(PATH)
    var actions = {KEY_SPACE:"tap", KEY_C:"coat", KEY_S:"save", KEY_L:"load", KEY_D:"depart", KEY_R:"reset"}
    var down = []
    var command = {"op":"wait", "seconds":1} if tick % 30 == 0 else {}
    for key in actions.keys() + [KEY_1, KEY_2, KEY_3, KEY_4]:
        if Input.is_key_pressed(key):
            down.append(key)
            if key not in previous:
                if key in actions:
                    command = {"op":actions[key]}
                    if key == KEY_L and FileAccess.file_exists(PATH):
                        command.away = int(Time.get_unix_time_from_system()) - FileAccess.get_modified_time(PATH)
                else:
                    var count = 10 if Input.is_key_pressed(KEY_SHIFT) else (-1 if Input.is_key_pressed(KEY_CTRL) else 1)
                    command = {"op":"buy", "index":key-KEY_1, "count":count}
    previous = down
    return command

func _draw():
    if display.is_empty(): return
    var font = ThemeDB.fallback_font
    draw_string(font, Vector2(30,45), "Space gather   1-4 buy   Shift x10 / Ctrl max   C coat   D depart   S save   L load   R reset")
    draw_string(font, Vector2(30,90), "Dew %d    +%d/s    Stamps %d" % [display.coins, rate(), display.stamps])
    for i in 4:
        draw_string(font, Vector2(30,150+i*65), "Station %d    Level %d    Cost %d" % [i+1,display.levels[i],display.prices[i]])
    if warning: draw_string(font, Vector2(30,450), "Damaged save")
