"""Fixed reviewed Windows backend; disabled until separately pinned live admission.

Fixed managed scripts and pinned historical drivers wait for a gate before SQL
or WPF action. The backend assigns the host to an owned Windows Job first. Users
cannot provide argv/connection strings/SQL/driver paths to the public runner.
"""
from __future__ import annotations

from dataclasses import dataclass, asdict
from datetime import datetime, timezone, timedelta
import json
from pathlib import Path
import re
import tempfile
import uuid
import base64
import hashlib
import os
import socket
import ctypes
from ctypes import wintypes
import sys
import time
import threading
import subprocess

import role_recipe as rr
import run_reviewed as machine
from case_policy import OPENING, case_policy, FIVE, THREE
from owned_winps import OwnedChild, OwnedProcessError


BASENAME=re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,100}\Z")
HARMLESS_MARKER="FORGE_REVIEWED_ROLE_HARMLESS_PASS role={role} portable_sha=True child_env_ready=True gate_verified=True no_app=True no_sql=True"
PROTOCOL="forge-reviewed-gated-winps-v1"
MANAGED_PC1_PROFILE=Path("C:/ProgramData/GmcSmetaS01Home/runtime-launch.json")
MANAGED_PC2_PROFILE_PARTS=("GMCForgeClient","managed-home","runtime-launch.json")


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


# Both fixed Windows hosts must set owner at creation: an elevated token's
# default owner can be Administrators even with the correct inherited DACL.
# This helper creates only the exact output path supplied by the fixed script.
PRIVATE_OUTPUT_PS=r"""
function New-ManagedPrivateOutput($path) {
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
    if ($null -eq $sid) {throw 'output owner'}
    $security=[Security.AccessControl.FileSecurity]::new()
    $security.SetOwner($sid)
    $security.SetAccessRuleProtection($true,$false)
    $system=[Security.Principal.SecurityIdentifier]::new('S-1-5-18')
    foreach ($principal in @($sid,$system)) {
        $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($principal,
            [Security.AccessControl.FileSystemRights]::FullControl,[Security.AccessControl.AccessControlType]::Allow))
    }
    if ($PSVersionTable.PSEdition -eq 'Desktop') {
        return [IO.FileStream]::new($path,[IO.FileMode]::CreateNew,
            [Security.AccessControl.FileSystemRights]::Write,[IO.FileShare]::None,4096,[IO.FileOptions]::None,$security)
    }
    return [IO.FileSystemAclExtensions]::Create([IO.FileInfo]::new($path),[IO.FileMode]::CreateNew,
        [Security.AccessControl.FileSystemRights]::Write,[IO.FileShare]::None,4096,[IO.FileOptions]::None,$security)
}
"""

# Fixed data-only parameters. No script path, SQL or selector from the fixture.
GATE_PS=PRIVATE_OUTPUT_PS+r"""
$ErrorActionPreference='Stop'
function CheckFile($path,$hash) {
    if ($script:portableReady) {
        if ((Get-ForgePortableRoleSha256 $path) -cne $hash) {throw 'pin'}
        return
    }
    $stream=[IO.File]::OpenRead($path)
    $sha=[Security.Cryptography.SHA256]::Create()
    try {if ([BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') -ine $hash) {throw 'pin'}}
    finally {$sha.Dispose();$stream.Dispose()}
}
function CheckManagedProfile {
    $clientMachine=[Environment]::MachineName
    if ($clientMachine -cne $p.clientMachine) {throw 'target'}
    if ($clientMachine -ceq 'WIN-PJILKU9M5U1') {
        $profilePath='C:\ProgramData\GmcSmetaS01Home\runtime-launch.json'
    } elseif ($clientMachine -ceq 'WIN-03810OJ4GLM') {
        $localData=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
        if ([String]::IsNullOrWhiteSpace($localData)) {throw 'profile'}
        $profilePath=Join-Path $localData 'GMCForgeClient\managed-home\runtime-launch.json'
    } else {throw 'target'}
    # No aliases, user-provided path, drive reassignment or reparse traversal.
    if (![String]::Equals($p.profile,$profilePath,[StringComparison]::OrdinalIgnoreCase)) {throw 'profile'}
    $root=[IO.Path]::GetPathRoot($profilePath)
    if ($root -notmatch '^[a-zA-Z]:\\$' -or ([IO.DriveInfo]::new($root)).DriveType -ne [IO.DriveType]::Fixed) {throw 'profile'}
    $info=[IO.FileInfo]::new($profilePath)
    if (!$info.Exists -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'profile'}
    $dir=$info.Directory
    while ($null -ne $dir) {
        if (!$dir.Exists -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'profile'}
        $dir=$dir.Parent
    }
    CheckFile $profilePath $p.profileHash
}
try {
    $limit=[DateTime]::UtcNow.AddSeconds(10)
    while (![IO.File]::Exists($p.gate) -and [DateTime]::UtcNow -lt $limit) {Start-Sleep -Milliseconds 20}
    CheckFile $p.gate $p.gateHash
    CheckFile $p.manifest $p.manifestHash
    if ($p.attemptHash) {CheckFile $p.marker $p.attemptHash}
    CheckManagedProfile
"""
ROLE_PS=GATE_PS+r"""
    CheckFile $p.portable $p.portableHash
    . $p.portable
    $script:portableReady=$true
    CheckFile $p.exe $p.exeHash
    CheckFile $p.dll $p.dllHash
    CheckFile $p.core $p.coreHash
    CheckFile $p.launcher $p.launcherHash
    CheckFile $p.clear $p.clearHash
    CheckFile $p.owner $p.ownerHash
    . $p.clear
    if (@(Get-ChildItem Env: | Where-Object Name -like 'GMC_*').Count) {throw 'env'}
    $env:ComSpec=$p.cmd
    if ($p.preflight) {
        # Verify the actual gated WinPS host can produce private evidence
        # before consuming a managed attempt. No app, profile body, or SQL.
        $proof=New-ManagedPrivateOutput $p.privateProbe
        try {
            $raw=[Text.Encoding]::ASCII.GetBytes($p.gateHash)
            $proof.Write($raw,0,$raw.Length)
            $proof.Flush($true)
        } finally {$proof.Dispose()}
        [Console]::WriteLine($p.harmless);exit 0
    }
    # The pinned launcher redirects stdout to this same path. Create an
    # empty, explicitly owned private file ourselves before it may open it.
    $roleRepo=Split-Path (Split-Path (Split-Path $p.launcher -Parent) -Parent) -Parent
    $logPath=[IO.Path]::GetFullPath((Join-Path (Join-Path $roleRepo 'outputs') $p.relative))
    if (![String]::Equals($logPath,$p.log,[StringComparison]::OrdinalIgnoreCase)) {throw 'log'}
    $privateLog=New-ManagedPrivateOutput $p.log
    try {$privateLog.Flush($true)} finally {$privateLog.Dispose()}
    $profileStream=[IO.File]::Open($p.profile,'Open','Read','Read')
    try {
        CheckFile $p.profile $p.profileHash
        $target=[IO.File]::ReadAllText($p.profile)|ConvertFrom-Json
    } finally {$profileStream.Dispose()}
    $child=@{GMC_SMETA_SQL_CONNECTION=$target.ConnectionString
        GMC_INPUT_MANAGED_COST_OPENING_READONLY='1'
        GMC_INPUT_MANAGED_READONLY_OWNER_MANIFEST=$p.owner
        GMC_INPUT_MANAGED_READONLY_OWNER_SHA256=$p.ownerHash}
    & $p.launcher -Mode '--runtime-input-burst-check' -Log $p.relative -ExecutablePath $p.exe -ChildEnvironment $child -TimeoutSeconds 630 | Out-Null
    exit $LASTEXITCODE
} catch {exit 1}
"""
NATIVE_PS=GATE_PS+r"""
    CheckFile $p.warm $p.warmHash
    CheckFile $p.observer $p.observerHash
    . $p.warm
    . $p.observer
    $handles=[Collections.Generic.List[IO.FileStream]]::new()
    $ms=[IO.File]::Open($p.runtime,'Open','Read','Read'); $handles.Add($ms)
    if ((Read-ManagedHash $ms) -ine $p.runtimeHash) {throw 'runtime'}
    $m=Read-ManagedManifest (Read-ManagedJson $ms 2097152)
    Assert-ManagedSourceParity $p.repo $m
    $dir=Assert-ManagedLocalPath (Join-Path $p.repo $script:ManagedBuildRelative)
    Assert-ManagedArtifactFiles $dir $m $handles
    $ps=[IO.File]::Open((Assert-ManagedLocalPath $p.profile),'Open','Read','Read'); $handles.Add($ps)
    if ((Read-ManagedHash $ps) -ine $p.profileHash -or $m.ProfileSha256 -ine $p.profileHash) {throw 'profile'}
    $profile=Read-ManagedProfile (Read-ManagedJson $ps 65536)
    if ($profile.Deployment -cne $p.deployment -or [Guid]$profile.Epoch -ne [Guid]$p.epoch) {throw 'target'}
    $context=Open-ManagedDriverContext $dir $m
    $builder=[Microsoft.Data.SqlClient.SqlConnectionStringBuilder]::new($profile.ConnectionString)
    Assert-ManagedConnection $builder ([Environment]::MachineName)
    if ($builder.DataSource -cne $p.endpoint) {throw 'target'}
    $options=@{Profile=$profile;Core=$context.Core;ExpectedPid=0;PeerPid=0;ManagedCheckPhase=$p.phase;
        BaselineCT=$p.ct;BaselineJournal=$p.journal;BaselinePrefixSha256=$p.prefix}
    if ($p.phase -in 'armed','mounted','observed') {
        $options.ExpectedPid=$p.first.childPid;$options.PeerPid=$p.second.childPid
        $options.ExpectedStartUtcTicks=$p.first.childStartUtcTicks;$options.PeerStartUtcTicks=$p.second.childStartUtcTicks
        $options.CheckExe=$p.exe;$options.CheckExeSha256=$p.exeHash
    }
    if ($p.phase -eq 'checkpoint') {
        foreach ($k in 'BaselineCT','BaselineJournal','BaselinePrefixSha256') {$options.Remove($k)}
    }
    $options.Owner=([IO.File]::ReadAllText($p.manifest)|ConvertFrom-Json).roles.a.baseline.owner
    $result=Read-ManagedJournalWindow @options
    $raw=[Text.UTF8Encoding]::new($false).GetBytes(($result|ConvertTo-Json -Compress -Depth 30))
    $out=New-ManagedPrivateOutput $p.output
    try {$out.Write($raw);$out.Flush($true)} finally {$out.Dispose()}
    [Console]::WriteLine([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($raw)).ToLowerInvariant())
} catch {exit 1}
"""


@dataclass(frozen=True)
class ManagedPins:
    admission: machine.Admission
    winps_sha: str
    cmd_sha: str
    pwsh: Path
    pwsh_sha: str
    warm_sha: str
    observer_sha: str
    runtime_sha: str

    def digest(self):
        return machine.canonical_digest(dict(protocol=PROTOCOL,winps=self.winps_sha,cmd=self.cmd_sha,
            pwsh=str(self.pwsh),pwshSha256=self.pwsh_sha,warm=self.warm_sha,observer=self.observer_sha,
            runtime=self.runtime_sha,wrapper=script_hash(ROLE_PS),native=script_hash(NATIVE_PS)))


def script_hash(script):
    return hashlib.sha256(script.encode("ascii")).hexdigest()


def managed_command(shell,script,params):
    machine.need(script in (ROLE_PS,NATIVE_PS),"FIXED_MANAGED_SCRIPT_REQUIRED")
    data=base64.b64encode(json.dumps(params,ensure_ascii=True).encode()).decode("ascii")
    source="$p=([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('"+data+"'))|ConvertFrom-Json)\n"+script
    argv=[str(shell),"-NoProfile","-NonInteractive"]
    if script==ROLE_PS:
        argv+=["-ExecutionPolicy","RemoteSigned"]
    return argv+["-EncodedCommand",base64.b64encode(source.encode("utf-16le")).decode()]


def check_name(value,suffix):
    machine.need(isinstance(value,str) and BASENAME.fullmatch(value) is not None and
                 value.endswith(suffix) and value not in (".",".."),"UNSAFE_REVIEWED_DRIVER_NAME")


def check_driver(pin):
    check_name(pin.driver,".ps1")
    check_name(pin.oracle,".sql")
    machine.need(isinstance(pin.artifact,str) and BASENAME.fullmatch(pin.artifact) is not None and
                 pin.artifact.endswith((".log",".json")) and machine.sha(pin.driver_sha) and
                 machine.sha(pin.oracle_sha),"INVALID_REVIEWED_PROOF_DRIVER")


def forge_client():
    mcp=rr.LAB.parents[1]/"dev-index"/"mcp"
    sys.path.insert(0,str(mcp))
    try:
        import claims_client
        machine.need(Path(claims_client.__file__).resolve()==mcp/"claims_client.py","INSTALLED_FORGE_REQUIRED")
        return claims_client
    finally:
        sys.path.pop(0)


def _require_new_private_path(path,private):
    rr.lab._no_reparse(path,missing_leaf=True)
    private(path.parent,directory=True)
    machine.need(not path.exists() and not path.is_symlink(),"PRIVATE_ARTIFACT_ALREADY_EXISTS")


def _create_private_directory(path,pairing):
    """Managed Lab only; exclusive native explicit owner/DACL on a NEW directory.

    Pairing's original file creator stays shared with the host without any
    host runtime policy change. Directory ACL is complete at creation, not
    repaired afterwards; no inherited/default fallback.
    """
    machine.need(os.name=="nt","MANAGED_PRIVATE_DIRECTORY_WINDOWS_REQUIRED")
    sid=pairing.current_user_sid()
    machine.need(sid is not None,"MANAGED_PRIVATE_DIRECTORY_OWNER_REQUIRED")
    class Attributes(ctypes.Structure):
        _fields_=[("length",wintypes.DWORD),("descriptor",ctypes.c_void_p),("inherit",wintypes.BOOL)]
    kernel=ctypes.WinDLL("kernel32",use_last_error=True)
    convert=ctypes.WinDLL("advapi32",use_last_error=True).ConvertStringSecurityDescriptorToSecurityDescriptorW
    convert.argtypes=[wintypes.LPCWSTR,wintypes.DWORD,ctypes.POINTER(ctypes.c_void_p),ctypes.POINTER(wintypes.DWORD)]
    convert.restype=wintypes.BOOL
    create=kernel.CreateDirectoryW
    create.argtypes=[wintypes.LPCWSTR,ctypes.POINTER(Attributes)]
    create.restype=wintypes.BOOL
    kernel.LocalFree.argtypes=[ctypes.c_void_p]
    kernel.LocalFree.restype=ctypes.c_void_p
    sd=ctypes.c_void_p()
    sddl=f"O:{sid}D:P(A;OICI;FA;;;{sid})(A;OICI;FA;;;SY)"
    if not convert(sddl,1,ctypes.byref(sd),None):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        attrs=Attributes(ctypes.sizeof(Attributes),sd,False)
        if not create(str(path),ctypes.byref(attrs)):
            raise ctypes.WinError(ctypes.get_last_error())
    finally:
        kernel.LocalFree(sd)


def _new_private_stream(path,pairing,private):
    # CREATE_NEW plus explicit owner/DACL on the original handle. The stock
    # verifier can read security metadata even while this handle is exclusive.
    _require_new_private_path(path,private)
    fd=pairing.create_private_file(path)
    try:
        private(path)
        return os.fdopen(fd,"wb")
    except BaseException:
        os.close(fd)
        # A created marker/proof is permanent evidence, even on refusal.
        raise


def _write_private_record(path,value,pairing,private):
    raw=machine.record_bytes(value)
    machine.need(len(raw)<65536,"MARKER_TOO_LARGE")
    with _new_private_stream(path,pairing,private) as file:
        file.write(raw)
        file.flush()
        os.fsync(file.fileno())
    private(path)
    return hashlib.sha256(raw).hexdigest()


def _target_owner(meta):
    try:
        return rr.managed.owner_for_target(meta["target"])
    except (ValueError,TypeError,KeyError):
        raise machine.Refused("MANAGED_TARGET_UNVERIFIED") from None


def _local_target_owner(meta):
    owner=_target_owner(meta)
    # OS hostname, not a requester-controlled COMPUTERNAME override. The
    # native guards independently verify the same host and each SQL session.
    machine.need(os.name=="nt" and socket.gethostname().upper()==meta["target"]["clientMachine"],
                 "MANAGED_CLIENT_MACHINE_MISMATCH")
    return owner


def _known_local_appdata():
    # Resolve the current Windows user's known folder, never LOCALAPPDATA from
    # a caller-controlled environment. No directory creation or profile copy.
    machine.need(os.name=="nt","MANAGED_LOCAL_APPDATA_UNAVAILABLE")
    class FolderId(ctypes.Structure):
        _fields_=[("a",ctypes.c_uint32),("b",ctypes.c_uint16),("c",ctypes.c_uint16),
                  ("d",ctypes.c_ubyte*8)]
    folder_id=FolderId.from_buffer_copy(uuid.UUID("f1b32785-6fba-4fcf-9d55-7b8e7f157091").bytes_le)
    result=ctypes.c_void_p()
    try:
        get=ctypes.WinDLL("shell32",use_last_error=True).SHGetKnownFolderPath
        get.argtypes=[ctypes.POINTER(FolderId),wintypes.DWORD,wintypes.HANDLE,ctypes.POINTER(ctypes.c_void_p)]
        get.restype=ctypes.c_long
        release=ctypes.WinDLL("ole32",use_last_error=True).CoTaskMemFree
        release.argtypes=[ctypes.c_void_p]
        release.restype=None
        try:
            machine.need(get(ctypes.byref(folder_id),0,None,ctypes.byref(result))==0 and result.value,
                         "MANAGED_LOCAL_APPDATA_UNAVAILABLE")
            path=Path(ctypes.wstring_at(result.value))
        finally:
            if result.value:release(result)
        drive_type=ctypes.WinDLL("kernel32",use_last_error=True).GetDriveTypeW
        drive_type.argtypes=[wintypes.LPCWSTR]
        drive_type.restype=wintypes.UINT
        machine.need(path.is_absolute() and re.fullmatch(r"[a-zA-Z]:",path.drive) and path.anchor==path.drive+"\\" and
                     drive_type(path.anchor)==3,"MANAGED_LOCAL_APPDATA_UNAVAILABLE")
        return path
    except (OSError,AttributeError):
        raise machine.Refused("MANAGED_LOCAL_APPDATA_UNAVAILABLE") from None


def _managed_profile_path(meta):
    if _target_owner(meta)=="pc1":
        return MANAGED_PC1_PROFILE
    return _known_local_appdata().joinpath(*MANAGED_PC2_PROFILE_PARTS)


def _verify_profile_pin(meta):
    # The backend may not supply a different profile or connection string.
    # Check only its immutable digest; the pinned driver reads its exact bytes,
    # validates the provider connection, and witnesses the native server.
    _local_target_owner(meta)
    profile=_managed_profile_path(meta)
    try:
        digest=rr.digest(profile,65536)
    except (OSError,ValueError,rr.lab.Blocked):
        raise machine.Refused("MANAGED_PROFILE_PIN_MISMATCH") from None
    machine.need(digest==meta["target"]["profileSha256"],"MANAGED_PROFILE_PIN_MISMATCH")
    return profile


def verified_pair(meta,snapshot):
    """Match the exact LAN claims, not a subset of a truncated claims_status."""
    p=rr.managed
    owner=_target_owner(meta)
    rows=snapshot.get("claims")
    machine.need(snapshot.get("status")=="VERIFIED_INTERNAL_SNAPSHOT" and
        snapshot.get("claimsComplete") is True and snapshot.get("snapshotVerified") is True and
        snapshot.get("repoSha")==meta["toolingSha"] and snapshot.get("configuredOwner")==owner and
        type(rows) is list and p.same(snapshot.get("snapshotClaimCount"),len(rows)) and
        machine.sha(snapshot.get("snapshotDigest")),"COMPLETE_VERIFIED_SNAPSHOT_REQUIRED")
    expected={r["runId"]:r for r in meta["roles"].values()}
    seen=set()
    for claim in rows:
        reads,writes=claim["readMechanisms"],claim["writeMechanisms"]
        relevant=any(k==p.MECHANISM or k.startswith("qa-testhome-193-") for k in reads+writes)
        cid=claim["claimId"]
        if not relevant and cid not in expected:
            continue
        machine.need(cid in expected and cid not in seen,"FOREIGN_TARGET_LEASE")
        row=expected[cid]
        doc=row["baseline"]["owner"]["documentIds"][0]
        machine.need(claim["scopeConfirmed"] is True and claim["repoSha"]==meta["toolingSha"] and
            claim["owner"]==owner and claim["id"]==row["taskId"] and claim["domain"]=="acceptance" and
            writes==[] and sorted(reads)==sorted([p.MECHANISM,f"qa-testhome-193-doc{doc}"]),
            "EXACT_READ_ONLY_LEASE_REQUIRED")
        seen.add(cid)
    machine.need(seen==set(expected),"BOTH_READ_ONLY_LEASES_REQUIRED")
    return snapshot["snapshotDigest"]


def check_owner(meta,window,phase):
    owner=window["OwnerObservation"]
    baseline=meta["roles"]["a"]["baseline"]
    machine.need(window["Phase"]==phase and owner["Complete"] is True and
        owner["ExecutionAllowed"] is False and owner["CurrentPass"] is False and
        rr.managed.same(owner["BusinessTableCount"],40) and
        all(owner[k[0].upper()+k[1:]]==baseline[k] for k in ("ownerNamespaceProofSha256",
            "ownerFingerprintSha256","targetRowsSha256","collateralSha256")),"MANAGED_OWNER_OR_COLLATERAL_CHANGED")


