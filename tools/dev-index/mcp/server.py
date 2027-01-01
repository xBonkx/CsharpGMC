"""Local semantic queries and explicit central claims: MCP over UTF-8 stdio or one-shot CLI."""
import argparse
import concurrent.futures
import json
from pathlib import Path
import sys
import threading

# Do not create pycache in a developer's checkout during normal usage.
sys.dont_write_bytecode = True
from index_store import IndexStore, IndexErrorDetail, MAX_LIMIT, MAX_RESULT_BYTES, compact, git
import route_bridge
import claims_client

PROTOCOLS = ("2025-11-25", "2025-06-18", "2024-11-05")
DESCRIPTIONS = {
    "status": "Verify source bytes against the index; report SHA, totals and semantic limitations.",
    "scope_draft": "Draft an explicitly unconfirmed local task scope using exact file/name or file/stable ID selectors and complete known direct reads. Verified index required; no owner inference, central request, claim or dispatch.",
    "claims_status": "Read exact authenticated central LAN claims at the pinned repo SHA. HOLD means do not start; no fallback. Reconcile here before retrying an unknown operation.",
    "claims_plan": "Read-only bounded advisory plan from an internally verified complete paged central claims snapshot and exact local graph. No partial claims, no acquire or dispatch; only a separate live ACQUIRED receipt authorizes work.",
    "claims_acquire": "Explicitly reserve one authorized canonical task and precise scope on the central LAN service. Only ACQUIRED is a receipt. No automatic authorization, local fallback, work launch or completion. Reconcile claims_status after cancellation or uncertain outcome.",
    "claims_evidence_acquire_batch": "Explicitly atomically acquire 2–12 numbered W0 evidence scopes for one owner, with exact independent semantic/literal proof and a server-minted cohort. Genuine overlapping native keys may be used sequentially only within this cohort; all outside conflicts remain. No global fence, launch or PASS.",
    "claims_close_reserve": "Atomically promote own 1–12 independently reviewed numbered acceptance evidence leases to one short canonical document publication lock. No PASS or task state mutation. Only ACCEPTANCE_CLOSE_RESERVED permits exact doc-only commit; no blind retry.",
    "claims_close_unreserve": "Return an exact own short publication lock to its evidence lease after a known canceled publication. Other claims remain.",
    "claims_close_release": "Release the exact own reviewed batch after verified publication or deliberate abandonment; releases reservations only, never acceptance PASS.",
    "claims_release": "Release only the configured owner's exact task ID and claim receipt after verified work. Never release by age or other owner; reconcile claims_status after cancellation or uncertain outcome.",
    "search_symbols": "Find source symbols by name (case-insensitive); exact names rank first. Returns stable IDs.",
    "definition": "Get exact source declarations by symbol ID or exact unambiguous name.",
    "source_excerpt": "Read bounded verified C# lines around an exact indexed declaration. No arbitrary path or unverified source.",
    "references": "Semantic source references only, including source coordinates; use exact symbol ID for overloads.",
    "callers": "Incoming resolved call sites of an exact source symbol, not inferred usages.",
    "callees": "Outgoing resolved call sites of an exact source symbol.",
    "implementations": "Find direct exact implementations, overrides and derived source types/members of an interface or base symbol.",
    "impact": "Summarize directly dependent source files and projects via exact incoming references, calls and declared relations. Partial; not full test selection.",
    "xaml_routes": "Find current tracked XAML bindings and their source routes with explicit evidence.",
    "task_context": "Get limited repository evidence for a development task; not a dump of source files.",
    "context_pack": "Read an exact task ID, status, residual, selected rules and semantic evidence; brief=true omits repeated raw records.",
    "find_mechanism": "Find bounded exact source evidence for shared preview, queue, owner, writer, recovery, Undo and sync mechanisms. compact=true encodes repeated stable IDs once in symbolIds.",
    "audit_docs": "Audit committed docs, exact broken paths, duplicate IDs and MASTER totals; separate acceptance-group coverage review. scenarios=true also audits registered current pointers. No index or edits.",
    "scenario_refs": "Find exact registered scenario variants, entry/test/runner pointers and historical evidence, without loading Roslyn or running tests. Not full task context.",
    "affected": "Conservative affected projects and scenarios from a full local ancestor SHA to clean HEAD, using the existing graph. Candidates only; never authorizes skipping tests or execution.",
    "audit_arch": "Review resolved contacts of changed files to shared queue, writer, receipt and Undo safeguards using the existing graph. Review candidates, not architectural acceptance.",
    "todo_inventory":"Summarize pinned project TODO inventory by source/role, exact identity and unresolved coverage; no total across parent/child, no graph, claims, execution or file writes. Full JSON via gmc inventory CLI.",
    "todo_queue": "Discover committed product TODO development/acceptance candidates (including ungrouped review candidates), or canonical Forge active/backlog IDs with scope=forge. No graph, claims or execution.",
    "todo_card": "Read exact committed TODO status, criterion, residual and evidence pointers without Roslyn. Supply one task_id or 1–5 distinct task_ids (shared pinned read); scenarios=true adds registered pointers and resolves exact scenario aliases to their canonical TODO. Use context_pack for semantic routes.",
    "query_batch": "Run up to six read-only graph queries with actual preflight/postflight; compact=true returns shared identity once.",
    "lab_evidence": "Read exact reviewed redacted laboratory evidence by registered ID at a clean local Git HEAD; no Roslyn graph required, raw artifact access, launch, or acceptance authorization.",
}
LIMIT = {"type": "integer", "minimum": 1, "maximum": MAX_LIMIT, "default": 20}
QUERY = {"type": "string", "minLength": 1, "maxLength": 256}
SYMBOL = {"type": "string", "minLength": 1, "maxLength": 8192}
WORKSPACE = {"type": "string", "minLength": 1, "maxLength": 4096,
             "description": "Absolute root of the calling agent's actual Git checkout (git rev-parse --show-toplevel). "
                            "Never copy another checkout path or select a workspace via this parameter."}
