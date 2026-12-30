"""Measure both localizations and inspect timed cues from a complete tape."""
from pathlib import Path
from ci import command
import sys

app = Path(sys.argv[1]).resolve()
data = app.parent / "data"
for size in ["1280x720","800x800","720x1280"]:
    for name, ticks in [("basic",0),("basic",122),("basic",1834),("menu",2)]:
        command(app, "ui","--language","all","--size",size,"--replay",data/(name+".json"),
                "--ticks",str(ticks),"--overflow","true")
for lang,word in [("ko","건너"),("en","Cross")]:
    ui = command(app,"ui","--language",lang,"--replay",data/"basic.json","--ticks","200")
    text = next(e["text"] for e in ui["elements"] if e["name"]=="hint" and e["visible"])
    assert word in text, text
print("UI passed")
cues = command(app,"sound","--replay",data/"basic.json")
expected = {
    "jump":[46,450,851,1084,1485,1793], "land":[71,475,876,1109,1510,1818],
    "thread":[75,348,479,983,1113,1778], "rail":[122,1160,1639], "alert":[876,1510],
}
assert cues["total"] == sum(map(len,expected.values()))
for name, ticks in expected.items():
    assert [c["tick"] for c in cues["sounds"] if c["name"]==name] == ticks
assert [(m["tick"],m["name"]) for m in cues["music"]] == [
    (1,"dawn"),(405,"port"),(1039,"dusk"),(1834,None)]
print("Sound and music passed")
