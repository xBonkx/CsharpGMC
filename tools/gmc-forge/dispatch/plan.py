"""Read-only coordinator batch suggestions. Does not launch agents or claim files."""
from __future__ import annotations

import argparse
from datetime import datetime, timezone, timedelta
import json
from pathlib import Path, PurePosixPath
import re
import sys

HERE=Path(__file__).resolve().parent
MCP=HERE.parents[1]/"dev-index"/"mcp"
# Only installed local Forge code, not the checkout being inspected.
sys.path.insert(0,str(MCP))
sys.dont_write_bytecode=True
from index_store import IndexStore, git
from route_bridge import invoke_todo_card

SHA=re.compile(r"(?:[a-f0-9]{40}|[a-f0-9]{64})\Z")
TASK=re.compile(r"(?:[A-Za-z]+(?:-[A-Za-z]+)*-?[0-9]+|[0-9]+)(?:\.[0-9]+)*\Z")
OPAQUE=re.compile(r"[A-Za-z0-9][A-Za-z0-9_.:-]{0,95}\Z")
SYMBOL=re.compile(r"[A-Za-z0-9_.-]+:[MTPEF]:[^\x00-\x20\\/]{1,800}\Z")
DOMAINS={"functional","legacy","optimization","forge","acceptance"}
# Same reserved numbered acceptance range as the pinned task-card parser.
NUMBERED_ACCEPTANCE=re.compile(r"(?:[5-9]\d{2}|A[1-9]\d{3,})\Z",re.I)
ACCEPTANCE_DETAILS={f"docs/S1_ACCEPT_{part}.md" for part in ("500","662","A1000")}
ACCEPTANCE_DOCS=ACCEPTANCE_DETAILS|{"docs/S1_ACCEPTANCE.md"}
EVIDENCE_ONLY="acceptance-evidence-only"
CLOSE_PUBLICATION="acceptance-close-publication"
CLOSE_BATCH_PREFIX="acceptance-close-batch-"
EVIDENCE_BATCH_PREFIX="acceptance-evidence-batch-"
MAX_CLOSE_BATCH=12
PRIORITIES={"P0","P1","P2","P3"}
MAX_INPUT=65536
MAX_OUTPUT=32768
MAX_CANDIDATES=12
MAX_CLAIMS=24
MAX_BATCH=6
MAX_WRITE_PATHS=12
MAX_LARGE_WRITE_PATHS=32
MAX_WRITE_SYMBOLS=6
MAX_LARGE_WRITE_SYMBOLS=32
LARGE_SCOPE_FIELD="largeWriteScopeConfirmed"
# Ordinary read and *per-symbol* complete direct-impact bounds stay 50.
# Only an explicitly reviewed wide write task may reserve a wider distinct
# union (e.g. actual PERF-068.01 required 75 reads). No individual impact query
# is widened or truncated to obtain the aggregate scope.
MAX_READ_PATHS=50
MAX_LARGE_READ_PATHS=96
LARGE_READ_SCOPE_FIELD="largeReadScopeConfirmed"
MAX_DIRECT_IMPACT_FILES=50
ALLOWED_TOP={"src","tests","tools","docs",".github"}
ALLOWED_ROOT={"AGENTS.md","CURRENT_TASK.md","GmcSmeta.slnx","Directory.Build.props","Directory.Build.targets",
              "Directory.Packages.props","README.md","global.json","NuGet.Config"}
DISALLOWED_SUFFIX={".db",".mdf",".ldf",".bak",".zip",".pfx",".pem",".key",".dll",".exe"}
RESERVED=re.compile(r"^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)",re.I)


class Refusal(ValueError):
    """Fixed refusal code only; avoid printing arbitrary user input."""


def fail(code):
    raise Refusal(code)


def exact_id(value):
    if not isinstance(value,str) or len(value)>80 or not TASK.fullmatch(value):
        fail("UNSAFE_OR_AMBIGUOUS_TASK_ID")
    return value.upper()


def timestamp(value):
    if not isinstance(value,str) or len(value)>40:
        fail("INVALID_SCOPE_TIME")
    try:
        dt=datetime.fromisoformat(value.replace("Z","+00:00"))
    except ValueError:
        fail("INVALID_SCOPE_TIME")
    if dt.tzinfo is None or dt.utcoffset()!=timedelta():
        fail("SCOPE_TIME_MUST_BE_UTC")
    return dt


def exact_path(root,value):
    if (not isinstance(value,str) or len(value)>220 or "\\" in value or ":" in value or
        any(ord(c)<32 for c in value) or any(c in value for c in "*?[]<>|\"") or value.startswith("/")):
        fail("UNSAFE_SCOPE_PATH")
    parts=value.split("/")
    if any(not p or p in (".","..") or p.endswith((" ",".")) or RESERVED.match(p) or
           p.casefold() in {"bin","obj",".git","node_modules",".venv"} for p in parts):
        fail("UNSAFE_SCOPE_PATH")
    if len(parts)==1 and value.casefold() not in {p.casefold() for p in ALLOWED_ROOT}:
        fail("UNKNOWN_ROOT_SCOPE")
    if len(parts)>1 and parts[0].casefold() not in ALLOWED_TOP:
        fail("UNKNOWN_ROOT_SCOPE")
    if PurePosixPath(value).suffix.casefold() in DISALLOWED_SUFFIX or PurePosixPath(value).name.casefold() in {".env","secrets.json","credentials.json","passwords.json"}:
        fail("NON_SOURCE_OR_SENSITIVE_SCOPE")
    if value.casefold()==".github/workflows/csharp-release.yml":
        fail("RELEASE_SCOPE_REQUIRES_SEPARATE_OWNER_TASK")
    # Reject symlinks/junctions and directory scopes; a specifically named prospective
    # source file may be absent. Paths never leave the supplied checkout.
    p=root
    for part in parts:
        p=p/part
        if p.is_symlink() or getattr(p,"is_junction",lambda:False)():
            fail("LINKED_SCOPE_PATH")
    try:
        if not p.resolve(strict=False).is_relative_to(root) or p.is_dir():
            fail("NOT_EXACT_REPOSITORY_FILE")
        if not p.suffix:
            fail("NOT_EXACT_REPOSITORY_FILE")
    except OSError:
        fail("SCOPE_PATH_UNAVAILABLE")
    return value


def bounded_list(value,max_len,validator,allow_empty=True):
    if not isinstance(value,list) or len(value)>max_len or (not allow_empty and not value):
        fail("MISSING_OR_UNBOUNDED_SCOPE")
    out=[validator(v) for v in value]
    if len({v.casefold() for v in out})!=len(out):
        fail("DUPLICATE_SCOPE_ENTRY")
    return out


def mechanism(value):
    if not isinstance(value,str) or not OPAQUE.fullmatch(value):
        fail("UNSAFE_MECHANISM_KEY")
    return value.casefold()


