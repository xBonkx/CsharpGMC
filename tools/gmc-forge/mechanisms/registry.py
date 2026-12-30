"""Shared Roslyn-index mechanism discovery; no product execution and no new index.

From tools/gmc-forge on sys.path: from mechanisms.registry import find_mechanism.
The host supplies its normal IndexStore; fresh() is called once per lookup.
"""
from __future__ import annotations

import json

CORE = "src/GmcSmeta.Core/"
# Exact declaration filename and symbol name are hints, not dependency evidence.
SEEDS = {
    "preview": (("optimistic preview", "предпросмотр", "превью"), (
        ("Domain/EstimateEditPreview.cs", "TryCreate"),)),
    "queue": (("write queue", "очередь", "очередь записи"), (
        ("Db/ContractCellSaveQueue.cs", "EnqueueScoped"), ("Db/ContractCellSaveQueue.cs", "Enqueue"))),
    "owner": (("dependency", "owner check", "проверка владельца", "зависимости"), (
        ("Db/SqlScopedNoteOwner.cs", "CanApplyInverse"), ("Db/SqlWriteScopeLocks.cs", "Acquire"))),
    "writer": (("receipt", "sql writer", "sql", "квитанция", "запись sql"), (
        ("Db/SqlWriteExecutor.cs", "ExecutePrepared"), ("Db/SqlWriteReceiptStore.cs", "Lookup"))),
    "recovery": (("восстановление", "неизвестный коммит"), (
        ("Db/SqlScopedNoteOwner.cs", "ReconcileUnknownAsync"), ("Domain/CellEditRecoveryLedger.cs", "RecordFailure"))),
    "undo": (("redo", "undo/redo", "отмена", "повтор"), (
        ("Db/UndoManager.cs", "DoUndo"), ("Db/UndoManager.cs", "DoRedo"), ("Db/SqlScopedNoteOwner.cs", "ApplyInverseAsync"))),
    "sync": (("client sync", "синхронизация", "обновление клиентов"), (
        ("Db/SqlWriteNotificationFeed.cs", "Read"), ("Db/SqlScopedNoteOwner.cs", "RefreshCellsAsync"))),
}
CATEGORIES = {word: category for category, (aliases, _) in SEEDS.items() for word in (category, *aliases)}
LIMIT_BYTES = 30_000


def compact_ids(result):
    """Lossless, request-local dictionary of the stable IDs in displayed rows."""
    ids=[]
    by_id={}
    fields={"id","callerId","calleeId","symbolId","sourceId","targetId"}
    def row(source):
        output=dict(source)
        for field in source:
            if field not in fields:
                continue
            sid=source[field]
            if not isinstance(sid,str) or not sid:
                raise ValueError("Invalid displayed symbol ID; rebuild.")
            if sid not in by_id:
                by_id[sid]=len(ids)
                ids.append(sid)
            output[field]=by_id[sid]
        return output
    encoded=dict(result,candidates=[row(x) for x in result["candidates"]],
                 evidence={k:dict(bucket,rows=[row(x) for x in bucket["rows"]])
                           for k,bucket in result["evidence"].items()})
    return dict(encoded,idEncoding="symbolIds[integer]",symbolIds=ids)


