"""Offline CPU smoke of the pinned FTW audio encoder and tokenizer on a sine wave."""

from hashlib import sha256
import os
import sys
from types import ModuleType


# goldhub/Ruach_Studio_Models_v2 at 5323010d588a09d917b689e681f5aad424a79673.
# The two .py files were reviewed. Only their verified bytes are imported as code.
MERT_FILES = {
    "config.json": (882, "f2e194895f58be3ddba327255db129ff0e3bee550cc0ecf08e4d22d79ce3bca3"),
    "preprocessor_config.json": (215, "fc7337f113b71062b8efd03f8a43a07aa769ce85c6a53fdc0b3bb90c299fe63f"),
    "configuration_mert2.py": (3860, "77b53ec9d7ee31a599d744fb006e812c7eeaf7390deb46e2f460cf8c17b00bd6"),
    "modeling_mert2.py": (17081, "b1a3174e5649c4b26b0c90d8626f0adacfbbba111a58ed3bb72ad651945a2f5c"),
}
MERT_WEIGHTS = (2529812848, "e6dd2ab187d6dd62b6521cd7d8f932e237acf0c5757745a7232082e28391350d")
TOKENIZER_WEIGHTS = (171305291, "d23c4f757a05f031134b8471ec84245ec2338966516e1a9e26a17ff300a5f87e")
SAMPLE_RATE = 24000
FRAME_RATE = 25
FEATURE_LAYER = 20
FEATURE_WIDTH = 1024
WINDOW = 512
VOCABULARY_SIZE = 32768


def verify_weights(path, pin):
    size, _ = pin
    with path.open("rb") as stream:
        if os.fstat(stream.fileno()).st_size != size:
            raise ValueError(f"{path.name} has an unexpected size.")


def verify_mert_files(directory):
    files = {}
    for name, (size, expected_hash) in MERT_FILES.items():
        with (directory / name).open("rb") as stream:
            data = stream.read(size + 1)
        if len(data) != size or sha256(data).hexdigest() != expected_hash:
            raise ValueError(f"{name} does not match the pinned MERT distribution.")
        files[name] = data
    return files


def load_model_class(sources):
    package_name = "_lopata_ftw_pinned_mert2"
    package = ModuleType(package_name)
    package.__path__ = []
    sys.modules[package_name] = package
    for module_name in ("configuration_mert2", "modeling_mert2"):
        filename = f"{module_name}.py"
        module = ModuleType(f"{package_name}.{module_name}")
        module.__package__ = package_name
        module.__file__ = filename
        sys.modules[module.__name__] = module
        exec(compile(sources[filename], filename, "exec"), module.__dict__)
    return sys.modules[f"{package_name}.modeling_mert2"].MERT2Model


def rebuild_rotary_buffers(torch, model):
    for layer in model.modules():
        if all(hasattr(layer, attribute) for attribute in ("inv_freq", "head_dim", "base")):
            frequencies = torch.arange(0, layer.head_dim, 2, dtype=torch.float32)
            layer.inv_freq = 1.0 / (layer.base ** (frequencies / layer.head_dim))
            layer._cos = None
            layer._sin = None
            layer._sequence_length = 0
            layer._cache_device = None