MECHANISM_LIMIT = {"type": "integer", "minimum": 1, "maximum": 12, "default": 6}
TASK_LIMIT = {"type": "integer", "minimum": 1, "maximum": 30, "default": 20}
MAX_BATCH_ITEMS = 6
MAX_BATCH_ITEM_BYTES = 8192
MAX_BATCH_BYTES = 65536
# Keep in lockstep with dispatch.plan (regression-tested). Schema ceiling
# admits explicit wide review; scope() still enforces the ordinary cap.
CLAIM_MAX_READ_PATHS = 50
CLAIM_MAX_LARGE_READ_PATHS = 96
CLAIM_MAX_LARGE_WRITE_PATHS = 32
CLAIM_MAX_LARGE_WRITE_SYMBOLS = 32
GIT_ONLY_TOOLS = {"audit_docs", "scenario_refs", "todo_queue", "todo_card", "todo_inventory"}
STANDALONE_TOOLS = GIT_ONLY_TOOLS | {"affected","audit_arch"}
BATCH_TOOLS = tuple(n for n in DESCRIPTIONS if n not in {"query_batch", "lab_evidence", "scope_draft"} | STANDALONE_TOOLS | set(claims_client.TOOLS))
ROUTE_TOOLS = {"xaml_routes", "task_context", "context_pack"}


