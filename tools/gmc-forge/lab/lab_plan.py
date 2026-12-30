"""Read-only plan for one reviewed, isolated, *future* WPF laboratory run.

This never opens SQL, parses a connection string, creates a run directory,
installs a runtime, restores a backup, builds, or starts an executable. The
explicit metadata sidecar is a review record, not a new provisioning format or
an authorization token. Its hashed existing evidence still needs review and a
fresh native identity/J0 check through the established runtime before execution.

Use: python -B lab_plan.py --repo ROOT --case ordinary-two-wpf
       --fixture EXTERNAL/forge-lab-manifest.json --run-dir EXTERNAL/forge-run-UUIDHEX
       --exe ROOT/tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe
See README.md for the strict metadata-only sidecar fields.
"""
from __future__ import annotations

import argparse
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import socket
import stat
import subprocess
import sys
import tempfile
import uuid
from typing import Any, Sequence

CASE = "ordinary-two-wpf"
TWIN_CASE = "natural-twin-two"
TWIN_SELECTOR = "GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL"
TRIPLE_CASE = "natural-twin-three"
TRIPLE_SELECTOR = "GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL"
FIVE_CASE = "natural-five-two-docs"
FIVE_SELECTOR = "GMC_FINANCIAL_ROOT_CONCURRENT_WPF_FIVE_NATURAL"
NATURAL_CASES = (TWIN_CASE, TRIPLE_CASE, FIVE_CASE)
DIAGNOSTIC_CASE = "natural-doc27-diagnostic"
REVIEWED_CASES = (*NATURAL_CASES, DIAGNOSTIC_CASE)
DIAGNOSTIC_DB = "GmcSmetaPilot_Test_Dot_ForgeDoc27Diagnostic_20261231G"
DIAGNOSTIC_GUID = "d5ecd5da-b995-4262-8e0b-d9b494dcde5c"
DIAGNOSTIC_SELECTOR = "GMC_INPUT_PHYSICAL_MIXED"
DIAGNOSTIC_SEED_FLAG = "GMC_INPUT_PHYSICAL_CHAOS_SEED"
DIAGNOSTIC_SEED = 27001
DIAGNOSTIC_MODE = "--runtime-input-burst-check"
DIAGNOSTIC_SCOPE = {"mode": DIAGNOSTIC_MODE, "physicalMixed": True, "strict2500": False,
                    "chaosSeed": DIAGNOSTIC_SEED, "tabs": ["Estimate","Materials","Summary"],
                    "numericQuota": 30, "textQuota": 6, "conditionalNotes": True}
# G is a separately reviewed disposable diagnostic fixture; F remains consumed.
DIAGNOSTIC_REVIEWED = {
    "deployment": "3dd3e42521484c63afc44fbb21e61170",
    "epoch": "8ae2d522-3ea0-40e4-bf77-5fca65f82aef",
    "evidence": {
        "approvedTarget": ("approved-target.json", "d9240d6867a0a9f5f6157a5e84583e72da84b1111dd5c17a72f7f366bb63b060"),
        "restore": ("restore-proof.json", "a86c797c5b22da0844ea80b0fc84f694a96bbf8ff0a1d17ac2f6adb1e863618b"),
        "nativeJ0": ("native-perf-doc27-installed-j0-proof.log", "5d6faf1e8662e86ee39af68916c7a39735171bf9694e5b438d81f62cd1c0a279"),
        "officialStatus": ("runtime-evidence/installation-status.json", "7a75612b8f440018349acf0872898c7ff865534979a1fea4f2407631e6e45e7e"),
        "naturalBinding": ("natural-doc27-j0-binding.json", "73e1c87aee679f40c711211df5134e273729a9c7624f3b56298a3f4cb8ea1f08"),
        "baseline": ("native-perf-doc27-hash-baseline.json", "8679fd2319e6e873de2d585e9d66c4b6e5bc1182084a0c9c2f94c883a742730f"),
    },
    "proof": ("native-perf-doc27-installed-j0-proof.sql", "b320ffd18fa8f3272b765da3a401f2c1a446912fa2d003ff40c95c7c9fa3a4dc"),
    "bindingStatus": "INSTALLED_NATURAL_DOC27_DIAGNOSTIC_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED",
    "nativeMarker": "FORGE_NATURAL_DOC27_DIAGNOSTIC_INSTALLED_J0_PASS|2323|154|39|0|1|1",
}
DIAGNOSTIC_RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimeInputBurstChecks.cs")
PHYSICAL_RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimePhysicalInputChecks.cs")
CHAOS_RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimePhysicalInputChecks.Chaos.cs")
FIVE_DB = "GmcSmetaPilot_Test_Dot_ForgeFive_20261231E"
FIVE_GUID = "70425361-98d5-4087-a4ae-e48ed9182816"
FIVE_DOCUMENTS = [{"documentId": 20066, "positions": [57957, 57973, 58123]},
                  {"documentId": 37, "positions": [15866, 15867]}]
FIVE_ROLES = (("a", 20066, 10016, 57957, "qty"), ("b", 20066, 10016, 57973, "price"),
              ("c", 20066, 10016, 58123, "purchase_price"), ("d", 37, 12, 15866, "work_cost"),
              ("e", 37, 12, 15867, "work_sell"))
# Exact D J0 evidence is historical only; D reached J1 and failed.
# Fresh E must have its own final reviewed installation/J0 and source pin.
FIVE_REVIEWED = {
    "deployment": "98f24ca999b546fe8157e5bc70b44a0e",
    "epoch": "c228eb68-9efe-4fbb-a9ee-b67665a435f4",
    "evidence": {
        "approvedTarget": ("approved-target.json", "92ce39f0f1175e1a3015e2848af404a14575a00b0e99fe6dde3908261b91bb44"),
        "restore": ("restore-proof.json", "1abec4254e73224dbafe890ded0ecb956f596993384ccc71e555d303cc5be0a6"),
        "nativeJ0": ("native-five-installed-j0-proof.log", "ab34253d16bc9d3553d82c52a03b2a05be2ea8eac53c592156440b62e1630948"),
        "officialStatus": ("runtime-evidence/installation-status.json", "cb99d46c1904610e6344eac7a361c135a3b8ee302b647de206b8c1b4c7902d55"),
        "naturalBinding": ("natural-five-j0-binding.json", "d6e4bbe820eb8cea4886bfd69d5cdef22bc0e096de0386ccaeee61007b5cf484"),
    },
    "proof": ("native-five-installed-j0-proof.sql", "9085577275d9e96a37698ea7c39efb8c924bd2387e045a4697223da8e4619608"),
    "bindingStatus": "INSTALLED_FIVE_NATIVE_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED",
    "nativeMarker": "FORGE_NATURAL_FIVE_INSTALLED_J0_PASS|1248|616|5|39|0|1|1",
}
FIVE_D_HISTORICAL = {
    "deployment": "434469f6470f4415839c2e16c46d9368",
    "epoch": "d3375fcd-e1ec-4c6d-aaf6-d41828436267",
    "evidence": {
        "approvedTarget": ("approved-target.json", "63b0db029ee451b686e224a0a13d6e3371a4ac325785b1efc5f482ae234c907e"),
        "restore": ("restore-proof.json", "d85b556efafa3f075c035c684bfc41d602545253fdeacaa420f2eeab059cc25d"),
        "nativeJ0": ("native-five-installed-j0-proof.log", "ab34253d16bc9d3553d82c52a03b2a05be2ea8eac53c592156440b62e1630948"),
        "officialStatus": ("runtime-evidence/installation-status.json", "3b0e29aee664a63cd1645eb313e67999813ce3b0a3657c08981dcc6f928c999c"),
        "naturalBinding": ("natural-five-j0-binding.json", "91d305155fe8d102ed47c84fbfc96ad5c3c08de5fd3fa74893aa663f13ba2712"),
    },
    "proof": ("native-five-installed-j0-proof.sql", "4816d4e6628749281b0783db7bbf73d03bf7a706822e2ca50ca076317ef6b1c8"),
    "bindingStatus": "INSTALLED_FIVE_NATIVE_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED",
    "nativeMarker": "FORGE_NATURAL_FIVE_INSTALLED_J0_PASS|1248|616|5|39|0|1|1",
}
FIVE_RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimeFiveWpfClientsChecks.cs")
COMPANY_RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimeCompanySummaryTwoWpfClientsChecks.cs")
TRIPLE_DB = "GmcSmetaPilot_Test_Dot_ForgeTripleOneCommand_20261231H"
TRIPLE_GUID = "c5a2525c-d010-44f2-a44e-f88e56423ae7"
TRIPLE_REVIEWED = {
    "deployment": "698ef19c7d644ab990cc108105db287d",
    "epoch": "74a46f63-051d-4992-a6e2-af248cfc8bd0",
    "evidence": {
        "approvedTarget": ("approved-target.json", "772fbd1af08cff45166eaced04697de69dd951e7f2c27dea2ca1d238809a0ded"),
        "restore": ("restore-proof.json", "faf786ec76132de05d8c79236a446b0319f4f66d3a91f8bbc9617935a2a0cd15"),
        "nativeJ0": ("native-twin-installed-j0-proof.log", "6f2874609c71e2164a0c9941564dc779c3bc6a3ba446820af421ff023c7e0606"),
        "officialStatus": ("runtime-evidence/installation-status.json", "1cba400b099943ace1f462f9ca4385a9183989b0eb86dd248d37a05037222399"),
        "naturalBinding": ("natural-twin-j0-binding.json", "e2c7f074c01d9ae1767037f5b5a5fe169a6913394f4165f237008196100d6c5c"),
    },
    "proof": ("native-twin-installed-j0-proof.sql", "aee741927905fd013d2617edc9495ec2cba7dff7590477cb95ef8dc47b4c3ed9"),
    "bindingStatus": "INSTALLED_TWIN_TRIPLE_NATIVE_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED",
    "nativeMarker": "FORGE_NATURAL_TWIN_TRIPLE_INSTALLED_J0_PASS|1248|3|39|0|1|1",
}
TRIPLE_RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimeTwinThreeWpfClientsChecks.cs")
MODE = "--runtime-financial-root-series-concurrent-check"
SCHEMA = "gmc-forge.lab-plan.v1"
MANIFEST = "forge-lab-manifest.json"
BUILD_REVIEW = "forge-build-review.json"
RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimeOrdinaryTwoWpfClientsChecks.cs")
TWIN_RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimeTwinTwoWpfClientsChecks.cs")
# Only this separately approved B fixture has a reviewed durable native proof.
# The actual identity/target path is independently pinned in the C# test runner.
TWIN_FIXED_EVIDENCE = {
    "approvedTarget": ("approved-target.json", "7a9e4c7535afbc083b48f7286c8635d62b354a1349400734ee542f315af3c37e"),
    "restore": ("restore-proof.json", "00f5b231baaad89a1cdf4b317116165473c24526178bcbd24269730f3e0a378b"),
    "nativeJ0": ("native-twin-installed-j0-proof.log", "2b2502019aafa933d926a8bf40d87584134555b3d2c2cc34d279f59c3647c345"),
    "officialStatus": ("runtime-evidence/installation-status.json", "4eedd40db19356c37f17b210e3e45acaebf9de3afab79b2338f20fd60535fc01"),
    "naturalBinding": ("natural-twin-j0-binding.json", "9ffc3360b9e499b578aaef3229c11d06bbd36fbdb8b015aac60aae18578fc937"),
}
TWIN_PROOF = ("native-twin-installed-j0-proof.sql", "4850300558f280a60cceef4eff6ca2407314165df5f511c823f27ae0d958e11c")
TWIN_BACKUP_SHA = "4669c2c8720642a8a8908255b42c67fe460abc25a01931e4456263783b69a499"
EXECUTABLE = Path("tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe")
OLD_DATABASE = "GmcSmetaPilot_Test_Dot_PosPairPeerWpf_20261226"
OLD_GUID = "8023895e-e7d8-45a9-815c-b77081b836de"
OLD_DEPLOYMENT = "4f1642f69da34cb7817f76b8801569af"
OLD_EPOCH = "2c3ef3f8-d266-4c07-9c8c-6ffbe8fcc021"
# A's outer attempt remains consumed despite the proven wrapper-only failure.
# Neither its original J0 nor its unchanged business values permit a replay.
CONSUMED_TWIN_A_DATABASE = "GmcSmetaPilot_Test_Dot_ForgeOrdinaryPair_20261230A"
CONSUMED_TWIN_A_GUID = "a0004883-6dfd-4eb6-a6a1-926201aa2329"
CONSUMED_TWIN_A_DEPLOYMENT = "fa4c6dbd89b5406e85b60e969a4282a8"
CONSUMED_TWIN_A_EPOCH = "0205fe20-ced7-4167-9daa-aa7081422052"
# B and C have already been accepted. Permanent exact pins are independent
# of marker files (which may be missing, moved or accidentally deleted).
CONSUMED_BC = (
    ("GmcSmetaPilot_Test_Dot_ForgeTwinPair_20261230B", "70d797ac-e066-403f-bc60-c112655cc81d",
     "3543fdc0aedb464b97cdca9f80e02021", "496faa82-a7fe-4cc6-bd09-85358f5e9c7e"),
    ("GmcSmetaPilot_Test_Dot_ForgeTwinTriple_20261230C", "30e55c4d-636c-4eb4-b611-ccb00539c5bb",
     "6bfa33fb98524dc68699e5bcdf6ce8b2", "d786b352-70b5-4e66-a695-2c22e4af6a59"),
)
# D attempted the five-client run and reached J1 (not accepted). Retain
# the reviewed J0 provenance above as history only. Permanent refusal is
# independent of any surviving attempt markers, directories or database files.
CONSUMED_D = ("GmcSmetaPilot_Test_Dot_ForgeFive_20261231D", "e52480f5-adcf-4888-8b28-a3ee32cd471a",
              "434469f6470f4415839c2e16c46d9368", "d3375fcd-e1ec-4c6d-aaf6-d41828436267")
