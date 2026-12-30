"""Small, in-memory Roslyn fixture; uses the real IndexStore's lookup and validation."""
import json
from pathlib import Path
import sys
import unittest

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / "dev-index" / "mcp"))
from index_store import IndexStore, IndexErrorDetail
from registry import CORE, LIMIT_BYTES, SEEDS, find_mechanism


class Fixture(IndexStore):
    def __init__(self):
        folder = CORE + "Db/"
        file = folder + "ContractCellSaveQueue.cs"
        other = folder + "Other.cs"
        def loc(file, line):
            return dict(file=file, line=line, column=5)
        names = [("EnqueueScoped", "A", file), ("Enqueue", "B", file),
                 ("Enqueue", "C", other), ("Use", "D", other)]
        self.data = dict(repoSha="a"*40, sourceFingerprint="b"*64,
                         definitions=[dict(id=i, name=n, **loc(f, 9)) for n, i, f in names],
                         calls=[dict(callerId="D", calleeId="A", kind="call", **loc(other, i)) for i in (12, 14)],
                         references=[dict(symbolId="A", callerId="D", kind="name", **loc(other, 12))],
                         relations=[dict(sourceId="A", targetId="B", kind="overrides", **loc(file, 9))],
                         diagnostics={"completeness": "partial"})
        self.by_id = self.by_name = None
        self.verified_files = {file, other}
        self.reads = 0

    def fresh(self, check):
        self.reads += 1
        check()
        return self.data


class RegistryTests(unittest.TestCase):
    def test_exact_candidates_and_data(self):
        store = Fixture()
        result = find_mechanism(store, "  ОЧЕРЕДЬ  записи ")
        self.assertEqual(store.reads, 1)
        self.assertEqual(result["completeness"], "partial")
        self.assertEqual([x["id"] for x in result["candidates"]], ["A", "B"])
        self.assertEqual(result["evidence"]["callers"]["rows"][0], store.data["calls"][0])
        self.assertEqual(result["evidence"]["references"]["rows"], store.data["references"])
        self.assertEqual(result["evidence"]["relations"]["rows"], store.data["relations"])
        self.assertEqual(result["confidence"]["membership"], "curated_candidate")

    def test_bounds_and_return_scope(self):
        result = find_mechanism(Fixture(), "queue", 1)
        self.assertEqual(result["candidatesOmitted"], 1)
        self.assertEqual(result["evidence"]["callers"]["total"], 2)
        self.assertEqual(result["evidence"]["callers"]["omitted"], 1)
        self.assertEqual(len(result["evidence"]["callers"]["rows"]), 1)
        self.assertEqual(result["evidence"]["callees"]["total"], 0)

    def test_overloads_are_not_coalesced_by_name(self):
        store = Fixture()
        store.data["definitions"].append(dict(store.data["definitions"][0], id="A2"))
        self.assertEqual(find_mechanism(store, "queue")["candidateTotal"], 3)

    def test_unknown_and_missing(self):
        store = Fixture()
        self.assertEqual(set(find_mechanism(store, "not a category")["categories"]), set(SEEDS))
        self.assertEqual(store.reads, 1)
        result = find_mechanism(store, "optimistic preview")
        self.assertEqual((result["status"], result["candidateTotal"]), ("not_indexed", 0))
        self.assertIn("TryCreate", {s["name"] for s in result["missingSeeds"]})
        del store.data["relations"]
        self.assertFalse(find_mechanism(store, "queue")["relationsIndexed"])

    def test_fails_closed(self):
        store = Fixture()
        store.data["calls"][0]["file"] = "../outside"
        with self.assertRaises(IndexErrorDetail):
            find_mechanism(store, "queue")
        for bad in (False, 0, 13):
            with self.assertRaises(ValueError):
                find_mechanism(store, "queue", bad)
        def cancel():
            raise TimeoutError("stopped")
        with self.assertRaises(TimeoutError):
            find_mechanism(store, "queue", check=cancel)

    def test_byte_budget_does_not_truncate_graph_ids(self):
        store = Fixture()
        big_id = "method:" + "a" * 8000
        store.data["calls"] = [dict(store.data["calls"][0], callerId=big_id) for _ in range(10)]
        result = find_mechanism(store, "queue", 12)
        self.assertLessEqual(len(json.dumps(result, ensure_ascii=False).encode()), LIMIT_BYTES)
        callers = result["evidence"]["callers"]
        self.assertGreater(callers["omitted"], 0)
        self.assertTrue(all(c["callerId"] == big_id for c in callers["rows"]))


if __name__ == "__main__":
    unittest.main()