def symbol_id(value):
    if not isinstance(value,str) or not SYMBOL.fullmatch(value):
        fail("EXACT_ROSLYN_SYMBOL_ID_REQUIRED")
    return value


def scope(root,row,claim=False,*,draft_shape=False):
    if not isinstance(row,dict):
        fail("INVALID_SCOPE_ROW")
    id=exact_id(row.get("id"))
    if row.get("scopeConfirmed") is not True:
        fail("UNCONFIRMED_SCOPE")
    domain=row.get("domain")
    if domain not in DOMAINS:
        fail("UNKNOWN_SCOPE_DOMAIN")
    owner=row.get("owner")
    if not isinstance(owner,str) or not OPAQUE.fullmatch(owner):
        fail("UNKNOWN_SCOPE_OWNER")
    write_paths=row.get("writePaths")
    if not isinstance(write_paths,list): fail("MISSING_OR_UNBOUNDED_SCOPE")
    managed_read_only=not write_paths
    if draft_shape and claim: fail("DRAFT_SCOPE_NEVER_CLAIM")
    wide=len(write_paths)>MAX_WRITE_PATHS
    if wide and row.get(LARGE_SCOPE_FIELD) is not True: fail("LARGE_WRITE_SCOPE_CONFIRMATION_REQUIRED")
    if not wide and LARGE_SCOPE_FIELD in row: fail("LARGE_WRITE_SCOPE_FLAG_ONLY_FOR_WIDE")
    read_paths=row.get("readPaths")
    if not isinstance(read_paths,list): fail("MISSING_OR_UNBOUNDED_SCOPE")
    wide_read=len(read_paths)>MAX_READ_PATHS
    if not wide_read and LARGE_READ_SCOPE_FIELD in row: fail("LARGE_READ_SCOPE_FLAG_ONLY_FOR_WIDE")
    if wide_read:
        if not wide:
            fail("LARGE_READ_SCOPE_REQUIRES_LARGE_WRITE_SCOPE" if LARGE_READ_SCOPE_FIELD in row else "MISSING_OR_UNBOUNDED_SCOPE")
        if row.get(LARGE_READ_SCOPE_FIELD) is not True: fail("LARGE_READ_SCOPE_CONFIRMATION_REQUIRED")
        if len(read_paths)>MAX_LARGE_READ_PATHS: fail("LARGE_READ_SCOPE_BOUND")
    result={"id":id,"domain":domain,"owner":owner,
            "writePaths":bounded_list(write_paths,MAX_LARGE_WRITE_PATHS if wide else MAX_WRITE_PATHS,lambda v:exact_path(root,v),managed_read_only),
            "readPaths":bounded_list(read_paths,MAX_LARGE_READ_PATHS if wide_read else MAX_READ_PATHS,lambda v:exact_path(root,v)),
            "writeMechanisms":bounded_list(row.get("writeMechanisms"),12,mechanism),
            "readMechanisms":bounded_list(row.get("readMechanisms"),12,mechanism),
            "writeSymbols":bounded_list(row.get("writeSymbols"),MAX_LARGE_WRITE_SYMBOLS if wide else MAX_WRITE_SYMBOLS,symbol_id),
            "readSymbols":bounded_list(row.get("readSymbols"),6,symbol_id)}
    evidence_only=EVIDENCE_ONLY in result["readMechanisms"]
    finalization=CLOSE_PUBLICATION in result["writeMechanisms"]
    batch_keys=[key for key in result["readMechanisms"] if key.startswith(CLOSE_BATCH_PREFIX)]
    cohort_keys=[key for key in result["readMechanisms"] if key.startswith(EVIDENCE_BATCH_PREFIX)]
    if evidence_only or finalization or batch_keys or cohort_keys or EVIDENCE_ONLY in result["writeMechanisms"] or CLOSE_PUBLICATION in result["readMechanisms"] or any(key.startswith(EVIDENCE_BATCH_PREFIX) for key in result["writeMechanisms"]):
        # Opt-in numbered evidence lease: no tracked source writes. The canonical
        # card is independently verified at the immutable Git pin, not a long
        # shared TODO-file read lock. Genuine native W/R keys remain conflicts.
        if (not evidence_only or domain!="acceptance" or not NUMBERED_ACCEPTANCE.fullmatch(id)
                or result["writeSymbols"] or not result["readPaths"]
                or (not result["readSymbols"] and not draft_shape)
                or set(p.casefold() for p in result["readPaths"]) & {p.casefold() for p in ACCEPTANCE_DOCS}
                or EVIDENCE_ONLY in result["writeMechanisms"] or CLOSE_PUBLICATION in result["readMechanisms"]
                or any(k.startswith((CLOSE_BATCH_PREFIX,EVIDENCE_BATCH_PREFIX)) for k in result["writeMechanisms"])):
            fail("ACCEPTANCE_EVIDENCE_SCOPE_REQUIRED")
        # Only the atomic authenticated batch acquisition mints this marker.
        # Candidates, drafts, or an ordinary independent acquire cannot forge it.
        if cohort_keys and (not claim or len(cohort_keys)!=1 or not re.fullmatch(EVIDENCE_BATCH_PREFIX+r"[a-f0-9]{32}",cohort_keys[0])):
            fail("ACCEPTANCE_EVIDENCE_BATCH_RESERVATION_REQUIRED")
        if finalization:
            # Only the authenticated atomic promotion may create this stored
            # short document lease. Direct candidates cannot acquire it.
            if (not claim or len(batch_keys)!=1 or not re.fullmatch(CLOSE_BATCH_PREFIX+r"[a-f0-9]{64}",batch_keys[0])
                    or not {"docs/S1_ACCEPTANCE.md"} < set(result["writePaths"]) <= ACCEPTANCE_DOCS):
                fail("ACCEPTANCE_CLOSE_RESERVATION_REQUIRED")
        elif result["writePaths"] or batch_keys:
            fail("ACCEPTANCE_EVIDENCE_SCOPE_REQUIRED")
        if not ((set(result["readMechanisms"])-{EVIDENCE_ONLY,*batch_keys,*cohort_keys}) | (set(result["writeMechanisms"])-{CLOSE_PUBLICATION})):
            fail("ACCEPTANCE_EVIDENCE_ROUTE_REQUIRED")
        if any(not (root/path).is_file() for path in result["readPaths"]):
            fail("DECLARED_READ_FILE_NOT_FOUND")
    elif managed_read_only:
        # A W0 reservation is strictly a numbered managed read-only acceptance
        # scope, not execution authority. Ordinary work still needs a W file.
        # The draft can resolve selectors after shape validation; every live
        # candidate and persisted claim requires positive resolved R symbols.
        mechanisms=set(result["readMechanisms"])
        document_keys=[m for m in mechanisms if re.fullmatch(r"qa-testhome-193-doc[1-9][0-9]{0,18}",m)]
        if (domain!="acceptance" or not NUMBERED_ACCEPTANCE.fullmatch(id)
                or result["writeMechanisms"] or result["writeSymbols"]
                or not result["readPaths"] or (not result["readSymbols"] and not draft_shape)
                or len(document_keys)!=1 or int(document_keys[0].removeprefix("qa-testhome-193-doc"))>2**63-1
                or mechanisms!={"managed-test-home-native-runtime",document_keys[0]}):
            fail("MANAGED_READ_ONLY_ACCEPTANCE_SCOPE_REQUIRED")
        if any(not (root/path).is_file() for path in result["readPaths"]):
            fail("DECLARED_READ_FILE_NOT_FOUND")
    if wide: result[LARGE_SCOPE_FIELD]=True
    if wide_read: result[LARGE_READ_SCOPE_FIELD]=True
    if claim:
        # A claim may cover a non-indexed file; explicit paths and shared keys
        # are still protected. Never auto-release a claim on elapsed time.
        return result
    priority=row.get("priority")
    if priority not in PRIORITIES or row.get("authorization") not in {"confirmed","required"} or (
        type(row.get("continuationConfirmed")) is not bool):
        fail("MISSING_COORDINATOR_APPROVAL_OR_PRIORITY")
    result.update(priority=priority,authorization=row["authorization"],
                  continuationConfirmed=row["continuationConfirmed"],
                  dependencies=bounded_list(row.get("dependencies"),12,exact_id))
    return result


