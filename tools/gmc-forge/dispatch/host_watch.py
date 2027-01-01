"""Opt-in host-only compatible pin advance; no claim revocation or task execution.

Automatic preparation is explicit. Only the installed engine may run.
The durable registry pin is the restart authority.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import stat
from pathlib import Path
import sqlite3
import subprocess
import threading
import time

import claims as protocol
import plan


def need(value, reason):
    if not value:
        plan.fail(reason)


REWRITE_ENV=("GIT_REPLACE_REF_BASE","GIT_GRAFT_FILE","GIT_DIR","GIT_WORK_TREE","GIT_COMMON_DIR",
             "GIT_OBJECT_DIRECTORY","GIT_ALTERNATE_OBJECT_DIRECTORIES","GIT_INDEX_FILE","GIT_NAMESPACE",
             "GIT_SHALLOW_FILE","GIT_CONFIG_PARAMETERS","GIT_CONFIG_COUNT","GIT_CONFIG")
CAS_SECONDS=4.0
POLICY_PATHS=("tools/gmc-forge/gmc.py","tools/gmc-forge/dispatch/claims.py","tools/gmc-forge/dispatch/host_watch.py",
              "tools/gmc-forge/dispatch/plan.py","tools/gmc-forge/dispatch/pairing.py","tools/gmc-forge/dispatch/dashboard.py",
              "tools/gmc-forge/dispatch/scope_draft.py","tools/dev-index/mcp/index_store.py",
              "tools/dev-index/mcp/claims_client.py","tools/dev-index/mcp/server.py","tools/dev-index/mcp/route_bridge.py",
              "tools/dev-index/routes/context_pack.py","tools/dev-index/routes/routes.py","tools/gmc-forge/index_manager/manager.py",
              "tools/gmc-forge/inventory/inventory.py","tools/local-qa/todo_queue.py","tools/gmc-forge/doc_audit/audit.py",
              "tools/gmc-forge/scenarios/reference_catalog.py","tools/gmc-forge/scenarios/scenario_refs.json",
              "tools/dev-index/engine")


def safe_environment(*, require_disabled=True):
    need(not any(k in os.environ for k in REWRITE_ENV),"WATCH_GIT_ENV_OVERRIDE_DENIED")
    if require_disabled: need(os.environ.get("GIT_NO_REPLACE_OBJECTS")=="1","WATCH_NO_REPLACE_MODE_REQUIRED")


def enable_safe_git_environment():
    # Only the explicitly opted-in host process. All card/engine subprocesses
    # inherit this, not just our own literal ls-tree and ancestry commands.
    safe_environment(require_disabled=False)
    os.environ["GIT_NO_REPLACE_OBJECTS"]="1"


def git_read(root,*args):
    return plan.git(root,"--no-replace-objects",*args)


def git_path(root,value):
    p=Path(value)
    return p if p.is_absolute() else root/p


def reject_rewrites(root,git=git_read):
    safe_environment()
    need(not git(root,"for-each-ref","--format=%(refname)","refs/replace/"),"WATCH_GIT_REPLACE_REFS_DENIED")
    graft=git_path(root,git(root,"rev-parse","--git-path","info/grafts").strip())
    common=git_path(root,git(root,"rev-parse","--git-common-dir").strip())
    need(not os.path.lexists(graft) and not os.path.lexists(common/"info"/"grafts"),"WATCH_GIT_GRAFTS_DENIED")


def clean(root, sha):
    reject_rewrites(root)
    protocol.identity(root, sha)
    need(git_read(root,"rev-parse","--verify","HEAD^{commit}").strip()==sha,"WATCH_EXACT_HEAD_UNVERIFIED")
    need(not git_read(root,"status","--porcelain=v1","-z","--untracked-files=all"),"WATCH_DIRTY_CHECKOUT")


def fast_forward(old, new):
    need(old.sha!=new.sha and old.root!=new.root,"WATCH_DISTINCT_PINS_REQUIRED")
    need(git_read(new.root,"merge-base",old.sha,new.sha).strip()==old.sha,"WATCH_NOT_FAST_FORWARD")


def runtime_policy_matches(target,installed_root=None):
    # The listener executes installed reviewed code, not target Python files.
    # Pin every coordination-critical runtime blob and engine source tree.
    root=Path(installed_root or Path(__file__).resolve().parents[3]).resolve(strict=True)
    installed=git_read(root,"rev-parse","--verify","HEAD^{commit}").strip()
    clean(root,installed);clean(target.root,target.sha)
    need(git_read(root,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD",
         "WATCH_RUNTIME_STAGED_CHECKOUT_MUST_BE_DETACHED")
    def fingerprint(repo,sha):
        raw=git_read(repo,"ls-tree","-z",sha,"--",*POLICY_PATHS)
        rows={}
        for item in raw.rstrip("\0").split("\0") if raw else []:
            need("\t" in item,"WATCH_RUNTIME_POLICY_UNVERIFIED")
            meta,path=item.split("\t",1); parts=meta.split()
            expected=("tree", "040000") if path=="tools/dev-index/engine" else ("blob", "100644")
            need(path in POLICY_PATHS and path not in rows and len(parts)==3 and parts[1]==expected[0]
                 and (parts[0]==expected[1] or (expected[0]=="blob" and parts[0]=="100755"))
                 and plan.SHA.fullmatch(parts[2]),"WATCH_RUNTIME_POLICY_UNVERIFIED")
            rows[path]=tuple(parts)
        need(set(rows)==set(POLICY_PATHS),"WATCH_RUNTIME_POLICY_UNVERIFIED")
        return rows
    need(fingerprint(root,installed)==fingerprint(target.root,target.sha),"WATCH_RUNTIME_POLICY_CHANGED_RESTART_REQUIRED")
    return True


def durable_header(db):
    """Read-only exact pin/version and, for v2, the immutable adoption proof."""
    need(db.is_file(),"CLAIMS_REGISTRY_NOT_INITIALIZED")
    conn=sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=10,isolation_level=None)
    try:
        conn.execute("BEGIN")
        return protocol.registry_header(conn,db,reason="WATCH_REGISTRY_IDENTITY_UNVERIFIED")
    finally:conn.close()


def durable_pin(db):
    return durable_header(db)[0]


def raw_rows(db):
    rows=tuple(db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id LIMIT ?",
                          (plan.MAX_CLAIMS+1,)).fetchall())
    need(len(rows)<=plan.MAX_CLAIMS, "WATCH_CLAIM_COUNT_BOUND")
    return rows


def snapshot(registry, db):
    active=registry._active(db)
    raw=raw_rows(db)
    need([r[0] for r in raw]==[c["claimId"] for c in active], "WATCH_SNAPSHOT_UNVERIFIED")
    return raw,active


def read_snapshot(registry):
    need(registry.db.is_file(), "CLAIMS_REGISTRY_NOT_INITIALIZED")
    db=sqlite3.connect(registry.db.as_uri()+"?mode=ro",uri=True,timeout=10,isolation_level=None)
    try:
        db.execute("BEGIN")
        return snapshot(registry,db)
    finally: db.close()


def read_recovery_units(registry):
    """Restart at the existing durable pin only. No rollover authorization."""
    need(registry.db.is_file(),"CLAIMS_REGISTRY_NOT_INITIALIZED")
    db=sqlite3.connect(registry.db.as_uri()+"?mode=ro",uri=True,timeout=10,isolation_level=None)
    try:
        db.execute("BEGIN")
        return registry._active_units(db)
    finally: db.close()


def recovery_members(registry):
    return [member for unit in read_recovery_units(registry) for member in protocol.unit_members(unit)]


def normalized_card(value):
    # Exact source text, paths, anchor, statuses, dependencies and block hash
    # remain authoritative. Only physical source offsets may move with an
    # unrelated committed TODO above the same card.
    if isinstance(value,dict):
        return {k:normalized_card(v) for k,v in value.items()
                if k not in {"line","indexLine","anchorLine","lastLine"}}
    if isinstance(value,list): return [normalized_card(v) for v in value]
    return value


def card_identity(card):
    return normalized_card({k:v for k,v in card.items() if k not in {"repoSha","workspace"}})


def committed_card_lines(registry,path,allowed,cache):
    need(path in allowed,"WATCH_CARD_SOURCE_PATH_UNVERIFIED")
    if path in cache:return cache[path]
    plan.exact_path(registry.root,path)
    raw=git_read(registry.root,"ls-tree","-z",registry.sha,"--",path).rstrip("\0")
    need(raw.count("\t")==1 and "\0" not in raw,"WATCH_CARD_SOURCE_BLOB_UNVERIFIED")
    meta,name=raw.split("\t",1);parts=meta.split()
    need(name==path and len(parts)==3 and parts[0] in {"100644","100755"}
         and parts[1]=="blob" and plan.SHA.fullmatch(parts[2]),"WATCH_CARD_SOURCE_BLOB_UNVERIFIED")
    size=int(git_read(registry.root,"cat-file","-s",parts[2]).strip())
    need(0<=size<=3*1024*1024,"WATCH_CARD_SOURCE_BLOB_BOUND")
    text=git_read(registry.root,"cat-file","blob",parts[2])
    need(len(text.encode("utf-8"))==size,"WATCH_CARD_SOURCE_BLOB_UNVERIFIED")
    lines=text.removeprefix("\ufeff").splitlines();cache[path]=lines
    return lines


def full_card_digest(registry,task,card,cache):
    # The normal card presentation clips raw rows/criteria. Compare complete
    # committed source lines/blocks, never a clipped JSON excerpt alone.
    from route_bridge import _load,ROUTES,CONTEXT
    _load("routes",ROUTES);cp=_load("_gmc_context_pack",CONTEXT)
    allowed=set(cp.TODOS)|{cp.ACCEPT_INDEX,*cp.ACCEPT_DOCS}
    key=cp.norm_id(task); chunks=[]
    def lines(path):return committed_card_lines(registry,path,allowed,cache)
    def locator(row):
        path=row.get("file");n=row.get("line");data=lines(path)
        need(type(n) is int and 1<=n<=len(data),"WATCH_CARD_SOURCE_LINE_UNVERIFIED")
        return path,n,data
    for row in card["records"]:
        path,n,data=locator(row);raw=data[n-1]; kind=row.get("kind")
        if kind=="exact table ID":
            headers=[];header_raw=None
            for value in data[:n-1]:
                if re.match(r"^#{1,6}\s+(.+)$",value): headers=[];header_raw=None
                cells=cp.cell_list(value)
                if not cells:headers=[];header_raw=None;continue
                canon=[cell.strip(" *").casefold() for cell in cells]
                if "id" in canon and any(h in cp.STATUS_HEADERS for h in canon):headers=canon;header_raw=value
            cells=cp.cell_list(raw)
            need(headers and header_raw is not None and headers.index("id")<len(cells)
                 and cp.cell_id(cells[headers.index("id")])==key,"WATCH_CARD_GENERIC_ROW_UNVERIFIED")
            chunks.append((path,kind,header_raw,raw))
        elif kind=="exact checklist ID":
            need(re.match(r"^\s*[-*]\s+\[([ xX])\]\s+\**(?:№\s*|#)?("+re.escape(key)+r")(?![\w.-])",raw,re.I),
                 "WATCH_CARD_GENERIC_ROW_UNVERIFIED")
            chunks.append((path,kind,raw))
        elif kind=="exact acceptance checklist ID":
            loc=row.get("acceptanceLocator",{});a=loc.get("anchorLine");b=loc.get("lastLine")
            need(loc.get("id")==task and type(a) is int and type(b) is int and 1<=a<=n<=b<=len(data),
                 "WATCH_ACCEPTANCE_BLOCK_UNVERIFIED")
            block=data[a-1:b]
            need(hashlib.sha256("\n".join(block).encode("utf-8")).hexdigest()==loc.get("criterionBlockSha256"),
                 "WATCH_ACCEPTANCE_BLOCK_UNVERIFIED")
            index_lines=lines(loc.get("indexFile"));i=loc.get("indexLine")
            need(type(i) is int and 1<=i<=len(index_lines) and loc.get("anchor") in index_lines[i-1],
                 "WATCH_ACCEPTANCE_INDEX_UNVERIFIED")
            chunks.append((path,kind,tuple(block),loc["indexFile"],index_lines[i-1]))
        else:plan.fail("WATCH_CARD_SOURCE_KIND_UNVERIFIED")
    for row in card.get("sectionDetails",[]):
        path,n,data=locator(row);chunks.append((path,"section-detail",data[n-1]))
    # Preserve the entire explicitly anchored exact-ID heading section,
    # including residual prose which the compact parser may not expose.
    if not any(r.get("kind")=="exact acceptance checklist ID" for r in card["records"]):
        exact_heading=re.compile(r"^\**"+re.escape(key)+r"(?![\w.-])",re.I)
        for path in cp.TODOS:
            data=lines(path)
            headings=[]
            for i,value in enumerate(data):
                m=re.match(r"^(#{1,6})\s+(.+)$",value)
                if m:headings.append((i,len(m.group(1)),m.group(2)))
            for j,(start,level,label) in enumerate(headings):
                if exact_heading.match(label):
                    stop=next((i for i,l,_ in headings[j+1:] if l<=level),len(data))
                    chunks.append((path,"exact-section",tuple(data[start:stop])))
    need(chunks,"WATCH_CARD_SOURCE_UNVERIFIED")
    return hashlib.sha256(json.dumps(chunks,ensure_ascii=True,separators=(",",":")).encode("ascii")).hexdigest()


def validate_cards(registry, active, read_cards=plan.read_task_cards):
    if not active: return {}
    result=read_cards(registry.root,registry.sha,active)
    need(set(result)=={c["id"] for c in active}, "WATCH_CARD_SET_UNVERIFIED")
    cache={}; identities={}
    for row in active:
        card=result[row["id"]]
        # The existing durable claim supplies continuation authority only for
        # this exact task, owner and scope. No new dispatch or priority grant.
        reported=card.get("task",{}).get("reportedPriority")
        current=dict(row,priority=reported if reported else "P3",continuationConfirmed=True)
        need(plan.task_gate(current,card) is None, "WATCH_CURRENT_TASK_NOT_REVALIDATED")
        identities[row["id"]]=(card_identity(card),full_card_digest(registry,row["id"],card,cache))
    return identities


def tree_entries(registry,paths):
    # Windows argv remains bounded and every exact path is checked, not
    # truncated. Batch ordinary Git metadata instead of 4 processes per file
    # while the central claim transaction is held.
    ordered=sorted(set(paths),key=lambda path:(path.casefold(),path))
    need(len(ordered)<=plan.MAX_CLAIMS*(plan.MAX_LARGE_WRITE_PATHS+plan.MAX_LARGE_READ_PATHS),
         "WATCH_SCOPE_PATH_COUNT_BOUND")
    result={}
    for start in range(0,len(ordered),32):
        batch=ordered[start:start+32]; allowed=set(batch)
        for path in batch: plan.exact_path(registry.root,path)
        tree=git_read(registry.root,"ls-tree","-z",registry.sha,"--",*batch)
        tracked=git_read(registry.root,"ls-files","-v","-z","--",*batch)
        need((not tree or tree.endswith("\0")) and (not tracked or tracked.endswith("\0")),
             "WATCH_SCOPE_TREE_UNVERIFIED")
        entries={}; ordinary=set()
        for raw in tree.rstrip("\0").split("\0") if tree else []:
            need("\t" in raw,"WATCH_SCOPE_TREE_UNVERIFIED")
            meta,name=raw.split("\t",1); parts=meta.split()
            need(name in allowed and name not in entries and len(parts)==3
                 and parts[0] in {"100644","100755"} and parts[1]=="blob" and plan.SHA.fullmatch(parts[2]),
                 "WATCH_SCOPE_TREE_UNVERIFIED")
            entries[name]=tuple(parts)
        for raw in tracked.rstrip("\0").split("\0") if tracked else []:
            # A clean status alone is not proof if assume-unchanged or sparse
            # skip-worktree suppresses a scoped dirty file. Require ordinary H.
            need(raw.startswith("H ") and raw[2:] in allowed and raw[2:] not in ordinary,
                 "WATCH_SCOPE_TRACKING_UNVERIFIED")
            ordinary.add(raw[2:])
        need(ordinary==entries.keys(),"WATCH_SCOPE_TRACKING_UNVERIFIED")
        for path in batch:
            actual=registry.root/path
            entry=entries.get(path)
            if entry is None:
                need(not os.path.lexists(actual),"WATCH_PROSPECTIVE_PATH_EXISTS")
            else: need(actual.is_file(),"WATCH_SCOPE_TREE_UNVERIFIED")
            result[path]=entry
    return result


def validate_grants(registry,active):
    for row in active:
        grant=registry.authorized.get(row["owner"])
        need(grant is not None and row["domain"] in grant[1], "WATCH_OWNER_GRANT_CHANGED")


def verify_graph(registry,active):
    """Current installed engine only, exact new pin, complete direct impacts."""
    store=plan.IndexStore(registry.root,registry.index,verify_cache=True)
    store.verify_workspace(str(registry.root))
    with store.batch_snapshot():
        proof=store.provenance_result()
        original=store.query("status",{}).get("repoSha")
        expected=getattr(registry,"watch_graph_sha",None)
        need(original==registry.sha and proof.get("verifiedRepoSha")==registry.sha
             and proof.get("indexedAtSha")==registry.sha and isinstance(expected,str)
             and protocol.SNAPSHOT_DIGEST.fullmatch(expected) and store.graph_digest==expected,
             "WATCH_NEW_GRAPH_NOT_EXACT")
        for row in active:
            evidence=plan.semantic_scope(store,row)
            need(evidence.get("ok") is True,"WATCH_SEMANTIC_SCOPE_NOT_REVALIDATED")
    return True


def bounded_git(deadline,root,*args):
    remaining=deadline-time.monotonic()
    need(remaining>0,"WATCH_FINAL_PROOF_BUSY")
    safe_environment()
    env=dict(os.environ,GIT_NO_LAZY_FETCH="1",GIT_OPTIONAL_LOCKS="0",GIT_TERMINAL_PROMPT="0")
    try:
        out=subprocess.run(["git","--no-optional-locks","--no-replace-objects","-C",str(root),*args],
                           stdin=subprocess.DEVNULL,capture_output=True,timeout=remaining,check=False,env=env)
    except (OSError,subprocess.TimeoutExpired):plan.fail("WATCH_FINAL_PROOF_BUSY")
    need(out.returncode==0 and time.monotonic()<=deadline,"WATCH_FINAL_PROOF_BUSY")
    return out.stdout.decode("utf-8","strict")


def file_stamp(path,limit,deadline=None):
    path=Path(path)
    need(path.is_absolute() and path.resolve(strict=True)==path and not path.is_symlink()
         and not getattr(path,"is_junction",lambda:False)(),"WATCH_PROOF_FILE_UNVERIFIED")
    def attributes(s):return (s.st_dev,s.st_ino,s.st_size,s.st_mtime_ns)
    before=path.stat(follow_symlinks=False)
    need(stat.S_ISREG(before.st_mode) and 0<=before.st_size<=limit,"WATCH_PROOF_FILE_BOUND")
    h=hashlib.sha256();count=0
    with path.open("rb") as stream:
        need(attributes(os.fstat(stream.fileno()))==attributes(before),"WATCH_PROOF_FILE_CHANGED")
        while chunk:=stream.read(1024*1024):
            count+=len(chunk); h.update(chunk)
            need(count<=limit,"WATCH_PROOF_FILE_BOUND")
            if deadline is not None:need(time.monotonic()<=deadline,"WATCH_FINAL_PROOF_BUSY")
        need(attributes(os.fstat(stream.fileno()))==attributes(before),"WATCH_PROOF_FILE_CHANGED")
    need(count==before.st_size and attributes(path.stat(follow_symlinks=False))==attributes(before),"WATCH_PROOF_FILE_CHANGED")
    return (str(path),attributes(before),h.hexdigest())


def proof_stamps(old,new,git=git_read,deadline=None):
    # Git index bytes catch assume-unchanged/sparse flags added after proof;
    # graph and proof bytes are content hashed, not merely timestamps.
    indexes=[]
    for r in (old,new):
        path=git_path(r.root,git(r.root,"rev-parse","--git-path","index").strip()).resolve(strict=True)
        indexes.append(file_stamp(path,32*1024*1024,deadline))
    graph=file_stamp(new.index,512*1024*1024,deadline)
    proof=file_stamp(Path(str(new.index)+".proof.json"),8*1024*1024,deadline)
    need(graph[-1]==getattr(new,"watch_graph_sha",None),"WATCH_NEW_GRAPH_ARTIFACT_CHANGED")
    return (*indexes,graph,proof)


def final_clean(registry,origin,git):
    root=registry.root
    reject_rewrites(root,git)
    need(Path(git(root,"rev-parse","--show-toplevel").strip()).resolve(strict=True)==root
         and git(root,"rev-parse","--verify","HEAD^{commit}").strip()==registry.sha
         and git(root,"config","--get","remote.origin.url").strip()==origin,"WATCH_FINAL_IDENTITY_CHANGED")
    need(git(root,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD","WATCH_STAGED_CHECKOUT_MUST_BE_DETACHED")
    need(not git(root,"status","--porcelain=v1","-z","--untracked-files=all"),"WATCH_DIRTY_CHECKOUT")


def prove_compatibility(old,new,active,published,*,read_cards=plan.read_task_cards,graph_check=verify_graph,
                        policy_check=runtime_policy_matches):
    clean(old.root,old.sha); clean(new.root,new.sha); fast_forward(old,new)
    need(all(git_read(r.root,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD" for r in (old,new)),
         "WATCH_STAGED_CHECKOUT_MUST_BE_DETACHED")
    need(old.db==new.db and old.authorized==new.authorized,"WATCH_REGISTRY_OR_GRANTS_CHANGED")
    need(policy_check(new) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
    origins=tuple(git_read(r.root,"config","--get","remote.origin.url").strip() for r in (old,new))
    stamp=proof_stamps(old,new)
    validate_grants(old,active); validate_grants(new,active)
    old_cards=validate_cards(old,active,read_cards); new_cards=validate_cards(new,active,read_cards)
    moved=[]
    for row in active:
        need(old_cards[row["id"]]==new_cards[row["id"]],"WATCH_TASK_CARD_CHANGED")
        checked=plan.scope(new.root,row,claim=True)
        need(dict(checked,scopeConfirmed=True,claimId=row["claimId"],repoSha=old.sha)==row,"WATCH_SCOPE_NORMALIZATION_CHANGED")
        need(not any(plan.conflict(checked,prior) for prior in moved),"WATCH_SCOPE_CONFLICT")
        moved.append(checked)
    paths={path for row in active for path in row["writePaths"]+row["readPaths"]}
    previous=tree_entries(old,paths); following=tree_entries(new,paths)
    need(previous==following,"WATCH_CLAIMED_BLOB_OR_MODE_CHANGED")
    need(all(previous[path] is not None for row in active for path in row["readPaths"]),"WATCH_DECLARED_READ_BLOB_MISSING")
    need(graph_check(new,active) is True,"WATCH_NEW_GRAPH_NOT_VERIFIED")
    clean(old.root,old.sha);clean(new.root,new.sha)
    need(proof_stamps(old,new)==stamp,"WATCH_PROOF_ARTIFACT_CHANGED")
    need(policy_check(new) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
    # Expensive graph/card/remote reads finish before the SQLite write lock.
    need(published()==new.sha,"WATCH_PUBLISHED_MAIN_CHANGED")
    return stamp,origins,time.monotonic()


def candidate_ancestry_absence(old,new,attempt):
    """Bounded proof of absence from the actual FF remote history, never a guess.

    An older attempt has no independently hashed direct parent. A shallow
    boundary inside OLD..NEW could conceal a candidate, so refuse that range.
    A shallow boundary already reachable from OLD is excluded and cannot conceal
    a direct child of OLD in the newly published range.
    """
    need(set(attempt)==protocol.CLOSE_ATTEMPT_V2_FIELDS and attempt["candidateParent"]==old.sha,
         "WATCH_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
    candidate=attempt["candidateSha"]
    deadline=time.monotonic()+10.0
    def git(*args):return bounded_git(deadline,new.root,*args)
    def shallow_snapshot():
        flag=git("rev-parse","--is-shallow-repository").strip()
        need(flag in ("true","false"),"WATCH_CLOSE_ANCESTRY_SHALLOW_UNVERIFIED")
        common=physical_directory(Path(git("rev-parse","--path-format=absolute","--git-common-dir").strip()))
        path=Path(git("rev-parse","--path-format=absolute","--git-path","shallow").strip())
        need(path.is_absolute() and path==common/"shallow" and path.resolve(strict=False)==path,
             "WATCH_CLOSE_ANCESTRY_SHALLOW_UNVERIFIED")
        if flag=="false":
            need(not os.path.lexists(path),"WATCH_CLOSE_ANCESTRY_SHALLOW_UNVERIFIED")
            return (),None
        stamp=file_stamp(path,256*1024,deadline)
        raw=path.read_bytes()
        need(hashlib.sha256(raw).hexdigest()==stamp[-1],"WATCH_CLOSE_ANCESTRY_SHALLOW_CHANGED")
        try:boundaries=tuple(raw.decode("ascii").splitlines())
        except UnicodeError:plan.fail("WATCH_CLOSE_ANCESTRY_SHALLOW_UNVERIFIED")
        need(boundaries and len(set(boundaries))==len(boundaries) and all(plan.SHA.fullmatch(x) and len(x)==len(old.sha) for x in boundaries),
             "WATCH_CLOSE_ANCESTRY_SHALLOW_UNVERIFIED")
        return boundaries,stamp
    need(git("merge-base",old.sha,new.sha).strip()==old.sha,"WATCH_NOT_FAST_FORWARD")
    before=shallow_snapshot()
    commits=git("rev-list","--max-count=4097",old.sha+".."+new.sha).splitlines()
    need(0<len(commits)<=4096 and len(set(commits))==len(commits) and new.sha in commits and old.sha not in commits
         and all(plan.SHA.fullmatch(x) and len(x)==len(old.sha) for x in commits),"WATCH_CLOSE_ANCESTRY_RANGE_UNVERIFIED")
    need(shallow_snapshot()==before,"WATCH_CLOSE_ANCESTRY_SHALLOW_CHANGED")
    need(candidate not in commits,"WATCH_CLOSE_ATTEMPT_CANDIDATE_PUBLISHED_RECONCILE_REQUIRED")
    need(not set(before[0])&set(commits),"WATCH_CLOSE_ANCESTRY_SHALLOW_AMBIGUOUS")
    return {"candidateSha":candidate,"candidateParent":old.sha,"candidateTree":attempt["candidateTree"],
            "commitProofSha256":attempt["commitProofSha256"],"publishedRepoSha":new.sha,"candidateAbsent":True,
            "rangeCount":len(commits),"rangeSha256":protocol.value_digest(sorted(commits)),
            "shallowBoundaryCount":len(before[0]),"shallowBoundariesSha256":protocol.value_digest(sorted(before[0]))}


def recover_stale_close(old,new,published,before,active,*,policy_check=runtime_policy_matches):
    """Restore only a proven abandoned opt-in short publication lock.

    Legacy or unknown attempts never become 'no push' by elapsed time. Only a
    durable no-attempt record or verified absent direct candidate may demote.
    Existing native evidence leases and every unrelated row survive byte-for-byte.
    """
    promoted=[row for row in active if plan.CLOSE_PUBLICATION in row["writeMechanisms"]]
    if not promoted:return None
    need(len(promoted)==1,"WATCH_CLOSE_RECOVERY_PROMOTION_AMBIGUOUS")
    lead=promoted[0];cid=lead["claimId"]
    markers=[x[len(plan.CLOSE_BATCH_PREFIX):] for x in lead["readMechanisms"] if x.startswith(plan.CLOSE_BATCH_PREFIX)]
    need(len(markers)==1,"WATCH_CLOSE_RECOVERY_MARKER_INVALID");digest=markers[0]
    db=old.connect()
    try:
        db.execute("BEGIN")
        need(raw_rows(db)==before,"WATCH_CLAIMS_CHANGED_RETRY_LATER")
        record=protocol.close_event(db,digest,"reserve")
        if record is None:return None  # legacy: never infer a recovery protocol
        receipt=protocol.verify_close_receipt(record["receipt"],lead["owner"])
        need(receipt["receiptDigest"]==digest and receipt["repoSha"]==old.sha,"WATCH_CLOSE_RECOVERY_PIN_CHANGED")
        rows=protocol.close_evidence_rows(active,lead["owner"],receipt["members"],receipt=receipt)
        need(rows[0]["claimId"]==cid,"WATCH_CLOSE_RECOVERY_LEAD_CHANGED")
        original,attempt=protocol.close_recovery_record(old.root,db,receipt,rows,before)
        recorded_attempt=attempt
    finally:db.close()
    clean(old.root,old.sha);clean(new.root,new.sha);fast_forward(old,new)
    need(old.sha!=new.sha and policy_check(new) is True and published()==new.sha,"WATCH_CLOSE_RECOVERY_BASE_NOT_ADVANCED")
    ancestry=None if recorded_attempt is None else candidate_ancestry_absence(old,new,recorded_attempt)
    # Verify all exact canonical members still exist and their evidence source is
    # unchanged. Do not recover a vanished/modified/possibly accepted criterion.
    protocol.close_document_plan(new.root,new.sha,receipt["members"])
    for member,row in zip(receipt["members"],rows):protocol.close_source_parity(new.root,new.sha,member,row)
    need(published()==new.sha,"WATCH_PUBLISHED_MAIN_CHANGED")
    db=old.connect()
    try:
        db.execute("PRAGMA busy_timeout=250")
        try:db.execute("BEGIN IMMEDIATE")
        except sqlite3.OperationalError:plan.fail("WATCH_REGISTRY_BUSY_RETRY_LATER")
        current_raw,current_active=snapshot(old,db)
        need(current_raw==before and current_active==active,"WATCH_CLAIMS_CHANGED_RETRY_LATER")
        current,attempt=protocol.close_recovery_record(old.root,db,receipt,rows,before)
        need(current==original and attempt==recorded_attempt,"WATCH_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
        need(db.execute("UPDATE claims SET payload=? WHERE claim_id=? AND payload=?",(original,cid,dict(before)[cid])).rowcount==1,"WATCH_CLOSE_RECOVERY_SCOPE_CHANGED")
        expected=tuple((key,original if key==cid else payload) for key,payload in before)
        need(raw_rows(db)==expected,"WATCH_CLOSE_RECOVERY_UNRELATED_SCOPE_CHANGED")
        old._active(db)
        result={"status":"ACCEPTANCE_CLOSE_RECOVERED_NO_ATTEMPT" if ancestry is None else "ACCEPTANCE_CLOSE_RECOVERED_CANDIDATE_ABSENT","repoSha":old.sha,"publishedRepoSha":new.sha,
                "owner":lead["owner"],"id":lead["id"],"claimId":cid,"receiptDigest":digest,
                "previousRowsSha256":protocol.raw_scope_digest(before),"restoredRowsSha256":protocol.raw_scope_digest(expected),
                "attemptRecorded":recorded_attempt is not None,"evidenceRetained":True,"accepted":False,"executionAllowed":False}
        if ancestry is not None:result["candidateAncestry"]=ancestry
        protocol.append_close_event(db,digest,"terminal",result)
        db.commit();return result
    except BaseException:
        db.rollback();raise
    finally:db.close()


def compatible_rollover(old,new,published,*,read_cards=plan.read_task_cards,graph_check=verify_graph,
                        policy_check=runtime_policy_matches):
    """Immutable proof outside lock, short exact CAS, byte-identical scope rows."""
    need(old.db==new.db and old.authorized==new.authorized,"WATCH_REGISTRY_OR_GRANTS_CHANGED")
    clean(old.root,old.sha); clean(new.root,new.sha); fast_forward(old,new)
    need(published()==new.sha,"WATCH_PUBLISHED_MAIN_CHANGED")
    before,active=read_snapshot(old)
    recovered_close=recover_stale_close(old,new,published,before,active,policy_check=policy_check)
    if recovered_close is not None:before,active=read_snapshot(old)
    stamp,origins,observed=prove_compatibility(old,new,active,published,read_cards=read_cards,
                                              graph_check=graph_check,policy_check=policy_check)
    # Strictly bounded lock acquisition and final checks. New acquire/release
    # can complete during the (potentially slow) graph proof; any resulting
    # different raw claim set refuses this CAS instead of replaying the proof.
    deadline=observed+CAS_SECONDS
    db=old.connect()
    try:
        db.execute("PRAGMA busy_timeout=250")
        try:db.execute("BEGIN IMMEDIATE")
        except sqlite3.OperationalError:plan.fail("WATCH_REGISTRY_BUSY_RETRY_LATER")
        _,version=protocol.registry_header(db,old.db,old.sha,"WATCH_CLAIMS_CHANGED_RETRY_LATER")
        need(raw_rows(db)==before,"WATCH_CLAIMS_CHANGED_RETRY_LATER")
        bounded=lambda root,*args:bounded_git(deadline,root,*args)
        final_clean(old,origins[0],bounded);final_clean(new,origins[1],bounded)
        need(proof_stamps(old,new,git=bounded,deadline=deadline)==stamp,"WATCH_PROOF_ARTIFACT_CHANGED")
        need(time.monotonic()<=deadline,"WATCH_FINAL_PROOF_BUSY")
        updated=db.execute("UPDATE registry SET sha=? WHERE singleton=1 AND repo=? AND sha=? AND version=?",
                           (new.sha,protocol.REPO_ID,old.sha,version))
        need(updated.rowcount==1,"WATCH_REGISTRY_PIN_CHANGED")
        need(protocol.registry_header(db,old.db,new.sha,"WATCH_DURABLE_SCOPE_CHANGED")[1]==version
             and raw_rows(db)==before,"WATCH_DURABLE_SCOPE_CHANGED")
        need(time.monotonic()<=deadline,"WATCH_FINAL_PROOF_BUSY")
        db.commit()
        digest=hashlib.sha256(json.dumps(before,ensure_ascii=True,separators=(",",":")).encode("ascii")).hexdigest()
        result={"status":"COMPATIBLE_ROLLED_OVER","previousRepoSha":old.sha,"repoSha":new.sha,
                "claimCount":len(before),"scopeRowsSha256":digest,"claimRowsPreserved":True}
        if recovered_close is not None:result["recoveredClose"]=recovered_close
        return result
    except BaseException:
        db.rollback(); raise
    finally: db.close()


PUBLICATION_INDEX="docs/S1_ACCEPTANCE.md"
PUBLICATION_DOCS=(PUBLICATION_INDEX,*sorted(plan.ACCEPTANCE_DETAILS))
PUBLICATION_DOC_LIMIT=3*1024*1024
PUBLICATION_CAS_SECONDS=10.0


def publication_blob(registry,path):
    """Literal committed bytes and mode, not the current worktree or diff rendering."""
    need(path in PUBLICATION_DOCS,"GROUP_PUBLICATION_DOCUMENT_SCOPE")
    plan.exact_path(registry.root,path)
    raw=git_read(registry.root,"--literal-pathspecs","ls-tree","-z",registry.sha,"--",path)
    need(raw.endswith("\0") and raw.count("\0")==1 and raw.count("\t")==1,"GROUP_PUBLICATION_BLOB_UNVERIFIED")
    meta,name=raw[:-1].split("\t");parts=meta.split()
    need(name==path and len(parts)==3 and parts[0] in ("100644","100755") and parts[1]=="blob"
         and plan.SHA.fullmatch(parts[2]),"GROUP_PUBLICATION_BLOB_UNVERIFIED")
    size=int(git_read(registry.root,"cat-file","-s",parts[2]).strip())
    need(0<=size<=PUBLICATION_DOC_LIMIT,"GROUP_PUBLICATION_BLOB_BOUND")
    blob=subprocess.check_output(["git","-C",str(registry.root),"--no-replace-objects","cat-file","blob",parts[2]],
                                 stderr=subprocess.PIPE,timeout=10)
    need(len(blob)==size,"GROUP_PUBLICATION_BLOB_UNVERIFIED")
    return parts[0],blob


def publication_lines(blob):
    bom=b"\xef\xbb\xbf" if blob.startswith(b"\xef\xbb\xbf") else b""
    body=blob[len(bom):]
    physical=body.splitlines(keepends=True)
    parsed=body.decode("utf-8").splitlines()
    # Do not silently normalize a Unicode separator, CRLF or BOM when making
    # a byte-level proof. Preserve every nonselected byte.
    need(len(physical)==len(parsed) and all(line.decode("utf-8").rstrip("\r\n")==text
             for line,text in zip(physical,parsed)),"GROUP_PUBLICATION_LINE_ENCODING_UNVERIFIED")
    return bom,physical,parsed


def publication_locators(data):
    from route_bridge import _load,ROUTES,CONTEXT
    _load("routes",ROUTES)
    parser=_load("_gmc_context_pack",CONTEXT)
    locators,issues,anchors=parser.acceptance_locators(data[PUBLICATION_INDEX],data)
    need(len({r["id"] for r in locators})==len(locators),"GROUP_PUBLICATION_DUPLICATE_LOCATOR")
    return {r["id"]:r for r in locators},issues,anchors


def publication_block_digest(locator,lines):
    return hashlib.sha256("\n".join(lines[locator["anchorLine"]-1:locator["lastLine"]]).encode("utf-8")).hexdigest()


def prove_group_document_removal(old,new,unit):
    """First narrow policy: one direct commit and exact document-only deletions."""
    clean(old.root,old.sha);clean(new.root,new.sha);fast_forward(old,new)
    parents=git_read(new.root,"rev-list","--parents","-n","1",new.sha).split()
    need(parents==[new.sha,old.sha],"GROUP_PUBLICATION_ONE_DIRECT_COMMIT_REQUIRED")
    tree=git_read(new.root,"rev-parse","--verify",new.sha+"^{tree}").strip()
    need(plan.SHA.fullmatch(tree),"GROUP_PUBLICATION_TARGET_TREE_UNVERIFIED")
    old_blobs={path:publication_blob(old,path) for path in PUBLICATION_DOCS}
    new_blobs={path:publication_blob(new,path) for path in PUBLICATION_DOCS}
    need(all(old_blobs[path][0]==new_blobs[path][0] for path in PUBLICATION_DOCS),"GROUP_PUBLICATION_DOCUMENT_MODE_CHANGED")
    before={path:publication_lines(value[1]) for path,value in old_blobs.items()}
    after={path:publication_lines(value[1]) for path,value in new_blobs.items()}
    old_text={path:v[2] for path,v in before.items()};new_text={path:v[2] for path,v in after.items()}
    old_loc,old_issues,old_anchors=publication_locators(old_text)
    new_loc,new_issues,new_anchors=publication_locators(new_text)
    ids={m["candidate"]["id"] for m in unit["members"]}
    def issue_identity(issues):
        return sorted(protocol.exact_json({k:v for k,v in row.items() if k!="line"}) for row in issues)
    need(set(new_loc)==set(old_loc)-ids and ids<=set(old_loc) and new_anchors==old_anchors-ids
         and issue_identity(old_issues)==issue_identity(new_issues),"GROUP_PUBLICATION_CANONICAL_SET_CHANGED")
    removed={path:set() for path in PUBLICATION_DOCS}
    reviewed=[]
    for member in unit["members"]:
        ident=member["candidate"]["id"];loc=old_loc[ident]
        detail=member["detailFile"];locator=member["locator"];lines=old_text[detail]
        need(loc["file"]==detail and loc["checkbox"]=="unchecked" and len(loc["checks"])==1
             and locator["id"]==ident and locator["indexFile"]==PUBLICATION_INDEX
             and all(locator[k]==loc[k] for k in ("indexLine","anchor","anchorLine","lastLine"))
             and locator["checklistCount"]==1 and publication_block_digest(loc,lines)==locator["criterionBlockSha256"],
             "GROUP_PUBLICATION_MEMBER_LOCATOR_CHANGED")
        # The first policy is deliberately limited to a literal anchor,
        # one unchecked checklist and blanks. Indentation does not prove
        # that trailing narrative or a nested step belongs to this task.
        a,z,line=loc["anchorLine"],loc["lastLine"],loc["line"]
        block=lines[a-1:z]
        need(a<line<=z and block[0].strip()==f'<a id="{loc["anchor"]}"></a>'
             and all(not x.strip() for x in lines[a:line-1]),"GROUP_PUBLICATION_AMBIGUOUS_BLOCK")
        need(all(not text.strip() for text in lines[line:z]),"GROUP_PUBLICATION_AMBIGUOUS_BLOCK")
        # The group may close only documents explicitly reserved for this
        # member and the group union, never borrow another member's W scope.
        need({PUBLICATION_INDEX,detail}<=set(member["candidate"]["writePaths"])
             and {PUBLICATION_INDEX,detail}<=set(unit["unionScope"]["writePaths"]),"GROUP_PUBLICATION_DOCUMENT_SCOPE")
        span=set(range(a,z+1));idx=loc["indexLine"]
        need(not (removed[detail]&span) and idx not in removed[PUBLICATION_INDEX],"GROUP_PUBLICATION_OVERLAPPING_REMOVAL")
        removed[detail].update(span);removed[PUBLICATION_INDEX].add(idx)
        reviewed.append({"id":ident,"criterionBlockSha256":locator["criterionBlockSha256"],"detailFile":detail,
                         "indexLine":idx,"anchorLine":a,"lastLine":z})
    for path in PUBLICATION_DOCS:
        bom,physical,_=before[path]
        expected=bom+b"".join(line for i,line in enumerate(physical,1) if i not in removed[path])
        need(new_blobs[path][1]==expected,"GROUP_PUBLICATION_UNRELATED_DOCUMENT_BYTES_CHANGED")
    for ident,row in new_loc.items():
        prior=old_loc[ident]
        need(row["file"]==prior["file"] and row["label"]==prior["label"] and row["anchor"]==prior["anchor"]
             and row["checkbox"]==prior["checkbox"] and publication_block_digest(row,new_text[row["file"]])
                 ==publication_block_digest(prior,old_text[prior["file"]]),"GROUP_PUBLICATION_NONMEMBER_CHANGED")
    changes=git_read(new.root,"diff-tree","--no-commit-id","--name-only","--no-renames","-r","-z",old.sha,new.sha)
    changed={p for p in changes.split("\0") if p}
    need(changes.endswith("\0") and changed=={p for p in PUBLICATION_DOCS if removed[p]},
         "GROUP_PUBLICATION_NOT_DOCUMENT_ONLY")
    return {"oldRepoSha":old.sha,"targetRepoSha":new.sha,"targetTree":tree,"members":reviewed,
            "changedDocs":sorted(changed),"oldDocDigests":{p:hashlib.sha256(v[1]).hexdigest() for p,v in old_blobs.items()},
            "newDocDigests":{p:hashlib.sha256(v[1]).hexdigest() for p,v in new_blobs.items()}}


PUBLICATION_APPROVAL_FIELDS={"schemaVersion","authorizationId","authorizationKind","repository","repoSha","owner",
                             "groupClaimId","receiptDigest","targetRepoSha","targetTree","memberEvidence"}
PUBLICATION_ARTIFACT_FIELDS={"schemaVersion","authorizationId","repository","id","groupClaimId","receiptDigest",
                             "criterionBlockSha256","testedRepoSha","testedTree","outcome","checks"}


def reviewed_publication_approval(old,new,unit,approval_path,*,deadline=None):
    """Host-private reviewed artifact admission plus physical raw witnesses."""
    import pairing
    from claims_client import private_verifier,ClientRefusal
    path=protocol.outside_repo(approval_path,old.root,secret=True)
    need(path.parent==old.db.parent,"GROUP_PUBLICATION_PRIVATE_REVIEW_DIRECTORY_REQUIRED")
    try:
        folder=physical_directory(path.parent)
        verify=private_verifier(folder,old.root,pairing)
        verify(folder,directory=True)
        folder_identity=host_file_identity(folder,directory=True)
    except ClientRefusal:plan.fail("GROUP_PUBLICATION_REVIEW_FILE_NOT_PRIVATE")
    stamps=[]
    def read_private(file):
        file=protocol.outside_repo(file,old.root,secret=True)
        need(file.parent==old.db.parent,"GROUP_PUBLICATION_PRIVATE_REVIEW_DIRECTORY_REQUIRED")
        try:
            data,stamp=reviewed_host_file(file,verify,deadline=deadline)
            verify(folder,directory=True)
            need(host_file_identity(folder,directory=True)==folder_identity,
                 "GROUP_PUBLICATION_REVIEW_DIRECTORY_CHANGED")
        except ClientRefusal:plan.fail("GROUP_PUBLICATION_REVIEW_FILE_NOT_PRIVATE")
        stamps.append(stamp)
        return protocol.read_json(data),stamp[-1]
    approval,approval_digest=read_private(path)
    git=git_read if deadline is None else lambda root,*args:bounded_git(deadline,root,*args)
    need(set(approval)==PUBLICATION_APPROVAL_FIELDS and type(approval["schemaVersion"]) is int and approval["schemaVersion"]==1
         and approval["authorizationKind"]=="host_reviewed_group_acceptance"
         and isinstance(approval["authorizationId"],str) and protocol.HOST_APPROVAL_ID.fullmatch(approval["authorizationId"])
         and approval["repository"]==protocol.REPO_ID and approval["repoSha"]==old.sha
         and approval["owner"]==unit["owner"] and approval["groupClaimId"]==unit["groupClaimId"]
         and approval["receiptDigest"]==unit["receiptDigest"] and approval["targetRepoSha"]==new.sha
         and approval["targetTree"]==git(new.root,"rev-parse","--verify",new.sha+"^{tree}").strip(),
         "GROUP_PUBLICATION_REVIEW_UNVERIFIED")
    inputs=approval["memberEvidence"];members=unit["members"]
    need(isinstance(inputs,list) and len(inputs)==len(members),"GROUP_PUBLICATION_MEMBER_EVIDENCE_INCOMPLETE")
    evidence=[];used=set()
    for item,member in zip(inputs,members):
        ident=member["candidate"]["id"];criterion=member["locator"]["criterionBlockSha256"]
        need(isinstance(item,dict) and set(item)=={"id","criterionBlockSha256","evidenceFile","evidenceSha256"}
             and item["id"]==ident and item["criterionBlockSha256"]==criterion
             and isinstance(item["evidenceFile"],str) and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,100}[.]json",item["evidenceFile"])
             and item["evidenceFile"].casefold() not in used
             and isinstance(item["evidenceSha256"],str) and protocol.SNAPSHOT_DIGEST.fullmatch(item["evidenceSha256"]),
             "GROUP_PUBLICATION_MEMBER_EVIDENCE_UNVERIFIED")
        used.add(item["evidenceFile"].casefold())
        artifact,digest=read_private(old.db.parent/item["evidenceFile"])
        need(digest==item["evidenceSha256"] and set(artifact)==PUBLICATION_ARTIFACT_FIELDS
             and type(artifact["schemaVersion"]) is int and artifact["schemaVersion"]==1
             and artifact["authorizationId"]==approval["authorizationId"] and artifact["repository"]==protocol.REPO_ID
             and artifact["id"]==ident and artifact["groupClaimId"]==unit["groupClaimId"] and artifact["receiptDigest"]==unit["receiptDigest"]
             and artifact["criterionBlockSha256"]==criterion and artifact["testedRepoSha"]==new.sha
             and artifact["testedTree"]==approval["targetTree"] and artifact["outcome"]=="PASS",
             "GROUP_PUBLICATION_MEMBER_EVIDENCE_UNVERIFIED")
        checks=artifact["checks"]
        need(isinstance(checks,list) and 1<=len(checks)<=24 and all(isinstance(check,dict) and set(check)=={"name","outcome","witness"}
             and isinstance(check["name"],str) and 0<len(check["name"])<=160 and check["outcome"]=="PASS"
             and isinstance(check["witness"],str) and 0<len(check["witness"].strip())<=4096 for check in checks),
             "GROUP_PUBLICATION_MEMBER_EVIDENCE_UNVERIFIED")
        need(len({c["name"] for c in checks})==len(checks),"GROUP_PUBLICATION_MEMBER_EVIDENCE_UNVERIFIED")
        evidence.append({"id":ident,"criterionBlockSha256":criterion,"evidenceSha256":digest})
    try:
        verify(folder,directory=True)
        need(host_file_identity(folder,directory=True)==folder_identity,"GROUP_PUBLICATION_REVIEW_DIRECTORY_CHANGED")
        # No artifact can change while a later member is being parsed.
        for saved in stamps:
            file=Path(saved[0]);verify(file)
            need(file_stamp(file,protocol.REQUEST_LIMIT,deadline)==saved,"GROUP_PUBLICATION_REVIEW_CHANGED")
            verify(file)
        verify(folder,directory=True)
        need(host_file_identity(folder,directory=True)==folder_identity,"GROUP_PUBLICATION_REVIEW_DIRECTORY_CHANGED")
    except ClientRefusal:plan.fail("GROUP_PUBLICATION_REVIEW_FILE_NOT_PRIVATE")
    return ({"authorizationId":approval["authorizationId"],"approvalDigest":approval_digest,
             "memberEvidence":evidence,"targetTree":approval["targetTree"]},
            (folder_identity,tuple(stamps)))


def publication_state(registry):
    db=registry.connect()
    try:
        db.execute("BEGIN")
        units=registry._active_units(db)
        need(protocol.publication_schema(db),"GROUP_PUBLICATION_GENERATION_NOT_INITIALIZED")
        return registry._registry_rows(db),units,protocol.pending_publication(db),protocol.publication_generation(db)
    finally:db.close()


def publication_unit(units):
    groups=[unit for unit in units if unit["kind"]==protocol.GROUP_KIND]
    need(len(groups)==1,"GROUP_PUBLICATION_ONE_GROUP_REQUIRED")
    return groups[0],[u["claim"] for u in units if u["kind"]=="ordinary"]


def group_publication_proof(old,new,unit,survivors,*,graph_check=verify_graph,policy_check=runtime_policy_matches):
    """One exact target; preserve every surviving ordinary scope/card."""
    clean(old.root,old.sha);clean(new.root,new.sha);fast_forward(old,new)
    need(old.db==new.db and old.authorized==new.authorized,"WATCH_REGISTRY_OR_GRANTS_CHANGED")
    need(policy_check(new) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
    origins=tuple(git_read(r.root,"config","--get","remote.origin.url").strip() for r in (old,new))
    need(origins[0]==origins[1],"GROUP_PUBLICATION_ORIGIN_CHANGED")
    stamp=proof_stamps(old,new)
    validate_grants(old,survivors+protocol.unit_members(unit));validate_grants(new,survivors)
    need(validate_cards(old,survivors)==validate_cards(new,survivors),"WATCH_TASK_CARD_CHANGED")
    paths={p for row in survivors for p in row["writePaths"]+row["readPaths"]}
    need(tree_entries(old,paths)==tree_entries(new,paths),"WATCH_CLAIMED_BLOB_OR_MODE_CHANGED")
    for row in survivors:
        checked=plan.scope(new.root,row,claim=True)
        need(dict(checked,scopeConfirmed=True,claimId=row["claimId"],repoSha=old.sha)==row,"WATCH_SCOPE_NORMALIZATION_CHANGED")
    docs=prove_group_document_removal(old,new,unit)
    need(graph_check(new,survivors) is True,"WATCH_NEW_GRAPH_NOT_VERIFIED")
    clean(old.root,old.sha);clean(new.root,new.sha)
    need(proof_stamps(old,new)==stamp and policy_check(new) is True,"WATCH_PROOF_ARTIFACT_CHANGED")
    return docs,origins,stamp,time.monotonic()


def publication_remote(old,published=None,deadline=None):
    if deadline is not None:need(time.monotonic()<deadline,"GROUP_PUBLICATION_CAS_DEADLINE")
    # Injected probe is only for the synthetic internal fixture. The default
    # uses actual configured origin/main and refuses URL rewriting.
    value=published() if published is not None else published_main(old.root,timeout=15 if deadline is None else min(15,deadline-time.monotonic()))
    need(isinstance(value,str) and plan.SHA.fullmatch(value),"GROUP_PUBLICATION_REMOTE_UNAVAILABLE")
    if deadline is not None:need(time.monotonic()<=deadline,"GROUP_PUBLICATION_CAS_DEADLINE")
    return value


def publication_cas_check(old,new,db,before,units,pending,generation,origins,stamp,deadline):
    need(old._registry_rows(db)==before and old._active_units(db)==units
         and protocol.pending_publication(db)==pending and protocol.publication_generation(db)==generation,
         "GROUP_PUBLICATION_GENERATION_OR_SCOPE_CHANGED")
    bounded=lambda root,*args:bounded_git(deadline,root,*args)
    final_clean(old,origins[0],bounded);final_clean(new,origins[1],bounded)
    need(proof_stamps(old,new,git=bounded,deadline=deadline)==stamp,"WATCH_PROOF_ARTIFACT_CHANGED")
    if old.host_context_guard is not None:old.host_context_guard(db,deadline)
    need(time.monotonic()<=deadline,"GROUP_PUBLICATION_CAS_DEADLINE")


def prepare_group_publication(old,new,approval_path,*,expected=None,published=None,graph_check=verify_graph,policy_check=runtime_policy_matches):
    """Experimental host-only method; no automatic Git action."""
    need(old.experimental_groups,"GROUP_PUBLICATION_EXPERIMENT_ONLY")
    before,units,pending,generation=publication_state(old)
    need(pending is None,"GROUP_PUBLICATION_PENDING")
    unit,survivors=publication_unit(units)
    if expected is not None:
        need((unit["groupClaimId"],unit["receiptDigest"])==expected,"GROUP_PUBLICATION_EXACT_SELECTION_REQUIRED")
    review,review_stamp=reviewed_publication_approval(old,new,unit,approval_path)
    need(publication_remote(old,published)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
    docs,origins,stamp,observed=group_publication_proof(old,new,unit,survivors,graph_check=graph_check,policy_check=policy_check)
    need(docs["targetTree"]==review["targetTree"],"GROUP_PUBLICATION_TARGET_TREE_CHANGED")
    record={"status":"PUBLISH_PENDING","schemaVersion":protocol.GROUP_SCHEMA_VERSION,"repository":protocol.REPO_ID,
            "repoSha":old.sha,"owner":unit["owner"],"groupClaimId":unit["groupClaimId"],
            "memberIds":[m["candidate"]["id"] for m in unit["members"]],"receiptDigest":unit["receiptDigest"],
            "targetRepoSha":new.sha,"documentProofDigest":protocol.value_digest(docs),
            "frozenGeneration":generation+1,"frozenRowsDigest":protocol.raw_scope_digest(before),**review}
    record["prepareDigest"]=protocol.value_digest(record)
    protocol.verify_publication_prepare(record)
    deadline=observed+PUBLICATION_CAS_SECONDS
    db=old.connect()
    try:
        db.execute("PRAGMA busy_timeout=250");db.execute("BEGIN IMMEDIATE")
        publication_cas_check(old,new,db,before,units,None,generation,origins,stamp,deadline)
        need(reviewed_publication_approval(old,new,unit,approval_path,deadline=deadline)==(review,review_stamp),
             "GROUP_PUBLICATION_REVIEW_CHANGED")
        need(publication_remote(old,published,deadline)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
        publication_cas_check(old,new,db,before,units,None,generation,origins,stamp,deadline)
        need(reviewed_publication_approval(old,new,unit,approval_path,deadline=deadline)==(review,review_stamp),
             "GROUP_PUBLICATION_REVIEW_CHANGED")
        need(db.execute("SELECT 1 FROM group_publication_prepares WHERE claim_id=?",(unit["groupClaimId"],)).fetchone() is None,
             "GROUP_PUBLICATION_PREPARE_ALREADY_CONSUMED")
        db.execute("INSERT INTO group_publication_prepares VALUES (?,?)",(unit["groupClaimId"],protocol.exact_json(record)))
        need(protocol.publication_generation(db)==record["frozenGeneration"]
             and protocol.raw_scope_digest(old._registry_rows(db))==record["frozenRowsDigest"] and old._registry_rows(db)==before
             and old._active_units(db)==units and protocol.pending_publication(db)==record,
             "GROUP_PUBLICATION_PREPARE_UNVERIFIED")
        if old.host_context_guard is not None:old.host_context_guard(db,deadline)
        need(reviewed_publication_approval(old,new,unit,approval_path,deadline=deadline)==(review,review_stamp),
             "GROUP_PUBLICATION_REVIEW_CHANGED")
        need(time.monotonic()<=deadline,"GROUP_PUBLICATION_CAS_DEADLINE")
        db.commit()
        return record
    finally:db.close()


def checked_pending_group(old,new,expected=None):
    before,units,pending,generation=publication_state(old)
    need(pending is not None and pending["repoSha"]==old.sha and pending["targetRepoSha"]==new.sha,
         "GROUP_PUBLICATION_PENDING_TARGET_REQUIRED")
    if expected is not None:
        need((pending["groupClaimId"],pending["receiptDigest"],pending["prepareDigest"])==expected,
             "GROUP_PUBLICATION_EXACT_SELECTION_REQUIRED")
    need(generation==pending["frozenGeneration"]
         and protocol.raw_scope_digest(before)==pending["frozenRowsDigest"],"GROUP_PUBLICATION_FROZEN_SCOPE_CHANGED")
    unit,survivors=publication_unit(units)
    need(unit["groupClaimId"]==pending["groupClaimId"] and unit["receiptDigest"]==pending["receiptDigest"],
         "GROUP_PUBLICATION_PENDING_MARKER_UNVERIFIED")
    return before,units,pending,generation,unit,survivors


def record_group_publish_attempt(old,new,*,expected=None,published=None,graph_check=verify_graph,policy_check=runtime_policy_matches):
    """Durably fence the one manual non-force push BEFORE it can begin.

    An existing attempt (even remote still old) is unknown, not authority to
    replay. No Git write is performed here. The immutable attempt sidecar
    does not change claims/pin generation and is checked in terminal CAS.
    """
    need(old.experimental_groups,"GROUP_PUBLICATION_EXPERIMENT_ONLY")
    before,units,pending,generation,unit,survivors=checked_pending_group(old,new,expected)
    db=old.connect()
    try:
        db.execute("BEGIN")
        need(protocol.publication_attempt(db,pending) is None,"GROUP_PUBLICATION_ATTEMPT_ALREADY_RECORDED")
    finally:db.close()
    need(publication_remote(old,published)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
    docs,origins,stamp,observed=group_publication_proof(old,new,unit,survivors,graph_check=graph_check,policy_check=policy_check)
    need(protocol.value_digest(docs)==pending["documentProofDigest"] and docs["targetTree"]==pending["targetTree"],
         "GROUP_PUBLICATION_DOCUMENT_PROOF_CHANGED")
    attempt={"status":"PUBLISH_ATTEMPT_RECORDED","schemaVersion":protocol.GROUP_SCHEMA_VERSION,"repository":protocol.REPO_ID,
             **{k:pending[k] for k in ("repoSha","targetRepoSha","owner","groupClaimId","receiptDigest","prepareDigest")}}
    attempt["attemptDigest"]=protocol.value_digest(attempt)
    protocol.verify_publication_attempt(attempt,pending)
    deadline=observed+PUBLICATION_CAS_SECONDS
    db=old.connect()
    try:
        db.execute("PRAGMA busy_timeout=250");db.execute("BEGIN IMMEDIATE")
        publication_cas_check(old,new,db,before,units,pending,generation,origins,stamp,deadline)
        need(protocol.publication_attempt(db,pending) is None,"GROUP_PUBLICATION_ATTEMPT_ALREADY_RECORDED")
        need(publication_remote(old,published,deadline)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
        publication_cas_check(old,new,db,before,units,pending,generation,origins,stamp,deadline)
        db.execute("INSERT INTO group_publication_attempts VALUES (?,?)",(unit["groupClaimId"],protocol.exact_json(attempt)))
        need(protocol.publication_attempt(db,pending)==attempt
             and protocol.publication_generation(db)==generation and old._registry_rows(db)==before
             and old._active_units(db)==units and protocol.pending_publication(db)==pending,
             "GROUP_PUBLICATION_ATTEMPT_UNVERIFIED")
        if old.host_context_guard is not None:old.host_context_guard(db,deadline)
        need(time.monotonic()<=deadline,"GROUP_PUBLICATION_CAS_DEADLINE")
        db.commit()
        return attempt
    finally:db.close()


def publication_terminal_result(old,new,pending,generation,before,remaining,*,attempt=None):
    published=attempt is not None
    status="GROUP_PUBLISHED" if published else "GROUP_PUBLICATION_ABORTED_NOT_ACCEPTED"
    result={"status":status,"schemaVersion":protocol.GROUP_SCHEMA_VERSION,"repository":protocol.REPO_ID,
            "repoSha":new.sha if published else old.sha,"previousRepoSha":old.sha,
            **{k:pending[k] for k in ("owner","groupClaimId","memberIds","receiptDigest","prepareDigest","targetTree",
                                     "targetRepoSha","documentProofDigest","memberEvidence","authorizationId","approvalDigest")},
            "attemptDigest":attempt["attemptDigest"] if published else None,
            "generationBefore":generation,"generationAfter":generation+(3 if published else 2),
            "previousRowsDigest":protocol.raw_scope_digest(before),"remainingRowsDigest":protocol.raw_scope_digest(remaining)}
    return protocol.verify_publication_terminal(result,pending,attempt)


def finalize_group_publication(old,new,*,expected=None,published=None,graph_check=verify_graph,policy_check=runtime_policy_matches):
    """Observe exact published target, then one host CAS. Never itself push."""
    need(old.experimental_groups,"GROUP_PUBLICATION_EXPERIMENT_ONLY")
    before,units,pending,generation,unit,survivors=checked_pending_group(old,new,expected)
    db=old.connect()
    try:
        db.execute("BEGIN")
        attempt=protocol.publication_attempt(db,pending)
        need(attempt is not None,"GROUP_PUBLICATION_ATTEMPT_REQUIRED")
    finally:db.close()
    need(publication_remote(old,published)==new.sha,"GROUP_PUBLICATION_REMOTE_NOT_TARGET")
    docs,origins,stamp,observed=group_publication_proof(old,new,unit,survivors,graph_check=graph_check,policy_check=policy_check)
    need(protocol.value_digest(docs)==pending["documentProofDigest"] and docs["targetTree"]==pending["targetTree"],
         "GROUP_PUBLICATION_DOCUMENT_PROOF_CHANGED")
    remaining=[row for row in before if row[0]!=unit["groupClaimId"]]
    result=publication_terminal_result(old,new,pending,generation,before,remaining,attempt=attempt)
    deadline=observed+PUBLICATION_CAS_SECONDS
    db=old.connect()
    try:
        db.execute("PRAGMA busy_timeout=250");db.execute("BEGIN IMMEDIATE")
        publication_cas_check(old,new,db,before,units,pending,generation,origins,stamp,deadline)
        need(protocol.publication_attempt(db,pending)==attempt,"GROUP_PUBLICATION_ATTEMPT_CHANGED")
        need(publication_remote(old,published,deadline)==new.sha,"GROUP_PUBLICATION_REMOTE_NOT_TARGET")
        publication_cas_check(old,new,db,before,units,pending,generation,origins,stamp,deadline)
        cid=unit["groupClaimId"];payload=next((v for k,v in before if k==cid),None)
        db.execute("INSERT INTO group_publication_terminals VALUES (?,?)",(cid,protocol.exact_json(result)))
        need(payload is not None and db.execute("DELETE FROM claims WHERE claim_id=? AND payload=?",(cid,payload)).rowcount==1,
             "GROUP_PUBLICATION_EXACT_DELETE_FAILED")
        _,version=protocol.registry_header(db,old.db,old.sha,"GROUP_PUBLICATION_PIN_CHANGED")
        need(db.execute("UPDATE registry SET sha=? WHERE singleton=1 AND repo=? AND sha=? AND version=?",
                        (new.sha,protocol.REPO_ID,old.sha,version)).rowcount==1
             and protocol.registry_header(db,new.db,new.sha)[1]==version,"GROUP_PUBLICATION_PIN_CHANGED")
        expected_units=[{"kind":"ordinary","claim":dict(row,repoSha=new.sha)} for row in survivors]
        need(new._registry_rows(db)==remaining and new._active_units(db)==expected_units
             and protocol.publication_generation(db)==generation+3 and protocol.pending_publication(db) is None
             and protocol.publication_history(db,cid)==result,"GROUP_PUBLICATION_TERMINAL_UNVERIFIED")
        if old.host_context_guard is not None:old.host_context_guard(db,deadline)
        need(time.monotonic()<=deadline,"GROUP_PUBLICATION_CAS_DEADLINE")
        db.commit()
        return result
    finally:db.close()


def abort_group_publication(old,new,*,no_external_attempt_confirmed=False,expected=None,published=None,
                            graph_check=verify_graph,policy_check=runtime_policy_matches):
    """Explicit cancellation before ANY attempt only; never records acceptance.

    The host operator must independently know no out-of-band push was issued.
    SQLite cannot atomically lock remote Git; unknown attempts remain HOLD.
    """
    need(old.experimental_groups,"GROUP_PUBLICATION_EXPERIMENT_ONLY")
    need(no_external_attempt_confirmed is True,"GROUP_PUBLICATION_NO_EXTERNAL_ATTEMPT_CONFIRMATION_REQUIRED")
    before,units,pending,generation,unit,survivors=checked_pending_group(old,new,expected)
    db=old.connect()
    try:
        db.execute("BEGIN")
        need(protocol.publication_attempt(db,pending) is None,"GROUP_PUBLICATION_ATTEMPT_EXISTS_ABORT_DENIED")
    finally:db.close()
    need(publication_remote(old,published)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
    docs,origins,stamp,observed=group_publication_proof(old,new,unit,survivors,graph_check=graph_check,policy_check=policy_check)
    need(protocol.value_digest(docs)==pending["documentProofDigest"] and docs["targetTree"]==pending["targetTree"],
         "GROUP_PUBLICATION_DOCUMENT_PROOF_CHANGED")
    remaining=[row for row in before if row[0]!=unit["groupClaimId"]]
    result=publication_terminal_result(old,new,pending,generation,before,remaining)
    deadline=observed+PUBLICATION_CAS_SECONDS
    db=old.connect()
    try:
        db.execute("PRAGMA busy_timeout=250");db.execute("BEGIN IMMEDIATE")
        publication_cas_check(old,new,db,before,units,pending,generation,origins,stamp,deadline)
        need(protocol.publication_attempt(db,pending) is None,"GROUP_PUBLICATION_ATTEMPT_EXISTS_ABORT_DENIED")
        need(publication_remote(old,published,deadline)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
        publication_cas_check(old,new,db,before,units,pending,generation,origins,stamp,deadline)
        cid=unit["groupClaimId"];payload=next((v for k,v in before if k==cid),None)
        db.execute("INSERT INTO group_publication_terminals VALUES (?,?)",(cid,protocol.exact_json(result)))
        need(payload is not None and db.execute("DELETE FROM claims WHERE claim_id=? AND payload=?",(cid,payload)).rowcount==1,
             "GROUP_PUBLICATION_EXACT_DELETE_FAILED")
        need(old._registry_rows(db)==remaining and old._active_units(db)==[u for u in units if protocol.unit_id(u)!=cid]
             and protocol.publication_generation(db)==generation+2 and protocol.pending_publication(db) is None
             and protocol.publication_history(db,cid)==result,"GROUP_PUBLICATION_TERMINAL_UNVERIFIED")
        if old.host_context_guard is not None:old.host_context_guard(db,deadline)
        need(time.monotonic()<=deadline,"GROUP_PUBLICATION_CAS_DEADLINE")
        db.commit()
        return result
    finally:db.close()


def physical_directory(value):
    p=Path(value)
    need(p.is_absolute() and not p.anchor.startswith(("\\\\","//")) and p.is_dir()
         and p.resolve(strict=True)==p,"WATCH_PHYSICAL_LOCAL_DIRECTORY_REQUIRED")
    for part in (*p.parents,p):
        need(not part.is_symlink() and not getattr(part,"is_junction",lambda:False)(),
             "WATCH_LINKED_DIRECTORY_DENIED")
    return p


# Host-local opt-in configuration; no listener, no endpoint and no new DB.
HOST_COMMON_FIELDS={"schemaVersion","repository","mode","repoSha","owner","registryFile","grantsFile","cacheHome"}
HOST_RESERVE_FIELDS=HOST_COMMON_FIELDS|{"authorizationId","candidates"}
HOST_ADOPTION_FIELDS=HOST_COMMON_FIELDS|{"authorizationId","listenerWitness"}
HOST_PUBLICATION_FIELDS=HOST_COMMON_FIELDS|{"targetRepo","targetRepoSha","groupClaimId","receiptDigest","approvalFile"}
HOST_ACTIONS={"group-host-adopt","group-host-adoption-status","group-reserve","group-reserve-status","group-reserve-cancel","group-publish-prepare",
              "group-publish-attempt","group-publish-finalize","group-publish-abort","group-publish-status","group-publish-reconcile"}


def reviewed_host_file(path,verify,*,deadline=None):
    # Bind the actual parsed bytes to a stable, private physical file, not just
    # a later hash on a possibly replaced pathname. Small bounded re-read.
    verify(path)
    before=file_stamp(path,protocol.REQUEST_LIMIT,deadline)
    with path.open("rb") as stream:data=stream.read(protocol.REQUEST_LIMIT+1)
    need(hashlib.sha256(data).hexdigest()==before[-1]
         and file_stamp(path,protocol.REQUEST_LIMIT,deadline)==before,"GROUP_HOST_PRIVATE_INPUT_CHANGED")
    verify(path)
    return data,before


def host_file_identity(path,*,directory=False):
    path=Path(path)
    need(path.is_absolute() and path.resolve(strict=True)==path and not path.is_symlink()
         and not getattr(path,"is_junction",lambda:False)(),"GROUP_HOST_PHYSICAL_FILE_REQUIRED")
    info=path.stat(follow_symlinks=False)
    need((stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode))
         and type(info.st_dev) is int and type(info.st_ino) is int and info.st_ino>0,
         "GROUP_HOST_PHYSICAL_FILE_REQUIRED")
    # Size/mtime may legitimately change as registry transactions commit;
    # the underlying file must not be replaced or retargeted.
    return (str(path),info.st_dev,info.st_ino)


def host_private_context_check(root,db_path,config,grants_path,config_stamp,grants_stamp,folder_identity,db_identity,
                               connection,deadline):
    import pairing
    from claims_client import private_verifier,ClientRefusal
    need(time.monotonic()<deadline,"GROUP_HOST_FINAL_PROOF_DEADLINE")
    try:
        folder=physical_directory(config.parent)
        verify=private_verifier(folder,root,pairing)
        verify(folder,directory=True);verify(config);verify(grants_path);verify(db_path)
        need(host_file_identity(folder,directory=True)==folder_identity
             and host_file_identity(db_path)==db_identity,"GROUP_HOST_REGISTRY_FILE_CHANGED")
        # Connection must refer to the same exact, existing main database
        # pathname; separately check stable underlying filesystem identity.
        attached=connection.execute("PRAGMA database_list").fetchall()
        need(len(attached)==1 and attached[0][1]=="main" and Path(attached[0][2]).resolve(strict=True)==db_path,
             "GROUP_HOST_REGISTRY_CONNECTION_CHANGED")
        for ext in ("-wal","-shm","-journal"):
            side=Path(str(db_path)+ext)
            if os.path.lexists(side):verify(side)
        need(file_stamp(config,protocol.REQUEST_LIMIT,deadline)==config_stamp
             and file_stamp(grants_path,protocol.REQUEST_LIMIT,deadline)==grants_stamp,
             "GROUP_HOST_PRIVATE_INPUT_CHANGED")
        # Check ACL and identity again after the bounded raw hash reads.
        verify(folder,directory=True);verify(config);verify(grants_path);verify(db_path)
        need(host_file_identity(folder,directory=True)==folder_identity
             and host_file_identity(db_path)==db_identity,"GROUP_HOST_REGISTRY_FILE_CHANGED")
    except (ClientRefusal,OSError):
        plan.fail("GROUP_HOST_PRIVATE_CONFIG_OR_REGISTRY_UNVERIFIED")
    need(time.monotonic()<=deadline,"GROUP_HOST_FINAL_PROOF_DEADLINE")


def reservation_source_stamp(old,git=git_read,deadline=None):
    # Reuse the publication proof stamp primitives for the old source pin:
    # Git index bytes (including flags), exact verified graph and proof file.
    index=git_path(old.root,git(old.root,"rev-parse","--git-path","index").strip())
    graph=file_stamp(old.index,512*1024*1024,deadline)
    proof=file_stamp(Path(str(old.index)+".proof.json"),8*1024*1024,deadline)
    need(graph[-1]==old.watch_graph_sha,"GROUP_HOST_EXACT_GRAPH_CHANGED")
    return (file_stamp(index,32*1024*1024,deadline),graph,proof)


def reservation_clean_flags(root,git):
    flags=git(root,"ls-files","-v","-z","--cached")
    need(len(flags.encode("utf-8"))<=32*1024*1024,"GROUP_HOST_TRACKED_FLAGS_BOUND")
    entries=flags.rstrip("\0").split("\0") if flags else []
    need(len(entries)<=100000 and bool(entries) and all(entry.startswith("H ") for entry in entries)
         and len(set(entries))==len(entries),"GROUP_HOST_HIDDEN_OR_UNMERGED_TRACKED_PATHS")


def final_host_reservation_check(old,origin,stamp,db,deadline):
    # The remote witness can take seconds. Never use the pre-network graph,
    # HEAD, clean state, private approval or registry pathname without one
    # exact bounded recheck under the same BEGIN IMMEDIATE.
    git=lambda root,*args:bounded_git(deadline,root,*args)
    final_clean(old,origin,git)
    reservation_clean_flags(old.root,git)
    need(reservation_source_stamp(old,git,deadline)==stamp,"GROUP_HOST_SOURCE_PROOF_CHANGED")
    old.host_context_guard(db,deadline)
    final_clean(old,origin,git)
    reservation_clean_flags(old.root,git)
    need(time.monotonic()<=deadline,"GROUP_HOST_FINAL_PROOF_DEADLINE")


def reviewed_host_group_config(repo,sha,config,reservation,*,adoption=False):
    """Validate physical/private configuration before any secret reads."""
    import pairing
    from claims_client import private_verifier,ClientRefusal
    enable_safe_git_environment()
    root=physical_directory(repo)
    clean(root,sha)
    need(git_read(root,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD","WATCH_STAGED_CHECKOUT_MUST_BE_DETACHED")
    path=Path(config)
    need(path.is_absolute() and physical_directory(path.parent)==path.parent,"GROUP_HOST_PRIVATE_CONFIG_REQUIRED")
    path=protocol.outside_repo(path,root,secret=True)
    try:
        verify=private_verifier(path.parent,root,pairing)
        verify(path.parent,directory=True)
        folder_identity=host_file_identity(path.parent,directory=True)
        data,config_stamp=reviewed_host_file(path,verify)
        cfg=protocol.read_json(data)
        fields=HOST_ADOPTION_FIELDS if adoption else HOST_RESERVE_FIELDS if reservation else HOST_PUBLICATION_FIELDS
        mode=("reviewed_host_group_registry_adoption_v2" if adoption else
              "reviewed_host_group_reservation_v2" if reservation else "reviewed_host_group_publication_v2")
        need(set(cfg)==fields and type(cfg["schemaVersion"]) is int and cfg["schemaVersion"]==2
             and cfg["repository"]==protocol.REPO_ID and cfg["mode"]==mode and cfg["repoSha"]==sha,
             "GROUP_HOST_CONFIG_SCHEMA_OR_PIN_MISMATCH")
        owner=protocol.owner_key(cfg["owner"])
        names=[cfg["registryFile"],cfg["grantsFile"]]+([] if reservation or adoption else [cfg["approvalFile"]])
        need(all(isinstance(name,str) and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,100}",name)
                 and not name.endswith(".") and not plan.RESERVED.match(name) for name in names)
             and len({name.casefold() for name in [path.name,*names]})==len(names)+1,
             "GROUP_HOST_PRIVATE_BASENAME_REQUIRED")
        db=protocol.local_db(path.parent/names[0],root)
        grants_path=protocol.outside_repo(path.parent/names[1],root,secret=True)
        need(db.parent==grants_path.parent==path.parent and db.is_file(),"GROUP_HOST_PRIVATE_DIRECTORY_REQUIRED")
        verify(db);verify(grants_path)
        db_identity=host_file_identity(db)
        # Journal sidecars may exist while the listener is up. The private
        # directory is the boundary; pre-existing sidecars must also be private.
        for ext in ("-wal","-shm","-journal"):
            side=Path(str(db)+ext)
            if os.path.lexists(side):verify(side)
        grants_data,grants_stamp=reviewed_host_file(grants_path,verify)
        authorized=protocol.grants(protocol.read_json(grants_data))
        need(owner in authorized and "acceptance" in authorized[owner][1],"GROUP_HOST_OWNER_SCOPE_NOT_AUTHORIZED")
    except ClientRefusal:
        plan.fail("GROUP_HOST_PRIVATE_CONFIG_OR_REGISTRY_UNVERIFIED")
    cache=physical_directory(cfg["cacheHome"])
    need(not cache.is_relative_to(root),"GROUP_HOST_PRIVATE_CACHE_REQUIRED")
    index,graph=protocol.resolve_rollover_index(root,sha,cache)
    old=protocol.Claims(root,sha,db,index,authorized,experimental_groups=True)
    old.watch_graph_sha=graph
    old.host_context_guard=lambda conn,deadline:host_private_context_check(
        root,db,path,grants_path,config_stamp,grants_stamp,folder_identity,db_identity,conn,deadline)
    need(runtime_policy_matches(old) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
    need(protocol.verified_index_pin(root,index,sha,expected_graph=graph) is True,"GROUP_HOST_EXACT_INDEX_REQUIRED")
    digest=hashlib.sha256(data).hexdigest()
    if adoption or reservation:
        need(isinstance(cfg["authorizationId"],str) and protocol.HOST_APPROVAL_ID.fullmatch(cfg["authorizationId"]),
             "GROUP_HOST_RESERVATION_AUTHORIZATION_REQUIRED")
        origin=git_read(old.root,"config","--get","remote.origin.url").strip()
        final_clean(old,origin,git_read)
        reservation_clean_flags(old.root,git_read)
        stamp=reservation_source_stamp(old)
        old.host_group_remote_check=lambda deadline:publication_remote(old,deadline=deadline)
        old.host_group_final_check=lambda conn,deadline:final_host_reservation_check(old,origin,stamp,conn,deadline)
    if adoption:
        witness=protocol.verify_listener_witness(cfg["listenerWitness"])
        need(witness["repoSha"]==sha and witness["registryVersion"]==protocol.REGISTRY_ORDINARY_VERSION
             and witness["registryIdentityDigest"]==protocol.registry_identity_digest(db)
             and witness["grantsDigest"]==grants_stamp[-1]
             and witness["runtimeSha"]==protocol.installed_runtime_sha(),"REGISTRY_LISTENER_WITNESS_CHANGED")
        old.host_adoption_review={"authorizationId":cfg["authorizationId"],"configDigest":digest,"listenerWitness":witness}
        return cfg,old,None,None
    need(durable_header(db)[1]==protocol.REGISTRY_ADOPTED_VERSION,"GROUP_HOST_REGISTRY_ADOPTION_REQUIRED")
    if reservation:
        rows,_=protocol.group_candidates(root,cfg["candidates"])
        need(all(row["owner"]==owner and row["domain"]=="acceptance" and row["authorization"]=="confirmed" for row in rows),
             "GROUP_HOST_OWNER_SCOPE_NOT_AUTHORIZED")
        old.host_group_review={"authorizationId":cfg["authorizationId"],"configDigest":digest,"owner":owner,
                               "candidateDigest":protocol.value_digest([dict(row,scopeConfirmed=True) for row in rows])}
        return cfg,old,None,None
    need(isinstance(cfg["targetRepoSha"],str) and plan.SHA.fullmatch(cfg["targetRepoSha"])
         and isinstance(cfg["groupClaimId"],str) and protocol.CLAIM_ID.fullmatch(cfg["groupClaimId"])
         and isinstance(cfg["receiptDigest"],str) and protocol.SNAPSHOT_DIGEST.fullmatch(cfg["receiptDigest"]),
         "GROUP_HOST_CONFIG_SELECTION_UNVERIFIED")
    target=physical_directory(cfg["targetRepo"])
    need(target!=root and not cache.is_relative_to(target)
         and all(not named.is_relative_to(target) for named in (db,grants_path,path)),
         "GROUP_HOST_DISTINCT_REVIEWED_TARGET_REQUIRED")
    clean(target,cfg["targetRepoSha"])
    need(git_read(target,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD","WATCH_STAGED_CHECKOUT_MUST_BE_DETACHED")
    index,graph=protocol.resolve_rollover_index(target,cfg["targetRepoSha"],cache)
    new=protocol.Claims(target,cfg["targetRepoSha"],db,index,authorized)
    new.watch_graph_sha=graph
    need(runtime_policy_matches(new) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
    need(protocol.verified_index_pin(target,index,new.sha,expected_graph=graph) is True,"GROUP_HOST_EXACT_INDEX_REQUIRED")
    fast_forward(old,new)
    # Existing registry ONLY, validated at its actual durable pin; a legacy
    # installed binary cannot adopt a v2 marker as an ordinary task.
    return cfg,old,new,path.parent/cfg["approvalFile"]


def read_host_adoption(old):
    review=old.host_adoption_review
    need(isinstance(review,dict),"REGISTRY_HOST_ADOPTION_REVIEW_REQUIRED")
    db=sqlite3.connect(old.db.as_uri()+"?mode=ro",uri=True,isolation_level=None)
    try:
        db.execute("BEGIN")
        sha,version=protocol.registry_header(db,old.db)
        if version==protocol.REGISTRY_ORDINARY_VERSION:
            return {"status":"GROUP_REGISTRY_NOT_ADOPTED","repoSha":sha,"registryVersion":version,"advisoryOnly":True}
        receipt=protocol.registry_adoption_history(db,old.db)
        need(receipt is not None and all(receipt[k]==review[k] for k in ("authorizationId","configDigest","listenerWitness")),
             "REGISTRY_HOST_ADOPTION_REVIEW_CHANGED")
        return {"status":"GROUP_REGISTRY_ADOPTION_RECEIPT","repoSha":sha,"registryVersion":version,
                "receipt":receipt,"advisoryOnly":True}
    finally:db.close()


def adopt_group_registry(old,*,confirmed_migration=False,published=None,graph_check=verify_graph,policy_check=runtime_policy_matches):
    """Explicit, one-way reviewed migration. No claim reset or Git change."""
    review=old.host_adoption_review
    need(confirmed_migration is True and old.experimental_groups and isinstance(review,dict)
         and callable(old.host_context_guard) and callable(old.host_group_final_check),"REGISTRY_HOST_ADOPTION_CONFIRMATION_REQUIRED")
    need(policy_check(old) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
    db=old.connect()
    try:
        db.execute("BEGIN")
        need(protocol.registry_header(db,old.db,old.sha)[1]==protocol.REGISTRY_ORDINARY_VERSION,
             "REGISTRY_HOST_ADOPTION_ALREADY_DONE")
        need(not protocol.group_receipt_schema(db) and not protocol.publication_schema(db),
             "REGISTRY_ADOPTION_REQUIRES_PRISTINE_V1_GROUP_HISTORY")
        before=old._registry_rows(db);units=old._active_units(db)
        need(all(unit["kind"]=="ordinary" for unit in units),"REGISTRY_ADOPTION_GROUPS_DENIED")
    finally:db.close()
    witness=protocol.verify_listener_witness(review["listenerWitness"])
    need(witness["repoSha"]==old.sha and witness["registryVersion"]==protocol.REGISTRY_ORDINARY_VERSION
         and witness["registryIdentityDigest"]==protocol.registry_identity_digest(old.db)
         and witness["registryRowsDigest"]==protocol.raw_scope_digest(before),"REGISTRY_LISTENER_WITNESS_CHANGED")
    active=[unit["claim"] for unit in units]
    validate_grants(old,active);validate_cards(old,active)
    need(graph_check(old,active) is True,"WATCH_NEW_GRAPH_NOT_VERIFIED")
    need(publication_remote(old,published)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
    deadline=time.monotonic()+PUBLICATION_CAS_SECONDS
    db=old.connect()
    try:
        db.execute("PRAGMA busy_timeout=250");db.execute("BEGIN IMMEDIATE")
        old.host_group_final_check(db,deadline)
        need(protocol.registry_header(db,old.db,old.sha)[1]==protocol.REGISTRY_ORDINARY_VERSION
             and old._registry_rows(db)==before and old._active_units(db)==units,"REGISTRY_ADOPTION_SCOPE_CHANGED")
        need(publication_remote(old,published,deadline)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
        old.host_group_final_check(db,deadline)
        need(old._registry_rows(db)==before and old._active_units(db)==units,"REGISTRY_ADOPTION_SCOPE_CHANGED")
        receipt=protocol.install_registry_adoption(old,db,review,before)
        need(old._registry_rows(db)==before and old._active_units(db)==units
             and protocol.registry_adoption_history(db,old.db)==receipt
             and protocol.registry_header(db,old.db,old.sha)[1]==protocol.REGISTRY_ADOPTED_VERSION,
             "REGISTRY_ADOPTION_SCOPE_CHANGED")
        old.host_group_final_check(db,deadline)
        need(time.monotonic()<=deadline,"GROUP_HOST_FINAL_PROOF_DEADLINE")
        db.commit()
        return receipt
    finally:db.close()


def read_host_group_reservation(old,cfg):
    """Exact immutable review receipt plus current state, no replay."""
    need(durable_pin(old.db)==old.sha,"GROUP_HOST_RESERVATION_PIN_CHANGED")
    db=sqlite3.connect(old.db.as_uri()+"?mode=ro",uri=True,isolation_level=None)
    try:
        db.execute("BEGIN")
        active=old._active_units(db)
        review=protocol.host_group_reservation_history(db,cfg["authorizationId"])
        if review is None:
            return {"status":"GROUP_HOST_RESERVATION_NOT_RECORDED","repoSha":old.sha,
                    "authorizationId":cfg["authorizationId"],"advisoryOnly":True}
        need(all(review[k]==old.host_group_review[k] for k in ("authorizationId","configDigest","candidateDigest","owner"))
             and review["repoSha"]==old.sha,"GROUP_HOST_RESERVATION_REVIEW_CHANGED")
        matches=[u for u in active if protocol.unit_id(u)==review["groupClaimId"] and u["kind"]==protocol.GROUP_KIND]
        if matches:
            need(len(matches)==1 and matches[0]["receiptDigest"]==review["receiptDigest"],"GROUP_HOST_RESERVATION_RECEIPT_UNVERIFIED")
            current=protocol.group_receipt(matches[0])
        else:
            current=protocol.publication_history(db,review["groupClaimId"])
            if current is None:
                found=db.execute("SELECT receipt FROM group_cancel_receipts WHERE claim_id=?",(review["groupClaimId"],)).fetchone()
                need(found is not None,"GROUP_HOST_RESERVATION_RECEIPT_UNVERIFIED")
                current=protocol.read_json(found[0].encode("utf-8"))
            need(current["status"]!="PUBLISH_PENDING","GROUP_HOST_RESERVATION_RECEIPT_UNVERIFIED")
        return {"status":"GROUP_HOST_RESERVATION_RECEIPT","repoSha":old.sha,"review":review,"current":current,"advisoryOnly":True}
    finally:db.close()


def read_host_group_publication(old,new,cfg):
    """Read exact history at durable old/target pin, including lost ACK."""
    pin=durable_pin(old.db)
    need(pin in (old.sha,new.sha),"GROUP_HOST_PUBLICATION_PIN_OUTSIDE_REVIEWED_PAIR")
    current=old if pin==old.sha else new
    db=sqlite3.connect(old.db.as_uri()+"?mode=ro",uri=True,isolation_level=None)
    try:
        db.execute("BEGIN")
        units=current._active_units(db)
        cid=cfg["groupClaimId"];history=protocol.publication_history(db,cid)
        fields={"repoSha":pin,"groupClaimId":cid,"receiptDigest":cfg["receiptDigest"],"owner":cfg["owner"],
                "targetRepoSha":new.sha,"advisoryOnly":True}
        if history is None:
            matches=[unit for unit in units if unit["kind"]==protocol.GROUP_KIND and protocol.unit_id(unit)==cid]
            need(pin==old.sha and len(matches)==1 and all(matches[0][k]==cfg[k] for k in ("owner","receiptDigest")),
                 "GROUP_PUBLICATION_EXACT_SELECTION_REQUIRED")
            return dict(fields,status="GROUP_HOST_PUBLICATION_NOT_PREPARED",current=protocol.group_receipt(matches[0]))
        row=db.execute("SELECT receipt FROM group_publication_prepares WHERE claim_id=?",(cid,)).fetchone()
        need(row is not None,"GROUP_PUBLICATION_PREPARE_UNVERIFIED")
        prepared=protocol.verify_publication_prepare(protocol.read_json(row[0].encode("utf-8")))
        need(prepared["repoSha"]==old.sha and prepared["targetRepoSha"]==new.sha
             and all(prepared[k]==cfg[k] for k in ("groupClaimId","owner","receiptDigest")),
             "GROUP_PUBLICATION_EXACT_SELECTION_REQUIRED")
        attempt=protocol.publication_attempt(db,prepared)
        frozen=None
        if history==prepared:
            need(pin==old.sha,"GROUP_PUBLICATION_PENDING_PIN_CHANGED")
            frozen=(protocol.publication_generation(db)==prepared["frozenGeneration"]
                    and protocol.raw_scope_digest(current._registry_rows(db))==prepared["frozenRowsDigest"])
        else:
            need(pin==history["repoSha"],"GROUP_HOST_PUBLICATION_TERMINAL_PIN_CHANGED")
        return dict(fields,status="GROUP_HOST_PUBLICATION_RECEIPT",prepared=prepared,attempt=attempt,current=history,
                    frozenVerified=frozen)
    finally:db.close()


def reconcile_host_group_publication(old,new,cfg):
    status=read_host_group_publication(old,new,cfg)
    remote=publication_remote(old)
    need(read_host_group_publication(old,new,cfg)==status,"GROUP_HOST_RECONCILE_STATE_CHANGED")
    state=status["current"]["status"]
    if state=="GROUP_ACQUIRED":
        reason="PREPARE_REQUIRED" if remote==old.sha else "GROUP_HOST_UNPREPARED_REMOTE_CHANGED"
        safe=remote==old.sha
    elif state=="PUBLISH_PENDING":
        if status["frozenVerified"] is not True:
            reason="GROUP_PUBLICATION_FROZEN_SCOPE_CHANGED";safe=False
        elif status["attempt"] is None:
            safe=remote==old.sha;reason="NOT_ATTEMPTED_REMOTE_OLD" if safe else "GROUP_PUBLICATION_UNRECORDED_REMOTE_ADVANCE"
        else:
            safe=remote==new.sha;reason="EXACT_TARGET_OBSERVED_FINALIZE_ONLY" if safe else "GROUP_PUBLICATION_ATTEMPT_OUTCOME_UNKNOWN"
    elif state=="GROUP_PUBLISHED":
        safe=remote==new.sha;reason="PUBLISHED_EXACT_RECEIPT" if safe else "GROUP_PUBLICATION_HISTORICAL_REMOTE_MOVED"
    elif state=="GROUP_PUBLICATION_ABORTED_NOT_ACCEPTED":
        safe=remote==old.sha;reason="ABORTED_NOT_ACCEPTED" if safe else "GROUP_PUBLICATION_ABORT_REMOTE_MOVED"
    else:plan.fail("GROUP_HOST_RECONCILE_STATE_UNVERIFIED")
    return {"status":"GROUP_HOST_RECONCILED" if safe else "HOLD","reason":reason,"remoteRepoSha":remote,
            "publication":status,"advisoryOnly":True}


def run_group_publication_cli(action,repo,sha,config,*,prepare_digest=None,group_claim_id=None,receipt_digest=None,
                              no_external_attempt_confirmed=False,confirmed_migration=False):
    """Explicit local host orchestration only. The regular listener remains disabled."""
    need(action in HOST_ACTIONS,"GROUP_HOST_ACTION_UNVERIFIED")
    reservation=action.startswith("group-reserve")
    adoption=action in ("group-host-adopt","group-host-adoption-status")
    cfg,old,new,approval=reviewed_host_group_config(repo,sha,config,reservation,adoption=adoption)
    if adoption:
        if action=="group-host-adoption-status":return read_host_adoption(old)
        return adopt_group_registry(old,confirmed_migration=confirmed_migration,graph_check=verify_graph,policy_check=runtime_policy_matches)
    if reservation:
        if action=="group-reserve-status":return read_host_group_reservation(old,cfg)
        if action=="group-reserve-cancel":
            status=read_host_group_reservation(old,cfg)
            need(status["status"]=="GROUP_HOST_RESERVATION_RECEIPT" and status["current"]["status"]=="GROUP_ACQUIRED"
                 and (status["review"]["groupClaimId"],status["review"]["receiptDigest"])==(group_claim_id,receipt_digest),
                 "GROUP_HOST_EXACT_RESERVATION_REQUIRED")
            fields={k:status["review"][k] for k in ("groupClaimId","receiptDigest","memberIds")}
            request=protocol.group_request(old.sha,"group-cancel",**fields)
        else:
            need(publication_remote(old)==old.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
            request=protocol.group_request(old.sha,"group-acquire",candidates=cfg["candidates"])
        # Exact already-configured owner credentials are consumed only inside
        # this host process; never printed or accepted as CLI arguments.
        return old.request(cfg["owner"],old.authorized[cfg["owner"]][0],request)
    if action=="group-publish-status":return read_host_group_publication(old,new,cfg)
    if action=="group-publish-reconcile":return reconcile_host_group_publication(old,new,cfg)
    need(durable_pin(old.db)==old.sha,"GROUP_HOST_PUBLICATION_PIN_CHANGED_RECONCILE")
    selection=(cfg["groupClaimId"],cfg["receiptDigest"])
    status=read_host_group_publication(old,new,cfg)
    need(status["owner"]==cfg["owner"],"GROUP_HOST_OWNER_SCOPE_NOT_AUTHORIZED")
    proofs={"graph_check":verify_graph,"policy_check":runtime_policy_matches}
    if action=="group-publish-prepare":
        need(status["status"]=="GROUP_HOST_PUBLICATION_NOT_PREPARED","GROUP_PUBLICATION_PENDING_RECONCILE")
        return prepare_group_publication(old,new,approval,expected=selection,**proofs)
    need(isinstance(prepare_digest,str) and protocol.SNAPSHOT_DIGEST.fullmatch(prepare_digest)
         and status["status"]=="GROUP_HOST_PUBLICATION_RECEIPT"
         and status["prepared"]["prepareDigest"]==prepare_digest,"GROUP_PUBLICATION_EXACT_PREPARE_DIGEST_REQUIRED")
    expected=(*selection,prepare_digest)
    if action=="group-publish-attempt":
        return record_group_publish_attempt(old,new,expected=expected,**proofs)
    if action=="group-publish-finalize":
        return finalize_group_publication(old,new,expected=expected,**proofs)
    return abort_group_publication(old,new,expected=expected,no_external_attempt_confirmed=no_external_attempt_confirmed,**proofs)


def published_main(source,*,timeout=15):
    # Explicit opt-in host poll: one remote read, no fetch, push, code load or
    # credential output. Refuse URL rewrites to a different remote.
    reject_rewrites(source)
    head=git_read(source,"rev-parse","--verify","HEAD^{commit}").strip()
    protocol.identity(source,head)
    configured=git_read(source,"config","--get","remote.origin.url").strip()
    effective=git_read(source,"remote","get-url","origin").strip()
    need(effective.casefold()==configured.casefold(),"WATCH_REMOTE_URL_REWRITE_DENIED")
    env=dict(os.environ,GIT_NO_LAZY_FETCH="1",GIT_OPTIONAL_LOCKS="0",GIT_TERMINAL_PROMPT="0",GCM_INTERACTIVE="Never")
    try:
        run=subprocess.run(["git","--no-optional-locks","--no-replace-objects","-C",str(source),"ls-remote","--exit-code","--refs","origin","refs/heads/main"],
                           stdin=subprocess.DEVNULL,capture_output=True,timeout=timeout,check=False,env=env)
    except (OSError,subprocess.TimeoutExpired): plan.fail("WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    need(run.returncode==0 and len(run.stdout)<=256,"WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    try: parts=run.stdout.decode("ascii").strip().split("\t")
    except UnicodeError: plan.fail("WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    need(len(parts)==2 and plan.SHA.fullmatch(parts[0]) and parts[1]=="refs/heads/main",
         "WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    return parts[0]


def update_git(root,*args):
    env=dict(os.environ,GIT_TERMINAL_PROMPT="0",GCM_INTERACTIVE="Never",GIT_NO_LAZY_FETCH="1")
    try:
        result=subprocess.run(["git","--no-replace-objects","-C",str(root),"-c","core.hooksPath="+os.devnull,
                               "-c","submodule.recurse=false",*args],env=env,stdin=subprocess.DEVNULL,
                              capture_output=True,timeout=180)
    except (OSError,subprocess.TimeoutExpired):
        plan.fail("WATCH_GIT_OPERATION_INTERRUPTED")
    need(result.returncode==0,"WATCH_GIT_"+args[0].upper()+"_FAILED")


def fetch_main(source,old,sha):
    need(plan.SHA.fullmatch(sha),"WATCH_EXACT_PUBLISHED_PIN_REQUIRED")
    update_git(source,"fetch","--no-tags","--no-recurse-submodules","origin","refs/heads/main")
    need(git_read(source,"rev-parse","FETCH_HEAD").strip()==sha,"WATCH_MAIN_MOVED")
    need(git_read(source,"merge-base",old,sha).strip()==old,"WATCH_NOT_FAST_FORWARD")


def ensure_exact(root,sha,cache,*,prior=None):
    # Manager uses its installed trusted engine. Reread the deterministic proof
    # after ensure, including on a cache hit.
    import sys
    directory=str(Path(__file__).resolve().parents[1]/"index_manager")
    if directory not in sys.path: sys.path.insert(0,directory)
    from manager import manage
    result=manage(root,cache,ensure=True,transfer_from=(prior.root,prior.index) if prior is not None else None)
    need(result.get("status")=="READY","WATCH_INDEX_"+str(result.get("reason") or result.get("status")))
    return protocol.resolve_rollover_index(root,sha,cache)


def prepare_host(watch,current,sha):
    from types import SimpleNamespace
    target=watch.targets/("GMCForgeClaimsHost-"+sha)
    if not os.path.lexists(target):
        fetch_main(watch.source,current.sha,sha)
        update_git(watch.source,"worktree","add","--detach",str(target),sha)
    target=physical_directory(target)
    need(target.parent==watch.targets and target!=watch.source,"WATCH_EXACT_STAGED_CHECKOUT_REQUIRED")
    clean(target,sha)
    need(git_read(target,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD",
         "WATCH_STAGED_CHECKOUT_MUST_BE_DETACHED")
    need(watch.policy_check(SimpleNamespace(root=target,sha=sha)) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
    ensure_exact(target,sha,watch.cache_home,prior=current)


def follow_client(root,config,cache,request):
    """Retry a pending rebind after interruption without resetting any files."""
    from claims_client import rebind,verify_private
    import pairing
    head=git_read(root,"rev-parse","HEAD").strip()
    clean(root,head)
    need(git_read(root,"rev-parse","--abbrev-ref","HEAD").strip()=="main","CLIENT_MAIN_REQUIRED")
    pin,_,_=verify_private(config,root,protocol,pairing)
    old=pin["repoSha"]
    need(plan.SHA.fullmatch(old) and git_read(root,"merge-base",old,head).strip()==old,
         "CLIENT_PIN_NOT_ANCESTOR")
    sha=published_main(root)
    def complete():
        data=request("list",sha,pin)
        need(data.get("status")=="CLAIMS_COMPLETE" and data.get("repoSha")==sha
             and data.get("claimsComplete") is True and data.get("repository")==protocol.REPO_ID,
             "CLIENT_WAITING_FOR_SERVER_PIN")
    complete()
    if sha!=head:
        fetch_main(root,head,sha)
        # No lazy imports from changed tooling after updating the working tree.
        need(not git_read(root,"diff","--name-only",head,sha,"--","tools"),
             "CLIENT_TOOLING_CHANGED_REVIEW_REQUIRED")
        clean(root,head)
        need(git_read(root,"rev-parse","--abbrev-ref","HEAD").strip()=="main","CLIENT_MAIN_REQUIRED")
        update_git(root,"merge","--ff-only","--no-edit",sha)
    clean(root,sha)
    ensure_exact(root,sha,cache)
    clean(root,sha)
    if old!=sha:
        result=rebind(root,old,sha,config)
        need(result.get("status")=="REBOUND",result.get("reason","CLIENT_REBIND_FAILED"))
    complete()
    return request("dashboard",sha,pin)


class HostWatch:
    def __init__(self,source,targets,cache_home,seconds=60,*,prepare=False,probe=published_main,
                 read_cards=plan.read_task_cards,graph_check=verify_graph,policy_check=runtime_policy_matches):
        self.prepare=prepare
        self.source=physical_directory(source); self.targets=physical_directory(targets)
        self.cache_home=physical_directory(cache_home)
        need(type(seconds) is int and 15<=seconds<=300,"WATCH_INTERVAL_BOUND")
        need(self.targets!=self.source and not self.targets.is_relative_to(self.source)
             and self.cache_home!=self.targets and not self.cache_home.is_relative_to(self.targets),
             "WATCH_SEPARATE_TARGETS_AND_CACHE_REQUIRED")
        self.seconds=seconds; self.probe=probe; self.read_cards=read_cards; self.graph_check=graph_check
        self.policy_check=policy_check
        self.stop_event=threading.Event(); self.thread=None

    def staged(self,sha,db,authorized):
        need(isinstance(sha,str) and plan.SHA.fullmatch(sha),"WATCH_EXACT_PUBLISHED_PIN_REQUIRED")
        target=physical_directory(self.targets/("GMCForgeClaimsHost-"+sha))
        need(target.parent==self.targets and target!=self.source,"WATCH_EXACT_STAGED_CHECKOUT_REQUIRED")
        clean(target,sha)
        need(git_read(target,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD",
             "WATCH_STAGED_CHECKOUT_MUST_BE_DETACHED")
        index,graph_sha=protocol.resolve_rollover_index(target,sha,self.cache_home)
        new=protocol.Claims(target,sha,db,index,authorized)
        new.watch_graph_sha=graph_sha
        need(self.policy_check(new) is True,"WATCH_RUNTIME_POLICY_UNVERIFIED")
        return new

    def target(self,current,sha):
        return self.staged(sha,current.db,current.authorized)

    def check_recovered(self,new):
        active=recovery_members(new);validate_grants(new,active)
        validate_cards(new,active,self.read_cards)
        need(self.graph_check(new,active) is True,"WATCH_RECOVERY_GRAPH_NOT_VERIFIED")
        need(durable_pin(new.db)==new.sha,"WATCH_RECOVERY_PIN_CHANGED")
        return new

    def bootstrap(self,start_repo,start_sha,db_path,index_path,grants_path):
        # Read the durable pin FIRST. A verified old checkout/index can have
        # been retired after advance; never require it to recover the current
        # exact prepared target. The DB, configured owner grants and trusted
        # staging root remain the authority. Never select remote current HEAD.
        safe_environment()
        need(isinstance(start_sha,str) and plan.SHA.fullmatch(start_sha) and Path(start_repo).is_absolute(),
             "WATCH_START_CONFIG_UNVERIFIED")
        reject_rewrites(self.source)
        source_head=git_read(self.source,"rev-parse","--verify","HEAD^{commit}").strip()
        protocol.identity(self.source,source_head)
        db=protocol.local_db(db_path,self.source);sha=durable_pin(db)
        authorized=protocol.grants(protocol.file_json(grants_path,self.source))
        if sha==start_sha and Path(start_repo).is_dir() and index_path and Path(index_path).is_file():
            root=protocol.identity(start_repo,sha);clean(root,sha)
            current=protocol.Claims(root,sha,db,index_path,authorized)
            active=recovery_members(current);validate_grants(current,active)
            need(current.index_verify(root,current.index,sha) is True,"WATCH_START_INDEX_NOT_VERIFIED")
            return current
        new=self.staged(sha,db,authorized)
        if sha!=start_sha:
            need(git_read(new.root,"merge-base",start_sha,sha).strip()==start_sha,"WATCH_RECOVERY_NOT_FAST_FORWARD")
        return self.check_recovered(new)

    def recover(self,current):
        # A committed pin may survive process interruption before listener swap.
        # Recover only the exact durable target; never replay or roll back DB.
        sha=durable_pin(current.db)
        if sha==current.sha: return current
        new=self.target(current,sha); fast_forward(current,new)
        return self.check_recovered(new)

    def tick(self,server):
        current=server.claims
        recovered=self.recover(current)
        if recovered is not current:
            server.claims=recovered
            return {"status":"WATCH_RECOVERED","repoSha":recovered.sha}
        published=lambda:self.probe(self.source)
        sha=published()
        if sha==current.sha: return {"status":"WATCH_CURRENT","repoSha":sha}
        # Phase 3 publication/rebind is deliberately absent. Any group
        # reservation fences rollover, including before target preparation.
        need(all(unit["kind"]=="ordinary" for unit in read_recovery_units(current)),
             "GROUP_PUBLICATION_PHASE_NOT_AVAILABLE")
        if self.prepare: prepare_host(self,current,sha)
        new=self.target(current,sha)
        result=compatible_rollover(current,new,published,read_cards=self.read_cards,graph_check=self.graph_check,
                                   policy_check=self.policy_check)
        # The old Claims instance is fenced by the committed registry pin;
        # credentials, TLS listener, endpoint and enrollment limiter unchanged.
        server.claims=new
        return result

    def run(self,server,report):
        last=None
        while not self.stop_event.is_set():
            try: result=self.tick(server)
            except plan.Refusal as exc: result=protocol.hold(str(exc))
            except (ValueError,OSError,sqlite3.Error,TypeError,KeyError,RecursionError):
                result=protocol.hold("WATCH_PROOF_OR_TARGET_UNAVAILABLE")
            if result!=last:
                report(result); last=result
            self.stop_event.wait(self.seconds)

    def start(self,server,report):
        need(self.thread is None,"WATCH_ALREADY_STARTED")
        self.thread=threading.Thread(target=self.run,args=(server,report),name="forge-compatible-watch",daemon=True)
        self.thread.start()

    def stop(self):
        self.stop_event.set()
        if self.thread is not None:self.thread.join(1)
