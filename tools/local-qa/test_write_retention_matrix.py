import json
from pathlib import Path
import tempfile
import unittest

import performance_matrix as matrix
import write_retention_matrix as adapter

SHA = "a" * 40


def write_report(run="write-a"):
    rows = []
    for i in range(31):
        start = i * 100
        rows.append(dict(Operation="public_save_cell", Rows=1, Iteration=i, Status="WARMUP" if not i else "OK",
                         Phase="complete", ErrorType="", CommitAcknowledged=True, ReadbackVerified=True,
                         StartedTimestamp=start, FinishedTimestamp=start + 10, ElapsedMs=10,
                         ReadbackStartedTimestamp=start + 12, ReadbackFinishedTimestamp=start + 32))
    return dict(raw_timing_version=1, stopwatch_frequency=1000, git_sha=SHA, run_id=run, fail=0,
                fixture_kind="synthetic partial schema v28, not production migration",
                scenarios=[dict(Scenario="public-save-cell-latencies", Status="PASS")], write_evidence=rows)


def next_group(rows, operation, affected_rows):
    offset = rows[-1]["ReadbackFinishedTimestamp"] + 1
    keys = ("StartedTimestamp", "FinishedTimestamp",
            "ReadbackStartedTimestamp", "ReadbackFinishedTimestamp")
    return [dict(row, Operation=operation, Rows=affected_rows,
                 **{key: row[key] + offset for key in keys}) for row in rows]


def retention_report(run="retention-a"):
    rows = [dict(raw_timing_version=1, stopwatch_frequency=1000, sha=SHA, run_id=run,
                 scenario="workspace-retention", plannedCycles=60)]
    phases = [(0, "baseline")]
    for i in range(1, 61):
        if i % 5 == 0:
            phases.append((i, "superseded_open"))
        phases.append((i, "closed"))
    phases.append((60, "post_gc_probe"))
    for i, (cycle, phase) in enumerate(phases):
        end = (i + 1) * 10
        rows.append(dict(run_id=run, cycle=cycle, phase=phase, stopwatchFrequency=1000,
                         startedTimestamp=end - 10, finishedTimestamp=end, elapsedMs=10,
                         settled=True, overBudget=False,
                         cacheEntries=0 if cycle == 0 else 2, cacheRowWeight=0 if cycle == 0 else 200,
                         observedViews=min(cycle, 10), evictedStillAlive=0 if cycle == 0 else 1,
                         memory=dict(MonotonicTicks=end, Frequency=1000, PrivateBytes=1000,
                                     WorkingSetBytes=900, ManagedLiveBytes=500)))
    rows.append(dict(run_id=run, status="MEASURED", revisionStable=True, completedCycles=60,
                     rapidSwitchesVerified=12, distinctDocuments=4, evicted=6,
                     evictedStillAlive=1, observedViews=10))
    return rows


def retention_resource_report():
    rows = retention_report()
    for i, row in enumerate(rows[1:-1]):
        row["memory"].update(AllocatedBytes=1000 + i * 100, GcPauseMs=5 + i * 0.25)
        row.update(allocationBytesPerSecond=10000 if i else 0,
                   gcPauseDeltaMs=0.25 if i else 0)
    return rows


def jsonl(rows):
    return "\n".join(json.dumps(r) for r in rows)