def snapshot_schema(root,raw,head,now):
    if not isinstance(raw,dict) or type(raw.get("schemaVersion")) is not int or raw["schemaVersion"]!=1:
        fail("INVALID_SCOPE_SNAPSHOT_SCHEMA")
    if set(raw)&{"optimization_coordination_confirmed","optimizationCoordinationConfirmed","_centralOptimizationPolicy","centralOptimizationPolicy","optimizationCoordination"}:
        fail("CENTRAL_OPTIMIZATION_POLICY_REQUIRES_AUTHENTICATED_MCP")
    if raw.get("repoSha")!=head or not SHA.fullmatch(str(head)):
        fail("STALE_SCOPE_SNAPSHOT_SHA")
    if (raw.get("claimsComplete") is not True or not isinstance(raw.get("source"),str) or
        not OPAQUE.fullmatch(raw["source"])):
        fail("OWNERSHIP_SNAPSHOT_UNCONFIRMED")
    created,expires=timestamp(raw.get("createdAt")),timestamp(raw.get("expiresAt"))
    if (created>now or expires<=now or expires<=created or expires-created>timedelta(minutes=30)):
        fail("SCOPE_SNAPSHOT_EXPIRED_OR_INVALID")
    claims,candidates=raw.get("claims"),raw.get("candidates")
    if (not isinstance(claims,list) or len(claims)>MAX_CLAIMS or not isinstance(candidates,list) or
        not 1<=len(candidates)<=MAX_CANDIDATES):
        fail("MISSING_OR_UNBOUNDED_CANDIDATES_OR_CLAIMS")
    claims=[scope(root,r,True) for r in claims]
    candidates=[scope(root,r) for r in candidates]
    for collection in (claims,candidates):
        if len({r["id"] for r in collection})!=len(collection):
            fail("DUPLICATE_TASK_SCOPE")
    opt=raw.get("optimizationState")
    if opt not in {"external-active","released-by-coordinator"}:
        fail("OPTIMIZATION_OWNERSHIP_UNKNOWN")
    optimization_claims=[r for r in claims if r["domain"]=="optimization"]
    if bool(optimization_claims)!=(opt=="external-active"):
        fail("OPTIMIZATION_SCOPE_CONTRADICTORY_OR_MISSING")
    if any(not (r["writeMechanisms"] or r["readMechanisms"]) for r in optimization_claims):
        fail("OPTIMIZATION_SHARED_SCOPE_UNKNOWN")
    return {"repoSha":head,"source":raw["source"],"expiresAt":expires,"optimizationState":opt,
            "claims":claims,"candidates":candidates}


def related_tasks(a,b):
    return a==b or a.startswith(b+".") or b.startswith(a+".")


def evidence_cohort(row):
    if row.get("domain")!="acceptance" or EVIDENCE_ONLY not in row.get("readMechanisms",[]):return None
    keys=[key for key in row["readMechanisms"] if re.fullmatch(EVIDENCE_BATCH_PREFIX+r"[a-f0-9]{32}",key)]
    return keys[0] if len(keys)==1 else None


def _conflict(a,b,*,explain=False):
    """One canonical conflict decision; optional bounded first-reason witness."""
    if related_tasks(a["id"],b["id"]):
        evidence={"kind":"task","candidateId":a["id"],"otherId":b["id"],
                  "relation":"same" if a["id"]==b["id"] else "parent-child",
                  "matchingKeys":1,"omittedMatchingKeys":0,"evidenceTruncated":False} if explain else None
        return "SAME_OR_PARENT_CHILD_TASK",evidence
    for write,read,reason,kind in (("writePaths","readPaths","FILE_SCOPE_OVERLAP","file"),
                                ("writeMechanisms","readMechanisms","SHARED_MECHANISM_OVERLAP","mechanism"),
                                ("writeSymbols","readSymbols","SHARED_SYMBOL_OVERLAP","symbol")):
        aw={v.casefold() for v in a[write]}
        ar={v.casefold() for v in a[read]}
        bw={v.casefold() for v in b[write]}
        br={v.casefold() for v in b[read]}
        overlap=(aw & (bw|br)) | (bw & ar)
        # Explicit ordinary evidence cohort members belong to one owner and
        # are run sequentially under its reviewed union. Other owners, other
        # batches, task/file/symbol conflicts, and publication locks never get
        # this exception. No implicit same-owner conflict bypass.
        cohort=evidence_cohort(a)
        if kind=="mechanism" and cohort is not None and cohort==evidence_cohort(b) and a["owner"]==b["owner"]:
            overlap&={CLOSE_PUBLICATION}
        if overlap:
            evidence=None
            if explain:
                # Preserve the reason precedence and use only scopes already
                # normalized by the planner. One witness, never a partial grant.
                key=min(overlap)
                af=write if key in aw else read
                bf=write if key in bw else read
                evidence={"kind":kind,"candidateKey":next(v for v in a[af] if v.casefold()==key),
                          "otherKey":next(v for v in b[bf] if v.casefold()==key),
                          "candidateAccess":"write" if af==write else "read",
                          "otherAccess":"write" if bf==write else "read",
                          "matchingKeys":len(overlap),"omittedMatchingKeys":len(overlap)-1,
                          "evidenceTruncated":len(overlap)>1}
            return reason,evidence
    return None,None


def conflict(a,b):
    # Native acquire and semantic gate retain the original reason-only contract.
    return _conflict(a,b)[0]


