func setup():
    pass

func sees(a, b):
    var lo = 0.0
    var hi = 1.0
    for i in 2:
        var low = [400,180][i]
        var high = [440,300][i]
        var d = b[i]-a[i]
        if d == 0:
            if a[i] < low or a[i] > high: return true
        else:
            var t = (low-a[i])/d
            var u = (high-a[i])/d
            lo = max(lo,min(t,u))
            hi = min(hi,max(t,u))
    return lo > hi

func advance(delta):
    var q = (p+delta).clamp(Vector2(40,40),Vector2(760,440))
    if p.y > 180 and p.y < 300 and q.x > 400 and q.x < 440:
        q.x = 400 if p.x <= 400 else 440
    if q.x > 400 and q.x < 440 and q.y > 180 and q.y < 300:
        q.y = 180 if p.y <= 180 else 300
    p = q

func chase(at):
    var goal = p
    if not sees(at,p):
        var side = 172 if at.y <= 240 else 308
        var x = at.x if at.y > 180 and at.y < 300 else p.x
        goal = Vector2(392 if x < 420 else 448, side)
    return at.move_toward(goal,82.0/30)
