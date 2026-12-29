"""Synthesize the four signals and Dewpost's original night route loop. Python 3."""
from array import array
from math import exp, sin, tau
from pathlib import Path
import sys
import wave

OUT = Path(__file__).parent / "data"
RATE = 22050


def tone(track, at, hz, life, amplitude, partial=2.01):
    """A glass rim, a fading overtone and a very short felt attack."""
    start = round(at * RATE)
    for n in range(round(life * RATE)):
        t = n / RATE
        a = t * tau * hz
        ring = sin(a) + .23 * sin(partial * a) * exp(-4 * t)
        fade = min(1., 140 * t, 40 * (life - t)) * exp(-4 * t / life)
        track[(n + start) % len(track)] += amplitude * ring * fade


def write(name, track):
    pcm = array("h", (round(max(-1, min(1, v)) * 30000) for v in track))
    if sys.byteorder != "little":
        pcm.byteswap()
    with wave.open(str(OUT / (name + ".wav")), "wb") as f:
        f.setparams((1, 2, RATE, 0, "NONE", ""))
        f.writeframes(pcm.tobytes())


for key, pitches, beat in [
        ("buy", [760, 985], .045), ("goal", [660, 988, 1244], .11),
        ("launch", [311, 466, 698, 831, 1047], .134), ("parcel", [1175, 880, 1047], .087)]:
    signal = [0.] * int(RATE * (.32 + len(pitches) * beat))
    for j, pitch in enumerate(pitches):
        tone(signal, j * beat, pitch, .30, .32)
    write(key, signal)

# Lanterns. Each four-second island has a low pair and three drifting drops.
loop = [0.] * (32 * RATE)
for i, (bass, high, bells) in enumerate([
        (123.47, 185., [554, 740, 659]), (98., 146.83, [494, 587, 370]),
        (146.83, 220., [440, 659, 554]), (110., 164.81, [494, 370, 330]),
        (82.41, 123.47, [392, 494, 740]), (92.50, 138.59, [659, 554, 831]),
        (98., 146.83, [784, 587, 440]), (110., 164.81, [554, 494, 330])]):
    base = i * 4
    tone(loop, base, bass, 6, .16, 3.002)
    tone(loop, base + .63, high, 5, .11)
    for offset, pitch in zip((.25, 1.75 + .25 * (i % 3), 3.25), bells):
        tone(loop, base + offset, pitch, 3, .091)
        tone(loop, base + offset + .41, pitch * 1.002, 2.2, .024)
write("lanterns", loop)