def task_gate(candidate,context):
    row=context.get("task")
    records=context.get("records")
    if (not isinstance(row,dict) or not isinstance(row.get("id"),str) or row["id"].upper()!=candidate["id"] or
        type(row.get("exactRecords")) is not int or row["exactRecords"]<1 or
        not isinstance(records,list) or row["exactRecords"]!=len(records) or
        row.get("acceptanceVerified") is not False):
        return "CURRENT_EXACT_TASK_RECORD_UNRESOLVED"
    # The full set of dependency records must be visible. A compacted/dirty
    # TODO can be useful for navigation, never for a coordination proposal.
    if (context.get("truncated") is not False or context.get("dirtyDocs")!=[] or
        context.get("sourceDocsMissing")!=[] or context.get("workingTreeAudited") is not False or
        context.get("notes") or not isinstance(context.get("sectionDetails"),list)):
        return "CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY"
    numbered=NUMBERED_ACCEPTANCE.fullmatch(candidate["id"]) is not None
    acceptance_record=any(isinstance(r,dict) and r.get("kind")=="exact acceptance checklist ID" for r in records)
    if numbered or acceptance_record:
        if candidate["domain"]!="acceptance":
            return "CODE_READY_NEEDS_ACCEPTANCE_SCOPE"
        # A numbered task may not borrow a generic checklist or a scenario
        # alias. Only the canonical registered index/anchor card is eligible.
        rec=records[0] if len(records)==1 and isinstance(records[0],dict) else {}
        locator=rec.get("acceptanceLocator",{})
        if (not numbered or rec.get("kind")!="exact acceptance checklist ID" or not isinstance(locator,dict)
                or locator.get("id")!=candidate["id"] or locator.get("indexFile")!="docs/S1_ACCEPTANCE.md"
                or locator.get("anchor")!="s01-accept-"+candidate["id"].lower()
                or rec.get("file") not in ACCEPTANCE_DETAILS
                or any(type(locator.get(k)) is not int or locator[k]<1 for k in ("indexLine","anchorLine","lastLine","checklistCount"))
                or type(rec.get("line")) is not int or not locator["anchorLine"]<=rec["line"]<=locator["lastLine"]
                or not re.fullmatch(r"[a-f0-9]{64}",str(locator.get("criterionBlockSha256","")))
                or rec.get("checkbox") not in {"checked","unchecked"}):
            return "CURRENT_EXACT_ACCEPTANCE_LOCATOR_UNRESOLVED"
    resolution=str(row.get("resolution","")).casefold()
    if "conflict" in resolution or "truncated" in resolution:
        return "CURRENT_TASK_STATUS_AMBIGUOUS"
    if (any(r.get("reportedDependencies",{}).get("text") for r in context["records"] if isinstance(r,dict)) or
        any(str(d.get("kind","")).casefold()=="зависимости" for d in context.get("sectionDetails",[]) if isinstance(d,dict))):
        return "CURRENT_TODO_DEPENDENCY_REQUIRES_CLEARANCE"
    priority=row.get("reportedPriority")
    if priority and priority!=candidate["priority"]:
        return "CURRENT_PRIORITY_CONFLICT"
    states=row.get("checkboxStates",[])
    status=str(row.get("reportedStatus","")).upper()
    if "BLOCKED" in status or "DONE" in status or "ACCEPTED" in status or "DUPLICATE" in status:
        return "TASK_NOT_OPEN_FOR_DISPATCH"
    if "CODE READY" in status and candidate["domain"]!="acceptance":
        return "CODE_READY_NEEDS_ACCEPTANCE_SCOPE"
    if "IN PROGRESS" in status and not candidate["continuationConfirmed"]:
        return "ACTIVE_TASK_OWNER_NOT_CONFIRMED"
    if states and states!=["unchecked"]:
        return "CHECKLIST_ALREADY_CHECKED_OR_AMBIGUOUS"
    if not status and states!=["unchecked"]:
        return "CURRENT_TASK_STATUS_NOT_ESTABLISHED"
    if status and not any(s in status for s in ("CODE READY","IN PROGRESS","NOT STARTED","PARTIAL","UNVERIFIED")):
        return "CURRENT_TASK_STATUS_NOT_ESTABLISHED"
    return None


def direct_impact(store,sid):
    """Complete *direct* file rows only; None means no safe positive evidence."""
    impact=store.query("impact",{"symbol":sid,"limit":MAX_DIRECT_IMPACT_FILES})
    if not isinstance(impact,dict): return None
    hits=impact.get("rows"); total=impact.get("total")
    if (impact.get("truncated") is not False or impact.get("indexed") is not True or
            impact.get("scope")!="direct" or not isinstance(hits,list) or
            type(total) is not int or not 0<=total<=MAX_DIRECT_IMPACT_FILES or len(hits)!=total):
        return None
    seen={}
    for hit in hits:
        if not isinstance(hit,dict) or not isinstance(hit.get("file"),str) or not hit["file"]: return None
        path=hit["file"]
        if path.casefold() in seen: return None
        seen[path.casefold()]=path
    return sorted(seen.values(),key=str.casefold)


# Narrow coordination task only. Exact MCP wrappers/tests may be changed;
# index_store/route_bridge remain read-only dependencies, never W fallback.
MCP_DISPATCH_WRITES={"tools/dev-index/mcp/"+p for p in
                     ("claims_client.py","server.py","test_claims_client.py","test_server.py")}
MCP_DISPATCH_READS=MCP_DISPATCH_WRITES|{"tools/dev-index/mcp/index_store.py","tools/dev-index/mcp/route_bridge.py"}
# Exact exceptional Git-only guidance and engine-cache transfer scopes.
# Neither is a general docs/engine allowance or a substitute for product
# Roslyn evidence. These tracked tool files are outside the modeled Core/App.
DISPATCH_GUIDANCE_READS={"tools/gmc-forge/dispatch/CLAIMS_LAN.md","tools/gmc-forge/dispatch/plan.py",
                         "tools/gmc-forge/dispatch/claims.py","tools/dev-index/mcp/server.py","tools/dev-index/mcp/claims_client.py"}
CACHE_TRANSFER_WRITES={"tools/dev-index/engine/"+p for p in ("CacheProof.cs","Program.cs","CacheProofTests.cs")}|{
    "tools/gmc-forge/index_manager/manager.py","tools/gmc-forge/index_manager/test_manager.py",
    "tools/gmc-forge/dispatch/host_watch.py","tools/gmc-forge/dispatch/test_host_watch.py"}
CACHE_TRANSFER_READS={"tools/dev-index/engine/"+p for p in ("RepoSnapshot.cs","Projects.cs","PathSafety.cs","CoreWalkReuse.cs","GmcSmeta.DevIndex.csproj")}|{
    "tools/dev-index/mcp/index_store.py","tools/dev-index/mcp/server.py","tools/dev-index/mcp/route_bridge.py",
    "tools/gmc-forge/gmc.py","tools/gmc-forge/dispatch/claims.py","tools/gmc-forge/dispatch/plan.py","docs/DEVTOOLS_TODO.md"}


