"""The emulator must prove progress through the run, even on a GPU-less image."""
import struct
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import build
import device

from device import check_session


def sample():
    events = [
        {"event": "start", "copied": True, "bytes": 123, "memory": 300, "startMs": 10},
        {"event": "hash", "game": "relay", "tick": 535, "value": "a"*64},
        {"event": "hash", "game": "wick", "tick": 1273, "value": "b"*64},
        {"event": "image", "game": "relay", "pass": True},
        {"event": "image", "game": "wick", "pass": True},
        {"event": "audio", "open": True},
        {"event": "ready", "gpu": True, "frames": 12, "medianMs": 16, "p95Ms": 17, "cpuMs": 3},
        {"event": "androidTouch", "kind": "Down"},
        {"event": "androidTouch", "kind": "Up"},
        {"event": "touch", "finger": True, "mouse": True, "pressed": True}
    ]
    for i in range(3):
        for name in ["pause", "resume", "present"]:
            events.append({"event": name, "tick": 15+i, "hash": str(i)*64, "gpu": True})
    events += [{"event": "rgb", "tick": 15+i, "rgb": {"pass": True}} for i in range(3)]
    return events


class AlignmentTests(unittest.TestCase):
    def test_smallest_load_segment(self):
        elf = bytearray(64 + 3*56)
        elf[:6] = b"\x7fELF\x02\x01"
        struct.pack_into("<Q", elf, 32, 64)
        struct.pack_into("<HH", elf, 54, 56, 3)
        for i, (kind, alignment) in enumerate([(1, 0x4000), (4, 8), (1, 0x1000)]):
            struct.pack_into("<I44xQ", elf, 64 + i*56, kind, alignment)
        self.assertEqual(0x1000, build.min_load_alignment(elf))
        self.assertIsNone(build.min_load_alignment(b"not an ELF file"))

    def test_local_zip_header(self):
        with tempfile.TemporaryFile() as stream, zipfile.ZipFile(stream, "w") as archive:
            entry = zipfile.ZipInfo("lib.so")
            entry.extra = struct.pack("<HH4x", 1, 4)
            archive.writestr(entry, b"content")
            archive.writestr("packed.so", b"packed", zipfile.ZIP_DEFLATED)
            entry.extra = b""  # The central directory can differ from the local header.
            self.assertEqual(4, build.zip_alignment(stream, entry))  # 30 + 6 + 8 = 44
            self.assertIsNone(build.zip_alignment(stream, archive.getinfo("packed.so")))


class DeviceTests(unittest.TestCase):
    expected = {"relay": "a"*64, "wick": "b"*64}

    def test_timing_and_forced_failure_evidence(self):
        good = {"gpu": True, "frames": 5, "medianMs": 16, "p95Ms": 20, "cpuMs": 4}
        device.check_timing(good)
        for wrong in [{"frames": 0}, {"frames": 601}, {"p95Ms": 9}, {"cpuMs": -1}]:
            with self.assertRaises(ValueError):
                device.check_timing(good | wrong)
        failure = [{"event": "unavailable", "error": "SDL GPU: no driver", "forced": True},
                   {"event": "card", "visibleError": "SDL GPU: no driver", "fits": True}]
        device.check_failure_card(failure)
        for wrong in [{"visibleError": ""}, {"fits": False}]:
            with self.assertRaises(ValueError):
                device.check_failure_card([failure[0], failure[1] | wrong])

    def test_focus_is_the_actual_input_window(self):
        background = ("mCurrentFocus=Window{abcd u0 NotificationShade}\n"
                      "mFocusedApp=ActivityRecord{abcd dev.engine.probe/.ProbeActivity}")
        self.assertFalse(device.probe_focused(background))
        self.assertFalse(device.probe_focused("mCurrentFocus=null"))
        self.assertTrue(device.probe_focused(
            "  mCurrentFocus=Window{abcd u0 dev.engine.probe/dev.engine.probe.ProbeActivity}"))

    def test_only_the_system_fullscreen_tip_can_be_dismissed(self):
        self.assertTrue(device.fullscreen_tip(
            "  mCurrentFocus=Window{1dd95d u0 ImmersiveModeConfirmation}"))
        for other in ["mCurrentFocus=Window{f00 u0 PermissionController}",
                      "mCurrentFocus=Window{f00 u0 other.app/.ImmersiveModeConfirmation}",
                      "mFocusedApp=Window{f00 u0 ImmersiveModeConfirmation}"]:
            self.assertFalse(device.fullscreen_tip(other))

    def test_no_capture_outside_the_probe(self):
        with patch.object(device, "adb", return_value="mCurrentFocus=Window{f00 u0 Launcher}"), \
                patch.object(device.subprocess, "check_output") as capture:
            with self.assertRaises(ValueError):
                device.screen(1, {"top": 90, "bottom": 290})
            capture.assert_not_called()

    def test_complete(self):
        check_session(sample(), self.expected, True)

    def test_reject_incomplete_or_divergent(self):
        for field, index, value in [("value", 1, "0"*64), ("pass", 3, False),
                                    ("tick", 11, 16), ("hash", 12, "x"), ("copied", 0, False)]:
            with self.subTest(field=field):
                events = sample()
                events[index][field] = value
                with self.assertRaises(ValueError):
                    check_session(events, self.expected, True)
        for events in [[], sample()[:-4], sample()[:-1], sample()+[{"event": "error"}]]:
            with self.assertRaises(ValueError):
                check_session(events, self.expected, True)

    def test_android_and_sdl_must_both_receive_tap(self):
        for remove in ["androidTouch", "touch"]:
            with self.subTest(remove=remove), self.assertRaises(ValueError):
                check_session([e for e in sample() if e["event"] != remove], self.expected, True)

    def test_rgb_evidence_at_each_resume(self):
        events = sample()
        with self.assertRaises(ValueError):
            check_session(events[:-1], self.expected, True)
        events[-1]["rgb"]["pass"] = False
        with self.assertRaises(ValueError):
            check_session(events, self.expected, True)

    def test_no_gpu_requires_reason(self):
        events = [e for e in sample() if e["event"] not in ("image", "rgb")]
        for event in events:
            if "gpu" in event:
                event["gpu"] = False
                if event["event"] == "ready":
                    event["frames"] = 0
        with self.assertRaises(ValueError):
            check_session(events, self.expected, True)
        events.insert(3, {"event": "unavailable", "error": "Vulkan unsupported"})
        check_session(events, self.expected, True)


if __name__ == "__main__":
    unittest.main()
