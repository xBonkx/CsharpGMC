"""Fixed reviewed Windows backend; disabled until separately pinned live admission.

Reviewed role wrapper and both native proof drivers are immutable fixture-local
scripts. Each must wait for its exact adapter-created gate BEFORE any child, SQL
or WPF action. The backend assigns WinPS to an owned Windows Job first. Users
cannot provide argv/connection strings/SQL/driver paths to the public runner.
"""
from __future__ import annotations

from dataclasses import dataclass, asdict
from datetime import datetime, timezone
import json
from pathlib import Path
import re
import tempfile
import uuid

import role_recipe as rr
import run_reviewed as machine
from case_policy import case_policy, FIVE, THREE
from owned_winps import OwnedChild, OwnedProcessError


BASENAME=re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,100}\Z")
HARMLESS_MARKER="FORGE_REVIEWED_ROLE_HARMLESS_PASS role={role} portable_sha=True child_env_ready=True gate_verified=True no_app=True no_sql=True"
PROTOCOL="forge-reviewed-gated-winps-v1"


@dataclass(frozen=True)
class NativeDriverPin:
    # Names are immutable reviewed fixture child basenames, not arguments.
    driver: str
    driver_sha: str
    oracle: str
    oracle_sha: str
    artifact: str


@dataclass(frozen=True)
class BackendPins:
    admission: machine.Admission
    wrapper: str
    winps_sha: str
    cmd_sha: str
    native_j0: NativeDriverPin
    native_terminal: NativeDriverPin

    def digest(self):
        return machine.canonical_digest({"protocol":PROTOCOL,"wrapper":self.wrapper,
            "wrapperSha256":self.admission.exact_wrapper_sha,"winpsSha256":self.winps_sha,"cmdSha256":self.cmd_sha,
            "nativeJ0":asdict(self.native_j0),"nativeTerminal":asdict(self.native_terminal)})


def check_name(value,suffix):
    machine.need(isinstance(value,str) and BASENAME.fullmatch(value) is not None and
                 value.endswith(suffix) and value not in (".",".."),"UNSAFE_REVIEWED_DRIVER_NAME")


def check_driver(pin):
    check_name(pin.driver,".ps1")
    check_name(pin.oracle,".sql")
    machine.need(isinstance(pin.artifact,str) and BASENAME.fullmatch(pin.artifact) is not None and
                 pin.artifact.endswith((".log",".json")) and machine.sha(pin.driver_sha) and
                 machine.sha(pin.oracle_sha),"INVALID_REVIEWED_PROOF_DRIVER")