def forge_git_paths(store,candidate):
    """Prove bounded, existing Forge files against the same verified commit."""
    writes=candidate.get("writePaths",[])
    reads=candidate.get("readPaths",[])
    files=writes+reads
    if (candidate.get("domain")!="forge" or not 0<len(writes)<=MAX_WRITE_PATHS
            or len(files)>MAX_WRITE_PATHS+MAX_READ_PATHS):
        return None
    mcp_dispatch=candidate.get("id")=="DEV-DISPATCH-15"
    def tooling(path,write):
        return ((path.startswith("tools/gmc-forge/") and path.endswith((".py",".md")))
                or (mcp_dispatch and path in (MCP_DISPATCH_WRITES if write else MCP_DISPATCH_READS)))
    def allowed(path,write):
        return tooling(path,write) or path in ("CURRENT_TASK.md","docs/DEVTOOLS_TODO.md")
    no_symbols=not candidate.get("writeSymbols") and not candidate.get("readSymbols")
    guidance=(mcp_dispatch and writes==["AGENTS.md"] and len(reads)==len(DISPATCH_GUIDANCE_READS)
              and set(reads)==DISPATCH_GUIDANCE_READS and no_symbols
              and candidate.get("writeMechanisms")==["forge-acceptance-guidance"] and not candidate.get("readMechanisms"))
    cache_transfer=(candidate.get("id")=="DEV-CACHE-10" and len(writes)==len(CACHE_TRANSFER_WRITES)
                    and set(writes)==CACHE_TRANSFER_WRITES and len(reads)==len(CACHE_TRANSFER_READS)
                    and set(reads)==CACHE_TRANSFER_READS and no_symbols
                    and candidate.get("writeMechanisms")==["forge-identical-graph-transfer"] and not candidate.get("readMechanisms"))
    if not (guidance or cache_transfer) and (not any(tooling(p,True) and p.endswith(".py") for p in writes) or not (
            all(allowed(p,True) for p in writes) and all(allowed(p,False) for p in reads))):
        return None
    sha=store.provenance_result().get("verifiedRepoSha")
    root=store.repo
    if not SHA.fullmatch(str(sha)) or git(root,"rev-parse","HEAD").strip()!=sha:
        return None
    # The fallback cannot be used to lie about a hidden worktree edit:
    # ordinary git diff does not notice assume-unchanged or skip-worktree.
    try:
        if any(exact_path(root,p)!=p or not (root/p).is_file() for p in files):return None
    except Refusal:return None
    rows=git(root,"--no-replace-objects","--literal-pathspecs","ls-tree","-z",sha,"--",*files)
    blobs={}
    for entry in rows.rstrip("\0").split("\0"):
        meta,_,path=entry.partition("\t")
        if not re.fullmatch(r"100(?:644|755) blob [0-9a-f]{40}",meta) or path in blobs:return None
        blobs[path]=meta.split()[-1]
    if set(blobs)!=set(files):return None
    flags=git(root,"--literal-pathspecs","ls-files","-v","-z","--",*files)
    entries=flags.rstrip("\0").split("\0")
    if any(not entry.startswith("H ") for entry in entries) or len(entries)!=len(set(files)) or {entry[2:] for entry in entries}!=set(files):
        return None
    if git(root,"--literal-pathspecs","diff","--no-ext-diff","--no-textconv","--name-only",sha,"--",*files):
        return None
    return {"ok":True,"basis":"forge_git_paths","repoSha":sha,"blobs":blobs,
            "exactSymbols":0,"knownDirectConsumerFiles":0}


def semantic_scope(store,candidate):
    """Positive definition evidence + declared read coverage for known direct incoming writes."""
    paths={p.casefold() for p in candidate["writePaths"]+candidate["readPaths"]}
    writes={p.casefold() for p in candidate["writePaths"]}
    ws=set(candidate["writeSymbols"])
    rs=set(candidate["readSymbols"])
    symbols=sorted(ws|rs)
    if not symbols:
        return forge_git_paths(store,candidate) or {"ok":False,"reason":"NO_POSITIVE_SEMANTIC_SCOPE_EVIDENCE"}
    direct=set()
    write_declarations=set()
    for sid in symbols:
        result=store.query("definition",{"symbol":sid,"limit":20})
        rows=result.get("rows",[])
        # Exact stable ID only: a same-named method never certifies this scope.
        if (result.get("truncated") or not rows or any(r.get("id")!=sid for r in rows) or
            any(str(r.get("file","")).casefold() not in (writes if sid in ws else paths) for r in rows)):
            return {"ok":False,"reason":"SEMANTIC_DECLARATION_OUTSIDE_CONFIRMED_SCOPE"}
        if sid in ws:
            write_declarations.update(r["file"].casefold() for r in rows)
            impacts=direct_impact(store,sid)
            if impacts is None:
                return {"ok":False,"reason":"DIRECT_IMPACT_INCOMPLETE_OR_UNAVAILABLE"}
            seen={p.casefold() for p in impacts}
            if not seen<=paths:
                return {"ok":False,"reason":"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE"}
            direct.update(seen)
    evidence={"ok":True,"exactSymbols":len(symbols),"knownDirectConsumerFiles":len(direct),
              "basis":"coordinator-confirmed scope + exact indexed definitions/direct known consumers; not complete runtime dependency proof"}
    if candidate.get(LARGE_SCOPE_FIELD) is True:
        # Wide scopes cannot use a single unrelated positive declaration as
        # evidence for many independent existing product C# write files. New
        # files still need their exact prospective path reserved; never invent
        # symbol IDs for declarations not yet present at the pinned base.
        root=store.repo
        tracked={f.casefold() for f in git(root,"ls-files","-z","--cached").split("\0") if f}
        prospective=[]; anchored=[]; missing=[]
        for path in candidate["writePaths"]:
            exists=(root/path).is_file(); known=path.casefold() in tracked
            if not exists and not known: prospective.append(path);continue
            if path.casefold().startswith("src/") and PurePosixPath(path).suffix.casefold()==".cs":
                if path.casefold() not in write_declarations: missing.append(path)
                else: anchored.append(path)
        if missing: return {"ok":False,"reason":"LARGE_WRITE_FILE_WITHOUT_SYMBOL_EVIDENCE","missingWritePaths":missing}
        evidence.update(largeWriteScope=True,anchoredExistingWriteFiles=anchored,prospectiveWritePaths=prospective)
    if candidate.get(LARGE_READ_SCOPE_FIELD) is True:
        evidence.update(largeReadScope=True,readPathCount=len(candidate["readPaths"]))
    return evidence


