"""Prepare a private FTW study manifest from explicitly selected local audio."""

import os
from pathlib import Path, PureWindowsPath
import stat


AUDIO_SUFFIXES = {".aac", ".aif", ".aiff", ".ape", ".flac", ".m4a", ".mp3",
                  ".ogg", ".opus", ".wav", ".wma", ".wv"}
PROBE_FORMATS = "aac,aiff,ape,asf,flac,mov,mp3,ogg,wav,wv"


class InputError(Exception):
    """A validation error that can be reported without revealing private paths."""


def is_link_like(info):
    attributes = getattr(info, "st_file_attributes", 0)
    return stat.S_ISLNK(info.st_mode) or bool(attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def check_path_components(path):
    for component in (*reversed(path.parents), path):
        try:
            info = component.lstat()
        except FileNotFoundError:
            continue
        if is_link_like(info):
            raise InputError("Linked paths and Windows reparse points are excluded.")


def checked_absolute_path(path):
    if not path.is_absolute():
        raise InputError("An absolute path is required for the selected location.")
    normalized = Path(os.path.abspath(path))
    check_path_components(normalized)
    return normalized


def audio_from_entry(root, line):
    relative = PureWindowsPath(line)
    if (relative.anchor or not relative.parts or ".." in relative.parts
            or any(":" in name or name.endswith((".", " "))
                   or PureWindowsPath(name).is_reserved() for name in relative.parts)):
        raise InputError("The selection must contain plain relative audio paths.")
    path = root.joinpath(*relative.parts)
    check_path_components(path)
    if path.suffix.casefold() not in AUDIO_SUFFIXES or not path.is_file():
        raise InputError("A selected audio file is missing or uses an unsupported extension.")
    return path