def check_window(meta,window,participants=None):
    """Consume Read-ManagedJournalWindow output. J and CT are independent."""
    p=rr.managed
    b=meta["roles"]["a"]["baseline"]
    machine.need(window["Status"]=="NATIVE_JOURNAL_OBSERVED" and window["Operations"]==[] and
        all(p.same(window[k],b[field]) for k,field in (
            ("Journal","journalCount"),("CT","ctVersion"),("TrackingBegin","trackingBegin"),
            ("JournalObject","journalTableObjectId"),("PriorJournalPrefixSha256","priorJournalPrefixSha256"),
            ("PrefixCount","journalCount"),("BaseCT","ctVersion"))),"MANAGED_NATIVE_CHECKPOINT_CHANGED")
    if participants is not None:
        roster=window["ReadOnlyRoster"]
        keys=("processId","processStartUtcTicks","principalSha256","nativeSessions")
        wanted=sorted(({k:r[k] for k in keys} for r in participants),key=lambda r:r["processId"])
        machine.need(roster["Status"]=="NATIVE_READONLY_SESSION_ROSTER_OBSERVED" and
            all(p.same(roster[k],window[k]) for k in ("Journal","CT","TrackingBegin","JournalObject")) and
            p.same(roster["Participants"],wanted),"NATIVE_ROSTER_CHANGED")


# A consumed read-only attempt is never replayed. A separately reviewed,
# independently observed no-write closure may unblock a *different* attempt.
RECONCILIATION_NAME="managed-readonly-reconciliation.json"
RECONCILIATION_APPROVAL="reconciliation-approval.json"
RECONCILIATION_PROOF=re.compile(r"reconcile-closed-(\d{8}-\d{9})\.json\Z")
RECONCILIATION_KIND="host_reviewed_readonly_reconciliation"
RECONCILIATION_LOG="MANAGED_READONLY_HOLD JsonReaderException"
# One independently reviewed historical pre-mount refusal. Both retained ADMITs
# were emitted by the pinned runner after its authenticated pair check. Their
# pair digest is NOT a historical full-registry snapshot digest.
RECONCILIATION_RETAINED_KIND="retained_admitted_pair_only"
RECONCILIATION_RETAINED_CAST=dict(
    attemptSha256="8b7cf0c4488eb63817be73bf084187131ed3b4ffb138d2109aff8f0c0713e143",
    manifestSha256="0d98cf868bf01b53ec5bb919d6ef1ae09e56b101921c2e0bcc2182c8ac263934",
    productSha="2a0d901f95f8f42d0753f01af32c004ececf36ca",
    toolingSha="2a0d901f95f8f42d0753f01af32c004ececf36ca",
    closedProofSha256="55bb0789663e13ea27233161c543920cfa088a53eed84873089aa6e1d5d5f47b",
    historicalLeaseScopeSha256="a3efb01f266846bc97560d1edaa1706bc38cd375003fd4944bc8e266c9e28424",
    retainedAdmitSha256=dict(a="fb736fc6f650f29099d64055198cda5a74bbc89ec9f3b5c2eea2c21f4d41deca",
                             b="03f74a1cd211147970239ee9f4cf3aac5988f10104bb7aef56586c1cdb22119f"),
    roleLogSha256="e4ab92409acd077efbb4494693472f2423d87390e6e37c38d6d8e232dff657b0")
# This separate historical case reached both child MOUNTED reports; the host
# failed before accepting either native mounted/OBSERVE signal. It is not a
# pre-SQL refusal and is not acceptance. Independent closed proof is mandatory.
RECONCILIATION_MOUNTED_KIND="mounted_before_observe"
RECONCILIATION_MOUNTED_CLOSED_OBSERVED="2027-01-01T14:13:24.5747932Z"
RECONCILIATION_MOUNTED_EXACT=dict(
    attemptSha256="26eebbaad0b35a91b76bc23caba0310e78a9049007de3e115d0edf73f58e96c1",
    manifestSha256="5e7e8cdf1caf212988a4a1d53ed9fc3ff6dceb75d92ee657154b513f98b78435",
    productSha="e94101a3fbaeb1452de0533d66695de6cd1031d4",
    toolingSha="e94101a3fbaeb1452de0533d66695de6cd1031d4",
    closedProofSha256="08f3b2c357845aa8fb54f625559e0cd8370f94a1fefa8dcbfbc8d92b04735e5e",
    historicalRegistrySnapshotSha256="6aa7913cada730a7e947241b61f008866157f81ffc70722bb048a63f94209f84",
    historicalRegistryObservedUtc="2027-01-01T14:14:41.936863Z",
    historicalLeaseScopeSha256="071dcb59c7dcf66294725580e6cb5674668972034464df58f2b11426f35e4865",
    retainedAdmitSha256=dict(a="188eb936462691f681d776607754e7b06eeb86ab088ffdcb69b7c4b9580f265f",
                             b="e972fd426de0f25e5ec8aa4177006fc8ee2bf146e2575f6d0b2aca60a41eace7"),
    retainedMountedSha256=dict(a="e437abfb3c33c3f6fc5230fb4277d9373b489a03decc782a669ab5c663c0889e",
                               b="474edf869e65450d57a80195a7b672cb24486f1c1cb1c3124254941a274439f3"))


# The one reviewed PC2 pre-ADMIT refusal. This is deliberately not a generic
# "early failure" rule. Original administrative ownership is a historical
# defect, not permission to accept other admin-owned inputs.
PRE_ADMIT_KIND="exact_pc2_pre_admit_one_ready"
PRE_ADMIT_APPROVAL_SCHEMA="gmc-forge.reviewed-exact-pre-admit-reconciliation.v1"

@dataclass(frozen=True)
class ReviewedPreAdmitCase:
    fixture: Path
    run_name: str
    repo_sha: str
    claims: tuple
    files: tuple # (relative path, sha256, historical-admin-inherited)
    dirs: tuple # exact historical inherited-admin directories
    proof_files: tuple # (key, fixed sibling basename, private file sha256)
    snapshot_digest: str
    snapshot_utc: str
    process_utc: str
    approval_utc: str
    review_id: str
    approval_scope: str
    winps_sha: str

    def pin(self,name):
        return next(digest for path,digest,_ in self.files if path==name)

    def proof(self,key):
        name,digest=next((name,digest) for kind,name,digest in self.proof_files if kind==key)
        return self.fixture.parent/name,digest


_PRE_RUN="forge-run-ff694bc6bcc5483db8d25c933ca2d512"
_PRE_FLIGHT="forge-launcher-preflight-3436096c-08e9d220"
_PRE_EMPTY=hashlib.sha256(b"").hexdigest()
PRE_ADMIT_CASE=ReviewedPreAdmitCase(
    fixture=Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-managed-lab-evidence\pair-974-980-3436096c-08e9d220"),
    run_name=_PRE_RUN,repo_sha="3436096c07a8a5e04146340791d4ec1b532c48a4",
    claims=("08e9d22069724b10acdb3bcc8b2feb43","9f3a445139b84bbe87ca71eef3272854"),
    files=(
        ("admission-approval.json","4d39a210311c391617bb46293acd8e069eab73358e46d6e9e1562d8e2f93a454",False),
        ("approved-target.json","07b83eab1b63cf4aa3cc631fab2467ef8212fcd3df7a48dfbe45dbfc82435c4e",False),
        ("coordinator-one-shot.log","0f24d0205a8422286a91ea8c85fda4a4fa39269712d0eb708c4c2fd195aa7658",True),
        (f"forge-checkpoint-gate-{_PRE_RUN}.json","577ad0de5ec22561d790ea087bdb625239261db500ef45f235767e55fa27f68a",True),
        (f"forge-harmless-gate-{_PRE_RUN}-a.json","0a159f43372514f0d15f4fb089db92bc23c2bc2c096337d8ce1a37995116e97f",True),
        (f"forge-harmless-gate-{_PRE_RUN}-b.json","ed8a3b6ef86f6141af7a1ac47a5aa0e47ac677b8263b911c7d1538bfee846a56",True),
        ("forge-lab-attempt.json","1b3a2b0cffa3f21df6a12c70998a7caf380f9f929f9353fd5e07fe15165648ec",True),
        ("forge-lab-manifest.json","1d44918edaaf998e14dac3f91bf36d912e6902ee12deeebd18f3d3ad91fcc668",False),
        ("managed-runtime.json","4b8f1add38da3692567f3cb01ed370e91ccf02a265be2608053d7ecc40d09d90",False),
        ("native-checkpoint.json","bbe1b771c1ae412bbee7d4fb9fe32fca8cdc91618199c56f3caf9a122de39158",True),
        ("owner-a.json","2d7ca875e11dd6f4edfd63686894a0216330b5d66591a485feff4f22968d9133",False),
        ("owner-a.json.ready.json","930dd4ae2f877ee899b18cd34f99c809a77fa5a034714fd19bd9cea4883e3d42",True),
        ("owner-b.json","147f4a6ad7e73d73ee8b8ba4ad0b350857ea43bdfa4db081d4e58920f872f21e",False),
        ("preliminary-native-observation.json","bbe1b771c1ae412bbee7d4fb9fe32fca8cdc91618199c56f3caf9a122de39158",False),
        ("reviewed_managed_3436096c.py","6ffff633f5e8e084a253b1099fa6e7e1082e7a36f9121e03301792d181e128cd",False),
        ("role-a-gate.json","1e85985cc0e32f0edafbe8a3895b0866433adbaecdb0a65563f41ea802e4fdcd",True),
        ("role-b-gate.json","aac359d0ede93bad73226a650648a65e536062496c082010b44914cc8c7c93f5",True),
        ("run-attempt.json","26fffc0844a282cc2c1f895138c85afff4362bda9311d85bca1d962d1861dd6d",True),
        ("start-exact-reviewed-pair.ps1","278bd9fddd22786b0ec3c2c723408854efb279548c016964435901e9d539fa5a",False),
        (f"{_PRE_FLIGHT}/echo.log","1dbe6a86eeadf7b849bf70652fa25da5384133599390694c4dda1f7c741886c2",True),
        (f"{_PRE_FLIGHT}/preflight-result.json","c75a7a1cc71fdcbd4c3be73e41b51f78dc49903a091351e7153fb0e1e7a0e68d",True),
        (f"{_PRE_RUN}/role-a-start.json","9a289b9b816d2564ca7ac447eeccc77af4250f3fe4ccd46b239ed3832e9757b0",True),
        (f"{_PRE_RUN}/role-a.log",_PRE_EMPTY,True),
        (f"{_PRE_RUN}/role-b-start.json","57ec9fb58d65b2261a4e31f34561cf879479e5fd2b90d796a77e3c8f8877556f",True),
        (f"{_PRE_RUN}/role-b.log",_PRE_EMPTY,True),
        (f"{_PRE_RUN}/state.jsonl","ff137e80dfaf62cdc8dc1994d6612149f687f62ff5ae2f9a7941e872cc0f8c31",True),
    ),
    dirs=(_PRE_FLIGHT,_PRE_RUN,f"{_PRE_RUN}/trace-a",f"{_PRE_RUN}/trace-b"),
    proof_files=(
        ("closed","historic-pair-974-980-3436096c-independent-closed.json",
         "9dc9456a6111997f5973d3d80ac80e40ac8524a1999f4d15695b8ca93a1cca12"),
        ("snapshot","historic-pair-974-980-3436096c-snapshot-before-release.json",
         "125d3bd28d6efec7a94805356288b8832f0cb4e0c9aef1e0475ab7a207ddb53e"),
        ("process","historic-pair-974-980-3436096c-PC2-process-inventory.json",
         "c76a89f46b84b21d66b1322a0a11e506af22311765302bed997a4458eb7591ef"),
        ("approval","historic-pair-974-980-3436096c-pre-admit-approval.json",
         "a5eead9d288384c5c570567beb1cc06c3a07f582ef3243b1d6ccc99a9b40a769"),
    ),
    snapshot_digest="13bdee6b5d193c48e25c0f9b5c785ed6c6f23f4afff7cb385cc223151abffb57",
    snapshot_utc="2027-01-02T02:05:15.464540+00:00",process_utc="2027-01-02T02:13:30.5884402Z",
    approval_utc="2027-01-02T02:14:27Z",review_id="pc2-3436096c-974-980-pre-admit-20270102",
    approval_scope="Owner explicitly approves reconciliation of this exact stopped attempt, using independently unchanged 40/40 native tables, zero operations and sessions, no admitted SQL. Preserve all old evidence, never repeat old attempt, no product acceptance or future-launch authority by this receipt alone.",
    winps_sha="9785001b0dcf755eddb8af294a373c0b87b2498660f724e76c4d53f9c217c7a3",
)


def _pre_admit_path(fixture):
    case=PRE_ADMIT_CASE
    if fixture==case.fixture or fixture.name==case.fixture.name:
        machine.need(fixture==case.fixture,"PRE_ADMIT_EXACT_FIXTURE_REQUIRED")
        return case
    return None


def _pre_admit_legacy_acl(descriptor,sid,directory):
    # Literal observed legacy DACL: BA owns the object; only inherited
    # current-user and SYSTEM full control. No AI flag, no other descriptor.
    flags="OICIID" if directory else "ID"
    return descriptor==f"O:BAD:(A;{flags};FA;;;{sid})(A;{flags};FA;;;SY)"


def _pre_admit_legacy_reader(case,private,client,pairing):
    sid=pairing.current_user_sid()
    machine.need(sid is not None,"PRE_ADMIT_LOCAL_OWNER_UNKNOWN")
    private(case.fixture,directory=True)
    permitted_files={name for name,_,legacy in case.files if legacy}
    def verify(path,directory=False):
        private(case.fixture,directory=True)
        rr.lab._no_reparse(path)
        machine.need(path.is_relative_to(case.fixture) and
                     path.relative_to(case.fixture).as_posix() in (case.dirs if directory else permitted_files) and
                     (path.is_dir() if directory else path.is_file()) and
                     _pre_admit_legacy_acl(client.windows_sddl(path),sid,directory),
                     "PRE_ADMIT_HISTORICAL_ACL_REFUSED")
    return verify


def _pre_admit_receipt_private(case,path,private,legacy):
    expected=case.fixture/case.run_name/RECONCILIATION_NAME
    machine.need(path==expected,"PRE_ADMIT_RECEIPT_PATH_REFUSED")
    def verify(candidate,directory=False):
        if directory:
            machine.need(candidate==expected.parent,"PRE_ADMIT_RECEIPT_PATH_REFUSED")
            legacy(candidate,directory=True)
        else:
            machine.need(candidate==expected,"PRE_ADMIT_RECEIPT_PATH_REFUSED")
            private(candidate)
    return verify


def _pre_admit_contents(case,private,legacy):
    machine.need(legacy is not None,"PRE_ADMIT_HISTORICAL_READER_REQUIRED")
    private(case.fixture,directory=True)
    dirs=set(case.dirs)
    files={name for name,_,_ in case.files}
    receipt=case.run_name+"/"+RECONCILIATION_NAME
    # Exact old directory inventory, with only one separately private
    # reconciliation receipt permitted after it is created.
    for name in ("",*case.dirs):
        parent=case.fixture/name
        if name:legacy(parent,directory=True)
        children={p.relative_to(case.fixture).as_posix() for p in parent.iterdir()}
        expected={x for x in dirs|files if Path(x).parent.as_posix()==(name or ".")}
        if name==case.run_name and receipt in children:
            private(case.fixture/receipt)
            expected.add(receipt)
        machine.need(children==expected,"PRE_ADMIT_UNEXPECTED_OR_MISSING_ARTIFACT")
    result={}
    for name,pin,old_acl in case.files:
        path=case.fixture/name
        reader=legacy if old_acl else private
        rr.lab._no_reparse(path);reader(path)
        with path.open("rb") as handle: raw=handle.read(rr.lab.MAX_METADATA+1)
        reader(path)
        machine.need(len(raw)<=rr.lab.MAX_METADATA and hashlib.sha256(raw).hexdigest()==pin,
                     "PRE_ADMIT_HISTORICAL_PIN_CHANGED")
        result[name]=raw
    return result


def _pre_admit_json(raw):
    value=json.loads(raw.decode("utf-8-sig"),object_pairs_hook=rr.lab._unique_pairs)
    machine.need(type(value) is dict,"PRE_ADMIT_OBJECT_REQUIRED")
    return value


def _pre_admit_proof(case,key,private):
    path,pin=case.proof(key)
    machine.need(machine.sha(pin) and path.parent==case.fixture.parent,
                 "PRE_ADMIT_APPROVAL_OR_PROOF_NOT_PINNED")
    raw,digest=_reconciliation_file(path,private)
    machine.need(digest==pin,"PRE_ADMIT_EXTERNAL_PROOF_CHANGED")
    return _pre_admit_json(raw),digest


def _pre_admit_history(case,private,legacy):
    p=rr.managed
    raw=_pre_admit_contents(case,private,legacy)
    load=lambda name:_pre_admit_json(raw[name])
    record=load(rr.ATTEMPT_NAME)
    meta=rr.managed_pair(load(rr.lab.MANIFEST))
    claims=[meta["roles"][role]["runId"] for role in OPENING.roles]
    target=meta["target"]
    ident=[target[k] for k in ("databaseGuid","deployment","epoch")]
    machine.need(_target_owner(meta)=="pc2" and target["clientMachine"]=="WIN-03810OJ4GLM" and
        meta["productSha"]==meta["toolingSha"]==record["repoSha"]==case.repo_sha and
        record["case"]==OPENING.case and record["once"] is True and record["synthetic"] is False and
        record["roles"]==list(OPENING.roles) and record["roleTargets"]==OPENING.targets() and
        record["manifestSha256"]==case.pin(rr.lab.MANIFEST) and record["claims"]==claims==list(case.claims) and
        record["reviewedApprovalSha256"]==case.pin("admission-approval.json") and
        record["identityGuidDeploymentEpoch"]==ident and record["runDirectoryName"]==case.run_name and
        record["liveCheckpointSha256"]==case.pin("native-checkpoint.json") and
        record["approvedTargetSha256"]==target["approvedTargetSha256"]==case.pin("approved-target.json") and
        p.same(meta["roles"]["a"]["baseline"],meta["roles"]["b"]["baseline"]),
        "PRE_ADMIT_ATTEMPT_MISMATCH")
    marker=case.pin(rr.ATTEMPT_NAME);manifest=case.pin(rr.lab.MANIFEST)
    projection=load("run-attempt.json")
    machine.need(projection["OuterAttemptSha256"]==marker and projection["ManifestSha256"]==manifest and
        projection["RepoSha"]==case.repo_sha and projection["Roles"]==list(OPENING.roles) and
        projection["Case"]==OPENING.case and projection["RoleTargets"]==OPENING.targets() and
        [projection[k] for k in ("DatabaseGuid","DeploymentId","Epoch")]==ident,
        "PRE_ADMIT_PROJECTION_MISMATCH")
    events=[_pre_admit_json(line) for line in raw[f"{case.run_name}/state.jsonl"].splitlines()]
    steps=[("ATTEMPT_CONSUMED",None),("ROLE_START_REQUESTED","a"),("ROLE_STARTED","a"),
           ("ROLE_START_REQUESTED","b"),("ROLE_STARTED","b"),("HOLD_CONSUMED_NO_RETRY",None)]
    machine.need(len(events)==len(steps) and all(set(e)==({"state","utc"} if role is None else
        {"state","utc","role"}) and (e["state"],e.get("role"))==(step,role)
        for e,(step,role) in zip(events,steps)),"PRE_ADMIT_STATE_MISMATCH")
    times=[_reconciliation_utc(e["utc"]) for e in events]
    machine.need(_reconciliation_utc(record["consumedAtUtc"])<=times[0] and times==sorted(times),
                 "PRE_ADMIT_STATE_TIME_MISMATCH")
    # Inventory and exact pins establish absence of ALL B READY, ADMIT,
    # MOUNTED, OBSERVE, OBSERVED, CLOSE, profiles, native late proof and terminal.
    for role in OPENING.roles:
        row=meta["roles"][role]
        owner=load(row["casePayload"]["basename"])
        machine.need(case.pin(row["casePayload"]["basename"])==row["casePayload"]["sha256"] and
            p.same(owner,rr.owner_payload(meta,role)) and
            load(f"{case.run_name}/role-{role}-start.json")==dict(role=role,attemptSha256=marker) and
            not raw[f"{case.run_name}/role-{role}.log"],"PRE_ADMIT_ROLE_ARTIFACT_CHANGED")
        gate=load(f"role-{role}-gate.json")
        p.fields(gate,"protocol purpose gateToken case role repoSha manifestSha256 attemptSha256",
                 "PRE_ADMIT_GATE_SCHEMA")
        p.pin(gate["gateToken"],32,"PRE_ADMIT_GATE_PIN")
        machine.need(gate["protocol"]==PROTOCOL and gate["purpose"]=="role" and gate["case"]==OPENING.case and
            gate["role"]==role and gate["repoSha"]==case.repo_sha and gate["manifestSha256"]==manifest and
            gate["attemptSha256"]==marker,"PRE_ADMIT_GATE_MISMATCH")
    ready=load("owner-a.json.ready.json");row=meta["roles"]["a"]
    p.fields(ready,"schema runId role casePayloadSha256 childPid childStartUtcTicks childNonce status "
        "executableSha256 assemblySha256 createdAtUtc deadlineUtc","PRE_ADMIT_READY_SCHEMA")
    for key in ("childPid","childStartUtcTicks"):p.number(ready[key],1,"PRE_ADMIT_PROCESS_ID")
    p.pin(ready["childNonce"],32,"PRE_ADMIT_READY_NONCE")
    machine.need(ready["schema"]=="gmc-forge.managed-readonly-ready.v1" and ready["status"]=="READY_NO_SQL" and
        ready["runId"]==row["runId"] and ready["role"]=="a" and
        ready["casePayloadSha256"]==row["casePayload"]["sha256"] and
        ready["executableSha256"]==meta["executableSha256"] and ready["assemblySha256"]==meta["assemblySha256"] and
        times[0]<=_reconciliation_utc(ready["createdAtUtc"])<=times[-1] and
        _reconciliation_utc(ready["createdAtUtc"])<_reconciliation_utc(ready["deadlineUtc"]),
        "PRE_ADMIT_READY_MISMATCH")
    _closed_window(meta,load("native-checkpoint.json"),"checkpoint")
    closed,closed_sha=_pre_admit_proof(case,"closed",private)
    _closed_window(meta,closed,"closed")
    historical,snapshot_sha=_pre_admit_proof(case,"snapshot",private)
    p.fields(historical,"consumedMarkerSha256 independentClosedSha256 observedAtUtc snapshot",
        "PRE_ADMIT_HISTORICAL_SNAPSHOT_SCHEMA")
    machine.need(historical["consumedMarkerSha256"]==marker and historical["independentClosedSha256"]==closed_sha and
        historical["observedAtUtc"]==case.snapshot_utc and times[-1]<=_reconciliation_utc(case.snapshot_utc) and
        len(historical["snapshot"]["claims"])==2 and historical["snapshot"]["executionAllowed"] is False and
        historical["snapshot"]["currentPass"] is False and
        verified_pair(meta,historical["snapshot"])==case.snapshot_digest,
        "PRE_ADMIT_HISTORICAL_PAIR_MISMATCH")
    inventory,process_sha=_pre_admit_proof(case,"process",private)
    expected_inventory=dict(schema="gmc-forge.pc2-closed-process-inventory.v1",observedAtUtc=case.process_utc,
        clientMachine="WIN-03810OJ4GLM",fixture=str(case.fixture),knownAProcessId=ready["childPid"],
        knownAStartUtcTicks=ready["childStartUtcTicks"],knownAProcessStillPresent=False,knownAIdentityExited=True,
        historicalProcessIdentityComplete=False,appCheckProcessCount=0,consumedOwnedRunnerProcessCount=0,
        unreadableCandidateShellCount=0,observerAncestorCount=4,currentNoLocalClients=True,noSqlOrWpfStarted=True)
    machine.need(p.same(inventory,expected_inventory) and
        _reconciliation_utc(case.snapshot_utc)<=_reconciliation_utc(case.process_utc),
        "PRE_ADMIT_PROCESS_INVENTORY_MISMATCH")
    approval,approval_sha=_pre_admit_proof(case,"approval",private)
    expected_approval=dict(schema=PRE_ADMIT_APPROVAL_SCHEMA,fixtureName=case.fixture.name,
        runName=case.run_name,reviewId=case.review_id,markerSha256=marker,manifestSha256=manifest,
        historicalRepoSha=case.repo_sha,nativeBeforeSha256=case.pin("native-checkpoint.json"),
        independentNativeClosedSha256=closed_sha,historicalRegistryArtifactSha256=snapshot_sha,
        historicalRegistrySnapshotSha256=case.snapshot_digest,observedCurrentProcessInventorySha256=process_sha,
        historicalProcessIdentityComplete=False,knownAIdentityExited=True,nativeNoWrite=True,
        accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
        userApprovalScope=case.approval_scope,userApprovalUtc=case.approval_utc)
    machine.need(p.same(approval,expected_approval) and
        _reconciliation_utc(case.process_utc)<=_reconciliation_utc(case.approval_utc),
        "PRE_ADMIT_EXACT_APPROVAL_REQUIRED")
    # No claim of historical B/host identity. The authenticated pair snapshot
    # was retained AFTER HOLD, BEFORE release; it is not an ADMIT lease digest.
    bindings=dict(historicalEvidenceKind=PRE_ADMIT_KIND,attemptSha256=marker,manifestSha256=manifest,
        productSha=case.repo_sha,toolingSha=case.repo_sha,identityGuidDeploymentEpoch=ident,claims=claims,
        nativeCheckpointSha256=case.pin("native-checkpoint.json"),independentNativeProofSha256=closed_sha,
        historicalRegistryArtifactSha256=snapshot_sha,historicalRegistrySnapshotSha256=case.snapshot_digest,
        historicalRegistryObservedUtc=case.snapshot_utc,historicalRegistryObservationPhase="after_hold_before_release",
        processInventorySha256=process_sha,processInventoryObservedUtc=case.process_utc,
        historicalProcessIdentityComplete=False,knownAIdentityExited=True,currentNoLocalClients=True,
        unknownHistoricalIdentities=["a-host","b-host","b-child"],nativeNoWrite=True,
        approvalSha256=approval_sha,reviewId=case.review_id,userApprovalUtc=case.approval_utc,
        stateSha256=case.pin(f"{case.run_name}/state.jsonl"),projectionSha256=case.pin("run-attempt.json"),
        historicalArtifactsSha256=machine.canonical_digest(list(case.files)),
        historicalAclKind="exact_admin_inherited_defect_read_only",readyASha256=case.pin("owner-a.json.ready.json"))
    return case.fixture/case.run_name,meta,bindings,[(ready["childPid"],ready["childStartUtcTicks"])],_reconciliation_utc(case.approval_utc)


