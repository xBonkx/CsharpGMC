"""Synthetic local worktrees and mocked engine contract; no real engine/SQL/build."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from manager import manage, ENGINE_DIR, ENGINE_DLL, Refusal

PRODUCT = "src/GmcSmeta.Core/A.cs"


def sha(s):
    return hashlib.sha256(s).hexdigest()


class MockEngine:
    def __init__(self):
        self.calls = []
        self.after_build = None
        self.fail_build = False
        self.key_override = None
        self.supports_reuse_core = False
        self.reuse_calls = []
        self.incremental = None
        self.supports_transfer_identical=False
        self.transfer_eligible=True
        self.transfer_corrupt=False
        self.transfer_calls=[]

    def key(self, root):
        head = git(root, "rev-parse", "HEAD")
        fp = sha((root / PRODUCT).read_bytes())
        worktree = sha(str(root.resolve()).encode())
        key = sha((worktree + fp).encode())
        if self.key_override:
            key = self.key_override
        return {"indexedAtSha": head, "worktreeId": worktree, "graphKey": key, "sourceFingerprint": fp}

    def install(self, root, path):
        path.parent.mkdir(parents=True, exist_ok=True)
        graph = self.key(root)
        path.write_text(json.dumps(graph), encoding="utf-8")
        Path(str(path) + ".proof.json").write_text(json.dumps(graph), encoding="utf-8")

    def __call__(self, dll, root, op, path=None, *, reuse_core=None,transfer_from=None):
        self.calls.append((op, str(root), str(path) if path is not None else ""))
        if op == "cache-key":
            key = self.key(root)
            features=[]
            if self.supports_reuse_core:features.append("reuse-core")
            if self.supports_transfer_identical:features.append("transfer-identical")
            if features:key["features"]=features
            return key
        if op == "build":
            assert (path.parent / ".ensure.lock").is_file()
            assert not path.exists()
            assert not Path(str(path) + ".proof.json").exists()
            if self.fail_build:
                raise Refusal("BUILD_UNCONFIRMED", "mock engine failed")
            self.install(root, path)
            if reuse_core is not None:
                assert self.supports_reuse_core
                assert reuse_core != path
                assert reuse_core.is_file() and Path(str(reuse_core) + ".proof.json").is_file()
                self.reuse_calls.append(reuse_core)
            if self.after_build:
                self.after_build()
            summary = {"graphKey": self.key(root)["graphKey"]}
            if reuse_core is not None and self.incremental is not None:
                summary["incremental"] = self.incremental
            return summary
        if op=="transfer-identical":
            assert self.supports_transfer_identical and (path.parent/".ensure.lock").is_file() and transfer_from is not None
            prior_root,prior_index=transfer_from
            assert prior_root!=root and prior_index!=path and prior_index.is_file() and not path.exists()
            self.transfer_calls.append((prior_root,prior_index))
            if not self.transfer_eligible:return {"eligible":False,"reason":"different_verified_inputs"}
            self.install(root,path)
            key=self.key(root)
            return {"eligible":True,"reason":"verified_identical_inputs","repoSha":key["indexedAtSha"],"graphKey":"bad" if self.transfer_corrupt else key["graphKey"],
                    "fromRepoSha":self.key(prior_root)["indexedAtSha"],"transferredBytes":100}
        if op == "verify-cache":
            try:
                graph = json.loads(path.read_text(encoding="utf-8"))
                proof = json.loads(Path(str(path) + ".proof.json").read_text(encoding="utf-8"))
            except (OSError, ValueError):
                raise Refusal("ENGINE_VERIFICATION_REFUSED", "invalid mock proof")
            current = self.key(root)
            if graph != proof or any(graph.get(k) != current[k] for k in ("worktreeId", "graphKey", "sourceFingerprint")):
                raise Refusal("ENGINE_VERIFICATION_REFUSED", "wrong mock worktree/key")
            return {**graph, "verified": True, "verifiedRepoSha": current["indexedAtSha"],
                    "graphSha256": sha(path.read_bytes())}
        raise AssertionError(op)


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args], stdin=subprocess.DEVNULL,
                                   stderr=subprocess.PIPE, timeout=20).decode("utf-8").strip()


def write(root, rel, content):
    path = root / rel
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8", newline="\n")


class Manager(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="forge-index-test-")
        self.addCleanup(self.temp.cleanup)
        home = Path(self.temp.name).resolve()
        self.target, self.trusted, self.cache = (home / p for p in ("target", "trusted", "cache"))
        for p in (self.target, self.trusted, self.cache):
            p.mkdir()
        self.nohooks = home / "nohooks"
        for root in (self.target, self.trusted):
            git(root, "init", "--quiet")
            # A second checkout must have the same actual source bytes for
            # this exact-source fixture, not merely identical Git blob IDs.
            git(root, "config", "--local", "core.autocrlf", "false")
            write(root, ".gitignore", "bin/\nobj/\n")
            write(root, ENGINE_DIR + "/Program.cs", "// trusted engine\n")
            write(root, ENGINE_DIR + "/GmcSmeta.DevIndex.csproj", "<Project/>")
            write(root, PRODUCT, "// product fixture\n")
            self.commit(root, "initial")
        dll = self.trusted / ENGINE_DLL
        for p in (dll, dll.with_suffix(".deps.json"), dll.with_suffix(".runtimeconfig.json")):
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_bytes(b"fixture only, never executed")
        self.engine = MockEngine()
        self.mock = patch("manager.run_engine", side_effect=self.engine)
        self.mock.start()
        self.addCleanup(self.mock.stop)

    def commit(self, root, msg):
        git(root, "add", "--all")
        git(root, "-c", "user.name=Local fixture", "-c", "user.email=fixture@localhost",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + str(self.nohooks),
            "commit", "--quiet", "-m", msg)

    def manage(self, root=None, **kw):
        return manage(str(root or self.target), str(kw.pop("cache_home", self.cache)),
                      _trusted=self.trusted, **kw)

    def ops(self):
        return [r[0] for r in self.engine.calls]

    def test_status_read_only_ensure_reuse_and_doc_only_change(self):
        status = self.manage()
        self.assertEqual(status["status"], "NEEDS_BUILD")
        self.assertEqual(list(self.cache.iterdir()), [])
        self.assertEqual(self.ops(), ["cache-key"])
        planned = self.cache / status["worktreeId"] / status["graphKey"] / "index.json"
        self.assertEqual(Path(status["derivedIndex"]), planned)
        self.assertEqual(Path(status["trustedForgeCli"]), self.trusted / "tools/gmc-forge/gmc.py")
        built = self.manage(ensure=True, snippet=True)
        self.assertEqual(built["status"], "READY")
        self.assertFalse(built["reused"])
        self.assertEqual(Path(built["index"]), planned)
        self.assertEqual(built["graphKey"], status["graphKey"])
        self.assertFalse((planned.parent / ".ensure.lock").exists())
        self.assertEqual(self.ops().count("build"), 1)
        self.assertIn("gmc-forge-" + status["worktreeId"][:12], built["mcpConfigSnippet"])
        self.assertIn("--verify-cache", built["mcpConfigSnippet"])
        self.assertFalse(built["configSaved"])
        self.assertFalse((self.target / ".codex").exists())
        original = built["indexedAtSha"]
        raw = planned.read_bytes()
        write(self.target, "README.md", "doc-only update")
        self.commit(self.target, "docs")
        reused = self.manage(ensure=True)
        self.assertEqual(reused["status"], "READY")
        self.assertTrue(reused["reused"])
        self.assertEqual(self.ops().count("build"), 1)
        self.assertEqual(reused["indexedAtSha"], original)
        self.assertNotEqual(reused["verifiedRepoSha"], original)
        self.assertEqual(planned.read_bytes(), raw)

    def test_distinct_worktree_same_head_and_candidate_not_shared(self):
        built = self.manage(ensure=True)
        other = self.target.parent / "other"
        git(self.target, "worktree", "add", "--detach", str(other), git(self.target, "rev-parse", "HEAD"))
        self.assertEqual(git(other, "rev-parse", "HEAD"), git(self.target, "rev-parse", "HEAD"))
        status = self.manage(root=other)
        self.assertEqual(status["status"], "NEEDS_BUILD")
        self.assertNotEqual(status["worktreeId"], built["worktreeId"])
        self.assertNotEqual(status["derivedIndex"], built["index"])
        denied = self.manage(root=other, candidate_index=built["index"], ensure=True)
        self.assertEqual(denied["status"], "CANDIDATE_INVALID")
        self.assertEqual(self.ops().count("build"), 1)

    def new_doc_worktree(self,name):
        target=self.target.parent/name
        git(self.target,"worktree","add","--detach",str(target),git(self.target,"rev-parse","HEAD"))
        write(target,"README.md",name);self.commit(target,"docs only")
        return target

    def test_explicit_verified_identical_transfer_distinct_checkout_no_cold_build(self):
        self.engine.supports_transfer_identical=True
        old=self.manage(ensure=True);prior=Path(old["index"]);raw=prior.read_bytes()
        other=self.new_doc_worktree("new-docs")
        result=self.manage(root=other,ensure=True,transfer_from=(self.target,prior))
        self.assertEqual(result["status"],"READY",result)
        self.assertEqual(result["transferIdentical"],{"requested":True,"reused":True,"reason":"verified_identical_inputs","transferredBytes":100})
        self.assertEqual(result["indexedAtSha"],git(other,"rev-parse","HEAD"))
        self.assertNotEqual(result["worktreeId"],old["worktreeId"])
        self.assertEqual(self.ops().count("build"),1);self.assertEqual(self.ops().count("transfer-identical"),1)
        self.assertEqual(prior.read_bytes(),raw)
        self.assertTrue(any(op=="verify-cache" and root==str(other) for op,root,_ in self.engine.calls))

    def test_identical_transfer_changed_inputs_cold_once_or_invalid_outcome_hold(self):
        self.engine.supports_transfer_identical=True
        old=self.manage(ensure=True);prior=Path(old["index"])
        source=self.new_doc_worktree("source-change");write(source,PRODUCT,"changed indexed source");self.commit(source,"source")
        changed=self.manage(root=source,ensure=True,transfer_from=(self.target,prior))
        self.assertEqual(changed["status"],"READY",changed);self.assertEqual(changed["transferIdentical"]["reason"],"different_source_fingerprint")
        self.assertEqual(self.ops().count("transfer-identical"),0)
        other=self.new_doc_worktree("config-change");self.engine.transfer_eligible=False
        fallback=self.manage(root=other,ensure=True,transfer_from=(self.target,prior))
        self.assertEqual(fallback["status"],"READY",fallback);self.assertEqual(fallback["transferIdentical"]["reason"],"different_verified_inputs")
        self.assertEqual(self.ops().count("build"),3)
        bad=self.new_doc_worktree("bad-transfer");self.engine.transfer_eligible=True;self.engine.transfer_corrupt=True
        refused=self.manage(root=bad,ensure=True,transfer_from=(self.target,prior))
        self.assertEqual(refused["status"],"BUILD_UNCONFIRMED",refused);self.assertEqual(self.ops().count("build"),3)

    def test_explicit_existing_special_graph_reuses_without_migration(self):
        special = self.cache / "dev-registered" / "index.json"
        self.engine.install(self.target, special)
        result = self.manage(candidate_index=str(special), ensure=True)
        self.assertEqual(result["status"], "READY")
        self.assertEqual(Path(result["index"]), special)
        self.assertNotEqual(result["derivedIndex"], result["index"])
        self.assertFalse(Path(result["derivedIndex"]).parent.exists())
        self.assertNotIn("build", self.ops())
        outside = self.target.parent / "outside" / "index.json"
        self.engine.install(self.target, outside)
        refused = self.manage(candidate_index=str(outside), ensure=True)
        self.assertEqual(refused["status"], "INVALID_CANDIDATE")
        self.assertNotIn("build", self.ops())

    def test_occupied_invalid_cache_not_overwritten(self):
        status = self.manage()
        derived = Path(status["derivedIndex"])
        derived.parent.mkdir(parents=True)
        derived.write_bytes(b"foreign partial")
        refusal = self.manage(ensure=True)
        self.assertEqual(refusal["status"], "INVALID_CACHE")
        self.assertEqual(derived.read_bytes(), b"foreign partial")
        self.assertNotIn("build", self.ops())
        Path(str(derived) + ".proof.json").write_bytes(b"bad")
        refusal = self.manage(ensure=True)
        self.assertEqual(refusal["status"], "INVALID_CACHE")
        self.assertEqual(derived.read_bytes(), b"foreign partial")
        self.assertNotIn("build", self.ops())

    def test_busy_lock_is_not_taken_over(self):
        status = self.manage()
        lock = Path(status["derivedIndex"]).parent / ".ensure.lock"
        lock.parent.mkdir(parents=True)
        lock.write_bytes(b"other process")
        result = self.manage(ensure=True)
        self.assertEqual(result["status"], "BUSY")
        self.assertEqual(lock.read_bytes(), b"other process")
        self.assertNotIn("build", self.ops())

    def test_engine_mismatch_or_missing_no_run(self):
        write(self.target, ENGINE_DIR + "/Program.cs", "// changed engine\n")
        self.commit(self.target, "engine changed")
        self.assertEqual(self.manage(ensure=True)["status"], "ENGINE_BUILD_REQUIRED")
        self.assertEqual(self.ops(), [])
        # Same trusted source again; missing fixed local Release DLL.
        write(self.target, ENGINE_DIR + "/Program.cs", "// trusted engine\n")
        self.commit(self.target, "engine restored")
        (self.trusted / ENGINE_DLL).unlink()
        self.assertEqual(self.manage(ensure=True)["status"], "ENGINE_BUILD_REQUIRED")
        self.assertEqual(self.ops(), [])

    def test_mid_build_key_change_and_unconfirmed_never_retry(self):
        self.engine.after_build = lambda: setattr(self.engine, "key_override", "a" * 64)
        status = self.manage()
        old = Path(status["derivedIndex"])
        result = self.manage(ensure=True)
        self.assertEqual(result["status"], "PLAN_CHANGED")
        self.assertTrue(old.exists())  # no deletion or automatic retry
        self.assertFalse((old.parent / ".ensure.lock").exists())
        self.assertEqual(self.ops().count("build"), 1)
        self.engine.after_build = None
        self.engine.fail_build = True
        new = Path(self.manage()["derivedIndex"])
        self.assertNotEqual(old, new)
        result = self.manage(ensure=True)
        self.assertEqual(result["status"], "BUILD_UNCONFIRMED")
        self.assertFalse((new.parent / ".ensure.lock").exists())
        self.assertTrue(old.exists())
        self.assertEqual(self.ops().count("build"), 2)

    def _old_core(self):
        old = self.manage(ensure=True)
        self.assertEqual(old["status"], "READY")
        path = Path(old["index"])
        proof = Path(str(path) + ".proof.json")
        raw, witness = path.read_bytes(), proof.read_bytes()
        write(self.target, PRODUCT, "// new App/Core fixture changes key")
        self.commit(self.target, "changed product inputs")
        return path, raw, witness

    def test_explicit_core_reuse_reports_only_observed_and_retains_prior(self):
        old, raw, witness = self._old_core()
        self.engine.supports_reuse_core = True
        self.engine.incremental = {"requested": True, "reused": True, "reason": "verified_core_walker",
                                   "reusedReferences": 123, "reusedCalls": 45}
        start = len(self.engine.calls)
        ready = self.manage(ensure=True, reuse_core=str(old))
        self.assertEqual(ready["status"], "READY")
        self.assertFalse(ready["reused"])
        self.assertTrue(ready["coreReuseRequested"])
        self.assertTrue(ready["reuseCoreSupported"])
        self.assertEqual(ready["incremental"], self.engine.incremental)
        self.assertEqual(self.engine.reuse_calls, [old])
        self.assertNotEqual(Path(ready["index"]), old)
        self.assertEqual(old.read_bytes(), raw)
        self.assertEqual(Path(str(old) + ".proof.json").read_bytes(), witness)
        self.assertFalse(any(c[0] == "verify-cache" and c[2] == str(old) for c in self.engine.calls[start:]))
        self.assertEqual(self.ops().count("build"), 2)
        existing = self.manage(ensure=True, reuse_core=str(old))
        self.assertTrue(existing["reused"])
        self.assertNotIn("incremental", existing)
        self.assertEqual(self.ops().count("build"), 2)

    def test_engine_cold_fallback_reported_without_claiming_reuse(self):
        old, _, _ = self._old_core()
        self.engine.supports_reuse_core = True
        self.engine.incremental = {"requested": True, "reused": False, "reason": "core_changed",
                                   "reusedReferences": 0, "reusedCalls": 0}
        ready = self.manage(ensure=True, reuse_core=str(old))
        self.assertEqual(ready["status"], "READY")
        self.assertEqual(ready["incremental"], self.engine.incremental)
        write(self.target, PRODUCT, "// another source change")
        self.commit(self.target, "another change")
        self.engine.incremental = None
        unknown = self.manage(ensure=True, reuse_core=str(old))
        self.assertEqual(unknown["status"], "READY")
        self.assertTrue(unknown["coreReuseRequested"])
        self.assertNotIn("incremental", unknown)

    def test_unavailable_feature_and_invalid_prior_do_not_build(self):
        old, _, _ = self._old_core()
        planned = self.manage()
        self.assertFalse(planned["reuseCoreSupported"])
        denied = self.manage(ensure=True, reuse_core=str(old))
        self.assertEqual(denied["status"], "ENGINE_FEATURE_UNAVAILABLE")
        self.assertFalse(Path(planned["derivedIndex"]).parent.exists())
        self.assertEqual(self.ops().count("build"), 1)
        self.assertEqual(self.manage(reuse_core=str(old))["status"], "INVALID_OPTION")
        self.assertEqual(self.manage(ensure=True, candidate_index=str(old), reuse_core=str(old))["status"], "INVALID_OPTION")
        self.engine.supports_reuse_core = True
        outside = self.target.parent / "outside" / "index.json"
        self.engine.install(self.target, outside)
        self.assertEqual(self.manage(ensure=True, reuse_core=str(outside))["status"], "INVALID_REUSE_CORE")
        self.assertEqual(self.manage(ensure=True, reuse_core=planned["derivedIndex"])["status"], "INVALID_REUSE_CORE")
        Path(str(old) + ".proof.json").unlink()
        self.assertEqual(self.manage(ensure=True, reuse_core=str(old))["status"], "INVALID_REUSE_CORE")
        self.assertEqual(self.ops().count("build"), 1)

    def test_prior_changes_mid_build_no_retry_or_reuse_claim(self):
        old, _, _ = self._old_core()
        self.engine.supports_reuse_core = True
        self.engine.after_build = lambda: Path(str(old) + ".proof.json").write_text("external change", encoding="utf-8")
        planned = Path(self.manage()["derivedIndex"])
        refused = self.manage(ensure=True, reuse_core=str(old))
        self.assertEqual(refused["status"], "PLAN_CHANGED")
        self.assertNotIn("incremental", refused)
        self.assertTrue(old.exists())
        self.assertTrue(planned.exists())
        self.assertFalse((planned.parent / ".ensure.lock").exists())
        self.assertEqual(self.ops().count("build"), 2)

    def test_invalid_paths_and_uncommitted_engine_source_refuse(self):
        self.assertEqual(self.manage(cache_home=self.target)["status"], "INVALID_CACHE_ROOT")
        self.assertEqual(self.manage(cache_home=self.cache.parent)["status"], "INVALID_CACHE_ROOT")
        self.assertEqual(self.manage(cache_home=self.cache / "absent")["status"], "INVALID_PATH")
        self.assertEqual(manage(".", str(self.cache), _trusted=self.trusted)["status"], "INVALID_PATH")
        write(self.target, ENGINE_DIR + "/New.cs", "// untracked")
        self.assertEqual(self.manage(ensure=True)["status"], "ENGINE_BUILD_REQUIRED")
        self.assertEqual(self.ops(), [])


if __name__ == "__main__":
    unittest.main()
