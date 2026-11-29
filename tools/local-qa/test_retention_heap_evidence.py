import unittest

from retention_heap_evidence import validate_heap_attribution


def fixture(count=2):
    return [{"run_id": "test-run", "sha": "a" * 40}, {
        "evictedStillAlive": count,
        "heapAttribution": dict(run_id="test-run", sha="a" * 40, method="managed-group-root-cut-v1",
                                processId=123, targetCount=count, rootedObjects=20,
                                remainingObjects=15 if count else 20, rootedBytes=1000,
                                remainingBytes=600 if count else 1000, shallowTargetBytes=200 if count else 0,
                                retainedGroupBytes=400 if count else 0)}]


class HeapAttributionTests(unittest.TestCase):
    def test_exact_group_and_zero_target(self):
        self.assertEqual(validate_heap_attribution(fixture())["retainedGroupBytes"], 400)
        self.assertEqual(validate_heap_attribution(fixture(0))["retainedGroupBytes"], 0)

    def test_missing_is_unverified(self):
        self.assertIsNone(validate_heap_attribution([{}, {}]))
        self.assertIsNone(validate_heap_attribution([{}, {"heapAttribution": None}]))

    def test_inconsistent_or_wrong_run_rejected(self):
        for key, invalid in [("run_id", "other"), ("sha", "b" * 40), ("method", "heap-delta"),
                             ("processId", 0), ("targetCount", 1), ("rootedObjects", 0),
                             ("remainingObjects", 19), ("remainingBytes", 500),
                             ("retainedGroupBytes", 399), ("shallowTargetBytes", 401),
                             ("shallowTargetBytes", 0), ("retainedGroupBytes", True)]:
            with self.subTest(key=key, invalid=invalid):
                rows = fixture()
                rows[-1]["heapAttribution"][key] = invalid
                with self.assertRaises(ValueError):
                    validate_heap_attribution(rows)

    def test_zero_target_cannot_claim_retained_bytes(self):
        rows = fixture(0)
        rows[-1]["heapAttribution"].update(remainingBytes=999, retainedGroupBytes=1)
        with self.assertRaises(ValueError):
            validate_heap_attribution(rows)


if __name__ == "__main__":
    unittest.main()
