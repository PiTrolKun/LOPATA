"""Path and isolation contracts. The actual Numba JIT is exercised in the installed runtime."""
import os
from pathlib import Path
import runpy
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

TOOLS = Path(__file__).resolve().parents[2] / "Исходники" / "AIHub" / "Tools"
sys.path.insert(0, str(TOOLS))
import song_clip_geek as geek


class SuppliedLocator:
    def __init__(self, func, source):
        self.path = source

    def get_cache_path(self):
        return self.path

    def ensure_cache_path(self):
        raise PermissionError(13, "denied", self.get_cache_path())


with patch.dict(sys.modules, {"numba.core.caching": SimpleNamespace(UserProvidedCacheLocator=SuppliedLocator)}):
    module = runpy.run_path(str(TOOLS / "song_clip_numba.py"))
windows_path = module["windows_path"]
cache_path = module["cache_path"]
Locator = module["SongClipCacheLocator"]


class BeatCacheTests(unittest.TestCase):
    def test_extends_the_entire_windows_path_before_numba_appends_filenames(self):
        for root, extended in ((r"D:\папка с пробелами\🎞", r"\\?\D:\папка с пробелами\🎞"),
                               (r"\\server\share\путь", r"\\?\UNC\server\share\путь")):
            for value in (root, extended):
                self.assertEqual(windows_path(value + r"\numba-cache"), extended + r"\numba-cache")
        for invalid in ("relative", "D:local", r"D:\job\..\escape", r"\\.\pipe\bad", r"\\?\GLOBALROOT\Device"):
            with self.assertRaises(ValueError):
                windows_path(invalid)

    def test_fails_closed_outside_the_job_and_preserves_a_failed_write(self):
        with tempfile.TemporaryDirectory() as folder:
            job = Path(folder) / "job"
            job.mkdir()
            target = job / "numba-cache" / "core_123"
            for other in (job / "other", job.parent / "numba-cache" / "core_123", target / "child"):
                with self.assertRaises(ValueError):
                    cache_path(job, other)
            with patch.dict(os.environ, {"LOPATA_SONG_CLIP_JOB": str(job)}):
                locator = Locator(None, target)
                expected = windows_path(target) if os.name == "nt" else str(target)
                self.assertEqual(locator.get_cache_path(), expected)
                with self.assertRaisesRegex(module["SongClipBeatCacheError"], "SongClip Numba cache:.*denied") as error:
                    locator.ensure_cache_path()
                self.assertIsInstance(error.exception.__cause__, PermissionError)

    def test_geek_assigns_its_own_cache_before_loading_the_segmenter(self):
        with tempfile.TemporaryDirectory() as folder:
            job = Path(folder) / "attempt"
            job.mkdir()
            request = dict(job=str(job), analysisLibraries=folder, libraries=folder, ffprobe="probe")

            def check(_):
                self.assertEqual(Path(os.environ["NUMBA_CACHE_DIR"]), job / "numba-cache")
                raise InterruptedError()

            with patch.dict(os.environ, {"NUMBA_CACHE_DIR": "shared"}), patch.object(sys, "path", list(sys.path)), \
                    patch.object(geek, "identity", return_value={}), patch.object(geek, "load_author", side_effect=check), \
                    self.assertRaises(InterruptedError):
                geek.analyze(request)
