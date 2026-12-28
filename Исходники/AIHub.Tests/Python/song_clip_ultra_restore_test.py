"""CPU-only checks of the V1 frame provider, cancellation and ownership."""
from pathlib import Path
import gc
import sys
import unittest
import weakref

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_ultra3_stream as stream

try:
    import torch
except ImportError:
    torch = None


class RestoreMemory(unittest.TestCase):
    def test_device_and_process_budget(self):
        mib = 1024**2
        shape = (1, 3, 341, 512, 512)
        def size(free, limit, allocated, reserved):
            return stream.portion(shape, dict(free=free*mib, limit=limit*mib,
                                              allocated=allocated*mib, reserved=reserved*mib))
        self.assertEqual(341, size(4000, 10000, 5000, 5500))
        self.assertEqual(16, size(4000, 6000, 5000, 5500))
        self.assertEqual(16, size(1900, 10000, 5000, 5500))
        self.assertEqual(341, size(1600, 10000, 5000, 6100))
        self.assertEqual(16, size(0, 5000, 5000, 5000))

    @unittest.skipIf(torch is None, "Install-free test requires the local PyTorch runtime")
    def test_boundary_backtracking_and_last_frame(self):
        for count in (1, 15, 16, 17, 33, 109, 321, 341):
            for height, width in ((5, 11), (12, 9)):
                source = torch.rand(1, 3, count, height, width * 2, dtype=torch.float16)[..., ::2]
                frames = stream._Frames(source, "cpu", 16)
                for n in range(count + 3):
                    for i in [n, max(0, n-3), n]:
                        self.assertTrue(torch.equal(frames(i), source[:, :, min(i, count-1)].float()))
                self.assertEqual((count + 15)//16, frames.copies)
                frames.close()
                self.assertIsNone(frames.source)
                self.assertEqual({}, frames.pages)

    @unittest.skipIf(torch is None, "Requires the local PyTorch runtime")
    def test_lifetime_without_cyclic_gc(self):
        class Decoder:
            def __init__(self, mode, frames):
                self.mode = mode
                self.lq_frame = frames
                self.seq = [self.decode]
                refs.append(weakref.ref(self))

            def decode(self, latent):
                frame = self.lq_frame(0) + latent
                if self.mode == "memory":
                    raise MemoryError()
                if self.mode == "cancel":
                    raise GeneratorExit()
                return [frame]

            def flush(self):
                flush.append(1)
                return [self.lq_frame(1)]

        enabled = gc.isenabled()
        gc.disable()
        try:
            for mode in ("finish", "memory", "cancel"):
                refs, flush = [], []
                def run():
                    source = torch.ones(1, 3, 2, 8, 8, dtype=torch.float16)
                    refs.append(weakref.ref(source))
                    frames = stream._Frames(source, "cpu", 16)
                    latent = torch.zeros(1, 3, 1, 8, 8)
                    return stream._decode(Decoder, mode, latent, frames, torch)
                if mode == "finish":
                    self.assertEqual(2, run().shape[2])
                    self.assertEqual([1], flush)
                else:
                    with self.assertRaises(MemoryError if mode == "memory" else GeneratorExit):
                        run()
                    self.assertEqual([], flush)
                self.assertTrue(all(r() is None for r in refs))
        finally:
            if enabled:
                gc.enable()


if __name__ == "__main__":
    unittest.main()
