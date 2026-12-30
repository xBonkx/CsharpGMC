"""Fixed, reviewed B acceptance: publish redacted proof or read redacted proof only.

The CLI publisher hashes the one approved fixture's exact artifact files as
opaque bytes. The MCP reader never opens those artifacts or any database/log.
No arbitrary case/status/path, no scenario launch, no acceptance by exit code.
"""
from __future__ import annotations

from dataclasses import dataclass
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import sys

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
# Reuse the installed lab's reviewed physical-path/hash validators, loaded
# from one exact file rather than importing a package from the caller's cwd.
_LAB_PATH = HERE.parent / "lab" / "lab_plan.py"
_LAB_NAME = "_gmc_reviewed_lab_plan_for_evidence"
if _LAB_NAME not in sys.modules:
    _spec = importlib.util.spec_from_file_location(_LAB_NAME, _LAB_PATH)
    lab = importlib.util.module_from_spec(_spec)
    sys.modules[_LAB_NAME] = lab
    try:
        _spec.loader.exec_module(lab)
    except Exception:
        sys.modules.pop(_LAB_NAME, None)
        raise
lab = sys.modules[_LAB_NAME]
if Path(lab.__file__).resolve() != _LAB_PATH.resolve():
    raise ValueError("Unexpected installed laboratory validator origin.")

SCHEMA = "gmc-forge.lab-evidence.v1"
APPROVED_ROOT = Path(r"D:\GMC-dev-index-cache\lab-evidence")
SAFE_ID = re.compile(r"forge-run-[0-9a-f]{32}\Z")
SHA = re.compile(r"[0-9a-f]{40}\Z")
MAX_REDACTED = 8192
MAX_ARTIFACT = lab.MAX_EVIDENCE
RUN = "forge-run-1bb2a4125c9f480e8ae14aa1275701b4"
RUN_C = "forge-run-346d727aa73a4b7c84b1f46802bbab84"

# B's previously published canonical fields are immutable. Reuse shared
# constructor with explicit reviewed case-specific fields, never a generic
# caller-supplied acceptance status.
B_METRICS = (
    ("clients", 2), ("documentRows", 1248), ("exactRoots", 2), ("originalCanonicalTables", 39),
    ("journalApplied", 4), ("distinctSessions", 2), ("receiptsPerSession", 2), ("auditRows", 4),
    ("auditExactNumericBeforeAfter", 4), ("nativeRestored", True), ("metaUnchanged", True),
    ("oldAuditPrefixUnchanged", True), ("retainedProcurementVerified", True),
    ("localBeforeAck", True), ("peerObserved", True), ("ownInverse", True),
    ("preflightAppStarted", False), ("preflightSqlAccessed", False),
)
C_METRICS = (
    ("clients", 3), ("documentRows", 1248), ("exactRoots", 3), ("originalCanonicalTables", 39),
    ("journalApplied", 6), ("distinctSessions", 3), ("receiptsPerSession", 2), ("auditRows", 6),
    ("auditExactNumericBeforeAfter", 6), ("nativeRestored", True), ("metaUnchanged", True),
    ("oldAuditPrefixUnchanged", True), ("retainedProcurementVerified", True),
    ("localBeforeAck", True), ("peerObserved", True), ("ownInverse", True),
    ("peerCommitsBeforeAAck", True),
    ("preflightAppStarted", False), ("preflightSqlAccessed", False),
)
B_BINARY = (
    ("apphost", "5aa2d3b2107b833f3f7352e7f246d5d8920beaae211451bbd66338b32b9ea620"),
    ("managed", "d716ea0aae986f3c05e66bd6503ad3b0d89ff8730104aef1854c77e5ad69bd89"),
)
C_BINARY = (
    ("apphost", "436c475d3f18c4810e631cf0bb56f07d858ece5dfdee905218a9a3e0bf13a7a6"),
    ("managed", "0fcbbcc39b3bae6b6d8aa0bde1824953d52d72b845910f8b2c80be0c128f26de"),
)


