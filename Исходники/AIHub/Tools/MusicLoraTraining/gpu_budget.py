"""Cooperative pacing for one stream of synchronous GPU work on the research stand."""

from collections import deque
import math
import time


class GpuBudgetExceeded(RuntimeError):
    """A chunk or sampling window exceeded the cooperative budget."""


class GpuBudgetStopped(RuntimeError):
    """A stop was requested with no GPU work from the current chunk outstanding."""


class GpuBudget:
    """Account for wall time through stream synchronization, including host overhead.

    The windows overlap, so the estimate also covers one-second samples that start
    at an arbitrary offset. Measure WDDM GPU utilization separately. This helper
    controls submission and cannot limit instantaneous GPU utilization or bound a
    CUDA launch once it is in flight.
    """

    def __init__(
        self,
        *,
        target_fraction=0.35,
        max_chunk_seconds=0.05,
        window_seconds=1.0,
        limit_fraction=0.50,
        should_stop=None,
        clock=time.monotonic,
        sleep=time.sleep,
    ):
        if not (0 < target_fraction < limit_fraction <= 1):
            raise ValueError("The pacing target must be below the sampling limit.")
        if not math.isfinite(window_seconds) or not (0 < max_chunk_seconds <= window_seconds):
            raise ValueError("The chunk bound and sampling window must be positive and finite.")
        if target_fraction + max_chunk_seconds / window_seconds > limit_fraction + 1e-9:
            raise ValueError("Leave budget for a partial chunk at the edge of a sampling window.")

        self.target_fraction = target_fraction
        self.max_chunk_seconds = max_chunk_seconds
        self.window_seconds = window_seconds
        self.limit_fraction = limit_fraction
        self._should_stop = should_stop
        self._clock = clock
        self._sleep = sleep
        self._ready_at = None
        self._intervals = deque()
        self._window_active = 0.0
        self._chunks = 0
        self._active_seconds = 0.0
        self._cooldown_seconds = 0.0
        self._peak_chunk_seconds = 0.0
        self._peak_window_fraction = 0.0

    def run_chunk(self, action, synchronize=None):
        """Run one bounded submission and drain its stream before releasing it.

        The callback must dispatch only work covered by `synchronize`. If omitted,
        the callback itself must wait for completion before returning.
        """
        self._check_limits()
        self._wait_for_turn()
        started = self._clock()
        try:
            result = action()
        finally:
            try:
                if synchronize is not None:
                    synchronize()
            finally:
                self._record(started, self._clock())
        self._check_limits()
        self._wait_for_turn()
        return result

    def _record(self, started, ended):
        active = ended - started
        self._chunks += 1
        self._active_seconds += active
        self._peak_chunk_seconds = max(self._peak_chunk_seconds, active)
        self._ready_at = ended + active * (1 / self.target_fraction - 1)

        self._intervals.append((started, ended))
        self._window_active += active
        earliest = ended - self.window_seconds
        while self._intervals[0][1] <= earliest:
            old_start, old_end = self._intervals.popleft()
            self._window_active -= old_end - old_start
        overlap_before_window = max(0.0, earliest - self._intervals[0][0])
        fraction = (self._window_active - overlap_before_window) / self.window_seconds
        self._peak_window_fraction = max(self._peak_window_fraction, fraction)

    def _check_limits(self):
        if self._peak_window_fraction > self.limit_fraction + 1e-9:
            raise GpuBudgetExceeded(
                f"GPU callback time reached {self._peak_window_fraction:.1%} of the "
                f"{self.window_seconds:g} s sampling window. Limit {self.limit_fraction:.0%}."
            )
        if self._peak_chunk_seconds > self.max_chunk_seconds + 1e-9:
            raise GpuBudgetExceeded(
                f"A GPU chunk occupied {self._peak_chunk_seconds:.4f} s. "
                f"Maximum configured chunk {self.max_chunk_seconds:.4f} s."
            )

    def _wait_for_turn(self):
        while True:
            if self._should_stop is not None and self._should_stop():
                raise GpuBudgetStopped("Stop requested at a GPU chunk boundary.")
            if self._ready_at is None:
                return
            now = self._clock()
            remaining = self._ready_at - now
            if remaining <= 1e-9:
                return
            interval = remaining if self._should_stop is None else min(remaining, 0.05)
            self._sleep(interval)
            self._cooldown_seconds += self._clock() - now

    def summary(self):
        return {
            "control": "cooperative-synchronous-chunks",
            "hardware_cap": False,
            "target_active_fraction": self.target_fraction,
            "sampling_window_seconds": self.window_seconds,
            "window_limit_fraction": self.limit_fraction,
            "max_chunk_seconds": self.max_chunk_seconds,
            "chunks": self._chunks,
            "active_seconds": self._active_seconds,
            "cooldown_seconds": self._cooldown_seconds,
            "peak_chunk_seconds": self._peak_chunk_seconds,
            "peak_rolling_active_fraction": self._peak_window_fraction,
            "chunk_span_exceeded": self._peak_chunk_seconds > self.max_chunk_seconds + 1e-9,
            "window_limit_exceeded": self._peak_window_fraction > self.limit_fraction + 1e-9,
        }