class ReviewedBackend:
    """Installed factory only. Synthetic child injection restricted to temp fixtures."""
    def __init__(self,pins,*,child_factory=None):
        self.pins=pins
        self.a=pins.admission
        self.policy=case_policy(self.a.case)
        self.simulated=self.a.simulated
        check_name(pins.wrapper,".ps1")
        check_driver(pins.native_j0)
        check_driver(pins.native_terminal)
        machine.need(pins.native_j0.oracle_sha==self.a.native_oracle_sha and
                     pins.native_terminal.oracle_sha==self.a.terminal_oracle_sha and
                     all(machine.sha(x) for x in (pins.winps_sha,pins.cmd_sha,self.a.exact_wrapper_sha)),
                     "REVIEWED_BACKEND_HASH_MISMATCH")
        machine.need(len({pins.wrapper.casefold(),pins.native_j0.driver.casefold(),pins.native_terminal.driver.casefold(),
                          pins.native_j0.oracle.casefold(),pins.native_terminal.oracle.casefold()})==5,
                     "REVIEWED_DRIVER_PATHS_NOT_DISTINCT")
        machine.need(machine.sha(self.a.backend_pin_sha) and pins.digest()==self.a.backend_pin_sha,
                     "REVIEWED_BACKEND_PIN_MISMATCH")
        if self.simulated:
            temp=Path(tempfile.gettempdir()).resolve()
            machine.need(child_factory is not None and all(p.resolve().is_relative_to(temp)
                for p in (self.a.repo,self.a.manifest,self.a.run_dir,self.a.preflight_dir)),"SYNTHETIC_BACKEND_ONLY")
        else:
            machine.need(child_factory is None and self.a in machine.LIVE_ADMISSIONS and
                         self.a.approval_sha in machine.LIVE_ADAPTER_FACTORIES,"NO_REVIEWED_LIVE_BACKEND")
        self.factory=child_factory or OwnedChild
        self.fixture=self.a.manifest.parent
        self.shell,self.cmd=rr.system_binaries()
        self.children={}
        self.role_results={}
        self.marker_sha=None

    def _same(self,a):
        machine.need(a==self.a,"BACKEND_ADMISSION_MISMATCH")

    def _checked_file(self,name,expected):
        file=self.fixture/name
        machine.need(file.parent==self.fixture and rr.digest(file)==expected,"REVIEWED_DRIVER_BYTES_CHANGED")
        return file

    def _system(self):
        machine.need(rr.digest(self.shell)==self.pins.winps_sha and rr.digest(self.cmd)==self.pins.cmd_sha,
                     "REVIEWED_SYSTEM_BINARY_CHANGED")

    def _gate_path(self,purpose,role):
        suffix=self.a.run_dir.name
        if purpose=="harmless":
            return self.fixture/f"forge-harmless-gate-{suffix}-{role}.json"
        if purpose=="native-j0":
            return self.fixture/f"forge-native-j0-gate-{suffix}.json"
        if purpose=="role":
            return self.a.run_dir/f"role-{role}-gate.json"
        if purpose=="native-terminal":
            return self.a.run_dir/"native-terminal-gate.json"
        raise machine.Refused("UNKNOWN_REVIEWED_PURPOSE")

    def _start(self,script,args,purpose,role=None,attempt_sha=None):
        # Only private fixed methods below call this with reviewed paths/flags.
        self._system()
        gate=self._gate_path(purpose,role)
        rr.lab._no_reparse(gate,missing_leaf=True)
        machine.need(not gate.exists() and not gate.is_symlink(),"REVIEWED_GATE_ALREADY_EXISTS")
        token=uuid.uuid4().hex
        argv=[str(self.shell),"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass",
              "-File",str(script),*args,"-ForgeGate",str(gate),"-GateToken",token]
        child=self.factory(argv)
        # No gate is published until the reviewed process factory assigned its owned
        # WinPS to a kill-on-close Job. Drivers/wrapper must validate this token.
        try:
            machine.write_new(gate,{"protocol":PROTOCOL,"purpose":purpose,"gateToken":token,"case":self.a.case,
                                    "role":role,"repoSha":self.a.repo_sha,"manifestSha256":self.a.manifest_sha,
                                    "attemptSha256":attempt_sha})
        except Exception:
            child.stop()
            raise
        return child

    def _refuse_fixed_h_child_reason(self,script,rc,stdout):
        # Only the three hash-pinned H scripts may emit one sanitized reason.
        # Nonzero always refuses; arbitrary output is never returned or logged.
        if (self.a.case==THREE.case and script.name in {"h-role.ps1","h-j0-driver.ps1","h-terminal-driver.ps1"} and
                type(rc) is int and rc!=0 and isinstance(stdout,str) and len(stdout)<=128):
            lines=stdout.splitlines()
            if len(lines)==1 and re.fullmatch(r"H_[A-Z0-9_]{1,80}",lines[0]):
                raise machine.Refused(lines[0])

    def _run_fixed(self,script,args,purpose,role=None,attempt_sha=None,timeout=60):
        child=self._start(script,args,purpose,role,attempt_sha)
        try:
            rc,stdout=child.wait(timeout)
        except Exception:
            child.stop()
            raise
        self._refuse_fixed_h_child_reason(script,rc,stdout)
        machine.need(type(rc) is int and rc==0 and isinstance(stdout,str) and len(stdout.encode("utf-8"))<=65536,
                     "REVIEWED_CHILD_EXIT_OR_OUTPUT_REFUSED")
        return stdout

    def harmless_role_preflight(self,a,spec):
        self._same(a)
        machine.need(spec.role in self.policy.roles and spec==machine.role_specs(a)[self.policy.roles.index(spec.role)],"UNSUPPORTED_FIXED_ROLE")
        script=self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
        output=self._run_fixed(script,["-Role",spec.role,"-Preflight"],"harmless",spec.role,timeout=30)
        self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
        marker=HARMLESS_MARKER.format(role=spec.role)
        machine.need(output.splitlines()==[marker],"REVIEWED_HARMLESS_ROLE_MARKER_MISMATCH")
        return {"role":spec.role,"wrapperSha256":a.exact_wrapper_sha,"repoSha":a.repo_sha,
                "manifestSha256":a.manifest_sha,"preflightSha256":a.preflight_sha,
                "portableSha":True,"noApp":True,"noSql":True,
                "proofSha256":machine.canonical_digest({"marker":marker,"wrapper":a.exact_wrapper_sha})}

    def _native_driver(self,pin,terminal,sessions=()):
        a=self.a
        script=self._checked_file(pin.driver,pin.driver_sha)
        self._checked_file(pin.oracle,pin.oracle_sha)
        path=(a.run_dir if terminal else self.fixture)/pin.artifact
        rr.lab._no_reparse(path,missing_leaf=True)
        machine.need(not path.exists() and not path.is_symlink(),"NATIVE_PROOF_ARTIFACT_ALREADY_EXISTS")
        args=[]
        if terminal:
            machine.need(len(sessions)==len(self.policy.roles) and len(set(sessions))==len(sessions) and
                         all(machine.SESSION.fullmatch(s) is not None for s in sessions),"SESSION_BINDING_REQUIRED")
            # The exact native terminal driver independently reads validated global
            # process/log/operation proofs. No session, SQL, database or driver args.
        output=self._run_fixed(script,args,"native-terminal" if terminal else "native-j0",
                               attempt_sha=self.marker_sha if terminal else None,timeout=90)
        self._checked_file(pin.driver,pin.driver_sha)
        self._checked_file(pin.oracle,pin.oracle_sha)
        try:
            proof=json.loads(output,object_pairs_hook=rr.lab._unique_pairs)
        except ValueError:
            raise machine.Refused("NATIVE_PROOF_JSON_REFUSED") from None
        common={"oracleSha256","identity","verifiedIdentity","readOnly","journalCount","proofSha256","gateVerified"}
        keys=common|({"receiptsBySession","positionAuditRows","originalNativeRestored","foreignOriginalEqual",
                       "metaUnchanged","retainedProcurementExact","unknownCommit"} if terminal else
                      {"runtimeReady","originalNativeSha256","observedAtUtc"})
        if self.policy==FIVE:
            keys|={"bothOwnersExact","receiptBindings" if terminal else "roleTargets"}
        machine.need(type(proof) is dict and set(proof)==keys and proof.get("gateVerified") is True and proof.get("oracleSha256")==pin.oracle_sha and
                     isinstance(proof.get("identity"),list) and tuple(proof["identity"])==a.identity and
                     machine.sha(proof.get("proofSha256")) and rr.digest(path,rr.lab.MAX_EVIDENCE)==proof["proofSha256"],
                     "NATIVE_PROOF_ARTIFACT_OR_IDENTITY_MISMATCH")
        proof["identity"]=tuple(proof["identity"])
        proof.pop("gateVerified")
        if not terminal:
            try:
                proof["observedAtUtc"]=datetime.fromisoformat(proof["observedAtUtc"].replace("Z","+00:00"))
            except (TypeError,AttributeError,ValueError):
                raise machine.Refused("NATIVE_PROOF_TIMESTAMP_INVALID") from None
        return proof

    def native_preflight(self,a):
        self._same(a)
        return self._native_driver(self.pins.native_j0,False)

    def revalidate(self,a,marker_sha):
        self._same(a)
        marker=self.fixture/rr.ATTEMPT_NAME
        machine.need(machine.sha(marker_sha) and rr.digest(marker,65536)==marker_sha,"ATTEMPT_SHA_CHANGED")
        self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
        self._checked_file(self.pins.native_j0.driver,self.pins.native_j0.driver_sha)
        self._checked_file(self.pins.native_terminal.driver,self.pins.native_terminal.driver_sha)
        self._system()
        rr.lab._repo_pin(a.repo,a.repo_sha)
        meta=rr.lab._json_evidence(a.manifest)
        refs=rr.lab._artifacts(self.fixture,meta["evidence"],a.case)
        bound,extra,preflight_sha=rr.preflight_proof(a.repo,a.manifest,a.preflight_dir,meta,
                                                      a.repo/rr.lab.EXECUTABLE,machine.time_utc())
        rebuilt={"repoSha":a.repo_sha,"case":a.case,"manifestSha256":bound["manifestSha256"],
                 "preflightResultSha256":preflight_sha,"preflightBoundHashes":bound,"additionalObservedHashes":extra,
                 "reviewedEvidenceSha256":{k:v["sha256"] for k,v in refs.items()},
                 "fixedMode":rr.lab.MODE,"variantSelector":self.policy.selector,"requiredRoles":list(self.policy.roles),
                 "expectedJournal":self.policy.journal_count,"expectedPositionAudit":self.policy.position_audit_rows,
                 "roleTargets":self.policy.targets()}
        pin=machine.recipe_pin(rebuilt)
        machine.need(pin==a.recipe_pin_sha,"POST_CONSUME_RECIPE_PIN_CHANGED")
        # Compatibility projection for the reviewed wrapper. Fixture-root marker is
        # authority; this run-dir record can never create an independent attempt.
        projection={"OuterAttemptSha256":marker_sha,"ManifestSha256":a.manifest_sha,"RepoSha":a.repo_sha,
                    "DatabaseGuid":a.identity[0],"DeploymentId":a.identity[1],"Epoch":a.identity[2],
                    "PreflightSha256":a.preflight_sha,"Roles":list(self.policy.roles),"Case":a.case,
                    "RoleTargets":self.policy.targets()}
        machine.write_new(a.run_dir/"run-attempt.json",projection)
        self.marker_sha=marker_sha
        return {"recipePinSha256":pin,"wrapperSha256":a.exact_wrapper_sha,"attemptSha256":marker_sha}

    def start_role(self,a,spec,marker_sha):
        self._same(a)
        machine.need(self.marker_sha==marker_sha and spec.role in self.policy.roles and
                     spec==machine.role_specs(a)[self.policy.roles.index(spec.role)] and
                     rr.digest(self.fixture/rr.ATTEMPT_NAME,65536)==marker_sha and
                     spec.log_file==a.run_dir/f"role-{spec.role}.log" and not spec.log_file.exists() and
                     spec.trace_dir==a.run_dir/f"trace-{spec.role}" and spec.trace_dir.is_dir(),
                     "FIXED_ROLE_ATTEMPT_OR_PATH_MISMATCH")
        claim=rr.lab._json_evidence(a.run_dir/f"role-{spec.role}-start.json")
        projection=rr.lab._json_evidence(a.run_dir/"run-attempt.json")
        machine.need(claim=={"role":spec.role,"attemptSha256":marker_sha} and
                     projection.get("OuterAttemptSha256")==marker_sha and projection.get("ManifestSha256")==a.manifest_sha and
                     projection.get("Roles")==list(self.policy.roles),"FIXED_ROLE_MARKER_PROJECTION_MISMATCH")
        script=self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
        child=self._start(script,["-Role",spec.role,"-AttemptSha",marker_sha],"role",spec.role,marker_sha)
        token=uuid.uuid4().hex
        handle=machine.OwnHandle(spec.role,token)
        self.children[token]=(spec,child)
        return handle

    def _owned(self,handle):
        machine.need(isinstance(handle,machine.OwnHandle) and handle.token in self.children and
                     self.children[handle.token][0].role==handle.role,"NON_OWNED_PROCESS_REFUSED")
        return self.children[handle.token]

    def wait_role(self,handle,seconds):
        spec,child=self._owned(handle)
        rc,stdout=child.wait(seconds)
        self._refuse_fixed_h_child_reason(self.fixture/self.pins.wrapper,rc,stdout)
        self._checked_file(self.pins.wrapper,self.a.exact_wrapper_sha)
        # Inspect only this exact role log; never echo raw lines or credentials.
        text=rr.lab._read_metadata(spec.log_file,rr.lab.MAX_EVIDENCE,"ROLE_LOG_MISSING").decode("utf-8-sig")
        if self.policy==FIVE:
            markers=[line for line in text.splitlines() if line.startswith("FORGE_NATURAL_FIVE ")]
        else:
            prefixes=("FORGE_NATURAL_TWIN_PAIR ","PASS WPF_PEER ") if len(self.policy.roles)==2 else (
                       "FORGE_NATURAL_TWIN_TRIPLE ","PASS WPF_TRIPLE ")
            markers=[line for line in text.splitlines() if line.startswith(prefixes)]
        result={"role":spec.role,"completed":True,"exitCode":rc,"terminalMarkers":markers}
        # Use the same exact case marker parser as the one-shot state machine.
        session=machine.terminal_session(spec.role,result,self.policy)
        machine.need(spec.role not in self.role_results,"DUPLICATE_ROLE_RESULT")
        self.role_results[spec.role]={"role":spec.role,"exitCode":rc,"log":spec.log_file.name,
                                       "logSha256":rr.digest(spec.log_file,rr.lab.MAX_EVIDENCE),"session":session}
        return result

    def stop_own(self,handle):
        _,child=self._owned(handle)
        child.stop()

    def native_postflight(self,a,sessions):
        self._same(a)
        machine.need(self.marker_sha is not None,"POSTFLIGHT_ATTEMPT_REQUIRED")
        machine.need(set(self.role_results)==set(self.policy.roles) and len(sessions)==len(self.policy.roles),
                     "ROLE_PROCESS_RESULTS_INCOMPLETE")
        rows=[self.role_results[role] for role in self.policy.roles]
        for row,session in zip(rows,sessions):
            machine.need(row["session"]==session and rr.digest(a.run_dir/row["log"],rr.lab.MAX_EVIDENCE)==row["logSha256"],
                         "ROLE_LOG_OR_SESSION_CHANGED")
        machine.write_new(a.run_dir/"process-results.json",{"status":"PROCESS_EXITS_AND_MARKERS_MATCHED_NOT_ACCEPTED",
                          "attemptSha256":self.marker_sha,"repoSha":a.repo_sha,"case":a.case,"roles":rows})
        return self._native_driver(self.pins.native_terminal,True,sessions)