@dataclass(frozen=True)
class ReviewedCase:
    workspace: Path
    fixture: Path
    evidence_id: str
    build_sha: str
    accepted_at_sha: str
    artifacts: tuple[tuple[str, str, str], ...]
    case_name: str = "natural-twin-two"
    scope: str = "bounded_two_live_wpf_exact_native_pair_only"
    roles: str = "PASS_BOTH_EXIT_ZERO"
    native_postflight: str = "PASS_INDEPENDENT_J4_AND_EXACT_AUDIT"
    metrics: tuple[tuple[str, int | bool], ...] = B_METRICS
    oracle_review: str = "original_zero_tail_refusal_retained_corrected_exact_four_expected_rows"
    binaries: tuple[tuple[str, str], ...] = B_BINARY


# Owner-reviewed actual evidence, not a generic accepted:true import. The
# earlier zero-tail oracle failure is preserved and independently corrected
# with the exact four expected audit rows; the fixture was never replayed.
REVIEWED_B = ReviewedCase(
    Path(r"D:\GMC-S01-Dot-Cache-20261226\dev-index-3012-integration"),
    Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-twin-pair-fixture-3012b"),
    RUN,
    "9cde3a9c123f2563458f481f555b4cd2286358da",
    "d45e434a9095b62841520fcd11ae1b5a29b06efb",
    (
        ("labManifest", "forge-lab-manifest.json", "446b6e0d89ffd874500b4187e77cc3d350ef6430d12fc720ace1d4acdd0546ac"),
        ("buildLog", "app-checks-build-9cde3a9c.log", "1f50a4bb638e7c6a511c2b1a48d2d80363fd63f2873a088a70d7c719787a38e7"),
        ("preflight", "forge-launcher-preflight-B-9cde3a9c/preflight-result.json", "cefe09ceb58077649988bb49abf9db06b7e131fae4c864297f595c64ce28a034"),
        ("freshGate", RUN + "/native-fresh-launch-gate.log", "2b2502019aafa933d926a8bf40d87584134555b3d2c2cc34d279f59c3647c345"),
        ("attempt", RUN + "/run-attempt.json", "90f6ed3b43c7babe13f2389987e3f53a023467c9738ed5307f3e6918b0b724a2"),
        ("roleProcesses", RUN + "/role-process-results.json", "e0ea48a9c6a869cf74cb96b13a701b10b1c090b5b4f4a025b094da5868967cee"),
        ("roleA", RUN + "/role-a-launch.stdout.log", "eda25a1a0673ed9fc8435f9b60dfaa529ac91609090ce845fe0db7e200c852fb"),
        ("roleB", RUN + "/role-b-launch.stdout.log", "269386f1cdf05edd3f7e7fa94a8e3663ca56a921fa0a23c5a8b1bac5bdcc28b1"),
        ("previousTerminalOracle", RUN + "/native-twin-terminal-j4-proof.sql", "c3b40583f5f5f0e999d5aace799d42c1cf4638958a0d5746c0ac519af9752463"),
        ("previousTerminalFailure", RUN + "/native-twin-terminal-j4-proof.log", "f22e0d6c12ac9579c250a24949f7aa654ed426a327ebedc800fa0c2bce10fbe4"),
        ("terminalProof", RUN + "/native-twin-terminal-j4-proof-v2.sql", "56fd17417648a43de3f684cf5aa2a8fe31e3a928df6291d5f6dd692b1e283f9f"),
        ("terminalResult", RUN + "/native-twin-terminal-j4-proof-v2.log", "aa35ad84d68fc98bf4315d0543cce641dca8fd63c0fe003584f198d7f7d993c7"),
        ("auditDetailProof", RUN + "/native-j4-audit-detail-bools.sql", "a4d604c6cca1875aac0ac1de5ed03089f32e5aa89030081b9d9e47a10036624e"),
        ("auditDetailResult", RUN + "/native-j4-audit-detail-bools.log", "b416621cea8b9b59cfe96b0afff2bf575859fdf69305f2ff3b4a56e58cb8eaf4"),
    ),
)