CONSUMED_D_TERMINAL = {
    "Status": "CONSUMED_FAILED_J1_NOT_ACCEPTED", "Database": CONSUMED_D[0], "DatabaseGuid": CONSUMED_D[1],
    "DeploymentId": CONSUMED_D[2], "Epoch": CONSUMED_D[3],
    "OuterAttemptSha256": "41B35402341127A7116086FE470FBB2E37B8EEDFF4A1AE1B1BEE5366E017EB3D",
    "RunAttemptSha256": "C08102099EA6C2E102ABED67E20FA1B792C158DA8DB3540A1171F28D21BF0A9C",
    "ProcessResultsSha256": "3ACC1C762EDAF957003FF54A744F5036E7D5DC251ADFB962AF84363FA8641E48",
    "NarrowReadOnlyDiagnosisSqlSha256": "AFA96F85183269F934485896ECBA0DC48EBAD581B1CC31F35DC9E81330DFCF6C",
    "NarrowReadOnlyDiagnosisLogSha256": "5812F0B43DF0FB96582A27A5023F23B0DC0F80C555C54E2F454926FA2E780CB7",
    "JournalRows": 1, "AppliedRows": 1, "NewAuditRows": 1, "ChangedPosition": 15866,
    "ChangedField": "work_cost", "Before": None, "After": 7, "MetaRevUnchanged": True,
    "OtherFourOriginal": True, "Accepted": False, "ReplayAllowed": False,
}
# E's five-client diagnostic also failed and was not accepted. The attempt
# is consumed regardless of the as-yet independently unverified native state.
# Do not replay E even if the outer marker or logs are absent.
CONSUMED_E = ("GmcSmetaPilot_Test_Dot_ForgeFive_20261231E", "70425361-98d5-4087-a4ae-e48ed9182816",
              "98f24ca999b546fe8157e5bc70b44a0e", "c228eb68-9efe-4fbb-a9ee-b67665a435f4")
# F one-shot diagnostic reached a reported CHAOS_FINISH FAIL; this is
# not accepted. The independent terminal native state is not asserted here.
# All F identity components are permanently consumed, even without markers.
CONSUMED_F = ("GmcSmetaPilot_Test_Dot_ForgePerf2500_20261231F", "3244988f-c542-44d5-9683-25e8d850d181",
              "973a72cedcc94ea496b68f70da7b7d11", "d6d88896-5433-4c11-b1f0-252bba559d37")
# G was attempted once; wrapper timed out and direct app exit was nonzero.
# No native terminal journal count or acceptance is asserted by this guard.
# Retire every exact identity component even if all attempt markers are absent.
CONSUMED_G = ("GmcSmetaPilot_Test_Dot_ForgeDoc27Diagnostic_20261231G", "d5ecd5da-b995-4262-8e0b-d9b494dcde5c",
              "3dd3e42521484c63afc44fbb21e61170", "8ae2d522-3ea0-40e4-bf77-5fca65f82aef")
# H completed the reviewed three-WPF one-command campaign at J6.
# Its literal identity is permanently consumed even if no markers survive.
CONSUMED_H = ("GmcSmetaPilot_Test_Dot_ForgeTripleOneCommand_20261231H", "c5a2525c-d010-44f2-a44e-f88e56423ae7",
              "698ef19c7d644ab990cc108105db287d", "74a46f63-051d-4992-a6e2-af248cfc8bd0")
MAX_METADATA = 64 * 1024
MAX_EVIDENCE = 16 * 1024 * 1024
MAX_BINARY = 256 * 1024 * 1024
FRESH_FOR = timedelta(minutes=15)
SHA256 = re.compile(r"[0-9a-f]{64}")
SHA1 = re.compile(r"[0-9a-f]{40}")
SAFE_DB = re.compile(r"GmcSmetaPilot_Test_Dot_[A-Za-z0-9_]{1,90}")
SAFE_FILE = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,100}\.(?:json|log)")
RUN_NAME = re.compile(r"forge-run-[0-9a-f]{32}")


class Blocked(Exception):
    """Fixed reason codes only: never echo untrusted input or exception text."""


def need(condition: bool, code: str) -> None:
    if not condition:
        raise Blocked(code)


def fields(value: Any, keys: set[str], code: str) -> dict:
    need(type(value) is dict and set(value) == keys, code)
    return value


def _unique_pairs(pairs: list[tuple[str, Any]]) -> dict:
    result: dict = {}
    for key, value in pairs:
        need(key not in result, "DUPLICATE_METADATA_KEY")
        result[key] = value
    return result


def sha(value: Any, regex: re.Pattern, code: str) -> str:
    need(isinstance(value, str) and regex.fullmatch(value.lower()) is not None and int(value, 16) != 0, code)
    return value.lower()


def guid(value: Any, code: str) -> str:
    need(isinstance(value, str) and re.fullmatch(r"[0-9a-fA-F-]{36}", value) is not None, code)
    try:
        parsed = uuid.UUID(value)
    except ValueError:
        raise Blocked(code) from None
    need(parsed.int != 0 and value.lower() == str(parsed), code)
    return str(parsed)


def _is_within(child: Path, parent: Path) -> bool:
    return child == parent or parent in child.parents


def _no_reparse(path: Path, *, missing_leaf: bool = False) -> Path:
    # Reject relative/UNC, ADS, traversal, junctions and symlinks before opening.
    need(path.is_absolute() and ".." not in path.parts and not path.as_posix().startswith("//"), "UNSAFE_PATH")
    need(all(":" not in x for x in path.parts[1:]), "UNSAFE_PATH")
    for item in reversed((path, *path.parents)):
        try:
            st = item.lstat()
        except FileNotFoundError:
            if item == path and missing_leaf:
                continue
            raise Blocked("PATH_MISSING") from None
        attrs = getattr(st, "st_file_attributes", 0)
        need(not stat.S_ISLNK(st.st_mode) and not attrs & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400), "REPARSE_PATH")
    resolved = path.resolve(strict=not missing_leaf)
    need(resolved == path, "PATH_ALIAS")
    return resolved


def _file(path: Path, limit: int, code: str) -> Path:
    try:
        exact = _no_reparse(path)
    except Blocked as error:
        if str(error) == "PATH_MISSING":
            raise Blocked(code) from None
        raise
    need(exact.is_file() and 0 < exact.stat().st_size <= limit, code)
    return exact


def _stamp(st: os.stat_result) -> tuple:
    return st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns


def _read_metadata(path: Path, limit: int, code: str) -> bytes:
    exact = _file(path, limit, code)
    before = exact.lstat()
    with exact.open("rb") as stream:
        need(_stamp(before) == _stamp(os.fstat(stream.fileno())), "FILE_CHANGED")
        data = stream.read(limit + 1)
    need(len(data) == before.st_size <= limit and _stamp(before) == _stamp(exact.lstat()), "FILE_CHANGED")
    return data


def _digest(path: Path, limit: int, code: str) -> str:
    exact = _file(path, limit, code)
    before = exact.lstat()
    h = hashlib.sha256()
    read = 0
    # Evidence is deliberately opaque, including the already approved target;
    # never decode, display or parse its connection fields.
    with exact.open("rb") as stream:
        need(_stamp(before) == _stamp(os.fstat(stream.fileno())), "FILE_CHANGED")
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            read += len(block)
            need(read <= limit, code)
            h.update(block)
    after = exact.lstat()
    need(read == before.st_size and _stamp(before) == _stamp(after), "FILE_CHANGED")
    return h.hexdigest()


def _git(repo: Path, *args: str) -> str:
    # Only non-mutating local git queries, no shell/remote/default repository.
    try:
        done = subprocess.run(["git", "--no-optional-locks", "-c", "core.fsmonitor=false",
                               "-c", f"safe.directory={repo.as_posix()}", "-C", str(repo), *args],
                              stdin=subprocess.DEVNULL, capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=15, check=False, shell=False)
    except (OSError, subprocess.SubprocessError):
        raise Blocked("GIT_UNAVAILABLE") from None
    need(done.returncode == 0, "GIT_UNAVAILABLE")
    return done.stdout.strip()


