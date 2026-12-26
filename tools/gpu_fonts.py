"""Fetch redistributable test data only. Font files are never project inputs or distribution assets."""
import hashlib
from pathlib import Path
from http.client import IncompleteRead
import time
import urllib.error
import urllib.request

DEJAVU = "https://raw.githubusercontent.com/matplotlib/matplotlib/6fc8169112a42e3f6f55793a6b56159cd8ff69d7/lib/matplotlib/mpl-data/fonts/ttf/"
NANUM = "https://raw.githubusercontent.com/google/fonts/16680f8688ffcd467d2eb2146a9ce0343404581d/ofl/nanumgothic/"
LATO = "https://raw.githubusercontent.com/google/fonts/16680f8688ffcd467d2eb2146a9ce0343404581d/ofl/lato/"
FONTS = {
    "DejaVuSansMono-Bold.ttf": (DEJAVU, "baada9a5172fe20886251aff0433fc38461912d5daf07287e7bee56620a8da96"),
    "Lato-Bold.ttf": (LATO, "8a0aace75d33794eece4b28187bfc1df0bbd2888b5d8a56e01788c8d65d16be1"),
    "Lato-BoldItalic.ttf": (LATO, "62c1b7f0d2e74b45960154c3520efc337b553db0961bfdc950d5618334596cc8"),
    "DejaVuSans.ttf": (DEJAVU, "3fdf69cabf06049ea70a00b5919340e2ce1e6d02b0cc3c4b44fb6801bd1e0d22"),
    "NanumGothic-Regular.ttf": (NANUM, "76f45ef4a6bcff344c837c95a7dcc26e017e38b5846d5ae0cdcb5b86be2e2d31"),
    "DejaVuSans-Bold.ttf": (DEJAVU, "b184b89e3c1075f22f6b71575b6fc20d4972b3cfd3b23322ca6fd596dcaef167"),
    "DejaVuSansMono.ttf": (DEJAVU, "602ec86b8948cfcd956482fe64f94c36c867770149ef2f791d4613f443bcecb3"),
}


def download(url):
    for delay in (1, 2, 4, None):
        try:
            with urllib.request.urlopen(url, timeout=60) as response:
                return response.read(4 * 1024 * 1024)
        except urllib.error.HTTPError as e:
            e.close()
            if not 500 <= e.code < 600 or delay is None:
                raise
        except (OSError, IncompleteRead):
            if delay is None:
                raise
        time.sleep(delay)


def prepare(folder):
    folder.mkdir(parents=True, exist_ok=True)
    for name, (base, expected) in FONTS.items():
        target = folder / name
        if target.exists() and hashlib.sha256(target.read_bytes()).hexdigest() == expected:
            continue
        data = download(base + name)
        if hashlib.sha256(data).hexdigest() != expected:
            raise ValueError(f"Unexpected font SHA-256 for {name}")
        target.write_bytes(data)


if __name__ == "__main__":
    prepare(Path("artifacts/fonts"))