# Separate accepted C fixture. All three live roles and independent terminal
# J6 proof (including exact six audit rows) were reviewed and pushed. C has
# no prior zero-tail oracle failure; nothing from B is reused or replayed.
REVIEWED_C = ReviewedCase(
    REVIEWED_B.workspace,
    Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-twin-triple-fixture-3012c"),
    RUN_C,
    "183017a9e9a29ddd34f48fe091eaf7a060c6fb88",
    "c9209c24a655bd36a247fd75f47764b9cde59043",
    (
        ("labManifest", "forge-lab-manifest.json", "f6610d4d39a7919d012b24461ab497cbdb1e7919ddf6da434f6a4bbaeae2ff5e"),
        ("buildLog", "app-checks-build-183017a9.log", "5ec0b372472de91601ed06c32e8d00eedf2fd9ba1dd72b89bfa0b7f686fa4792"),
        ("approvedTarget", "approved-target.json", "b3e1445e33282836bd7fc159c878d245e249f0b052eb398737eaf043cfb7adfe"),
        ("restoreProof", "restore-proof.json", "cac65a00d54cdea3c0cdf47a0f792ccbdcd351ef69136dfad1d512f87814a671"),
        ("officialInstall", "runtime-evidence/installation-status.json", "f06bd9573d94ca93cc81d6fa6f3bf81dd640e6bcd9565dd158d4934244bed6b5"),
        ("nativeJ0Proof", "native-twin-installed-j0-proof.sql", "7c31b3ca58a1ff8091b384c606452f56627038ab5b55416d4b326edab32308c0"),
        ("nativeJ0Result", "native-twin-installed-j0-proof.log", "b1cd9fe341cbcd08d38c6409cf65c8416a56070af17d67b95f9ac68cbf967e38"),
        ("nativeJ0Binding", "natural-twin-j0-binding.json", "5f103133bec412d1b8918079f250aca21ca415e484a8ba7e5ca98eae45b1238b"),
        ("preflight", "forge-launcher-preflight-C-183017a9/preflight-result.json", "660274e45785bcb1627550999568e100f8e958ada7e18302932a9027cc82f970"),
        ("attempt", RUN_C + "/run-attempt.json", "44c88ddb05470c4babfdd855792f811a2ff26f7f220ea28d218a4cde0f576c93"),
        ("roleProcesses", RUN_C + "/process-results.json", "883807b903f431ab37a5e7e8c9597dec2d6f71c807f5e602b5822be8297a4518"),
        ("roleA", RUN_C + "/role-a-wrapper.stdout.log", "b346a9ba63b4123c430bcd3426ae1e8f7b3bad5fdb3d9a93a5e5cb6cdbe124ab"),
        ("roleB", RUN_C + "/role-b-wrapper.stdout.log", "3c8db41de0748a69e08296b456cf05e883dc3f92a6bbc5dcaf1fd9f2838dbb15"),
        ("roleC", RUN_C + "/role-c-wrapper.stdout.log", "b9d4bf3ffb8b73b8b338c5ab5f0a8a361af2e96a9592c287592c125d4b4d2fb3"),
        ("terminalBinding", RUN_C + "/terminal-j6-marker-binding.json", "eb43193b1e002084da16c7695fd4c7aab81b7f6c69bb575a61f0129df65f6c35"),
        ("terminalProof", RUN_C + "/native-twin-terminal-j6-proof.sql", "e9955a28f2ed444227b1b6c0e186d6ed18e23436f8e149a3e24f27c85330e340"),
        ("terminalResult", RUN_C + "/native-twin-terminal-j6-proof.log", "d3a4859243672fef2676a76467af68ab18006b7ed8192a25b20b379dec830064"),
    ),
    case_name="natural-twin-three", scope="bounded_three_live_wpf_exact_native_triple_only",
    roles="PASS_ALL_THREE_EXIT_ZERO", native_postflight="PASS_INDEPENDENT_J6_AND_EXACT_AUDIT",
    metrics=C_METRICS, oracle_review="exact_six_expected_audit_rows_no_contiguous_id_assumption",
    binaries=C_BINARY,
)

REVIEWED_CASES = {case.evidence_id: case for case in (REVIEWED_B, REVIEWED_C)}


def canonical(record):
    return (json.dumps(record, sort_keys=True, ensure_ascii=True, separators=(",", ":"), allow_nan=False) + "\n").encode()


def workspace_hash(workspace):
    # Not a path selector; the actual verified workspace must also equal the
    # exact reviewed B workspace. No absolute root is serialized in evidence.
    return hashlib.sha256(os.path.normcase(str(workspace)).encode("utf-8")).hexdigest()