def tool_spec(name):
    if name == "status":
        props, req = {}, []
    elif name == "scope_draft":
        props={"repo_sha":{"type":"string","minLength":40,"maxLength":64},
               "id":{"type":"string","minLength":1,"maxLength":80},
               "domain":{"type":"string","enum":["functional","legacy","optimization","forge","acceptance"],"maxLength":12},
               "priority":{"type":"string","enum":["P0","P1","P2","P3"],"maxLength":2},
               "owner":{"type":"string","minLength":1,"maxLength":96,"description":"Explicit coordinator label only; no authentication or ownership inference."}}
        for field,low,high,length in (("writePaths",0,CLAIM_MAX_LARGE_WRITE_PATHS,220),("readPaths",0,CLAIM_MAX_LARGE_READ_PATHS,220),
                ("writeMechanisms",0,12,96),("readMechanisms",0,12,96),("dependencies",0,12,80)):
            props[field]={"type":"array","minItems":low,"maxItems":high,"items":{"type":"string","minLength":1,"maxLength":length}}
        selector={"type":"object","properties":{"path":{"type":"string","minLength":1,"maxLength":220},
                  "name":{"type":"string","minLength":1,"maxLength":256},"symbol":{"type":"string","minLength":1,"maxLength":800}},
                  "required":["path"],"oneOf":[{"required":["name"]},{"required":["symbol"]}],"additionalProperties":False}
        for field in ("writeSelectors","readSelectors"):
            props[field]={"type":"array","minItems":0,"maxItems":CLAIM_MAX_LARGE_WRITE_SYMBOLS if field=="writeSelectors" else 6,"items":selector}
        req=list(props)
        props["largeWriteScopeRequested"]={"type":"boolean","default":False,"description":"Explicitly request draft only for 13–32 exact write files. Returned largeWriteScopeConfirmed stays false until independently reviewed; default cap12."}
        props["largeReadScopeRequested"]={"type":"boolean","default":False,"description":"Only with largeWriteScopeRequested: allow a complete distinct read scope over 50 up to 96. Draft largeReadScopeConfirmed remains false; no impact truncation or authorization."}
    elif name in claims_client.TOOLS:
        props, req = {"repo_sha":{"type":"string","minLength":40,"maxLength":64,
                      "description":"Exact pinned local HEAD SHA; must match enrolled client and LAN registry."}}, ["repo_sha"]
        if name in ("claims_acquire", "claims_release", "claims_close_reserve", "claims_close_unreserve", "claims_close_release", "claims_evidence_acquire_batch"):
            props["confirmed"] = {"type":"boolean","description":"True only with explicit coordinator authorization for this exact action/scope."}
            req.append("confirmed")
        if name in ("claims_acquire", "claims_plan", "claims_evidence_acquire_batch"):
            candidate = {"id":{"type":"string","minLength":1,"maxLength":96},
                         "domain":{"type":"string","enum":["functional","legacy","optimization","forge","acceptance"],"maxLength":12},
                         "owner":{"type":"string","minLength":1,"maxLength":96},
                         "scopeConfirmed":{"type":"boolean"},"priority":{"type":"string","enum":["P0","P1","P2","P3"],"maxLength":2},
                         "authorization":{"type":"string","enum":["confirmed","required"],"maxLength":9},
                         "continuationConfirmed":{"type":"boolean"}}
            for field, low, high, length in (("writePaths",0,CLAIM_MAX_LARGE_WRITE_PATHS,4096),("readPaths",0,CLAIM_MAX_LARGE_READ_PATHS,4096),
                    ("writeMechanisms",0,12,96),("readMechanisms",0,12,96),
                    ("writeSymbols",0,CLAIM_MAX_LARGE_WRITE_SYMBOLS,800),("readSymbols",0,6,800),("dependencies",0,12,96)):
                candidate[field]={"type":"array","minItems":low,"maxItems":high,
                                  "items":{"type":"string","minLength":1,"maxLength":length}}
            required=list(candidate)
            candidate["largeWriteScopeConfirmed"]={"type":"boolean","description":"Explicitly reviewed complete 13–32 exact write paths and anchors; absent for ordinary ≤12, never inferred from task or draft."}
            candidate["largeReadScopeConfirmed"]={"type":"boolean","description":"Independently reviewed complete 51-96 exact read paths, only with confirmed 13-32 write paths. Absent for ordinary reads; never inferred from draft."}
            candidate_schema={"type":"object","properties":candidate,"required":required,"additionalProperties":False}
            if name == "claims_plan":
                props["candidates"]={"type":"array","minItems":1,"maxItems":claims_client.MAX_PLAN_CANDIDATES,"items":candidate_schema}
                props["optimization_coordination_confirmed"]={"type":"boolean","default":False,
                    "description":"True only after coordinator actually verifies all relevant external optimization scopes are registered, cleared, or disjoint for these candidates. Not inferred from central list or user authorization to work. Default HOLDs optimization; this is advisory coordination, never acquire."}
                req.append("candidates")
            elif name=="claims_evidence_acquire_batch":
                props["candidates"]={"type":"array","minItems":2,"maxItems":12,"items":candidate_schema};req.append("candidates")
            else:
                props["candidate"]=candidate_schema
                req.append("candidate")
        elif name in ("claims_close_reserve", "claims_close_unreserve", "claims_close_release"):
            member={"type":"object","properties":{"id":{"type":"string","minLength":3,"maxLength":80},
                    "claimId":{"type":"string","minLength":32,"maxLength":32},
                    "criterionBlockSha256":{"type":"string","minLength":64,"maxLength":64},
                    "testedRepoSha":{"type":"string","minLength":40,"maxLength":64},
                    "evidenceSha256":{"type":"string","minLength":64,"maxLength":64}},
                    "required":["id","claimId","criterionBlockSha256","testedRepoSha","evidenceSha256"],"additionalProperties":False}
            members={"type":"array","minItems":1,"maxItems":12,"items":member}
            if name=="claims_close_reserve":
                props["members"]=members;req.append("members")
            else:
                fields={"status":{"type":"string","enum":["ACCEPTANCE_CLOSE_RESERVED"]},"repoSha":{"type":"string","minLength":40,"maxLength":64},
                        "repository":{"type":"string","maxLength":128},"owner":{"type":"string","maxLength":96},"members":members,
                        "writePaths":{"type":"array","minItems":2,"maxItems":4,"items":{"type":"string","maxLength":220}},
                        "receiptDigest":{"type":"string","minLength":64,"maxLength":64},"accepted":{"type":"boolean"},"executionAllowed":{"type":"boolean"}}
                required=list(fields)
                fields["recoveryNonce"]={"type":"string","minLength":32,"maxLength":32}
                props["receipt"]={"type":"object","properties":fields,"required":required,"additionalProperties":False};req.append("receipt")
        elif name == "claims_release":
            props.update(id={"type":"string","minLength":1,"maxLength":96},
                         claim_id={"type":"string","minLength":32,"maxLength":32})
            req.extend(("id","claim_id"))
    elif name in ("search_symbols", "xaml_routes", "task_context"):
        props, req = {"query": QUERY, "limit": LIMIT}, ["query"]
        if name == "xaml_routes":
            props["depth"] = {"type": "integer", "minimum": 1, "maximum": 3, "default": 3}
    elif name == "audit_docs":
        props, req = {"limit": LIMIT, "scenarios":{"type":"boolean","default":False}}, []
    elif name == "scenario_refs":
        props, req = {"task_id": {"type":"string","minLength":1,"maxLength":120},
                      "limit": {"type":"integer","minimum":1,"maximum":8,"default":8}}, ["task_id"]
    elif name == "todo_card":
        props, req = {"task_id": {"type":"string","minLength":1,"maxLength":160},
                      "task_ids":{"type":"array","minItems":1,"maxItems":5,"uniqueItems":True,
                                  "items":{"type":"string","minLength":1,"maxLength":160}},
                      "scenarios":{"type":"boolean","default":False},
                      "limit": {"type":"integer","minimum":1,"maximum":30,"default":8}}, []
    elif name == "todo_inventory":
        props, req = {"limit":{"type":"integer","minimum":1,"maximum":30,"default":12}}, []
    elif name == "todo_queue":
        props, req = {"scope":{"type":"string","minLength":1,"maxLength":7,"enum":["product","forge"],"default":"product"},
                      "mode":{"type":"string","minLength":1,"maxLength":11,
                              "enum":["development","acceptance"],"default":"development"},
                      "group":{"type":"integer","minimum":1,"maximum":99},
                      "requested_family":{"type":"string","minLength":1,"maxLength":32}}, []
    elif name in ("affected","audit_arch"):
        props, req = {"base": {"type":"string","minLength":40,"maxLength":64,
                              "description":"Full lowercase local ancestor Git SHA, not a remote, branch or ref."},
                      "limit": LIMIT}, ["base"]
    elif name == "query_batch":
        props, req = {"queries": {"type": "array", "minItems": 1, "maxItems": MAX_BATCH_ITEMS,
            "items": {"type": "object", "properties": {
                "name": {"type": "string", "enum": list(BATCH_TOOLS)},
                "arguments": {"type": "object", "description": "Arguments for the named tool, without workspace."}},
                "required": ["name", "arguments"], "additionalProperties": False}},
            "compact": {"type":"boolean","default":False,"description":"Return the same graph identity once in the outer envelope."}}, ["queries"]
    elif name == "lab_evidence":
        props, req = {"evidence_id": {"type": "string", "minLength": 1, "maxLength": 42,
                                    "description": "Exact registered forge-run ID (basename only)."}}, ["evidence_id"]
    elif name == "context_pack":
        props, req = {"task_id": QUERY, "limit": TASK_LIMIT,
                      "brief": {"type": "boolean", "default": False,
                                "description": "Omit duplicated raw rows and extra mentions; keep status, criteria and exact pointers."}}, ["task_id"]
    elif name == "source_excerpt":
        props, req = {"symbol":SYMBOL,"before":{"type":"integer","minimum":0,"maximum":20,"default":3},
                      "after":{"type":"integer","minimum":0,"maximum":40,"default":20},
                      "limit":{"type":"integer","minimum":1,"maximum":3,"default":1}}, ["symbol"]
    elif name == "find_mechanism":
        props, req = {"query": {"type": "string", "minLength": 1, "maxLength": 100}, "limit": MECHANISM_LIMIT,
                      "compact":{"type":"boolean","default":False}}, ["query"]
    else:
        props, req = {"symbol": SYMBOL, "limit": LIMIT}, ["symbol"]
    props["workspace"] = WORKSPACE
    req.append("workspace")
    schema={"type": "object", "properties": props, "required": req, "additionalProperties": False}
    if name=="todo_card":
        schema["oneOf"]=[{"required":["task_id"]},{"required":["task_ids"]}]
    result = {"name": name, "description": DESCRIPTIONS[name], "inputSchema": schema}
    if name == "scope_draft":
        result["annotations"]={"readOnlyHint":True,"destructiveHint":False,"idempotentHint":True,"openWorldHint":False}
    if name in claims_client.TOOLS:
        result["annotations"] = {"readOnlyHint": name in ("claims_status", "claims_plan"), "destructiveHint": name in ("claims_release","claims_close_unreserve","claims_close_release"), "idempotentHint": name in ("claims_status", "claims_plan"), "openWorldHint": True}
    return result


