import unittest

from retention_evidence_counts import validate_counts


def fixture():
    return [{},
            dict(cacheEntries=0, cacheRowWeight=0, observedViews=0, evictedStillAlive=0),
            dict(cacheEntries=2, cacheRowWeight=200, observedViews=4, evictedStillAlive=2),
            dict(cacheEntries=2, cacheRowWeight=200, observedViews=4, evictedStillAlive=0),
            dict(observedViews=4, evictedStillAlive=0, baselineManagedBytes=100)]


class RetentionCountsTests(unittest.TestCase):
    def test_valid_sequence_and_gc_changes(self):
        records = fixture()
        validate_counts(records)
        records[-2]["evictedStillAlive"] = 1
        validate_counts(records)

    def test_legacy_without_raw_counters(self):
        validate_counts([{}, {}, {}, {"observedViews": 4}])

    def test_modern_report_requires_counters(self):
        records = fixture()
        records[1:-1] = [{}, {}, {}]
        with self.assertRaises(ValueError):
            validate_counts(records)

    def test_partial_legacy_counters_rejected(self):
        with self.assertRaises(ValueError):
            validate_counts([{}, {"observedViews": 0}, {}, {"observedViews": 4}])

    def test_negative_boolean_float_and_missing_counters(self):
        for value in (-1, True, 2.0, "2"):
            with self.subTest(value=value):
                records = fixture()
                records[2]["cacheEntries"] = value
                with self.assertRaises(ValueError):
                    validate_counts(records)
        records = fixture()
        del records[2]["cacheRowWeight"]
        with self.assertRaises(ValueError):
            validate_counts(records)

    def test_decreasing_observed_impossible_alive_and_final_mismatch(self):
        for index, key, value in [(3, "observedViews", 3), (2, "evictedStillAlive", 5),
                                  (-1, "observedViews", 5)]:
            with self.subTest(index=index, key=key):
                records = fixture()
                records[index][key] = value
                with self.assertRaises(ValueError):
                    validate_counts(records)


if __name__ == "__main__":
    unittest.main()