def _repo_pin(repo: Path, declared: str) -> None:
    need(repo.is_dir(), "REPO_MISSING")
    top = Path(_git(repo, "rev-parse", "--show-toplevel")).resolve()
    need(top == repo, "NOT_EXACT_REPO_ROOT")
    need(_git(repo, "rev-parse", "--verify", "HEAD").lower() == declared, "BUILD_SOURCE_SHA_MISMATCH")
    # Require exact tracked source state. Untracked Forge plans are irrelevant;
    # no attempt to infer which tracked edits might influence this build.
    need(not _git(repo, "status", "--porcelain", "--untracked-files=no", "--ignore-submodules=none"), "TRACKED_SOURCE_DIRTY")
    _git(repo, "ls-files", "--error-unmatch", "--", RUNNER.as_posix())


def _source_pin(repo: Path, actual: dict, expected_hash: str) -> None:
    source = repo / RUNNER
    content = _read_metadata(source, MAX_EVIDENCE, "RUNNER_SOURCE_MISSING")
    need(hashlib.sha256(content).hexdigest() == expected_hash, "RUNNER_SOURCE_SHA_MISMATCH")
    body = content.decode("utf-8-sig")
    # Verify the exact current ordinary branch literal positions, not comments,
    # alternate modes, a dynamic override, or a duplicate implementation. A
    # changed runner shape must be reviewed rather than accepted by guessing.
    checks = (
        rf'^\s*private const string Db="{re.escape(actual["database"])}";\s*$',
        rf'^\s*private static readonly Guid DbGuid=Guid\.Parse\("{re.escape(actual["databaseGuid"])}"\);\s*$',
        rf'^\s*var expectedDeployment=[^\r\n]+:"{re.escape(actual["deploymentId"])}";\s*$',
        rf'^\s*var expectedEpoch=[^\r\n]+:Guid\.Parse\("{re.escape(actual["epoch"])}"\);\s*$',
        r'^\s*private const long A=71128,B=71130,',
    )
    for expression in checks:
        need(len(re.findall(expression, body, re.MULTILINE)) == 1, "FRESH_REVIEWED_SOURCE_PIN_REQUIRED")


def _natural_identity_checks(fixture: Path, actual: dict, approved_hash: str) -> tuple[str, ...]:
    return (
        rf'^\s*internal const string NaturalDb="{re.escape(actual["database"])}";\s*$',
        rf'^\s*internal static readonly Guid NaturalGuid=Guid\.Parse\("(?i:{re.escape(actual["databaseGuid"])})"\);\s*$',
        rf'^\s*internal const string NaturalDeployment="{re.escape(actual["deploymentId"])}";\s*$',
        rf'^\s*internal static readonly Guid NaturalEpoch=Guid\.Parse\("(?i:{re.escape(actual["epoch"])})"\);\s*$',
        rf'^\s*internal const string NaturalManifest=@"{re.escape(str(fixture / "approved-target.json"))}";\s*$',
        rf'^\s*internal const string NaturalManifestSha="(?i:{re.escape(approved_hash)})";\s*$',
        r'^\s*using var stream=File\.OpenRead\(NaturalManifest\);\s*$',
        r'^\s*if\(Convert\.ToHexString\((?:System\.Security\.Cryptography\.)?SHA256\.HashData\(stream\)\)!=NaturalManifestSha\)\s*$',
    )


def _twin_source_pin(repo: Path, fixture: Path, actual: dict, main_hash: str, twin_hash: str,
                     approved_hash: str) -> None:
    main_content = _read_metadata(repo / RUNNER, MAX_EVIDENCE, "RUNNER_SOURCE_MISSING")
    twin_content = _read_metadata(repo / TWIN_RUNNER, MAX_EVIDENCE, "TWIN_RUNNER_SOURCE_MISSING")
    need(hashlib.sha256(main_content).hexdigest() == main_hash and
         hashlib.sha256(twin_content).hexdigest() == twin_hash, "RUNNER_SOURCE_SHA_MISMATCH")
    body, twin = main_content.decode("utf-8-sig"), twin_content.decode("utf-8-sig")
    _git(repo, "ls-files", "--error-unmatch", "--", TWIN_RUNNER.as_posix())
    # Exact separate NaturalTwin constants, not the historical Db/DbGuid
    # fallback or a caller-provided mode. Only the reviewed source owns the path.
    checks = _natural_identity_checks(fixture, actual, approved_hash) + (
        r'^\s*internal const long A=57957,B=57973;\s*$',
        r'^\s*internal const int Document=20066;\s*$',
        r'^\s*internal const string Positions="57957,57973";\s*$',
    )
    for expression in checks:
        need(len(re.findall(expression, twin, re.MULTILINE)) == 1, "FRESH_REVIEWED_TWIN_SOURCE_PIN_REQUIRED")
    main_checks = (
        rf'^\s*bool naturalTwin=Environment\.GetEnvironmentVariable\("{TWIN_SELECTOR}"\)=="1";\s*$',
        r'^\s*(?:else )?if\(naturalTwin\)RuntimeTwinTwoWpfClientsChecks\.RequireNaturalManifest\(\);\s*$',
        r'^\s*Need\(!naturalTwin\|\|!twinPair&&!three&&!stale&&!company&&!grouped&&!sameRoot&&!linked,',
        r'^\s*var profile=Path\.Combine\(barriers,"profile-"\+role\);\s*$',
        r'^\s*"GMC_S01_Dot_20261225",\((?:naturalTriple\?"forgeNaturalTwinTripleWpf-barriers-":)?naturalTwin\?"forgeNaturalTwinWpf-barriers-":',
        r'^\s*using\(var claim=new StreamWriter\(new FileStream\(Marker\(role!,"claimed"\),FileMode\.CreateNew,FileAccess\.Write,FileShare\.None\)\)\)',
    ) + tuple(rf'^\s*var expected{field}=(?:fiveNatural\?RuntimeFiveWpfClientsChecks\.Natural{field}:)?(?:naturalTriple\?RuntimeTwinThreeWpfClientsChecks\.Natural{field}:)?naturalTwin\?RuntimeTwinTwoWpfClientsChecks\.Natural{field}:'
              for field in ("Db", "Guid", "Deployment", "Epoch"))
    for expression in main_checks:
        need(len(re.findall(expression, body, re.MULTILINE)) == 1, "FRESH_REVIEWED_TWIN_SOURCE_PIN_REQUIRED")


def _triple_source_pin(repo: Path, fixture: Path, actual: dict, main_hash: str,
                       twin_hash: str, triple_hash: str, approved_hash: str) -> None:
    bodies = {}
    for path, digest in ((RUNNER, main_hash), (TWIN_RUNNER, twin_hash), (TRIPLE_RUNNER, triple_hash)):
        content = _read_metadata(repo / path, MAX_EVIDENCE, "RUNNER_SOURCE_MISSING")
        need(hashlib.sha256(content).hexdigest() == digest, "RUNNER_SOURCE_SHA_MISMATCH")
        _git(repo, "ls-files", "--error-unmatch", "--", path.as_posix())
        bodies[path] = content.decode("utf-8-sig")
    checks = (
        (TWIN_RUNNER, (r'^\s*internal const long A=57957,B=57973;\s*$',
                       r'^\s*internal const int Document=20066;\s*$')),
        (TRIPLE_RUNNER, _natural_identity_checks(fixture, actual, approved_hash) + (
            r'^\s*internal const long C=58123;\s*$',
            r'^\s*internal const string Positions="57957,57973,58123";\s*$',
        )),
        (RUNNER, (
            rf'^\s*bool naturalTriple=Environment\.GetEnvironmentVariable\("{TRIPLE_SELECTOR}"\)=="1";\s*$',
            r'^\s*bool three=oldThree\|\|naturalTriple\|\|fivePlan\?\.Twin==true;\s*$',
            r'^\s*Need\(!naturalTriple\|\|!naturalTwin&&!oldThree&&!twinPair&&!stale&&!company&&!grouped&&!sameRoot&&!linked,',
            r'^\s*(?:else )?if\(naturalTriple\)RuntimeTwinThreeWpfClientsChecks\.RequireNaturalManifest\(\);\s*$',
            r'^\s*"GMC_S01_Dot_20261225",\(naturalTriple\?"forgeNaturalTwinTripleWpf-barriers-":naturalTwin\?"forgeNaturalTwinWpf-barriers-":',
            r'^\s*var profile=Path\.Combine\(barriers,"profile-"\+role\);\s*$',
            r'^\s*if\(naturalTwin\|\|naturalTriple\)\s*$',
            r'^\s*using\(var claim=new StreamWriter\(new FileStream\(Marker\(role!,"claimed"\),FileMode\.CreateNew,FileAccess\.Write,FileShare\.None\)\)',
            r'^\s*Console\.WriteLine\(\$"FORGE_NATURAL_TWIN_TRIPLE role=\{role\} exact_native_roots=True original_owner=True own2_each=True J6=True independent_full_native_postflight_required=True"\);\s*$',
        ) + tuple(rf'^\s*var expected{field}=(?:fiveNatural\?RuntimeFiveWpfClientsChecks\.Natural{field}:)?naturalTriple\?RuntimeTwinThreeWpfClientsChecks\.Natural{field}:naturalTwin\?RuntimeTwinTwoWpfClientsChecks\.Natural{field}:'
                   for field in ("Db", "Guid", "Deployment", "Epoch"))),
    )
    for path, expressions in checks:
        for expression in expressions:
            need(len(re.findall(expression, bodies[path], re.MULTILINE)) == 1, "FRESH_REVIEWED_TRIPLE_SOURCE_PIN_REQUIRED")


