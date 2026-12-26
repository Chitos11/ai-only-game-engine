"""Test network failure handling without network access."""
import hashlib
import io
from pathlib import Path
import sys
import tempfile
import urllib.error
from unittest.mock import patch, call

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import gpu_fonts


def check():
    target = {"font.ttf": ("test/", hashlib.sha256(b"valid").hexdigest())}
    with tempfile.TemporaryDirectory() as root, patch.object(gpu_fonts, "FONTS", target), \
            patch("urllib.request.urlopen") as get, patch("time.sleep") as wait:
        folder = Path(root)
        get.side_effect = [io.BytesIO(b"invalid")]
        try:
            gpu_fonts.prepare(folder)
            raise AssertionError("Unexpected SHA accepted")
        except ValueError:
            assert get.call_count == 1 and not wait.called and not list(folder.iterdir())

        get.side_effect = [urllib.error.HTTPError("test", 404, "", {}, None)]
        try:
            gpu_fonts.prepare(folder)
            raise AssertionError("Missing file accepted")
        except urllib.error.HTTPError:
            assert get.call_count == 2 and not wait.called

        get.side_effect = [urllib.error.HTTPError("test", 503, "", {}, None),
                           urllib.error.URLError("connection failed"), TimeoutError(), io.BytesIO(b"valid")]
        gpu_fonts.prepare(folder)
        gpu_fonts.prepare(folder)
        assert wait.call_args_list == [call(1), call(2), call(4)] and get.call_count == 6
        assert (folder / "font.ttf").read_bytes() == b"valid"


if __name__ == "__main__":
    check()
    print("Font retry, digest and reuse passed")