def tools(store=None):
    return [tool_spec(n) for n in DESCRIPTIONS
            if (n != "lab_evidence" or (store is not None and store.lab_evidence_root is not None))
            and (n not in {"xaml_routes", "task_context", "context_pack", "find_mechanism"} | STANDALONE_TOOLS or route_bridge.available(n))]


def _evidence_module():
    # Trusted installed module only. Never import from the queried checkout.
    installed = Path(__file__).resolve().parents[2] / "gmc-forge"
    return route_bridge._load("_gmc_forge_lab_evidence", installed / "lab_evidence" / "evidence.py")


def validate_arguments(name, args, store=None):
    if not isinstance(name, str) or name not in {x["name"] for x in tools(store)}:
        raise RpcError(-32602, "Unknown tool")
    schema = tool_spec(name)["inputSchema"]
    if isinstance(args, dict) and "workspace" not in args:
        raise ValueError("Workspace is required: supply the calling agent's actual checkout root.")
    if not isinstance(args, dict) or set(args) - schema["properties"].keys() or set(schema["required"]) - args.keys():
        raise ValueError("Invalid tool arguments; inspect tools/list for the exact schema.")
    if name=="todo_card" and ("task_id" in args)==("task_ids" in args):
        raise ValueError("Supply exactly one of task_id or task_ids.")
    for key, value in args.items():
        field = schema["properties"][key]
        if field["type"] == "string" and (type(value) is not str or not value.strip() or len(value) > field["maxLength"]):
            raise ValueError("Invalid string argument: " + key)
        if field["type"] == "integer" and (type(value) is not int or not field["minimum"] <= value <= field["maximum"]):
            raise ValueError("Integer argument outside the supported range: " + key)
        if field["type"] == "boolean" and type(value) is not bool:
            raise ValueError("Boolean argument required: " + key)
        if field["type"] == "array" and (not isinstance(value, list) or not field["minItems"] <= len(value) <= field["maxItems"]):
            raise ValueError("Array argument outside the supported range: " + key)