def safe_excerpt(text):
    # Source evidence is still traceable by file/line; never echo local absolute paths or inline credentials.
    text=re.sub(r"(?i)\b[A-Z]:[\\/][^\s)\]\"']+","<local-path>",text)
    text=re.sub(r"(?i)\b(password|pwd|token|secret|connectionstring)\s*=\s*[^;\s]+",r"\1=<redacted>",text)
    return text[:280]


def read_task_cards(repo,head,candidates):
    """Use the existing Git-only batched card reader, pinned to coordinator HEAD."""
    result={}
    for start in range(0,len(candidates),5):
        ids=[r["id"] for r in candidates[start:start+5]]
        batch=invoke_todo_card(repo,None,8,ids)
        fields=batch.get("sharedFields")
        cards=batch.get("cards")
        if (batch.get("repoSha")!=head or batch.get("count")!=len(ids) or
            not isinstance(fields,list) or not isinstance(cards,list) or len(cards)!=len(ids) or
            not all(isinstance(k,str) and k in batch for k in fields)):
            fail("TODO_SNAPSHOT_IDENTITY_MISMATCH")
        shared={k:batch[k] for k in fields}
        if shared.get("repoSha")!=head:
            fail("TODO_SNAPSHOT_IDENTITY_MISMATCH")
        for id,card in zip(ids,cards):
            if not isinstance(card,dict) or shared.keys()&card.keys():
                fail("TODO_SNAPSHOT_IDENTITY_MISMATCH")
            result[id]=dict(shared,**card)
    return result


def optimization_hold(snapshot,row):
    if row["domain"]!="optimization":return None
    # This internal field is never accepted by the raw/offline snapshot schema.
    # Only the authenticated complete-snapshot MCP path sets it, from an
    # explicit coordinator fact; the source string is not authorization.
    policy=snapshot.get("_centralOptimizationPolicy")
    if policy=="external-unknown":return "EXTERNAL_OPTIMIZATION_OWNERSHIP_UNCONFIRMED"
    if policy=="registered-exact":
        if not (row["writeMechanisms"] or row["readMechanisms"]):return "OPTIMIZATION_SHARED_SCOPE_UNKNOWN"
        return None  # Existing exact conflicts still run for every registered row.
    if snapshot["optimizationState"]=="external-active":return "OPTIMIZATION_OWNED_BY_OTHER_AGENT"
    return None


