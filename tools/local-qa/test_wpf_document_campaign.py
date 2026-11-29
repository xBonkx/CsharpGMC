import csv
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from wpf_document_campaign import campaign, run_attempt
from wpf_startup_evidence import FIELDS
from performance_matrix import load_run


class DocumentCampaignTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.meta = dict(run_id="doc-1", cache="cold", runs=30, sha="a"*40,
                         scenario="wpf_document_open", client="CSharp", dataset="pilot",
                         machine_profile="test", topology="LOCAL", build="Release",
                         runtime="net10", os="Windows", sql_version="16", schema=32,
                         rows=2500, contracts=1, contract_id=123, dpi=96, resolution="1920x1080")

    def runner(self, args, **kwargs):
        directory = Path(args[2])
        index = int(directory.name.split("-")[-1])
        with (directory / "wpf-document-sample.csv").open("x", encoding="utf-8", newline="") as stream:
            writer = csv.writer(stream)
            writer.writerow(FIELDS)
            for phase, ticks, cpu, sql in [("entry", 10, 5, ""),
                    ("first_render", 20, 7, ""), ("editable_ready_render", 80, 15, 3)]:
                writer.writerow([args[3], args[4], 100+index, phase, ticks+index*1000,
                                 1000, cpu, 2000, 1000, 500, sql])
        return SimpleNamespace(returncode=0)

    @patch.dict("os.environ", {"GMC_SMETA_RETENTION_ISOLATED_ACCOUNT": "1"})
    def test_complete_campaign_uses_matrix_and_unique_attempts(self):
        self.assertEqual(0, campaign(Path("fake.exe"), self.root, self.meta, 10, self.runner))
        root = self.root / "doc-1"
        result = load_run(root, "run.json")
        self.assertEqual(30, result["metrics"]["elapsed_ms"]["count"])
        self.assertEqual(70, result["metrics"]["elapsed_ms"]["p50"])
        self.assertEqual("UNVERIFIED", result["meta"]["correctness"])
        with self.assertRaises(FileExistsError):
            campaign(Path("fake.exe"), self.root, self.meta, 10, self.runner)

    def test_success_without_trace_is_failure(self):
        sample = run_attempt(Path("fake.exe"), self.root, self.meta, 0, 10,
                             lambda *a, **k: SimpleNamespace(returncode=0))
        self.assertEqual("FAIL", sample["status"])

    def test_timeout_preserved(self):
        def timeout(*args, **kwargs):
            raise subprocess.TimeoutExpired(args, 10)
        self.assertEqual("TIMEOUT", run_attempt(Path("fake.exe"), self.root, self.meta, 0, 10, timeout)["status"])

    @patch.dict("os.environ", {"GMC_SMETA_RETENTION_ISOLATED_ACCOUNT": "1"})
    def test_cancel_does_not_invent_samples(self):
        def cancel(*args, **kwargs):
            raise KeyboardInterrupt()
        self.assertEqual(130, campaign(Path("fake.exe"), self.root, self.meta, 10, cancel))
        root = self.root / "doc-1"
        self.assertEqual([{"status": "CANCELLED"}], json.loads((root / "run.json").read_text())["samples"])
        self.assertFalse((root / "raw.csv").exists())

    @patch.dict("os.environ", {"GMC_SMETA_RETENTION_ISOLATED_ACCOUNT": "0"})
    def test_refuses_unisolated_account(self):
        with self.assertRaises(ValueError):
            campaign(Path("fake.exe"), self.root, self.meta, 10, self.runner)
        self.assertFalse((self.root / "doc-1").exists())


if __name__ == "__main__":
    unittest.main()