def reviewed_record(case):
    return {
        "schema": SCHEMA, "evidenceId": case.evidence_id, "case": case.case_name,
        "workspaceSha256": workspace_hash(case.workspace), "buildSha": case.build_sha,
        "acceptedAtSha": case.accepted_at_sha,
        "status": "ACCEPTED", "scope": case.scope,
        "plan": "READY_FOR_REVIEW", "preflight": "PREFLIGHT_PASS", "roles": case.roles,
        "nativePostflight": case.native_postflight,
        "executionAllowed": False, "attemptConsumed": True, "replayAllowed": False,
        "performanceAccepted": False, "freshRunClaim": False,
        "metrics": dict(case.metrics),
        "oracleReview": case.oracle_review,
        "artifactSha256": {name: digest for name, _, digest in case.artifacts},
        "binarySha256": dict(case.binaries),
    }


def configured_root(value, *, approved=APPROVED_ROOT):
    # Startup flag is explicit, never a request tool argument. Only the exact
    # approved redacted directory is accessible in production.
    path = Path(value)
    lab.need(path == approved, "EVIDENCE_ROOT_NOT_APPROVED")
    exact = lab._no_reparse(path)
    lab.need(exact.is_dir(), "EVIDENCE_ROOT_REQUIRED")
    return exact


def _check_fixture(case, actual_workspace):
    repo = lab._no_reparse(Path(actual_workspace))
    lab.need(repo == case.workspace and repo.is_dir(), "REVIEWED_WORKSPACE_REQUIRED")
    lab.need(Path(lab._git(repo, "rev-parse", "--show-toplevel")).resolve() == repo, "REVIEWED_WORKSPACE_REQUIRED")
    # The reviewed run build and acceptance decision are distinct immutable
    # commits. Current product changes do not become accepted by this record.
    for commit in (case.build_sha, case.accepted_at_sha):
        lab.need(SHA.fullmatch(commit) is not None, "REVIEWED_COMMIT_REQUIRED")
        lab.need(lab._git(repo, "rev-parse", "--verify", commit + "^{commit}") == commit, "REVIEWED_COMMIT_REQUIRED")
    lab._git(repo, "merge-base", "--is-ancestor", case.build_sha, case.accepted_at_sha)
    fixture = lab._no_reparse(case.fixture)
    lab.need(fixture.is_dir(), "REVIEWED_FIXTURE_REQUIRED")
    for _, rel, expected in case.artifacts:
        p = fixture / rel
        lab.need(lab._is_within(p, fixture) and ".." not in p.parts, "REVIEWED_ARTIFACT_PATH")
        # No raw JSON/log/SQL parsing, no DB transport. Existing laboratory
        # hash validator checks physical path, file identity, size and digest.
        actual = lab._digest(p, MAX_ARTIFACT, "REVIEWED_ARTIFACT_MISSING")
        lab.need(actual == expected, "REVIEWED_ARTIFACT_HASH_MISMATCH")
    return repo


def _manifest_paths(root, evidence_id):
    lab.need(SAFE_ID.fullmatch(evidence_id) is not None, "INVALID_EVIDENCE_ID")
    return root / (evidence_id + ".json"), root / (evidence_id + ".sha256")


def _exact_record(root, case):
    doc, proof = _manifest_paths(root, case.evidence_id)
    raw = lab._read_metadata(doc, MAX_REDACTED, "REDACTED_EVIDENCE_MISSING")
    witness = lab._read_metadata(proof, 65, "REDACTED_PROOF_MISSING")
    digest = hashlib.sha256(raw).hexdigest()
    lab.need(witness == (digest + "\n").encode(), "REDACTED_PROOF_MISMATCH")
    # Exact canonical bytes of fixed reviewed case, not a caller-declared
    # accepted flag. This also rejects extra fields, duplicate keys, altered
    # counts/types, or hidden payload even with a recomputed sidecar.
    lab.need(raw == canonical(reviewed_record(case)), "REDACTED_RECORD_NOT_REVIEWED")
    return digest


