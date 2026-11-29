"""Validate the raw cache/view counters without attributing retained bytes."""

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
