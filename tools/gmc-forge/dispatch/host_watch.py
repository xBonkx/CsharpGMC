"""Opt-in host-only compatible pin advance; no claim revocation or task execution.

Only published, already prepared exact checkouts and deterministic existing
verified indexes are eligible. No checkout, fetch, index build or remote
mutation is performed here. The durable registry pin is the restart authority.
"""
from __future__ import annotations

import hashlib
import json
import os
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


def clean(root, sha):
    protocol.identity(root, sha)
    # Full pinned checkout, not just the files which happen to be indexed.
    need(not plan.git(root, "status", "--porcelain=v1", "-z", "--untracked-files=all"),
         "WATCH_DIRTY_CHECKOUT")


def fast_forward(old, new):
    need(old.sha != new.sha and old.root != new.root, "WATCH_DISTINCT_PINS_REQUIRED")
    need(plan.git(new.root, "merge-base", old.sha, new.sha).strip() == old.sha,
         "WATCH_NOT_FAST_FORWARD")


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


def validate_cards(registry, active, read_cards=plan.read_task_cards):
    if not active: return {}
    result=read_cards(registry.root,registry.sha,active)
    need(set(result)=={c["id"] for c in active}, "WATCH_CARD_SET_UNVERIFIED")
    for row in active:
        card=result[row["id"]]
        # The existing durable claim supplies continuation authority only for
        # this exact task, owner and scope. No new dispatch or priority grant.
        reported=card.get("task",{}).get("reportedPriority")
        current=dict(row,priority=reported if reported else "P3",continuationConfirmed=True)
        need(plan.task_gate(current,card) is None, "WATCH_CURRENT_TASK_NOT_REVALIDATED")
    return result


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
        tree=plan.git(registry.root,"ls-tree","-z",registry.sha,"--",*batch)
        tracked=plan.git(registry.root,"ls-files","-v","-z","--",*batch)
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


def prove_compatibility(old,new,active,published,*,read_cards=plan.read_task_cards,graph_check=verify_graph):
    clean(old.root,old.sha); clean(new.root,new.sha); fast_forward(old,new)
    need(old.db==new.db and old.authorized==new.authorized,"WATCH_REGISTRY_OR_GRANTS_CHANGED")
    validate_grants(old,active); validate_grants(new,active)
    old_cards=validate_cards(old,active,read_cards); new_cards=validate_cards(new,active,read_cards)
    moved=[]
    for row in active:
        need(card_identity(old_cards[row["id"]])==card_identity(new_cards[row["id"]]),
             "WATCH_TASK_CARD_CHANGED")
        checked=plan.scope(new.root,row,claim=True)
        need(dict(checked,scopeConfirmed=True,claimId=row["claimId"],repoSha=old.sha)==row,
             "WATCH_SCOPE_NORMALIZATION_CHANGED")
        need(not any(plan.conflict(checked,prior) for prior in moved),"WATCH_SCOPE_CONFLICT")
        moved.append(checked)
    paths={path for row in active for path in row["writePaths"]+row["readPaths"]}
    previous=tree_entries(old,paths); following=tree_entries(new,paths)
    need(previous==following,"WATCH_CLAIMED_BLOB_OR_MODE_CHANGED")
    need(all(previous[path] is not None for row in active for path in row["readPaths"]),
         "WATCH_DECLARED_READ_BLOB_MISSING")
    # Fresh published pin immediately before the final exact graph proof.
    # A slow proof may not use an arbitrarily old remote observation.
    need(published()==new.sha,"WATCH_PUBLISHED_MAIN_CHANGED")
    observed=time.monotonic()
    need(graph_check(new,active) is True,"WATCH_NEW_GRAPH_NOT_VERIFIED")
    clean(old.root,old.sha); clean(new.root,new.sha)
    need(time.monotonic()-observed<=30,"WATCH_PUBLISHED_PROOF_EXPIRED")