def _five_source_pin(repo: Path, fixture: Path, actual: dict, main_hash: str,
                     twin_hash: str, triple_hash: str, five_hash: str, company_hash: str, approved_hash: str) -> None:
    bodies = {}
    for path, digest in ((RUNNER, main_hash), (TWIN_RUNNER, twin_hash),
                         (TRIPLE_RUNNER, triple_hash), (FIVE_RUNNER, five_hash), (COMPANY_RUNNER, company_hash)):
        content = _read_metadata(repo / path, MAX_EVIDENCE, "RUNNER_SOURCE_MISSING")
        need(hashlib.sha256(content).hexdigest() == digest, "RUNNER_SOURCE_SHA_MISMATCH")
        _git(repo, "ls-files", "--error-unmatch", "--", path.as_posix())
        bodies[path] = content.decode("utf-8-sig")
    main, five = bodies[RUNNER], bodies[FIVE_RUNNER]
    # The five route reuses the established typed WPF/oracles and a distinct
    # global role coordinator. Bind exact docs, global/local role aliases,
    # fields including NULL-before semantics, permanent claims and source IDs.
    route_checks = (
        r'^\s*internal const string Positions="57957,57973,58123,15866,15867";\s*$',
        r'^\s*internal static readonly string\[\] Roles=\["a","b","c","d","e"\];\s*$',
        r'^\s*"a"=>new\("a","a",true,20066,10016,57957,"qty",2m,3m\),\s*$',
        r'^\s*"b"=>new\("b","b",true,20066,10016,57973,"price",1716m,1720m\),\s*$',
        r'^\s*"c"=>new\("c","c",true,20066,10016,58123,"purchase_price",3990m,4000m\),\s*$',
        r'^\s*"d"=>new\("d","a",false,37,12,15866,"work_cost",null,7m\),\s*$',
        r'^\s*"e"=>new\("e","b",false,37,12,15867,"work_sell",null,8m\),\s*$',
        r'^\s*internal string ProfileDirectory=>Path\.Combine\(root,"profile-"\+Plan\.GlobalRole\);\s*$',
        r'^\s*"GMC_S01_Dot_20261225","forgeNaturalFiveWpf-barriers-"\+fixture\.ToString\("N"\)\);\s*$',
        r'^\s*using\(var claim=new StreamWriter\(new FileStream\(Marker\(Plan\.GlobalRole,"claimed"\),FileMode\.CreateNew,FileAccess\.Write,FileShare\.None\)\)\)',
    )
    main_checks = (
        rf'^\s*bool fiveNatural=Environment\.GetEnvironmentVariable\("{FIVE_SELECTOR}"\)=="1";\s*$',
        r'^\s*if\(fiveNatural\)RuntimeFiveWpfClientsChecks\.RequireNaturalManifest\(\);\s*$',
        r'^\s*var fivePlan=fiveNatural\?RuntimeFiveWpfClientsChecks\.ForRole\(requestedRole\?\?""\):null;\s*$',
        r'^\s*Need\(!fiveNatural\|\|!naturalTwin&&!naturalTriple&&!oldThree&&!twinPair&&!stale&&!oldCompany&&!grouped&&!sameRoot&&!linked&&\s*$',
        r'^\s*document==\(fiveNatural\?fivePlan!\.Document:.*GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS"\)== \(fiveNatural\?RuntimeFiveWpfClientsChecks\.Positions:',
        r'^\s*five\?\.ClaimBeforeLease\(\);\s*$',
        r'^\s*if\(five is not null\)EstimateUiSettings\.CheckProfileDirectory=five\.ProfileDirectory;\s*$',
    ) + tuple(rf'^\s*var expected{field}=fiveNatural\?RuntimeFiveWpfClientsChecks\.Natural{field}:naturalTriple\?RuntimeTwinThreeWpfClientsChecks\.Natural{field}:'
              for field in ("Db", "Guid", "Deployment", "Epoch"))
    checks = (
        (TWIN_RUNNER, (r'^\s*internal const long A=57957,B=57973;\s*$', r'^\s*internal const int Document=20066;\s*$')),
        (TRIPLE_RUNNER, (r'^\s*internal const long C=58123;\s*$',)),
        (FIVE_RUNNER, _natural_identity_checks(fixture, actual, approved_hash) + route_checks),
        (RUNNER, main_checks),
    )
    for path, expressions in checks:
        for expression in expressions:
            need(len(re.findall(expression, bodies[path], re.MULTILINE)) == 1, "FRESH_REVIEWED_FIVE_SOURCE_PIN_REQUIRED")
    marker = r'FORGE_NATURAL_FIVE role=\{(?:globalRole|Plan\.GlobalRole)\} session=\{session:N\} exact_native_roots=True both_owners=True own2_each=True J10=True independent_full_native_postflight_required=True'
    need(len(re.findall(marker, main + "\n" + five)) == 1, "FRESH_REVIEWED_FIVE_SOURCE_PIN_REQUIRED")


def _diagnostic_source_pin(repo: Path, runner_hash: str, physical_hash: str, chaos_hash: str) -> None:
    checks = (
        (DIAGNOSTIC_RUNNER, runner_hash, (
            r'^\s*_=RuntimePhysicalInputChecks\.ReadChaosSeed\(\); // refuse conflicting selectors before SQL\s*$',
            r'^\s*var deployment=Env\("GMC_COST_DEPLOYMENT"\); var epoch=Guid\.Parse\(Env\("GMC_COST_EPOCH"\)\); var document=int\.Parse\(Env\("GMC_COST_DOCUMENT"\)\);\s*$',
            r'^\s*if\(physicalMixed\)[ \t]*\r?\n[ \t]*\{[ \t]*\r?\n'
            r'[ \t]*if\(Environment\.GetEnvironmentVariable\(RuntimePhysicalInputChecks\.ChaosSeedFlag\) is not null\)chaosShutdownPage=page;[ \t]*\r?\n'
            r'[ \t]*return RuntimePhysicalInputChecks\.Run\(page,cs,lease\.Nonce,document\);[ \t]*\r?\n[ \t]*\}[ \t]*\r?$',
        )),
        (PHYSICAL_RUNNER, physical_hash, (
            r'^\s*var chaos=ReadChaosSeed\(\);\s*$',
            r'^\s*bool strict=StrictBurst;\s*$',
            r'^\s*bool mixed=strict\|\|Environment\.GetEnvironmentVariable\("GMC_INPUT_PHYSICAL_MIXED"\)=="1";\s*$',
            r'^\s*ClaimChaos\(document,runSeed\);\s*$',
            r'FORGE_PHYSICAL_CAMPAIGN_IDENTITY database_guid=\{fixtureId\} document=\{document\} pid=\{Environment\.ProcessId\}',
            r'CHAOS_CAMPAIGN seed=\{runSeed\} document=\{document\} no_retry=True routed=True visible_only=\{visibleOnly\}',
        )),
        (CHAOS_RUNNER, chaos_hash, (
            r'^\s*internal const string ChaosSeedFlag="GMC_INPUT_PHYSICAL_CHAOS_SEED";\s*$',
            r'^\s*private static void ClaimChaos\(int document,int seed\)\s*$',
            r'^\s*var dir=Path\.Combine\(Path\.GetTempPath\(\),"GmcSmeta-physical-chaos-consumed"\);\s*$',
            r'^\s*using var stream=new FileStream\(Path\.Combine\(dir,\$"\{db:N\}-\{epoch:N\}-\{document\}\.consumed"\),FileMode\.CreateNew,FileAccess\.Write,FileShare\.None\);\s*$',
        )),
    )
    for path, digest, expressions in checks:
        content = _read_metadata(repo / path, MAX_EVIDENCE, "RUNNER_SOURCE_MISSING")
        need(hashlib.sha256(content).hexdigest() == digest, "RUNNER_SOURCE_SHA_MISMATCH")
        _git(repo, "ls-files", "--error-unmatch", "--", path.as_posix())
        body = content.decode("utf-8-sig")
        for expression in expressions:
            need(len(re.findall(expression, body, re.MULTILINE)) == 1, "FRESH_REVIEWED_DOC27_SOURCE_PIN_REQUIRED")


def _json_evidence(path: Path) -> dict:
    data = json.loads(_read_metadata(path, MAX_METADATA, "EVIDENCE_FILE_MISSING").decode("utf-8-sig"),
                      object_pairs_hook=_unique_pairs)
    need(type(data) is dict, "TWIN_METADATA_REQUIRED")
    return data


def _natural_pins(case: str) -> dict:
    if case == TWIN_CASE:
        return {"evidence": TWIN_FIXED_EVIDENCE, "proof": TWIN_PROOF,
                "bindingStatus": "INSTALLED_TWIN_NATIVE_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED",
                "nativeMarker": "FORGE_NATURAL_TWIN_INSTALLED_J0_PASS|1248|2|39|0|1|1"}
    if case == TRIPLE_CASE:
        need(type(TRIPLE_REVIEWED) is dict, "TWIN_THREE_REVIEWED_PIN_REQUIRED")
        return TRIPLE_REVIEWED
    if case == FIVE_CASE:
        need(type(FIVE_REVIEWED) is dict, "FIVE_REVIEWED_PIN_REQUIRED")
        return FIVE_REVIEWED
    need(case == DIAGNOSTIC_CASE and type(DIAGNOSTIC_REVIEWED) is dict, "DOC27_REVIEWED_PIN_REQUIRED")
    return DIAGNOSTIC_REVIEWED


