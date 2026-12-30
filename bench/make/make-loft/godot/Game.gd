extends Node2D

var p
var a
var b
var grounded
var selected = false
var won = false
var grace = 0
var falls = 0
var ferry = 5.0
var shuttle = 2.0

func touch(x,z):
    return abs(p.x-x) <= 1 and abs(p.z-z) <= 1

func supported():
    return (abs(p.z) <= 4 and (-6 <= p.x and p.x <= 4 or 10 <= p.x and p.x <= 18)) or touch(ferry,-2) or touch(7,shuttle)

func start(s):
    p = Vector3(s.get("x",0),s.get("y",0),s.get("z",0))
    a = s.get("a",false)
    b = s.get("b",false)
    grounded = p.y == 0 and supported()
    setup()

# MODEL

func step(input):
    if won: return state()
    var jump = input.get("jump",false) and (grounded or grace > 0)
    var before = ferry
    var old = shuttle
    sail()
    if selected: shuttle = clampf(shuttle + input.get("pull",0)*0.1,2,4)
    if grounded and not jump:
        if touch(before,-2) and p.x > 4 and p.x < 10: p.x += ferry-before
        if touch(7,old): p.z += shuttle-old
    p += Vector3(input.get("dx",0),0,input.get("dz",0)).normalized() * (4.8/30)
    var height = p.y
    if jump or not grounded or not supported():
        if jump: grace = 0
        elif grounded: grace = 3
        elif grace > 0: grace -= 1
        grounded = false
        fly(jump,input.get("hold",false))
        if height >= 0 and p.y <= 0 and supported() and not jump:
            grounded = true
            p.y = 0
            stop()
    var z = p.z if p.x == 7 else p.z + (shuttle-p.z)*(2-p.x)/(7-p.x)
    var blocked = p.x <= 2 and abs(z) <= 1
    selected = (selected or input.get("select",false)) and not blocked and p.distance_to(Vector3(7,p.y,shuttle)) <= 12
    a = a or p.distance_to(Vector3(-2,0,0)) <= 1
    b = b or p.distance_to(Vector3(12,0,0)) <= 1
    won = a and b and p.distance_to(Vector3(16,0,0)) <= 1
    if p.y < -5:
        p = Vector3.ZERO
        falls += 1
        grace = 0
        stop()
        grounded = true
        selected = false
    return state()

func state():
    return {"x":p.x,"y":p.y,"z":p.z,"grounded":grounded,"ferry":ferry,"shuttle":shuttle,
        "selected":selected,"a":a,"b":b,"open":a and b,"won":won,"falls":falls}

func controls(_tick):
    return {"dx":Input.get_axis("ui_left","ui_right"),"dz":Input.get_axis("ui_up","ui_down"),
        "jump":Input.is_action_just_pressed("ui_accept"),"hold":Input.is_action_pressed("ui_accept"),
        "select":Input.is_key_pressed(KEY_E),"pull":int(Input.is_key_pressed(KEY_S))-int(Input.is_key_pressed(KEY_W))}

func _draw():
    draw_rect(Rect2(68,162,320,256), Color.SLATE_GRAY)
    draw_rect(Rect2(580,162,256,256), Color.SLATE_GRAY)
    draw_rect(Rect2(228+ferry*32,194,64,64),Color.ORANGE)
    draw_rect(Rect2(452,258+shuttle*32,64,64),Color.GOLD if selected else Color.TEAL)
    draw_line(Vector2(324,258),Vector2(324,322),Color.WHITE,3)
    if not a: draw_circle(Vector2(196,290),9,Color.YELLOW)
    if not b: draw_circle(Vector2(644,290),9,Color.YELLOW)
    draw_circle(Vector2(772,290),16,Color.GREEN if a and b else Color.RED)
    draw_circle(Vector2(260+32*p.x,290+32*p.z),9,Color.BLACK)
    draw_circle(Vector2(260+32*p.x,290+32*(p.z-p.y)),10,Color.CYAN)
    draw_string(ThemeDB.fallback_font,Vector2(24,50),"Threads %d/2   Falls %d   %s" %
        [int(a)+int(b),falls,"Won" if won else "Arrows move   Space jump   E select   W/S shuttle"])