def _identity_fields(store, batch=False):
    fields = {"workspace": str(store.repo), "repoSha": store.data["repoSha"], **store.provenance_result()}
    if batch and "verificationMode" in fields:
        fields["verificationMode"] = "engine_batch_preflight_postflight"
    return fields


def _evidence_head(store, workspace, check, expected=None):
    """Reuse the actual clean-checkout guard, not semantic graph freshness."""
    check()
    store.verify_workspace(workspace)
    if Path(git(store.repo, "rev-parse", "--show-toplevel").strip()).resolve(strict=True) != store.repo:
        raise IndexErrorDetail("Workspace no longer names the exact checkout root.")
    head = git(store.repo, "--no-replace-objects", "rev-parse", "--verify", "HEAD^{commit}").strip()
    try:
        # Fixed installed helper; no caller-supplied module or path. It rejects
        # hidden/sparse tracked files and ignored indexed source as well as dirt.
        route_bridge._load("_gmc_forge_affected", route_bridge.AFFECTED).clean_checkout(store.repo)
    except ValueError as exc:
        raise IndexErrorDetail("Stale or dirty checkout: redacted evidence requires an exact clean HEAD.") from exc
    check()
    if (expected is not None and head != expected
            or git(store.repo, "--no-replace-objects", "rev-parse", "--verify", "HEAD^{commit}").strip() != head):
        raise IndexErrorDetail("HEAD changed while reading redacted evidence; retry explicitly.")
    return head


def _evidence_ancestry(store, module, case, head):
    # Both immutable reviewed commits must exist locally. The original build
    # is allowed at its exact HEAD even though review was recorded later; a
    # different HEAD must descend from the review, not merely share a build.
    try:
        for commit in (case.build_sha, case.accepted_at_sha):
            if (not module.SHA.fullmatch(commit) or
                    git(store.repo, "--no-replace-objects", "rev-parse", "--verify", commit + "^{commit}").strip() != commit):
                raise ValueError("Invalid reviewed commit")
        git(store.repo, "--no-replace-objects", "merge-base", "--is-ancestor", case.build_sha, case.accepted_at_sha)
        if head != case.build_sha:
            git(store.repo, "--no-replace-objects", "merge-base", "--is-ancestor", case.accepted_at_sha, head)
    except ValueError as exc:
        raise IndexErrorDetail("Evidence build/review ancestry is not verified for this local HEAD.") from exc