def _pre_admit_current_snapshot(meta,snapshot,current_sha):
    digest=_reconciliation_snapshot(meta,snapshot,current_sha)
    old={r["runId"] for r in meta["roles"].values()}
    machine.need(not any(r["claimId"] in old or any(k==rr.managed.MECHANISM or
        k.startswith("qa-testhome-193-") for k in r["readMechanisms"]+r["writeMechanisms"])
        for r in snapshot["claims"]),"PRE_ADMIT_TARGET_LEASE_STILL_ACTIVE")
    return digest


def _pre_admit_process_rows_clear(case,rows):
    # Current inventory is independent of historical process identity. Reject
    # unreadable candidate shells and any exact consumed runner references.
    shells={"powershell.exe","pwsh.exe","cmd.exe","python.exe","pythonw.exe","py.exe"}
    apps={"gmc-smeta-next.exe","gmcsmeta.app.exe","gmcsmeta.app.checks.exe"}
    machine.need(type(rows) is list and len(rows)<=4096,"PRE_ADMIT_PROCESS_INVENTORY_REQUIRED")
    needles=(case.fixture.name.casefold(),case.run_name.casefold(),case.pin(rr.ATTEMPT_NAME))
    seen=set()
    for row in rows:
        machine.need(type(row) is dict and set(row)=={"ProcessId","Name","CommandLine"} and
            type(row["ProcessId"]) is int and row["ProcessId"]>0 and row["ProcessId"] not in seen and
            isinstance(row["Name"],str),"PRE_ADMIT_PROCESS_INVENTORY_SHAPE")
        seen.add(row["ProcessId"]);name=row["Name"].casefold()
        machine.need(name not in apps and name in shells,"PRE_ADMIT_APP_PROCESS_STILL_ACTIVE")
        text=row["CommandLine"]
        machine.need(isinstance(text,str) and text and len(text)<=262144,"PRE_ADMIT_UNREADABLE_PROCESS")
        # Managed PowerShell commands carry the fixed parameters as nested
        # base64. Decode only bounded recognized tokens; never log their text.
        queue=[text];decodes=0
        while queue:
            value=queue.pop()
            machine.need(not any(n in value.casefold() for n in needles),"PRE_ADMIT_OWNED_RUNNER_STILL_ACTIVE")
            tokens=re.findall(r"(?i)(?:-(?:encodedcommand|enc)\s+|FromBase64String\(\s*['\"])([A-Za-z0-9+/=]+)",value)
            if re.search(r"(?i)(?:-encodedcommand|-enc)\s+",value):
                machine.need(bool(tokens),"PRE_ADMIT_UNREADABLE_ENCODED_PROCESS")
            for encoded in tokens:
                decodes+=1
                machine.need(decodes<=32,"PRE_ADMIT_PROCESS_ENCODING_LIMIT")
                try:
                    decoded=base64.b64decode(encoded,validate=True)
                    # WinPS -EncodedCommand is UTF-16LE; nested parameters UTF-8.
                    content=decoded.decode("utf-16-le" if b"\x00" in decoded else "utf-8")
                except (ValueError,UnicodeError):
                    raise machine.Refused("PRE_ADMIT_UNREADABLE_ENCODED_PROCESS") from None
                machine.need(len(content)<len(value),"PRE_ADMIT_PROCESS_ENCODING_LIMIT")
                queue.append(content)
    return True


def _pre_admit_current_processes(case):
    machine.need(os.name=="nt" and socket.gethostname().upper()=="WIN-03810OJ4GLM",
                 "PRE_ADMIT_CLIENT_MACHINE_REQUIRED")
    # Read-only native local process inventory. No application, SQL, kill or
    # policy change. Use the same hash-pinned system WinPS as the actual run.
    directory=ctypes.create_unicode_buffer(32768)
    length=ctypes.windll.kernel32.GetSystemDirectoryW(directory,len(directory))
    machine.need(0<length<len(directory),"PRE_ADMIT_SYSTEM_PATH_REQUIRED")
    shell=Path(directory.value)/"WindowsPowerShell/v1.0/powershell.exe"
    machine.need(rr.digest(shell)==case.winps_sha,"PRE_ADMIT_SYSTEM_BINARY_CHANGED")
    script="""$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$rows=@(Get-CimInstance Win32_Process -Filter "Name='GMC-Smeta-Next.exe' OR Name='GmcSmeta.App.exe' OR Name='GmcSmeta.App.Checks.exe' OR Name='powershell.exe' OR Name='pwsh.exe' OR Name='cmd.exe' OR Name='python.exe' OR Name='pythonw.exe' OR Name='py.exe'" | Select-Object Name,ProcessId,CommandLine)
[Console]::WriteLine((ConvertTo-Json -InputObject $rows -Compress -Depth 4))
"""
    encoded=base64.b64encode(script.encode("utf-16-le")).decode("ascii")
    try:
        proc=subprocess.run([str(shell),"-NoProfile","-NonInteractive","-EncodedCommand",encoded],
            capture_output=True,timeout=20,creationflags=0x08000000)
        machine.need(proc.returncode==0 and not proc.stderr and len(proc.stdout)<=2097152,
                     "PRE_ADMIT_CURRENT_PROCESS_READ_REFUSED")
        rows=json.loads(proc.stdout.decode("utf-8-sig"),object_pairs_hook=rr.lab._unique_pairs)
    except (OSError,ValueError,subprocess.TimeoutExpired):
        raise machine.Refused("PRE_ADMIT_CURRENT_PROCESS_READ_REFUSED") from None
    return _pre_admit_process_rows_clear(case,rows)


def _reconciliation_private(fixture,repo,client,pairing):
    base=client.private_verifier(fixture,Path(repo),pairing)
    base(fixture,directory=True)
    sid=pairing.current_user_sid()
    machine.need(sid is not None,"RECONCILIATION_LOCAL_OWNER_UNKNOWN")
    def verify(path,directory=False):
        if directory and path.parent==fixture and rr.lab.RUN_NAME.fullmatch(path.name):
            # The existing runner creates this nested directory by mkdir. Its
            # inherited DACL has precisely the fixture's two user/SYSTEM ACEs.
            # Do NOT modify historical ACLs or accept a foreign inherited ACE.
            rr.lab._no_reparse(path)
            machine.need(path.is_dir() and not path.is_relative_to(Path(repo)),"RECONCILIATION_RUN_PATH")
            owner,sep,dacl=client.windows_sddl(path).partition("D:")
            machine.need(sep and owner=="O:"+sid,"RECONCILIATION_RUN_OWNER")
            if pairing.private_sddl("D:"+dacl,sid):return
            match=re.fullmatch(r"AI(\([^()]+\)\([^()]+\))",dacl)
            machine.need(match,"RECONCILIATION_RUN_ACL")
            principals=set()
            for ace in re.findall(r"\(([^()]+)\)",match.group(1)):
                fields=ace.split(";")
                machine.need(len(fields)==6 and fields[0]=="A" and fields[1] in ("OICIID","CIOIID")
                    and fields[2].casefold() in ("fa","0x1f01ff") and not fields[3] and not fields[4],
                    "RECONCILIATION_RUN_ACL")
                principals.add("S-1-5-18" if fields[5]=="SY" else fields[5])
            machine.need(principals=={sid,"S-1-5-18"},"RECONCILIATION_RUN_ACL")
        else:base(path,directory)
    return verify


def _reconciliation_file(path,private,limit=rr.lab.MAX_METADATA):
    rr.lab._no_reparse(path)
    private(path)
    raw=rr.lab._read_metadata(path,limit,"RECONCILIATION_ARTIFACT_MISSING")
    return raw,hashlib.sha256(raw).hexdigest()


def _reconciliation_json(path,private):
    raw,digest=_reconciliation_file(path,private)
    d=json.loads(raw.decode("utf-8-sig"),object_pairs_hook=rr.lab._unique_pairs)
    machine.need(type(d) is dict,"RECONCILIATION_OBJECT_REQUIRED")
    return d,digest


def _reconciliation_utc(text):
    machine.need(isinstance(text,str) and len(text)<=40,"RECONCILIATION_TIME")
    value=datetime.fromisoformat(text.replace("Z","+00:00"))
    machine.need(value.utcoffset()==timedelta(),"RECONCILIATION_TIME")
    return value


def _closed_window(meta,window,phase):
    check_window(meta,window,[])
    check_owner(meta,window,phase)
    machine.need(window["ExecutionAllowed"] is False and window["CurrentPass"] is False and
        window["ReadOnlyRoster"]["ExecutionAllowed"] is False and window["ReadOnlyRoster"]["CurrentPass"] is False,
        "RECONCILIATION_NATIVE_AUTHORITY_REFUSED")



# Exact fourth historical case: both clients observed and received CLOSE, but the
# coordinator did not prove their exits. The historic exit code is UNKNOWN,
# including when the current handshake would return diagnostic exit 2. This
# is never a runner terminal report, product acceptance, or a retry.
OBSERVED_CLOSE_KIND="exact_pc2_observed_close_no_write"
OBSERVED_CLOSE_APPROVAL_SCHEMA="gmc-forge.reviewed-exact-observed-close-reconciliation.v1"
OBSERVED_CLOSE_PROOF="pc2-974-980-53d5abd2-closed-after-hold-observed.json"
OBSERVED_CLOSE_SNAPSHOT="observed-close-snapshot-before-release.json"
OBSERVED_CLOSE_CRITERIA="viewportPlus4 portionsLe64 sameCollection exactHeaderSums selectionRetained focusRetained scrollRetained earlyEditFenceWitnessed hiddenPrewarmWitnessed staleFailedOwnerWitnessed"


@dataclass(frozen=True)
class ReviewedObservedCloseCase:
    fixture: Path
    run_name: str
    repo_sha: str
    claims: tuple
    files: tuple # (relative path, sha256, legacy admin ACL)
    dirs: tuple # (relative path, legacy admin ACL)
    inventory_sha: str
    snapshot_digest: str
    snapshot_utc: str
    review_id: str
    approval_scope: str
    approval_sha: str | None=None # separately authorized and pinned, never self-approve

    def pin(self,name):
        return next(digest for path,digest,_ in self.files if path==name)


OBSERVED_CLOSE_CASE=ReviewedObservedCloseCase(
    fixture=Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-managed-lab-evidence\fixture-f66a5740b087416db963e90aa2a941e4"),
    run_name="forge-run-32356871ce9245ef9b99dc87c6237dbd",
    repo_sha="53d5abd226ea8bc1fa4d9c24dee048edc96cb3e6",
    claims=("1aeeecec09dd4816adb5ddc05fa99139","0afc41fc9873412a8b351e7e6791bdfe"),
    files=(
        ('admission-approval.json', '2a2f71672f09f9dd186b47208515be888de975383654838a9200622598698e8c', False),
        ('approved-target.json', '905dc495300f2281c20eccf7d2462b8709162903458b8dccc55d46ee6a82d805', False),
        ('coordinator-one-shot.log', '21e49c82e83038ef479bc07d3e5020f76fe48de5096a6b3436aed9bf5cc49e8e', True),
        ('forge-checkpoint-gate-forge-run-32356871ce9245ef9b99dc87c6237dbd.json', '2c08ecaf71953d56c90fe66d120bc2b6442d443b13c0fb4401d43675ab6cab8a', False),
        ('forge-harmless-gate-forge-run-32356871ce9245ef9b99dc87c6237dbd-a.json', 'e9d49547ce2ebb4d0599e1bdf978360810939cbe2c1ccdd8251744928d67e829', False),
        ('forge-harmless-gate-forge-run-32356871ce9245ef9b99dc87c6237dbd-a.owner-proof', '617b8cc72e333db935d61d709d00081eb7d1ef7d7de27db70a2edc536cbd2b8d', False),
        ('forge-harmless-gate-forge-run-32356871ce9245ef9b99dc87c6237dbd-b.json', 'f4e5b43e8cb1c2145364880a57f9e09d2a163a9e2e485eed608b7ad3dd6000c3', False),
        ('forge-harmless-gate-forge-run-32356871ce9245ef9b99dc87c6237dbd-b.owner-proof', 'a13229d4be930150f78ecdaec219973822999e370283b62e44aa0c3115a7068e', False),
        ('forge-lab-attempt.json', '9d4fbc1b7e2c349f27e500684861de20023d36b6fa1c6b5b489c4ed52da8fb2e', False),
        ('forge-lab-manifest.json', 'b15fca08312791f651967c4b0a100a789405354535558adde876563a909bb8d4', False),
        ('forge-launcher-preflight-53d5abd2/echo.log', '1dbe6a86eeadf7b849bf70652fa25da5384133599390694c4dda1f7c741886c2', True),
        ('forge-launcher-preflight-53d5abd2/preflight-result.json', '9adcad4137c73a6acabbf41df06f5bbf3f89ed2ca19d5f2d942a5f6c68e661f5', True),
        ('forge-mounted-gate-forge-run-32356871ce9245ef9b99dc87c6237dbd.json', 'c9e14e6432b97fc3ec6b3eb150f5c4f72145a49c9f742d4d9c628fe30a1d2a8f', False),
        ('forge-observed-gate-forge-run-32356871ce9245ef9b99dc87c6237dbd.json', '528c5a25c19f8531ec7743eb537dbeb4313ee8625de215a91a09005d2f66855e', False),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd/role-a-start.json', '2d19a62effd18d85b73ed071eb79a546b34e8c227c0a4596dfaa7a0c1b50121c', False),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd/role-a.log', '5f406933914e069c5a11631fb0a49bfc20b627310bc05184f19e11006e33cebf', False),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd/role-b-start.json', 'ff0d08768f14fdee52adc262a8980b8df438280ade56abe5106ade5807890a9e', False),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd/role-b.log', '9ceddb3d84ec015da9c59d1dc7200d12b0b2642407fbe08849eb4262abd29c00', False),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd/state.jsonl', '3dad54de014fd4caa05b301e064b5dce9927504be96b0a735715bebd5720692d', False),
        ('independent-closed-after-observed.ps1', '191f4a4ac3a3b237478fa1220522de047d2050cf23d38cfc56a4a65450b3d5ab', True),
        ('managed-runtime.json', '594abc60d1bc337e3619228510fddcb8d72811332d1116d8c3b0f02e2e4771a4', False),
        ('native-checkpoint.json', 'bbe1b771c1ae412bbee7d4fb9fe32fca8cdc91618199c56f3caf9a122de39158', False),
        ('native-mounted.json', '62f966fb1950d27d4db6491f44b443035256fc9373cd0d73d31a81dcb50267ff', False),
        ('native-observed.json', '2e854472054dfedb8f76fe42ff179a631f74d6b8f09b238f5a0cd88492253767', False),
        ('observed-close-snapshot-before-release.json', '8a0a29ae8b573a5360de0e82c07991e1e898aa5684a0a69665d2c991a6c3a3b1', False),
        ('owner-a.json', 'b3af5b7dac042672119e14f3c53911def2074d417333d43d420cca936e6a8b53', False),
        ('owner-a.json.admit.json', '2028f04af1b2be8b8c223479c987f7114443d908faacc0a8f179ea099a47309b', False),
        ('owner-a.json.close.json', '364aff9cbce4941038d32723a5586a414602e62487f050500c65625665b5dc20', False),
        ('owner-a.json.mounted.json', '4470d14146253087ea5b5bf4d74c5573b79402fabf5bf161a31c8b1f984dcb29', False),
        ('owner-a.json.observe.json', '14455c05066e1d97bee22b16ad22271322ac1c03ed47a8ed62f0ec9c97cd736d', False),
        ('owner-a.json.observed.json', '9d47391ae898d912a86f1462f47f2582f408536e848b6dafdb3fe5799b347f46', False),
        ('owner-a.json.ready.json', 'eebdd7ee9367630bfd3e812633bde9b35f14239cb81acff170a0a94344c535a0', False),
        ('owner-b.json', 'f1a4b01d1f3a43dc7058ac38bc6a5931bdf7889ed2d272ce77876cb5c83307e7', False),
        ('owner-b.json.admit.json', '835ce14cd290df0068360a38b5f0fedbb2c4c98ea5ca1629c05521bff8d3bcb5', False),
        ('owner-b.json.close.json', '9719e8895d788fee753db290f8f18f2ac7976acb003fc98243c084b602e1d3b7', False),
        ('owner-b.json.mounted.json', 'be9b886122863ce8822dd632a51131081c86c0fe128543b1ecb0a4e214b8489e', False),
        ('owner-b.json.observe.json', '711813192bd246f01e25ac348c851caa4e1c0a7b4642be4d214ad0c34716630b', False),
        ('owner-b.json.observed.json', '7c9e66463fdc7d6af471f35d6ef34c9f96dc87d616dd0e2c38e33a945a953cc4', False),
        ('owner-b.json.ready.json', '66e51f86666aa99d1cb037ec86f32ce87e3676e66af565f09eb7563024df72d5', False),
        ('pc2-974-980-53d5abd2-closed-after-hold-observed.json', '9dc9456a6111997f5973d3d80ac80e40ac8524a1999f4d15695b8ca93a1cca12', False),
        ('pc2-974-980-53d5abd2-closed-after-hold-status.txt', '6a081e530e4d65ffac7bf6db8e01e2dd10098b9971b8c5992b229d5cde10744e', False),
        ('preliminary-native-observation.json', '9dc9456a6111997f5973d3d80ac80e40ac8524a1999f4d15695b8ca93a1cca12', False),
        ('reviewed_managed_53d5abd2.py', '3523eb58ca6185b2c52b73ebd624fd5ce484806b8713c3b872c832e63b48247f', False),
        ('role-a-gate.json', 'f94e11e024d0329fccd44e38d0d0270a86083b043f54593e772b583fa6ff5ec9', False),
        ('role-b-gate.json', '0fce62fb3d61a25fb985130dc46e61c6769989f61dbf2f443614faee99421f0d', False),
        ('run-attempt.json', 'fed461cc1fa63063e2f071f60f161e1335097a459b8e39cb3c201b2da5904d00', False),
        ('start-exact-reviewed-pair.ps1', 'cc91fd7c38e5fcda9e90023dd3130341b700d7d993508e4c0d153ceda28ba8c0', False),
    ),
    dirs=(
        ('forge-launcher-preflight-53d5abd2', True),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd', False),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd/trace-a', False),
        ('forge-run-32356871ce9245ef9b99dc87c6237dbd/trace-b', False),
        ('profile-a', False),
        ('profile-b', False),
    ),
    inventory_sha="cd91f2c4804044b37160947a7f70bd4cbeb6e0b2e729f0911827c4b24d140924",
    snapshot_digest="7264969fda3d5e3ec941fa3b4fbc89d381ebcc44c06c713907f5ac41f8d7db8a",
    snapshot_utc="2027-01-02T02:49:07.632878+00:00",
    review_id="pc2-53d5abd2-974-980-observed-close-20270102",
    approval_sha="54b873e1b2b11cc665eed1aba7dcefb22218112d1dd482c5c9de5326ba4fc936",
    approval_scope="Owner explicitly approves reconciliation of this exact stopped observed-close attempt, using independently unchanged native owner and collateral, zero operations and closed sessions. Historical role exit codes are unverified. Preserve all old evidence, never repeat old attempt, no product acceptance or future-launch authority by this receipt alone.",
)



