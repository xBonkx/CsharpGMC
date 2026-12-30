"""Tiny stdio MCP client for local acceptance; Python stdlib only."""
import json
import queue
import subprocess
import sys
import threading
import time


class Probe:
    def __init__(self, repo, index, script):
        self.command = [sys.executable, "-B", str(script), "--repo", str(repo), "--index", str(index)]
        self.serial = 0

    def __enter__(self):
        self.p = subprocess.Popen(self.command, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        self.inbox = queue.Queue()
        def read():
            try:
                for line in self.p.stdout:
                    self.inbox.put(line)
            finally:
                self.inbox.put(None)
        self.reader = threading.Thread(target=read, daemon=True)
        self.reader.start()
        self.init = self.request("initialize", {"protocolVersion": "2024-11-05", "capabilities": {},
                                 "clientInfo": {"name": "dev-index-acceptance", "version": "1"}})
        self.send({"method": "notifications/initialized"})
        return self

    def send(self, data):
        data = {"jsonrpc": "2.0", **data}
        self.p.stdin.write((json.dumps(data, ensure_ascii=False) + "\n").encode())
        self.p.stdin.flush()

    def request(self, method, params=None):
        self.serial += 1
        self.send({"id": self.serial, "method": method, "params": params or {}})
        started = time.perf_counter()
        while True:
            try:
                raw = self.inbox.get(timeout=max(0.01, 180 - (time.perf_counter() - started)))
            except queue.Empty:
                raise RuntimeError(f"MCP timeout: {method}") from None
            if raw is None:
                raise RuntimeError(f"MCP EOF: {method} (process {self.p.poll()})")
            data = json.loads(raw)
            if "id" not in data:
                continue
            assert data["id"] == self.serial and data["jsonrpc"] == "2.0", (self.serial, data)
            if "error" in data:
                raise ValueError(f"{method}: {data['error']}")
            return data["result"]

    def call(self, tool, expect_error=False, **args):
        result = self.request("tools/call", {"name": tool, "arguments": args})
        content = result["content"]
        assert content and content[0]["type"] == "text", result
        error = bool(result.get("isError", False))
        if error != expect_error:
            raise AssertionError(f"{tool} expected isError={expect_error}: {content[0]['text'][:600]}")
        self.last_text = content[0]["text"].encode("utf-8")
        assert len(self.last_text) <= 32768, f"{tool} exceeded the advertised 32 KiB context bound"
        try:
            return json.loads(self.last_text)
        except ValueError:
            if error:
                return {"error": content[0]["text"]}
            raise

    def __exit__(self, *_):
        self.p.stdin.close()
        try:
            self.p.wait(timeout=10)
        except subprocess.TimeoutExpired:
            self.p.kill()
            self.p.wait()
            raise RuntimeError("MCP server did not exit after stdin EOF")
        finally:
            self.reader.join(timeout=3)
            self.p.stdout.close()
        if self.p.returncode:
            raise RuntimeError(f"MCP server exit {self.p.returncode}")
