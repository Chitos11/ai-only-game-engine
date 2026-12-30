"""Convert the bot's shortest route into portable SDL window drives."""
from pathlib import Path
import json

root = Path(__file__).resolve().parent
data = root.parents[1] / "games" / "Driftloom" / "data"
segments = json.loads((data / "basic.json").read_text(encoding="utf-8"))
marks = json.loads((data / "basic.marks.json").read_text(encoding="utf-8"))
keys = ["Enter","W","A","D","Space","Tab","F","P","S"]
pad = ["Pad.A","Pad.Up","Pad.Left","Pad.Right","Pad.A","Pad.Y","Pad.X","Pad.Start","Pad.Down"]


def build(name, stage=1):
    accept, forward, left, right, jump, choose, use, pause, down = pad if name=="pad" else keys
    steps = []
    held = set()

    def send(buttons, ticks=1, expect=None, **other):
        nonlocal held
        step = dict(ticks=ticks, **other)
        if keys_up := sorted(held - set(buttons)):
            step["up"] = keys_up
        if keys_down := sorted(set(buttons) - held):
            step["down"] = keys_down
        if expect:
            step["expect"] = expect
        steps.append(step)
        held = set(buttons)

    send([accept], expect=dict(stage=stage))
    if stage == 1:
        send([pause], expect=dict(paused=True))
        send([down], expect=dict(menu=1))
        send([])
        send([down], expect=dict(menu=2))
        send([left], expect=dict(volume=3))
        send([pause], expect=dict(paused=False))
    start, stop = [marks["dawn"],marks["port"],marks["dusk"],marks["end"]][stage-1:stage+1]
    tick = 0
    for segment in segments:
        a = segment["input"]
        count = max(0,min(stop,tick+segment["ticks"]) - max(start,tick))
        tick += segment["ticks"]
        if count == 0:
            continue
        buttons = [key for key, pressed in [(forward,a["z"]), (left,a["x"]<0),(right,a["x"]>0),
                   (jump,a["jump"]), (choose,a["cycle"]), (use,a["use"])] if pressed]
        if name=="mouse" and a["cycle"]:
            for width,height in [(1024,576),(780,780),(612,900)]:
                send([], ticks=0, resize=dict(width=width,height=height))
                send([], pointer=dict(x=698,y=203,button="down"), expect=dict(selected="shuttle"))
                send([], ticks=0, pointer=dict(x=698,y=203,button="up"))
                if width!=612:
                    send([], pointer=dict(x=3,y=4,button="down"), expect=dict(selected=None))
                    send([], ticks=0, pointer=dict(x=3,y=4,button="up"))
        else:
            send(buttons, count, dict(selected="shuttle") if stage==1 and a["cycle"] else None)
    steps[-1]["expect"] = dict(stage=stage+1, falls=0, caught=0)
    (root / (name + ".json")).write_text(json.dumps(dict(format=1,steps=steps),indent=2)+"\n",encoding="utf-8")


for name in ["keyboard","mouse","pad"]:
    build(name)
build("port",2)
build("dusk",3)