def find_mechanism(store, query, limit=6, check=lambda: None, *, compact=False):
    """Return bounded direct Roslyn evidence for an explicitly curated category.

    Counts are indexed occurrences, *not* distinct consumers or runtime coverage.
    Limit applies separately to candidate definitions and each evidence group.
    """
    if type(compact) is not bool:
        raise ValueError("compact must be boolean.")
    if not isinstance(query, str) or not 1 <= len(query.strip()) <= 100:
        raise ValueError("Provide a mechanism category of 1–100 characters.")
    if type(limit) is not int or not 1 <= limit <= 12:
        raise ValueError("limit must be an integer from 1 to 12.")
    category = CATEGORIES.get(" ".join(query.casefold().split()))
    snapshot = store.fresh(check)
    if category is None:
        return {"status": "unknown_category", "categories": list(SEEDS),
                "repoSha": snapshot["repoSha"], "sourceFingerprint": snapshot["sourceFingerprint"]}
    store._lookups()  # Reuse IndexStore's symbol map and validated coordinate policy.
    candidates = []
    missing = []
    for path, name in SEEDS[category][1]:
        ids = sorted(store.by_name.get(name, ()))
        matches = [(sid, d) for sid in ids for d in store.by_id[sid] if d["file"] == CORE + path]
        if not matches:
            missing.append({"name": name, "file": CORE + path})
        for sid, decl in matches:
            if all(row["id"] != sid for row in candidates):
                candidates.append(store.decl(decl))
    total = len(candidates)
    candidates = candidates[:limit]
    targets = {row["id"] for row in candidates}
    evidence = {k: {"total": 0, "rows": []} for k in ("callers", "callees", "references", "relations")}
    def record(group, edge, fields):
        bucket = evidence[group]
        bucket["total"] += 1
        if len(bucket["rows"]) < limit:
            store._coordinate(edge)
            bucket["rows"].append({k: edge[k] for k in ("file", "line", "column", *fields) if k in edge})
    if targets:
        for i, edge in enumerate(snapshot["calls"]):
            if i % 4096 == 0:
                check()
            if edge["calleeId"] in targets:
                record("callers", edge, ("callerId", "calleeId", "kind"))
            if edge["callerId"] in targets:
                record("callees", edge, ("callerId", "calleeId", "kind"))
        for i, edge in enumerate(snapshot["references"]):
            if i % 4096 == 0:
                check()
            if edge["symbolId"] in targets:
                record("references", edge, ("symbolId", "callerId", "kind"))
        for i, edge in enumerate(snapshot.get("relations", ())):
            if i % 4096 == 0:
                check()
            if edge["sourceId"] in targets or edge["targetId"] in targets:
                if (edge["kind"] not in {"implements", "inherits", "overrides"}
                        or edge["sourceId"] == edge["targetId"]
                        or edge["sourceId"] not in store.by_id or edge["targetId"] not in store.by_id):
                    raise ValueError("Invalid relation in index; rebuild.")
                record("relations", edge, ("sourceId", "targetId", "kind"))
    result = {
        "status": "found" if total else "not_indexed",
        "category": category, "repoSha": snapshot["repoSha"], "sourceFingerprint": snapshot["sourceFingerprint"],
        "confidence": {"membership": "curated_candidate", "evidence": "direct_roslyn_only"},
        "completeness": str(snapshot.get("diagnostics", {}).get("completeness", "unspecified"))[:80],
        "relationsIndexed": "relations" in snapshot, "candidateTotal": total, "candidates": candidates,
        "candidatesOmitted": max(0, total - limit), "missingSeeds": missing, "evidence": evidence,
        "scope": "Edges for displayed candidates only; groups overlap. No runtime, uniqueness or equivalence claim.",
    }
    for bucket in evidence.values():
        bucket["omitted"] = bucket["total"] - len(bucket["rows"])
    # Bound the actual requested representation. Compact form never shortens a
    # stable ID; its dictionary is rebuilt from the displayed rows after trimming.
    rendered=compact_ids(result) if compact else result
    while len(json.dumps(rendered, ensure_ascii=False).encode("utf-8")) > LIMIT_BYTES:
        largest = max(evidence.values(), key=lambda b: len(b["rows"]))
        if not largest["rows"]:
            return {"status": "oversized_definitions", "category": category,
                    "repoSha": snapshot["repoSha"], "candidateTotal": total,
                    "hint": "Use a smaller limit; stable symbol IDs were not shortened."}
        largest["rows"].pop()
        largest["omitted"] += 1
        rendered=compact_ids(result) if compact else result
    return rendered
