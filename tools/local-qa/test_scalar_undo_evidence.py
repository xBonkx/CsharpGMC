import copy
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from uuid import UUID

from scalar_undo_evidence import validate


def sample(winner=5):
    attempts, cycles = [], []

    def step(p, c, start, end, applied=True):
        target = c if c < 5 else 0
        op = str(UUID(int=100 + len(attempts)))
        attempts.append(dict(Phase=p, Client=c, Document=10 if target < 3 else 20,
                             Position=target + 1, Session=str(UUID(int=1 + c)), Operation=op,
                             State="ConfirmedApplied" if applied else "Rejected", ErrorType=None,
                             SqlErrorNumber=None, AlreadyRecorded=False, Confirmed=applied,
                             Conflict=not applied, RequestStart=start, RequestEnd=end))
        return op

    def cycle(op, undo, value, read, restored):
        cycles.append(dict(Mutation=op, Undo=undo, Before="", After=value, UndoBefore=value,
                           UndoAfter="", MutationVerifiedAt=read, UndoVerifiedAt=restored))

    mutations = [step("independent", i, i, 9) for i in range(5)]
    for i, op in enumerate(mutations):
        undo = step("independent-undo", i, 11 + i * 4, 12 + i * 4)
        cycle(op, undo, f"scalar-five-{i}", 10, 13 + i * 4)
    contenders = {c: step("same-field", c, 32, 34, c == winner) for c in (5, 6)}
    cycle(contenders[winner], step("same-field-undo", winner, 36, 37),
          "scalar-conflict-left" if winner == 5 else "scalar-conflict-right", 35, 38)
    nonce = UUID(int=47).hex
    return dict(Status="PASS", FailureType="", Schema32Writer=True, ScalarFive=True,
                Nonce=nonce, Database="GmcSmetaPilot_SqlConcur_" + nonce[:12], DatabaseCreated=True, HostsTouched=False,
                ScalarFiveUnfinishedProviderPhases=[], ScalarFiveAttempts=attempts, ScalarFiveCycles=cycles)


class ScalarUndoTests(unittest.TestCase):
    def test_both_race_winners_and_unordered_results(self):
        for winner in (5, 6):
            r = sample(winner)
            r["ScalarFiveCycles"].reverse()
            r["ScalarFiveAttempts"].reverse()
            self.assertEqual(validate(r), 6)

    def test_missing_duplicate_unknown_or_borrowed_observations(self):
        r = sample()
        old = copy.deepcopy(r)
        del old["ScalarFiveCycles"]
        with self.assertRaises(KeyError):
            validate(old)
        for group, i, field, value in [
            ("ScalarFiveAttempts", 12, "Phase", "unknown"), ("ScalarFiveAttempts", 2, "State", "UnknownCommit"),
            ("ScalarFiveAttempts", 6, "AlreadyRecorded", True), ("ScalarFiveAttempts", 6, "Confirmed", False),
            ("ScalarFiveAttempts", 6, "Session", r["ScalarFiveAttempts"][0]["Session"]),
            ("ScalarFiveAttempts", 11, "SqlErrorNumber", 1205), ("ScalarFiveAttempts", 11, "ErrorType", "TimeoutException"),
            ("ScalarFiveAttempts", 11, "Conflict", False), ("ScalarFiveAttempts", 0, "RequestStart", True),
            ("ScalarFiveCycles", 0, "Undo", r["ScalarFiveCycles"][1]["Undo"]),
            ("ScalarFiveCycles", 0, "Mutation", r["ScalarFiveAttempts"][11]["Operation"]),
            ("ScalarFiveCycles", 1, "UndoBefore", "unknown"), ("ScalarFiveCycles", 1, "UndoAfter", None),
            ("ScalarFiveCycles", 1, "UndoVerifiedAt", 10), ("ScalarFiveCycles", 0, "MutationVerifiedAt", 8),
            ("ScalarFiveCycles", 2, "UndoVerifiedAt", 500),
        ]:
            with self.subTest(group=group, i=i, field=field):
                changed = copy.deepcopy(r)
                changed[group][i][field] = value
                with self.assertRaises((ValueError, KeyError)):
                    validate(changed)
        for prop, value in [("Database", "some-other-db"), ("HostsTouched", True),
                            ("DatabaseCreated", False), ("Status", "FAIL")]:
            changed = dict(r, **{prop: value})
            with self.assertRaises(ValueError):
                validate(changed)
        for group in ("ScalarFiveAttempts", "ScalarFiveCycles"):
            for truncate in (True, False):
                changed = copy.deepcopy(r)
                if truncate:
                    changed[group].pop()
                else:
                    changed[group][-1] = changed[group][0]
                with self.assertRaises((ValueError, KeyError)):
                    validate(changed)

    def test_cli_accepts_complete_and_rejects_duplicate_json_evidence(self):
        with tempfile.TemporaryDirectory() as folder:
            p = Path(folder, "baseline.json")
            cli = [sys.executable, "-B", str(Path(__file__).with_name("scalar_undo_evidence.py")), str(p)]
            raw = json.dumps(sample())
            p.write_text(raw, encoding="utf-8")
            self.assertEqual(subprocess.run(cli, capture_output=True).returncode, 0)
            p.write_text(raw.replace('"UndoAfter": ""', '"UndoAfter": null, "UndoAfter": ""', 1), encoding="utf-8")
            run = subprocess.run(cli, capture_output=True)
            self.assertEqual(run.returncode, 2)
            self.assertIn(b"duplicate JSON field", run.stderr)


if __name__ == "__main__":
    unittest.main()
