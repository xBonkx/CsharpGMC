import csv
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from python_cross_client import compare, digest, same_sql_version


class CrossClientTests(unittest.TestCase):
    def setUp(self):
        self.temp = TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.py = self.root / "python" / "run.json"
        self.cs = self.root / "csharp" / "run.json"
        self.py.parent.mkdir()
        self.cs.parent.mkdir()
        self.common = dict(dataset="seed", machine_profile="pc", topology="LOCAL", cache="cold",
                           build="Release", sql_version="16", schema="32", contract_id=10, rows=2,
                           runs=30, dpi="96", resolution="1920x1080", contracts=1, os="Windows")
        self.pymeta = dict(self.common, sha="a"*40, run_id="py", client="Python",
                           scenario="python_qt_document_open", runtime="Python", raw="raw.csv")
        self.csmeta = dict(self.common, sha="b"*40, run_id="cs", client="CSharp",
                           scenario="wpf_document_open", runtime=".NET", raw="raw.csv")
        self.write(self.py, self.pymeta)
        self.write(self.cs, self.csmeta)
        self.rows(self.py, True)
        self.rows(self.cs, False)

    @staticmethod
    def write(path, data):
        path.write_text(json.dumps(data), encoding="utf-8")

    def rows(self, path, python, failure=False, invalid=False):
        rows = []
        for i in range(31):
            row = dict(iteration=i, status="WARMUP" if i == 0 else "OK", elapsed_ms=2, first_render_ms=1)
            if python:
                row.update(entry_ns=0, first_render_ns=10**6, ready_ns=2*10**6)
            else:
                row.update(entry_ticks=0, first_render_ticks=1000, editable_ready_ticks=2000, frequency=10**6)
            if i == 2 and failure:
                row["status"] = "TIMEOUT"
            if i == 3 and invalid:
                row["elapsed_ms"] = 9
            rows.append(row)
        self.csv(path.parent / "raw.csv", rows)

    @staticmethod
    def csv(path, rows):
        with path.open("w", newline="", encoding="utf-8") as stream:
            writer = csv.DictWriter(stream, fieldnames=list(rows[0]))
            writer.writeheader()
            writer.writerows(rows)

    def proof(self):
        snap = dict(position_ids=[1, 2], amounts=dict(materials="10.00", smr="2.00", total="12.00"))
        data = dict(format=1, dataset="seed", contract_id=10, scenario="python_qt_document_open",
                    expected=dict(snap, source="independent fixture oracle"))
        for key, meta, path in (("python", self.pymeta, self.py), ("csharp", self.csmeta, self.cs)):
            data[key] = dict(snap, sha=meta["sha"], run_id=meta["run_id"],
                             raw_sha256=digest(path.parent / "raw.csv"), revision_stable=True)
        return data

    def test_comparison_without_proof_stays_partial(self):
        result = compare(self.py, self.cs)
        self.assertEqual("PARTIAL", result["status"])
        self.assertEqual(2, result["python"]["metrics"]["elapsed_ms"]["p95"])

    def test_exact_independent_parity_and_mismatch(self):
        proof = self.root / "proof.json"
        data = self.proof()
        self.write(proof, data)
        self.assertEqual("DONE", compare(self.py, self.cs, proof)["status"])
        data["csharp"]["amounts"] = dict(materials="10.00", smr="2.00", total="12.01")
        self.write(proof, data)
        self.assertEqual("BLOCKED", compare(self.py, self.cs, proof)["status"])

    def test_wrong_scope_and_clock_rejected(self):
        self.write(self.cs, dict(self.csmeta, contract_id=11))
        with self.assertRaises(ValueError):
            compare(self.py, self.cs)
        self.write(self.cs, self.csmeta)
        self.rows(self.cs, False, invalid=True)
        with self.assertRaises(ValueError):
            compare(self.py, self.cs)

    def test_timeout_kept_in_denominator(self):
        self.rows(self.cs, False, failure=True)
        result = compare(self.py, self.cs)
        self.assertEqual("BLOCKED", result["status"])
        self.assertEqual(1, result["csharp"]["failed"])
        self.assertEqual(1, result["csharp"]["outcomes"]["TIMEOUT"])
        self.assertIsNone(result["csharp"]["metrics"]["elapsed_ms"])

    def test_stale_proof_rejected(self):
        proof = self.root / "proof.json"
        data = self.proof()
        data["python"]["raw_sha256"] = "0"*64
        self.write(proof, data)
        with self.assertRaises(ValueError):
            compare(self.py, self.cs, proof)

    def test_startup_is_not_relabelled(self):
        self.write(self.py, dict(self.pymeta, scenario="python_qt_workspace_startup"))
        with self.assertRaises(ValueError):
            compare(self.py, self.cs)

    def test_common_sql_case(self):
        self.pymeta.update(scenario="sample_300", rows=300, cache="warm_process_existing_sql_cache",
                           raw="python/raw.csv", revision_stable=True)
        self.write(self.py, self.pymeta)
        self.write(self.cs, dict(SourceSha="b"*40, RunId="cs", Dataset="seed", MachineProfile="pc",
                                 Topology="LOCAL", BuildConfiguration="Release", Runtime=".NET", Os="Windows",
                                 SqlServerVersion="16", SchemaVersion="32", ContractId=10, Runs=30,
                                 RevisionStable=True, ExitCode=0, Cases=[dict(Name="sample_300")]))
        pyrows, csrows = [], []
        for i in range(31):
            common = dict(iteration=i, status="WARMUP" if i == 0 else "OK", elapsed_ms=2)
            pyrows.append(dict(common, started_ns=0, finished_ns=2*10**6, observed_rows=300,
                               result_digest="f"*64))
            csrows.append(dict(common, case="sample_300", contract_id=10, second_contract_id="",
                               cache_mode="warm_process_existing_sql_cache", rows=300,
                               started_timestamp=0, finished_timestamp=2000, stopwatch_frequency=10**6))
        self.csv(self.py.parent / "raw.csv", pyrows)
        self.csv(self.cs.parent / "samples.csv", csrows)
        self.assertEqual("PARTIAL", compare(self.py, self.cs)["status"])
        proof = self.root / "proof.json"
        values = [[i, "name", "1.25", "2.00", None, "0"] for i in range(1,301)]
        data = dict(format=1, dataset="seed", contract_id=10, scenario="sample_300",
                    expected=dict(result=values, source="independent fixture oracle"))
        for key, sha, run_id, raw in (("python", "a"*40, "py", self.py.parent / "raw.csv"),
                                     ("csharp", "b"*40, "cs", self.cs.parent / "samples.csv")):
            data[key] = dict(result=[list(row) for row in values], sha=sha, run_id=run_id,
                             raw_sha256=digest(raw), revision_stable=True)
        self.write(proof, data)
        self.assertEqual("DONE", compare(self.py, self.cs, proof)["status"])
        data["csharp"]["result"][0][3] = "2.01"
        self.write(proof, data)
        self.assertEqual("BLOCKED", compare(self.py, self.cs, proof)["status"])
        data["expected"] = dict(position_ids=[1], amounts=dict(materials="1.00"), source="wrong scope")
        self.write(proof, data)
        with self.assertRaises((ValueError, KeyError)):
            compare(self.py, self.cs, proof)

    def test_sql_version_driver_formats_and_patch_difference(self):
        self.assertTrue(same_sql_version("16.0.1000.6", "16.00.1000"))
        self.assertFalse(same_sql_version("16.0.1000.6", "16.00.1000.7"))
        self.assertFalse(same_sql_version("16.0.1000", "16.00.1001"))

    def test_early_cancel_does_not_invent_attempts(self):
        path = self.py.parent / "raw.csv"
        with path.open(newline="", encoding="utf-8") as stream:
            rows = list(csv.DictReader(stream))[:3]
        rows[-1]["status"] = "CANCELLED"
        self.csv(path, rows)
        report = compare(self.py, self.cs)
        self.assertEqual("BLOCKED", report["status"])
        self.assertEqual(3, report["python"]["attempted"])
        self.assertEqual(1, report["python"]["outcomes"]["CANCELLED"])

    def test_ui_proof_requires_provenance_and_correct_scenario(self):
        proof = self.root / "proof.json"
        data = self.proof()
        del data["expected"]["source"]
        self.write(proof, data)
        with self.assertRaises(ValueError):
            compare(self.py, self.cs, proof)
        data = self.proof()
        data["scenario"] = "sample_300"
        self.write(proof, data)
        with self.assertRaises(ValueError):
            compare(self.py, self.cs, proof)


if __name__ == "__main__":
    unittest.main()
