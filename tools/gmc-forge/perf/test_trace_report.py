"""Synthetic CSV fixtures only; no WPF, SQL, external evidence or app launch."""
import csv
import json
from pathlib import Path
import tempfile
import unittest
from contextlib import redirect_stdout
from io import StringIO

from trace_report import HEADER, InvalidTrace, main, summarize

SHA = "a" * 40
A, B = "1" * 32, "2" * 32


def row(seq, op, phase, tick, *, session=A, freq=1000, duration=0, drop=0, sha=SHA):
    return ["2026-12-30T00:00:00Z", session, sha, seq, op, phase, tick, freq, duration, drop]


class TraceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.i = 0

    def write(self, rows):
        self.i += 1
        path = self.root / str(self.i)
        with path.open("w", encoding="utf-8", newline="") as out:
            writer = csv.writer(out)
            writer.writerow(HEADER)
            writer.writerows(rows)
        return path

    def test_exact_operation_and_sessions_not_time_neighbors(self):
        one = self.write([
            row(1, 7, "ui_input_EstimateGrid_enter", 1),
            row(2, 8, "s01_queue_admitted", 2),
            row(3, 7, "s01_queue_admitted", 5),
            row(4, 8, "s01_queue_dequeued", 10),
            row(5, 7, "s01_queue_dequeued", 15),
            row(6, 8, "s01_queue_receipt_confirmed", 30),
            row(7, 7, "s01_queue_receipt_confirmed", 40),
        ])
        two = self.write([row(1, 7, "s01_queue_receipt_confirmed", 42, session=B)])
        out = summarize([two, one], SHA)
        self.assertEqual(out["intervals"]["queue_wait"]["n"], 2)
        self.assertEqual(out["intervals"]["queue_wait"]["p50_ms"], 9)
        self.assertEqual(out["intervals"]["enter_to_receipt_confirmed"]["n"], 1)
        self.assertEqual(out["intervals"]["enter_to_receipt_confirmed"]["max_ms"], 39)
        self.assertEqual(out["intervals"]["enter_to_receipt_confirmed"]["issues"]["missing"], 2)
        self.assertEqual(out["peerLatency"]["status"], "UNKNOWN")
        self.assertEqual(out["status"], "PARTIAL")

    def test_duplicate_reversed_conflicting_markers(self):
        report = summarize([self.write([
            row(1, 1, "s01_queue_admitted", 1),
            row(2, 1, "s01_queue_admitted", 2),
            row(3, 1, "s01_queue_dequeued", 3),
            row(4, 1, "s01_queue_receipt_confirmed", 2),
            row(5, 2, "s01_queue_dequeued", 9),
            row(6, 2, "s01_queue_receipt_confirmed", 10),
            row(7, 2, "s01_queue_receipt_unknown", 12),
        ])], SHA)
        self.assertEqual(report["intervals"]["queue_wait"]["issues"]["duplicate_or_conflicting"], 1)
        self.assertEqual(report["intervals"]["dequeue_to_receipt_confirmed"]["issues"],
                         {"reversed": 1, "duplicate_or_conflicting": 1})
        self.assertEqual(report["intervals"]["dequeue_to_receipt_confirmed"]["n"], 0)

    def test_queue_outcomes_require_unique_ordered_admission_and_terminal(self):
        admitted="s01_queue_admitted"; dequeued="s01_queue_dequeued"
        confirmed="s01_queue_receipt_confirmed"; unknown="s01_queue_receipt_unknown"
        refused="s01_queue_receipt_refused"; skipped="s01_queue_not_dispatched"
        cases=[[(admitted,1),(dequeued,2),(confirmed,3)],
               [(admitted,1),(dequeued,2),(unknown,3)],
               [(admitted,1),(dequeued,2),(refused,3)],
               [(admitted,1),(skipped,2)],
               [(admitted,1),(dequeued,2)],
               [(dequeued,2),(confirmed,3)],
               [(admitted,1),(dequeued,2),(unknown,3),(unknown,4)],
               [(admitted,3),(dequeued,2),(confirmed,4)],
               [(admitted,1),(dequeued,2),(confirmed,3),(skipped,4)],
               [("ui_input_EstimateGrid_enter",1)]]
        rows=[]
        for op,events in enumerate(cases,1):
            for phase,tick in events:
                rows.append(row(len(rows)+1,op,phase,tick))
        # A duplicate sequence excludes the entire second session; identical op ID
        # does not correlate with the first session.
        rows.extend([row(1,1,admitted,1,session=B),row(1,1,confirmed,2,session=B)])
        report=summarize([self.write(rows)],SHA)
        q=report["queueOperationOutcomes"]
        self.assertEqual(q["counts"],{"observedConfirmed":1,"observedUnknown":1,"observedRefused":1,
                         "observedNotDispatched":1,"missingTerminal":1,"incomplete":1,
                         "ambiguous":2,"reversed":1,"withoutQueueMarkers":1})
        self.assertEqual(q["trustedOperations"],10)
        self.assertEqual(q["excludedOperations"],1)
        self.assertEqual(report["receiptMarkers"][unknown],3)  # raw markers stay visible, not 3 operations
        self.assertEqual(report["intervals"]["dequeue_to_receipt_confirmed"]["issues"]["duplicate_or_conflicting"],2)
        self.assertEqual(report["status"],"PARTIAL")

    def test_duplicate_unknown_markers_do_not_establish_outcome(self):
        report=summarize([self.write([row(1,7,"s01_queue_execute",1,duration=1),
                            row(2,7,"s01_queue_receipt_unknown",2),
                            row(3,7,"s01_queue_receipt_unknown",3)])],SHA)
        self.assertEqual(report["receiptMarkers"]["s01_queue_receipt_unknown"],2)
        self.assertEqual(report["queueOperationOutcomes"]["counts"]["observedUnknown"],0)
        self.assertEqual(report["queueOperationOutcomes"]["counts"]["ambiguous"],1)
        self.assertEqual(report["status"],"PARTIAL")

    def test_rotation_drop_duplicate_frequency_exclude_only_bad_session(self):
        rows = [
            row(2, 1, "s01_queue_admitted", 1, drop=1),
            row(2, 1, "s01_queue_dequeued", 2, freq=900),
            row(4, 1, "s01_queue_receipt_confirmed", 3),
            row(1, 1, "s01_queue_admitted", 1, session=B),
            row(2, 1, "s01_queue_dequeued", 3, session=B),
        ]
        out = summarize([self.write(rows)], SHA)
        self.assertEqual(out["traceIssues"], {"sequence_missing_or_rotation": 2, "sequence_duplicate": 1,
                                             "dropped_before": 1, "frequency_mismatch_sessions": 1,
                                             "excluded_sessions": 1, "excluded_operations": 1})
        self.assertEqual(out["intervals"]["queue_wait"]["n"], 1)
        self.assertEqual(out["intervals"]["queue_wait"]["max_ms"], 2)

    def test_nested_sql_durations_are_separate_and_zero_excluded(self):
        part1 = self.write([row(1, 9, "s01_sql_execute_prepared", 10, duration=9)])
        part2 = self.write([row(2, 9, "s01_sql_transaction", 9, duration=8),
                            row(3, 9, "s01_sql_commit", 8, duration=1),
                            row(4, 0, "s01_sql_commit", 8, duration=999)])
        out = summarize([part2, part1], SHA)
        self.assertEqual(out["status"], "OBSERVED_ONLY")
        self.assertEqual(out["phaseDurations"]["s01_sql_execute_prepared"]["max_ms"], 9)
        self.assertEqual(out["phaseDurations"]["s01_sql_transaction"]["max_ms"], 8)
        self.assertEqual(out["phaseDurations"]["s01_sql_commit"]["max_ms"], 1)
        self.assertEqual(out["operationZeroRowsExcluded"], 1)
        self.assertNotIn("sqlTotal", out)

    def test_secret_unknown_phase_never_echoed_and_sha_refused(self):
        secret = "PRIVATE_MARKER_NOT_FOR_OUTPUT"
        path = self.write([row(1, 1, secret, 0)])
        out = summarize([path], SHA)
        text = json.dumps(out)
        self.assertNotIn(secret, text)
        self.assertNotIn(A, text)
        self.assertNotIn(str(path), text)
        self.assertEqual(out["unknownPhaseRowsIgnored"], 1)
        self.assertEqual(out["status"], "PARTIAL")
        with self.assertRaises(InvalidTrace):
            summarize([path], "b"*40)

    def test_strict_header_and_partial_line(self):
        path = self.write([row(1, 1, "s01_queue_dequeued", 0)])
        path.write_bytes(path.read_bytes()[:-2])
        with self.assertRaises(InvalidTrace):
            summarize([path], SHA)

    def test_explicit_log_summary_without_raw_data(self):
        p = self.write([row(1, 1, "s01_sql_commit", 1, duration=2)])
        log = self.root / "private.log"
        log.write_text("Secret PRIVATE_LOG_TEXT\n", encoding="utf-8")
        stdout = StringIO()
        with redirect_stdout(stdout):
            rc = main(["--trace", str(p), "--expected-sha", SHA, "--log", str(log), "--exit-code", "7"])
        out = json.loads(stdout.getvalue())
        self.assertEqual(rc, 2)
        self.assertEqual(out["observedRun"]["exit_code"], 7)
        self.assertNotIn("PRIVATE_LOG_TEXT", stdout.getvalue())
        self.assertNotIn(str(log), stdout.getvalue())

    def test_invalid_cli_redacts_unknown_argument(self):
        stdout = StringIO()
        with redirect_stdout(stdout):
            rc = main(["--secret=PRIVATE_KEY"])
        self.assertEqual(rc, 2)
        self.assertEqual(json.loads(stdout.getvalue()), {"status": "UNKNOWN", "reason": "INVALID_CLI_ARGUMENTS"})


if __name__ == "__main__":
    unittest.main()
