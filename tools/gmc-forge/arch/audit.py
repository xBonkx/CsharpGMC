"""Read-only, bounded architecture evidence. This does not run or pass any tests."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import re
import sys

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parents[1] / "dev-index" / "mcp"))
try:
    from affected.affected import FULL_SHA, clean_checkout, change_list, category, local_git_only
    from index_store import IndexStore, IndexErrorDetail, compact, git
    from mechanisms.registry import SEEDS
finally:
    del sys.path[:2]

LIMIT_BYTES = 32768
MAX_CHANGED = 500
CORE = "src/GmcSmeta.Core/"
CORE_ASSEMBLY = "GmcSmeta.Core"
NS = "GmcSmeta.Core."
# Reuse the reviewed mechanism registry; additional anchors have explicit paths
# and declaring types. SqlServerPositions.cs declares a partial SqlServerDatabase.
EXTRA = (
    ("queue_owner", "Db/ContractCellSaveQueue.cs", "ContractCellSaveQueue", ".ctor"),
    ("queue_owner", "Db/ContractCellSaveQueue.cs", "ContractSqlWriteLock", "For"),
    ("queue_owner", "Db/OrderedWriteGate.cs", "OrderedWriteGate", "Reserve"),
    ("queue_owner", "Db/SqlWriteQueueMode.cs", "SqlWriteQueueMode", "DispatchAsync"),
    ("adapter", "Db/SqlWriteExecutor.cs", "ISqlWriteAdapter", "Apply"),
    ("receipt_undo", "Db/SqlWriteUndoStep.cs", "SqlWriteUndoStep", "FromConfirmed"),
    ("receipt_undo", "Db/SqlWriteUndoStep.cs", "SqlWriteUndoStep", "CreateInverse"),
    ("meta_guard", "Db/SqlStrictMetaRevGuard.cs", "SqlStrictMetaRevGuard", "RequireAllowed"),
    ("legacy", "Db/SqlServerPositions.cs", "SqlServerDatabase", "LockRevision"),
    ("legacy", "Db/SqlServerPositions.cs", "SqlServerDatabase", "BumpPositionRevision"),
    ("legacy", "Db/SqlServerCostOperations.cs", "SqlServerCostOperations", "LockRevision"),
    ("legacy", "Db/SqlWriteClientAdmission.cs", "SqlWriteClientAdmission", "LockLegacyRevision"),
    ("legacy", "Db/SqlWriteClientAdmission.cs", "SqlWriteClientAdmission", "ReadLegacyRevision"),
)
LEGACY_SIGNATURES = {
    ("SqlServerDatabase", "LockRevision"): "Microsoft.Data.SqlClient.SqlConnection,Microsoft.Data.SqlClient.SqlTransaction",
    ("SqlServerDatabase", "BumpPositionRevision"): "Microsoft.Data.SqlClient.SqlConnection,Microsoft.Data.SqlClient.SqlTransaction",
    ("SqlServerCostOperations", "LockRevision"): "Microsoft.Data.SqlClient.SqlConnection,Microsoft.Data.SqlClient.SqlTransaction,System.String",
    ("SqlWriteClientAdmission", "LockLegacyRevision"): "Microsoft.Data.SqlClient.SqlConnection,Microsoft.Data.SqlClient.SqlTransaction",
    ("SqlWriteClientAdmission", "ReadLegacyRevision"): "Microsoft.Data.SqlClient.SqlConnection,System.Threading.CancellationToken,Microsoft.Data.SqlClient.SqlTransaction",
}
TEST_ROOT = "tests/GmcSmeta.Core.Tests/"
# Reviewed existing tests, not an automatically generated or executed suite.
TESTS = {
    "queue": {
        "SqlWriteScopedQueueTests": ("ScopedModeUsesExistingFifoAndPreservesExactReceipts",
                                     "ProtectedPositionSubmissionRetainsInputUntilOwnerResolution"),
        "SqlWriteScopePlanTests": ("SharedParentDoesNotSerializeDifferentRowsOrFields",
                                   "SameFieldAndRealStructuralOverlapConflict"),
        "EstimateMutationGateCompletionSourceTests": ("SummaryParallelScalarsShareFifoOnlyForIndependentPublishedRootRows",
                                                       "FailedCellInputSurvivesReadbackAndCacheReplacementWithoutReplay"),
    },
    "admission": {
        "SqlWriteClientAdmissionTests": ("LegacyWriterLocksTheProtocolBeforeReadingGlobalRevision",
                                         "PublicRevisionReadersCannotBypassLegacyAdmission",
                                         "IndependentTechnicalWritersAndRuntimeSchemaInstallersUseCommonAdmission"),
        "SqlStrictMetaRevGuardTests": ("RejectsRevisionAndUnprovedMetaAccessBeforeExecution",
                                        "RequiredGeneratedReceiptReadIsStaticAndOptionalDynamicReadRemainsBlocked"),
    },
    "receipt_recovery": {
        "SqlWriteExecutorPolicyTests": ("ExecuteAndReconcileRequireEpochBeforeAnyConnection",
                                        "FailureClassificationRetiresOnlyUncertainTransactions",
                                        "OwnerSettlesOnlyExactCoherentAcknowledgementOrJournalFence"),
        "SqlWriteReceiptTests": ("ActualReceiptRejectsMissingForeignDuplicateOrInventedChanges",
                                 "MutationCannotChangeExistingReceiptAndOperationLockComesFirst"),
        "ConfirmedReadbackFailureSourceTests": ("OnlyTheExactRetainedOwnerCanRecollectKnownReceiptsWithoutRearmingFailure",),
    },
    "undo": {
        "SqlWriteUndoStepTests": ("ForeignSessionForeignReceiptNoopAndReusedIdentityAreRejected",
                                  "NonAppliedOutcomeCannotBecomeHistory"),
        "SqlWriteCompactReceiptTests": ("ConfirmedReceiptGuardRejectsForeignOperationSessionAndUnconfirmedOutcome",
                                        "CompactUndoPreservesWholeGroupIncludingNoopAndAllNonwrittenDependencies"),
        "SqlActQuantityUndoRedoSourceTests": ("QuantityFormulaUndoRedoRebuildsExactInverseAndOwnHistory",),
    },
    "signed": {
        "ContractSignatureAdmissionSourceTests": ("ConfirmedSignatureRechecksItsReviewedOwnerAtFifoAdmission",
                                                  "TheVisibleLockNoticeUsesAdmissionAndReceiptWithoutPublishingRights"),
        "SqlActAdjustedSignatureAdmissionTests": ("LinkedSignatureHasAnIndependentAdmissionAndProvesExactLegalAggregateAfterJournal",
                                                 "ExplicitGroupSignAndReopenPreserveTheLedgerAndRejectPeerChanges",
                                                 "SignatureBindsExactFinancialSettingsFromReviewedSnapshotBeforeDml"),
        "SharedStructureGuardTests": ("ActualSharedPredicateRetainsForeignLinkAndActBoundaries",),
    },
}


def anchor_specs():
    rows = []
    for group in ("queue", "owner", "writer", "recovery", "undo"):
        for rel, method in SEEDS[group][1]:
            rows.append((group, rel, Path(rel).stem, method))
    rows.extend(EXTRA)
    for group, rel, owner, method in rows:
        container = NS + rel.split("/")[0] + "." + owner
        marker = "#ctor" if method == ".ctor" else method
        prefix = CORE_ASSEMBLY + ":M:" + container + "." + marker
        signature = LEGACY_SIGNATURES.get((owner, method))
        yield {"group": group, "file": CORE + rel, "name": method, "container": container,
               "prefix": prefix, "exactId": prefix + "(" + signature + ")" if signature else None}


def resolve_anchors(store):
    store._lookups()  # same stable symbol map used by mechanism discovery
    ids, found, missing = {}, [], []
    for spec in anchor_specs():
        exact = spec["exactId"]
        unique = {}
        for sid in store.by_name.get(spec["name"], ()):
            if (exact is not None and sid != exact) or (exact is None and not (
                    sid == spec["prefix"] or sid.startswith(spec["prefix"] + "("))):
                continue
            for decl in store.by_id[sid]:
                if (decl["file"], decl.get("container"), decl.get("assembly"), decl.get("kind")) != (
                        spec["file"], spec["container"], CORE_ASSEMBLY, "Method"):
                    continue
                store._coordinate(decl)
                slot = unique.get(sid)
                if slot is None or (decl["line"], decl["column"]) < (slot["line"], slot["column"]):
                    unique[sid] = decl
        if not unique:
            missing.append({"group": spec["group"], "file": spec["file"], "name": spec["name"]})
        for sid, decl in sorted(unique.items()):
            # More than one legitimate overload is not a duplicate mechanism.
            ids[sid] = spec["group"]
            found.append({"group": spec["group"], "id": sid, "file": decl["file"],
                          "line": decl["line"], "column": decl["column"]})
    return ids, found, missing


def test_candidates(root, head):
    result = []
    for group, classes in TESTS.items():
        for cls, methods in classes.items():
            path = TEST_ROOT + cls + ".cs"
            try:
                # Read only exact tracked source at verified HEAD, no C# test
                # execution, no assumptions about an existing compiled DLL.
                source = git(root, "show", head + ":" + path)
            except IndexErrorDetail:
                source = ""
            # Exact reviewed public test declaration and Fact/Theory attribute
            # block; missing/unusual syntax is UNKNOWN rather than a test pass.
            class_found = bool(re.search(r"\bclass\s+" + re.escape(cls) + r"\b", source))
            for method in methods:
                # InlineData often has a trailing explanation; permit that exact
                # comment shape, not arbitrary intervening code or commented tests.
                trailing=r"[ \t]*(?://[^\r\n]*)?\s*"
                pattern = re.compile(r"(?m)^[ \t]*\[(?:Fact|Theory)(?:Attribute)?(?:\([^]\r\n]*\))?\]"
                                     + trailing + r"(?:\[[^\r\n]*\]" + trailing + r")*(public\s+(?:async\s+)?"
                                     r"(?:void|Task(?:<[^>\r\n]+>)?)\s+" + re.escape(method) + r"\s*\()")
                hit = pattern.search(source) if class_found else None
                row = {"group": group, "file": path, "test": cls + "." + method,
                       "status": "candidate_not_run" if hit else "missing_or_unproved"}
                if hit:
                    row["line"] = source.count("\n", 0, hit.start(1)) + 1
                result.append(row)
    return result


def direct_contacts(store, data, anchors, changed, limit):
    kept, review, total, review_total, unresolved = [], [], 0, 0, 0
    for table, source, target in (("calls", "callerId", "calleeId"),
                                  ("relations", "sourceId", "targetId")):
        for edge in data.get(table, ()):
            if edge.get("file") not in changed or not (edge.get(source) in anchors or edge.get(target) in anchors):
                continue
            store._coordinate(edge)
            a, b = edge[source], edge[target]
            if a not in store.by_id or b not in store.by_id:
                unresolved += 1
                continue
            row = {"sourceId": a, "targetId": b, "file": edge["file"], "line": edge["line"],
                   "column": edge["column"], "kind": edge["kind"], "edgeType": table}
            group = anchors.get(b, anchors.get(a))
            row["anchorGroup"] = group
            total += 1
            if len(kept) < limit:
                kept.append(row)
            # Merely touching an existing admitted legacy path is not a
            # violation; no old graph or branch-flow proof is available.
            if anchors.get(b) == "legacy":
                review_total += 1
                if len(review) < limit:
                    review.append({**row, "reason": "touched_file_legacy_contact_not_violation"})
            elif group in {"queue_owner", "adapter"}:
                review_total += 1
                if len(review) < limit:
                    review.append({**row, "reason": "review_owner_or_adapter_reuse_not_duplicate"})
    return kept, total, review, review_total, unresolved


def cap(result, limit):
    for key in ("anchors", "missingAnchors", "contacts", "review", "testCandidates", "changedFiles"):
        if len(result[key]) > limit:
            result[key] = result[key][:limit]
            result["truncated"] = True
    # Keep counters even when individual evidence is clipped.
    while len(compact(result).encode("utf-8")) > LIMIT_BYTES - 1024:
        options = [k for k in ("contacts", "anchors", "review", "testCandidates", "changedFiles", "missingAnchors")
                   if result[k]]
        if not options:
            raise ValueError("Architecture audit metadata exceeds budget.")
        key = max(options, key=lambda k: len(compact(result[k]).encode("utf-8")))
        result[key].pop()
        result["truncated"] = True
    return result


def audit_arch(repo, index, base, limit=30, *, verify_cache=False):
    if type(verify_cache) is not bool:
        raise ValueError("verify_cache must be bool")
    if not Path(repo).is_absolute():
        raise ValueError("Use an absolute checkout root.")
    with local_git_only():
        store=IndexStore(repo,index,verify_cache=verify_cache)
        store.verify_workspace(str(Path(repo)))
        return _audit_arch_store(store,base,limit)


def audit_arch_with_store(store,base,limit=30,*,check=lambda: None):
    """Reuse the configured MCP graph and the existing architecture audit boundaries."""
    if store._batch_snapshot is not None:
        raise ValueError("architecture audit requires its own clean checkout snapshot")
    with local_git_only():
        return _audit_arch_store(store,base,limit,check=check)


def _audit_arch_store(store,base,limit=30,*,check=lambda: None):
    if (type(limit) is not int or not 1 <= limit <= 50
            or not isinstance(base,str) or not FULL_SHA.fullmatch(base)):
        raise ValueError("Use a full local ancestor SHA and an integer limit 1..50.")
    check()
    root = store.repo
    head = git(root, "rev-parse", "--verify", "HEAD").strip()
    clean_checkout(root)
    changes = change_list(root, base, head)
    with store.batch_snapshot(check):
        data = store.fresh(check)
        if store.provenance_result().get("verifiedRepoSha", data["repoSha"]) != head:
            raise IndexErrorDetail("Verified index and compared commit differ.")
        unknown = set()
        for row in changes:
            row["category"] = category(row["file"])
            if row["status"] in {"D", "T", "U", "X", "B"}:
                unknown.add("deletion_rename_type_or_other_unknown")
            if row["category"] in {"sql", "xaml", "configuration", "nonindexed_csharp", "unknown"}:
                unknown.add("unmodeled_" + row["category"])
        product = any(c["category"] not in {"documentation", "tooling", "test"} for c in changes)
        if product and data.get("diagnostics", {}).get("completeness") != "complete":
            unknown.add("partial_semantic_graph")
        if product:
            unknown.add("old_bindings_control_flow_and_external_sql_not_proven")
        if len(changes) > MAX_CHANGED:
            unknown.add("changed_file_budget")
        changed = {row["file"] for row in changes[:MAX_CHANGED] if row["category"] == "indexed_csharp"
                   and row["file"] in store.verified_files}
        anchors, declarations, missing = resolve_anchors(store)
        if missing:
            unknown.add("reviewed_anchor_missing_or_unresolved")
        if "relations" not in data:
            unknown.add("relation_edges_not_indexed")
        contacts, contact_count, review, review_count, unresolved = direct_contacts(store, data, anchors, changed, limit)
        check()
        if unresolved:
            unknown.add("unresolved_contact")
        # Changes to canonical mechanisms themselves warrant review without
        # implying that intentional reuse or legacy compatibility is wrong.
        touched_count = 0
        for anchor in declarations:
            if anchor["file"] in changed:
                touched_count += 1
                if len(review) < limit:
                    review.append({**anchor, "reason": "review_touched_canonical_or_legacy_anchor"})
        review_count += touched_count
        tests = test_candidates(root, head)
        check()
        missing_tests = sum(t["status"] != "candidate_not_run" for t in tests)
        if missing_tests:
            unknown.add("reviewed_test_candidate_missing_or_unproved")
        clean_checkout(root)
        if git(root, "rev-parse", "--verify", "HEAD").strip() != head:
            raise IndexErrorDetail("HEAD changed during architecture audit.")
        counts = {"changedFiles": len(changes), "indexedChangedFiles": len(changed),
                  "reviewedAnchors": len(declarations), "missingAnchors": len(missing),
                  "directContacts": contact_count, "review": review_count,
                  "testCandidates": len(tests), "missingTestCandidates": missing_tests}
        result = {
            "status": "REVIEW" if review_count else "UNKNOWN" if unknown else "STATIC_EVIDENCE",
            "workspace": str(root), "base": base, "repoSha": data["repoSha"], "verifiedRepoSha": head,
            **store.provenance_result(),
            "scope": "clean committed delta; exact resolved in-project declaration IDs and direct contacts in touched files",
            "architectureAcceptance": "not established",
            "testsRun": False,
            "legacyPolicy": "existing admitted legacy paths are retained; contact is review, not proof of a new edge or duplicate implementation",
            "boundary": "Partial graph: no validated SQL/control flow, external calls, XAML bindings, old bindings, runtime or collaboration acceptance. Candidate tests are not run or passed.",
            "counts": counts, "unknown": sorted(unknown), "anchors": declarations, "missingAnchors": missing,
            "contacts": contacts, "review": review, "testCandidates": tests, "changedFiles": changes,
            "truncated": contact_count > len(contacts) or review_count > len(review),
        }
    return cap(result, limit)


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    cli.add_argument("--repo", required=True)
    cli.add_argument("--index", required=True)
    cli.add_argument("--base", required=True)
    cli.add_argument("--verify-cache", action="store_true")
    cli.add_argument("--limit", type=int, default=30)
    opt = cli.parse_args(argv)
    try:
        result = audit_arch(opt.repo, opt.index, opt.base, opt.limit, verify_cache=opt.verify_cache)
        sys.stdout.buffer.write((compact(result) + "\n").encode("utf-8"))
    except (ValueError, OSError, KeyError, TypeError) as exc:
        sys.stdout.buffer.write((compact({"status": "UNKNOWN", "error": str(exc)[:500],
                                         "testsRun": False}) + "\n").encode("utf-8"))
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