def _observed_close_path(fixture):
    case=OBSERVED_CLOSE_CASE
    if fixture==case.fixture or fixture.name==case.fixture.name:
        machine.need(fixture==case.fixture,"OBSERVED_CLOSE_EXACT_FIXTURE_REQUIRED")
        return case
    return None


def _observed_close_legacy_reader(case,private,client,pairing):
    sid=pairing.current_user_sid()
    machine.need(sid is not None,"OBSERVED_CLOSE_LOCAL_OWNER_UNKNOWN")
    private(case.fixture,directory=True)
    permitted_files={name for name,_,legacy in case.files if legacy}
    permitted_dirs={name for name,legacy in case.dirs if legacy}
    def verify(path,directory=False):
        private(case.fixture,directory=True)
        rr.lab._no_reparse(path)
        machine.need(path.is_relative_to(case.fixture) and
                     path.relative_to(case.fixture).as_posix() in (permitted_dirs if directory else permitted_files) and
                     (path.is_dir() if directory else path.is_file()) and
                     _pre_admit_legacy_acl(client.windows_sddl(path),sid,directory),
                     "OBSERVED_CLOSE_HISTORICAL_ACL_REFUSED")
    return verify


def _observed_close_contents(case,private,legacy):
    machine.need(legacy is not None and _observed_close_path(case.fixture)==case,
                 "OBSERVED_CLOSE_EXACT_READER_REQUIRED")
    machine.need(machine.canonical_digest(dict(files=case.files,dirs=case.dirs))==case.inventory_sha,
                 "OBSERVED_CLOSE_INVENTORY_PIN_CHANGED")
    private(case.fixture,directory=True)
    dirs={name:old_acl for name,old_acl in case.dirs}
    files={name:(pin,old_acl) for name,pin,old_acl in case.files}
    machine.need(len(dirs)==len(case.dirs) and len(files)==len(case.files) and
                 not set(dirs).intersection(files),"OBSERVED_CLOSE_INVENTORY_INVALID")
    receipt=case.run_name+"/"+RECONCILIATION_NAME
    # The only legal additions to this exact historical inventory are the
    # separately reviewed private approval and exclusive private receipt.
    for name in ("",*dirs):
        parent=case.fixture/name
        rr.lab._no_reparse(parent)
        (legacy if dirs.get(name) else private)(parent,directory=True)
        children={p.relative_to(case.fixture).as_posix() for p in parent.iterdir()}
        expected={x for x in set(dirs)|set(files) if Path(x).parent.as_posix()==(name or ".")}
        for added,where in ((RECONCILIATION_APPROVAL,""),(receipt,case.run_name)):
            if name==where and added in children:
                path=case.fixture/added
                rr.lab._no_reparse(path);private(path)
                machine.need(path.is_file(),"OBSERVED_CLOSE_UNEXPECTED_ARTIFACT")
                expected.add(added)
        machine.need(children==expected,"OBSERVED_CLOSE_UNEXPECTED_OR_MISSING_ARTIFACT")
    result={}
    for name,(pin,old_acl) in files.items():
        path=case.fixture/name
        verify=legacy if old_acl else private
        rr.lab._no_reparse(path);verify(path)
        with path.open("rb") as handle: raw=handle.read(rr.lab.MAX_METADATA+1)
        rr.lab._no_reparse(path);verify(path)
        machine.need(len(raw)<=rr.lab.MAX_METADATA and hashlib.sha256(raw).hexdigest()==pin,
                     "OBSERVED_CLOSE_HISTORICAL_PIN_CHANGED")
        result[name]=raw
    return result


def _observed_close_json(raw):
    value=json.loads(raw.decode("utf-8-sig"),object_pairs_hook=rr.lab._unique_pairs)
    machine.need(type(value) is dict,"OBSERVED_CLOSE_OBJECT_REQUIRED")
    return value


def _observed_close_approval(case,private,bindings,observed_at):
    # Until a separately authorized exact approval's bytes have been pinned,
    # even a perfectly private caller-created JSON cannot authorize a receipt.
    machine.need(machine.sha(case.approval_sha),"OBSERVED_CLOSE_EXPLICIT_APPROVAL_REQUIRED")
    approval,approval_sha=_reconciliation_json(case.fixture/RECONCILIATION_APPROVAL,private)
    p=rr.managed
    machine.need(approval_sha==case.approval_sha,"OBSERVED_CLOSE_APPROVAL_PIN_CHANGED")
    approved=_reconciliation_utc(approval.get("userApprovalUtc"))
    expected=dict(schema=OBSERVED_CLOSE_APPROVAL_SCHEMA,fixtureName=case.fixture.name,runName=case.run_name,
        reviewId=case.review_id,bindingsSha256=machine.canonical_digest(bindings),
        attemptSha256=case.pin(rr.ATTEMPT_NAME),manifestSha256=case.pin(rr.lab.MANIFEST),
        historicalRegistryArtifactSha256=case.pin(OBSERVED_CLOSE_SNAPSHOT),
        independentNativeClosedSha256=case.pin(OBSERVED_CLOSE_PROOF),historicalRoleExitVerified=False,
        historicalNoWrite=True,accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
        userApprovalScope=case.approval_scope,userApprovalUtc=approval["userApprovalUtc"])
    machine.need(p.same(approval,expected) and approved>=observed_at,
                 "OBSERVED_CLOSE_EXACT_APPROVAL_REQUIRED")
    return approval,approval_sha,approved


def _observed_close_native(meta,windows,witness):
    p=rr.managed
    keys="Status ExecutionAllowed CurrentPass Journal CT TrackingBegin JournalObject MinValidCT BaseCT PrefixCount PriorJournalPrefixSha256 Operations Phase OwnerObservation ReadOnlyRoster"
    for phase,window in windows.items():
        p.fields(window,keys,"OBSERVED_CLOSE_NATIVE_SCHEMA")
        owner=p.fields(window["OwnerObservation"],"Status ExecutionAllowed CurrentPass OwnerNamespaceProofSha256 OwnerFingerprintSha256 TargetRowsSha256 CollateralSha256 BusinessTableCount Complete",
                       "OBSERVED_CLOSE_OWNER_SCHEMA")
        machine.need(owner["Status"]=="NATIVE_READONLY_OWNER_OBSERVED" and
            window["ExecutionAllowed"] is False and window["CurrentPass"] is False and
            window["ReadOnlyRoster"]["ExecutionAllowed"] is False and window["ReadOnlyRoster"]["CurrentPass"] is False and
            all(p.same(window[k],windows["checkpoint"][k]) for k in ("MinValidCT","BaseCT","PrefixCount","PriorJournalPrefixSha256")) and
            type(window["MinValidCT"]) is int and 0<=window["MinValidCT"]<=window["BaseCT"],"OBSERVED_CLOSE_NATIVE_CHANGED")
        if phase in ("checkpoint","closed"):
            p.fields(window["ReadOnlyRoster"],"Status ExecutionAllowed CurrentPass Journal CT TrackingBegin JournalObject Participants","OBSERVED_CLOSE_ROSTER_SCHEMA")
            _closed_window(meta,window,phase)
            continue
        roster=p.fields(window["ReadOnlyRoster"],"Status ExecutionAllowed CurrentPass Journal CT TrackingBegin JournalObject Participants Role ServerLoginTimeZone ServerLoginTimeZoneSource ServerUtcOffsetMinutes","OBSERVED_CLOSE_ROSTER_SCHEMA")
        participants=roster["Participants"]
        machine.need(roster["Role"]=="App.Checks" and roster["ServerLoginTimeZone"]=="Vladivostok Standard Time" and
            roster["ServerLoginTimeZoneSource"]=="SQL_CURRENT_TIMEZONE_ID" and p.same(roster["ServerUtcOffsetMinutes"],600) and
            type(participants) is list and len(participants)==2,"OBSERVED_CLOSE_NATIVE_ROSTER_REQUIRED")
        session_ids=set()
        actual=set()
        for row in participants:
            p.fields(row,"processId processStartUtcTicks principalSha256 nativeSessions","OBSERVED_CLOSE_PARTICIPANT_SCHEMA")
            p.pin(row["principalSha256"],64,"OBSERVED_CLOSE_PRINCIPAL_REQUIRED")
            p.number(row["processId"],1,"OBSERVED_CLOSE_PROCESS_REQUIRED")
            p.number(row["processStartUtcTicks"],1,"OBSERVED_CLOSE_PROCESS_REQUIRED")
            actual.add((row["processId"],row["processStartUtcTicks"]))
            sessions=row["nativeSessions"]
            machine.need(type(sessions) is list and len(sessions)==1,"OBSERVED_CLOSE_EXACT_SESSION_REQUIRED")
            session=p.fields(sessions[0],"sessionId loginUtcTicks","OBSERVED_CLOSE_SESSION_SCHEMA")
            p.number(session["sessionId"],1,"OBSERVED_CLOSE_SESSION_REQUIRED")
            p.number(session["loginUtcTicks"],1,"OBSERVED_CLOSE_SESSION_REQUIRED")
            machine.need(session["sessionId"] not in session_ids and session["loginUtcTicks"]>=row["processStartUtcTicks"],
                         "OBSERVED_CLOSE_SESSION_IDENTITY")
            session_ids.add(session["sessionId"])
        expected={(w["childPid"],w["childStartUtcTicks"]) for w in witness.values()}
        machine.need(actual==expected and len(actual)==2 and len({row["principalSha256"] for row in participants})==1,
                     "OBSERVED_CLOSE_NATIVE_PROCESS_BINDING")
        check_window(meta,window,participants);check_owner(meta,window,phase)
    machine.need(p.same(windows["mounted"]["ReadOnlyRoster"],windows["observed"]["ReadOnlyRoster"]),
                 "OBSERVED_CLOSE_PARTICIPANTS_CHANGED")


def _observed_close_evidence(case,private,legacy):
    """Read-only validation of the exact evidence and pre-approval bindings.

    This permits an independent review to present the exact digest for owner
    approval. It cannot authorize or write an approval, receipt, or new slot.
    """
    p=rr.managed
    raw=_observed_close_contents(case,private,legacy)
    def read(name):return _observed_close_json(raw[name])
    def pin(name):return case.pin(name)
    meta=rr.managed_pair(read(rr.lab.MANIFEST));target=meta["target"]
    ident=[target[k] for k in ("databaseGuid","deployment","epoch")]
    claims=[meta["roles"][role]["runId"] for role in OPENING.roles]
    before=meta["roles"]["a"]["baseline"]
    marker=pin(rr.ATTEMPT_NAME);manifest=pin(rr.lab.MANIFEST)
    record=read(rr.ATTEMPT_NAME)
    p.fields(record,"approvedTargetSha256 case claims consumedAtUtc exactWrapperSha256 harmlessRoleProofs identityGuidDeploymentEpoch liveCheckpointSha256 manifestSha256 nativeOracleSha256 once preflightResultSha256 recipePinSha256 repoSha reviewedApprovalSha256 roleTargets roles runDirectoryName synthetic terminalOracleSha256","OBSERVED_CLOSE_ATTEMPT_SCHEMA")
    machine.need(_target_owner(meta)=="pc2" and meta["productSha"]==meta["toolingSha"]==case.repo_sha and
        claims==list(case.claims) and p.same(before,meta["roles"]["b"]["baseline"]) and
        record["case"]==OPENING.case and record["once"] is True and record["synthetic"] is False and
        p.same(record["roles"],list(OPENING.roles)) and p.same(record["roleTargets"],OPENING.targets()) and
        record["repoSha"]==case.repo_sha and record["manifestSha256"]==manifest and
        p.same(record["identityGuidDeploymentEpoch"],ident) and p.same(record["claims"],claims) and
        record["runDirectoryName"]==case.run_name and rr.lab.RUN_NAME.fullmatch(case.run_name) and
        record["approvedTargetSha256"]==target["approvedTargetSha256"]==pin("approved-target.json") and
        record["liveCheckpointSha256"]==pin("native-checkpoint.json") and
        record["reviewedApprovalSha256"]==pin("admission-approval.json"),
        "OBSERVED_CLOSE_ATTEMPT_MISMATCH")
    projection=read("run-attempt.json")
    machine.need(p.same(projection,dict(Case=OPENING.case,DatabaseGuid=ident[0],DeploymentId=ident[1],Epoch=ident[2],
        OuterAttemptSha256=marker,ManifestSha256=manifest,RepoSha=case.repo_sha,
        PreflightSha256=record["preflightResultSha256"],Roles=list(OPENING.roles),RoleTargets=OPENING.targets())),
        "OBSERVED_CLOSE_PROJECTION_MISMATCH")
    state_name=case.run_name+"/state.jsonl"
    events=[json.loads(line,object_pairs_hook=rr.lab._unique_pairs) for line in raw[state_name].splitlines()]
    steps=[("ATTEMPT_CONSUMED",None),("ROLE_START_REQUESTED","a"),("ROLE_STARTED","a"),
        ("ROLE_START_REQUESTED","b"),("ROLE_STARTED","b"),("BOTH_OWNED_WPF_CLIENTS_OBSERVED",None),("HOLD_CONSUMED_NO_RETRY",None)]
    machine.need(len(events)==len(steps) and all(type(e) is dict and set(e)==
        ({"state","utc"} if role is None else {"state","utc","role"}) and
        (e["state"],e.get("role"))==(step,role) for e,(step,role) in zip(events,steps)),
        "OBSERVED_CLOSE_STATE_MISMATCH")
    times=[_reconciliation_utc(e["utc"]) for e in events]
    historical=read(OBSERVED_CLOSE_SNAPSHOT)
    observed_at=_reconciliation_utc(case.snapshot_utc)
    machine.need(_reconciliation_utc(record["consumedAtUtc"])<=times[0] and times==sorted(times) and
                 times[-1]<=observed_at,"OBSERVED_CLOSE_TIMELINE_MISMATCH")
    coordinator=read("coordinator-one-shot.log")
    machine.need(p.same(coordinator,dict(status="HOLD_CONSUMED_UNKNOWN",accepted=False,attemptConsumed=True,
        wpfProcessesStarted=2,executionAllowed=False,synthetic=False,retryAllowed=False,
        attemptConsumedByThisRun=True,simulatedRoleStarts=0,reason="MANAGED_ROLE_EXIT_UNPROVEN",retainEvidence=True)),
        "OBSERVED_CLOSE_COORDINATOR_RESULT_MISMATCH")
    witness={};processes=[];windows_seen=[];nonces=[];roles={};lease=None
    for role in OPENING.roles:
        row=meta["roles"][role];base=row["casePayload"]["basename"]
        owner=read(base)
        machine.need(pin(base)==row["casePayload"]["sha256"] and p.same(owner,rr.owner_payload(meta,role)) and
            row["baseline"]["owner"]["synthetic"] is False,"OBSERVED_CLOSE_OWNER_PAYLOAD_CHANGED")
        phase={key:read(base+"."+key+".json") for key in ("ready","admit","mounted","observe","observed","close")}
        def signal_sha(key):return pin(base+"."+key+".json")
        ready,admit,mounted,observe,observed,close=(phase[k] for k in ("ready","admit","mounted","observe","observed","close"))
        env="schema runId role casePayloadSha256 childPid childStartUtcTicks childNonce"
        schemas={"ready":"status executableSha256 assemblySha256 createdAtUtc deadlineUtc",
                 "admit":"status readySha256 manifestSha256 attemptSha256 gateSha256 gateTokenSha256 hostPid hostStartUtcTicks leaseProofSha256 nativeBeforeSha256 deadlineUtc",
                 "mounted":"status admitSha256 checkpoint runtimeSessionId windowHandle createdAtUtc",
                 "observe":"status mountedSha256 nativeMountedProofSha256 deadlineUtc",
                 "observed":"status observeSha256 reportSha256 criteria createdAtUtc",
                 "close":"status observedSha256 terminalProofSha256 leaseProofSha256 deadlineUtc"}
        w={k:ready[k] for k in env.split() if k!="schema"}
        witness[role]=w
        for key in schemas:
            d=p.fields(phase[key],env+" "+schemas[key],"OBSERVED_CLOSE_SIGNAL_SCHEMA")
            machine.need(d["schema"]==f"gmc-forge.managed-readonly-{key}.v1" and
                all(p.same(d[k],v) for k,v in w.items()),"OBSERVED_CLOSE_SIGNAL_IDENTITY")
        p.number(ready["childPid"],1,"OBSERVED_CLOSE_PID")
        p.number(ready["childStartUtcTicks"],1,"OBSERVED_CLOSE_PID")
        p.number(admit["hostPid"],1,"OBSERVED_CLOSE_PID")
        p.number(admit["hostStartUtcTicks"],1,"OBSERVED_CLOSE_PID")
        p.pin(ready["childNonce"],32,"OBSERVED_CLOSE_NONCE")
        p.pin(admit["leaseProofSha256"],64,"OBSERVED_CLOSE_LEASE")
        p.pin(mounted["runtimeSessionId"],32,"OBSERVED_CLOSE_RUNTIME_SESSION")
        p.number(mounted["windowHandle"],1,"OBSERVED_CLOSE_WINDOW")
        machine.need(0<mounted["windowHandle"]<2**64,"OBSERVED_CLOSE_WINDOW")
        gate_name=f"role-{role}-gate.json";gate=read(gate_name)
        p.fields(gate,"protocol purpose gateToken case role repoSha manifestSha256 attemptSha256","OBSERVED_CLOSE_GATE_SCHEMA")
        p.pin(gate["gateToken"],32,"OBSERVED_CLOSE_GATE_TOKEN")
        checkpoint=dict({k:before[k] for k in ("ctVersion","trackingBegin","journalTableObjectId","complete")},epoch=target["epoch"])
        report=opening_report(raw[case.run_name+f"/role-{role}.log"].decode("utf-8-sig"))
        criteria=p.fields(observed["criteria"],OBSERVED_CLOSE_CRITERIA,"OBSERVED_CLOSE_CRITERIA")
        machine.need(all(v is False for v in criteria.values()),"OBSERVED_CLOSE_TIMING_NOT_WITNESSED")
        machine.need(ready["status"]=="READY_NO_SQL" and ready["runId"]==row["runId"] and ready["role"]==role and
            ready["casePayloadSha256"]==pin(base) and ready["executableSha256"]==meta["executableSha256"] and
            ready["assemblySha256"]==meta["assemblySha256"] and
            admit["status"]=="ADMITTED" and admit["readySha256"]==signal_sha("ready") and
            admit["manifestSha256"]==manifest and admit["attemptSha256"]==marker and
            admit["gateSha256"]==pin(gate_name) and admit["nativeBeforeSha256"]==pin("native-checkpoint.json") and
            admit["gateTokenSha256"]==hashlib.sha256(gate["gateToken"].encode("ascii")).hexdigest() and
            gate["protocol"]==PROTOCOL and gate["purpose"]=="role" and gate["case"]==OPENING.case and
            gate["role"]==role and gate["repoSha"]==case.repo_sha and gate["manifestSha256"]==manifest and gate["attemptSha256"]==marker and
            mounted["status"]=="MOUNTED" and mounted["admitSha256"]==signal_sha("admit") and
            p.same(mounted["checkpoint"],checkpoint) and
            observe["status"]=="OBSERVE" and observe["mountedSha256"]==signal_sha("mounted") and
            observe["nativeMountedProofSha256"]==pin("native-mounted.json") and
            observed["status"]=="NOT_WITNESSED_TIMING" and observed["observeSha256"]==signal_sha("observe") and observed["reportSha256"]==report and
            close["status"]=="TERMINAL_OK" and close["observedSha256"]==signal_sha("observed") and
            close["terminalProofSha256"]==pin("native-observed.json") and close["leaseProofSha256"]==admit["leaseProofSha256"] and
            (lease is None or lease==admit["leaseProofSha256"]) and
            p.same(read(case.run_name+f"/role-{role}-start.json"),dict(role=role,attemptSha256=marker)),
            "OBSERVED_CLOSE_SIGNAL_CHAIN_MISMATCH")
        lease=admit["leaseProofSha256"]
        ready_t,mounted_t,observed_t=(_reconciliation_utc(d["createdAtUtc"]) for d in (ready,mounted,observed))
        machine.need(times[0]<=ready_t<=mounted_t<=observed_t<=times[-2] and
            ready_t<_reconciliation_utc(ready["deadlineUtc"]) and
            mounted_t<_reconciliation_utc(admit["deadlineUtc"]) and
            observed_t<_reconciliation_utc(observe["deadlineUtc"]) and
            times[-2]<_reconciliation_utc(close["deadlineUtc"]),"OBSERVED_CLOSE_SIGNAL_TIMELINE")
        processes.extend([dict(role=role,kind="child",pid=ready["childPid"],startUtcTicks=ready["childStartUtcTicks"],exitedOrReused=True),
                          dict(role=role,kind="host",pid=admit["hostPid"],startUtcTicks=admit["hostStartUtcTicks"],exitedOrReused=True)])
        windows_seen.append((mounted["windowHandle"],mounted["runtimeSessionId"]))
        nonces.append(ready["childNonce"])
        roles[role]=dict(taskId=row["taskId"],claimId=row["runId"],ownerPayloadSha256=pin(base),gateSha256=pin(gate_name),
            signals={key:signal_sha(key) for key in schemas},logSha256=pin(case.run_name+f"/role-{role}.log"),
            reportSha256=report,observedStatus=observed["status"],criteria=criteria,closeStatus=close["status"],
            childPid=ready["childPid"],childStartUtcTicks=ready["childStartUtcTicks"],
            hostPid=admit["hostPid"],hostStartUtcTicks=admit["hostStartUtcTicks"])
    machine.need(len({r["pid"] for r in processes})==4 and all(r["pid"]<2**32 for r in processes) and
        len(set(nonces))==2 and all(len(set(values))==2 for values in zip(*windows_seen)),
        "OBSERVED_CLOSE_DISTINCT_OWNED_IDENTITIES")
    windows={phase:read(name) for phase,name in (("checkpoint","native-checkpoint.json"),
        ("mounted","native-mounted.json"),("observed","native-observed.json"),("closed",OBSERVED_CLOSE_PROOF))}
    _observed_close_native(meta,windows,witness)
    p.fields(historical,"acceptanceVerified attemptSha256 closedSha256 observedUtc processes productSha purpose snapshot status","OBSERVED_CLOSE_SNAPSHOT_SCHEMA")
    snapshot=historical["snapshot"]
    machine.need(historical["acceptanceVerified"] is False and historical["attemptSha256"]==marker and
        historical["closedSha256"]==pin(OBSERVED_CLOSE_PROOF) and historical["observedUtc"]==case.snapshot_utc and
        historical["productSha"]==case.repo_sha and historical["status"]=="NO_WRITE_OBSERVED" and
        historical["purpose"]=="Independent observed-close diagnostic; not runner terminal, reconciliation receipt or task acceptance" and
        p.same(historical["processes"],processes) and
        snapshot["executionAllowed"] is False and snapshot["currentPass"] is False and
        p.same(snapshot["snapshotClaimCount"],2) and verified_pair(meta,snapshot)==case.snapshot_digest and
        case.snapshot_digest!=lease,"OBSERVED_CLOSE_HISTORICAL_REGISTRY_MISMATCH")
    bindings=dict(historicalEvidenceKind=OBSERVED_CLOSE_KIND,attemptSha256=marker,manifestSha256=manifest,
        productSha=case.repo_sha,toolingSha=case.repo_sha,identityGuidDeploymentEpoch=ident,claims=claims,
        historicalRoleExitVerified=False,nativeNoWrite=True,ownerBaselineSha256=machine.canonical_digest(before),
        stateSha256=pin(state_name),coordinatorLogSha256=pin("coordinator-one-shot.log"),
        projectionSha256=pin("run-attempt.json"),nativeCheckpointSha256=pin("native-checkpoint.json"),
        nativeMountedSha256=pin("native-mounted.json"),nativeObservedSha256=pin("native-observed.json"),
        independentNativeProofSha256=pin(OBSERVED_CLOSE_PROOF),historicalRegistryArtifactSha256=pin(OBSERVED_CLOSE_SNAPSHOT),
        historicalRegistrySnapshotSha256=case.snapshot_digest,historicalRegistryObservedUtc=case.snapshot_utc,
        historicalRegistryObservationPhase="after_hold_before_release",historicalLeaseScopeSha256=lease,
        historicalArtifactsSha256=case.inventory_sha,processes=processes,roles=roles)
    return case.fixture/case.run_name,meta,bindings,[(r["pid"],r["startUtcTicks"]) for r in processes],observed_at


