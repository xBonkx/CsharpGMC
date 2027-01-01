"""Trusted installed scenario catalog and bounded exact Git references (no graph or test runner)."""
from __future__ import annotations

import importlib.util
import hashlib
from collections import Counter
import json
from pathlib import Path, PurePosixPath
import re

HERE = Path(__file__).resolve().parent
MCP = HERE.parents[1] / "dev-index" / "mcp"
REGISTRY = HERE / "scenario_refs.json"
MAX_BLOB = 3 * 1024 * 1024
MAX_PINNED_BYTES = 8 * 1024 * 1024
MAX_PINNED_FILES = 64
MAX_BYTES = 32768
MAX_REGISTRY = 64 * 1024
BACKEND_REVIEW_BLOCKED = "BLOCKED_BACKEND_REVIEW_REQUIRED"
ASSERTION_REVIEW_BLOCKED = "BLOCKED_ASSERTION_MAPPING_REVIEW_REQUIRED"
MANAGED_FIXTURE_BOUNDARY = ("Use only the sole coordinator-designated existing QA DB (Test_Home on the current managed stand), "
                            "with exact native Jbase/CT, current owner, deployment, epoch and reviewed one-attempt managed admission. "
                            "Legacy fresh-J0-only runners stay BLOCKED until reviewed adaptation. No duplicate DB; never create, restore, "
                            "reset to J0, or replay a database to obtain acceptance. The legacy fixturePolicy label is not authorization.")
TASK_ID = re.compile(r"(?:[A-Z]+(?:-[A-Z]+)*-?[0-9]+|[0-9]+)(?:\.[0-9]+)*\Z",re.I)
ACCEPT_ID = re.compile(r"(?:[5-9]\d{2}|A[1-9]\d{3,})\Z",re.I)
HEX64 = re.compile(r"[0-9a-f]{64}\Z")
SHA = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64})\Z")
SOURCE_PREFIXES = ("src/GmcSmeta.App/", "src/GmcSmeta.Core/", "tests/GmcSmeta.App.Checks/")
MODULE = None


def shared_git():
    """Import the existing Git reader from the installed tool, never the queried checkout."""
    global MODULE
    if MODULE is None:
        spec = importlib.util.spec_from_file_location("_gmc_scenario_shared_index", MCP / "index_store.py")
        if not spec or spec.loader is None:
            raise ValueError("installed index reader unavailable")
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        MODULE = mod
    return MODULE.git


def key(value):
    if not isinstance(value, str) or not value.strip() or len(value) > 120 or any(ord(c)<32 for c in value):
        raise ValueError("one exact scenario ID required")
    return re.sub(r"^№\s+", "№", value.strip()).casefold()


def safe_path(value, source=False):
    if (not isinstance(value,str) or len(value)>220 or "\\" in value or ":" in value or "\0" in value or
            value.startswith("/") or any(p in {"",".",".."} for p in value.split("/"))):
        return False
    if source:
        return value.startswith(SOURCE_PREFIXES) and PurePosixPath(value).suffix==".cs"
    return value.startswith("docs/") and PurePosixPath(value).suffix==".md"


def check_reference(ref, anchor_field, source=False):
    if not isinstance(ref,dict) or not safe_path(ref.get("path"),source):
        raise ValueError("invalid pinned reference path")
    anchor=ref.get(anchor_field)
    if not isinstance(anchor,str) or not anchor.strip() or len(anchor)>700 or any(ord(c)<32 for c in anchor):
        raise ValueError("invalid exact locator")