def _single_query(store, name, args, check, batch=False):
    if name == "lab_evidence":
        # Separate immutable redacted Git evidence from any Roslyn source
        # claims. No graph load, verifier, cached provenance, raw fixture or
        # batch access. Only the exact existing reader can return a verdict.
        head = _evidence_head(store, args["workspace"], check)
        module = _evidence_module()
        if not module.SHA.fullmatch(head):
            raise IndexErrorDetail("Verified evidence HEAD required.")
        case = module.REVIEWED_CASES.get(args["evidence_id"])
        same_workspace = case is not None and case.workspace == store.repo
        if same_workspace:
            _evidence_ancestry(store, module, case, head)
        check()
        result = module.read_evidence(store.lab_evidence_root, store.repo, head, args["evidence_id"])
        if result.get("status") != "UNKNOWN" and (
                not same_workspace or result.get("buildSha") != case.build_sha
                or result.get("verifiedRepoSha") != head
                or result.get("acceptedAtSha", result.get("reviewedAtSha")) != case.accepted_at_sha):
            raise IndexErrorDetail("Redacted evidence identity does not match the reviewed local HEAD.")
        _evidence_head(store, args["workspace"], check, expected=head)
        result = dict(result, workspace=str(store.repo), repoSha=head, verifiedRepoSha=head,
                      verificationMode="git_clean_head_preflight_postflight", graphUsed=False)
    else:
        result = store.query(name, {k: v for k, v in args.items() if k != "workspace"}, check)
        result = dict(result, **_identity_fields(store, batch))
    if len(compact(result).encode("utf-8")) > MAX_RESULT_BYTES:
        # Preserve evidence rather than silently cutting nested JSON mid-row.
        raise ValueError("Result exceeds the local context budget; narrow the query or lower the limit.")
    return result


def _batch_error(name, message, code=None):
    item = {"name": name, "isError": True, "message": str(message)[:300]}
    if code is not None:
        item["code"] = code
    return item


def _query_batch(store, args, check):
    # Reject malformed structure, arbitrary names and nested batches before
    # touching the graph. The workspace assertion belongs only to the batch.
    prepared = []
    for item in args["queries"]:
        if (not isinstance(item, dict) or set(item) != {"name", "arguments"} or
                not isinstance(item["name"], str) or not isinstance(item["arguments"], dict)):
            raise ValueError("Each batch item needs a tool name and an arguments object.")
        name, inner = item["name"], item["arguments"]
        if name not in BATCH_TOOLS or name not in {t["name"] for t in tools(store)}:
            raise RpcError(-32602, "Unknown or unsupported batch tool")
        if "workspace" in inner:
            raise ValueError("Batch items cannot specify a workspace; use the single outer assertion.")
        inner = dict(inner, workspace=args["workspace"])
        try:
            validate_arguments(name, inner, store)
            prepared.append((name, inner, None))
        except ValueError as exc:
            prepared.append((name, inner, _batch_error(name, exc)))

    results = []
    shared_identity = None
    with store.batch_snapshot(check):
        if args.get("compact",False):
            shared_identity=_identity_fields(store,batch=True)
        for name, inner, invalid in prepared:
            check()
            if invalid is not None:
                results.append(invalid)
                continue
            try:
                entry = {"name": name, "result": _single_query(store, name, inner, check, batch=True)}
            except IndexErrorDetail:
                # A verified-store refusal is not an ordinary invalid item.
                # Even a transient failure that disappears by postflight must
                # invalidate the entire batch.
                raise
            except ValueError as exc:
                # The routes module checks HEAD/provenance independently and
                # uses ValueError rather than a dedicated freshness exception.
                # Abort conservatively on observed execution failures. Known
                # schema mistakes were already handled as item errors above.
                if name in ROUTE_TOOLS:
                    raise
                entry = _batch_error(name, exc)
            except RpcError as exc:
                if name in ROUTE_TOOLS:
                    raise
                entry = _batch_error(name, exc, exc.code)
            except (OSError, KeyError, TypeError) as exc:
                message = "Local index/route data cannot be read with this schema (" + type(exc).__name__ + ")."
                if name in ROUTE_TOOLS:
                    raise IndexErrorDetail(message) from exc
                entry = _batch_error(name, message)
            if shared_identity is not None and "result" in entry:
                # _single_query appended the exact same verified envelope to each success.
                # Strip only keys whose values match; an observed discrepancy aborts the batch.
                body=entry["result"]
                if any(k not in body or body[k]!=v for k,v in shared_identity.items()):
                    raise IndexErrorDetail("Batch item identity differs from verified shared envelope.")
                entry["result"]={k:v for k,v in body.items() if k not in shared_identity}
            if len(compact(entry).encode("utf-8")) > MAX_BATCH_ITEM_BYTES:
                entry = _batch_error(name, "Batch item exceeds its 8 KiB budget; narrow the query or call it alone.")
            results.append(entry)
    # Reached only after the actual postflight and exact same graph/proof.
    check()
    identity=_identity_fields(store,batch=True)
    if shared_identity is not None and shared_identity!=identity:
        raise IndexErrorDetail("Shared graph identity changed during batch postflight.")
    result = {"snapshotValidation": "preflight_postflight", "results": results, **identity}
    if shared_identity is not None:
        result["sharedIdentityKeys"]=sorted(shared_identity)
    # Count the escaped MCP text envelope as well as raw CLI JSON.
    envelope = {"content": [{"type": "text", "text": compact(result)}]}
    if len(compact(envelope).encode("utf-8")) > MAX_BATCH_BYTES - 1024:
        raise ValueError("Batch exceeds its overall context budget; use fewer or narrower queries.")
    return result


