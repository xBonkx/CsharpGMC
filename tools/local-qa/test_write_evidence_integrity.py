import unittest

from write_evidence_integrity import validate_report_integrity


def fixture():
    return {"pass": 2, "fail": 0, "skip": 1,
            "scenarios": [{"Scenario": "single", "Status": "PASS"},
                          {"Scenario": "batch", "Status": "PASS"},
                          {"Scenario": "optional", "Status": "SKIP"}],
            "write_evidence": [{"Operation": "single", "StartedTimestamp": 0,
                                "ReadbackFinishedTimestamp": 10},
                               {"Operation": "batch", "StartedTimestamp": 10,
                                "ReadbackFinishedTimestamp": 20}]}


class ReportIntegrityTests(unittest.TestCase):
    def test_valid_v2_and_minimal_v1(self):
        data = fixture()
        validate_report_integrity(data, 2)
        del data["pass"], data["skip"]
        validate_report_integrity(data, 1)
        with self.assertRaises(ValueError):
            validate_report_integrity(data, 2)

    def test_duplicate_and_invalid_outcome(self):
        for name, status in [("single", "SKIP"), ("other", "FAIL"),
                             ("other", "UNKNOWN"), (" ", "PASS")]:
            with self.subTest(name=name, status=status):
                data = fixture()
                data["scenarios"].append({"Scenario": name, "Status": status})
                with self.assertRaises(ValueError):
                    validate_report_integrity(data, 1)

    def test_aggregate_counts_must_reconcile(self):
        for key, bad in [("pass", 1), ("fail", False), ("skip", 0), ("pass", True)]:
            with self.subTest(key=key, bad=bad):
                data = fixture()
                data[key] = bad
                with self.assertRaises(ValueError):
                    validate_report_integrity(data, 2)

    def test_cross_operation_overlap_or_invalid_clock(self):
        for start in (9, True, -1, 21):
            with self.subTest(start=start):
                data = fixture()
                data["write_evidence"][1]["StartedTimestamp"] = start
                with self.assertRaises(ValueError):
                    validate_report_integrity(data, 2)
        data = fixture()
        data["write_evidence"].reverse()
        with self.assertRaises(ValueError):
            validate_report_integrity(data, 2)


if __name__ == "__main__":
    unittest.main()