def _observed_close_history(case,private,legacy):
    run,meta,bindings,processes,observed_at=_observed_close_evidence(case,private,legacy)
    approval,approval_sha,approved=_observed_close_approval(case,private,bindings,observed_at)
    bindings.update(approvalSha256=approval_sha,reviewId=approval["reviewId"],userApprovalUtc=approval["userApprovalUtc"])
    return run,meta,bindings,processes,approved


def _validate_observed_close_ledger_receipt(case,runs,private,legacy):
    machine.need(not runs.intersection(case.claims),"CLAIM_ALREADY_CONSUMED")
    receipt=case.fixture/case.run_name/RECONCILIATION_NAME
    machine.need(receipt.is_file() and not receipt.is_symlink(),"PREVIOUS_ATTEMPT_UNRESOLVED")
    return _read_reconciliation_receipt(case.fixture,private,legacy)


def _reconciliation_history(fixture,private,legacy=None):
    """Recheck immutable historical evidence; never infer missing facts or run SQL."""
    exact=_pre_admit_path(fixture)
    if exact is not None:return _pre_admit_history(exact,private,legacy)
    observed=_observed_close_path(fixture)
    if observed is not None:return _observed_close_history(observed,private,legacy)
    p=rr.managed
    marker=fixture/rr.ATTEMPT_NAME
    record,attempt_sha=_reconciliation_json(marker,private)
    machine.need(attempt_sha!=PRE_ADMIT_CASE.pin(rr.ATTEMPT_NAME),"PRE_ADMIT_EXACT_FIXTURE_REQUIRED")
    machine.need(attempt_sha!=OBSERVED_CLOSE_CASE.pin(rr.ATTEMPT_NAME),"OBSERVED_CLOSE_EXACT_FIXTURE_REQUIRED")
    meta,manifest_sha=_reconciliation_json(fixture/rr.lab.MANIFEST,private)
    meta=rr.managed_pair(meta)
    claims=[meta["roles"][role]["runId"] for role in OPENING.roles]
    target=meta["target"]
    ident=[target[k] for k in ("databaseGuid","deployment","epoch")]
    machine.need(record["case"]==OPENING.case and record["once"] is True and record["synthetic"] is False
        and record["roles"]==list(OPENING.roles) and record["roleTargets"]==OPENING.targets()
        and record["repoSha"]==meta["productSha"] and record["manifestSha256"]==manifest_sha
        and record["identityGuidDeploymentEpoch"]==ident and record["claims"]==claims
        and record["approvedTargetSha256"]==target["approvedTargetSha256"]
        and p.same(meta["roles"]["a"]["baseline"],meta["roles"]["b"]["baseline"]),
        "RECONCILIATION_ATTEMPT_MISMATCH")
    _,approved_sha=_reconciliation_file(fixture/"approved-target.json",private)
    machine.need(approved_sha==record["approvedTargetSha256"],"RECONCILIATION_TARGET_CHANGED")
    name=record["runDirectoryName"]
    machine.need(isinstance(name,str) and rr.lab.RUN_NAME.fullmatch(name),"RECONCILIATION_RUN_PATH")
    run=rr.lab._no_reparse(fixture/name)
    private(run,directory=True)
    machine.need(not (run/"terminal-evidence-summary.json").exists() and
                 not (run/"terminal-evidence-summary.json").is_symlink(),"RECONCILIATION_TERMINAL_ALREADY_EXISTS")
    approval,approval_sha=_reconciliation_json(fixture/RECONCILIATION_APPROVAL,private)
    common="schemaVersion authorizationKind reviewId attemptSha256 manifestSha256 closedProofFile closedProofSha256 historicalLeaseScopeSha256 productSha toolingSha claims"
    retained=p.same(approval.get("schemaVersion"),2)
    mounted_case=p.same(approval.get("schemaVersion"),3)
    if mounted_case:
        p.fields(approval,common+" historicalEvidenceKind historicalRegistrySnapshotSha256 historicalRegistryObservedUtc retainedAdmitSha256 retainedMountedSha256","RECONCILIATION_APPROVAL_SCHEMA")
        machine.need(approval["historicalEvidenceKind"]==RECONCILIATION_MOUNTED_KIND and
            all(p.same(approval[k],v) for k,v in RECONCILIATION_MOUNTED_EXACT.items()),
            "RECONCILIATION_UNREVIEWED_MOUNTED_CASE")
        historical={k:approval[k] for k in ("historicalEvidenceKind","historicalRegistrySnapshotSha256",
                                            "retainedAdmitSha256","retainedMountedSha256")}
        p.pin(approval["historicalRegistrySnapshotSha256"],64,"RECONCILIATION_APPROVAL_HASH")
        observed_at=_reconciliation_utc(approval["historicalRegistryObservedUtc"])
    elif retained:
        p.fields(approval,common+" historicalEvidenceKind retainedAdmitSha256 reviewedUtc","RECONCILIATION_APPROVAL_SCHEMA")
        machine.need(approval["historicalEvidenceKind"]==RECONCILIATION_RETAINED_KIND and
            all(p.same(approval[k],v) for k,v in RECONCILIATION_RETAINED_CAST.items() if k!="roleLogSha256"),
            "RECONCILIATION_UNREVIEWED_RETAINED_PAIR")
        historical=dict(historicalEvidenceKind=RECONCILIATION_RETAINED_KIND,
                        retainedAdmitSha256=approval["retainedAdmitSha256"],reviewedUtc=approval["reviewedUtc"])
        observed_at=_reconciliation_utc(approval["reviewedUtc"])
    else:
        p.fields(approval,common+" historicalRegistrySnapshotSha256 historicalRegistryObservedUtc","RECONCILIATION_APPROVAL_SCHEMA")
        p.pin(approval["historicalRegistrySnapshotSha256"],64,"RECONCILIATION_APPROVAL_HASH")
        historical=dict(historicalRegistrySnapshotSha256=approval["historicalRegistrySnapshotSha256"])
        observed_at=_reconciliation_utc(approval["historicalRegistryObservedUtc"])
    machine.need((mounted_case or retained or p.same(approval["schemaVersion"],1)) and approval["authorizationKind"]==RECONCILIATION_KIND
        and isinstance(approval["reviewId"],str) and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.:-]{1,120}",approval["reviewId"])
        and approval["attemptSha256"]==attempt_sha and approval["manifestSha256"]==manifest_sha
        and approval["productSha"]==meta["productSha"] and approval["toolingSha"]==meta["toolingSha"]
        and approval["claims"]==claims,"RECONCILIATION_APPROVAL_MISMATCH")
    for key in ("closedProofSha256","historicalLeaseScopeSha256"):
        p.pin(approval[key],64,"RECONCILIATION_APPROVAL_HASH")
    match=RECONCILIATION_PROOF.fullmatch(approval["closedProofFile"])
    machine.need(match,"RECONCILIATION_CLOSED_PROOF_PATH")
    stamp=datetime.strptime(match.group(1),"%Y%m%d-%H%M%S%f").replace(tzinfo=timezone.utc)
    before,before_sha=_reconciliation_json(fixture/"native-checkpoint.json",private)
    machine.need(before_sha==record["liveCheckpointSha256"],"RECONCILIATION_BEFORE_CHANGED")
    _closed_window(meta,before,"checkpoint")
    closed,closed_sha=_reconciliation_json(fixture/approval["closedProofFile"],private)
    closed_fields="schema purpose attemptSha256 fixtureManifestSha256 claims oldOwningProcessesExited writes exactClosed nativeWindow"
    # The exact third independent closed proof carries its real capture time.
    # Legacy v1/v2 proofs keep their original, strictly smaller schema.
    p.fields(closed,closed_fields+(" observedAtUtc" if mounted_case else ""),"RECONCILIATION_CLOSED_SCHEMA")
    if mounted_case:
        machine.need(closed["observedAtUtc"]==RECONCILIATION_MOUNTED_CLOSED_OBSERVED,
                     "RECONCILIATION_MOUNTED_CLOSED_OBSERVED_MISMATCH")
        native_observed=_reconciliation_utc(closed["observedAtUtc"])
    machine.need(closed_sha==approval["closedProofSha256"] and
        closed["schema"]=="gmc-forge.managed-readonly-reconciliation.v1" and
        closed["purpose"]=="independent closed after consumed unknown; not runner terminal or acceptance" and
        closed["attemptSha256"]==attempt_sha and closed["fixtureManifestSha256"]==manifest_sha
        and closed["claims"]==claims and closed["oldOwningProcessesExited"] is True
        and p.same(closed["writes"],0) and closed["exactClosed"] is True,"RECONCILIATION_CLOSED_PROOF_MISMATCH")
    _closed_window(meta,closed["nativeWindow"],"closed")
    state_raw,state_sha=_reconciliation_file(run/"state.jsonl",private,rr.lab.MAX_METADATA)
    events=[json.loads(line,object_pairs_hook=rr.lab._unique_pairs) for line in state_raw.splitlines()]
    expected=[("ATTEMPT_CONSUMED",None),("ROLE_START_REQUESTED","a"),("ROLE_STARTED","a"),
        ("ROLE_START_REQUESTED","b"),("ROLE_STARTED","b"),("HOLD_CONSUMED_NO_RETRY",None)]
    machine.need(len(events)==len(expected) and all(type(e) is dict and set(e)==
        ({"state","utc"} if role is None else {"state","utc","role"}) and
        (e["state"],e.get("role"))==(step,role) for e,(step,role) in zip(events,expected)),
        "RECONCILIATION_NOT_EARLY_CONSUMED_HOLD")
    times=[_reconciliation_utc(e["utc"]) for e in events]
    machine.need(_reconciliation_utc(record["consumedAtUtc"])<=times[0] and times==sorted(times)
        and times[-1]<=stamp<=observed_at,"RECONCILIATION_CLOSED_TIME_MISMATCH")
    if mounted_case:
        machine.need(times[-1]<=native_observed<=observed_at and abs(stamp-native_observed)<timedelta(seconds=1),
                     "RECONCILIATION_MOUNTED_CLOSED_TIME_MISMATCH")
    projection,projection_sha=_reconciliation_json(fixture/"run-attempt.json",private)
    machine.need(projection["OuterAttemptSha256"]==attempt_sha and projection["ManifestSha256"]==manifest_sha
        and projection["RepoSha"]==meta["toolingSha"] and projection["Roles"]==list(OPENING.roles)
        and projection["Case"]==OPENING.case and projection["RoleTargets"]==OPENING.targets(),
        "RECONCILIATION_PROJECTION_MISMATCH")
    roles={}
    processes=[]
    mounted_windows=[]
    for role in OPENING.roles:
        row=meta["roles"][role]
        owner,owner_sha=_reconciliation_json(fixture/row["casePayload"]["basename"],private)
        machine.need(owner_sha==row["casePayload"]["sha256"] and p.same(owner,rr.owner_payload(meta,role)),
                     "RECONCILIATION_OWNER_PAYLOAD_CHANGED")
        base=fixture/row["casePayload"]["basename"]
        for phase in (("observe","observed","close") if mounted_case else ("mounted","observe","observed","close")):
            absent=base.with_name(base.name+"."+phase+".json")
            machine.need(not absent.exists() and not absent.is_symlink(),"RECONCILIATION_LATE_ROLE_SIGNAL")
        profile=fixture/f"profile-{role}"
        if mounted_case:
            machine.need(rr.lab._no_reparse(profile).is_dir(),"RECONCILIATION_MOUNTED_PROFILE_MISSING")
        else:
            machine.need(not profile.exists() and not profile.is_symlink(),"RECONCILIATION_LATE_ROLE_EVIDENCE")
        for absent in (fixture/"native-mounted.json",fixture/"native-observed.json",fixture/"native-closed.json"):
            machine.need(not absent.exists() and not absent.is_symlink(),"RECONCILIATION_LATE_ROLE_EVIDENCE")
        ready,ready_sha=_reconciliation_json(base.with_name(base.name+".ready.json"),private)
        admit,admit_sha=_reconciliation_json(base.with_name(base.name+".admit.json"),private)
        gate,gate_sha=_reconciliation_json(fixture/f"role-{role}-gate.json",private)
        env_keys="schema runId role casePayloadSha256 childPid childStartUtcTicks childNonce"
        p.fields(ready,env_keys+" status executableSha256 assemblySha256 createdAtUtc deadlineUtc","RECONCILIATION_READY_SCHEMA")
        p.fields(admit,env_keys+" status readySha256 manifestSha256 attemptSha256 gateSha256 gateTokenSha256 "
            "hostPid hostStartUtcTicks leaseProofSha256 nativeBeforeSha256 deadlineUtc","RECONCILIATION_ADMIT_SCHEMA")
        p.fields(gate,"protocol purpose gateToken case role repoSha manifestSha256 attemptSha256","RECONCILIATION_GATE_SCHEMA")
        witness={k:ready[k] for k in env_keys.split() if k!="schema"}
        for k in ("childPid","childStartUtcTicks"): p.number(ready[k],1,"RECONCILIATION_PID")
        for k in ("hostPid","hostStartUtcTicks"): p.number(admit[k],1,"RECONCILIATION_PID")
        p.pin(ready["childNonce"],32,"RECONCILIATION_NONCE");p.pin(gate["gateToken"],32,"RECONCILIATION_GATE")
        machine.need(ready["schema"]=="gmc-forge.managed-readonly-ready.v1" and ready["status"]=="READY_NO_SQL"
            and ready["runId"]==row["runId"] and ready["role"]==role and ready["casePayloadSha256"]==owner_sha
            and ready["executableSha256"]==meta["executableSha256"] and ready["assemblySha256"]==meta["assemblySha256"]
            and times[0]<=_reconciliation_utc(ready["createdAtUtc"])<=times[-1]
            and _reconciliation_utc(ready["createdAtUtc"])<_reconciliation_utc(ready["deadlineUtc"])
            and admit["schema"]=="gmc-forge.managed-readonly-admit.v1" and admit["status"]=="ADMITTED"
            and all(p.same(admit[k],v) for k,v in witness.items()) and admit["readySha256"]==ready_sha
            and admit["manifestSha256"]==manifest_sha and admit["attemptSha256"]==attempt_sha
            and admit["nativeBeforeSha256"]==before_sha and admit["gateSha256"]==gate_sha
            and admit["leaseProofSha256"]==approval["historicalLeaseScopeSha256"]
            and gate["protocol"]==PROTOCOL and gate["purpose"]=="role" and gate["case"]==OPENING.case
            and gate["role"]==role and gate["repoSha"]==meta["toolingSha"]
            and gate["manifestSha256"]==manifest_sha and gate["attemptSha256"]==attempt_sha
            and admit["gateTokenSha256"]==hashlib.sha256(gate["gateToken"].encode("ascii")).hexdigest(),
            "RECONCILIATION_ROLE_BINDING_MISMATCH")
        log_path=run/f"role-{role}.log"
        if mounted_case:
            # The exact third run's owned logs are present but zero bytes. The
            # generic metadata reader intentionally refuses empty artifacts.
            rr.lab._no_reparse(log_path);private(log_path)
            with log_path.open("rb") as handle:log=handle.read(1)
            machine.need(log_path.is_file() and log_path.stat().st_size==0 and not log,
                         "RECONCILIATION_MOUNTED_LOG_NOT_EMPTY")
            log_sha=hashlib.sha256(log).hexdigest()
        else:log,log_sha=_reconciliation_file(log_path,private,1024)
        if mounted_case:
            mounted,mounted_sha=_reconciliation_json(base.with_name(base.name+".mounted.json"),private)
            p.fields(mounted,env_keys+" status admitSha256 checkpoint runtimeSessionId windowHandle createdAtUtc",
                     "RECONCILIATION_MOUNTED_SCHEMA")
            p.pin(mounted["runtimeSessionId"],32,"RECONCILIATION_MOUNTED_SESSION")
            p.number(mounted["windowHandle"],1,"RECONCILIATION_MOUNTED_WINDOW")
            checkpoint={k:row["baseline"][k] for k in ("ctVersion","trackingBegin","journalTableObjectId","complete")}
            machine.need(admit_sha==approval["retainedAdmitSha256"][role] and
                mounted_sha==approval["retainedMountedSha256"][role] and not log and
                mounted["schema"]=="gmc-forge.managed-readonly-mounted.v1" and mounted["status"]=="MOUNTED" and
                all(p.same(mounted[k],v) for k,v in witness.items()) and mounted["admitSha256"]==admit_sha and
                p.same(mounted["checkpoint"],dict(checkpoint,epoch=target["epoch"])) and
                0<mounted["windowHandle"]<2**64 and
                _reconciliation_utc(ready["createdAtUtc"])<=_reconciliation_utc(mounted["createdAtUtc"])<=times[-1],
                "RECONCILIATION_MOUNTED_WITNESS_MISMATCH")
            mounted_windows.append((mounted["windowHandle"],mounted["runtimeSessionId"]))
        # Do not generalize InvalidCastException to any other attempt, later
        # phase, or altered role log. v1 retains its original literal rule.
        elif retained:
            machine.need(admit_sha==approval["retainedAdmitSha256"][role] and
                log_sha==RECONCILIATION_RETAINED_CAST["roleLogSha256"] and
                log.decode("utf-8-sig").strip()=="MANAGED_READONLY_HOLD InvalidCastException",
                "RECONCILIATION_UNREVIEWED_ROLE_REFUSAL")
        else:
            machine.need(log.decode("utf-8-sig").strip()==RECONCILIATION_LOG,"RECONCILIATION_UNREVIEWED_ROLE_REFUSAL")
        processes.extend([(ready["childPid"],ready["childStartUtcTicks"]),(admit["hostPid"],admit["hostStartUtcTicks"])])
        roles[role]=dict(taskId=row["taskId"],claimId=row["runId"],ownerPayloadSha256=owner_sha,
            readySha256=ready_sha,admitSha256=admit_sha,gateSha256=gate_sha,roleLogSha256=log_sha,
            childPid=ready["childPid"],childStartUtcTicks=ready["childStartUtcTicks"],
            hostPid=admit["hostPid"],hostStartUtcTicks=admit["hostStartUtcTicks"])
    if mounted_case:
        machine.need(len(mounted_windows)==2 and all(len(set(values))==2 for values in zip(*mounted_windows)),
                     "RECONCILIATION_MOUNTED_DISTINCT_WINDOWS")
    machine.need(len({pid for pid,_ in processes})==4 and all(pid<2**32 for pid,_ in processes),
                 "RECONCILIATION_DISTINCT_OWNED_PROCESSES")
    bindings=dict(attemptSha256=attempt_sha,manifestSha256=manifest_sha,productSha=meta["productSha"],
        toolingSha=meta["toolingSha"],identityGuidDeploymentEpoch=ident,claims=claims,
        ownerBaselineSha256=machine.canonical_digest(meta["roles"]["a"]["baseline"]),stateSha256=state_sha,
        projectionSha256=projection_sha,nativeCheckpointSha256=before_sha,closedProofFile=approval["closedProofFile"],
        independentNativeProofSha256=closed_sha,approvalSha256=approval_sha,reviewId=approval["reviewId"],
        historicalLeaseScopeSha256=approval["historicalLeaseScopeSha256"],roles=roles,**historical)
    return run,meta,bindings,processes,observed_at