def execute(store, name, args, check=lambda: None):
    validate_arguments(name, args, store)
    # Verify the explicit workspace once before reading any cache bytes.
    if name == "scope_draft":
        installed=Path(__file__).resolve().parents[2]/"gmc-forge"/"dispatch"
        route_bridge._load("plan",installed/"plan.py")
        module=route_bridge._load("_gmc_forge_scope_draft",installed/"scope_draft.py")
        return module.draft(store,args,check,result_limit=MAX_RESULT_BYTES-1024)
    if name in claims_client.TOOLS:
        try:
            store.verify_workspace(args["workspace"])
        except IndexErrorDetail:
            result={"status":"HOLD", "reason":"CLAIMS_WORKSPACE_MISMATCH"}
            if name=="claims_plan":result.update(planOnly=True,dispatchCount=0,proposed=[],claimsComplete=False)
            elif name=="claims_status":result["claimsComplete"]=False
            return result
        return claims_client.request(store, name, args, check, result_limit=MAX_RESULT_BYTES - 1024)
    store.verify_workspace(args["workspace"])
    if name == "query_batch":
        return _query_batch(store, args, check)
    if name in STANDALONE_TOOLS:
        # Each independently pins its compared Git snapshot. affected reuses the
        # configured store, while documentation/scenario pointers need no graph.
        check()
        if name == "audit_docs":
            result = route_bridge.invoke_doc_audit(store.repo, args.get("limit", 20),args.get("scenarios",False))
        elif name == "scenario_refs":
            result = route_bridge.invoke_scenario_refs(store.repo, args["task_id"], args.get("limit", 8))
        elif name == "todo_inventory":
            result = route_bridge.invoke_todo_inventory(store.repo,args.get("limit",12))
        elif name == "todo_queue":
            result = route_bridge.invoke_todo_queue(store.repo,{k:v for k,v in args.items() if k!="workspace"})
        elif name == "todo_card":
            result = route_bridge.invoke_todo_card(store.repo,args.get("task_id"),args.get("limit",8),args.get("task_ids"),args.get("scenarios",False))
        elif name=="affected":
            result = route_bridge.invoke_affected(store,args["base"],args.get("limit",30),check)
        else:
            result = route_bridge.invoke_arch_audit(store,args["base"],args.get("limit",30),check)
        check()
        result = dict(result, workspace=str(store.repo))
        if len(compact(result).encode("utf-8")) > MAX_RESULT_BYTES:
            raise ValueError("Result exceeds the local context budget; lower the limit.")
        return result
    return _single_query(store, name, args, check)


class RpcError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


class Cancelled(Exception):
    pass


