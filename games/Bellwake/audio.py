"""Original bell, surf and drum parts. Rebuild with Python 3, no samples."""
import json
import math
import random
import wave
from array import array
from pathlib import Path
import sys

rate = 22050
root = Path(__file__).parent / "data"
bank = root / "audio"
bank.mkdir(exist_ok=True)
rng = random.Random(81)
manifest = {"format": 1, "sounds": {}, "music": {}}


def save(name, track, music=False):
    data = array("h", (round(max(-1, min(1, x)) * 28000) for x in track))
    if sys.byteorder != "little":
        data.byteswap()
    with wave.open(str(bank / (name + ".wav")), "wb") as output:
        output.setparams((1, 2, rate, 0, "NONE", ""))
        output.writeframes(data.tobytes())
    info = {"file": "audio/" + name + ".wav", "volume": .57}
    if music:
        info.update(loop=True, fadeMs=240, volume=.49)
    manifest["music" if music else "sounds"][name] = info


def note(track, time, freq, length, strength, slide=0, noise=0, bell=False):
    start = round(time * rate)
    breeze = 0
    for i in range(round(length * rate)):
        t = i / rate
        u = t / length
        phase = math.tau * (freq * t + .5 * slide * t * u)
        wavelet = math.sin(phase) + .29 * math.sin(2.01 * phase)
        if bell:
            wavelet += .22 * math.sin(3.48 * phase) + .17 * math.sin(4.93 * phase)
        if noise:
            breeze = breeze * .74 + rng.uniform(-1, 1)
        env = min(1, t * 250) * (1 - u)**3
        track[(start + i) % len(track)] += strength * env * ((1-noise)*wavelet + noise*breeze)


for name, freq, pitch, noise, duration in [
    ("swing", 550, -420, .65, .24), ("hurt", 220, -180, .25, .39),
    ("roll", 140, 160, .46, .27), ("drop", 820, 480, .03, .53),
    ("gate", 445, 0, 0, .9), ("roar", 130, -90, .19, 1.3),
    ("bolt", 640, -520, .06, .25), ("clang", 280, -110, .23, .16)
]:
    clip = [0.] * round(rate * (duration+.21))
    note(clip, 0, freq, duration, .46, pitch, noise, True)
    if name in ("drop", "gate", "roar"):
        note(clip, .15, freq * 1.5, duration, .36, pitch*.4, 0, True)
    save(name, clip)

for fast in (False, True):
    # 8 bars of 4/4. Echoes wrap to preserve the ringing tail at the loop.
    beat = .4 if fast else .52
    music = [0.] * round(rate * beat * 32)
    roots = [38, 34, 36, 33, 38, 41, 36, 37] if fast else [38, 41, 36, 43, 38, 34, 41, 36]
    figures = [[12,19,24,22,15,17], [19,12,15,24,26,19], [15,22,17,12,19,27], [22,19,12,17,14,12]]
    hz = lambda midi: 440 * 2 ** ((midi-69)/12)
    for bar, base in enumerate(roots):
        for step in range(8):
            time = (4*bar+step*.5)*beat
            if step in (0, 4) or fast and step in (3, 6):
                note(music, time, 110, .18, .21, -87)
                note(music, time, hz(base), beat*2, .27)
            if step in (2, 6):
                note(music, time, 150, .13, .054, 0, .79)
            if step % 2:
                note(music, time, 1200, .062, .029, 0, .85)
        for j, tick in enumerate([0, .75, 1, 2.25, 3, 3.5]):
            n = figures[(bar + int(fast)) % 4][j]
            start = (bar * 4 + tick) * beat
            note(music, start, hz(base+n), beat*1.58, .145, bell=True)
            note(music, start + beat*.75, hz(base+n+12), beat, .039)
        if bar in (1, 3, 4, 7):
            note(music, (4*bar+1.5)*beat, hz(base+31), 2*beat, .126, bell=True)
    save("depths" if fast else "current", music, True)

(root / "sounds.json").write_text(json.dumps(manifest, indent=2)+"\n")
