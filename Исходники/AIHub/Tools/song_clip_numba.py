"""Job-local cache locator for the pinned SongClip beat-analysis runtime."""
import os
from pathlib import Path, PureWindowsPath
import re

from numba.core.caching import UserProvidedCacheLocator
from song_clip_motion_state import contained, reject_links


class SongClipBeatCacheError(RuntimeError):
    """Keep write failures distinct from unavailable audio or an invalid path."""


def windows_path(path):
    # Even a short directory can get a long .<index>.nbc.tmp.<uuid> suffix.
    value = str(PureWindowsPath(path))
    if value[:8].upper() == "\\\\?\\UNC\\":
        value = "\\\\" + value[8:]
    elif value.startswith("\\\\?\\"):
        value = value[4:]
    full = PureWindowsPath(value)
    if not full.is_absolute() or ".." in full.parts or value.startswith(("\\\\.\\", "\\\\?\\")):
        raise ValueError("Invalid absolute SongClip cache path.")
    if full.drive.startswith("\\\\"):
        return "\\\\?\\UNC\\" + value[2:]
    if not re.fullmatch("[a-zA-Z]:", full.drive):
        raise ValueError("Unsupported SongClip cache drive.")
    return "\\\\?\\" + value


def cache_path(job, location):
    if os.name == "nt":
        job, location = windows_path(job), windows_path(location)
    parent = contained(job, "numba-cache")
    path = Path(location)
    if not path.is_absolute() or path.parent.resolve() != parent:
        raise ValueError("Numba cache is outside this SongClip job.")
    reject_links(path)
    return str(path)


class SongClipCacheLocator(UserProvidedCacheLocator):
    """Keep Numba's source keys, stamps and atomic writer, including on Windows."""

    def __init__(self, py_func, py_file):
        super().__init__(py_func, py_file)
        self.directory = cache_path(os.environ["LOPATA_SONG_CLIP_JOB"], super().get_cache_path())

    def get_cache_path(self):
        return self.directory

    def ensure_cache_path(self):
        try:
            super().ensure_cache_path()
        except OSError as error:
            # Numba normally swallows OSError here and tries another locator.
            raise SongClipBeatCacheError(f"SongClip Numba cache: {error}") from error