def serve(store):
    state = "new"
    pending = {}
    lock = threading.RLock()
    pool = concurrent.futures.ThreadPoolExecutor(max_workers=1, thread_name_prefix="index-reader")

    def send(rid, **payload):
        with lock:
            sys.stdout.buffer.write((compact({"jsonrpc": "2.0", "id": rid, **payload}) + "\n").encode("utf-8"))
            sys.stdout.buffer.flush()

    def work(rid, params, event):
        def check():
            if event.is_set():
                raise Cancelled()
        try:
            check()
            try:
                result = execute(store, params.get("name"), params.get("arguments", {}), check)
                reply = {"result": {"content": [{"type": "text", "text": compact(result)}]}}
            except ValueError as exc:
                reply = {"result": {"isError": True, "content": [{"type": "text", "text": str(exc)}]}}
            except RpcError as exc:
                reply = {"error": {"code": exc.code, "message": str(exc)}}
            except (OSError, KeyError, TypeError) as exc:
                reply = {"result": {"isError": True, "content": [{"type": "text", "text":
                         "Local index/route data cannot be read with this schema (" + type(exc).__name__ + ")."}]}}
            with lock:
                if not event.is_set():
                    send(rid, **reply)
        except (Cancelled, BrokenPipeError):
            pass
        except Exception as exc:
            with lock:
                if not event.is_set():
                    send(rid, error={"code": -32603, "message": "Local query failed: " + type(exc).__name__})
        finally:
            with lock:
                pending.pop(rid, None)

    try:
        # Use a fixed read budget even for malformed clients with missing newlines.
        while True:
            raw = sys.stdin.buffer.readline(65537)
            if not raw:
                break
            if len(raw) > 65536:
                while raw and not raw.endswith(b"\n"):
                    raw = sys.stdin.buffer.readline(65537)
                send(None, error={"code": -32700, "message": "Message exceeds 64 KiB"})
                continue
            rid = None
            try:
                try:
                    msg = json.loads(raw.decode("utf-8"))
                except (ValueError, UnicodeError):
                    raise RpcError(-32700, "Invalid JSON")
                if not isinstance(msg, dict) or msg.get("jsonrpc") != "2.0" or not isinstance(msg.get("method"), str):
                    raise RpcError(-32600, "Invalid JSON-RPC request")
                method, params = msg["method"], msg.get("params", {})
                if "id" not in msg:
                    if method == "notifications/initialized" and state == "negotiated":
                        state = "ready"
                    if method == "notifications/cancelled" and isinstance(params, dict):
                        target = params.get("requestId")
                        if type(target) in (str, int):
                            with lock:
                                if target in pending:
                                    pending[target].set()
                    continue
                if type(msg["id"]) not in (str, int):
                    raise RpcError(-32600, "Invalid request ID")
                rid = msg["id"]
                if not isinstance(params, dict):
                    raise RpcError(-32602, "Expected named parameters")
                with lock:
                    if rid in pending:
                        raise RpcError(-32600, "Duplicate in-flight request ID")
                if method == "ping":
                    send(rid, result={})
                elif method == "initialize":
                    if state != "new":
                        raise RpcError(-32600, "Connection already initialized")
                    version = params.get("protocolVersion")
                    if not isinstance(version, str) or not isinstance(params.get("capabilities"), dict) or not isinstance(params.get("clientInfo"), dict):
                        raise RpcError(-32602, "Invalid initialize parameters")
                    send(rid, result={"protocolVersion": version if version in PROTOCOLS else PROTOCOLS[0],
                         "capabilities": {"tools": {"listChanged": False}},
                         "serverInfo": {"name": "gmc-dev-index", "version": "1.0"}})
                    state = "negotiated"
                elif state != "ready":
                    raise RpcError(-32600, "Initialize this connection before querying")
                elif method == "tools/list":
                    if params.get("cursor"):
                        raise RpcError(-32602, "No such tools page")
                    send(rid, result={"tools": tools(store)})
                elif method == "tools/call":
                    with lock:
                        if len(pending) >= 16:
                            raise RpcError(-32000, "Local query queue full")
                        event = pending[rid] = threading.Event()
                        pool.submit(work, rid, params, event)
                else:
                    raise RpcError(-32601, "Method not found")
            except RpcError as exc:
                send(rid, error={"code": exc.code, "message": str(exc)})
    except (KeyboardInterrupt, BrokenPipeError):
        with lock:
            for event in pending.values():
                event.set()
    finally:
        pool.shutdown(wait=True)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", required=True, help="exact local Git checkout root")
    parser.add_argument("--index", required=True, help="local engine-generated JSON file, outside repository")
    parser.add_argument("--lab-evidence-root", help="explicit approved local redacted evidence directory; no raw fixture access")
    parser.add_argument("--claims-config", help="startup-only exact enrolled private client-pin.json; no credential argument")
    parser.add_argument("--verify-cache", action="store_true",
                        help="opt in to full installed engine cache verification on each query, even at matching HEAD")
    sub = parser.add_subparsers(dest="mode")
    sub.add_parser("stdio")
    cli = sub.add_parser("query")
    cli.add_argument("tool", choices=list(DESCRIPTIONS))
    cli.add_argument("arguments", nargs="?", default="{}", help="JSON object")
    opt = parser.parse_args(argv)
    try:
        lab_root = None
        if opt.lab_evidence_root is not None:
            try:
                lab_root = _evidence_module().configured_root(opt.lab_evidence_root)
            except Exception:
                raise ValueError("Approved local redacted lab-evidence root unavailable.") from None
        store = IndexStore(opt.repo, opt.index, verify_cache=opt.verify_cache, lab_evidence_root=lab_root, claims_config=opt.claims_config)
        if opt.mode in (None, "stdio"):
            serve(store)
        else:
            arguments = json.loads(opt.arguments)
            if isinstance(arguments, dict):
                # --repo is the CLI caller's explicit pinned checkout, not a global default.
                arguments.setdefault("workspace", str(store.repo))
            result = execute(store, opt.tool, arguments)
            sys.stdout.buffer.write((compact(result) + "\n").encode("utf-8"))
    except (ValueError, OSError, RpcError) as exc:
        # Normal stdio traffic stays protocol-only; CLI consumers receive machine-readable errors.
        out = sys.stdout if opt.mode == "query" else sys.stderr
        out.buffer.write((compact({"error": str(exc)}) + "\n").encode("utf-8"))
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
