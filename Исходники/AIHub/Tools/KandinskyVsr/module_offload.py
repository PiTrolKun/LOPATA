"""Optional sequential GPU residency for the pinned Kandinsky SR pipeline."""

from collections.abc import Iterator, Sequence
from contextlib import contextmanager

from torch import device as TorchDevice
from torch.nn import Module


class ModuleOffload:
    """Keep weights in RAM except while their pipeline stage runs."""

    strategy = "module"

    def __init__(self, device: str | TorchDevice) -> None:
        self.device = TorchDevice(device)
        self.modules: dict[str, Module] = {}
        self.resident: set[str] = set()

    def register(self, name: str, module: Module) -> None:
        self.modules[name] = module

    def release(self, *names: str) -> None:
        for name in names:
            if name in self.resident:
                self.modules[name].to("cpu")
                self.resident.remove(name)

    @contextmanager
    def use(self, *names: str, prefetch: str | Sequence[str] | None = None) -> Iterator[None]:
        moved: list[str] = []
        try:
            for name in names:
                if name not in self.resident:
                    self.resident.add(name)
                    moved.append(name)
                    self.modules[name].to(self.device)
            yield
        finally:
            self.release(*reversed(moved))
