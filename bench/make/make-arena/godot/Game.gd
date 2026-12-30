extends Node2D

var p
var hp
var wave
var sleeping
var enemies
var shots = []
var facing = Vector2.RIGHT
var direction
var status = "playing"
var door = false
var rolling = false
var roll = 0
var rest = 0
var strike = 0
var invincible = 0

func pair(x, y):
    return [{"kind":"claw","x":x,"y":y,"hp":10}, {"kind":"eye","x":640,"y":y,"hp":8}]

func start(s):
    p = Vector2(s.get("x",420),s.get("y",420))
    hp = s.get("hp",22)
    wave = s.get("wave",1)
    sleeping = s.get("sleep",0)
    enemies = s.get("enemies",pair(160,120))
    for b in s.get("bullets",[]):
        shots.append({"at":Vector2(b.x,b.y),"velocity":Vector2(b.dx,b.dy)*(190.0/30),"age":b.age})
    setup()

# MODEL

func damage():
    if rolling or invincible > 0: return
    hp = max(0, hp - 2)
    invincible = 32

func fight(input):
    if strike <= 0 and input.get("hit",false):
        for e in enemies:
            var at = Vector2(e.x,e.y)
            if at.distance_to(p) <= 78 and sees(at,p):
                e.hp = max(0,e.hp - 2)
        strike = 14
    for i in range(shots.size()-1,-1,-1):
        var b = shots[i]
        var next = b.at + b.velocity
        # Only the part up to the first intersection with the hero must be clear.
        var axis = b.velocity.normalized()
        var along = (p - b.at).dot(axis)
        var closest = b.at + axis * clampf(along, 0, b.velocity.length())
        var hit = closest.distance_to(p) <= 5
        if hit:
            var lateral2 = (b.at + axis * along).distance_squared_to(p)
            var contact = b.at + axis * maxf(0, along - sqrt(maxf(0, 25 - lateral2)))
            hit = sees(b.at, contact) and contact == contact.clamp(Vector2(40,40),Vector2(760,440))
        if b.age >= 119:
            shots.remove_at(i)
        elif hit:
            damage()
            shots.remove_at(i)
        elif not sees(b.at, next) or next != next.clamp(Vector2(40,40),Vector2(760,440)):
            shots.remove_at(i)
        else:
            b.at = next
            b.age += 1
    for e in enemies:
        if e.hp <= 0: continue
        var at = Vector2(e.x,e.y)
        var seen = sees(at,p)
        if e.kind == "claw":
            if not seen or at.distance_to(p) > 46:
                at = chase(at)
                e.x = at.x
                e.y = at.y
            if at.distance_to(p) <= 46 and sees(at,p): damage()
        elif e.get("timer",0) < 0:
            e.timer += 1
        elif e.get("timer",0) > 0:
            e.timer -= 1
            if e.timer == 0:
                if seen: shots.append({"at":at,"velocity":e.aim * (190.0/30),"age":0})
                e.timer = -40
        elif seen and at.distance_to(p) <= 390:
            e.timer = 29
            e.aim = at.direction_to(p)

func step(input):
    if status != "playing": return state()
    rest -= 1
    invincible -= 1
    strike -= 1
    var axis = Vector2(input.get("dx",0),input.get("dy",0)).normalized()
    if axis != Vector2.ZERO: facing = axis
    if rest <= 0 and sleeping == 0 and input.get("roll",false):
        direction = facing
        roll = 8
        rest = 24
    rolling = roll > 0
    advance(direction * (380.0/30) if rolling else axis * (148.0/30))
    if rolling: roll -= 1
    if sleeping > 0: sleeping -= 1
    else: fight(input)
    if enemies.all(func(e): return e.hp == 0):
        shots.clear()
        if wave == 1:
            wave = 2
            sleeping = 36
            roll = 0
            enemies = pair(260,360)
        else: door = true
    if hp == 0: status = "lost"
    elif door and p.distance_to(Vector2(420,60)) <= 38: status = "won"
    return state()

func state():
    var count = 0
    var actors = []
    for e in enemies:
        if e.hp > 0 and e.get("timer",0) > 0: count += 1
        actors.append({"kind":e.kind,"x":e.x,"y":e.y,"hp":e.hp})
    return {"x":p.x, "y":p.y, "hp":hp, "wave":wave, "enemies":actors, "door":door, "status":status,
        "shots":shots.size(), "warning":count, "rolling":rolling}

func controls(_tick):
    return {"dx":Input.get_axis("ui_left","ui_right"), "dy":Input.get_axis("ui_up","ui_down"),
        "hit":Input.is_key_pressed(KEY_SPACE),"roll":Input.is_key_pressed(KEY_SHIFT)}

func _draw():
    draw_rect(Rect2(40,40,720,400),Color.SLATE_GRAY)
    draw_rect(Rect2(400,180,40,120),Color.BLACK)
    draw_circle(p,10,Color.YELLOW if rolling else Color.CYAN)
    if door: draw_circle(Vector2(420,60),15,Color.GREEN)
    for e in enemies:
        if e.hp > 0:
            draw_circle(Vector2(e.x,e.y),12,Color.RED if e.kind == "claw" else Color.ORANGE)
            if e.get("timer",0) > 0: draw_line(Vector2(e.x,e.y),Vector2(e.x,e.y)+e.aim*390,Color.GOLD)
    for b in shots: draw_circle(b.at,5,Color.WHITE)
    draw_string(ThemeDB.fallback_font, Vector2(40,25), "HP %d  Wave %d  %s  Arrows move   Space hit   Shift roll" % [hp,wave,status])
