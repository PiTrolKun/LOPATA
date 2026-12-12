"""Deno continuation pins. Run with the managed CPU torch runtime and -B."""
from pathlib import Path
import sys
import unittest

import torch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "Исходники" / "AIHub" / "Tools"))
from h3_deno import _align_guide_grid
from h3_native import continuity_window


class PinGrid(unittest.TestCase):
    def test_raised_video_guide(self):
        self.assertEqual(continuity_window(39, 22, "masked"), (22, "guide"))
        for w, h in ((48, 27), (27, 48)):
            with self.subTest(width=w, height=h):
                video = torch.arange(24 * 7 * h * w, dtype=torch.float32).reshape(1, 24, 7, h, w)
                pin = {"video": video}
                guide = {"resolved_frame_index": 0, "latent": pin["video"]}
                audio = {"audio_latent": object()}
                metadata = {"minimax_keyframes": [guide, audio]}
                _align_guide_grid([[None, metadata]])
                z = guide["latent"]
                rows = z.reshape(1, 24, 7, (h + 1) // 2, 2, (w + 1) // 2, 2)
                self.assertEqual(rows.numel(), 24 * 7 * 48 * 28)
                self.assertTrue(torch.equal(z[..., :h, :w], video))
                self.assertTrue(torch.equal(z[..., -1, :w], video[..., -1, :]))
                self.assertTrue(torch.equal(z[..., :h, -1], video[..., :, -1]))
                self.assertIs(pin["video"], video)
                self.assertEqual(set(audio), {"audio_latent"})

    def test_even_grids_and_mask_only_pass_through(self):
        masked = {}
        _align_guide_grid([[None, masked]])
        self.assertEqual(masked, {})
        for w, h in ((32, 18), (48, 28), (64, 36), (96, 54), (54, 24),
                     (74, 32), (110, 48), (42, 32), (56, 42), (84, 64),
                     (62, 82), (36, 36), (48, 48), (72, 72)):
            for shape in ((h, w), (w, h)):
                video = torch.empty(1, 24, 2, *shape)
                guide = {"latent": video}
                _align_guide_grid([[None, {"minimax_keyframes": [guide]}]])
                self.assertIs(guide["latent"], video)


if __name__ == "__main__":
    unittest.main()
