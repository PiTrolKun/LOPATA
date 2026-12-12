"""NumPy-only motion signal checks. Supply --archive <cycle3> for the frozen H3 traces."""
from pathlib import Path
import sys
import unittest

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "Исходники" / "AIHub" / "Tools"))
from deno_motion_signal import MotionSignal


def shot(size, fraction, target=3, turn=False):
    """Textured panorama with one band optionally stuck to the camera."""
    rng = np.random.default_rng(42)
    h, w = (18 * size, 32 * size)
    phase = rng.uniform(-np.pi, np.pi, (4, 1, h, 1))
    speed = np.ones((h, w))
    speed[target * h // 6:(target + 1) * h // 6] = fraction
    time = (np.arange(37) - 18)[None, :, None, None] / 10
    x = np.arange(w) / size - time * speed
    y = np.sin(.8 * x + phase) + .5 * np.cos(1.7 * x - phase)
    y = y.astype(np.float32)[None]
    return y.swapaxes(-1,-2) if turn else y


class Detection(unittest.TestCase):
    def test_pans_and_uneven_camera_motion(self):
        for turn, band in ((False, 1), (False, 3), (True, 4)):
            with self.subTest(vertical=turn, band=band):
                signal = MotionSignal()
                slow = shot(2, .10, band, turn)
                fixed = shot(2, .30, band, turn)
                self.assertFalse(signal.observe(shot(1, 1, band, turn)))
                self.assertFalse(signal.observe(slow))
                self.assertFalse(signal.improved(fixed))
                self.assertTrue(signal.observe(slow))
                self.assertTrue(signal.improved(fixed))
                self.assertFalse(signal.improved(slow))
                self.assertFalse(signal.improved(shot(2, 0, band, turn)))
                self.assertFalse(signal.improved(fixed * .5))
                self.assertFalse(signal.improved(fixed[:, :, ::-1]))
                self.assertFalse(signal.improved(fixed[..., :-1]))
                self.assertFalse(signal.observe(shot(2, 1, band, turn)))
                self.assertFalse(signal.improved(fixed))

    def test_no_evidence(self):
        for low, high in ((shot(1, 1), shot(2, 1)), (shot(1, .10), shot(2, .10)),
                          (np.zeros_like(shot(1, 1)), np.zeros_like(shot(2, 1)))):
            signal = MotionSignal()
            for data in (low, low, high, high, high):
                self.assertFalse(signal.observe(data))

    def test_incomplete_or_invalid_history(self):
        signal = MotionSignal()
        slow = shot(2, .10)
        corrupt = slow.copy()
        corrupt[0, 0, 0, 0, 0] = np.nan
        for data in (shot(1, 1), slow, corrupt, slow, slow, slow[:, :, :8], slow[0]):
            self.assertFalse(signal.observe(data))

    def test_frozen_sol(self):
        if ARCHIVE is None:
            self.skipTest("Pass --archive to check the saved H3 traces")
        from safetensors.numpy import load_file

        def read(scene, step):
            return load_file(ARCHIVE / scene / f"x{step:02}.safetensors")["video"]

        for scene, length, expected in (("forest-sol-base7", 15, [14, 15]), ("forest-sol-base8", 15, []),
                                        ("meadow-sol-base9", 15, []), ("artist-sol-base9", 30, [])):
            with self.subTest(scene=scene):
                signal = MotionSignal()
                flags = [i for i in range(1, length + 1) if signal.observe(read(scene, i))]
                self.assertEqual(flags, expected)
                if expected:
                    self.assertTrue(signal.improved(read("forest-sol-base6", 15)))
                    self.assertFalse(signal.improved(read("forest-sol-base8", 15)))
                    self.assertFalse(signal.improved(read(scene, 15)))


ARCHIVE = None
if __name__ == "__main__":
    if "--archive" in sys.argv:
        index = sys.argv.index("--archive")
        ARCHIVE = Path(sys.argv.pop(index + 1))
        sys.argv.pop(index)
    unittest.main()
