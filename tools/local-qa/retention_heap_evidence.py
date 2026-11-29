"""Validate endpoint group attribution without inventing per-cycle measurements."""


def validate_heap_attribution(records):
    head, tail = records[0], records[-1]
    evidence = tail.get("heapAttribution")
    if evidence is None:
        return None
    if not isinstance(evidence, dict):
        raise ValueError("invalid heap attribution")
    if (evidence.get("run_id") != head["run_id"] or evidence.get("sha") != head["sha"] or
            evidence.get("method") != "managed-group-root-cut-v1"):
        raise ValueError("heap attribution identity mismatch")
    keys = ("processId", "targetCount", "rootedObjects", "remainingObjects", "rootedBytes",
            "remainingBytes", "shallowTargetBytes", "retainedGroupBytes")
    for key in keys:
        if type(evidence.get(key)) is not int or evidence[key] < 0:
            raise ValueError("invalid heap attribution counter")
    pid, count, objects, remaining, total, other, shallow, retained = (evidence[k] for k in keys)
    if (pid == 0 or count != tail["evictedStillAlive"] or objects == 0 or total == 0 or
            remaining > objects or other > total or retained != total - other or
            objects - remaining < count or retained < shallow or
            (count == 0 and (retained != 0 or shallow != 0 or remaining != objects)) or
            (count > 0 and shallow == 0)):
        raise ValueError("inconsistent heap attribution")
    return dict(evidence)