def _twin_binding(root: Path, top: dict, refs: dict, case: str) -> None:
    """The binding is the exact reviewed proof record, not arbitrary approved:true."""
    identity, native, restore = top["identity"], top["native"], top["restore"]
    pins = _natural_pins(case)
    bound = _json_evidence(root / refs["naturalBinding"]["file"])
    need(bound.get("Status") == pins["bindingStatus"] and
         bound.get("Case") == case and bound.get("Identity") == identity and bound.get("Native") == native and
         bound.get("RuntimeStartupVerified") is False and bound.get("WpfAttempt") is False and
         bound.get("Accepted") is False and bound.get("ExecutionAllowed") is False and
         (case == DIAGNOSTIC_CASE or bound.get("AuthoredFreshSqlExactMatch") is True) and
         bound.get("NativeStructuralAbsenceGuardsPassed") is True and
         bound.get("CanonicalOriginalTables") == 39 and bound.get("RawMetaRevUnchanged") is True and
         bound.get("OriginalAuditCount") == 27657 and bound.get("OriginalAuditMax") == 117193,
         "TWIN_NATIVE_BINDING_MISMATCH")
    need(sha(restore["sourceBackupSha256"], SHA256, "BACKUP_SHA_REQUIRED") == TWIN_BACKUP_SHA and
         sha(bound.get("SourceBackupSha256"), SHA256, "BACKUP_SHA_REQUIRED") == TWIN_BACKUP_SHA and
         sha(bound.get("ApprovedTargetSha256"), SHA256, "EVIDENCE_SHA_REQUIRED") == refs["approvedTarget"]["sha256"].lower() and
         sha(bound.get("OfficialStatusSha256"), SHA256, "EVIDENCE_SHA_REQUIRED") == refs["officialStatus"]["sha256"].lower() and
         bound.get("IndependentProofLog") == refs["nativeJ0"]["file"] and
         sha(bound.get("IndependentProofLogSha256"), SHA256, "EVIDENCE_SHA_REQUIRED") == refs["nativeJ0"]["sha256"].lower() and
         (bound.get("IndependentProofFile"), sha(bound.get("IndependentProofSha256"), SHA256, "EVIDENCE_SHA_REQUIRED")) == pins["proof"],
         "TWIN_NATIVE_EVIDENCE_MISMATCH")
    need(_digest(root / pins["proof"][0], MAX_EVIDENCE, "TWIN_NATIVE_SQL_PROOF_MISSING") == pins["proof"][1],
         "TWIN_NATIVE_EVIDENCE_MISMATCH")
    if case == DIAGNOSTIC_CASE:
        _diagnostic_binding_fields(root, bound, refs)
    else:
        _natural_owner_roots(bound, case)
    official = _json_evidence(root / refs["officialStatus"]["file"])
    need(official.get("Status") == "INSTALLED_NOT_FUNCTIONALLY_ACCEPTED" and official.get("Server") == identity["machine"] and
         official.get("Database") == identity["database"] and guid(official.get("DatabaseGuid"), "DATABASE_GUID_REQUIRED") == identity["databaseGuid"] and
         official.get("Deployment") == identity["deploymentId"] and guid(official.get("Epoch"), "EPOCH_REQUIRED") == identity["epoch"] and
         official.get("OriginalValuesVerifiedBeforeCommit") is True and official.get("ContractVersion") == 1,
         "TWIN_OFFICIAL_STATUS_MISMATCH")
    restored = _json_evidence(root / refs["restore"]["file"])
    need(restored.get("Database") == identity["database"] and guid(restored.get("DatabaseGuid"), "DATABASE_GUID_REQUIRED") == identity["databaseGuid"] and
         sha(restored.get("BackupSha256"), SHA256, "BACKUP_SHA_REQUIRED") == TWIN_BACKUP_SHA and restored.get("RestoreExit") == 0 and
         restored.get("UseReplace") is False, "TWIN_RESTORE_METADATA_MISMATCH")
    native_log = root / refs["nativeJ0"]["file"]
    entry = _read_metadata(native_log, MAX_EVIDENCE, "EVIDENCE_FILE_MISSING").decode("utf-8-sig").splitlines()
    need(pins["nativeMarker"] in entry, "TWIN_NATIVE_J0_PROOF_REQUIRED")
    stamp = datetime.fromtimestamp(native_log.stat().st_mtime, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    need(stamp == native["observedAtUtc"], "TWIN_NATIVE_TIMESTAMP_MISMATCH")


DIAGNOSTIC_OWNER = {"ObjectId":2,"CompanyId":2,"Kind":"kp","SmrMode":"systems","SmrAmount":0,"Vat":22,
                    "Locked":0,"FormBytes":0,"AnnexBytes":0,"StageOf":None,"StageRest":0,"BaseContractId":None,
                    "AgreementId":None,"ObjectArchived":0,"OwnerActs":0,"LinkedChildren":0,"MigrationLinks":0}
DIAGNOSTIC_ELIGIBILITY = {"PhysicalRows":2323,"Systems":154,"TopSystems":154,"StageDerivedSystems":0,
                          "RootRows":848,"IndependentRoots":566,"ConservativeNonworkIndependent":566,
                          "MaterialSummaryCandidateLower":566,"CompleteNumericTextCandidates":565,
                          "AbsentProcurement":1,"RetainedNullFact":565,"MultipleProcurementRows":0,
                          "ShippedRows":0,"MovementRows":0,"ActRows":0,"Strict2500Eligible":False}
DIAGNOSTIC_FEASIBILITY = {"OrdinaryEligible":20,"OrdinaryEligibleGe2500":0,"LargestOrdinaryRows":2323,
                          "LinkedDoc13Rows":2698,"LinkedDoc13Children":5,"Strict2500Claim":False}
DIAGNOSTIC_BASELINE_COUNTS = {"PositionRows":2323,"PositionFields":55752,"PositionColumns":24,
    "FormulaShapes":2323,"FormulaKeys":0,"ProcurementRows":847,"ProcurementFields":14399,
    "ProcurementColumns":17,"CatalogRows":5079,"PriceHistoryRows":10074,"JournalRows":0}
DIAGNOSTIC_BASELINE_SQL = ("native-perf-doc27-hash-baseline.sql",
                           "b2148c3c9d6c27ea827a0cb43b1143a288726ee2ae45942d6b57b2a626570a39")
DIAGNOSTIC_BASELINE_LOG = ("native-perf-doc27-hash-baseline.log",
                           "996471f1d50a45d58bddc04534291d29ba41c9fac3e754d01e0656d069162abd")


DIAGNOSTIC_PRIOR_F = {
    "DatabaseGuid": CONSUMED_F[1], "Status": "INCOMPLETE_DIAGNOSTIC_FAILED_NOT_ACCEPTED",
    "JournalRows": 41, "Accepted": False, "ReplayAllowed": False,
    "TerminalResultSha256": "8E0BD95D3360BA6DE924D460A6ED9FB9B59622208D3B5CB9941A8848B59E44C3",
    "AppExitCode": None, "WrapperExitCode": 2, "AuditRows": 41,
    "ReceiptMembershipAndDigestExact": True,
}


def _diagnostic_binding_fields(root: Path, bound: dict, refs: dict) -> None:
    need(bound.get("Scope") == DIAGNOSTIC_SCOPE and bound.get("Owner") == DIAGNOSTIC_OWNER and
         bound.get("NativeEligibility") == DIAGNOSTIC_ELIGIBILITY and
         bound.get("Natural2500Feasibility") == DIAGNOSTIC_FEASIBILITY,
         "DOC27_EXACT_DIAGNOSTIC_SCOPE_REQUIRED")
    need(all(bound.get(f"PreviousIndependent{x}Consumed") is True for x in "ABCDE") and
         bound.get("PriorFiveFailures") == [
             {"DatabaseGuid": old[1], "Status": "CONSUMED_FAILED_J1_NOT_ACCEPTED", "JournalRows": 1,
              "Accepted": False, "ReplayAllowed": False} for old in (CONSUMED_D, CONSUMED_E)],
         "DOC27_PRIOR_FAILURES_REQUIRED")
    need(bound.get("PreviousIndependentFConsumed") is True and
         bound.get("PriorDoc27Failure") == DIAGNOSTIC_PRIOR_F,
         "DOC27_PRIOR_F_FAILURE_REQUIRED")
    name = refs["baseline"]["file"]
    need(name == "native-perf-doc27-hash-baseline.json" and bound.get("BaselineFile") == name and
         sha(bound.get("BaselineSha256"),SHA256,"DOC27_BASELINE_SHA_REQUIRED") == refs["baseline"]["sha256"].lower(),
         "DOC27_BASELINE_MISMATCH")
    baseline = _json_evidence(root / name)
    identity = bound["Identity"]
    need(baseline.get("Status") == "HASH_ONLY_BASELINE_COMPLETE_NOT_ACCEPTED" and baseline.get("AcceptanceEstablished") is False and
         baseline.get("Database") == identity["database"] and guid(baseline.get("DatabaseGuid"),"DATABASE_GUID_REQUIRED") == identity["databaseGuid"] and
         baseline.get("DeploymentId") == identity["deploymentId"] and guid(baseline.get("Epoch"),"EPOCH_REQUIRED") == identity["epoch"] and
         (baseline.get("DocumentId"),baseline.get("OwnerId"),baseline.get("CompanyId")) == (27,2,2) and
         baseline.get("Counts") == DIAGNOSTIC_BASELINE_COUNTS and baseline.get("ForeignPositionCount") == 18660 and
         baseline.get("ForeignProcurementCount") == 2818 and baseline.get("OriginalAuditCount") == 27657 and
         baseline.get("OriginalAuditMax") == 117193 and baseline.get("LogBytes") == 8116856,
         "DOC27_BASELINE_MISMATCH")
    for kind, expected in (("Sql",DIAGNOSTIC_BASELINE_SQL),("Log",DIAGNOSTIC_BASELINE_LOG)):
        need((baseline.get(kind+"File"),sha(baseline.get(kind+"Sha256"),SHA256,"DOC27_BASELINE_SHA_REQUIRED")) == expected and
             _digest(root / expected[0],MAX_EVIDENCE,"EVIDENCE_FILE_MISSING") == expected[1],
             "DOC27_BASELINE_MISMATCH")
    need((root / DIAGNOSTIC_BASELINE_LOG[0]).stat().st_size == baseline["LogBytes"] and
         sha(bound.get("BaselineLogSha256"),SHA256,"DOC27_BASELINE_SHA_REQUIRED") == DIAGNOSTIC_BASELINE_LOG[1],
         "DOC27_BASELINE_MISMATCH")


def _natural_owner_roots(bound: dict, case: str) -> None:
    twin_owner = {"ObjectId": 10016, "CompanyId": 2, "SmrMode": "sum", "StageRest": 0,
                  "Locked": 0, "Form": "", "AnnexBytes": 0, "StageOf": None, "BaseContractId": None,
                  "AgreementId": None, "ObjectArchived": 0, "OwnerActs": 0}
    if case == FIVE_CASE:
        second_owner = dict(twin_owner, ObjectId=12, Status="kp", SmrAmount=0, Vat=22, Linked=0, Migration=0)
        need(bound.get("Owners") == {"20066": twin_owner, "37": second_owner}, "FIVE_EXACT_OWNERS_REQUIRED")
    else:
        need(bound.get("Owner") == twin_owner, "TWIN_EXACT_OWNER_REQUIRED")
    positions = bound.get("Positions")
    expected = [
        (57957, 32560, 34791, 2, 115059, 69035.4, 10000, "4000000000000000", "40FC173000000000", "40F0DAB666666666", "40C3880000000000", 4587),
        (57973, 32560, 55188, 1, 1716, 858, 500, "3FF0000000000000", "409AD00000000000", "408AD00000000000", "407F400000000000", 4255),
    ]
    if case in (TRIPLE_CASE, FIVE_CASE):
        need(bound.get("PreviousIndependentBConsumed") is True, "TWIN_THREE_PRIOR_B_REQUIRED")
        expected.append((58123, 32559, 685, 2, 6690, 3990, 1300, "4000000000000000",
                         "40BA220000000000", "40AF2C0000000000", "4094500000000000", 4231))
    position_keys = ("Id", "SystemId", "CatalogId", "Quantity", "SalePrice", "PurchasePrice", "WorkCost", "QtySqlIeeeHex", "SaleSqlIeeeHex", "PlanSqlIeeeHex", "WorkCostSqlIeeeHex", "RetainedProcurementId")
    need(type(positions) is list and len(positions) == (5 if case == FIVE_CASE else len(expected)), "TWIN_EXACT_RETAINED_ROOTS_REQUIRED")
    for actual, witness in zip(positions, expected):
        need(type(actual) is dict and tuple(actual.get(key) for key in position_keys) == witness and
             all(key in actual and actual[key] is None for key in ("WorkPrice", "WorkSell", "RetainedCostFact")) and
             actual.get("FormulaEmptyObject") is True and (case != FIVE_CASE or actual.get("DocumentId") == 20066),
             "TWIN_EXACT_RETAINED_ROOTS_REQUIRED")
    if case == FIVE_CASE:
        need(bound.get("PreviousIndependentAConsumed") is True and bound.get("PreviousIndependentCConsumed") is True,
             "FIVE_PRIOR_AC_REQUIRED")
        need(bound.get("PreviousIndependentDConsumed") is True and
             bound.get("PreviousIndependentDTerminal") == CONSUMED_D_TERMINAL,
             "FIVE_PRIOR_D_FAILED_TERMINAL_REQUIRED")
        need(bound.get("AuthoredCompanySourcePath") == RUNNER.as_posix() and
             bound.get("AuthoredCompanyFreshSqlExactMatch") is True, "FIVE_AUTHORED_COMPANY_PROOF_REQUIRED")
        # These two roots deliberately retain NULL SQL amounts and empty
        # formula strings, not the Twin empty-object or explicit zero shape.
        extra = ((15866, 3725, 166, "f8802611ba806887a67e0c5ef109138afa17c315fd1e68026ddeeB5cdbb7d43f"),
                 (15867, 3726, 182, "c255325cb901cf682071b7611073b7ee3a1720a9acD767559f19bfcd70a03271"))
        for actual, (pid, catalog, count, extra_hash) in zip(positions[3:], extra):
            need(type(actual) is dict and actual.get("DocumentId") == 37 and actual.get("Id") == pid and
                 actual.get("SystemId") == 1640 and actual.get("CatalogId") == catalog and actual.get("Quantity") == 1 and
                 actual.get("SalePrice") == 0 and actual.get("QtySqlIeeeHex") == "3FF0000000000000" and
                 actual.get("SaleSqlIeeeHex") == "0000000000000000" and
                 all(key in actual and actual[key] is None for key in ("PurchasePrice", "WorkCost", "WorkPrice", "WorkSell",
                     "PlanSqlIeeeHex", "WorkCostSqlIeeeHex", "RetainedCostFact", "RetainedProcurementId")) and
                 actual.get("FormulaEmptyString") is True and actual.get("FormulaBytes") == 0 and
                 sha(actual.get("FormulaSha256"), SHA256, "FIVE_FORMULA_SHA_REQUIRED") == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" and
                 actual.get("ExtraBytes") == count and sha(actual.get("ExtraSha256"), SHA256, "FIVE_EXTRA_SHA_REQUIRED") == extra_hash.lower(),
                 "FIVE_EXACT_NULL_ROOT_REQUIRED")

def _reviewed_build_log(repo: Path, file: Path) -> None:
    # Existing compact-output parser already recognizes complete terminal build
    # summaries without guessing/echoing raw data. Never choose a build command.
    script = Path(__file__).resolve().parents[1] / "output" / "compact_output.py"
    try:
        result = subprocess.run([sys.executable, "-B", str(script), "summary", "--kind", "build", "--log", str(file),
                                 "--root", str(repo), "--exit-code", "0", "--json"], stdin=subprocess.DEVNULL,
                                capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=30, check=False, shell=False)
        data = json.loads(result.stdout)
    except (OSError, ValueError, subprocess.SubprocessError):
        raise Blocked("BUILD_LOG_NOT_VERIFIED") from None
    need(result.returncode == 0 and type(data) is dict and data.get("status") == "PASS" and
         data.get("exit_code") == 0 and data.get("build_errors") == 0, "BUILD_LOG_NOT_VERIFIED")


def _artifacts(root: Path, evidence: Any, case: str) -> dict:
    keys = {"approvedTarget", "restore", "nativeJ0", "officialStatus", "build"}
    if case in REVIEWED_CASES:
        keys.add("naturalBinding")
    if case == DIAGNOSTIC_CASE:
        keys.add("baseline")
    records = fields(evidence, keys, "EVIDENCE_REQUIRED")
    seen: set[str] = set()
    for kind, raw in records.items():
        ref = fields(raw, {"file", "sha256"}, "EVIDENCE_REQUIRED")
        name = ref["file"]
        # Only the official installer status has this single reviewed nested path.
        allowed_status = case in REVIEWED_CASES and kind == "officialStatus" and name == "runtime-evidence/installation-status.json"
        need(isinstance(name, str) and (allowed_status or SAFE_FILE.fullmatch(name) is not None) and ".." not in name, "EVIDENCE_PATH_UNSAFE")
        need(name.lower() not in seen and name != MANIFEST and not name.lower().endswith("attempt.json"), "EVIDENCE_FILE_REUSE")
        if kind == "approvedTarget":
            need(name == "approved-target.json", "APPROVED_TARGET_REQUIRED")
        seen.add(name.lower())
        expected = sha(ref["sha256"], SHA256, "EVIDENCE_SHA_REQUIRED")
        if case in REVIEWED_CASES and kind != "build":
            need((name, expected) == _natural_pins(case)["evidence"].get(kind), "TWIN_REVIEWED_EVIDENCE_PIN_MISMATCH")
        need(_digest(root / name, MAX_EVIDENCE, "EVIDENCE_FILE_MISSING") == expected, "EVIDENCE_SHA_MISMATCH")
    return records


def _freshness(root: Path, run: Path, identity: dict, native: dict, case: str) -> None:
    need(run.parent == root and RUN_NAME.fullmatch(run.name) is not None and
         uuid.UUID(hex=run.name.removeprefix("forge-run-")).int != 0, "RUN_DIR_OUTSIDE_FIXTURE")
    _no_reparse(run, missing_leaf=True)
    need(not run.exists(), "RUN_DIR_ALREADY_EXISTS")
    # Only fixture's direct entries, not other user folders. Restore/install
    # attempt logs are valid; WPF/lab attempt or terminal proof is consumed.
    for entry in root.iterdir():
        name = entry.name.lower()
        need(not name.startswith("forge-run-") and not (
            ("wpf" in name or "lab" in name or name.startswith("run-") or (case in NATURAL_CASES and "twin" in name)) and "attempt" in name
        ) and name not in {"terminal-evidence.json", "wpf-return-confirmed.json"}, "ATTEMPT_ALREADY_EXISTS")
    # Check exact native role barrier directory used by the existing runner;
    # even a known empty directory is conservative evidence of possible use.
    prefixes = ["pospairPeerWpf-barriers-"]
    if case in NATURAL_CASES:
        # Any prior role claim / profile in this exact GUID's natural or legacy
        # role directory consumes the fixture for this plan; never remove it.
        prefixes += ["forgeNaturalTwinWpf-barriers-", "twinPeerWpf-barriers-",
                     "twinTripleWpf-barriers-", "forgeNaturalPairWpf-barriers-", "forgeNaturalTwinTripleWpf-barriers-", "forgeNaturalFiveWpf-barriers-"]
    for prefix in prefixes:
        barrier = Path.home() / "GMC_S01_Dot_20261225" / (prefix + uuid.UUID(identity["databaseGuid"]).hex)
        need(not barrier.exists() and not barrier.is_symlink(), "NATIVE_ROLE_BARRIER_EXISTS")
    if case == DIAGNOSTIC_CASE:
        marker = Path(tempfile.gettempdir()) / "GmcSmeta-physical-chaos-consumed" / (
            f'{uuid.UUID(identity["databaseGuid"]).hex}-{uuid.UUID(identity["epoch"]).hex}-27.consumed')
        need(not marker.exists() and not marker.is_symlink(), "DOC27_NATIVE_CHAOS_CLAIM_EXISTS")
    stamp = native["observedAtUtc"]
    need(isinstance(stamp, str) and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ", stamp) is not None, "FRESH_J0_TIMESTAMP_REQUIRED")
    try:
        observed = datetime.strptime(stamp, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError:
        raise Blocked("FRESH_J0_TIMESTAMP_REQUIRED") from None
    age = datetime.now(timezone.utc) - observed
    need(timedelta(0) <= age <= FRESH_FOR, "J0_PROOF_STALE")


def _build_source_paths(case: str) -> dict[str, Path]:
    """The one case-owned source hash inventory for plans and draft preparation."""
    if case == DIAGNOSTIC_CASE:
        return {"runnerSha256": DIAGNOSTIC_RUNNER, "physicalRunnerSha256": PHYSICAL_RUNNER,
                "chaosRunnerSha256": CHAOS_RUNNER}
    result = {"runnerSha256": RUNNER}
    if case in NATURAL_CASES:
        result["twinRunnerSha256"] = TWIN_RUNNER
    if case in (TRIPLE_CASE, FIVE_CASE):
        result["tripleRunnerSha256"] = TRIPLE_RUNNER
    if case == FIVE_CASE:
        result.update(fiveRunnerSha256=FIVE_RUNNER, companyRunnerSha256=COMPANY_RUNNER)
    return result


def _validate(repo: Path, manifest: Path, run: Path, exe: Path, case: str) -> str:
    need(case in (CASE, *REVIEWED_CASES), "UNKNOWN_CASE")
    repo = _no_reparse(repo)
    manifest = _file(manifest, MAX_METADATA, "MANIFEST_MISSING")
    need(manifest.name == MANIFEST, "METADATA_ONLY_MANIFEST_REQUIRED")
    root = manifest.parent
    need(root.parent != root and root != Path.home().resolve() and not _is_within(root, repo) and not _is_within(repo, root), "FIXTURE_MUST_BE_EXTERNAL")
    raw = json.loads(_read_metadata(manifest, MAX_METADATA, "MANIFEST_MISSING").decode("utf-8-sig"),
                     object_pairs_hook=_unique_pairs)
    return _validate_metadata(repo, root, run, exe, case, raw, draft_only=False)


def _validate_metadata(repo: Path, root: Path, run: Path, exe: Path, case: str, raw: dict,
                       *, draft_only: bool) -> str:
    top = fields(raw, {"schema", "case", "approval", "identity", "restore", "native", "build", "evidence"}, "MANIFEST_SCHEMA_REQUIRED")
    need(top["schema"] == SCHEMA and top["case"] == case, "MANIFEST_CASE_MISMATCH")
    approval = fields(top["approval"], {"reviewed", "freshDisposableCopy"}, "APPROVAL_REQUIRED")
    need(approval["reviewed"] is (not draft_only) and approval["freshDisposableCopy"] is True, "APPROVED_FRESH_COPY_REQUIRED")
    identity_keys = {"machine", "transport", "integratedWindows", "database", "databaseGuid", "deploymentId", "epoch"}
    identity_keys |= {"documents"} if case == FIVE_CASE else {"documentId", "ownerId", "companyId"} if case == DIAGNOSTIC_CASE else {"documentId", "positions"}
    identity = fields(top["identity"], identity_keys, "IDENTITY_REQUIRED")
    need(identity["machine"] == socket.gethostname() and identity["transport"] in ("localhost", "tcp:localhost,1433") and identity["integratedWindows"] is True, "LOCAL_WINDOWS_IDENTITY_REQUIRED")
    db = identity["database"]
    need(isinstance(db, str) and SAFE_DB.fullmatch(db) is not None and not any(word in db.lower() for word in ("cutover", "office", "prod", "production")), "TEST_DATABASE_REQUIRED")
    identity["databaseGuid"] = guid(identity["databaseGuid"], "DATABASE_GUID_REQUIRED")
    identity["epoch"] = guid(identity["epoch"], "EPOCH_REQUIRED")
    deployment = identity["deploymentId"]
    need(isinstance(deployment, str) and re.fullmatch(r"[0-9a-f]{32}", deployment) is not None and int(deployment, 16) != 0, "DEPLOYMENT_REQUIRED")
    need(db != OLD_DATABASE and identity["databaseGuid"] != OLD_GUID and deployment != OLD_DEPLOYMENT and identity["epoch"] != OLD_EPOCH, "HISTORICAL_FIXTURE_CONSUMED")
    need(db != CONSUMED_TWIN_A_DATABASE and identity["databaseGuid"] != CONSUMED_TWIN_A_GUID and
         deployment != CONSUMED_TWIN_A_DEPLOYMENT and identity["epoch"] != CONSUMED_TWIN_A_EPOCH,
         "CONSUMED_TWIN_A_FIXTURE")
    for old in CONSUMED_BC:
        need(all(current != previous for current, previous in zip((db, identity["databaseGuid"], deployment, identity["epoch"]), old)),
             "CONSUMED_NATURAL_BC_FIXTURE")
    need(all(current != previous for current, previous in zip((db, identity["databaseGuid"], deployment, identity["epoch"]), CONSUMED_D)),
         "CONSUMED_NATURAL_D_FIXTURE")
    need(all(current != previous for current, previous in zip((db, identity["databaseGuid"], deployment, identity["epoch"]), CONSUMED_E)),
         "CONSUMED_NATURAL_E_FIXTURE")
    need(all(current != previous for current, previous in zip((db, identity["databaseGuid"], deployment, identity["epoch"]), CONSUMED_F)),
         "CONSUMED_NATURAL_F_FIXTURE")
    need(all(current != previous for current, previous in zip((db, identity["databaseGuid"], deployment, identity["epoch"]), CONSUMED_G)),
         "CONSUMED_NATURAL_G_FIXTURE")
    need(all(current != previous for current, previous in zip((db, identity["databaseGuid"], deployment, identity["epoch"]), CONSUMED_H)),
         "CONSUMED_NATURAL_H_FIXTURE")
    if case == DIAGNOSTIC_CASE:
        need(db == DIAGNOSTIC_DB and identity["databaseGuid"] == DIAGNOSTIC_GUID, "DOC27_EXACT_FIXTURE_REQUIRED")
        pins = _natural_pins(case)
        need(deployment == pins["deployment"] and identity["epoch"] == pins["epoch"], "DOC27_EXACT_FIXTURE_REQUIRED")
    else:
        need(db != DIAGNOSTIC_DB and identity["databaseGuid"] != DIAGNOSTIC_GUID, "DOC27_FIXTURE_MODE_MISMATCH")
    if case == FIVE_CASE:
        need(db == FIVE_DB and identity["databaseGuid"] == FIVE_GUID, "FIVE_EXACT_FIXTURE_REQUIRED")
        pins = _natural_pins(case)
        need(deployment == pins["deployment"] and identity["epoch"] == pins["epoch"], "FIVE_EXACT_FIXTURE_REQUIRED")
    else:
        need(db != FIVE_DB and identity["databaseGuid"] != FIVE_GUID, "FIVE_FIXTURE_MODE_MISMATCH")
    if case == TRIPLE_CASE:
        need(db == TRIPLE_DB and identity["databaseGuid"] == TRIPLE_GUID, "TWIN_THREE_EXACT_FIXTURE_REQUIRED")
        pins = _natural_pins(case)
        need(deployment == pins["deployment"] and identity["epoch"] == pins["epoch"], "TWIN_THREE_EXACT_FIXTURE_REQUIRED")
    else:
        need(db != TRIPLE_DB and identity["databaseGuid"] != TRIPLE_GUID, "TWIN_THREE_FIXTURE_MODE_MISMATCH")
    document, positions, rows = (20066, [57957, 57973], 1248) if case in NATURAL_CASES else (30072, [71128, 71130], 47)
    if case == TRIPLE_CASE:
        positions.append(58123)
    if case in REVIEWED_CASES:
        need(identity["transport"] == "localhost", "LOCAL_WINDOWS_IDENTITY_REQUIRED")
    if case == FIVE_CASE:
        docs = identity["documents"]
        need(type(docs) is list and len(docs) == 2, "FIVE_EXACT_DOCUMENTS_REQUIRED")
        for actual, expected in zip(docs, FIVE_DOCUMENTS):
            fields(actual, {"documentId", "positions"}, "FIVE_EXACT_DOCUMENTS_REQUIRED")
            need(type(actual["documentId"]) is int and type(actual["positions"]) is list and
                 all(type(x) is int for x in actual["positions"]) and actual == expected, "FIVE_EXACT_DOCUMENTS_REQUIRED")
    elif case == DIAGNOSTIC_CASE:
        need(all(type(identity[k]) is int for k in ("documentId","ownerId","companyId")) and
             (identity["documentId"],identity["ownerId"],identity["companyId"]) == (27,2,2), "DOC27_EXACT_OWNER_REQUIRED")
    else:
        need(type(identity["documentId"]) is int and identity["documentId"] == document and type(identity["positions"]) is list and all(type(x) is int for x in identity["positions"]) and identity["positions"] == positions, "EXACT_SCENARIO_POSITIONS_REQUIRED")
    restore = fields(top["restore"], {"newDatabase", "withReplace", "sourceBackupSha256", "headerOnly", "verifyOnlyWithChecksum"}, "RESTORE_PROOF_REQUIRED")
    need(restore["newDatabase"] is True and restore["withReplace"] is False and restore["headerOnly"] is True and restore["verifyOnlyWithChecksum"] is True, "FRESH_RESTORE_PROOF_REQUIRED")
    sha(restore["sourceBackupSha256"], SHA256, "BACKUP_SHA_REQUIRED")
    native_keys = {"verifiedIdentity", "journalCount", "originalEqual", "runtimeReady", "observedAtUtc"}
    native_keys.add("rowCounts" if case == FIVE_CASE else "rowCount")
    if case == DIAGNOSTIC_CASE:
        native_keys.add("systemCount")
    native = fields(top["native"], native_keys, "NATIVE_J0_PROOF_REQUIRED")
    need(native["verifiedIdentity"] is True and type(native["journalCount"]) is int and native["journalCount"] == 0 and native["originalEqual"] is True and native["runtimeReady"] is True, "NATIVE_J0_PROOF_REQUIRED")
    if case == FIVE_CASE:
        counts = fields(native["rowCounts"], {"20066", "37"}, "FIVE_EXACT_ROW_COUNTS_REQUIRED")
        need(all(type(v) is int for v in counts.values()) and counts == {"20066":1248,"37":616}, "FIVE_EXACT_ROW_COUNTS_REQUIRED")
    elif case == DIAGNOSTIC_CASE:
        need(type(native["rowCount"]) is int and type(native["systemCount"]) is int and
             native["rowCount"] == 2323 and native["systemCount"] == 154, "DOC27_EXACT_NATIVE_SHAPE_REQUIRED")
    else:
        need(type(native["rowCount"]) is int and native["rowCount"] == rows, "NATIVE_J0_PROOF_REQUIRED")
    _freshness(root, run, identity, native, case)
    keys = {"repoSha", "apphostSha256", "managedSha256", *_build_source_paths(case)}
    if case in REVIEWED_CASES:
        keys.add("exitCode")
    build = fields(top["build"], keys, "BUILD_PROOF_REQUIRED")
    refs = _artifacts(root, top["evidence"], case)
    commit = sha(build["repoSha"], SHA1, "BUILD_SOURCE_SHA_REQUIRED")
    _repo_pin(repo, commit)
    main_hash = sha(build["runnerSha256"], SHA256, "RUNNER_SHA_REQUIRED")
    if case == DIAGNOSTIC_CASE:
        _twin_binding(root, top, refs, case)
        _diagnostic_source_pin(repo, main_hash, sha(build["physicalRunnerSha256"], SHA256, "RUNNER_SHA_REQUIRED"),
                               sha(build["chaosRunnerSha256"], SHA256, "RUNNER_SHA_REQUIRED"))
        need(type(build["exitCode"]) is int and build["exitCode"] == 0, "BUILD_LOG_NOT_VERIFIED")
        _reviewed_build_log(repo, root / refs["build"]["file"])
    elif case in NATURAL_CASES:
        _twin_binding(root, top, refs, case)
        twin_hash = sha(build["twinRunnerSha256"], SHA256, "RUNNER_SHA_REQUIRED")
        approved_hash = refs["approvedTarget"]["sha256"].lower()
        if case == FIVE_CASE:
            _five_source_pin(repo, root, identity, main_hash, twin_hash,
                             sha(build["tripleRunnerSha256"], SHA256, "RUNNER_SHA_REQUIRED"),
                             sha(build["fiveRunnerSha256"], SHA256, "RUNNER_SHA_REQUIRED"),
                             sha(build["companyRunnerSha256"], SHA256, "RUNNER_SHA_REQUIRED"), approved_hash)
        elif case == TRIPLE_CASE:
            _triple_source_pin(repo, root, identity, main_hash, twin_hash,
                               sha(build["tripleRunnerSha256"], SHA256, "RUNNER_SHA_REQUIRED"), approved_hash)
        else:
            _twin_source_pin(repo, root, identity, main_hash, twin_hash, approved_hash)
        need(type(build["exitCode"]) is int and build["exitCode"] == 0, "BUILD_LOG_NOT_VERIFIED")
        _reviewed_build_log(repo, root / refs["build"]["file"])
    else:
        _source_pin(repo, identity, main_hash)
    need(exe == repo / EXECUTABLE, "EXECUTABLE_PATH_NOT_ALLOWLISTED")
    need(_digest(exe, MAX_BINARY, "APPHOST_MISSING") == sha(build["apphostSha256"], SHA256, "APPHOST_SHA_REQUIRED"), "APPHOST_SHA_MISMATCH")
    need(_digest(exe.with_suffix(".dll"), MAX_BINARY, "MANAGED_ASSEMBLY_MISSING") == sha(build["managedSha256"], SHA256, "MANAGED_SHA_REQUIRED"), "MANAGED_ASSEMBLY_SHA_MISMATCH")
    _repo_pin(repo, commit)
    return commit


def _pinned_json(path: Path, digest: str, reason: str) -> dict:
    raw = _read_metadata(path, MAX_METADATA, reason)
    need(hashlib.sha256(raw).hexdigest() == sha(digest,SHA256,"EVIDENCE_SHA_REQUIRED"), reason)
    value = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=_unique_pairs)
    need(type(value) is dict, reason)
    return value


def prepare_draft(repo: Path, manifest: Path, run_dir: Path, executable: Path, case: str,
                  build_review: Path, review_sha: str) -> dict:
    """Read-only convenience for an already code-reviewed, fixed fresh fixture.

    Never establishes approval or a build's provenance. The reviewer must
    supply the exact observed build/restore review record, including binary
    hashes and a complete build log. Common plan validation still runs.
    """
    out: dict[str, Any] = {"status":"BLOCKED","executionAllowed":False,"accepted":False,
                           "nativeFreshnessLiveVerified":False,"filesCreated":0,"sqlAccessed":False,
                           "wpfProcessesStarted":0}
    try:
        # Ordinary mode has no code-owned binding from which to safely derive
        # identity and evidence. Do not invent a generic provisioning format.
        need(case in REVIEWED_CASES, "DRAFT_REQUIRES_FIXED_REVIEWED_BINDING")
        repo = _no_reparse(repo)
        manifest = _no_reparse(manifest, missing_leaf=True)
        need(manifest.name == MANIFEST and not manifest.exists() and not manifest.is_symlink(),
             "DRAFT_REQUIRES_NEW_MANIFEST_PATH")
        root = manifest.parent
        need(root.parent != root and root != Path.home().resolve() and not _is_within(root,repo) and not _is_within(repo,root),
             "FIXTURE_MUST_BE_EXTERNAL")
        need(build_review == root / BUILD_REVIEW, "DRAFT_EXACT_BUILD_REVIEW_PATH_REQUIRED")
        review = fields(_pinned_json(build_review,review_sha,"DRAFT_BUILD_REVIEW_HASH_MISMATCH"),
                        {"repoSha","apphostSha256","managedSha256","exitCode","buildLog","restoreReview"},
                        "DRAFT_BUILD_REVIEW_REQUIRED")
        need(type(review["exitCode"]) is int and review["exitCode"] == 0, "BUILD_LOG_NOT_VERIFIED")
        restore = fields(review["restoreReview"],{"newDatabase","withReplace","headerOnly","verifyOnlyWithChecksum"},
                         "DRAFT_EXPLICIT_RESTORE_REVIEW_REQUIRED")
        # No missing header/checksum evidence is inferred from filenames or
        # an exit0 alone. These four review statements are explicit inputs.
        need(restore["newDatabase"] is True and restore["withReplace"] is False and
             restore["headerOnly"] is True and restore["verifyOnlyWithChecksum"] is True,
             "DRAFT_EXPLICIT_RESTORE_REVIEW_REQUIRED")
        log = fields(review["buildLog"],{"file","sha256"},"DRAFT_BUILD_LOG_REQUIRED")
        pins = _natural_pins(case)
        evidence = {k:{"file":name,"sha256":digest} for k,(name,digest) in pins["evidence"].items()}
        binding = evidence["naturalBinding"]
        bound = _pinned_json(root / binding["file"],binding["sha256"],"DRAFT_BINDING_HASH_MISMATCH")
        evidence["build"] = dict(log)
        build = {k:review[k] for k in ("repoSha","apphostSha256","managedSha256","exitCode")}
        _repo_pin(repo,sha(build["repoSha"],SHA1,"BUILD_SOURCE_SHA_REQUIRED"))
        # Derive only source digests. Observed binary hashes and build exit are
        # caller-reviewed evidence, NOT newly manufactured from current files.
        for key,path in _build_source_paths(case).items():
            build[key] = _digest(repo / path,MAX_EVIDENCE,"RUNNER_SOURCE_MISSING")
        raw = {"schema":SCHEMA,"case":case,"approval":{"reviewed":False,"freshDisposableCopy":True},
               "identity":bound["Identity"],"native":bound["Native"],
               "restore":{**restore,"sourceBackupSha256":bound["SourceBackupSha256"]},
               "build":build,"evidence":evidence}
        source = _validate_metadata(repo,root,run_dir,executable,case,raw,draft_only=True)
        # Recheck exact build review after the common validation. Never consume
        # or write the proposed manifest; the reviewer controls the next step.
        _pinned_json(build_review,review_sha,"DRAFT_BUILD_REVIEW_HASH_MISMATCH")
        return {**out,"status":"DRAFT_REVIEW_REQUIRED","repoSha":source,"manifest":raw,
                "reviewRequired":True,"note":"No approval granted. Review and explicitly authorize the final manifest; native J0 and one-shot gates remain mandatory."}
    except Blocked as error:
        return {**out,"reason":str(error)}
    except (OSError,ValueError,UnicodeError,TypeError,RecursionError,KeyError):
        return {**out,"reason":"INVALID_OR_UNREADABLE_METADATA"}


def plan(repo: Path, manifest: Path, run_dir: Path, executable: Path, case: str) -> dict:
    out: dict[str, Any] = {"status": "BLOCKED", "executionAllowed": False, "accepted": False,
                           "nativeFreshnessLiveVerified": False, "sqlAccessed": False,
                           "wpfProcessesStarted": 0, "filesCreated": 0}
    try:
        source = _validate(repo, manifest, run_dir, executable, case)
    except Blocked as error:
        return {**out, "reason": str(error)}
    except (OSError, ValueError, UnicodeError, TypeError, RecursionError, KeyError):
        return {**out, "reason": "INVALID_OR_UNREADABLE_METADATA"}
    roles = ("a", "b")
    mode = MODE
    row_evidence = {"rowCount": 47}
    terminal = "both exit 0 plus distinct PASS WPF_PEER local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4"
    native = "independent terminal J4 exactly two receipts per session, native pair restored"
    extra = []
    if case in NATURAL_CASES:
        out["selector"] = {TWIN_CASE:TWIN_SELECTOR, TRIPLE_CASE:TRIPLE_SELECTOR, FIVE_CASE:FIVE_SELECTOR}[case]
        out["nativeTerminalMarker"] = {TWIN_CASE:"FORGE_NATURAL_TWIN_PAIR", TRIPLE_CASE:"FORGE_NATURAL_TWIN_TRIPLE",
                                       FIVE_CASE:"FORGE_NATURAL_FIVE"}[case]
        out["launcherPreflightRequired"] = True
        out["launcherPreflightStatus"] = "SEPARATE_EXACT_MANIFEST_AND_EXE_PREFLIGHT_REQUIRED_BEFORE_ANY_ATTEMPT"
        row_evidence = {"rowCount": 1248}
        extra.append("actual harmless launcher preflight PASS with this exact metadata manifest and App.Checks apphost SHA before creating any run-attempt marker; separate preflight, no automatic execution")
        extra.append(f'all {out["nativeTerminalMarker"]} terminal markers and independent original39/meta/retained procurement native postflight')
    if case == TRIPLE_CASE:
        roles = ("a", "b", "c")
        terminal = "all three exit 0 and distinct PASS WPF_TRIPLE three_sessions=True peer_commits_before_A_ACK=True local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=6"
        native = "independent terminal J6, audit6 and two receipts per three distinct sessions, native trio restored"
    elif case == FIVE_CASE:
        roles = tuple(r[0] for r in FIVE_ROLES)
        row_evidence = {"documents": FIVE_DOCUMENTS, "rowCounts": {"20066":1248,"37":616}}
        terminal = "all five exit 0 and distinct FORGE_NATURAL_FIVE global role/session markers, exact_native_roots=True both_owners=True own2_each=True J10=True independent_full_native_postflight_required=True"
        native = "independent terminal J10, audit10 and exactly two receipts per five distinct sessions; both document owners and all five native roots restored"
    mapped = {r[0]: {"documentId":r[1], "ownerId":r[2], "positionId":r[3], "field":r[4]} for r in FIVE_ROLES} if case == FIVE_CASE else {}
    if case == DIAGNOSTIC_CASE:
        mode = DIAGNOSTIC_MODE
        roles = ("diagnostic",)
        mapped = {"diagnostic":{"documentId":27,"ownerId":2,"companyId":2}}
        row_evidence = {"rowCount":2323,"systemCount":154,"strict2500":False,"diagnosticOnly":True}
        out.update(selector=DIAGNOSTIC_SELECTOR, selectorValue="1", chaosSeedFlag=DIAGNOSTIC_SEED_FLAG,
                   chaosSeed=DIAGNOSTIC_SEED, diagnosticScope=DIAGNOSTIC_SCOPE,
                   launcherPreflightRequired=True,
                   launcherPreflightStatus="SEPARATE_EXACT_MANIFEST_AND_EXE_PREFLIGHT_REQUIRED_BEFORE_ANY_ATTEMPT")
        terminal = "one independent diagnostic process, exact FORGE_PHYSICAL_CAMPAIGN_IDENTITY and native routed CHAOS_CAMPAIGN seed=27001 document=27; retain complete or failed physical input results"
        native = "independent terminal doc27/native receipt and unchanged foreign/old baseline evidence; no unknown COMMIT replay"
        extra += ["actual harmless launcher preflight PASS with this exact metadata manifest and App.Checks apphost SHA before any attempt",
                  "no strict 2500, no synthetic added rows, no other physical or chaos flags; performance/acceptance not established"]
    return {**out, "status": "READY_FOR_REVIEW", "case": case, "mode": mode, "repoSha": source,
            "roles": [{"role": role, "process": "independent-WPF", "log": f"role-{role}.log",
                       **({"claim": f"{role}-claimed", "profile": f"profile-{role}"} if case in NATURAL_CASES else {}),
                       **mapped.get(role,{})} for role in roles],
            **row_evidence, "perfAcceptance": False, "evidence": "HASHES_MATCH_METADATA_ONLY",
            "mustReview": ["approved-target identity and native J0 via existing SqlRuntimeInstallTarget.RequireIdentity",
                           "review existing restore, checksum, official runtime status and build provenance",
                           "new run-attempt marker atomically before any role; no reset or replay",
                           "existing isolated WPF launcher, fixed mode and explicit allowlisted process environment",
                           terminal, native] + extra,
            "onUnknown": "HOLD_FIXTURE_AND_LOGS_NO_RETRY_OR_CLEANUP"}



class _SafeParser(argparse.ArgumentParser):
    def error(self, message: str) -> None:
        # argparse normally repeats raw unknown flags and values. The user may
        # mistakenly paste a connection string; never return it in plan output.
        raise Blocked("INVALID_CLI_ARGUMENTS")


def main(argv: Sequence[str] | None = None) -> int:
    parser = _SafeParser(description=__doc__)
    parser.add_argument("--repo", required=True, type=Path)
    parser.add_argument("--case", required=True)
    parser.add_argument("--fixture", required=True, type=Path)
    parser.add_argument("--run-dir", required=True, type=Path)
    parser.add_argument("--exe", required=True, type=Path)
    parser.add_argument("--draft-build-review", type=Path,
                        help="read-only manifest draft from exact existing code-reviewed binding and reviewed build record")
    parser.add_argument("--draft-build-sha",
                        help="exact SHA256 of the explicit build/restore review record")
    try:
        args = parser.parse_args(argv)
    except Blocked:
        print(json.dumps({"status": "BLOCKED", "executionAllowed": False,
                          "accepted": False, "reason": "INVALID_CLI_ARGUMENTS"}))
        return 2
    if (args.draft_build_review is None) != (args.draft_build_sha is None):
        result = {"status":"BLOCKED","executionAllowed":False,"accepted":False,
                  "reason":"DRAFT_REQUIRES_EXPLICIT_BUILD_REVIEW_AND_SHA"}
    elif args.draft_build_review is not None:
        result = prepare_draft(args.repo,args.fixture,args.run_dir,args.exe,args.case,
                               args.draft_build_review,args.draft_build_sha)
    else:
        result = plan(args.repo, args.fixture, args.run_dir, args.exe, args.case)
    print(json.dumps(result, ensure_ascii=True, indent=2))
    return 0 if result["status"] in ("READY_FOR_REVIEW","DRAFT_REVIEW_REQUIRED") else 2


if __name__ == "__main__":
    raise SystemExit(main())
