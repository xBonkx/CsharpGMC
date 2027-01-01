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


def durable_pin(db):
    """One read-only exact row, never create, reset or recover from a guess."""
    need(db.is_file(), "CLAIMS_REGISTRY_NOT_INITIALIZED")
    conn=sqlite3.connect(db.as_uri()+"?mode=ro", uri=True, timeout=10)
    try: rows=conn.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()
    finally: conn.close()
    need(len(rows)==1 and rows[0][0:2]==(1,protocol.REPO_ID) and rows[0][3]==1
         and isinstance(rows[0][2],str) and plan.SHA.fullmatch(rows[0][2]),
         "WATCH_REGISTRY_IDENTITY_UNVERIFIED")
    return rows[0][2]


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


def compatible_rollover(old,new,published,*,read_cards=plan.read_task_cards,graph_check=verify_graph,
                        policy_check=runtime_policy_matches):
    """Immutable proof outside lock, short exact CAS, byte-identical scope rows."""
    need(old.db==new.db and old.authorized==new.authorized,"WATCH_REGISTRY_OR_GRANTS_CHANGED")
    clean(old.root,old.sha); clean(new.root,new.sha); fast_forward(old,new)
    need(published()==new.sha,"WATCH_PUBLISHED_MAIN_CHANGED")
    before,active=read_snapshot(old)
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
        need(db.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()==[(1,protocol.REPO_ID,old.sha,1)]
             and raw_rows(db)==before,"WATCH_CLAIMS_CHANGED_RETRY_LATER")
        bounded=lambda root,*args:bounded_git(deadline,root,*args)
        final_clean(old,origins[0],bounded);final_clean(new,origins[1],bounded)
        need(proof_stamps(old,new,git=bounded,deadline=deadline)==stamp,"WATCH_PROOF_ARTIFACT_CHANGED")
        need(time.monotonic()<=deadline,"WATCH_FINAL_PROOF_BUSY")
        updated=db.execute("UPDATE registry SET sha=? WHERE singleton=1 AND repo=? AND sha=? AND version=1",
                           (new.sha,protocol.REPO_ID,old.sha))
        need(updated.rowcount==1,"WATCH_REGISTRY_PIN_CHANGED")
        need(db.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()==[(1,protocol.REPO_ID,new.sha,1)]
             and raw_rows(db)==before,"WATCH_DURABLE_SCOPE_CHANGED")
        need(time.monotonic()<=deadline,"WATCH_FINAL_PROOF_BUSY")
        db.commit()
        digest=hashlib.sha256(json.dumps(before,ensure_ascii=True,separators=(",",":")).encode("ascii")).hexdigest()
        return {"status":"COMPATIBLE_ROLLED_OVER","previousRepoSha":old.sha,"repoSha":new.sha,
                "claimCount":len(before),"scopeRowsSha256":digest,"claimRowsPreserved":True}
    except BaseException:
        db.rollback(); raise
    finally: db.close()


def physical_directory(value):
    p=Path(value)
    need(p.is_absolute() and not p.anchor.startswith(("\\\\","//")) and p.is_dir()
         and p.resolve(strict=True)==p,"WATCH_PHYSICAL_LOCAL_DIRECTORY_REQUIRED")
    for part in (*p.parents,p):
        need(not part.is_symlink() and not getattr(part,"is_junction",lambda:False)(),
             "WATCH_LINKED_DIRECTORY_DENIED")
    return p


def published_main(source):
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
                           stdin=subprocess.DEVNULL,capture_output=True,timeout=15,check=False,env=env)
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


def ensure_exact(root,sha,cache):
    # Manager uses its installed trusted engine. Reread the deterministic proof
    # after ensure, including on a cache hit.
    import sys
    directory=str(Path(__file__).resolve().parents[1]/"index_manager")
    if directory not in sys.path: sys.path.insert(0,directory)
    from manager import manage
    result=manage(root,cache,ensure=True)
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
    ensure_exact(target,sha,watch.cache_home)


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
        _,active=read_snapshot(new);validate_grants(new,active)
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
            _,active=read_snapshot(current);validate_grants(current,active)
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