def _process_exited_or_reused(pid,start):
    """No termination, exact PID+creation time under a single Windows handle."""
    machine.need(os.name=="nt","WINDOWS_RECONCILIATION_REQUIRED")
    k=ctypes.WinDLL("kernel32",use_last_error=True)
    k.OpenProcess.argtypes=[wintypes.DWORD,wintypes.BOOL,wintypes.DWORD];k.OpenProcess.restype=wintypes.HANDLE
    k.GetProcessTimes.argtypes=[wintypes.HANDLE]+[ctypes.POINTER(wintypes.FILETIME)]*4
    k.WaitForSingleObject.argtypes=[wintypes.HANDLE,wintypes.DWORD];k.WaitForSingleObject.restype=wintypes.DWORD
    k.CloseHandle.argtypes=[wintypes.HANDLE]
    proc=k.OpenProcess(0x101000,False,pid)
    if not proc:
        # INVALID_PARAMETER means absent, access denied is NOT absence.
        return ctypes.get_last_error()==87
    try:
        times=[wintypes.FILETIME() for _ in range(4)]
        machine.need(k.GetProcessTimes(proc,*(ctypes.byref(t) for t in times)),"RECONCILIATION_PROCESS_UNVERIFIED")
        ticks=(times[0].dwHighDateTime<<32)+times[0].dwLowDateTime+504911232000000000
        return ticks!=start or k.WaitForSingleObject(proc,0)==0
    finally:
        k.CloseHandle(proc)


def _reconciliation_snapshot(meta,snapshot,current_sha):
    owner=_target_owner(meta)
    rows=snapshot.get("claims")
    machine.need(snapshot.get("status")=="VERIFIED_INTERNAL_SNAPSHOT" and snapshot.get("claimsComplete") is True
        and snapshot.get("snapshotVerified") is True and snapshot.get("configuredOwner")==owner
        and snapshot.get("repoSha")==current_sha and type(rows) is list
        and rr.managed.same(snapshot.get("snapshotClaimCount"),len(rows))
        and machine.sha(snapshot.get("snapshotDigest")),"RECONCILIATION_SNAPSHOT_REQUIRED")
    old={r["runId"] for r in meta["roles"].values()}
    relevant=[r for r in rows if r["claimId"] in old or any(k==rr.managed.MECHANISM or
        k.startswith("qa-testhome-193-") for k in r["readMechanisms"]+r["writeMechanisms"])]
    if relevant:
        # May reconcile while the original exact pair is still held; after its
        # release no new/foreign target owner is permitted in this operation.
        verified_pair(meta,snapshot)
    return snapshot["snapshotDigest"]


def _read_reconciliation_receipt(fixture,private,legacy=None):
    run,meta,bindings,_,observed_at=_reconciliation_history(fixture,private,legacy)
    receipt,_=_reconciliation_json(run/RECONCILIATION_NAME,private)
    p=rr.managed
    p.fields(receipt,"schema status case accepted taskAcceptanceVerified synthetic retryAllowed bindings "
        "reviewRegistryRepoSha reviewRegistrySnapshotSha256 recordedUtc","RECONCILIATION_RECEIPT_SCHEMA")
    machine.need(receipt["schema"]=="gmc-forge.managed-readonly-reconciliation-receipt.v1" and
        receipt["status"]=="RECONCILED_NO_WRITE" and receipt["case"]==OPENING.case and
        all(receipt[k] is False for k in ("accepted","taskAcceptanceVerified","synthetic","retryAllowed"))
        and p.same(receipt["bindings"],bindings) and _reconciliation_utc(receipt["recordedUtc"])>=observed_at,
        "RECONCILIATION_RECEIPT_MISMATCH")
    p.pin(receipt["reviewRegistryRepoSha"],40,"RECONCILIATION_REGISTRY_PIN")
    p.pin(receipt["reviewRegistrySnapshotSha256"],64,"RECONCILIATION_REGISTRY_DIGEST")
    return receipt


def _validate_pre_admit_ledger_receipt(case,runs,private,legacy):
    machine.need(not runs.intersection(case.claims),"CLAIM_ALREADY_CONSUMED")
    machine.need((case.fixture/case.run_name/RECONCILIATION_NAME).is_file(),
                 "PREVIOUS_ATTEMPT_UNRESOLVED")
    return _read_reconciliation_receipt(case.fixture,private,legacy)


def reconcile_consumed_readonly(fixture,store,current_sha):
    """Explicit local review only. No child launch, claim mutation or retry.

    The host coordinator places a protected exact approval beside the original
    consumed marker and independently observed closed proof; this function
    revalidates the historical evidence and actual complete authenticated
    snapshot. It writes one exclusive receipt, not a successful runner report.
    """
    client=forge_client()
    _,pairing=client.installed()
    from index_store import IndexStore
    machine.need(os.name=="nt" and isinstance(store,IndexStore),"RECONCILIATION_HOST_ONLY")
    fixture=rr.lab._no_reparse(Path(fixture))
    exact=_pre_admit_path(fixture)
    observed=_observed_close_path(fixture)
    machine.need((exact is not None or observed is not None or re.fullmatch(r"fixture-[a-f0-9]{32}",fixture.name)) and not fixture.is_relative_to(Path(store.repo)),
                 "RECONCILIATION_PRIVATE_FIXTURE")
    private=_reconciliation_private(fixture,Path(store.repo),client,pairing)
    legacy=(_pre_admit_legacy_reader(exact,private,client,pairing) if exact else
            _observed_close_legacy_reader(observed,private,client,pairing) if observed else None)
    run,meta,bindings,processes,observed_at=_reconciliation_history(fixture,private,legacy)
    # Historical PID evidence is meaningful only on the owning client host.
    _local_target_owner(meta)
    receipt_path=run/RECONCILIATION_NAME
    machine.need(not receipt_path.exists() and not receipt_path.is_symlink(),"RECONCILIATION_ALREADY_RECORDED")
    machine.need(observed_at<=machine.time_utc(),"RECONCILIATION_TIME")
    snapshot=client.read_verified_snapshot(store,current_sha)
    snapshot_check=_pre_admit_current_snapshot if exact or observed else _reconciliation_snapshot
    digest=snapshot_check(meta,snapshot,current_sha)
    machine.need(all(_process_exited_or_reused(pid,start) for pid,start in processes) and
                 (exact is None or _pre_admit_current_processes(exact)),
                 "RECONCILIATION_OWNED_PROCESS_STILL_ACTIVE")
    # Recheck the exact historical artifacts and complete scope immediately before
    # recording the receipt; no process is ever killed and no claim is released.
    machine.need(_reconciliation_history(fixture,private,legacy)[2]==bindings and
        snapshot_check(meta,client.read_verified_snapshot(store,current_sha),current_sha)==digest and
        (not (exact or observed) or (all(_process_exited_or_reused(pid,start) for pid,start in processes) and
                                    (exact is None or _pre_admit_current_processes(exact)))),
        "RECONCILIATION_EVIDENCE_OR_SCOPE_CHANGED")
    receipt=dict(schema="gmc-forge.managed-readonly-reconciliation-receipt.v1",status="RECONCILED_NO_WRITE",
        case=OPENING.case,accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
        bindings=bindings,reviewRegistryRepoSha=current_sha,reviewRegistrySnapshotSha256=digest,
        recordedUtc=machine.time_utc().isoformat())
    receipt_private=_pre_admit_receipt_private(exact,receipt_path,private,legacy) if exact else private
    _write_private_record(receipt_path,receipt,pairing,receipt_private)
    machine.need(_read_reconciliation_receipt(fixture,private,legacy)==receipt,"RECONCILIATION_RECEIPT_UNVERIFIED")
    return {"status":receipt["status"],"accepted":False,"retryAllowed":False,"executionAllowed":False,
            "attemptSha256":bindings["attemptSha256"],"receiptSha256":rr.digest(receipt_path,rr.lab.MAX_METADATA)}


def opening_report(text):
    lines=text.replace("\r\n","\n").replace("\r","\n").split("\n")
    begin,end="MANAGED_READONLY_REPORT_BEGIN","MANAGED_READONLY_REPORT_END"
    machine.need(lines.count(begin)==lines.count(end)==1,"EXACT_REPORT_BLOCK_REQUIRED")
    body=lines[lines.index(begin)+1:lines.index(end)]
    for prefix in ("MATERIALS_CASCADE_WITNESS ","COST_OPENING_READONLY mode=materials "):
        matches=[line for line in body if line.startswith(prefix)]
        machine.need(len(matches)==1,"EXACT_MATERIALS_OBSERVER_REQUIRED")
    machine.need(all(token in matches[0].split() for token in ("same_packet=True","provider_failed=0",
        "provider_unfinished=0","provider_complete=True","exact_tiles=True","clean=True")),"UNCLEAN_MATERIALS_OBSERVER")
    return hashlib.sha256(("\n".join(body)+"\n").encode()).hexdigest()


PRIVATE_DESKTOP_NAME=re.compile(r"GmcIsolatedQa_[0-9a-f]{32}\Z")


def _unique_private_window(names,probe):
    machine.need(0<len(names)<=16 and len(set(names))==len(names) and
                 all(PRIVATE_DESKTOP_NAME.fullmatch(name) for name in names),"PRIVATE_DESKTOP_ENUM_BOUND")
    matches=[name for name in names if probe(name)]
    machine.need(len(matches)==1,"FOREIGN_WINDOW_HANDLE")
    return matches[0]


def _private_window_worker(hwnd,expected_pid):
    # HWND lookup is desktop-relative. Attach only this newly created, windowless
    # worker to each bounded private desktop; never switch the input desktop or
    # accept the child's HWND without independent native membership and PID proof.
    user=ctypes.WinDLL("user32",use_last_error=True)
    kernel=ctypes.WinDLL("kernel32",use_last_error=True)
    desktop_cb=ctypes.WINFUNCTYPE(wintypes.BOOL,wintypes.LPWSTR,wintypes.LPARAM)
    window_cb=ctypes.WINFUNCTYPE(wintypes.BOOL,wintypes.HWND,wintypes.LPARAM)
    signatures={"GetProcessWindowStation":([],wintypes.HANDLE),
        "EnumDesktopsW":([wintypes.HANDLE,desktop_cb,wintypes.LPARAM],wintypes.BOOL),
        "OpenDesktopW":([wintypes.LPCWSTR,wintypes.DWORD,wintypes.BOOL,wintypes.DWORD],wintypes.HANDLE),
        "OpenInputDesktop":([wintypes.DWORD,wintypes.BOOL,wintypes.DWORD],wintypes.HANDLE),
        "CloseDesktop":([wintypes.HANDLE],wintypes.BOOL),
        "SetThreadDesktop":([wintypes.HANDLE],wintypes.BOOL),
        "EnumDesktopWindows":([wintypes.HANDLE,window_cb,wintypes.LPARAM],wintypes.BOOL),
        "GetWindowThreadProcessId":([wintypes.HWND,ctypes.POINTER(wintypes.DWORD)],wintypes.DWORD),
        "GetThreadDesktop":([wintypes.DWORD],wintypes.HANDLE),
        "GetUserObjectInformationW":([wintypes.HANDLE,ctypes.c_int,ctypes.c_void_p,wintypes.DWORD,
                                       ctypes.POINTER(wintypes.DWORD)],wintypes.BOOL),
        "GetClassNameW":([wintypes.HWND,wintypes.LPWSTR,ctypes.c_int],ctypes.c_int),
        "IsWindowVisible":([wintypes.HWND],wintypes.BOOL)}
    for name,(args,result) in signatures.items():
        method=getattr(user,name);method.argtypes=args;method.restype=result
    kernel.GetCurrentThreadId.argtypes=[];kernel.GetCurrentThreadId.restype=wintypes.DWORD
    tid=kernel.GetCurrentThreadId();original=user.GetThreadDesktop(tid)
    def desktop_name(handle):
        size=wintypes.DWORD();name=ctypes.create_unicode_buffer(256)
        machine.need(handle and user.GetUserObjectInformationW(handle,2,name,ctypes.sizeof(name),ctypes.byref(size))
                     and name.value,"PRIVATE_DESKTOP_NAME_UNAVAILABLE")
        return name.value
    original_name=desktop_name(original)
    input_desk=user.OpenInputDesktop(0,False,1)  # DESKTOP_READOBJECTS only.
    machine.need(input_desk,"INPUT_DESKTOP_NAME_UNAVAILABLE")
    try:input_name=desktop_name(input_desk)
    finally:machine.need(user.CloseDesktop(input_desk),"INPUT_DESKTOP_HANDLE_CLOSE_FAILED")
    names=[];total=0
    @desktop_cb
    def list_desktop(name,_):
        nonlocal total
        total+=1
        if PRIVATE_DESKTOP_NAME.fullmatch(name or ""):names.append(name)
        return total<=128 and len(names)<=16
    station=user.GetProcessWindowStation()
    machine.need(station and user.EnumDesktopsW(station,list_desktop,0),"PRIVATE_DESKTOP_ENUM_FAILED")
    def probe(name):
        # Read/enum only, no input, message, window creation, or switch rights.
        desk=user.OpenDesktopW(name,0,False,0x41)
        machine.need(desk,"PRIVATE_DESKTOP_OPEN_FAILED")
        attached=False
        try:
            machine.need(desktop_name(desk)==name,"PRIVATE_DESKTOP_HANDLE_NAME_MISMATCH")
            machine.need(user.SetThreadDesktop(desk),"PRIVATE_DESKTOP_ATTACH_FAILED");attached=True
            machine.need(desktop_name(user.GetThreadDesktop(tid))==name,"PRIVATE_DESKTOP_ATTACH_MISMATCH")
            found=0;count=0
            @window_cb
            def list_window(value,_):
                nonlocal found,count
                count+=1
                if value==hwnd:found+=1
                return count<=4096
            machine.need(user.EnumDesktopWindows(desk,list_window,0),"PRIVATE_DESKTOP_WINDOW_ENUM_FAILED")
            if not found:return False
            machine.need(found==1 and name!=input_name,"ISOLATED_WPF_DESKTOP_REQUIRED")
            pid=wintypes.DWORD();thread=user.GetWindowThreadProcessId(hwnd,ctypes.byref(pid))
            if not thread or pid.value!=expected_pid:return False
            cls=ctypes.create_unicode_buffer(512)
            # Actual DB-free private WPF pair: foreign GetThreadDesktop(TID)
            # returns ERROR_ACCESS_DENIED even with exact verified membership.
            # EnumDesktopWindows(desk) already proves this top-level HWND belongs
            # to the independently named/attached non-input desktop; preserve
            # exact PID/TID, visible WPF class, repeat ownership and unique match.
            machine.need(user.IsWindowVisible(hwnd) and user.GetClassNameW(hwnd,cls,len(cls)) and
                         cls.value.startswith("HwndWrapper["),"ISOLATED_WPF_DESKTOP_REQUIRED")
            final_pid=wintypes.DWORD()
            machine.need(user.GetWindowThreadProcessId(hwnd,ctypes.byref(final_pid))==thread and
                         final_pid.value==expected_pid,"WINDOW_OWNER_CHANGED")
            return True
        finally:
            if attached:
                # Never close a desktop handle while the worker is assigned to it.
                machine.need(user.SetThreadDesktop(original) and desktop_name(user.GetThreadDesktop(tid))==original_name,
                             "PRIVATE_DESKTOP_RESTORE_FAILED")
            machine.need(user.CloseDesktop(desk),"PRIVATE_DESKTOP_HANDLE_CLOSE_FAILED")
    return _unique_private_window(names,probe)


def isolated_window(hwnd,expected_pid):
    machine.need(type(hwnd) is int and 0<hwnd<2**64 and type(expected_pid) is int and
                 0<expected_pid<2**32,"FOREIGN_WINDOW_HANDLE")
    result=[]
    def work():
        try:result.append((True,_private_window_worker(hwnd,expected_pid)))
        except Exception as exc:result.append((False,exc))
    worker=threading.Thread(target=work,daemon=True,name="forge-private-window-check")
    worker.start();worker.join(10)
    machine.need(not worker.is_alive() and len(result)==1,"PRIVATE_DESKTOP_WITNESS_TIMEOUT")
    ok,value=result[0]
    if not ok:raise value
    return value


def host_start_ticks(process):
    k=ctypes.WinDLL("kernel32",use_last_error=True)
    machine.need(process.poll() is None,"ROLE_HOST_EXITED")
    k.GetProcessTimes.argtypes=[wintypes.HANDLE]+[ctypes.POINTER(wintypes.FILETIME)]*4
    times=[wintypes.FILETIME() for _ in range(4)]
    machine.need(k.GetProcessTimes(int(process._handle),*(ctypes.byref(t) for t in times)),"HOST_PID_UNAVAILABLE")
    return (times[0].dwHighDateTime<<32)+times[0].dwLowDateTime+504911232000000000


def verify_job_process(job,row,exe):
    """Keep one OS process handle across membership, image and creation-time checks."""
    k=job.k
    k.IsProcessInJob.argtypes=[wintypes.HANDLE,wintypes.HANDLE,ctypes.POINTER(wintypes.BOOL)]
    k.QueryFullProcessImageNameW.argtypes=[wintypes.HANDLE,wintypes.DWORD,wintypes.LPWSTR,ctypes.POINTER(wintypes.DWORD)]
    k.GetProcessTimes.argtypes=[wintypes.HANDLE]+[ctypes.POINTER(wintypes.FILETIME)]*4
    k.WaitForSingleObject.argtypes=[wintypes.HANDLE,wintypes.DWORD]
    pid=row["processId"]
    machine.need(type(pid) is int and 0<pid<2**32,"INVALID_WPF_PID")
    proc=k.OpenProcess(0x101000,False,pid) # SYNCHRONIZE | QUERY_LIMITED_INFORMATION
    machine.need(proc,"WPF_PROCESS_NOT_AVAILABLE")
    try:
        member=wintypes.BOOL()
        path=ctypes.create_unicode_buffer(32768)
        size=wintypes.DWORD(len(path))
        times=[wintypes.FILETIME() for _ in range(4)]
        machine.need(job.handle and k.IsProcessInJob(proc,job.handle,ctypes.byref(member)) and member.value and
            k.QueryFullProcessImageNameW(proc,0,path,ctypes.byref(size)) and Path(path.value)==exe and
            k.GetProcessTimes(proc,*(ctypes.byref(t) for t in times)) and
            ((times[0].dwHighDateTime<<32)+times[0].dwLowDateTime+504911232000000000)==row["processStartUtcTicks"] and
            rr.digest(exe)==row["executableSha256"] and k.WaitForSingleObject(proc,0)==258,
            "WPF_PID_START_IMAGE_OR_JOB_MISMATCH")
    finally:
        k.CloseHandle(proc)


