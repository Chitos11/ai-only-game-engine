var body = CharacterBody2D.new()
var corners = [Vector2(395,175),Vector2(445,175),Vector2(445,305),Vector2(395,305)]

func setup():
    var obstacle = StaticBody2D.new()
    obstacle.position = Vector2(420,240)
    var box = CollisionShape2D.new()
    box.shape = RectangleShape2D.new()
    box.shape.size = Vector2(40,120)
    obstacle.add_child(box)
    add_child(obstacle)
    var point = CollisionShape2D.new()
    point.shape = CircleShape2D.new()
    point.shape.radius = 0.25
    body.position = p
    body.add_child(point)
    add_child(body)

func advance(delta):
    body.move_and_collide(delta)
    p = body.position.clamp(Vector2(40,40), Vector2(760,440))
    body.position = p

func sees(a,b):
    var edges = [Vector2(400,180),Vector2(440,180),Vector2(440,300),Vector2(400,300)]
    for i in 4:
        if Geometry2D.segment_intersects_segment(a,b,edges[i-1],edges[i]) != null: return false
    return true

func chase(at):
    if sees(at,p): return at.move_toward(p,82.0/30)
    var length = INF
    var goal = at
    for a in corners:
        if at == a or not sees(at,a): continue
        for b in corners:
            if not sees(a,b) or not sees(b,p): continue
            var cost = at.distance_to(a)+a.distance_to(b)+b.distance_to(p)
            if cost < length:
                length = cost
                goal = a
    return at.move_toward(goal,82.0/30)
