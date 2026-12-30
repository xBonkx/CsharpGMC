import hashlib
import json
import queue
import threading
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SERVER = Path(__file__).with_name("server.py")
SOURCE = "src/GmcSmeta.Core/A.cs"
APP_SOURCE = "src/GmcSmeta.App/B.cs"
PREFIX = "Demo:M:Demo."


class LocalMcp(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="gmc-devindex-test-")
        self.addCleanup(self.tmp.cleanup)
        home = Path(self.tmp.name)
        self.home = home
        self.repo = home / "repo"
        self.repo.mkdir()
        self.index = home / "index.json"
        self.file = self.repo / SOURCE
        self.file.parent.mkdir(parents=True)
        self.file.write_bytes(b"class A { void One() {} }")
        self.app_file = self.repo / APP_SOURCE
        self.app_file.parent.mkdir(parents=True)
        self.app_file.write_bytes(b"class B { void Test() {} }")
        def git(*args):
            return subprocess.check_output(["git", "-C", str(self.repo), *args], stderr=subprocess.PIPE).decode().strip()
        git("init", "--quiet")
        git("-c", "core.autocrlf=false", "add", SOURCE, APP_SOURCE)
        git("-c", "user.name=Local fixture", "-c", "user.email=fixture@localhost",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + str(home / "nohooks"),
            "commit", "--quiet", "-m", "fixture")
        files = [{"path": path, "sha256": hashlib.sha256((self.repo / path).read_bytes()).hexdigest()}
                 for path in sorted([SOURCE, APP_SOURCE])]
        fp = hashlib.sha256("".join(f["path"] + "\0" + f["sha256"] + "\n" for f in files).encode()).hexdigest()
        self.data = {"schemaVersion": 1, "repoSha": git("rev-parse", "HEAD"),
                     "sourceFingerprint": fp,
                     "generatedAt": "2026-01-01T00:00:00Z", "diagnostics": {"completeness": "partial"},
                     "definitions": [], "references": [], "calls": [], "relations": [], "files": files}
        one, a, b = [PREFIX + x for x in ("A.One", "A.Test", "B.Test")]
        for line, sid in enumerate((one, a, b), 1):
            self.data["definitions"].append(dict(id=sid, name=sid.split(".")[-1], file=APP_SOURCE if sid == b else SOURCE, line=line,
                                               column=4, assembly="Demo", kind="Method", signature=sid))
        self.data["references"].append(dict(symbolId=one, file=SOURCE, line=4, column=3, kind="name", callerId=a))
        self.data["calls"].append(dict(callerId=a, calleeId=one, file=SOURCE, line=4, column=3, kind="call"))
        self.data["relations"].extend([
            dict(sourceId=a, targetId=one, file=SOURCE, line=2, column=4, kind="implements"),
            dict(sourceId=b, targetId=one, file=APP_SOURCE, line=3, column=4, kind="overrides"),
        ])
        self.save()
        self.command = [sys.executable, "-B", str(SERVER), "--repo", str(self.repo), "--index", str(self.index)]

    def save(self):
        self.index.write_text(json.dumps(self.data), encoding="utf-8")

    def query(self, tool, args=None, fail=False):
        p = subprocess.run(self.command + ["query", tool, json.dumps(args or {})], capture_output=True, timeout=20)
        self.assertEqual(p.returncode, 2 if fail else 0, (p.stdout, p.stderr))
        return json.loads(p.stdout)

    def test_cli_and_bounds(self):
        self.assertTrue(self.query("status")["fresh"])
        self.assertEqual(self.query("search_symbols", {"query": "TesT", "limit": 1})["truncated"], True)
        self.assertTrue(self.query("definition", {"symbol": "Test"})["ambiguous"])
        self.assertEqual(self.query("definition", {"symbol": PREFIX + "A.Test"})["rows"][0]["line"], 2)
        self.assertEqual(self.query("references", {"symbol": "One"})["total"], 1)
        self.assertEqual(self.query("callers", {"symbol": "One"})["rows"][0]["callerId"], PREFIX + "A.Test")
        self.assertEqual(self.query("callees", {"symbol": PREFIX + "A.Test"})["rows"][0]["calleeId"], PREFIX + "A.One")
        self.assertFalse(self.query("definition", {"symbol": "Unknown"})["found"])
        self.assertIn("error", self.query("search_symbols", {"query": "a", "limit": 51}, True))
        self.assertIn("error", self.query("status", {"path": "outside"}, True))

    def test_dirty_and_scope(self):
        self.file.write_bytes(b"class B { void Two() {} }")
        self.assertIn("Stale", self.query("definition", {"symbol": "One"}, True)["error"])
        self.file.write_bytes(b"class A { void One() {} }")
        (self.file.parent / "Untracked.cs").write_text("class Untracked {}")
        self.assertIn("inventory", self.query("status", fail=True)["error"])
        self.data["repoSha"] = "0" * 40
        self.save()
        self.assertIn("HEAD", self.query("status", fail=True)["error"])

    def test_corrupt_manifest(self):
        self.data["sourceFingerprint"] = "0" * 64
        self.save()
        self.assertIn("fingerprint", self.query("status", fail=True)["error"])
        self.data["files"][0]["path"] = "src/GmcSmeta.Core/../../outside.cs"
        self.save()
        self.assertIn("Unsafe", self.query("status", fail=True)["error"])

    def test_relations_and_impact(self):
        # A partial declaration with the same stable ID is not a second implementation.
        original = self.data["relations"][0]
        self.data["relations"].append(dict(original, line=9))
        self.data["definitions"].append(dict(self.data["definitions"][1], line=9))
        self.save()
        status = self.query("status")
        self.assertTrue(status["relationsIndexed"])
        self.assertEqual(status["counts"]["relations"], 3)
        rows = self.query("implementations", {"symbol": "One"})
        self.assertEqual(rows["total"], 2)
        self.assertEqual({r["kind"] for r in rows["rows"]}, {"implements", "overrides"})
        self.assertEqual({r["file"] for r in rows["rows"]}, {SOURCE, APP_SOURCE})
        self.assertEqual(next(r for r in rows["rows"] if r["file"] == SOURCE)["line"], 2)
        self.assertTrue(self.query("implementations", {"symbol": "One", "limit": 1})["truncated"])
        ambiguity = self.query("implementations", {"symbol": "Test"})
        self.assertTrue(ambiguity["ambiguous"])
        self.assertEqual(ambiguity["total"], 2)
        self.assertFalse(self.query("implementations", {"symbol": "missing"})["found"])
        self.assertEqual(self.query("implementations", {"symbol": PREFIX + "A.Test"})["total"], 0)

        impact = self.query("impact", {"symbol": "One"})
        self.assertEqual(impact["scope"], "direct")
        self.assertFalse(impact["complete"])
        self.assertEqual(impact["total"], 2)
        by_file = {r["file"]: r for r in impact["rows"]}
        self.assertEqual([by_file[SOURCE][k] for k in ("references", "calls", "relations")], [1, 1, 1])
        self.assertEqual([by_file[APP_SOURCE][k] for k in ("references", "calls", "relations")], [0, 0, 1])
        limited = self.query("impact", {"symbol": "One", "limit": 1})
        self.assertTrue(limited["truncated"])
        self.assertEqual(len(limited["modules"]), 2)
        self.assertTrue(self.query("impact", {"symbol": "Test"})["ambiguous"])
        self.assertIn("error", self.query("implementations", {"symbol": "One", "limit": 51}, True))
        self.app_file.write_bytes(b"dirty")
        self.assertIn("Stale", self.query("impact", {"symbol": "One"}, True)["error"])
        self.assertIn("Stale", self.query("implementations", {"symbol": "One"}, True)["error"])

    def test_older_index_has_no_relations(self):
        del self.data["relations"]
        self.save()
        self.assertFalse(self.query("status")["relationsIndexed"])
        self.assertNotIn("relations", self.query("status")["counts"])
        self.assertEqual(self.query("callers", {"symbol": "One"})["total"], 1)
        for t in ("implementations", "impact"):
            self.assertIn("not indexed", self.query(t, {"symbol": "One"}, True)["error"])
        self.data["relations"] = {}
        self.save()
        self.assertIn("Malformed index array", self.query("status", fail=True)["error"])

    def test_two_worktrees_fail_closed(self):
        # Both real worktrees begin at identical HEAD and source bytes, then diverge.
        other = self.home / "other"
        git = ["git", "-C", str(self.repo)]
        subprocess.run(git + ["worktree", "add", "--detach", str(other), self.data["repoSha"]],
                       stdin=subprocess.DEVNULL, capture_output=True, check=True, timeout=20)
        self.assertEqual((other / SOURCE).read_bytes(), self.file.read_bytes())
        self.assertEqual(subprocess.check_output(["git", "-C", str(other), "rev-parse", "HEAD"]).decode().strip(),
                         self.data["repoSha"])
        original = self.query("status")
        self.assertEqual(Path(original["workspace"]), self.repo.resolve())
        self.assertEqual(original["repoSha"], self.data["repoSha"])
        self.assertIn("Workspace mismatch", self.query("status", {"workspace": str(other)}, True)["error"])
        self.assertIn("Workspace mismatch", self.query("status", {"workspace":
                      str(self.repo.parent / "other" / ".." / self.repo.name)}, True)["error"])
        self.assertIn("Workspace mismatch", self.query("status", {"workspace": "."}, True)["error"])

        # A wrong workspace is refused even when the pinned cache cannot be parsed.
        self.index.write_bytes(b"not valid JSON")
        self.assertIn("Workspace mismatch", self.query("status", {"workspace": str(other)}, True)["error"])
        self.assertIn("unreadable", self.query("status", fail=True)["error"])
        self.save()
        (other / SOURCE).write_bytes(b"dirty second worktree")
        self.assertTrue(self.query("status")["fresh"])
        wrong = subprocess.run([sys.executable, "-B", str(SERVER), "--repo", str(other),
                                "--index", str(self.index), "query", "status"],
                               capture_output=True, timeout=20)
        self.assertEqual(wrong.returncode, 2)
        self.assertIn("Stale", json.loads(wrong.stdout)["error"])

    def test_external_source_pointer_refused(self):
        self.data["definitions"][0]["file"] = "../outside.cs"
        self.save()
        self.assertIn("coordinate", self.query("definition", {"symbol": "One"}, True)["error"])
        self.data["calls"][0]["file"] = "../outside.cs"
        self.save()
        self.assertIn("coordinate", self.query("callers", {"symbol": "One"}, True)["error"])
        self.data["relations"][0]["file"] = "../outside.cs"
        self.save()
        self.assertIn("coordinate", self.query("implementations", {"symbol": "One"}, True)["error"])

    def test_real_stdio(self):
        p = subprocess.Popen(self.command + ["stdio"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                             stderr=subprocess.PIPE, text=True, encoding="utf-8")
        replies = queue.Queue()
        def reader():
            for line in p.stdout:
                replies.put(line)
        threading.Thread(target=reader, daemon=True).start()
        try:
            def send(method, params=None, rid=None, add_workspace=True):
                if method == "tools/call" and add_workspace:
                    params = dict(params)
                    args = dict(params.get("arguments", {}))
                    args.setdefault("workspace", str(self.repo.resolve()))
                    params["arguments"] = args
                m = {"jsonrpc": "2.0", "method": method}
                if params is not None: m["params"] = params
                if rid is not None: m["id"] = rid
                p.stdin.write(json.dumps(m) + "\n")
                p.stdin.flush()

            def read(rid):
                try:
                    reply = json.loads(replies.get(timeout=10))
                except queue.Empty:
                    self.fail(f"MCP timeout at {rid}, child exit {p.poll()}")
                self.assertEqual(reply["id"], rid)
                return reply
            send("initialize", {"protocolVersion": "future", "capabilities": {}, "clientInfo":
                                {"name": "local-smoke", "version": "1"}}, 1)
            self.assertEqual(read(1)["result"]["protocolVersion"], "2025-11-25")
            send("notifications/initialized")
            send("tools/list", {}, 2)
            listed = read(2)["result"]["tools"]
            names = {t["name"] for t in listed}
            self.assertLessEqual({"status", "definition", "references", "callers", "callees", "search_symbols",
                                  "implementations", "impact", "context_pack", "find_mechanism"}, names)
            self.assertTrue(all("workspace" in t["inputSchema"]["required"] for t in listed))
            send("tools/call", {"name": "status", "arguments": {}}, 21, add_workspace=False)
            self.assertTrue(read(21)["result"]["isError"])
            send("tools/call", {"name": "status", "arguments": {"workspace": str(self.home)}}, 22)
            self.assertIn("Workspace mismatch", read(22)["result"]["content"][0]["text"])
            send("notifications/cancelled", {"requestId": "nonexistent"})
            send("ping", {}, 3)
            self.assertEqual(read(3)["result"], {})
            send("tools/call", {"name": "callers", "arguments": {"symbol": "One"}}, 4)
            caller_result = json.loads(read(4)["result"]["content"][0]["text"])
            self.assertEqual(caller_result["total"], 1)
            self.assertEqual(Path(caller_result["workspace"]), self.repo.resolve())
            self.assertEqual(caller_result["repoSha"], self.data["repoSha"])
            send("tools/call", {"name": "implementations", "arguments": {"symbol": "One"}}, 41)
            self.assertEqual(json.loads(read(41)["result"]["content"][0]["text"])["total"], 2)
            send("tools/call", {"name": "impact", "arguments": {"symbol": "One"}}, 42)
            self.assertEqual(json.loads(read(42)["result"]["content"][0]["text"])["total"], 2)
            send("tools/call", {"name": "context_pack", "arguments": {"task_id": "DEV-CONTEXT-06"}}, 43)
            ctx = json.loads(read(43)["result"]["content"][0]["text"])
            self.assertIn("proofBoundary", ctx)
            self.assertEqual(ctx["repoSha"], self.data["repoSha"])
            send("tools/call", {"name": "find_mechanism", "arguments": {"query": "queue"}}, 44)
            mech = json.loads(read(44)["result"]["content"][0]["text"])
            self.assertEqual(mech["status"], "not_indexed")
            self.assertEqual(Path(mech["workspace"]), self.repo.resolve())
            send("tools/call", {"name": "find_mechanism", "arguments": {"query": "unknown fixture mechanism"}}, 45)
            unknown = json.loads(read(45)["result"]["content"][0]["text"])
            self.assertEqual(unknown["status"], "unknown_category")
            self.assertEqual(unknown["repoSha"], self.data["repoSha"])
            self.file.write_bytes(b"stale source")
            send("tools/call", {"name": "find_mechanism", "arguments": {"query": "unknown fixture mechanism"}}, 46)
            self.assertIn("Stale", read(46)["result"]["content"][0]["text"])
            send("tools/call", {"name": "status", "arguments": {}}, 5)
            self.assertTrue(read(5)["result"]["isError"])
            send("tools/call", {"name": "made_up", "arguments": {}}, 6)
            self.assertEqual(read(6)["error"]["code"], -32602)
            p.stdin.close()
            self.assertEqual(p.wait(timeout=5), 0)
            self.assertEqual(p.stderr.read(), "")
        finally:
            if p.poll() is None: p.kill()
            p.wait(timeout=10)
            for stream in (p.stdin, p.stdout, p.stderr):
                stream.close()


if __name__ == "__main__":
    unittest.main()