class ReviewedBackend:
    """Installed factory only. Synthetic child injection restricted to temp fixtures."""
    def __init__(self,pins,*,child_factory=None,claims_store=None):
        self.claims_store=claims_store
        self.pins=pins
        self.a=pins.admission
        self.policy=case_policy(self.a.case)
        self.simulated=self.a.simulated
        if self.policy==OPENING:
            machine.need(isinstance(pins,ManagedPins) and self.a.exact_wrapper_sha==script_hash(ROLE_PS)
                and self.a.native_oracle_sha==self.a.terminal_oracle_sha==script_hash(NATIVE_PS)
                and pins.pwsh.name.lower()=="pwsh.exe" and pins.pwsh.is_absolute(),"MANAGED_DRIVER_PINS_REQUIRED")
        else:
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
        self.gate_hashes={}
        self.role_results={}
        self.marker_sha=None
        if self.policy==OPENING and not self.simulated:
            client=forge_client()
            _,self._private_pairing=client.installed()
            self.private=client.private_verifier(self.fixture,self.a.repo,self._private_pairing)
            self.private(self.fixture,directory=True)
            for name in (rr.lab.MANIFEST,"owner-a.json","owner-b.json","managed-runtime.json"):
                self.private(self.fixture/name)

    def _same(self,a):
        machine.need(a==self.a,"BACKEND_ADMISSION_MISMATCH")

    def _managed_private_output(self):
        return self.policy==OPENING and not self.simulated

    def _require_managed_private_output(self,path):
        # Installed live admission only; no user-selected artifact roots or
        # synthetic adapter's authority to create private evidence elsewhere.
        machine.need(self._managed_private_output() and os.name=="nt" and
            self.a in machine.LIVE_ADMISSIONS and self.a.approval_sha in machine.LIVE_ADAPTER_FACTORIES and
            self.a.run_dir.parent==self.fixture and path.parent in (self.fixture,self.a.run_dir),
            "MANAGED_PRIVATE_OUTPUT_PATH_REFUSED")

    def write_private_record(self,path,value):
        # The state machine may write exactly these immutable record paths.
        self._require_managed_private_output(path)
        machine.need(path in {self.fixture/rr.ATTEMPT_NAME,
            self.a.run_dir/"terminal-evidence-summary.json",
            *(self.a.run_dir/f"role-{role}-start.json" for role in OPENING.roles)},
            "MANAGED_PRIVATE_RECORD_PATH_REFUSED")
        return _write_private_record(path,value,self._private_pairing,self.private)

    def create_private_run_directory(self,path):
        self._require_managed_private_output(path)
        machine.need(path in {self.a.run_dir,*(self.a.run_dir/f"trace-{role}" for role in OPENING.roles)},
                     "MANAGED_PRIVATE_DIRECTORY_PATH_REFUSED")
        _require_new_private_path(path,self.private)
        _create_private_directory(path,self._private_pairing)
        self.private(path,directory=True)

    def open_private_state(self,path):
        self._require_managed_private_output(path)
        machine.need(path==self.a.run_dir/"state.jsonl","MANAGED_PRIVATE_STATE_PATH_REFUSED")
        return _new_private_stream(path,self._private_pairing,self.private)

    def _write_backend_record(self,path,value):
        if not self._managed_private_output():
            return machine.write_new(path,value)
        self._require_managed_private_output(path)
        return _write_private_record(path,value,self._private_pairing,self.private)

    def _publish_private_record(self,path,value):
        # Publish no partially written gate/signal: the private bytes and ACL
        # are verified before atomic no-replace Windows rename.
        self._require_managed_private_output(path)
        _require_new_private_path(path,self.private)
        temp=path.with_suffix(".tmp")
        digest=self._write_backend_record(temp,value)
        os.rename(temp,path)
        self.private(path)
        machine.need(rr.digest(path,65536)==digest,"PRIVATE_PUBLISHED_RECORD_CHANGED")
        return digest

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
        if purpose in ("checkpoint","armed","mounted","observed","closed"):
            return self.fixture/f"forge-{purpose}-gate-{suffix}.json"
        if purpose=="native-j0":
            return self.fixture/f"forge-native-j0-gate-{suffix}.json"
        if purpose=="role":
            root=self.fixture if self.policy==OPENING else self.a.run_dir
            return root/f"role-{role}-gate.json"
        if purpose=="native-terminal":
            return self.a.run_dir/"native-terminal-gate.json"
        raise machine.Refused("UNKNOWN_REVIEWED_PURPOSE")

    def _harmless_probe(self,role):
        machine.need(role in OPENING.roles,"INVALID_ROLE_PHASE")
        return self._gate_path("harmless",role).with_suffix(".owner-proof")

    def _verify_harmless_owner_probe(self,role):
        probe=self._harmless_probe(role)
        self.private(self._gate_path("harmless",role))
        self.private(probe)
        raw=rr.lab._read_metadata(probe,64,"HARMLESS_OWNER_PROOF_MISSING")
        machine.need(raw==rr.digest(self._gate_path("harmless",role),65536).encode("ascii"),
                     "HARMLESS_OWNER_PROOF_GATE_MISMATCH")
        return hashlib.sha256(raw).hexdigest()

    def _managed_argv(self,script,gate,record):
        a=self.a
        meta=machine.managed_metadata(a)
        profile=_managed_profile_path(meta) if self.simulated else _verify_profile_pin(meta)
        phase,role=record["purpose"],record["role"]
        exe=a.repo/rr.lab.EXECUTABLE
        params=dict(gate=str(gate),gateHash=hashlib.sha256(machine.record_bytes(record)).hexdigest(),
                    manifest=str(a.manifest),manifestHash=a.manifest_sha,marker=str(self.fixture/rr.ATTEMPT_NAME),
                    attemptHash=record["attemptSha256"],exe=str(exe),exeHash=meta["executableSha256"])
        params.update(profile=str(profile),profileHash=meta["target"]["profileSha256"],
                      clientMachine=meta["target"]["clientMachine"])
        if script==ROLE_PS:
            machine.need(phase in ("harmless","role") and role in OPENING.roles,"INVALID_ROLE_PHASE")
            spec=machine.role_specs(a)[OPENING.roles.index(role)]
            recipe=rr.managed_recipe(a.repo,a.manifest,a.preflight_dir,role)
            machine.need(machine.recipe_pin(recipe)==a.recipe_pin_sha,"MANAGED_ARTIFACT_DRIFT")
            bound=recipe["preflightBoundHashes"]
            extra=recipe["additionalObservedHashes"]
            log=os.path.relpath(spec.log_file,a.repo/"outputs")
            machine.need(not re.search(r'[%"!&|<>^]',str(exe)+log),"UNSAFE_MANAGED_LOG_ROUTE")
            params.update(portable=str(spec.portable_digest),portableHash=extra["portableDigestHelper"],
                dll=str(exe.with_suffix(".dll")),dllHash=meta["assemblySha256"],
                core=str(exe.parent/"GmcSmeta.Core.dll"),coreHash=extra["coreAssembly"],
                launcher=str(spec.launcher),launcherHash=bound["launcherSha256"],
                clear=str(spec.clear_environment),clearHash=bound["clearEnvironmentSha256"],
                owner=str(self.fixture/meta["roles"][role]["casePayload"]["basename"]),ownerHash=bound[role],
                cmd=str(self.cmd),log=str(spec.log_file),relative=log,preflight=phase=="harmless",
                harmless=HARMLESS_MARKER.format(role=role))
            if phase=="harmless":
                params["privateProbe"]=str(self._harmless_probe(role))
            return managed_command(self.shell,script,params)
        machine.need(script==NATIVE_PS and phase in ("checkpoint","armed","mounted","observed","closed")
            and rr.digest(self.pins.pwsh)==self.pins.pwsh_sha,"NATIVE_DRIVER_PIN_MISMATCH")
        target=meta["target"]
        b=meta["roles"]["a"]["baseline"]
        params.update(phase=phase,repo=str(a.repo),warm=str(rr.LAB.parents[1]/"runtime-setup/Launch-S01ManagedWarm.ps1"),
            warmHash=self.pins.warm_sha,observer=str(rr.LAB/"managed_native_observation.ps1"),
            observerHash=self.pins.observer_sha,runtime=str(self.fixture/"managed-runtime.json"),
            runtimeHash=self.pins.runtime_sha,deployment=target["deployment"],epoch=target["epoch"],
            endpoint=target["endpoint"],
            journal=b["journalCount"],ct=b["ctVersion"],prefix=b["priorJournalPrefixSha256"],
            output=str(self.fixture/f"native-{phase}.json"))
        if phase in ("armed","mounted","observed"):
            params.update(first=self.witness["a"],second=self.witness["b"])
        return managed_command(self.pins.pwsh,script,params)

    def _start(self,script,args,purpose,role=None,attempt_sha=None):
        # Only private fixed methods below call this with reviewed paths/flags.
        self._system()
        gate=self._gate_path(purpose,role)
        rr.lab._no_reparse(gate,missing_leaf=True)
        machine.need(not gate.exists() and not gate.is_symlink(),"REVIEWED_GATE_ALREADY_EXISTS")
        token=uuid.uuid4().hex
        record={"protocol":PROTOCOL,"purpose":purpose,"gateToken":token,"case":self.a.case,
                "role":role,"repoSha":self.a.repo_sha,"manifestSha256":self.a.manifest_sha,
                "attemptSha256":attempt_sha}
        if self.policy==OPENING:
            record["repoSha"]=machine.managed_metadata(self.a)["toolingSha"]
            if self._managed_private_output():
                self._require_managed_private_output(gate)
                _require_new_private_path(gate,self.private)
                _require_new_private_path(gate.with_suffix(".tmp"),self.private)
                if purpose=="harmless":
                    probe=self._harmless_probe(role)
                    self._require_managed_private_output(probe)
                    _require_new_private_path(probe,self.private)
            argv=self._managed_argv(script,gate,record)
        else:
            argv=[str(self.shell),"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass",
                  "-File",str(script),*args,"-ForgeGate",str(gate),"-GateToken",token]
        child=self.factory(argv)
        # No gate until the process belongs to the existing kill-on-close Job.
        try:
            gate_sha=(self._publish_private_record(gate,record) if self._managed_private_output()
                      else machine.write_new(gate,record))
            if purpose=="role":
                self.gate_hashes[role]=gate_sha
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
        if self.policy!=OPENING:
            self._refuse_fixed_h_child_reason(script,rc,stdout)
        machine.need(type(rc) is int and rc==0 and isinstance(stdout,str) and len(stdout.encode("utf-8"))<=65536,
                     "REVIEWED_CHILD_EXIT_OR_OUTPUT_REFUSED")
        return stdout

    def harmless_role_preflight(self,a,spec):
        self._same(a)
        machine.need(spec.role in self.policy.roles and spec==machine.role_specs(a)[self.policy.roles.index(spec.role)],"UNSUPPORTED_FIXED_ROLE")
        script=ROLE_PS if self.policy==OPENING else self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
        output=self._run_fixed(script,["-Role",spec.role,"-Preflight"],"harmless",spec.role,timeout=30)
        if self.policy!=OPENING:
            self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
        marker=HARMLESS_MARKER.format(role=spec.role)
        machine.need(output.splitlines()==[marker],"REVIEWED_HARMLESS_ROLE_MARKER_MISMATCH")
        binding={"marker":marker,"wrapper":a.exact_wrapper_sha}
        if self._managed_private_output():
            binding["ownerProbeSha256"]=self._verify_harmless_owner_probe(spec.role)
        return {"role":spec.role,"wrapperSha256":a.exact_wrapper_sha,"repoSha":a.repo_sha,
                "manifestSha256":a.manifest_sha,"preflightSha256":a.preflight_sha,
                "portableSha":True,"noApp":True,"noSql":True,
                "proofSha256":machine.canonical_digest(binding)}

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
        if self._managed_private_output():
            self.private(marker)
        machine.need(machine.sha(marker_sha) and rr.digest(marker,65536)==marker_sha,"ATTEMPT_SHA_CHANGED")
        if self.policy!=OPENING:
            self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
            self._checked_file(self.pins.native_j0.driver,self.pins.native_j0.driver_sha)
            self._checked_file(self.pins.native_terminal.driver,self.pins.native_terminal.driver_sha)
        self._system()
        rr.lab._repo_pin(a.repo,a.repo_sha)
        meta=rr.lab._json_evidence(a.manifest)
        if self.policy==OPENING:
            rebuilt=rr.managed_recipe(a.repo,a.manifest,a.preflight_dir,"a")
            self._snapshot()
        else:
            rebuilt=self._legacy_recipe(a,meta)
        pin=machine.recipe_pin(rebuilt)
        machine.need(pin==a.recipe_pin_sha,"POST_CONSUME_RECIPE_PIN_CHANGED")
        projection={"OuterAttemptSha256":marker_sha,"ManifestSha256":a.manifest_sha,"RepoSha":a.repo_sha,
                    "DatabaseGuid":a.identity[0],"DeploymentId":a.identity[1],"Epoch":a.identity[2],
                    "PreflightSha256":a.preflight_sha,"Roles":list(self.policy.roles),"Case":a.case,
                    "RoleTargets":self.policy.targets()}
        if self.policy==OPENING:
            projection["RepoSha"]=meta["toolingSha"]
        self._write_backend_record(self._projection(),projection)
        self.marker_sha=marker_sha
        return {"recipePinSha256":pin,"wrapperSha256":a.exact_wrapper_sha,"attemptSha256":marker_sha}

    def _projection(self):
        root=self.fixture if self.policy==OPENING else self.a.run_dir
        return root/"run-attempt.json"

    def _snapshot(self):
        machine.need(self.claims_store is not None,"VERIFIED_FORGE_STORE_REQUIRED")
        if not self.simulated:
            _verify_profile_pin(self.meta)
        snapshot=forge_client().read_verified_snapshot(self.claims_store,self.meta["toolingSha"])
        digest=verified_pair(self.meta,snapshot)
        # Re-acquisition always creates a new UUID. Both original claim IDs
        # must still appear in every authenticated, complete registry read.
        ids={r["runId"] for r in self.meta["roles"].values()}
        pair=sorted((r for r in snapshot["claims"] if r["claimId"] in ids),key=lambda r:r["claimId"])
        pin=machine.canonical_digest(pair)
        if hasattr(self,"lease_pin"):
            machine.need(self.lease_pin==pin,"LEASE_SCOPE_CHANGED")
        self.lease_pin=pin
        return digest

    def _claims_unchanged(self):
        pin=self.lease_pin
        self._snapshot()
        return pin==self.lease_pin

    def _observe_native(self,phase):
        # A reviewed driver invokes Read-ManagedJournalWindow plus the pinned
        # owner oracle. Never interpret a child report as native evidence.
        digest=self._snapshot()
        path=self.fixture/f"native-{phase}.json"
        rr.lab._no_reparse(path,missing_leaf=True)
        machine.need(not path.exists() and not path.is_symlink(),"NATIVE_PROOF_ARTIFACT_ALREADY_EXISTS")
        if self._managed_private_output():
            self._require_managed_private_output(path)
            _require_new_private_path(path,self.private)
        output=self._run_fixed(NATIVE_PS,[],phase,attempt_sha=self.marker_sha,timeout=80)
        if self._managed_private_output():
            self.private(path)
        raw=rr.lab._read_metadata(path,rr.lab.MAX_EVIDENCE,"NATIVE_PROOF_MISSING")
        proof_sha=hashlib.sha256(raw).hexdigest()
        machine.need(output.splitlines()==[proof_sha],"NATIVE_ARTIFACT_CHANGED")
        window=json.loads(raw.decode("utf8"),object_pairs_hook=rr.lab._unique_pairs)
        check_window(self.meta,window)
        check_owner(self.meta,window,phase)
        machine.need(self._snapshot()==digest,"REGISTRY_CHANGED_DURING_OBSERVATION")
        if phase in ("checkpoint","closed"):
            machine.need(window["ReadOnlyRoster"]["Participants"]==[],"STAND_NOT_FREE")
            return window,proof_sha
        return self._pair_proof(window,phase,digest,proof_sha),proof_sha

    def _pair_proof(self,window,phase,digest,proof_sha):
        # The pinned native guard has already enforced TLS, identity, zero
        # missing permissions and no sessions outside these two PIDs.
        meta=self.meta
        p=rr.managed
        owner=_target_owner(meta)
        roster=window["ReadOnlyRoster"]["Participants"]
        machine.need(len(roster)==2,"ROSTER_PAIR_REQUIRED")
        participants=[]
        for role,row in meta["roles"].items():
            pid=self.witness[role]["childPid"]
            native=next((v for v in roster if v["processId"]==pid),None)
            machine.need(native is not None and
                p.same(native["processStartUtcTicks"],self.witness[role]["childStartUtcTicks"]) and
                native["principalSha256"]==meta["target"]["principalSha256"],"CHILD_MISSING_FROM_ROSTER")
            docs=row["baseline"]["owner"]["documentIds"]
            participants.append(dict(claimId=row["runId"],taskId=row["taskId"],owner=owner,
                executableSha256=meta["executableSha256"],profileSha256=meta["target"]["profileSha256"],
                documentIds=docs,readMechanisms=sorted([p.MECHANISM,f"qa-testhome-193-doc{docs[0]}"]),
                writeMechanisms=[],**native))
        cohort=dict(snapshotDigest=digest,registryProofSha256=digest,complete=True,authenticatedOwner=owner,
            exactRepoPin=meta["toolingSha"],noTargetWriter=True,participants=sorted(participants,key=lambda r:r["claimId"]))
        # ARMED is a separate startup-native proof, not a mounted WPF
        # qualification. Do not invent a session/build qualification or a
        # terminal report before the actual target selection.
        if phase=="armed":
            check_window(meta,window,participants)
            check_owner(meta,window,phase)
            return dict(window=window,snapshotDigest=digest,armedCohort=cohort)
        machine.need(phase in ("mounted","observed"),"INVALID_NATIVE_PAIR_PHASE")
        proof=dict(window=window,snapshotDigest=digest,observed={},terminal={})
        for role,row in meta["roles"].items():
            run=row["runId"]
            if phase=="mounted":
                peer="b" if role=="a" else "a"
                build={k:meta[k] for k in ("productSha","toolingSha","assemblySha256","executableSha256")}
                build.update(warmRuntime=True,qualifiedProcessId=self.witness[role]["childPid"],
                             peerQualifiedProcessId=self.witness[peer]["childPid"])
                lease=dict(forgeClaimId=run,standLeaseId=run,runId=run,mechanism=p.MECHANISM,owner=owner,
                           repoSha=meta["toolingSha"],targetGuid=p.DB_GUID,exclusive=False,scopeConfirmed=True)
                evidence=dict(approvedTargetSha256=self.a.approved_target_sha,nativeBeforeSha256=self.native_hashes["checkpoint"],
                              buildReviewSha256=self.a.recipe_pin_sha,leaseProofSha256=digest,registryProofSha256=digest)
                runtime=dict(identityGuidIndependentlyVerified=True,verifiedTls=True,missingPermissionCount=0,
                    principalSha256=meta["target"]["principalSha256"],guardReady=True,actualWpfQualified=True,
                    peerWpfQualified=True,unmanagedSessionCount=0)
                proof["observed"][role]=dict(target=meta["target"],build=build,lease=lease,baseline=row["baseline"],
                    casePayload=row["casePayload"],runtime=runtime,registry=self.registry_before,
                    sharedCohort=cohort,evidence=evidence)
            else:
                machine.need(rr.digest(self.fixture/rr.ATTEMPT_NAME,65536)==self.marker_sha,"MARKER_CHANGED")
                owner=window["OwnerObservation"]
                proof["terminal"][role]=dict(target=meta["target"],runId=run,journalCount=window["Journal"],
                    ctVersion=window["CT"],trackingBegin=window["TrackingBegin"],journalTableObjectId=window["JournalObject"],
                    priorJournalPrefixSha256=window["PriorJournalPrefixSha256"],ownerFingerprintSha256=owner["OwnerFingerprintSha256"],
                    targetRowsSha256=owner["TargetRowsSha256"],collateralSha256=owner["CollateralSha256"],
                    complete=owner["Complete"],uncertain=False,unknownAckRecoveryObserved=False,
                    unknownAckRecoveryProofSha256=None,unmanagedSessionCount=0,markerConsumed=True,
                    markerSha256=self.marker_sha,standLeaseId=run,leaseExclusiveHeld=False,
                    terminalProofSha256=proof_sha,receipts=window["Operations"],sharedCohort=cohort,
                    leaseContinuousHeld=self._claims_unchanged())
        return proof

    def managed_checkpoint(self,a):
        self._same(a)
        self.meta=machine.managed_metadata(a)
        owner=_target_owner(self.meta)
        machine.need(rr.managed.same(self.meta["roles"]["a"]["baseline"],self.meta["roles"]["b"]["baseline"]),
                     "SHARED_EXACT_KP_BASELINE_REQUIRED")
        machine.need(machine.canonical_digest({r:v["baseline"] for r,v in self.meta["roles"].items()})
                     ==a.original_native_sha,"UNREVIEWED_BASELINE")
        for r in OPENING.roles:
            for phase in ("ready","admit","armed","observe-start","mounted","observe","observed","close"):
                path=self._signal(r,phase)
                machine.need(not path.exists() and not path.is_symlink(),"STALE_ROLE_SIGNAL")
        for path in (self._projection(),*(self._gate_path("role",r) for r in OPENING.roles),
                *(self.fixture/f"native-{phase}.json" for phase in ("checkpoint","armed","mounted","observed","closed"))):
            machine.need(not path.exists() and not path.is_symlink(),"STALE_MANAGED_ATTEMPT")
        # Reviewed fixtures are the existing one-shot ledger. A prior
        # unknown attempt on this target blocks even a different run ID.
        runs={v["runId"] for v in self.meta["roles"].values()}
        if owner=="pc2" and not self.simulated:
            machine.need(self.fixture.parent==PRE_ADMIT_CASE.fixture.parent,"PRE_ADMIT_ESTABLISHED_PC2_LEDGER_REQUIRED")
        if self.fixture.parent==PRE_ADMIT_CASE.fixture.parent:
            # Missing/renamed exact historical case cannot become an empty ledger.
            machine.need(PRE_ADMIT_CASE.fixture.is_dir(),"PRE_ADMIT_EXACT_FIXTURE_REQUIRED")
        if self.fixture.parent==OBSERVED_CLOSE_CASE.fixture.parent:
            machine.need(OBSERVED_CLOSE_CASE.fixture.is_dir(),"OBSERVED_CLOSE_EXACT_FIXTURE_REQUIRED")
        for entry in self.fixture.parent.iterdir():
            if not entry.is_dir():
                continue
            rr.lab._no_reparse(entry)
            marker=entry/rr.ATTEMPT_NAME
            exact=_pre_admit_path(entry)
            if exact:
                client=forge_client();_,pairing=client.installed()
                private=_reconciliation_private(entry,self.a.repo,client,pairing)
                legacy=_pre_admit_legacy_reader(exact,private,client,pairing)
                _validate_pre_admit_ledger_receipt(exact,runs,private,legacy)
                continue
            observed=_observed_close_path(entry)
            if observed:
                client=forge_client();_,pairing=client.installed()
                private=_reconciliation_private(entry,self.a.repo,client,pairing)
                legacy=_observed_close_legacy_reader(observed,private,client,pairing)
                _validate_observed_close_ledger_receipt(observed,runs,private,legacy)
                continue
            if marker.exists() or marker.is_symlink():
                record=rr.lab._json_evidence(marker)
                machine.need(rr.digest(marker,65536)!=PRE_ADMIT_CASE.pin(rr.ATTEMPT_NAME),
                             "PRE_ADMIT_EXACT_FIXTURE_REQUIRED")
                machine.need(rr.digest(marker,65536)!=OBSERVED_CLOSE_CASE.pin(rr.ATTEMPT_NAME),
                             "OBSERVED_CLOSE_EXACT_FIXTURE_REQUIRED")
                machine.need(not runs.intersection(record.get("claims",[])),"CLAIM_ALREADY_CONSUMED")
                if record["identityGuidDeploymentEpoch"][0]==rr.managed.DB_GUID:
                    name=record["runDirectoryName"]
                    machine.need(rr.lab.RUN_NAME.fullmatch(name),"UNKNOWN_PREVIOUS_ATTEMPT")
                    terminal=entry/name/"terminal-evidence-summary.json"
                    reconciliation=entry/name/RECONCILIATION_NAME
                    if terminal.exists() or terminal.is_symlink():
                        machine.need(not reconciliation.exists() and not reconciliation.is_symlink(),
                                     "AMBIGUOUS_PREVIOUS_TERMINAL")
                        result=rr.lab._json_evidence(terminal)
                        machine.need(result["attemptSha256"]==rr.digest(marker,65536) and result["synthetic"] is False
                            and machine.sha(result["independentNativeProofSha256"]),"PREVIOUS_ATTEMPT_UNRESOLVED")
                    else:
                        machine.need(reconciliation.exists() and not reconciliation.is_symlink(),"PREVIOUS_ATTEMPT_UNRESOLVED")
                        if self.simulated:
                            private=lambda *_args,**_kw:None
                        else:
                            client=forge_client();_,pairing=client.installed()
                            private=_reconciliation_private(entry,self.a.repo,client,pairing)
                        _read_reconciliation_receipt(entry,private)
        _,digest=self._observe_native("checkpoint")
        machine.need(not (self.fixture/rr.ATTEMPT_NAME).exists(),"MARKER_ALREADY_EXISTS")
        self.registry_before=dict(complete=True,markerAbsent=True,thisRunRecorded=False,unresolvedOnTarget=False,
            authenticatedOwner=owner,exactRepoPin=self.meta["toolingSha"])
        self.native_hashes={"checkpoint":digest}
        self.started=machine.time_utc()
        return digest

    def _signal(self,role,phase):
        file=self.meta["roles"][role]["casePayload"]["basename"]
        return self.fixture/f"{file}.{phase}.json"

    def _receive(self,handle,phase,deadline):
        spec,child=self._owned(handle)
        role=spec.role
        path=self._signal(role,phase)
        until=min(deadline,time.monotonic()+(300 if phase=="observed" else 90))
        while not path.exists():
            machine.need(time.monotonic()<until and child.process.poll() is None,"MANAGED_BARRIER_LOST")
            time.sleep(.05)
        if not self.simulated:
            self.private(path)
        raw=rr.lab._read_metadata(path,65536,"MANAGED_SIGNAL_MISSING")
        machine.need(raw.endswith(b"\n") and b"\r" not in raw,"SIGNAL_ENCODING")
        value=json.loads(raw.decode("utf8"),object_pairs_hook=rr.lab._unique_pairs)
        self.hashes[role,phase]=hashlib.sha256(raw).hexdigest()
        row=self.meta["roles"][role]
        p=rr.managed
        now=machine.time_utc()
        created=datetime.fromisoformat(value["createdAtUtc"].replace("Z","+00:00"))
        machine.need(created.utcoffset()==timedelta() and self.started<=created<=now and
                     (now-created).total_seconds()<90,"STALE_ROLE_SIGNAL")
        machine.need(phase in ("ready","armed","mounted","observed"),"INVALID_ROLE_SIGNAL_PHASE")
        if phase!="ready":
            previous={"armed":"admit","mounted":"observe-start","observed":"observe"}[phase]
            machine.need(self.grant_issued[role,previous]<=created<self.grant_deadlines[role,previous] and
                         now<self.grant_deadlines[role,previous],"ROLE_GRANT_EXPIRED_OR_PREMATURE")
        if phase=="ready":
            p.pin(value["childNonce"],32,"ROLE_NONCE")
            p.number(value["childPid"],1,"PROCESS_PID")
            p.number(value["childStartUtcTicks"],1,"PROCESS_START")
            self.witness[role]=dict(runId=row["runId"],role=role,casePayloadSha256=row["casePayload"]["sha256"],
                childPid=value["childPid"],childStartUtcTicks=value["childStartUtcTicks"],childNonce=value["childNonce"])
            expiry=datetime.fromisoformat(value["deadlineUtc"].replace("Z","+00:00"))
            machine.need(expiry.utcoffset()==timedelta() and now<expiry<=created+timedelta(seconds=91),"READY_EXPIRED")
            self.expires[role]=expiry
            fields=dict(status="READY_NO_SQL",deadlineUtc=value["deadlineUtc"],
                        executableSha256=self.meta["executableSha256"],assemblySha256=self.meta["assemblySha256"])
        elif phase in ("armed","mounted"):
            p.number(value["windowHandle"],1,"WINDOW_HANDLE")
            checkpoint={k:row["baseline"][k] for k in ("ctVersion","trackingBegin","journalTableObjectId","complete")}
            fields=dict(admitSha256=self.hashes[role,"admit"],
                        checkpoint=dict(checkpoint,epoch=self.meta["target"]["epoch"]),
                        windowHandle=value["windowHandle"])
            if phase=="armed":
                owner=row["baseline"]["owner"]
                fields.update(status="ARMED",documentId=owner["documentIds"][0],objectId=owner["objectId"])
                self.armed_windows[role]=value["windowHandle"]
            else:
                p.pin(value["runtimeSessionId"],32,"RUNTIME_SESSION")
                machine.need(self.armed_windows.get(role)==value["windowHandle"],"ARMED_WINDOW_CHANGED")
                self.windows[role]=(value["windowHandle"],value["runtimeSessionId"])
                fields.update(status="MOUNTED",observeStartSha256=self.hashes[role,"observe-start"],
                              runtimeSessionId=value["runtimeSessionId"])
        else:
            status=value["status"]
            machine.need(status in ("WITNESSED","NOT_WITNESSED_TIMING"),"MANAGED_OBSERVER_REFUSED")
            criteria=p.fields(value["criteria"],"viewportPlus4 portionsLe64 sameCollection exactHeaderSums "
                "selectionRetained focusRetained scrollRetained earlyEditFenceWitnessed hiddenPrewarmWitnessed "
                "staleFailedOwnerWitnessed","INVALID_CRITERIA")
            machine.need(all(type(v) is bool for v in criteria.values()),"INVALID_CRITERIA_VALUE")
            self.timing[role]=status
            self.criteria[role]=criteria
            self.reports[role]=p.pin(value["reportSha256"],64,"OBSERVER_REPORT_REQUIRED")
            fields=dict(status=status,criteria=criteria,observeSha256=self.hashes[role,"observe"],
                        observeStartSha256=self.hashes[role,"observe-start"],reportSha256=self.reports[role])
        expected=dict(self.witness[role],schema=f"gmc-forge.managed-readonly-{phase}.v2",
                      createdAtUtc=value["createdAtUtc"],**fields)
        machine.need(p.same(value,expected),"MANAGED_ROLE_WITNESS_MISMATCH")
        self._verify_process(handle)

    def _verify_process(self,handle):
        spec,child=self._owned(handle)
        w=self.witness[spec.role]
        machine.need(child.process.poll() is None and rr.digest(spec.executable.with_suffix(".dll"))==self.meta["assemblySha256"],
                     "ROLE_EXITED_OR_ASSEMBLY_CHANGED")
        verify_job_process(child.job,dict(processId=w["childPid"],processStartUtcTicks=w["childStartUtcTicks"],
                           executableSha256=self.meta["executableSha256"]),spec.executable)
        if spec.role in self.armed_windows:
            hwnd=self.armed_windows[spec.role]
            machine.need(spec.role not in self.windows or self.windows[spec.role][0]==hwnd,"ARMED_WINDOW_CHANGED")
            name=isolated_window(hwnd,w["childPid"])
            machine.need(name==self.desktops.setdefault(spec.role,name),"WPF_DESKTOP_CHANGED")

    def _bound_file(self,path,expected,limit=65536):
        rr.lab._no_reparse(path)
        if self._managed_private_output():
            self.private(path)
        machine.need(machine.sha(expected) and rr.digest(path,limit)==expected,"MANAGED_PROOF_CHAIN_CHANGED")

    def _publish(self,handles,phase):
        machine.need(phase in ("admit","observe-start","observe","close"),"INVALID_ROLE_GRANT_PHASE")
        machine.need(tuple(h.role for h in handles)==OPENING.roles,"PAIR_REQUIRED")
        snapshot=self._snapshot()
        lease=self.lease_pin
        self._bound_file(self.fixture/rr.ATTEMPT_NAME,self.marker_sha)
        if phase=="observe-start":
            machine.need(snapshot==self.armed_snapshot,"REGISTRY_CHANGED_AFTER_ARMED_OBSERVATION")
            machine.need(set(self.armed_windows)==set(self.desktops)==set(OPENING.roles) and
                         len(set(self.armed_windows.values()))==len(set(self.desktops.values()))==2,
                         "DUPLICATE_ARMED_WINDOW_OR_DESKTOP")
        prior={"admit":("ready",),"observe-start":("ready","admit","armed"),
               "observe":("ready","admit","armed","observe-start","mounted"),
               "close":("ready","admit","armed","observe-start","mounted","observe","observed")}[phase]
        native={"admit":("checkpoint",),"observe-start":("checkpoint","armed"),
                "observe":("checkpoint","armed","mounted"),"close":("checkpoint","armed","mounted","observed")}[phase]
        for name in native:
            self._bound_file(self.fixture/f"native-{name}.json",self.native_hashes[name],rr.lab.MAX_EVIDENCE)
        # Revalidate both entire input chains before either child can proceed.
        for h in handles:
            role=h.role
            self._verify_process(h)
            for name in prior:
                self._bound_file(self._signal(role,name),self.hashes[role,name])
            self._bound_file(self._gate_path("role",role),self.gate_hashes[role])
            if phase!="admit":
                host=self._owned(h)[1].process
                machine.need((host.pid,host_start_ticks(host))==self.admit_hosts[role],"HOST_PROCESS_CHANGED")
        if phase=="observe-start":
            machine.need(self._snapshot()==snapshot,"REGISTRY_CHANGED_AFTER_ARMED_OBSERVATION")
        for h in handles:
            role=h.role
            previous={"observe-start":"admit","observe":"observe-start","close":"observe"}.get(phase)
            expiry=self.expires[role] if previous is None else self.grant_deadlines[role,previous]
            machine.need(machine.time_utc()<expiry,"ROLE_GRANT_EXPIRED")
        for h in handles:
            role=h.role
            path=self._signal(role,phase)
            temp=path.with_suffix(".tmp")
            gate=self._gate_path("role",role)
            if self._managed_private_output():
                self.private(gate)
            machine.need(rr.digest(gate)==self.gate_hashes[role],"ROLE_GATE_CHANGED")
            now=machine.time_utc()
            previous={"observe-start":"admit","observe":"observe-start","close":"observe"}.get(phase)
            machine.need(now<(self.expires[role] if previous is None else self.grant_deadlines[role,previous]),
                         "ROLE_GRANT_EXPIRED")
            if phase=="admit":
                machine.need(now<self.expires[role],"READY_EXPIRED")
                token=rr.lab._json_evidence(gate)["gateToken"]
                host=self._owned(h)[1].process
                self.admit_hosts[role]=(host.pid,host_start_ticks(host))
                fields=dict(status="ADMITTED",readySha256=self.hashes[role,"ready"],manifestSha256=self.a.manifest_sha,
                    attemptSha256=self.marker_sha,gateSha256=self.gate_hashes[role],
                    gateTokenSha256=hashlib.sha256(token.encode("ascii")).hexdigest(),
                    hostPid=host.pid,hostStartUtcTicks=self.admit_hosts[role][1],leaseProofSha256=lease,
                    nativeBeforeSha256=self.native_hashes["checkpoint"])
            elif phase=="observe-start":
                fields=dict(status="OBSERVE_START",armedSha256=self.hashes[role,"armed"],
                            nativeArmedProofSha256=self.native_hashes["armed"],
                            leaseProofSha256=lease,registrySnapshotSha256=snapshot)
            elif phase=="observe":
                fields=dict(status="OBSERVE",mountedSha256=self.hashes[role,"mounted"],
                            observeStartSha256=self.hashes[role,"observe-start"],leaseProofSha256=lease,
                            nativeMountedProofSha256=self.native_hashes["mounted"])
            else:
                fields=dict(status="TERMINAL_OK",observedSha256=self.hashes[role,"observed"],
                            terminalProofSha256=self.native_hashes["observed"],leaseProofSha256=lease)
            expiry=now+timedelta(seconds={"admit":180,"observe-start":300,"observe":300,"close":90}[phase])
            self.grant_issued[role,phase],self.grant_deadlines[role,phase]=now,expiry
            message=dict(self.witness[role],schema=f"gmc-forge.managed-readonly-{phase}.v2",
                         deadlineUtc=expiry.isoformat().replace("+00:00","Z"),**fields)
            if self._managed_private_output():
                self.hashes[role,phase]=self._publish_private_record(path,message)
            else:
                self.hashes[role,phase]=machine.write_new(temp,message)
                # Retain the original synthetic path.
                os.rename(temp,path)

    def _match_armed_pair(self,proof):
        # Distinct metadata: no synthetic runtime session, mounted runtime or
        # terminal qualification is admitted by the startup-native proof.
        p=rr.managed
        owner=_target_owner(self.meta)
        machine.need(set(proof)=={"window","snapshotDigest","armedCohort"},"INVALID_ARMED_PROOF_SHAPE")
        cohort=proof["armedCohort"]
        participants=cohort["participants"]
        expected=dict(snapshotDigest=proof["snapshotDigest"],registryProofSha256=proof["snapshotDigest"],
            complete=True,authenticatedOwner=owner,exactRepoPin=self.meta["toolingSha"],
            noTargetWriter=True,participants=participants)
        machine.need(p.same(cohort,expected) and machine.sha(proof["snapshotDigest"]) and
                     type(participants) is list and len(participants)==2,"INVALID_ARMED_COHORT")
        window=proof["window"]
        roster=window["ReadOnlyRoster"]
        machine.need(window["ExecutionAllowed"] is False and window["CurrentPass"] is False and
                     roster["ExecutionAllowed"] is False and roster["CurrentPass"] is False and
                     roster["Role"]=="App.Checks","ARMED_NATIVE_IS_NOT_READONLY_PAIR")
        seen_sessions=set()
        for role,row in self.meta["roles"].items():
            own=next((v for v in participants if v["claimId"]==row["runId"]),None)
            w=self.witness[role]
            docs=row["baseline"]["owner"]["documentIds"]
            machine.need(own is not None,"ARMED_CHILD_MISSING")
            base=dict(claimId=row["runId"],taskId=row["taskId"],owner=owner,documentIds=docs,
                      executableSha256=self.meta["executableSha256"],profileSha256=self.meta["target"]["profileSha256"],
                      readMechanisms=sorted([p.MECHANISM,f"qa-testhome-193-doc{docs[0]}"]),writeMechanisms=[],
                      processId=w["childPid"],processStartUtcTicks=w["childStartUtcTicks"],
                      principalSha256=self.meta["target"]["principalSha256"])
            machine.need(p.same(own,dict(base,nativeSessions=own["nativeSessions"])) and
                         type(own["nativeSessions"]) is list and 1<=len(own["nativeSessions"])<=32,
                         "INVALID_ARMED_PARTICIPANT")
            for session in own["nativeSessions"]:
                p.fields(session,"sessionId loginUtcTicks","INVALID_ARMED_NATIVE_SESSION")
                sid=p.number(session["sessionId"],1,"ARMED_NATIVE_SESSION_ID")
                ticks=p.number(session["loginUtcTicks"],1,"ARMED_NATIVE_LOGIN_TICKS")
                machine.need(sid<=32767 and sid not in seen_sessions and ticks>=w["childStartUtcTicks"],
                             "INVALID_ARMED_NATIVE_SESSION")
                seen_sessions.add(sid)
        check_window(self.meta,window,participants)
        check_owner(self.meta,window,"armed")
        self.armed_snapshot=proof["snapshotDigest"]
        self.armed_participants=self._stable_cohort_participants(participants)

    @staticmethod
    def _stable_cohort_participants(participants):
        # Startup -> actual selection may open/close SQL connections. Each
        # phase's own native roster remains mandatory; stable identity may not
        # drift, whereas the old mounted -> terminal full comparison remains.
        return [{k:v for k,v in row.items() if k!="nativeSessions"}
                for row in sorted(participants,key=lambda row:row["claimId"])]

    def _match_armed_continuity(self,proof,terminal):
        rows=proof["terminal"] if terminal else proof["observed"]
        for role in OPENING.roles:
            participants=rows[role]["sharedCohort"]["participants"]
            machine.need(rr.managed.same(self._stable_cohort_participants(participants),self.armed_participants),
                         "ARMED_CHILD_IDENTITY_CHANGED")

    def _match_pair(self,proof,terminal):
        p=rr.managed
        for role in OPENING.roles:
            row=self.meta["roles"][role]
            child=self.witness[role]
            if not terminal:
                observed=proof["observed"][role]
                m=dict(row,schema=p.SCHEMA_SHARED,target=self.meta["target"],
                    approval=dict(managedSingleDatabase=True,reviewed=True),
                    scenario=dict(mode="read_only",operations=[],expectedCtDelta=0,requiresUnknownAckRecovery=False),
                    **{k:observed[k] for k in ("lease","build","sharedCohort","evidence")})
                result=p.validate_review_only(m,observed)
                machine.need(result["status"]=="READY_FOR_REVIEW",result.get("reason","SHARED_POLICY_REFUSED"))
                machine.need(all(m["build"][k]==self.meta[k] for k in
                    ("productSha","toolingSha","assemblySha256","executableSha256")) and
                    m["build"]["qualifiedProcessId"]==child["childPid"],"WRONG_CHILD_BUILD")
                self.bound[role]=(m,observed)
                cohort=m["sharedCohort"]
            else:
                m,observed=self.bound[role]
                end=proof["terminal"][role]
                result=p.compare_terminal(m,observed,end)
                machine.need(result["status"]=="TERMINAL_METADATA_MATCHED" and end["markerSha256"]==self.marker_sha,
                             result.get("reason","TERMINAL_MARKER_MISMATCH"))
                cohort=end["sharedCohort"]
            machine.need(cohort["snapshotDigest"]==proof["snapshotDigest"],"SNAPSHOT_NOT_BOUND")
            participants=cohort["participants"]
            for key,entry in self.meta["roles"].items():
                c=self.witness[key]
                own=next((v for v in participants if v["claimId"]==entry["runId"]),None)
                machine.need(own is not None and own["processId"]==c["childPid"] and
                    own["processStartUtcTicks"]==c["childStartUtcTicks"] and own["taskId"]==entry["taskId"] and
                    own["documentIds"]==entry["baseline"]["owner"]["documentIds"],"FOREIGN_CHILD_OR_OWNER")
            check_window(self.meta,proof["window"],participants)

    def observe_pair(self,a,handles,marker_sha,deadline):
        self._same(a)
        machine.need(marker_sha==self.marker_sha and tuple(h.role for h in handles)==OPENING.roles,"PAIR_REQUIRED")
        self.witness,self.bound,self.timing,self.desktops={},{},{},{}
        self.hashes,self.windows,self.armed_windows,self.reports,self.criteria,self.expires={},{},{},{},{},{}
        self.grant_issued,self.grant_deadlines,self.admit_hosts={},{},{}
        for phase,release in (("ready","admit"),("armed","observe-start"),("mounted","observe"),("observed","close")):
            for h in handles:
                self._receive(h,phase,deadline)
            for key in ("childPid","childNonce"):
                machine.need(len({w[key] for w in self.witness.values()})==2,"DUPLICATE_WPF_PID_OR_NONCE")
            if phase!="ready":
                machine.need(len(set(self.desktops.values()))==len(set(self.armed_windows.values()))==2,
                             "DUPLICATE_ARMED_WINDOW_OR_DESKTOP")
                if phase!="armed":
                    machine.need(len(self.windows)==2 and all(len(set(values))==2 for values in zip(*self.windows.values())),
                                 "DUPLICATE_WINDOW_OR_SESSION")
                for h in handles:
                    self._verify_process(h)
                proof,self.native_hashes[phase]=self._observe_native(phase)
                if phase=="armed":
                    self._match_armed_pair(proof)
                else:
                    self._match_armed_continuity(proof,phase=="observed")
                    self._match_pair(proof,phase=="observed")
            machine.need(time.monotonic()<deadline,"MANAGED_BARRIER_LOST")
            self._publish(handles,release)

    def managed_postflight(self,a,marker_sha):
        self._same(a)
        _,digest=self._observe_native("closed")
        machine.need(marker_sha==self.marker_sha==rr.digest(self.fixture/rr.ATTEMPT_NAME,65536) and
                     set(self.role_results)==set(OPENING.roles),
                     "MANAGED_ROLES_STILL_ACTIVE")
        self.native_hashes["closed"]=digest
        return digest

    def _legacy_recipe(self,a,meta):
        refs=rr.lab._artifacts(self.fixture,meta["evidence"],a.case)
        bound,extra,preflight_sha=rr.preflight_proof(a.repo,a.manifest,a.preflight_dir,meta,
                                                      a.repo/rr.lab.EXECUTABLE,machine.time_utc())
        return {"repoSha":a.repo_sha,"case":a.case,"manifestSha256":bound["manifestSha256"],
                 "preflightResultSha256":preflight_sha,"preflightBoundHashes":bound,"additionalObservedHashes":extra,
                 "reviewedEvidenceSha256":{k:v["sha256"] for k,v in refs.items()},
                 "fixedMode":rr.lab.MODE,"variantSelector":self.policy.selector,"requiredRoles":list(self.policy.roles),
                 "expectedJournal":self.policy.journal_count,"expectedPositionAudit":self.policy.position_audit_rows,
                 "roleTargets":self.policy.targets()}

    def start_role(self,a,spec,marker_sha):
        self._same(a)
        machine.need(self.marker_sha==marker_sha and spec.role in self.policy.roles and
                     spec==machine.role_specs(a)[self.policy.roles.index(spec.role)] and
                     rr.digest(self.fixture/rr.ATTEMPT_NAME,65536)==marker_sha and
                     spec.log_file==a.run_dir/f"role-{spec.role}.log" and not spec.log_file.exists() and
                     spec.trace_dir==a.run_dir/f"trace-{spec.role}" and spec.trace_dir.is_dir(),
                     "FIXED_ROLE_ATTEMPT_OR_PATH_MISMATCH")
        claim_path=a.run_dir/f"role-{spec.role}-start.json"
        if self._managed_private_output():
            self.private(self.fixture/rr.ATTEMPT_NAME)
            self.private(spec.trace_dir,directory=True)
            self.private(claim_path)
            self.private(self._projection())
            self._require_managed_private_output(spec.log_file)
            _require_new_private_path(spec.log_file,self.private)
        claim=rr.lab._json_evidence(claim_path)
        projection=rr.lab._json_evidence(self._projection())
        machine.need(claim=={"role":spec.role,"attemptSha256":marker_sha} and
                     projection.get("OuterAttemptSha256")==marker_sha and projection.get("ManifestSha256")==a.manifest_sha and
                     projection.get("Roles")==list(self.policy.roles),"FIXED_ROLE_MARKER_PROJECTION_MISMATCH")
        script=ROLE_PS if self.policy==OPENING else self._checked_file(self.pins.wrapper,a.exact_wrapper_sha)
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
        if self.policy!=OPENING:
            self._refuse_fixed_h_child_reason(self.fixture/self.pins.wrapper,rc,stdout)
            self._checked_file(self.pins.wrapper,self.a.exact_wrapper_sha)
        # Inspect only this exact role log; never echo raw lines or credentials.
        if self._managed_private_output():
            self.private(spec.log_file)
        text=rr.lab._read_metadata(spec.log_file,rr.lab.MAX_EVIDENCE,"ROLE_LOG_MISSING").decode("utf-8-sig")
        if self.policy==OPENING:
            role=spec.role
            report=opening_report(text)
            machine.need(report==self.reports[role] and role not in self.role_results,"UNBOUND_OBSERVER_REPORT")
            self.role_results[role]=dict(logSha256=rr.digest(spec.log_file,rr.lab.MAX_EVIDENCE),
                reportSha256=report,status=self.timing[role],criteria=self.criteria[role],
                observeStartSha256=self.hashes[role,"observe-start"],nativeArmedProofSha256=self.native_hashes["armed"],
                pid=self.witness[role]["childPid"],processStartUtcTicks=self.witness[role]["childStartUtcTicks"],
                windowHandle=self.windows[role][0],desktop=self.desktops[role],session=self.windows[role][1])
            return dict(role=role,completed=True,exitCode=rc,runId=self.witness[role]["runId"])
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