def validate_catalog(catalog):
    if (not isinstance(catalog,dict) or catalog.get("schemaVersion")!=1 or
        not isinstance(catalog.get("scenarios"),list) or not 1<=len(catalog["scenarios"])<=64):
        raise ValueError("invalid scenario reference registry")
    seen=set(); planned_tasks=set()
    for row in catalog["scenarios"]:
        if not isinstance(row,dict):
            raise ValueError("invalid scenario row")
        variant=key(row.get("variantId"))
        if variant in seen:
            raise ValueError("duplicate stable variant ID")
        seen.add(variant)
        aliases=row.get("aliases")
        if not isinstance(aliases,list) or len(aliases)>8:
            raise ValueError("invalid scenario aliases")
        for a in aliases:
            key(a)
        key(row.get("contextId"))
        label=row.get("feature")
        if not isinstance(label,str) or len(label)>180 or any(ord(c)<32 for c in label):
            raise ValueError("invalid feature label")
        # Optional deny-only metadata: absence preserves older reference plans.
        # A catalog row can document a missing backend, never grant admission.
        if "backendReviewRequired" in row and row["backendReviewRequired"] is not True:
            raise ValueError("backendReviewRequired must be true when present")
        check_reference(row.get("taskReference"),"locator")
        entries=row.get("entryReferences")
        if not isinstance(entries,list) or not 1<=len(entries)<=8:
            raise ValueError("invalid entry references")
        for entry in entries:
            check_reference(entry,"signature",True)
        check_reference(row.get("testReference"),"signature",True)
        runner=row.get("runner")
        check_reference(runner,"signature",True)
        if (runner["path"]!="tests/GmcSmeta.App.Checks/Program.cs" or
            not re.fullmatch(r"--[a-z0-9-]{1,90}",str(runner.get("flag",""))) or
            ('"'+runner["flag"]+'"') not in runner["signature"]):
            raise ValueError("invalid existing runner selector")
        historical=row.get("historicalReference")
        check_reference(historical,"anchor")
        if not SHA.fullmatch(str(historical.get("commit",""))):
            raise ValueError("historical reference must use an immutable Git SHA")
        if historical.get("kind") not in {"explicit-historical-pass","residual-record"}:
            raise ValueError("unknown historical proof reference kind")
        if historical["kind"]=="explicit-historical-pass":
            identity=historical.get("acceptanceId")
            key(identity)
            marker=historical.get("passMarker")
            if (not isinstance(marker,str) or len(marker)>120 or
                not re.search(r"\b"+re.escape(identity)+r"\b",marker) or
                not re.fullmatch(r"\*\*[^\r\n*]+\*\*\s*[-–—]\s*PASS",marker)):
                raise ValueError("explicit historical PASS marker required")
        assertions=row.get("acceptanceAssertions",[])
        if not isinstance(assertions,list) or len(assertions)>8:
            raise ValueError("invalid explicit acceptance assertion mappings")
        mapped=set()
        for assertion in assertions:
            if not isinstance(assertion,dict) or set(assertion)!={"taskId","criterionSha256","assertionReference"}:
                raise ValueError("invalid exact acceptance assertion mapping")
            task=exact_task_id(assertion["taskId"])
            if not task or not ACCEPT_ID.fullmatch(task) or task in mapped or not HEX64.fullmatch(str(assertion["criterionSha256"])):
                raise ValueError("distinct numbered acceptance ID and exact criterion digest required")
            mapped.add(task)
            check_reference(assertion["assertionReference"],"signature",True)
        planned=row.get("plannedCases",[])
        if not isinstance(planned,list) or len(planned)>8 or ("plannedCases" in row and not planned):
            raise ValueError("invalid planned case mappings")
        if planned and (row.get("backendReviewRequired") is not True or assertions or
                        historical["kind"]!="residual-record" or row.get("fixturePolicy")!="managed-existing-native-owner-one-attempt"):
            raise ValueError("planned cases are deny-only managed source scaffolds, not asserted acceptance")
        case_ids=set()
        for case in planned:
            if not isinstance(case,dict) or set(case)!={"taskId","criterionSha256","caseIds","caseReference","residuals"}:
                raise ValueError("invalid exact planned case mapping")
            task=exact_task_id(case["taskId"])
            if not task or not ACCEPT_ID.fullmatch(task) or task in planned_tasks or not HEX64.fullmatch(str(case["criterionSha256"])):
                raise ValueError("distinct planned task and exact criterion digest required")
            planned_tasks.add(task)
            ids=case["caseIds"]; residuals=case["residuals"]
            if (not isinstance(ids,list) or not 1<=len(ids)<=20 or
                any(not isinstance(i,str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,80}",i) or i in case_ids for i in ids) or len(set(ids))!=len(ids)):
                raise ValueError("distinct exact planned case IDs required")
            case_ids.update(ids)
            if (not isinstance(residuals,list) or not 1<=len(residuals)<=8 or
                any(not isinstance(x,str) or not x.strip() or len(x)>240 or any(ord(c)<32 for c in x) for x in residuals)):
                raise ValueError("explicit bounded outstanding criteria required")
            check_reference(case["caseReference"],"signature",True)
        if row.get("fixturePolicy")!="fresh-approved-isolated-native-fixture" and not planned:
            raise ValueError("fixture isolation policy required")
    return catalog


def load_catalog():
    with REGISTRY.open("rb") as stream:
        raw = stream.read(MAX_REGISTRY+1)
    if len(raw)>MAX_REGISTRY:
        raise ValueError("scenario reference registry too large")
    return validate_catalog(json.loads(raw.decode("utf-8-sig")))


def select(catalog, value):
    query=key(value)
    task=exact_task_id(value)
    return [r for r in catalog["scenarios"] if query in {key(r["variantId"]),*(key(a) for a in r["aliases"])}
            or (task and task in {exact_task_id(a["taskId"]) for a in [*r.get("acceptanceAssertions",()),*r.get("plannedCases",())]})]


def for_context(catalog, value):
    """Exact canonical task lookup; discovery only, never pick a runner by parent ID."""
    query=key(value)
    return [r for r in catalog["scenarios"] if key(r["contextId"])==query]


def describe_context_variants(catalog, value, limit):
    variants=for_context(catalog,value)
    if not variants:
        return None
    cap=min(limit,8)
    return {"status":"VARIANTS_AVAILABLE","candidateCount":len(variants),
            "variants":[{"variantId":r["variantId"],"feature":r["feature"]} for r in variants[:cap]],
            "variantCandidatesTruncated":len(variants)>cap,
            "executionAllowed":False,"currentPass":False}


class Pinned:
    def __init__(self, path):
        self.root=Path(path).resolve(strict=True)
        self.git=shared_git()
        if Path(self.git(self.root,"rev-parse","--show-toplevel").strip()).resolve(strict=True)!=self.root:
            raise ValueError("repo must be exact checkout root")
        self.sha=self.git(self.root,"rev-parse","--verify","HEAD").strip()
        if not SHA.fullmatch(self.sha):
            raise ValueError("invalid repo SHA")
        self._init_blob_cache()

    def _init_blob_cache(self):
        # Request-local only: pinned commits are immutable. Never cache dirty
        # state, HEAD or failures; next invocation always reads its own tree.
        self._blobs={}
        self._blob_bytes=0

    @classmethod
    def from_route_repo(cls, root):
        """Reuse the already verified route checkout/HEAD and its Git reader."""
        result=cls.__new__(cls)
        result.root=root.root
        result.sha=root.sha
        result.git=lambda _path,*args: root.git(*args).decode("utf-8","strict")
        result._init_blob_cache()
        return result

    def blob(self, sha, path, source=False):
        if not SHA.fullmatch(sha) or not safe_path(path,source):
            return None
        key=(sha,path)
        if key in self._blobs:
            return self._blobs[key]
        try:
            row=self.git(self.root,"ls-tree","-z",sha,"--",path).rstrip("\0")
            if "\0" in row or not row:
                return None
            meta, name=row.split("\t",1)
            mode, kind, oid=meta.split()
            if name!=path or mode not in {"100644","100755"} or kind!="blob" or not SHA.fullmatch(oid):
                return None
            size=int(self.git(self.root,"cat-file","-s",oid).strip())
            if not 0<=size<=MAX_BLOB:
                return None
            raw=self.git(self.root,"cat-file","blob",oid)
            if len(raw.encode("utf-8"))!=size:
                return None
            lines=tuple(raw.splitlines())
            # Count raw bytes plus conservative per-line overhead. Once the
            # cache is full the exact uncached read path remains available.
            cost=size+64*len(lines)
            if len(self._blobs)<MAX_PINNED_FILES and self._blob_bytes+cost<=MAX_PINNED_BYTES:
                self._blobs[key]=lines
                self._blob_bytes+=cost
            return lines
        except (ValueError,OSError,UnicodeError):
            return None

    def dirty(self, paths):
        return set(self.git(self.root,"diff","--no-ext-diff","--no-textconv","--name-only","-z",self.sha,
                            "--",*paths).split("\0"))-{""}

    def locate(self, reference, field, source=False, sha=None):
        revision=sha or self.sha
        result={"file":reference["path"],"revision":revision,"resolution":"unresolved",
                "evidence":"pinned Git literal, not a semantic call edge"}
        lines=self.blob(revision,reference["path"],source)
        if lines is None:
            result["reason"]="missing, not a regular Git blob or outside size limit"
            return result
        anchor=reference[field]
        # Method/runner signatures are exact line content (ignoring indentation).
        # Document anchors are exact literal occurrences; multiple occurrences are ambiguous.
        locations=[i for i,line in enumerate(lines,1) if
                   (line.strip()==anchor if source else anchor in line)]
        if len(locations)!=1:
            result.update(reason="exact locator missing or ambiguous",matches=len(locations))
            return result
        line=locations[0]
        result.update(resolution="resolved",line=line)
        if source:
            result["signature"]=anchor
        return result

    def historical(self, ref):
        result=self.locate(ref,"anchor",sha=ref["commit"])
        result.update(kind=ref["kind"],currentPass=False)
        if result["resolution"]!="resolved":
            result["historicalStatus"]="proof reference unresolved"
            return result
        if ref["kind"]=="explicit-historical-pass":
            lines=self.blob(ref["commit"],ref["path"])
            anchor_line=lines[result["line"]-1] if lines else ""
            # Exact ID and explicit PASS must occur together on the anchored evidence line.
            if re.search(re.escape(ref["passMarker"])+r"(?!\w)",anchor_line):
                result["historicalStatus"]="documented historical PASS for scoped ID"
            else:
                result.update(resolution="unresolved",historicalStatus="explicit historical PASS unresolved",
                              reason="anchored line does not state PASS for exact ID")
        else:
            result["historicalStatus"]="residual record reference present; not a native PASS assertion"
        return result



def resolve_references(root, ref, *, compact=False, limit=8):
    """Single exact-literal resolver shared by verify_plan, context_pack and scenario_refs.

    A returned pointer never claims a semantic call, successful current test or
    permission to run an isolated fixture. The catalog is trusted installed metadata.
    """
    planned=ref.get("plannedCases",())
    sources=ref["entryReferences"]+[ref["testReference"],ref["runner"]]+[a["caseReference"] for a in planned]
    all_entries=[root.locate(x,"signature",True) for x in ref["entryReferences"]]
    task=root.locate(ref["taskReference"],"locator")
    test=root.locate(ref["testReference"],"signature",True)
    runner=root.locate(ref["runner"],"signature",True)
    history=root.historical(ref["historicalReference"])
    dirty=sorted(root.dirty([x["path"] for x in sources]+[ref["taskReference"]["path"]]))
    case_pointers=[root.locate(a["caseReference"],"signature",True) for a in planned]
    checks=all_entries+[task,test,runner]+case_pointers
    state=("BLOCKED_SOURCE_REFERENCE" if dirty or any(x["resolution"]!="resolved" for x in checks)
           else "BLOCKED_HISTORICAL_REFERENCE" if history["resolution"]!="resolved" else "POINTERS_RESOLVED")
    if compact:
        def pointer(r, historical=False):
            fields=("file","line","resolution","reason")
            if historical:
                fields+=("revision","kind","historicalStatus","currentPass")
            return {k:r[k] for k in fields if k in r}
        entry_rows=[pointer(x) for x in all_entries[:limit]]
        task,test,runner,history=pointer(task),pointer(test),pointer(runner),pointer(history,True)
    else:
        entry_rows=all_entries
    result={"variantId":ref["variantId"],"feature":ref["feature"],"canonicalContextId":ref["contextId"],
            "repoSha":root.sha,"runnerFlag":ref["runner"]["flag"],"fixturePolicy":ref["fixturePolicy"],
            "fixturePolicyBoundary":MANAGED_FIXTURE_BOUNDARY,
            "status":state,"currentPass":False,"executionAllowed":False,
            "taskReference":task,"entryReferences":entry_rows,"testReference":test,
            "runnerReference":runner,"historicalReference":history,
            "changedSourcePaths":dirty,
            "entryReferencesTruncated":len(entry_rows)<len(all_entries),
            "evidence":"exact pinned Git literal pointers; no current test/SQL/acceptance execution"}
    if ref.get("backendReviewRequired") is True:
        result.update(backendReviewRequired=True,executionStatus=BACKEND_REVIEW_BLOCKED)
    return result


def lookup_at(root, catalog, task_id, limit=8):
    """Resolve one exact ID on an existing pinned snapshot; never choose a runner from a parent-only discovery list."""
    if type(limit) is not int or not 1<=limit<=8:
        raise ValueError("limit must be 1..8")
    key(task_id)
    matches=select(catalog,task_id)
    canonical=task_id
    if len(matches)==1:
        canonical=matches[0]["contextId"]
        refs=resolve_references(root,matches[0],compact=True,limit=limit)
    elif len(matches)>1:
        refs={"status":"AMBIGUOUS_VARIANT","candidateCount":len(matches),
              "candidateIds":[r["variantId"] for r in matches[:limit]],
              "candidateIdsTruncated":len(matches)>limit,
              "executionAllowed":False,"currentPass":False}
    else:
        refs=describe_context_variants(catalog,task_id,limit) or {
            "status":"UNKNOWN_SCENARIO","executionAllowed":False,"currentPass":False}
    return canonical,refs



def exact_task_id(value):
    if not isinstance(value,str):
        return None
    value=re.sub(r"^\u2116\s*", "", value.strip()).upper()
    return value if TASK_ID.fullmatch(value) else None


def digest(value):
    return hashlib.sha256(json.dumps(value,ensure_ascii=True,sort_keys=True,separators=(",",":")).encode("ascii")).hexdigest()


def task_identity(requested,canonical):
    # Numbered aliases never inherit the criterion of a parent R-ID.
    requested_id=exact_task_id(requested)
    return requested_id if requested_id and ACCEPT_ID.fullmatch(requested_id) else exact_task_id(canonical)


def read_exact_card(root, task):
    """Existing installed task-card reader, without scenarios (no recursion or graph)."""
    spec=importlib.util.spec_from_file_location("_gmc_scenario_gap_bridge",MCP/"route_bridge.py")
    if not spec or spec.loader is None:
        return None
    bridge=importlib.util.module_from_spec(spec);spec.loader.exec_module(bridge)
    card=bridge.invoke_todo_card(root.root,task,8,scenarios=False)
    if card.get("repoSha")!=root.sha:
        raise ValueError("task card pin changed while resolving scenario gap")
    return card


def criterion_pointer(root, task, card):
    """Only one exact open committed criterion; never a parent, clipped or historical alias."""
    if not isinstance(card,dict) or card.get("repoSha")!=root.sha or card.get("sourceDocsMissing") or card.get("notes"):
        return None
    meta=card.get("task",{}); records=card.get("records",[])
    if exact_task_id(meta.get("id"))!=task or meta.get("exactRecords")!=1 or len(records)!=1 or meta.get("acceptanceVerified"):
        return None
    record=records[0]; criterion=record.get("criterion",{}); status=meta.get("reportedStatus","")
    if record.get("checkbox")=="checked" or status in {"DONE","PASS","CLOSED","COMPLETED","ACCEPTED"}:
        return None
    if record.get("checkbox")!="unchecked" and status not in {"TODO","OPEN","IN PROGRESS","CODE READY","PARTIAL","BLOCKED","PLANNED","NOT RUN"}:
        return None
    file=record.get("file"); line=record.get("line"); text=criterion.get("text"); partial=criterion.get("partial")
    if not isinstance(text,str) or not text.strip() or type(partial) is not bool or not safe_path(file) or type(line) is not int or line<1:
        return None
    locator=record.get("acceptanceLocator",{}); relevant={file}; continuation=None
    if ACCEPT_ID.fullmatch(task):
        if locator.get("id")!=task or not HEX64.fullmatch(str(locator.get("criterionBlockSha256",""))) or not safe_path(locator.get("indexFile")):
            return None
        relevant.add(locator["indexFile"]); sha=locator["criterionBlockSha256"]; basis="exact indexed acceptance block"
        # Cards abbreviate the display excerpt at 650 chars. Recover the exact
        # committed literal, not a guessed continuation of a clipped excerpt.
        lines=root.blob(root.sha,file); first=locator.get("anchorLine"); last=locator.get("lastLine")
        anchor=locator.get("anchor"); token=f'<a id="s01-accept-{task.lower()}"></a>'
        if (lines is None or type(first) is not int or type(last) is not int or not 1<=first<=line<=last<=len(lines)
                or anchor!="s01-accept-"+task.lower() or token not in lines[first-1].casefold()):
            return None
        block=lines[first-1:last]
        if sum(x.casefold().count(token) for x in block)!=1 or hashlib.sha256("\n".join(block).encode("utf-8")).hexdigest()!=sha:
            return None
        checks=[(first+i,x) for i,x in enumerate(block) if re.match(r"^\s*[-*] \[[ xX]\]",x)]
        if not checks or len(checks)!=locator.get("checklistCount") or checks[0][0]!=line or not re.match(r"^\s*[-*] \[ \]",checks[0][1]):
            return None
        literal=checks[0][1]
        if (partial and (len(literal)<=len(text) or not literal.startswith(text))) or (not partial and literal!=text):
            return None
        text=literal[:2000]
        if len(literal)>2000 or len(checks)>1:
            continuation={"file":file,"anchor":anchor,"firstLine":first,"lastLine":last,"criterionSha256":sha,
                          "checklistCount":len(checks),"literalChars":len(literal),"reason":"full committed block must be reviewed before assertion reuse"}
    else:
        if partial or len(text)>2000:return None
        lines=root.blob(root.sha,file)
        if lines is None or line>len(lines):return None
        sha=digest([file,lines[line-1],text]);basis="exact tracked record line"
    if relevant.intersection(card.get("dirtyDocs",())):
        return None
    result={"taskId":task,"reportedStatus":status,"file":file,"line":line,"criterionSha256":sha,
            "criterionBasis":basis,"requiredAssertion":text,**({"anchor":locator["anchor"]} if locator.get("anchor") else {})}
    if continuation:result.update(criterionContinuation=continuation,requiresFullCriterionReview=True)
    return result


def script_key(ref):
    return digest(["forge-script-route-v1",ref["runner"],ref["testReference"],ref["fixturePolicy"]])


def variant_key(ref):
    return digest([script_key(ref),ref["entryReferences"],ref["contextId"]])


def mapped_tasks(ref):
    return sorted({task for value in [*ref["aliases"],*(a["taskId"] for a in [*ref.get("acceptanceAssertions",()),*ref.get("plannedCases",())])]
                   if (task:=exact_task_id(value)) and ACCEPT_ID.fullmatch(task)})


def canonical_forge_task(root, task):
    path="docs/DEVTOOLS_TODO.md"; lines=root.blob(root.sha,path) or ()
    found=[i for i,line in enumerate(lines,1) if line.startswith("| "+task+" |")]
    return {"id":task,"file":path,"line":found[0],"registration":"EXISTING_CANONICAL_TODO"} if len(found)==1 else {"id":task,"registration":"REVIEW_CANONICAL_TODO"}


def scenario_gap(root, task, criterion, refs):
    if criterion is None:
        return None
    kind=("SCENARIO_MAPPING_MISSING" if refs.get("status")=="UNKNOWN_SCENARIO" else
          "BACKEND_REVIEW_REQUIRED" if refs.get("backendReviewRequired") is True and refs.get("status")=="POINTERS_RESOLVED" else
          "ASSERTION_MAPPING_REVIEW_REQUIRED" if refs.get("executionStatus")==ASSERTION_REVIEW_BLOCKED else None)
    if kind is None:return None
    # Mapping -> backend stage retains the same key; an unrelated new Git pin
    # never creates another TODO, only a changed exact criterion can do that.
    gap={"gapKey":digest(["forge-scenario-gap-v1",task,criterion["criterionSha256"]]),"repoSha":root.sha,
         "taskId":task,"gapKind":kind,"criterion":criterion,
         "forgeTask":canonical_forge_task(root,"DEV-SCENARIO-03"),"registrationAction":"ATTACH_KEY_ONCE_TO_EXISTING_TASK; NO_AUTOMATIC_WRITE",
         "dispatch":"VERIFY_LIVE_CLAIMS_AND_ACQUIRE_EXACT_SCOPE; DO_NOT_REPLACE_PEER_CLAIM",
         "missing":(["exact scenario catalog mapping; runner/data/admission not yet established"] if kind=="SCENARIO_MAPPING_MISSING" else
                    ["reviewed exact current native backend and immutable managed Jbase/CT one-attempt admission"] if kind=="BACKEND_REVIEW_REQUIRED" else
                    ["exact current criterion-to-native-assertion binding"]),
         "suggestedScope":{"writePaths":["tools/gmc-forge/scenarios/scenario_refs.json"],"readPaths":[criterion["file"]]},
         "fixtureRequirement":MANAGED_FIXTURE_BOUNDARY,
         "requeueWhen":["same exact open criterion and reviewed scenario mapping", "verified current product route/build and exact native backend/data/managed Jbase/CT admission", "coordinator acquired exact nonoverlapping scope; collect real per-ID WPF/SQL evidence"],
         "currentPass":False,"executionAllowed":False,"autoClose":False,"runs":0}
    if gap["forgeTask"]["registration"]!="EXISTING_CANONICAL_TODO":
        gap["registrationAction"]="REVIEW_CANONICAL_TODO; NO_AUTOMATIC_WRITE"
    if kind=="BACKEND_REVIEW_REQUIRED":
        gap["backendTask"]=canonical_forge_task(root,"DEV-TEST-STAND-02")
        gap["backendTask"]["coordination"]="Existing stand owner may hold this scope; wait for live claim coordination, no duplicate backend."
    return gap


def source_witness(root, ref, refs):
    if refs.get("status")!="POINTERS_RESOLVED":return None
    paths=sorted({x["path"] for x in [*ref["entryReferences"],ref["testReference"],ref["runner"],
                                      *(a["assertionReference"] for a in ref.get("acceptanceAssertions",())),*(a["caseReference"] for a in ref.get("plannedCases",()))]})
    if root.dirty(paths):return None
    raw=root.git(root.root,"ls-tree","-z",root.sha,"--",*paths)
    rows={}
    for value in raw.rstrip("\0").split("\0") if raw else []:
        if "\t" not in value:return None
        meta,path=value.split("\t",1); parts=meta.split()
        if path not in paths or path in rows or len(parts)!=3 or parts[0] not in {"100644","100755"} or parts[1]!="blob" or not SHA.fullmatch(parts[2]):return None
        rows[path]=parts
    return digest(rows) if set(rows)==set(paths) else None


def reuse_plan(root,catalog,ref,refs,criterion,task):
    route_key=script_key(ref); candidates=[x for x in catalog["scenarios"] if script_key(x)==route_key]
    mapping=next((x for x in ref.get("acceptanceAssertions",()) if exact_task_id(x["taskId"])==task),None)
    status="NO_EXPLICIT_ASSERTION_MAPPING"; assertion=None
    if mapping is not None:
        link=mapping["assertionReference"]; pointer=root.locate(link,"signature",True)
        if criterion and not criterion.get("requiresFullCriterionReview") and criterion["criterionSha256"]==mapping["criterionSha256"] and pointer["resolution"]=="resolved" and not root.dirty([link["path"]]):
            status="EXACT_DECLARED_ASSERTION_POINTER";assertion=pointer
        else:status="ASSERTION_MAPPING_STALE_OR_UNVERIFIED"
    variants=[{"variantId":x["variantId"],"variantRouteKey":variant_key(x),"candidateAcceptanceIds":mapped_tasks(x)} for x in candidates[:8]]
    definitions=Counter(digest([variant_key(x),mapped_tasks(x),sorted(key(a) for a in x["aliases"])]) for x in candidates)
    result={"scriptRouteKey":route_key,"variantRouteKey":variant_key(ref),"sourceWitnessSha256":source_witness(root,ref,refs),
            "candidateVariants":variants,"candidateCount":len(candidates),"truncated":len(candidates)>8,
            "duplicateDefinitionCount":sum(n-1 for n in definitions.values() if n>1),"currentTask":criterion or {"taskId":task,"status":"NO_EXACT_CURRENT_OPEN_CRITERION"},
            "assertionMappingStatus":status,"groupedRunAllowed":False,"evidenceReuseAllowed":False,"currentPass":False,
            "requiredForEvidenceReuse":["exact current product SHA, route and source witness", "each exact criterion digest and separately asserted native result", "same verified runner/build, managed target native Jbase/CT, current owner/deployment/epoch and run/target proof", "independent WPF/SQL terminal evidence and full per-ID coverage; missing or changed evidence needs run"],
            "nextAction":"Reuse one script where route keys match; review each assertion and fixture before grouping. Same runner name is not acceptance coverage."}
    if assertion is not None:result["declaredAssertionReference"]=assertion
    planned=next((x for x in ref.get("plannedCases",()) if exact_task_id(x["taskId"])==task),None)
    if planned is not None:
        link=planned["caseReference"]; pointer=root.locate(link,"signature",True)
        exact=bool(criterion and criterion["criterionSha256"]==planned["criterionSha256"] and
                   refs.get("status")=="POINTERS_RESOLVED" and pointer["resolution"]=="resolved" and not root.dirty([link["path"]]))
        result["plannedCases"]={"status":"EXACT_DECLARED_CASE_POINTER_ONLY" if exact else "STALE_OR_UNVERIFIED_CASE_MAPPING",
                                "sourceCoverageStatus":"PARTIAL_SCAFFOLD_ONLY","criterionSha256":planned["criterionSha256"],
                                "caseIds":planned["caseIds"],"caseReference":pointer,"residuals":planned["residuals"],
                                "requiresFullCriterionReview":bool(criterion and criterion.get("requiresFullCriterionReview")),
                                "nativeRuns":0,"currentPass":False,"executionAllowed":False}
    return result


def enrich_refs(root,catalog,requested,canonical,refs,card=None):
    """Shared MCP/CLI gap and script-reuse planning. No writes or dispatch."""
    task=task_identity(requested,canonical)
    if not task:return refs
    matches=select(catalog,requested)
    if len(matches)!=1 and refs.get("status")!="UNKNOWN_SCENARIO":return refs
    if card is None:card=read_exact_card(root,task)
    criterion=criterion_pointer(root,task,card)
    refs=dict(refs)
    if len(matches)==1:
        plan=reuse_plan(root,catalog,matches[0],refs,criterion,task);refs["reusePlan"]=plan
        if plan["assertionMappingStatus"]=="ASSERTION_MAPPING_STALE_OR_UNVERIFIED" and refs.get("backendReviewRequired") is not True:
            refs["executionStatus"]=ASSERTION_REVIEW_BLOCKED
    gap=scenario_gap(root,task,criterion,refs)
    if gap:refs.update(gapCard=gap,gapStatus="EXACT_GAP_REQUIRES_FULL_CRITERION_REVIEW" if criterion.get("requiresFullCriterionReview") else "EXACT_GAP_READY_FOR_COORDINATOR")
    elif refs.get("status")=="UNKNOWN_SCENARIO" or refs.get("executionStatus") in {BACKEND_REVIEW_BLOCKED,ASSERTION_REVIEW_BLOCKED}:
        refs["gapStatus"]="NO_EXACT_CURRENT_OPEN_CRITERION_OR_UNRESOLVED_SOURCE"
    return refs


def reuse_groups(cards):
    groups={}
    for card in cards:
        plan=card.get("scenarioReferences",{}).get("reusePlan",{}); criterion=plan.get("currentTask",{})
        if not plan.get("scriptRouteKey") or not criterion.get("criterionSha256") or criterion.get("requiresFullCriterionReview"):continue
        groups.setdefault(plan["scriptRouteKey"],[]).append({"taskId":criterion["taskId"],"criterionSha256":criterion["criterionSha256"],
            "file":criterion["file"],"line":criterion["line"],"assertionMappingStatus":plan["assertionMappingStatus"],"variantRouteKey":plan["variantRouteKey"]})
    return [{"scriptRouteKey":key,"tasks":rows,"groupedRunAllowed":False,"evidenceReuseAllowed":False,
             "currentPass":False,"nextAction":"Review individual criteria/assertions and compatible fixture; one grouped run only after proof."}
            for key,rows in groups.items() if len({r["taskId"] for r in rows})>1]


def lookup_references(repo, task_id, limit=8):
    """Pinned Git-only scenario evidence; no Roslyn dependency, no runtime admission."""
    if type(limit) is not int or not 1<=limit<=8:
        raise ValueError("limit must be 1..8")
    key(task_id)
    root=Pinned(repo)
    catalog=load_catalog();canonical,refs=lookup_at(root,catalog,task_id,limit)
    refs=enrich_refs(root,catalog,task_id,canonical,refs)
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        raise ValueError("HEAD changed while reading scenario references; retry")
    return {"repoSha":root.sha,"scope":"registered Git pointers only; not full task context",
            "scenarioReferences":refs,"executionAllowed":False,"currentPass":False}


def audit_references(repo, limit=12, *, catalog=None):
    """Check all registered current pointers; unavailable historical evidence is unknown."""
    if type(limit) is not int or not 1<=limit<=50:
        raise ValueError("limit must be 1..50")
    root=Pinned(repo)
    if catalog is None:
        catalog=load_catalog()
    counts={"registeredVariants":len(catalog["scenarios"]),"resolvedVariants":0,
            "resolvedCurrentPointers":0,"staleCurrentPointers":0,"unverifiedCurrentPointers":0,
            "unverifiedHistoricalVariants":0,"dirtyVariants":0}
    findings=[]
    for ref in catalog["scenarios"]:
        resolved=resolve_references(root,ref)
        counts["resolvedVariants"]+=resolved["status"]=="POINTERS_RESOLVED"
        counts["dirtyVariants"]+=bool(resolved["changedSourcePaths"])
        counts["unverifiedHistoricalVariants"]+=resolved["historicalReference"]["resolution"]!="resolved"
        pairs=[("task",resolved["taskReference"]),("test",resolved["testReference"]),
               ("runner",resolved["runnerReference"])]
        pairs.extend(("entry",p) for p in resolved["entryReferences"])
        pairs.extend(("planned-case",root.locate(a["caseReference"],"signature",True)) for a in ref.get("plannedCases",()))
        for role,pointer in pairs:
            if pointer["resolution"]=="resolved":
                counts["resolvedCurrentPointers"]+=1
                continue
            if pointer.get("reason")=="exact locator missing or ambiguous":
                counts["staleCurrentPointers"]+=1
                if len(findings)<min(limit,12):
                    findings.append({"variantId":ref["variantId"],"role":role,
                                     "file":pointer["file"],"matches":pointer["matches"],
                                     "reason":pointer["reason"]})
            else:
                counts["unverifiedCurrentPointers"]+=1
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        raise ValueError("HEAD changed while auditing scenario references; retry")
    return {"repoSha":root.sha,"scope":"registered committed pointers only; historic gaps are unknown",
            "counts":counts,"stalePointers":findings,
            "truncated":len(findings)<counts["staleCurrentPointers"],
            "executionAllowed":False,"currentPass":False}