def publish(actual_workspace, evidence_root, *, case=REVIEWED_B, approved_root=APPROVED_ROOT):
    """Explicit local publisher. Only create-new files; no overwrite/replay."""
    root = configured_root(evidence_root, approved=approved_root)
    _check_fixture(case, actual_workspace)
    raw = canonical(reviewed_record(case))
    lab.need(len(raw) <= MAX_REDACTED, "REDACTED_EVIDENCE_BUDGET")
    doc, proof = _manifest_paths(root, case.evidence_id)
    digest = hashlib.sha256(raw).hexdigest()
    # Existing immutable proof is reusable only if exact; partial/altered
    # files are never repaired, deleted or overwritten automatically.
    if os.path.lexists(doc) or os.path.lexists(proof):
        _exact_record(root, case)
        return {"status": "ALREADY_PUBLISHED", "evidenceId": case.evidence_id, "manifestSha256": digest,
                "buildSha": case.build_sha, "attemptConsumed": True, "executionAllowed": False}
    for path in (doc, proof):
        lab._no_reparse(path, missing_leaf=True)
    # Race-safe exclusive creation. A crash between files leaves UNKNOWN, not
    # accepted evidence; a later publisher refuses to overwrite either.
    with doc.open("xb") as stream:
        stream.write(raw)
        stream.flush()
        os.fsync(stream.fileno())
    with proof.open("xb") as stream:
        stream.write((digest + "\n").encode())
        stream.flush()
        os.fsync(stream.fileno())
    _exact_record(root, case)
    return {"status": "PUBLISHED", "evidenceId": case.evidence_id, "manifestSha256": digest,
            "buildSha": case.build_sha, "attemptConsumed": True, "executionAllowed": False}


def read_evidence(evidence_root, workspace, verified_head, evidence_id, *,
                  case=None, approved_root=APPROVED_ROOT):
    """MCP's only read path: exact redacted manifest and digest sidecar."""
    def unknown(reason):
        return {"status": "UNKNOWN", "reason": reason, "executionAllowed": False,
                "replayAllowed": False, "acceptedCurrent": False}
    if not isinstance(evidence_id, str) or not SAFE_ID.fullmatch(evidence_id):
        return unknown("INVALID_EVIDENCE_ID")
    selected = REVIEWED_CASES.get(evidence_id) if case is None else case
    if selected is None or evidence_id != selected.evidence_id:
        return unknown("EVIDENCE_ID_NOT_REVIEWED")
    case = selected
    if Path(workspace) != case.workspace:
        return unknown("EVIDENCE_WORKSPACE_MISMATCH")
    if not isinstance(verified_head, str) or not SHA.fullmatch(verified_head):
        return unknown("VERIFIED_HEAD_REQUIRED")
    try:
        root = configured_root(evidence_root, approved=approved_root)
        digest = _exact_record(root, case)
    except lab.Blocked as exc:
        # Fixed reason codes only, no path or raw exceptions.
        return unknown(str(exc))
    except (OSError, ValueError, UnicodeError):
        return unknown("REDACTED_EVIDENCE_UNAVAILABLE")
    record = reviewed_record(case)
    current = verified_head == case.build_sha
    return {**record, "manifestSha256": digest, "verifiedRepoSha": verified_head,
            "proofAge": "EXACT_BUILD" if current else "HISTORICAL",
            "acceptedCurrent": current,
            "integrity": "REDACTED_RECORD_HASH_AND_REVIEWED_FIELDS_VERIFIED",
            "artifactProof": "FIXED_ARTIFACT_HASHES_VERIFIED_AT_PUBLICATION_NOT_REREAD_BY_MCP"}


def main(argv=None):
    cli = lab._SafeParser(description=__doc__, allow_abbrev=False)
    cli.add_argument("action", choices=("publish",))
    cli.add_argument("--repo", required=True)
    cli.add_argument("--evidence-root", required=True)
    cli.add_argument("--evidence-id", choices=tuple(REVIEWED_CASES), default=REVIEWED_B.evidence_id,
                     help="exact reviewed run ID; default preserves original B publisher behavior")
    try:
        opt = cli.parse_args(argv)
        result = publish(opt.repo, opt.evidence_root, case=REVIEWED_CASES[opt.evidence_id])
    except lab.Blocked as exc:
        result = {"status": "UNKNOWN", "reason": str(exc), "executionAllowed": False}
    except (OSError, ValueError, UnicodeError):
        result = {"status": "UNKNOWN", "reason": "PUBLICATION_REFUSED", "executionAllowed": False}
    print(json.dumps(result, separators=(",", ":"), ensure_ascii=True))
    return 0 if result["status"] in {"PUBLISHED", "ALREADY_PUBLISHED"} else 2


if __name__ == "__main__":
    raise SystemExit(main())
