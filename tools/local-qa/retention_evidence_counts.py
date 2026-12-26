"""Validate the raw cache/view counters without attributing retained bytes."""

import math

COUNTERS = ("cacheEntries", "cacheRowWeight", "observedViews", "evictedStillAlive")


def count(value):
    if type(value) is not int or value < 0:
        raise ValueError("invalid retention counter")
    return value


def validate_counts(records):
    """Older reports without any counters remain unverified, not fabricated."""
    samples = records[1:-1]
    tail = records[-1]
    modern = any(key in tail for key in (
        "baselineManagedBytes", "postGcManagedBytes", "managedHeapDeltaBytes",
        "managedHeapDeltaScope", "controlledOrdering"))
    present = any(key in row for row in samples for key in COUNTERS)
    if not modern and not present:
        return
    previous = 0
    for row in samples:
        if not all(key in row for key in COUNTERS):
            raise ValueError("missing raw retention counters")
        _, _, observed, alive = (count(row[key]) for key in COUNTERS)
        if observed < previous or alive > observed:
            raise ValueError("inconsistent raw retention counters")
        previous = observed
    # The producer never adds another observed view after the final sample.
    # Alive counts can change during GC, so do not equate that count to a snapshot.
    if count(tail["observedViews"]) != previous:
        raise ValueError("final observed view count differs from raw samples")

# The producer samples cumulative process allocations and GC pause time
# beside two reported interval metrics. No previous cumulative sample was
# saved for baseline; only later deltas can be independently recomputed.
_RESOURCE_MEMORY = ("AllocatedBytes", "GcPauseMs")
_RESOURCE_DELTAS = ("allocationBytesPerSecond", "gcPauseDeltaMs")


def nonnegative_number(value):
    if type(value) not in (int, float) or value < 0:
        raise ValueError("invalid retention resource metric")
    try:
        if math.isfinite(value):
            return value
    except OverflowError:
        pass
    raise ValueError("invalid retention resource metric")


def validate_resource_deltas(records):
    samples = records[1:-1]
    if not any(any(key in row for key in _RESOURCE_DELTAS) or
               any(key in row["memory"] for key in _RESOURCE_MEMORY)
               for row in samples):
        return  # Legacy resource counters absent; no invented evidence.

    previous = None
    for row in samples:
        memory = row["memory"]
        if not (all(key in memory for key in _RESOURCE_MEMORY) and
                all(key in row for key in _RESOURCE_DELTAS)):
            raise ValueError("partial raw retention resource evidence")
        allocated = count(memory["AllocatedBytes"])
        if allocated > 2**63 - 1:
            raise ValueError("invalid cumulative allocation counter")
        pause = nonnegative_number(memory["GcPauseMs"])
        rate = nonnegative_number(row["allocationBytesPerSecond"])
        delta_pause = nonnegative_number(row["gcPauseDeltaMs"])
        elapsed = (row["finishedTimestamp"] - row["startedTimestamp"]) / row["stopwatchFrequency"]
        if elapsed < 0 or (elapsed == 0 and rate != 0):
            raise ValueError("invalid zero-duration allocation rate")
        if previous is None:
            # Bounds only: the preceding sample was not serialized. Never
            # invent a zero allocation/pause starting point for baseline.
            if delta_pause > pause or (elapsed > 0 and rate > allocated / elapsed and
                                      not math.isclose(rate, allocated / elapsed, rel_tol=1e-12, abs_tol=1e-9)):
                raise ValueError("baseline resource delta exceeds cumulative counter")
        else:
            old_allocated, old_pause = previous
            if allocated < old_allocated or pause < old_pause:
                raise ValueError("decreasing cumulative retention resource counter")
            expected_rate = (allocated - old_allocated) / elapsed if elapsed > 0 else 0
            if not (math.isclose(rate, expected_rate, rel_tol=1e-12, abs_tol=1e-9) and
                    math.isclose(delta_pause, pause - old_pause, rel_tol=1e-12, abs_tol=1e-9)):
                raise ValueError("retention resource delta differs from raw samples")
        previous = allocated, pause
