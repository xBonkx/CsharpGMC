"""Pack one lab step: changed sources, unified patch and manifest (read-only on inputs; no Git).

Usage: python -I pack_step.py <out-dir> <step-name> <baseline-root> <overlay-root|none> <candidate-root>
                        <relative-file> [<relative-file> ...] [--dll label=relative-path] ...

The "before" state of every file is <overlay-root>/<file> when it exists there (an earlier lab
step), otherwise <baseline-root>/<file>. Writes into <out-dir>:
  files/<file>            candidate copy of every listed file
  <step-name>.patch       unified diff (a/ and b/ paths) from that before state to the candidate
  manifest.json           SHA256/bytes/lines before and after, additions/deletions (difflib), DLL hashes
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


def text(path):
    if not os.path.isfile(path):
        return []
    with open(path, "rb") as handle:
        data = handle.read()
    return data.decode("utf-8-sig").splitlines(keepends=True)


def normalized(lines):
    return [line.rstrip("\r\n") for line in lines]


args = sys.argv[1:]
out, step, baseline, overlay, candidate = args[0], args[1], args[2], args[3], args[4]
files, dlls, index = [], [], 5
while index < len(args):
    if args[index] == "--dll":
        label, path = args[index + 1].split("=", 1)
        dlls.append((label, path))
        index += 2
    else:
        files.append(args[index].replace("\\", "/"))
        index += 1

os.makedirs(out, exist_ok=True)
sources, patch = [], []
added = removed = 0
for name in files:
    before_path = os.path.join(overlay if overlay != "none" else baseline, name)
    if not os.path.isfile(before_path) and overlay != "none":
        before_path = os.path.join(baseline, name)
    after_path = os.path.join(candidate, name)
    before, after = text(before_path), text(after_path)
    exists = os.path.isfile(before_path)
    plus = minus = 0
    diff = list(difflib.unified_diff(normalized(before), normalized(after), lineterm="",
                                     fromfile="a/" + name if exists else "/dev/null", tofile="b/" + name, n=3))
    for line in diff:
        if line.startswith("+") and not line.startswith("+++"):
            plus += 1
        elif line.startswith("-") and not line.startswith("---"):
            minus += 1
    added, removed = added + plus, removed + minus
    patch.extend(diff)
    target = os.path.join(out, "files", name)
    os.makedirs(os.path.dirname(target), exist_ok=True)
    with open(after_path, "rb") as handle, open(target, "wb") as output:
        output.write(handle.read())
    sources.append({"path": name, "before": describe(before_path) if exists else None, "after": describe(after_path),
                    "additions": plus, "deletions": minus})

patch_path = os.path.join(out, step + ".patch")
with open(patch_path, "w", encoding="utf-8", newline="\n") as handle:
    handle.write("\n".join(patch) + ("\n" if patch else ""))

manifest = {
    "step": step, "baselineSourceCommit": "5a8be93e0a5ac8df807ec6b96cb0946cb9e21d56",
    "beforeState": "baseline" if overlay == "none" else "baseline + earlier step files under " + overlay.replace(os.sep, "/"),
    "sources": sources,
    "lineDiff": {"additions": added, "deletions": removed, "files": len(files), "method": "difflib unified, n=0; not Git"},
    "patch": {"path": os.path.basename(patch_path), **describe(patch_path)},
    "productDlls": [{"name": label, "path": path.replace(os.sep, "/"), **describe(path)} for label, path in dlls],
}
with open(os.path.join(out, "manifest.json"), "w", encoding="utf-8", newline="\n") as handle:
    json.dump(manifest, handle, ensure_ascii=False, indent=1)
print(json.dumps(manifest["lineDiff"]))
for item in sources:
    before = item["before"] or {"lines": 0, "bytes": 0}
    print("%-64s %5d -> %5d lines  %7d -> %7d bytes  +%d/-%d" % (
        item["path"], before["lines"], item["after"]["lines"], before["bytes"], item["after"]["bytes"],
        item["additions"], item["deletions"]))
print("patch", manifest["patch"]["sha256"], manifest["patch"]["bytes"], "bytes")
for item in manifest["productDlls"]:
    print("%-34s %8d bytes  %s" % (item["name"], item["bytes"], item["sha256"]))
