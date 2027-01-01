"""Bounded local scope draft. Never authorizes, acquires, or reads central claims."""
from __future__ import annotations

from index_store import IndexErrorDetail, compact
import plan


def hold(reason,**extra):
    return {"status":"HOLD","reason":reason,"draftOnly":True,"dispatchCount":0,**extra}


def resolve_selector(store,root,selector,allowed):
    if not isinstance(selector,dict) or set(selector) not in ({"path","name"},{"path","symbol"}):
        plan.fail("EXACT_FILE_SYMBOL_SELECTOR_REQUIRED")
    path=plan.exact_path(root,selector["path"])
    if path.casefold() not in allowed: plan.fail("SELECTOR_OUTSIDE_DECLARED_SCOPE")
    if "symbol" in selector:
        sid=plan.symbol_id(selector["symbol"])
        ids=store.exact_symbols_in_file(path,symbol=sid)
    else:
        name=selector["name"]
        if not isinstance(name,str) or not name or len(name)>256 or any(ord(c)<32 for c in name):
            plan.fail("EXACT_FILE_SYMBOL_SELECTOR_REQUIRED")
        # The verified store has the complete exact declarations, not the fuzzy
        # search_symbols page; compare C# name case-sensitively and path exactly.
        ids=store.exact_symbols_in_file(path,name=name)
    if not ids: plan.fail("SYMBOL_NOT_FOUND_IN_EXACT_FILE")
    if len(ids)!=1:
        return None,{"matches":ids[:6],"matchCount":len(ids),"matchesTruncated":len(ids)>6}
    return plan.symbol_id(ids[0]),None


