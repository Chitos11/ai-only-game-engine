"""Regenerate deterministic codec fixtures with FFmpeg + libvorbis. No external audio inputs."""
import math
from pathlib import Path
import struct
import subprocess

root = Path(__file__).parent / "audio"
root.mkdir(exist_ok=True)
for rate, channels, frames, name in ((44100, 1, 1137, "probe-44100"), (48000, 2, 1137, "probe-48000"),
                                     (44100, 2, 10281, "seeking"), (44100, 2, 150281, "long-seek")):
    pcm = b"".join(struct.pack("<h", int(11000 * math.sin(i * (.12 + channel * .06))))
                   for i in range(frames) for channel in range(channels))
    subprocess.run(["ffmpeg", "-loglevel", "error", "-f", "s16le", "-ar", str(rate), "-ac", str(channels),
                    "-i", "-", "-c:a", "libvorbis", "-fflags", "+bitexact", "-flags:a", "+bitexact",
                    "-y", root / f"{name}.ogg"], input=pcm, check=True)

# Very compressible data. Decoding into a whole-file stereo float array would cost 220 MiB.
subprocess.run(["ffmpeg", "-loglevel", "error", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                "-t", "600", "-c:a", "libvorbis", "-fflags", "+bitexact", "-flags:a", "+bitexact",
                "-y", root / "ten-minutes.ogg"], check=True)
