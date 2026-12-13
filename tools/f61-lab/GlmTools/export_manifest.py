"""Write a manifest of one lab step: changed sources and product DLLs (read-only on inputs).

Usage: python -I export_manifest.py <out.json> <baseline-root> <candidate-root> <file> [<file> ...]
      [--dll name=path] ...
Each entry has SHA256, bytes and physical lines before/after, plus unified additions/deletions
counted from difflib (not Git). Paths are relative to the lab root.
"""
import difflib
import hashlib
import json
import os
import sys


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def describe(path):
    if not os.path.isfile(path):
        return None
    with open(path, "rb") as handle:
        data = handle.read()
    return {"sha256": hashlib.sha256(data).hexdigest().upper(), "bytes": len(data),
            "lines": data.count(b"\n") + (0 if data.endswith(b"\n") or not data else 1)}


args = sys.argv[1:]
out, baseline, candidate = args[0], args[1], args[2]
files, dlls = [], []
index = 3
while index < len(args):
    if args[index] == "--dll":
        # label=dll-name=relative-path (rsplit: the label itself may not be confused with the path).
        label, rest = args[index + 1].split("=", 1)
        dll_name, path = rest.rsplit("=", 1)
        dlls.append(("%s %s" % (label, dll_name), path))
        index += 2
    else:
        files.append(args[index])
        index += 1

sources = []
added = removed = 0
for name in files:
    before_path, after_path = os.path.join(baseline, name), os.path.join(candidate, name)
    with open(before_path, encoding="utf-8-sig") as handle:
        before_lines = handle.read().splitlines()
    with open(after_path, encoding="utf-8-sig") as handle:
        after_lines = handle.read().splitlines()
    plus = minus = 0
    for line in difflib.unified_diff(before_lines, after_lines, lineterm="", n=0):
        if line.startswith("+") and not line.startswith("+++"):
            plus += 1
        elif line.startswith("-") and not line.startswith("---"):
            minus += 1
    if not os.path.isfile(before_path) or not os.path.isfile(after_path):
        raise SystemExit("Missing source: " + name)
    added, removed = added + plus, removed + minus
    sources.append({"path": name.replace(os.sep, "/"), "before": describe(before_path), "after": describe(after_path),
                    "additions": plus, "deletions": minus})

for _, path in dlls:
    if not os.path.isfile(path):
        raise SystemExit("Missing DLL: " + path)

manifest = {
    "baselineSourceCommit": "5a8be93e0a5ac8df807ec6b96cb0946cb9e21d56",
    "sources": sources,
    "lineDiff": {"additions": added, "deletions": removed, "files": len(files), "method": "difflib unified, n=0; not Git"},
    "productDlls": [{"name": name, "path": path.replace(os.sep, "/"), **describe(path)} for name, path in dlls],
}
with open(out, "w", encoding="utf-8", newline="\n") as handle:
    json.dump(manifest, handle, ensure_ascii=False, indent=1)
print(json.dumps(manifest["lineDiff"]))
for item in sources:
    print("%-62s %5d -> %5d lines  %7d -> %7d bytes  +%d/-%d" % (
        item["path"], item["before"]["lines"], item["after"]["lines"], item["before"]["bytes"], item["after"]["bytes"],
        item["additions"], item["deletions"]))
for item in manifest["productDlls"]:
    print("%-38s %8d bytes  %s  %s" % (item["name"], item["bytes"], item["sha256"], item["path"]))
