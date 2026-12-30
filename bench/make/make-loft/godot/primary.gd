var velocity = 0.0
var speed = 3.0
func setup():
    pass

func sail():
    ferry = clampf(ferry + speed/30,5,9)
    if ferry >= 8.9999 or ferry <= 5.0001: speed = -speed

func stop():
    velocity = 0.0

func fly(jump,hold):
    if jump: velocity = 8.0
    elif not hold: velocity = minf(velocity,3.0)
    velocity -= 20.0/30
    p.y += velocity/30
