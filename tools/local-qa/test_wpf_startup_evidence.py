import csv
import json
from pathlib import Path
import tempfile
import unittest

from wpf_startup_evidence import FIELDS, convert, read_sample
from performance_matrix import load_run


class WpfStartupEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def trace(self, index, modify=None):
        path = self.root / f"trace-{index}.csv"
        rows = [["run-1", "cold", 100 + index, phase, index * 1000 + t, 1000,
                 cpu, 2000, 1000, 500, commands]
                for phase, t, cpu, commands in
                [("entry", 10, 5, ""), ("first_render", 20, 7, ""), ("editable_ready_render", 80, 15, 3)]]
        if modify:
            modify(rows)
        with path.open("w", newline="", encoding="utf-8") as stream:
            writer = csv.writer(stream)
            writer.writerow(FIELDS)
            writer.writerows(rows)
        return path

    def manifest(self, samples):
        path = self.root / "run.json"
        path.write_text(json.dumps({
            "run_id": "run-1", "cache": "cold", "runs": 30, "raw": "raw.csv",
            "samples": samples, "sha": "a" * 40, "scenario": "startup",
            "client": "CSharp", "dataset": "pilot", "machine_profile": "test",
            "topology": "LOCAL", "build": "Release", "runtime": "net10",
            "os": "Windows", "sql_version": "test", "schema": 32, "rows": 2500,
            "contracts": 1, "dpi": 96, "resolution": "1920x1080",
            "required_metrics": ["elapsed_ms", "sql_count", "cpu_ms", "private_bytes"],
            "correctness": "UNVERIFIED",
        }), encoding="utf-8")
        return path

    def test_exact_checkpoint_metrics(self):
        data = read_sample(self.trace(1), "run-1", "cold")
        self.assertEqual((10, 70, 10, 3), (data["first_render_ms"], data["elapsed_ms"],
                         data["cpu_ms"], data["sql_count"]))

    def test_reject_incomplete_or_wrong_run(self):
        for change in (lambda rows: rows.pop(), lambda rows: rows[2].__setitem__(10, ""),
                       lambda rows: rows[2].__setitem__(0, "other"),
                       lambda rows: rows[2].__setitem__(4, rows[1][4])):
            with self.subTest(change=change):
                with self.assertRaises(ValueError):
                    read_sample(self.trace(1, change), "run-1", "cold")

    def test_matrix_integration_and_timeout_retained(self):
        samples = [{"status": "WARMUP" if i == 0 else "OK", "trace": self.trace(i).name}
                   for i in range(31)]
        samples[30] = {"status": "TIMEOUT"}
        convert(self.manifest(samples))
        run = load_run(self.root, "run.json")
        self.assertEqual(1, run["outcomes"]["TIMEOUT"])
        self.assertIsNone(run["metrics"]["elapsed_ms"])

    def test_reused_trace_rejected_before_output(self):
        trace = self.trace(0).name
        samples = [{"status": "WARMUP" if i == 0 else "OK", "trace": trace}
                   for i in range(31)]
        with self.assertRaises(ValueError):
            convert(self.manifest(samples))
        self.assertFalse((self.root / "raw.csv").exists())


if __name__ == "__main__":
    unittest.main()
