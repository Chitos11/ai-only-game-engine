extends Node2D

var path
var paid = false
var warning = false
var reward = 0
var display = {}

func start(s):
    path = s.savepath
    restore(s)
    warning = s.get("warning", false)

func write_slot(text):
    var file = FileAccess.open(path, FileAccess.WRITE)
    file.store_string(text)
    file.close()

func save():
    write_slot(JSON.stringify({"paid":paid, "data":snapshot()}))

func step(input):
    reward = 0
    var op = input.get("op", "")
    match op:
        "save":
            warning = false
            paid = false
            save()
        "corrupt": write_slot("?")
        "reset":
            restore({})
            warning = false
        "load":
            if FileAccess.file_exists(path):
                var file = JSON.new()
                if file.parse(FileAccess.get_file_as_string(path)) == OK:
                    restore(JSON.parse_string(file.data.data))
                    paid = file.data.paid
                    if not paid:
                        reward = clampi(int(input.get("away", 0)), 0, 28800) * rate()
                        gain(reward)
                    paid = true
                    save()
                else:
                    warning = true
        _: transact(op, input)
    display = state()
    display.merge({"reward":reward, "warning":warning, "rate":rate()})
    return display

# MODEL

var previous = []
func controls(tick):
    var actions = {KEY_SPACE:"tap", KEY_C:"coat", KEY_S:"save", KEY_L:"load", KEY_D:"depart", KEY_R:"reset"}
    var down = []
    var command = {"op":"wait", "seconds":1} if tick % 30 == 0 else {}
    for key in actions.keys() + [KEY_1, KEY_2, KEY_3, KEY_4]:
        if Input.is_key_pressed(key):
            down.append(key)
            if key not in previous:
                if key in actions:
                    command = {"op":actions[key]}
                    if key == KEY_L and FileAccess.file_exists(path):
                        command.away = int(Time.get_unix_time_from_system()) - FileAccess.get_modified_time(path)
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
