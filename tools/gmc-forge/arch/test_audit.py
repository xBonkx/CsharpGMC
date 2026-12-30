"""Synthetic committed-worktree tests. No product, SQL, Roslyn build, or live tests."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from audit import audit_arch, audit_arch_with_store, anchor_specs, CORE_ASSEMBLY, TESTS, TEST_ROOT, LIMIT_BYTES, compact, test_candidates
from index_store import IndexStore

APP = "src/GmcSmeta.App/Writer.cs"
OLD = "src/GmcSmeta.App/KeepLegacy.cs"
S_CALLER = "GMC-Smeta-Next:M:Fixture.Writer.Touch"
S_FAKE = "GMC-Smeta-Next:M:Fixture.Writer.ExecutePrepared"
S_OLD = "GMC-Smeta-Next:M:Fixture.Legacy.Touch"


class ArchAudit(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="forge-arch-test-")
        self.addCleanup(self.temp.cleanup)
        home = Path(self.temp.name)
        self.root = home / "repo"
        self.root.mkdir()
        self.index = home / "graph.json"
        self.nohooks = home / "nohooks"
        self.defs = []
        self.edges = []
        self.relations = []
        self.source_paths = set()
        self.git("init", "--quiet")
        self.anchor_ids = {}
        for spec in anchor_specs():
            sid = spec["exactId"] or spec["prefix"] + "(System.Int32)"
            self.anchor_ids[(spec["group"], spec["file"], spec["name"])] = sid
            if spec["name"] == "DoUndo":
                # A legitimate overload; deliberately not a duplicate.
                self.declare(spec["file"], spec["name"], spec["container"], spec["prefix"] + "(System.Int64)")
            self.declare(spec["file"], spec["name"], spec["container"], sid)
        self.declare(APP, "Touch", "Fixture.Writer", S_CALLER, "GMC-Smeta-Next")
        self.declare(APP, "ExecutePrepared", "Fixture.Writer", S_FAKE, "GMC-Smeta-Next")
        self.declare(OLD, "Touch", "Fixture.Legacy", S_OLD, "GMC-Smeta-Next")
        for path in self.source_paths:
            self.write(path, "// fixture indexed source\n")
        for classes in TESTS.values():
            for cls, methods in classes.items():
                self.write(TEST_ROOT + cls + ".cs", "public class " + cls + " {\n" +
                           "\n".join("[Fact]\n public void " + method + "() {}" for method in methods) + "\n}")
        self.base = self.commit("baseline")
        self.write(APP, "// modified indexed fixture\n")
        self.head = self.commit("app changed")
        self.save()

    def git(self, *args):
        return subprocess.check_output(["git", "-C", str(self.root), *args],
                                       stdin=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=20).decode("utf-8").strip()

    def write(self, path, text):
        p = self.root / path
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8", newline="\n")

    def commit(self, msg):
        self.git("add", "--all")
        self.git("-c", "user.name=Local fixture", "-c", "user.email=fixture@localhost",
                 "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + str(self.nohooks),
                 "commit", "--quiet", "-m", msg)
        return self.git("rev-parse", "HEAD")

    def declare(self, path, name, container, sid, assembly=CORE_ASSEMBLY):
        self.source_paths.add(path)
        self.defs.append({"file": path, "line": 1, "column": 1, "name": name, "id": sid,
                          "container": container, "assembly": assembly, "kind": "Method", "signature": sid})

    def anchor(self, group, file, name):
        return self.anchor_ids[(group, "src/GmcSmeta.Core/" + file, name)]

    def call(self, source, target, file):
        self.edges.append(dict(callerId=source, calleeId=target, file=file, line=1, column=1, kind="call"))

    def save(self):
        fs = [{"path": p, "sha256": hashlib.sha256((self.root / p).read_bytes()).hexdigest()}
              for p in sorted(self.source_paths)]
        fp = hashlib.sha256("".join(f["path"] + "\0" + f["sha256"] + "\n" for f in fs).encode()).hexdigest()
        self.index.write_text(json.dumps({"schemaVersion": 1, "repoSha": self.head, "sourceFingerprint": fp,
                                         "diagnostics": {"completeness": "partial"}, "files": fs,
                                         "definitions": self.defs, "references": [], "calls": self.edges,
                                         "relations": self.relations}), encoding="utf-8")

    def audit(self, **kw):
        return audit_arch(str(self.root), str(self.index), kw.pop("base", self.base), **kw)

    def test_existing_store_architecture_parity_and_snapshot_cleanup(self):
        writer=self.anchor("writer","Db/SqlWriteExecutor.cs","ExecutePrepared")
        self.call(S_CALLER,writer,APP)
        self.save()
        expected=self.audit()
        store=IndexStore(self.root,self.index)
        actual=audit_arch_with_store(store,self.base)
        self.assertEqual(expected,actual)
        self.assertFalse(actual["testsRun"])
        self.assertIsNone(store._batch_snapshot)
        with store.batch_snapshot():
            with self.assertRaises(ValueError):
                audit_arch_with_store(store,self.base)

    def test_reviewed_theory_with_inline_comments_is_a_candidate_not_pass(self):
        cls="SharedStructureGuardTests"
        method="ActualSharedPredicateRetainsForeignLinkAndActBoundaries"
        path=TEST_ROOT+cls+".cs"
        self.write(path, 'public class '+cls+' {\n[Theory]\n[InlineData(1)] // actual shared predicate guard\n'
                         '[InlineData(2)] // retained parent\n public void '+method+'(int value) {}\n}')
        self.head=self.commit("theory comments")
        rows=[r for r in test_candidates(self.root,self.head) if r["test"]==cls+"."+method]
        self.assertEqual(len(rows),1)
        self.assertEqual(rows[0]["status"],"candidate_not_run")
        self.assertEqual(rows[0]["line"],5)

    def test_forge_handoff_not_reported_as_product_unknown(self):
        before=self.head
        self.write("CURRENT_TASK.md","handoff")
        self.write("tools/local-qa/todo_queue.py","fixture")
        self.head=self.commit("Forge only")
        self.save()
        r=self.audit(base=before,limit=50)
        self.assertEqual(r["unknown"],[])
        self.assertEqual(r["status"],"STATIC_EVIDENCE")
        self.assertFalse(r["testsRun"])
        self.assertEqual(r["architectureAcceptance"],"not established")

    def test_exact_contacts_legacy_is_review_not_violation(self):
        writer = self.anchor("writer", "Db/SqlWriteExecutor.cs", "ExecutePrepared")
        legacy = self.anchor("legacy", "Db/SqlServerPositions.cs", "LockRevision")
        adapter = self.anchor("adapter", "Db/SqlWriteExecutor.cs", "Apply")
        self.call(S_CALLER, writer, APP)
        self.call(S_CALLER, legacy, APP)
        self.call(S_OLD, legacy, OLD)  # unchanged legacy must not be flagged
        self.call(S_CALLER, S_FAKE, APP)  # unrelated same name must not count
        self.relations.append(dict(sourceId=S_CALLER, targetId=adapter, file=APP,
                                   line=1, column=1, kind="implements"))
        self.save()
        graph_bytes = self.index.read_bytes()
        result = self.audit(limit=50)
        self.assertEqual(result["status"], "REVIEW")
        self.assertFalse(result["testsRun"])
        self.assertEqual(result["architectureAcceptance"], "not established")
        self.assertEqual(result["counts"]["directContacts"], 3)
        self.assertEqual(result["counts"]["review"], 2)
        self.assertEqual({r["targetId"] for r in result["contacts"]}, {writer, legacy, adapter})
        self.assertTrue(all(r["file"] == APP for r in result["contacts"]))
        self.assertEqual({r["reason"] for r in result["review"]},
                         {"touched_file_legacy_contact_not_violation", "review_owner_or_adapter_reuse_not_duplicate"})
        self.assertEqual(result["counts"]["missingAnchors"], 0)
        self.assertEqual(result["counts"]["missingTestCandidates"], 0)
        self.assertNotIn("duplicate implementations", compact(result))
        self.assertEqual(self.index.read_bytes(), graph_bytes)
        self.assertEqual(self.git("status", "--porcelain"), "")

    def test_same_name_and_legitimate_overload_not_duplicate(self):
        self.call(S_CALLER, S_FAKE, APP)
        self.save()
        result = self.audit(limit=50)
        self.assertEqual(result["status"], "UNKNOWN")
        self.assertIn("partial_semantic_graph", result["unknown"])
        self.assertEqual(result["counts"]["review"], 0)
        self.assertEqual(result["counts"]["directContacts"], 0)
        undo = [a for a in result["anchors"] if a["group"] == "undo" and ".DoUndo(" in a["id"]]
        self.assertEqual(len({a["id"] for a in undo}), 2)

    def test_no_product_delta_is_only_static_evidence(self):
        result = self.audit(base=self.head, limit=50)
        self.assertEqual(result["status"], "STATIC_EVIDENCE")
        self.assertEqual(result["counts"]["changedFiles"], 0)
        self.assertTrue(all(t["status"] == "candidate_not_run" for t in result["testCandidates"]))
        self.assertEqual(result["architectureAcceptance"], "not established")

    def test_missing_anchor_and_test_are_unknown(self):
        target = self.anchor("writer", "Db/SqlWriteExecutor.cs", "ExecutePrepared")
        self.defs = [d for d in self.defs if d["id"] != target]
        p = TEST_ROOT + "SqlStrictMetaRevGuardTests.cs"
        self.write(p, "public class SqlStrictMetaRevGuardTests {}")
        old = self.head
        self.head = self.commit("remove reviewed test candidate")
        self.save()
        result = self.audit(base=old, limit=50)
        self.assertIn("reviewed_anchor_missing_or_unresolved", result["unknown"])
        self.assertIn("reviewed_test_candidate_missing_or_unproved", result["unknown"])
        self.assertEqual(result["status"], "UNKNOWN")
        self.assertFalse(result["testsRun"])

    def test_unindexed_xaml_sql_and_rename_are_unknown(self):
        self.write("src/GmcSmeta.App/Fake.xaml", "<Window/>")
        self.write("src/sql/fake.sql", "-- fixture, never executed")
        old = self.head
        self.head = self.commit("new XAML and SQL")
        self.save()
        result = self.audit(base=old)
        self.assertEqual(result["status"], "UNKNOWN")
        self.assertIn("unmodeled_xaml", result["unknown"])
        self.assertIn("unmodeled_sql", result["unknown"])

    def test_dirty_and_stale_refuse(self):
        self.write(APP, "// dirty")
        with self.assertRaisesRegex(ValueError, "clean"):
            self.audit()
        # Commit dirty source but do not rebuild index.
        self.head = self.commit("new revision")
        with self.assertRaisesRegex(ValueError, "Stale"):
            self.audit()
        with self.assertRaisesRegex(ValueError, "ancestor"):
            self.audit(base="main")

    def test_limit_and_budget(self):
        writer = self.anchor("writer", "Db/SqlWriteExecutor.cs", "ExecutePrepared")
        for i in range(80):
            self.call(S_CALLER, writer, APP)
        self.save()
        result = self.audit(limit=1)
        self.assertEqual(result["counts"]["directContacts"], 80)
        self.assertEqual(len(result["contacts"]), 1)
        self.assertTrue(result["truncated"])
        self.assertLess(len(compact(result).encode("utf-8")), LIMIT_BYTES)
        with self.assertRaises(ValueError):
            self.audit(limit=51)


if __name__ == "__main__":
    unittest.main()