def evidence_for(repo,index,snapshot,verify_cache=False,store_factory=IndexStore,*,exact_acceptance_group=False):
    if exact_acceptance_group and (verify_cache is not True or index is None):
        fail("EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
    if index is None:
        return {},{"mode":"unavailable"}
    candidates=[c for c in snapshot["candidates"] if c["authorization"]=="confirmed" and not c["dependencies"] and
                not optimization_hold(snapshot,c) and
                not any(conflict(c,active) for active in snapshot["claims"])]
    evidence={}
    # Gate on one Git snapshot per five IDs before loading the expensive graph.
    # No semantic route is needed to read the canonical task and declared dependencies.
    cards=read_task_cards(repo,snapshot["repoSha"],candidates)
    eligible=[]
    for candidate in candidates:
        id=candidate["id"]
        gate=task_gate(candidate,cards[id])
        if not gate and (exact_acceptance_group or EVIDENCE_ONLY in candidate["readMechanisms"]):
            card=cards[id]
            # Do not let generic CODE READY text substitute for a literal,
            # open, canonical numbered acceptance checklist in a group.
            if (candidate["domain"]!="acceptance" or card.get("repoSha")!=snapshot["repoSha"]
                    or card["task"].get("checkboxStates")!=["unchecked"]
                    or card["records"][0].get("checkbox")!="unchecked"):
                gate="CURRENT_EXACT_ACCEPTANCE_LOCATOR_UNRESOLVED"
        if gate:
            evidence[id]={"ok":False,"reason":gate}
        else:
            eligible.append(candidate)
    if not eligible:
        return evidence,{"mode":"not-needed-task-gate"}
    store=store_factory(repo,index,verify_cache=verify_cache)
    store.verify_workspace(str(repo))
    # Reuse the installed verified store and its actual preflight/postflight, not
    # a duplicate graph, forged proof, or a stale cached context card.
    with store.batch_snapshot():
        provenance=store.provenance_result()
        status=store.query("status",{})
        original=status.get("repoSha")
        verified=provenance.get("verifiedRepoSha")
        if exact_acceptance_group and (original!=snapshot["repoSha"] or
                verified!=original or provenance.get("indexedAtSha")!=original):
            fail("EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
        if (not SHA.fullmatch(str(original)) or (verified if verify_cache else original)!=snapshot["repoSha"]):
            fail("INDEX_IDENTITY_MISMATCH")
        if verify_cache and provenance.get("indexedAtSha")!=original:
            fail("INDEX_IDENTITY_MISMATCH")
        for candidate in eligible:
            id=candidate["id"]
            context=cards[id]
            record=context["records"][0]
            semantic=semantic_scope(store,candidate)
            if semantic["ok"]:
                criterion=record.get("criterion",{}).get("text") or record.get("text","")
                if not isinstance(criterion,str) or not criterion.strip():
                    evidence[id]={"ok":False,"reason":"CURRENT_TASK_CRITERION_UNRESOLVED"}
                    continue
                semantic.update(sourceRecord={"file":record["file"],"line":record["line"],
                                               "criterionExcerpt":safe_excerpt(criterion)},
                                reportedStatus=context["task"].get("reportedStatus"),
                                checkboxStates=context["task"].get("checkboxStates",[]))
            if exact_acceptance_group and semantic["ok"]:
                locator=record["acceptanceLocator"]
                semantic["acceptanceLocator"]={k:locator[k] for k in (
                    "id","indexFile","indexLine","anchor","anchorLine","lastLine","checklistCount","criterionBlockSha256")}
            evidence[id]=semantic
    return evidence,{"mode":"verified-engine" if verify_cache else "strict-current",
                     "indexedAtSha":original,"currentRepoSha":snapshot["repoSha"]}


def select_batch(snapshot,evidence):
    proposed,held=[],[]
    order=sorted(snapshot["candidates"],key=lambda r:(r["priority"],not r["continuationConfirmed"],r["id"]))
    selected=[]
    for row in order:
        id=row["id"]
        reason=None
        other=None
        conflict_evidence=None
        conflict_source=None
        if row["authorization"]!="confirmed":
            reason="OWNER_APPROVAL_REQUIRED"
        elif row["dependencies"]:
            # No dependency is 'done' just because an ID is absent from TODO.
            reason="DECLARED_DEPENDENCY_REQUIRES_VERIFIED_CLEARANCE"
        else:
            reason=optimization_hold(snapshot,row)
            if not reason:
                for active in snapshot["claims"]:
                    reason,conflict_evidence=_conflict(row,active,explain=True)
                    if reason:
                        other=active["id"]
                        conflict_source="claim-snapshot"
                        break
        if not reason:
            proof=evidence.get(id,{})
            if proof.get("ok") is not True:
                reason=proof.get("reason","SEMANTIC_PROOF_UNAVAILABLE")
        if not reason:
            for active in selected:
                reason,conflict_evidence=_conflict(row,active,explain=True)
                if reason:
                    other=active["id"]
                    conflict_source="proposed-batch"
                    break
        if not reason and len(selected)>=MAX_BATCH:
            reason="BATCH_LIMIT"
        if reason:
            out={"id":id,"state":"held","reason":reason}
            if other:
                out["conflictsWithId"]=other
                out["conflictEvidence"]={**conflict_evidence,"source":conflict_source}
            held.append(out)
            continue
        selected.append(row)
        proposed.append({"id":id,"state":"proposed","priority":row["priority"],"domain":row["domain"],
                         **({field:True for field in (LARGE_SCOPE_FIELD,LARGE_READ_SCOPE_FIELD) if row.get(field) is True}),
                         "writePaths":row["writePaths"],"readPaths":row["readPaths"],
                         "writeMechanisms":row["writeMechanisms"],"readMechanisms":row["readMechanisms"],
                         "requiresLiveCoordinatorConfirmation":True,"evidence":evidence[id]})
    return proposed,held


# Phase 1 only: the union is an advisory exclusion plan, NOT a valid
# claim row. Individual confirmed large scopes do not imply approval of a
# wider combined scope. No new central actions or group IDs are introduced.
GROUP_SCOPE_CAPS={"writePaths":MAX_WRITE_PATHS,"readPaths":MAX_READ_PATHS,
                  "writeMechanisms":12,"readMechanisms":12,
                  "writeSymbols":MAX_WRITE_SYMBOLS,"readSymbols":6}


def acceptance_group_union(snapshot):
    """Build a bounded union without losing any individually reviewed scope."""
    members=snapshot["candidates"]
    if not 2<=len(members)<=MAX_BATCH:
        fail("ACCEPTANCE_GROUP_SIZE_BOUND")
    if any(row["domain"]!="acceptance" or not NUMBERED_ACCEPTANCE.fullmatch(row["id"]) for row in members):
        fail("ACCEPTANCE_GROUP_NUMBERED_TASKS_ONLY")
    if len({row["owner"] for row in members})!=1:
        fail("ACCEPTANCE_GROUP_SINGLE_OWNER_REQUIRED")
    if any(related_tasks(row["id"],other["id"]) for i,row in enumerate(members) for other in members[:i]):
        fail("ACCEPTANCE_GROUP_RELATED_TASKS")
    if any(row["authorization"]!="confirmed" for row in members):
        fail("OWNER_APPROVAL_REQUIRED")
    if any(row["dependencies"] for row in members):
        fail("DECLARED_DEPENDENCY_REQUIRES_VERIFIED_CLEARANCE")
    # Scope identity is case-insensitive in the existing conflict model.
    # Do not arbitrarily choose between differently spelled exact paths or
    # symbols from distinct members, including cross read/write declarations.
    identity={}
    union={}
    for field,cap in GROUP_SCOPE_CAPS.items():
        keys={}
        kind=field.removeprefix("write").removeprefix("read")
        for row in members:
            for value in row[field]:
                key=value.casefold()
                prior=identity.setdefault((kind,key),value)
                if prior!=value:
                    fail("ACCEPTANCE_GROUP_SCOPE_ALIAS_AMBIGUOUS")
                keys[key]=value
        if len(keys)>cap:
            fail("ACCEPTANCE_GROUP_UNION_SCOPE_BOUND")
        union[field]=[keys[key] for key in sorted(keys)]
    return union


def acceptance_group_conflict(snapshot):
    """Check all ordinary live claims against every group member."""
    active=snapshot["claims"]
    if any(conflict(row,other) for i,row in enumerate(active) for other in active[:i]):
        fail("ACCEPTANCE_GROUP_EXISTING_SCOPE_CONTRADICTORY")
    if len(active)+len(snapshot["candidates"])>MAX_CLAIMS:
        fail("CLAIM_CAPACITY_REACHED")
    # Members may share files/symbols/mechanisms within a single sequential
    # owner plan. That does NOT exempt any external claim from any conflict.
    for row in snapshot["candidates"]:
        for other in active:
            reason,witness=_conflict(row,other,explain=True)
            if reason:
                return {"reason":reason,"blockedId":row["id"],"conflictsWithId":other["id"],
                        "conflictEvidence":dict(witness,source="claim-snapshot")}
    return None


def _plan_acceptance_group(repo,index,raw,*,now=None):
    """Internal, all-or-none group suggestion. Never acquire or mark DONE.

    Raw complete-snapshot fields are only a coordinator-supplied advisory
    picture; the future versioned, authenticated server must reprove them.
    Deliberately unreachable from the existing CLI/MCP acquisition protocol.
    """
    base={"status":"HOLD","planOnly":True,"dispatchCount":0,"groupAcquireAllowed":False,
          "executionAllowed":False,"centralClaimsVerified":False,"groupProposal":None}
    try:
        root=Path(repo).resolve(strict=True)
        if Path(git(root,"rev-parse","--show-toplevel").strip()).resolve(strict=True)!=root:
            fail("EXACT_CHECKOUT_ROOT_REQUIRED")
        head=git(root,"rev-parse","--verify","HEAD").strip()
        checked_at=now or datetime.now(timezone.utc)
        if not isinstance(raw,dict) or set(raw)!={"schemaVersion","repoSha","source","createdAt","expiresAt",
                                                  "claimsComplete","optimizationState","claims","candidates"}:
            fail("INVALID_ACCEPTANCE_GROUP_SNAPSHOT_FIELDS")
        snapshot=snapshot_schema(root,raw,head,checked_at)
        # No caller-supplied claim/group receipt or hidden opt-in flags can
        # be interpreted as a group candidate.
        for original,row in zip(raw["candidates"],snapshot["candidates"]):
            if set(original)!=set(row)|{"scopeConfirmed"}:
                fail("INVALID_ACCEPTANCE_GROUP_CANDIDATE_FIELDS")
            if original["id"]!=row["id"]:
                fail("EXACT_TASK_ID_REQUIRED")
        union=acceptance_group_union(snapshot)
        overlap=acceptance_group_conflict(snapshot)
        if overlap is not None:
            return dict(base,**overlap)
        if index is None:
            fail("EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
        proofs,index_proof=evidence_for(root,index,snapshot,verify_cache=True,exact_acceptance_group=True)
        # A partial proof dictionary is not a partial assignment.
        if set(proofs)!={row["id"] for row in snapshot["candidates"]}:
            fail("ACCEPTANCE_GROUP_MEMBER_PROOF_INCOMPLETE")
        members=[]
        for row in snapshot["candidates"]:
            proof=proofs[row["id"]]
            if proof.get("ok") is not True:
                return dict(base,reason=proof.get("reason","SEMANTIC_PROOF_UNAVAILABLE"),blockedId=row["id"])
            locator=proof.get("acceptanceLocator",{})
            if (locator.get("id")!=row["id"] or locator.get("indexFile")!="docs/S1_ACCEPTANCE.md"
                    or locator.get("anchor")!="s01-accept-"+row["id"].lower()
                    or not re.fullmatch(r"[a-f0-9]{64}",str(locator.get("criterionBlockSha256","")))
                    or proof.get("sourceRecord",{}).get("file") not in ACCEPTANCE_DETAILS
                    or proof.get("checkboxStates")!=["unchecked"]):
                return dict(base,reason="CURRENT_EXACT_ACCEPTANCE_LOCATOR_UNRESOLVED",blockedId=row["id"])
            members.append({"id":row["id"],"priority":row["priority"],"declaredScope":{k:row[k] for k in GROUP_SCOPE_CAPS},
                            "evidence":proof,"scopeConfirmed":False,"requiresCoordinatorReview":True})
        if git(root,"rev-parse","--verify","HEAD").strip()!=head or (now or datetime.now(timezone.utc))>=snapshot["expiresAt"]:
            fail("HEAD_OR_SCOPE_CHANGED_DURING_PLAN")
        proposal={"owner":snapshot["candidates"][0]["owner"],"domain":"acceptance",
                  "members":members,"unionScope":union,"sequentialOnly":True,
                  "repoSha":head,"scopeSource":snapshot["source"],"scopeExpiresAt":snapshot["expiresAt"].isoformat(),
                  "indexProof":index_proof,"requiresCoordinatorReview":True,"requiresFutureLiveGroupAcquire":True}
        result=dict(base,status="GROUP_PROPOSAL_ONLY",groupProposal=proposal)
        if len(json.dumps(result,ensure_ascii=False,separators=(",",":")).encode())>MAX_OUTPUT:
            fail("OUTPUT_BUDGET")
        return result
    except (Refusal,OSError,ValueError,TypeError,KeyError) as exc:
        return dict(base,reason=str(exc) if isinstance(exc,Refusal) else "CHECKOUT_OR_SCOPE_UNAVAILABLE")


def plan_dispatch(repo,index,raw,*,verify_cache=False,now=None):
    """Legacy/offline pure plan. Raw source/fields cannot opt into central policy."""
    return _plan_dispatch(repo,index,raw,verify_cache=verify_cache,now=now)


def _plan_dispatch_central(repo,index,raw,*,optimization_coordination_confirmed):
    """Internal MCP-only path after actual authenticated complete registry verification."""
    if type(optimization_coordination_confirmed) is not bool:
        return {"status":"HOLD","reason":"EXTERNAL_OPTIMIZATION_OWNERSHIP_UNCONFIRMED","planOnly":True,"dispatchCount":0,"proposed":[],"held":[]}
    policy="registered-exact" if optimization_coordination_confirmed else "external-unknown"
    return _plan_dispatch(repo,index,raw,verify_cache=True,central_policy=policy)


def _plan_dispatch(repo,index,raw,*,verify_cache=False,now=None,central_policy=None):
    """Pure plan. A failed freshness or scope check produces no proposals."""
    result={"planOnly":True,"dispatchCount":0,"status":"HOLD","proposed":[],"held":[],
            "agentTelemetry":"not accessed; only coordinator-supplied scope snapshot"}
    try:
        if type(verify_cache) is not bool:
            fail("INVALID_VERIFY_CACHE_FLAG")
        root=Path(repo).resolve(strict=True)
        if Path(git(root,"rev-parse","--show-toplevel").strip()).resolve(strict=True)!=root:
            fail("EXACT_CHECKOUT_ROOT_REQUIRED")
        head=git(root,"rev-parse","--verify","HEAD").strip()
        checked_at=now or datetime.now(timezone.utc)
        snapshot=snapshot_schema(root,raw,head,checked_at)
        if central_policy is not None:
            if central_policy not in ("registered-exact","external-unknown") or verify_cache is not True:
                fail("CENTRAL_OPTIMIZATION_POLICY_REQUIRES_AUTHENTICATED_MCP")
            snapshot["_centralOptimizationPolicy"]=central_policy
            result["optimizationCoordination"]=central_policy
        try:
            proofs,indexProof=evidence_for(root,index,snapshot,verify_cache)
        except (ValueError,OSError,KeyError,TypeError):
            proofs,indexProof={},{"mode":"unavailable-or-stale"}
        rechecked_head=git(root,"rev-parse","--verify","HEAD").strip()
        if rechecked_head!=head or (now or datetime.now(timezone.utc))>=snapshot["expiresAt"]:
            fail("HEAD_OR_SCOPE_CHANGED_DURING_PLAN")
        proposed,held=select_batch(snapshot,proofs)
        result.update(status="PROPOSALS_ONLY" if proposed else "HOLD",
                      currentRepoSha=head,scopeSource=snapshot["source"],scopeExpiresAt=snapshot["expiresAt"].isoformat(),
                      indexProof=indexProof,proposed=proposed,held=held)
        if len(json.dumps(result,ensure_ascii=False,separators=(",",":")).encode())>MAX_OUTPUT:
            # Drop no scope from a proposal. Hold all instead of presenting a partial assignment.
            result.update(status="HOLD",reason="OUTPUT_BUDGET",proposed=[],held=[{"id":r["id"],"state":"held","reason":"OUTPUT_BUDGET"} for r in snapshot["candidates"]])
        return result
    except (Refusal,OSError,ValueError,TypeError,KeyError) as exc:
        result["reason"]=str(exc) if isinstance(exc,Refusal) else "CHECKOUT_OR_SCOPE_UNAVAILABLE"
        return result


def main(argv=None):
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--repo",required=True)
    cli.add_argument("--index",help="exact existing local Roslyn index")
    cli.add_argument("--verify-cache",action="store_true",help="opt in to installed engine verification")
    args=cli.parse_args(argv)
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        raw=sys.stdin.buffer.read(MAX_INPUT+1)
        if len(raw)>MAX_INPUT:
            fail("SCOPE_INPUT_TOO_LARGE")
        snapshot=json.loads(raw)
        result=plan_dispatch(args.repo,args.index,snapshot,verify_cache=args.verify_cache)
    except (Refusal,ValueError,UnicodeError):
        result={"planOnly":True,"dispatchCount":0,"status":"HOLD","proposed":[],"held":[],"reason":"INVALID_OR_UNBOUNDED_SCOPE_INPUT"}
    print(json.dumps(result,ensure_ascii=False,separators=(",",":")))
    return 0 if result["status"]=="PROPOSALS_ONLY" else 2


if __name__=="__main__":
    raise SystemExit(main())