def draft(store,args,check=lambda:None,*,card_reader=plan.read_task_cards,result_limit=plan.MAX_OUTPUT-1024):
    try:
        check(); root=store.repo; head=args["repo_sha"]
        if not store.verify_cache or not plan.SHA.fullmatch(str(head)) or plan.git(root,"rev-parse","--verify","HEAD").strip()!=head:
            return hold("EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
        store.verify_workspace(args["workspace"])
        row={k:args[k] for k in ("id","domain","priority","owner","writePaths","readPaths","writeMechanisms","readMechanisms","dependencies")}
        # scope() validates existing path/list/domain bounds; temporary flag is
        # internal shape validation only and is never returned as authorization.
        row.update(scopeConfirmed=True,authorization="required",continuationConfirmed=False,writeSymbols=[],readSymbols=[])
        requested=args.get("largeWriteScopeRequested",False)
        if type(requested) is not bool: return hold("LARGE_WRITE_SCOPE_REQUEST_INVALID")
        read_requested=args.get("largeReadScopeRequested",False)
        if type(read_requested) is not bool: return hold("LARGE_READ_SCOPE_REQUEST_INVALID")
        if read_requested and not requested: return hold("LARGE_READ_SCOPE_REQUIRES_LARGE_WRITE_SCOPE")
        if requested: row[plan.LARGE_SCOPE_FIELD]=True
        initial_reads=row["readPaths"]
        if isinstance(initial_reads,list) and len(initial_reads)>plan.MAX_READ_PATHS:
            if not read_requested:
                return hold("LARGE_READ_SCOPE_REQUEST_REQUIRED",declaredReadPathCount=len(initial_reads),readPathBound=plan.MAX_READ_PATHS)
            if len(initial_reads)>plan.MAX_LARGE_READ_PATHS:
                return hold("LARGE_READ_SCOPE_BOUND",declaredReadPathCount=len(initial_reads),readPathBound=plan.MAX_LARGE_READ_PATHS)
            row[plan.LARGE_READ_SCOPE_FIELD]=True  # shape validation only
        row=plan.scope(root,row,draft_shape=True)
        row.pop(plan.LARGE_READ_SCOPE_FIELD,None)  # discard temporary shape marker before proof
        wide=row.get(plan.LARGE_SCOPE_FIELD) is True
        if any(not (root/path).is_file() for path in row["readPaths"]): return hold("DECLARED_READ_FILE_NOT_FOUND")
        if row["dependencies"]: return hold("DECLARED_DEPENDENCY_REQUIRES_VERIFIED_CLEARANCE")
        card=card_reader(root,head,[row])[row["id"]]
        refusal=plan.task_gate(row,card)
        # A draft grants no continuation. Live acquire still requires confirmation.
        if refusal=="ACTIVE_TASK_OWNER_NOT_CONFIRMED" and row["domain"]=="forge" and row["id"]=="DEV-DISPATCH-15":
            refusal=plan.task_gate(dict(row,continuationConfirmed=True),card)
        if refusal: return hold(refusal)
        with store.batch_snapshot(check):
            provenance=store.provenance_result(); original=store.query("status",{},check).get("repoSha")
            if original!=head or provenance.get("verifiedRepoSha")!=head or provenance.get("indexedAtSha")!=head:
                return hold("EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
            writes={p.casefold() for p in row["writePaths"]}; allowed=writes|{p.casefold() for p in row["readPaths"]}
            for field,selector_field,paths in (("writeSymbols","writeSelectors",writes),("readSymbols","readSelectors",allowed)):
                selectors=args[selector_field]
                limit=plan.MAX_LARGE_WRITE_SYMBOLS if wide and field=="writeSymbols" else 6
                if not isinstance(selectors,list) or len(selectors)>limit: return hold("MISSING_OR_UNBOUNDED_SCOPE")
                symbols=[]
                for selector in selectors:
                    check(); sid,ambiguity=resolve_selector(store,root,selector,paths)
                    if ambiguity: return bounded(hold("AMBIGUOUS_EXACT_FILE_SYMBOL",**ambiguity),result_limit)
                    symbols.append(sid)
                row[field]=plan.bounded_list(symbols,limit,plan.symbol_id)
            if not row["writePaths"] and not row["readSymbols"]: return hold("NO_POSITIVE_SEMANTIC_SCOPE_EVIDENCE")
            if not row["writePaths"]:
                # Resolve and validate the actual R symbols before any returned
                # W0 candidate. This is still a non-authorizing DRAFT_ONLY.
                row=plan.scope(root,dict(row,scopeConfirmed=True))
            added={}; direct=set()
            declared_reads=len(row["readPaths"])
            for sid in row["writeSymbols"]:
                check(); impact=plan.direct_impact(store,sid)
                if impact is None: return hold("DIRECT_IMPACT_INCOMPLETE_OR_UNAVAILABLE")
                for path in impact:
                    path=plan.exact_path(root,path)
                    if not (root/path).is_file(): return hold("DIRECT_READ_FILE_NOT_FOUND")
                    key=path.casefold()
                    direct.add(key)
                    if key not in allowed: added.setdefault(key,path)
            required_reads=declared_reads+len(added)
            bound=plan.MAX_LARGE_READ_PATHS if wide and read_requested else plan.MAX_READ_PATHS
            counts={"declaredReadPathCount":declared_reads,"addedReadPathCount":len(added),
                    "requiredReadPathCount":required_reads,"knownDirectConsumerFiles":len(direct),"readPathBound":bound}
            if required_reads>bound:
                return hold("DIRECT_IMPACT_SCOPE_BOUND",**counts)
            # Revalidate the full union without granting any new authorization.
            row["readPaths"]=plan.bounded_list(row["readPaths"]+sorted(added.values(),key=str.casefold),
                                               bound,lambda path:plan.exact_path(root,path))
            wide_read=required_reads>plan.MAX_READ_PATHS
            evidence=plan.semantic_scope(store,row)
            if not evidence["ok"]:
                extra={"missingWritePaths":evidence["missingWritePaths"]} if evidence["reason"]=="LARGE_WRITE_FILE_WITHOUT_SYMBOL_EVIDENCE" else {}
                return bounded(hold(evidence["reason"],**extra),result_limit)
            if wide_read: evidence.update(counts)
            record=card["records"][0]; criterion=record.get("criterion",{}).get("text") or record.get("text","")
            if not isinstance(criterion,str) or not criterion.strip(): return hold("CURRENT_TASK_CRITERION_UNRESOLVED")
            evidence.update(basis=evidence.get("basis","exact indexed declarations + complete known direct file rows; not confirmed scope or complete runtime evidence"),
                            sourceRecord={"file":record["file"],"line":record["line"],"criterionExcerpt":plan.safe_excerpt(criterion)},
                            reportedStatus=card["task"].get("reportedStatus"))
        check()
        if plan.git(root,"rev-parse","--verify","HEAD").strip()!=head: return hold("STALE_DRAFT_SHA")
        row.update(scopeConfirmed=False,authorization="required",continuationConfirmed=False)
        if wide: row[plan.LARGE_SCOPE_FIELD]=False
        if wide_read: row[plan.LARGE_READ_SCOPE_FIELD]=False
        return bounded({"status":"DRAFT_ONLY","draftOnly":True,"dispatchCount":0,"repoSha":head,
                        "requiresCoordinatorReview":True,"candidate":row,"suggestedReadPaths":sorted(added.values(),key=str.casefold),
                        "evidence":evidence},result_limit)
    except plan.Refusal as exc:
        return hold(str(exc))
    except (ValueError,TypeError,KeyError,OSError,IndexErrorDetail):
        return hold("DRAFT_PROOF_UNAVAILABLE")


def bounded(result,limit):
    # Account for the escaped MCP text envelope, not just raw CLI JSON.
    if len(compact({"content":[{"type":"text","text":compact(result)}]}).encode("utf-8"))>limit:
        return hold("DRAFT_OUTPUT_BOUND")
    return result
