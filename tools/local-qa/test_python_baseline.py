import json
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest

from performance_matrix import load_run
from python_baseline import validate, read_only_sql, run_case, write_case


class PythonBaselineTests(unittest.TestCase):
    def test_only_generator_owned_database_and_valid_scope(self):
        args = SimpleNamespace(database="GmcSmetaPilot_Demo_Python_abcdef012345",
                               contract=1, second_contract=2, runs=30,
                               dataset="seed", machine_profile="pc-1")
        validate(args)
        for db in ("master", "Cutover_Test", "GmcSmetaPilot_Office", "GmcSmetaPilot_Demo_Python_abcdef012345;"):
            args.database = db
            with self.assertRaises(ValueError):
                validate(args)

    def test_read_only_filter(self):
        self.assertTrue(read_only_sql("  SELECT [value] FROM dbo.meta"))
        for sql in ("UPDATE dbo.meta SET value='x'", "SELECT 1; DELETE dbo.meta",
                    "EXEC procedure", "INSERT INTO t VALUES (1)"):
            self.assertFalse(read_only_sql(sql))

    def test_select_into_and_unseparated_mutation_are_rejected(self):
        for sql in ("SELECT id INTO dbo.copy FROM dbo.positions",
                    "SELECT 1 UPDATE dbo.meta SET value='x'",
                    "SELECT 1 EXEC dbo.mutate"):
            self.assertFalse(read_only_sql(sql))
        self.assertTrue(read_only_sql("SELECT updated_at FROM dbo.history"))

    def test_warmup_and_exact_monotonic_samples(self):
        samples = run_case(lambda: (3, "stable"), 30, 3, lambda: 0)
        self.assertEqual(31, len(samples))
        self.assertEqual("WARMUP", samples[0]["status"])
        for sample in samples:
            self.assertEqual((sample["finished_ns"]-sample["started_ns"])/1_000_000,
                             sample["elapsed_ms"])

    def test_changed_result_stops_without_invented_samples(self):
        items = iter([(3, "first"), (3, "different")])
        samples = run_case(lambda: next(items), 30, 3, lambda: 0)
        self.assertEqual(["WARMUP", "FAIL"], [s["status"] for s in samples])

    def test_timeout_preserved(self):
        def fail():
            raise TimeoutError()
        self.assertEqual("TIMEOUT", run_case(fail, 30, 3, lambda: 0)[0]["status"])

    def test_memory_is_sampled_after_each_action_without_sql_or_elapsed_overhead(self):
        order = []
        def action():
            order.append("action")
            return 3, "stable"
        def memory():
            order.append("memory")
            return dict(private_bytes=1024, working_set_bytes=2048)
        samples = run_case(action, 30, 3, lambda: 0, memory=memory)
        self.assertEqual(["action", "memory"] * 31, order)
        self.assertTrue(all(s["private_bytes"] == 1024 and s["working_set_bytes"] == 2048
                            and s["sql_count"] == 0 for s in samples))

    def test_memory_failure_does_not_invent_zero_or_overwrite_action_failure(self):
        def memory():
            raise OSError("probe")
        sample = run_case(lambda: (3, "stable"), 30, 3, lambda: 0, memory=memory)[0]
        self.assertEqual(("FAIL", "OSError"), (sample["status"], sample["error_type"]))
        self.assertNotIn("private_bytes", sample)
        def action():
            raise TimeoutError()
        sample = run_case(action, 30, 3, lambda: 0, memory=memory)[0]
        self.assertEqual(("TIMEOUT", "TimeoutError"), (sample["status"], sample["error_type"]))

    def test_required_windows_memory_metrics_are_in_matrix(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            (root / "r").mkdir()
            meta = dict(sha="a"*40, dataset="seed", machine_profile="pc-1",
                        topology="LOCAL", cache="warm", build="Release",
                        runtime="Python", os="Windows", sql_version="16", schema="31",
                        rows=3, contracts=1, dpi="N/A", resolution="N/A", runs=30,
                        memory_scope="windows_process_post_action")
            samples = run_case(lambda: (3, "stable"), 30, 3, lambda: 0,
                               memory=lambda: dict(private_bytes=1024, working_set_bytes=2048))
            self.assertTrue(write_case(root, "r", "estimate", meta, samples, True))
            run = load_run(root, "r/estimate.json")
            self.assertEqual(1024, run["metrics"]["private_bytes"]["p50"])
            self.assertEqual(2048, run["metrics"]["working_set_bytes"]["p50"])
            self.assertEqual("UNVERIFIED", run["meta"]["correctness"])
            self.assertIn("private_bytes", run["meta"]["required_metrics"])
            samples[1].pop("private_bytes")
            self.assertFalse(write_case(root, "r", "missing", meta, samples, True))

    def test_metadata_compatible_but_never_claims_correctness(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            (root / "r").mkdir()
            meta = dict(sha="a"*40, dataset="seed", machine_profile="pc-1",
                        topology="LOCAL", cache="warm", build="Release",
                        runtime="Python", os="Windows", sql_version="16", schema="31",
                        rows=3, contracts=1, dpi="N/A", resolution="N/A", runs=30)
            samples = run_case(lambda: (3, "stable"), 30, 3, lambda: 0)
            self.assertTrue(write_case(root, "r", "estimate", meta, samples, True))
            run = load_run(root, "r/estimate.json")
            self.assertEqual("UNVERIFIED", run["meta"]["correctness"])
            self.assertEqual(30, run["metrics"]["elapsed_ms"]["count"])
            self.assertIsNone(run["metrics"]["private_bytes"])
            with self.assertRaises(FileExistsError):
                write_case(root, "r", "estimate", meta, samples, True)


if __name__ == "__main__":
    unittest.main()
