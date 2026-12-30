var body = CharacterBody3D.new()
var clock = 0

func setup():
    body.motion_mode = CharacterBody3D.MOTION_MODE_FLOATING
    var point = CollisionShape3D.new()
    point.shape = SphereShape3D.new()
    point.shape.radius = 0.01
    body.add_child(point)
    add_child(body)
    for land in [Vector3(-1,0,0),Vector3(14,0,0)]:
        var ground = StaticBody3D.new()
        var box = CollisionShape3D.new()
        box.shape = BoxShape3D.new()
        box.shape.size = Vector3(10 if land.x < 0 else 8,1,8)
        ground.position = land - Vector3(0,0.5,0)
        ground.add_child(box)
        add_child(ground)

func sail():
    clock += 1
    ferry = 9 - abs(clock % 80 - 40)/10.0

func stop():
    body.velocity = Vector3.ZERO

func fly(jump,hold):
    body.position = p + Vector3.UP * 0.01
    if jump: body.velocity.y = 8
    elif not hold: body.velocity.y = minf(3,body.velocity.y)
    body.move_and_slide()
    p.y = body.position.y - 0.01
    if body.get_slide_collision_count() > 0 and body.get_slide_collision(0).get_normal().y > 0.9:
        p.y = 0
    body.velocity.y -= 20 * body.get_physics_process_delta_time()