def compatible_rollover(old,new,published,*,read_cards=plan.read_task_cards,graph_check=verify_graph):
    """Compare a complete read snapshot, then revalidate under the write lock.

    This is deliberately separate from the existing empty-only rollover API.
    Only the registry SHA changes; every raw claim row and UUID remains intact.
    SQLite FULL synchronous transaction is the atomic recovery boundary.
    """
    need(old.db==new.db and old.authorized==new.authorized,"WATCH_REGISTRY_OR_GRANTS_CHANGED")
    clean(old.root,old.sha); clean(new.root,new.sha); fast_forward(old,new)
    need(published()==new.sha,"WATCH_PUBLISHED_MAIN_CHANGED")
    before,active=read_snapshot(old)
    db=old.connect()
    try:
        db.execute("BEGIN IMMEDIATE")
        locked,locked_active=snapshot(old,db)
        need(locked==before and locked_active==active,"WATCH_CLAIMS_CHANGED_RETRY_LATER")
        prove_compatibility(old,new,locked_active,published,read_cards=read_cards,graph_check=graph_check)
        updated=db.execute("UPDATE registry SET sha=? WHERE singleton=1 AND repo=? AND sha=? AND version=1",
                           (new.sha,protocol.REPO_ID,old.sha))
        need(updated.rowcount==1,"WATCH_REGISTRY_PIN_CHANGED")
        after,after_active=snapshot(new,db)
        need(after==before and after_active==[dict(row,repoSha=new.sha) for row in active],
             "WATCH_DURABLE_SCOPE_CHANGED")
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
    head=plan.git(source,"rev-parse","--verify","HEAD").strip()
    protocol.identity(source,head)
    configured=plan.git(source,"config","--get","remote.origin.url").strip()
    effective=plan.git(source,"remote","get-url","origin").strip()
    need(effective.casefold()==configured.casefold(),"WATCH_REMOTE_URL_REWRITE_DENIED")
    env=dict(os.environ,GIT_NO_LAZY_FETCH="1",GIT_OPTIONAL_LOCKS="0",GIT_TERMINAL_PROMPT="0",GCM_INTERACTIVE="Never")
    try:
        run=subprocess.run(["git","--no-optional-locks","-C",str(source),"ls-remote","--exit-code","--refs","origin","refs/heads/main"],
                           stdin=subprocess.DEVNULL,capture_output=True,timeout=15,check=False,env=env)
    except (OSError,subprocess.TimeoutExpired): plan.fail("WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    need(run.returncode==0 and len(run.stdout)<=256,"WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    try: parts=run.stdout.decode("ascii").strip().split("\t")
    except UnicodeError: plan.fail("WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    need(len(parts)==2 and plan.SHA.fullmatch(parts[0]) and parts[1]=="refs/heads/main",
         "WATCH_PUBLISHED_MAIN_UNAVAILABLE")
    return parts[0]


class HostWatch:
    def __init__(self,source,targets,cache_home,seconds=60,*,probe=published_main,
                 read_cards=plan.read_task_cards,graph_check=verify_graph):
        self.source=physical_directory(source); self.targets=physical_directory(targets)
        self.cache_home=physical_directory(cache_home)
        need(type(seconds) is int and 15<=seconds<=300,"WATCH_INTERVAL_BOUND")
        need(self.targets!=self.source and not self.targets.is_relative_to(self.source)
             and self.cache_home!=self.targets and not self.cache_home.is_relative_to(self.targets),
             "WATCH_SEPARATE_TARGETS_AND_CACHE_REQUIRED")
        self.seconds=seconds; self.probe=probe; self.read_cards=read_cards; self.graph_check=graph_check
        self.stop_event=threading.Event(); self.thread=None

    def target(self,current,sha):
        need(isinstance(sha,str) and plan.SHA.fullmatch(sha),"WATCH_EXACT_PUBLISHED_PIN_REQUIRED")
        target=physical_directory(self.targets/("GMCForgeClaimsHost-"+sha))
        need(target.parent==self.targets and target!=self.source,"WATCH_EXACT_STAGED_CHECKOUT_REQUIRED")
        clean(target,sha)
        need(plan.git(target,"rev-parse","--abbrev-ref","HEAD").strip()=="HEAD",
             "WATCH_STAGED_CHECKOUT_MUST_BE_DETACHED")
        index,graph_sha=protocol.resolve_rollover_index(target,sha,self.cache_home)
        new=protocol.Claims(target,sha,current.db,index,current.authorized)
        new.watch_graph_sha=graph_sha
        return new

    def recover(self,current):
        # A committed pin may survive process interruption before listener swap.
        # Recover only the exact durable target; never replay or roll back DB.
        sha=durable_pin(current.db)
        if sha==current.sha: return current
        new=self.target(current,sha); fast_forward(current,new)
        _,active=read_snapshot(new); validate_grants(new,active)
        validate_cards(new,active,self.read_cards)
        need(self.graph_check(new,active) is True,"WATCH_RECOVERY_GRAPH_NOT_VERIFIED")
        need(durable_pin(new.db)==sha,"WATCH_RECOVERY_PIN_CHANGED")
        return new

    def tick(self,server):
        current=server.claims
        recovered=self.recover(current)
        if recovered is not current:
            server.claims=recovered
            return {"status":"WATCH_RECOVERED","repoSha":recovered.sha}
        published=lambda:self.probe(self.source)
        sha=published()
        if sha==current.sha: return {"status":"WATCH_CURRENT","repoSha":sha}
        new=self.target(current,sha)
        result=compatible_rollover(current,new,published,read_cards=self.read_cards,graph_check=self.graph_check)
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