class EvidenceTests(unittest.TestCase):
    def test_write_and_readback_separate(self):
        for mode, ms in [("write", 10), ("readback", 20)]:
            with self.subTest(mode=mode):
                _, _, rows, correctness, _, _ = adapter.writes(json.dumps(write_report()), mode)
                self.assertEqual(len(rows), 31)
                self.assertEqual(rows[1]["elapsed_ms"], ms)
                self.assertEqual(correctness, "PASS")

    def test_bad_writes_rejected(self):
        for key, value in [("CommitAcknowledged", False), ("ReadbackVerified", False),
                           ("ElapsedMs", 99), ("ReadbackStartedTimestamp", 0), ("Status", "TIMEOUT")]:
            with self.subTest(key=key):
                data = write_report()
                data["write_evidence"][1][key] = value
                with self.assertRaises(ValueError):
                    adapter.writes(json.dumps(data), "write")
        data = write_report()
        data["write_evidence"].pop()
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "write")

    def test_batch_modes_separate_from_single_writes_and_validate_scope(self):
        data = write_report()
        batch = next_group(data["write_evidence"], "public_set_work_price_batch", 120)
        data["scenarios"].append(dict(Scenario="batch-120-work-prices-public-api", Status="PASS"))
        data["write_evidence"].extend(batch)
        for mode, ms in [("batch-write", 10), ("batch-readback", 20), ("write", 10)]:
            with self.subTest(mode=mode):
                _, _, rows, correctness, _, _ = adapter.writes(json.dumps(data), mode)
                self.assertEqual(len(rows), 31)
                self.assertEqual(rows[1]["elapsed_ms"], ms)
                self.assertEqual(correctness, "PASS")
        batch[1]["Rows"] = 119
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "batch-write")

    def test_atomic_paste_modes_require_all_2500_rows_and_independent_readback(self):
        data = write_report()
        data["scenarios"].append(dict(Scenario="2500-atomic-numeric-paste-and-rollback", Status="PASS"))
        # Legacy reports have correctness evidence but no paste timing group.
        self.assertEqual(adapter.writes(json.dumps(data), "write")[3], "PASS")
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "paste-write")
        data["write_evidence_contract_version"] = 2
        data.update({"pass": 2, "skip": 0})
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "write")
        paste = next_group(data["write_evidence"], "public_numeric_paste_2500", 2500)
        data["write_evidence"].extend(paste)
        for mode, ms in [("paste-write", 10), ("paste-readback", 20)]:
            with self.subTest(mode=mode):
                _, _, rows, correctness, _, _ = adapter.writes(json.dumps(data), mode)
                self.assertEqual(len(rows), 31)
                self.assertEqual(rows[1]["elapsed_ms"], ms)
                self.assertEqual(correctness, "PASS")
        for key, invalid in [("Rows", 2499), ("ReadbackVerified", False),
                             ("CommitAcknowledged", False)]:
            with self.subTest(key=key):
                original = paste[1][key]
                paste[1][key] = invalid
                with self.assertRaises(ValueError):
                    adapter.writes(json.dumps(data), "write")
                paste[1][key] = original

    def test_selected_mode_cannot_hide_bad_sibling_or_missing_passing_group(self):
        data = write_report()
        data["scenarios"].append(dict(Scenario="batch-120-work-prices-public-api", Status="PASS"))
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "write")
        batch = next_group(data["write_evidence"], "public_set_work_price_batch", 120)
        data["write_evidence"].extend(batch)
        self.assertEqual(adapter.writes(json.dumps(data), "write")[3], "PASS")
        for key, bad in [("Rows", 119), ("ReadbackVerified", False), ("Iteration", True)]:
            with self.subTest(key=key):
                original = batch[1][key]
                batch[1][key] = bad
                with self.assertRaises(ValueError):
                    adapter.writes(json.dumps(data), "write")
                batch[1][key] = original

    def test_whole_report_rejects_conflicting_status_and_cross_group_clock(self):
        data = write_report()
        data["scenarios"].append(dict(Scenario="batch-120-work-prices-public-api", Status="PASS"))
        data["write_evidence"].extend(next_group(data["write_evidence"], "public_set_work_price_batch", 120))
        data.update({"write_evidence_contract_version": 2, "pass": 2, "skip": 0})
        self.assertEqual(adapter.writes(json.dumps(data), "write")[3], "PASS")
        data["scenarios"].append(dict(Scenario="public-save-cell-latencies", Status="SKIP"))
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "write")
        data["scenarios"].pop()
        data["pass"] = 1
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "write")
        data["pass"] = 2
        data["write_evidence"][31]["StartedTimestamp"] = 0
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "write")

    def test_explicit_integer_evidence_not_boolean_or_implicit_rows(self):
        for key, value in [("raw_timing_version", True), ("fail", False)]:
            data = write_report()
            data[key] = value
            with self.assertRaises(ValueError):
                adapter.writes(json.dumps(data), "write")
        data = write_report()
        del data["write_evidence"][0]["Rows"]
        with self.assertRaises(KeyError):
            adapter.writes(json.dumps(data), "write")
        rows = retention_report()
        rows[2]["cycle"] = True
        with self.assertRaises(ValueError):
            adapter.retention(jsonl(rows))

    def test_batch_matrix_scope_and_readback_conversion(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            data = write_report()
            data["scenarios"] = [dict(Scenario="batch-120-work-prices-public-api", Status="PASS")]
            for row in data["write_evidence"]:
                row.update(Operation="public_set_work_price_batch", Rows=120)
            source, config = root / "source.json", root / "context.json"
            source.write_text(json.dumps(data))
            context = {k: "fixture" for k in matrix.KEYS}
            context.update(scenario="public_set_work_price_batch_readback", client="CSharp",
                           topology="LOCAL", build="Release", rows=119, contracts=1)
            config.write_text(json.dumps(context))
            with self.assertRaises(ValueError):
                adapter.convert("batch-readback", source, config, root / "bad")
            context["rows"] = 120
            config.write_text(json.dumps(context))
            meta = adapter.convert("batch-readback", source, config, root / "good")
            result = matrix.load_run(root, str(meta.relative_to(root)))
            self.assertEqual(result["metrics"]["elapsed_ms"]["p50"], 20)

    def test_fault_modes_distinguish_verified_recovery_from_acknowledged_save(self):
        for mode, op, case, phase, error in [
            ("rollback", "public_save_cell_rollback", "mid-transaction-fault-rollback", "rolled_back", "SqlException:51031"),
            ("lost-ack-simulation", "public_save_cell_lost_ack_simulation",
             "unknown-commit-ack-reconciliation-simulation", "reconciled_simulation", ""),
        ]:
            with self.subTest(mode=mode):
                data = write_report()
                data["scenarios"] = [dict(Scenario=case, Status="PASS")]
                for row in data["write_evidence"]:
                    row.update(Operation=op, Phase=phase, ErrorType=error, CommitAcknowledged=False)
                _, _, rows, correctness, _, _ = adapter.writes(json.dumps(data), mode)
                self.assertEqual(len(rows), 31)
                self.assertEqual(correctness, "PASS")
                readback_mode = "rollback-readback" if mode == "rollback" else "lost-ack-readback"
                self.assertEqual(adapter.writes(json.dumps(data), readback_mode)[2][1]["elapsed_ms"], 20)
                for key, bad in [("CommitAcknowledged", True), ("ReadbackVerified", False),
                                 ("Phase", "complete"), ("ErrorType", "TimeoutException"),
                                 ("Status", "FAIL")]:
                    broken = json.loads(json.dumps(data))
                    broken["write_evidence"][1][key] = bad
                    with self.assertRaises(ValueError):
                        adapter.writes(json.dumps(broken), mode)

    def test_cancel_read_modes_require_verified_expected_cancellation(self):
        data = write_report()
        data["scenarios"] = [dict(Scenario="cancel-blocked-sql-revision-and-reopen", Status="PASS")]
        for row in data["write_evidence"]:
            row.update(Operation="blocked_revision_cancel", Phase="cancelled_read", CommitAcknowledged=False)
        self.assertEqual(adapter.writes(json.dumps(data), "cancel-read")[2][1]["elapsed_ms"], 10)
        self.assertEqual(adapter.writes(json.dumps(data), "cancel-readback")[2][1]["elapsed_ms"], 20)
        data["write_evidence"][1]["ReadbackVerified"] = False
        with self.assertRaises(ValueError):
            adapter.writes(json.dumps(data), "cancel-read")

    def test_retention_endpoint_delta_is_signed_and_validated_against_raw(self):
        rows = retention_report()
        rows[0]["scope"] = "read-only WPF navigation; no controlled response ordering"
        rows[-2]["memory"]["ManagedLiveBytes"] = 450
        rows[-1].update(baselineManagedBytes=500, postGcManagedBytes=450, managedHeapDeltaBytes=-50,
                        managedHeapDeltaScope="process-wide-full-gc-endpoints", controlledOrdering=False)
        adapter.retention(jsonl(rows))
        summary = adapter.retention_endpoint_summary(rows)
        self.assertEqual(summary["managed_heap_delta_bytes"], -50)
        self.assertNotIn("retained_bytes", summary)
        rows[-1]["managedHeapDeltaBytes"] = 50
        with self.assertRaises(ValueError):
            adapter.retention(jsonl(rows))


    def test_retention_resource_deltas_match_raw_cumulative_counters(self):
        rows = retention_resource_report()
        _, _, samples, correctness, _, metrics = adapter.retention(jsonl(rows))
        self.assertEqual(len(samples), 61)
        self.assertEqual(correctness, "UNVERIFIED")
        self.assertIn("retained_bytes", metrics)
        self.assertNotIn("retained_bytes", samples[-1])
        # Every later interval must agree, even a superseded-open sample.
        for path, value in [(("memory", "AllocatedBytes"), -1),
                            (("memory", "AllocatedBytes"), True),
                            (("memory", "AllocatedBytes"), 0),
                            (("memory", "GcPauseMs"), 0),
                            (("memory", "GcPauseMs"), float("nan")),
                            (("allocationBytesPerSecond",), float("inf")),
                            (("allocationBytesPerSecond",), 10001),
                            (("gcPauseDeltaMs",), -1),
                            (("gcPauseDeltaMs",), 0.26)]:
            with self.subTest(path=path, value=value):
                bad = retention_resource_report()
                nested = bad[6]["memory"] if len(path) == 2 else bad[6]
                nested[path[-1]] = value
                with self.assertRaises(ValueError):
                    adapter.retention(jsonl(bad))

    def test_retention_resource_quartet_partial_or_missing_sibling_rejected(self):
        for keys in [("memory", "GcPauseMs"), ("allocationBytesPerSecond",)]:
            rows = retention_resource_report()
            if len(keys) == 2:
                del rows[4]["memory"][keys[-1]]
            else:
                del rows[4][keys[0]]
            with self.assertRaises(ValueError):
                adapter.retention(jsonl(rows))
        rows = retention_resource_report()
        for key in ("AllocatedBytes", "GcPauseMs"):
            del rows[4]["memory"][key]
        for key in ("allocationBytesPerSecond", "gcPauseDeltaMs"):
            del rows[4][key]
        with self.assertRaises(ValueError):
            adapter.retention(jsonl(rows))
        # Reports with none of the quartet remain legacy UNVERIFIED.
        self.assertEqual(adapter.retention(jsonl(retention_report()))[3], "UNVERIFIED")

    def test_retention_resource_baseline_bounds_and_zero_duration(self):
        rows = retention_resource_report()
        # Baseline preceding counters are unknown: this nonzero bounded
        # baseline is valid, not required to equal cumulative totals.
        rows[1]["allocationBytesPerSecond"] = 100
        rows[1]["gcPauseDeltaMs"] = 0.1
        adapter.retention(jsonl(rows))
        rows[1]["gcPauseDeltaMs"] = 6
        with self.assertRaises(ValueError):
            adapter.retention(jsonl(rows))
        rows = retention_resource_report()
        rows[1]["allocationBytesPerSecond"] = 100001
        with self.assertRaises(ValueError):
            adapter.retention(jsonl(rows))

        rows = retention_resource_report()
        rows[2]["finishedTimestamp"] = rows[2]["startedTimestamp"]
        rows[2]["memory"]["MonotonicTicks"] = rows[2]["finishedTimestamp"]
        rows[2]["elapsedMs"] = 0
        rows[2]["allocationBytesPerSecond"] = 0
        rows[3]["startedTimestamp"] = rows[2]["finishedTimestamp"]
        rows[3]["elapsedMs"] = 20
        rows[3]["allocationBytesPerSecond"] = 5000
        adapter.retention(jsonl(rows))
        rows[2]["allocationBytesPerSecond"] = 1
        with self.assertRaises(ValueError):
            adapter.retention(jsonl(rows))

    def test_resource_integrity_enforced_by_converter_before_output(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            config = root / "context.json"
            context = {k: "fixture" for k in matrix.KEYS}
            context.update(scenario="workspace_retention", client="CSharp",
                           topology="LOCAL", build="Release", rows=300, contracts=4)
            config.write_text(json.dumps(context))
            source = root / "input.jsonl"
            rows = retention_resource_report()
            source.write_text(jsonl(rows))
            output = root / "valid"
            result = adapter.convert("retention", source, config, output)
            self.assertEqual(json.loads(result.read_text())["correctness"], "UNVERIFIED")
            self.assertEqual((output / "source.json").read_bytes(), source.read_bytes())
            rows[6]["allocationBytesPerSecond"] = 1
            source.write_text(jsonl(rows))
            bad = root / "rejected"
            with self.assertRaises(ValueError):
                adapter.convert("retention", source, config, bad)
            self.assertFalse(bad.exists())
    def test_retention_uses_whole_cycle_and_never_claims_retained_bytes(self):
        _, _, rows, correctness, contracts, metrics = adapter.retention(jsonl(retention_report()))
        self.assertEqual(len(rows), 61)
        self.assertEqual(rows[0]["elapsed_ms"], "")
        self.assertEqual(rows[5]["elapsed_ms"], 20)
        self.assertEqual(rows[6]["elapsed_ms"], 10)
        self.assertEqual(contracts, 4)
        self.assertEqual(correctness, "UNVERIFIED")
        self.assertIn("retained_bytes", metrics)
        self.assertNotIn("retained_bytes", rows[-1])

    def test_retention_bad_revision_phase_clock_or_run_rejected(self):
        for index, key, value in [(-1, "revisionStable", False), (2, "phase", "wrong"),
                                  (2, "startedTimestamp", 0), (2, "run_id", "other"),
                                  (2, "settled", False), (-1, "rapidSwitchesVerified", 11)]:
            with self.subTest(key=key):
                rows = retention_report()
                rows[index][key] = value
                with self.assertRaises(ValueError):
                    adapter.retention(jsonl(rows))

    def test_matrix_end_to_end_and_refuse_overwrite(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for mode, scenario in [("write", "public_save_cell"), ("retention", "workspace_retention")]:
                context = {k: "fixture" for k in matrix.KEYS}
                context.update(scenario=scenario, client="CSharp", topology="LOCAL", build="Release",
                               rows=1 if mode == "write" else 300, contracts=1 if mode == "write" else 4)
                config = root / "context.json"
                config.write_text(json.dumps(context))
                for name in ("a", "b"):
                    source = root / "input.json"
                    source.write_text(json.dumps(write_report(name)) if mode == "write" else jsonl(retention_report(name)))
                    output = root / (mode + name)
                    adapter.convert(mode, source, config, output)
                    with self.assertRaises(FileExistsError):
                        adapter.convert(mode, source, config, output)
                    self.assertEqual((output / "source.json").read_bytes(), source.read_bytes())
                pair = dict(scenario=scenario, before=mode + "a/metadata.json", after=mode + "b/metadata.json")
                result = matrix.compare(root, pair, 10)
                self.assertEqual(result["status"], "DONE" if mode == "write" else "PARTIAL")
                if mode == "retention":
                    self.assertIn("retained_bytes", result["missing_metrics"])

    def test_context_mismatch_does_not_create_output(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, config, output = root / "source", root / "context", root / "output"
            source.write_text(json.dumps(write_report()))
            config.write_text(json.dumps(dict(client="CSharp", scenario="public_save_cell", contracts=2, rows=1)))
            with self.assertRaises(ValueError):
                adapter.convert("write", source, config, output)
            self.assertFalse(output.exists())


if __name__ == "__main__":
    unittest.main()
