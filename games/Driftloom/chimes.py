"""Original plucked-glass rounds and short signals. No samples or dependencies."""
from math import exp, sin, tau
from pathlib import Path
from struct import pack
import json
import wave

rate = 22050
root = Path(__file__).resolve().parent / "data"
folder = root / "audio"
folder.mkdir(exist_ok=True)


def pluck(samples, start, seconds, hz, gain, sweep=0):
    for i in range(round(rate * seconds)):
        t = i / rate
        phase = tau * t * (hz + sweep * t / 2)
        env = min(t * 120, 1, max(0, seconds-t)*25) * exp(-3*t/seconds)
        sound = sin(phase) + .33*sin(2*phase) + .21*sin(3.02*phase)*exp(-9*t)
        samples[(round(rate*start)+i) % len(samples)] += gain*sound*env


def save(name, samples):
    with wave.open(str(folder / (name + ".wav")), "wb") as output:
        output.setparams((1,2,rate,0,"NONE","NONE"))
        output.writeframes(b"".join(pack("<h",round(max(-1,min(1,s))*26000)) for s in samples))
    return "audio/" + name + ".wav"


manifest = dict(format=1,sounds={},music={})
for name, voices in {
    "jump": [(0,.21,244,1900)],
    "land": [(0,.13,151,-700),(.04,.12,80,-150)],
    "thread": [(0,.35,737,0),(.085,.33,1105,30),(.17,.29,1474,0)],
    "rail": [(i*.066,.125,216+46*i,-150) for i in range(5)],
    "alert": [(0,.16,550,520),(.15,.24,790,-330)],
    "return": [(0,.4,441,-520),(.1,.42,369,-400)]
}.items():
    samples = [0.] * round(rate*.55)
    for start,duration,freq,sweep in voices:
        pluck(samples,start,duration,freq,.4,sweep)
    manifest["sounds"][name] = save(name,samples)

# Two interlocking parts. Late overtones wrap around to avoid loop clicks.
for name, root_hz, beat, pattern in [
    ("dawn", 147, .37, [7,14,19,9,16,12,21,14]),
    ("port", 131, .43, [12,19,15,7,10,17,22,14]),
    ("dusk", 110, .34, [19,22,14,24,17,27,15,12])
]:
    samples = [0.] * round(rate*beat*32)
    for i in range(8):
        at = i*beat*4
        low = root_hz*2**((0,0,5,5,-2,-2,0,7)[i]/12)
        pluck(samples,at,beat*5,low,.21)
        pluck(samples,at+beat*2,beat*2.3,low*1.5,.14)
        for delay,note,gain in [(0,pattern[i],.17),(1.5,pattern[(i+3)%8],.095),
                                (3,pattern[(i+1)%8]+12,.105)]:
            pluck(samples,at+beat*delay,beat*3.5,root_hz*2**(note/12),gain)
    manifest["music"][name] = dict(file=save(name,samples),loop=True,fadeMs=380,volume=.64)
(root / "sounds.json").write_text(json.dumps(manifest,indent=2)+"\n",encoding="utf-8")
