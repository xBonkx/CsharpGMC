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
RUN_D = "forge-run-fda4fb3601f041b7adaeafb18eee21de"
RUN_E = "forge-run-07d6928d554c4644a0d0a1e16e53057b"
RUN_F = "forge-run-d88711b2f261438da4784e5ebb1eb689"
RUN_G = "forge-run-1227d15378634ee89eafb6736af70c02"
RUN_H = "forge-run-6bf06d605efa40ffa0112bc18044d405"
# Physical mixed diagnostic is a distinct negative terminal review, never
# strict >=2500-row performance acceptance.
PHYSICAL_DIAGNOSTIC_CASE = "physical-mixed-chaos-diagnostic"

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
FIVE_NEGATIVE_METRICS = (
    ("clients", 5), ("twinDocumentRows", 1248), ("summaryDocumentRows", 616), ("exactRoots", 5),
    ("initialCanonicalTables", 39), ("journalApplied", 1), ("distinctReceiptSessions", 1),
    ("receiptsPerAppliedSession", 1), ("auditRows", 1), ("otherRootsExact", 4),
    ("nativeRestored", False), ("metaUnchanged", True), ("oldAuditPrefixUnchanged", True),
    ("ownersFormulaAndExtraWitnessesExact", True), ("ownInverse", False), ("fiveRolesReady", 5),
    ("fiveRoleExitFailures", 5), ("roleTimeouts", 0), ("globalPendingMarkers", 0),
    ("globalForwardMarkers", 0), ("globalInverseMarkers", 0),
    ("preflightAppStarted", False), ("preflightSqlAccessed", False),
)
D_BINARY = (
    ("apphost", "a22e529ba29626ff48be0a7042a59faef60bb359e66da11809e9c811e5d3fa9b"),
    ("managed", "573bd22eb637e2424bf3c6061c60cc70b96bf4972d0b629f90ead86b28178a4d"),
)
E_BINARY = (
    ("apphost", "bc35a896a1079d1cb9bc23f29ccf6d6358f77db81a176d8153c532073361cae3"),
    ("managed", "6706ee56c2a343892ff205222c536d9397fcb093b403ab3cb23d310c015cedb4"),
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
    metrics: tuple[tuple[str, int | bool | None], ...] = B_METRICS
    oracle_review: str = "original_zero_tail_refusal_retained_corrected_exact_four_expected_rows"
    binaries: tuple[tuple[str, str], ...] = B_BINARY
    status: str = "ACCEPTED"
    diagnostic: tuple[tuple[str, str | bool], ...] = ()
    plan_status: str = "READY_FOR_REVIEW"
    preflight_status: str = "PREFLIGHT_PASS"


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

# Independent consumed D/E fixtures. Both are explicit negative evidence,
# not successful J10 acceptance. Exact J1 persisted after the failed run;
# no replay and no inference about the unobserved per-cell display text.
REVIEWED_D = ReviewedCase(
    REVIEWED_B.workspace,
    Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-five-fixture-3112d"),
    RUN_D,
    "8322721595c96ade77a6f13b982e9ec4e694c513",
    "750d9ba530dbd21d772382a128f6113b7b1e5da6",
    (
        ("labManifest", "forge-lab-manifest.json", "b2175119ce5d1ba4c0dd6c40512253b50da229b1478e544fac9771ce955e9ab3"),
        ("buildLog", "app-checks-build-83227215.log", "da8dd09ad7bc4ee0e6c14265b8001cf1c4d897c08264b94cd2b1f768f6b5ac09"),
        ("preflight", "forge-launcher-preflight-D-83227215/preflight-result.json", "108bdcf9a77b56626aa4e258a83a24114655213b51de82da6075942ec321581e"),
        ("nativeJ0Result", "native-five-installed-j0-proof.log", "ab34253d16bc9d3553d82c52a03b2a05be2ea8eac53c592156440b62e1630948"),
        ("nativeJ0Binding", "natural-five-j0-binding.json", "91d305155fe8d102ed47c84fbfc96ad5c3c08de5fd3fa74893aa663f13ba2712"),
        ("outerAttempt", "forge-lab-attempt.json", "41b35402341127a7116086fe470fbb2e37b8eedff4a1ae1b1bee5366e017eb3d"),
        ("attempt", RUN_D + "/run-attempt.json", "c08102099ea6c2e102abed67e20fa1b792c158da8db3540a1171f28d21bf0a9c"),
        ("roleProcesses", RUN_D + "/process-results.json", "3acc1c762edaf957003ff54a744f5036e7d5dc251adfb962af84363fa8641e48"),
        ("roleA", RUN_D + "/role-a-wrapper.stdout.log", "b0d0647decad8a5a4d3fe0113e32c26ea9075fcdfd145e49ab5e1d2602ae151b"),
        ("roleB", RUN_D + "/role-b-wrapper.stdout.log", "5cfbe4b690708b8cb99c1ab50357fd4ba6524d4d9589ef56aa834a32ded4386f"),
        ("roleC", RUN_D + "/role-c-wrapper.stdout.log", "75e3668e3a88f55c6d57c80e31699a6369a23c1264bd6863d89de95b6308cc22"),
        ("roleD", RUN_D + "/role-d-wrapper.stdout.log", "efaaab715577f9c8701a8bb0ac09ab322ab5e3b80cb7a2914451860f11d1ee4a"),
        ("roleE", RUN_D + "/role-e-wrapper.stdout.log", "8b7db5dcb800030d72b9a233d5118fd44a1ff15ba22745b912add3cdee41a83c"),
        ("nativeFailureProof", RUN_D + "/native-five-failure-diagnosis.sql", "afa96f85183269f934485896ecba0dc48ebad581b1cc31f35dc9e81330dfcf6c"),
        ("nativeFailureResult", RUN_D + "/native-five-failure-diagnosis.log", "5812f0b43df0fb96582a27a5023f23b0dc0f80c555c54e2f454926fa2e780cb7"),
    ),
    case_name="natural-five", scope="bounded_five_live_wpf_attempt_j1_not_accepted",
    roles="FAIL_ALL_FIVE_EXIT_ONE", native_postflight="J1_EXACT_ONE_APPLIED_RECEIPT_NOT_RESTORED",
    metrics=FIVE_NEGATIVE_METRICS, oracle_review="held_predicate_failed_harness_unwind_race_identified_primary_cause_not_proven",
    binaries=D_BINARY, status="FAILED_NOT_ACCEPTED",
    diagnostic=(("heldPredicate", "combined_failure_components_unobserved"),
                ("harnessFailureOrderingRiskIdentified", True), ("actualCellTextObserved", False),
                ("productBugEstablished", False)),
)

REVIEWED_E = ReviewedCase(
    REVIEWED_B.workspace,
    Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-five-fixture-3112e"),
    RUN_E,
    "c2d73a17cd82ee2877b9ac163f27e4518cadbc52",
    "b03a5779176c709bad8e3bc717b6b9d617c2db8b",
    (
        ("labManifest", "forge-lab-manifest.json", "bea13c4bc203f6704dbb9399d12fd84a352673254c75a9e606f35e3da9be1922"),
        ("buildLog", "app-checks-build-c2d73a17.log", "6df1fabb91e265d0cd3272d1c13caf165d48aa6401e30f4ac5852331a8f47040"),
        ("preflight", "forge-launcher-preflight-E-c2d73a17/preflight-result.json", "a53f60b52884347dd491a07f2f71892534955cb820289fd428aa231067145c28"),
        ("nativeJ0Result", "native-five-installed-j0-proof.log", "ab34253d16bc9d3553d82c52a03b2a05be2ea8eac53c592156440b62e1630948"),
        ("nativeJ0Binding", "natural-five-j0-binding.json", "d6e4bbe820eb8cea4886bfd69d5cdef22bc0e096de0386ccaeee61007b5cf484"),
        ("outerAttempt", "forge-lab-attempt.json", "55d1119bdefc6c9a4f2b22f1613b1be6eb773f6ec581937b4bef415cad6b85b1"),
        ("attempt", RUN_E + "/run-attempt.json", "7fa719f427ad15e4b3aa698f43fa38c824287abd03f4e5431b9a92863544fccc"),
        ("roleProcesses", RUN_E + "/process-results.json", "31245a825bf50ce3ef6ce341a9a5e4a2266e6c1fa50705ba6c2e79c1b703bc89"),
        ("roleA", RUN_E + "/role-a-wrapper.stdout.log", "825de2b404ceeaa18bca1bf0544b90ad59ea1c6afed042e3776a33bdc23e601b"),
        ("roleB", RUN_E + "/role-b-wrapper.stdout.log", "8d4afae6469d043ff6b9440adb42da0926e1e7cfdd2550bcf672adec554665ca"),
        ("roleC", RUN_E + "/role-c-wrapper.stdout.log", "b2b806f69404d8c19e881b1dfb78a3b7bafd22731f2f1ad00760b73548534f03"),
        ("roleD", RUN_E + "/role-d-wrapper.stdout.log", "0754517736b722b38eb02726ab9e6c721fdc4bf0a683223b8e54548ebc314b2f"),
        ("roleE", RUN_E + "/role-e-wrapper.stdout.log", "c1d714d9203a42b7de12033808ab993b658478d6f70f8909b96a6ce0a5a4d67a"),
        ("nativeFailureProof", RUN_E + "/native-five-failure-diagnosis.sql", "760387b3b6c43e91bbde0fc312db915f53d5b5e0300b84320afcd5c3d2bed2e2"),
        ("nativeFailureResult", RUN_E + "/native-five-failure-diagnosis.log", "945eb519546d2f4eaf100f6787a7e65a4cc9724e137876e5fe1f7c96bededc86"),
    ),
    case_name="natural-five", scope="bounded_five_live_wpf_diagnostic_retest_j1_not_accepted",
    roles="FAIL_ALL_FIVE_EXIT_ONE", native_postflight="J1_EXACT_ONE_APPLIED_RECEIPT_NOT_RESTORED",
    metrics=FIVE_NEGATIVE_METRICS,
    oracle_review="source_test_oracle_toggle_off_expected_dash_contradiction_actual_cell_text_unobserved",
    binaries=E_BINARY, status="FAILED_NOT_ACCEPTED",
    diagnostic=(("observedBlocked", True), ("observedPending", True), ("observedExact", False),
                ("observedRowAUnit", False), ("actualCellTextObserved", False),
                ("unobservedComponents", "UNKNOWN"), ("productBugEstablished", False)),
)

# Consumed F single-client generic chaos failed, not strict performance or
# functional acceptance. Independent terminal readback bound all 41 receipts;
# formulas and per-operation audit attribution remain unclassified. Wrapper
# exit 2 and own process absence are observed; app exit is still unknown.
REVIEWED_F = ReviewedCase(
    REVIEWED_B.workspace,
    Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-perf2500-fixture-3112f"),
    RUN_F,
    "c5364fe174e2cf04016fe28f891c403e8fcdd603",
    "520f8227a7f25acb894a7d2549a11b5f7cc2ccee",
    (
        ("labManifest", "forge-lab-manifest.json", "f5cdf0b8062069a6884c1a812cc5168e5ea59dbfe9ebbbf0671f32472aeae905"),
        ("buildLog", "app-checks-build-c5364fe1.log", "37232a981ac8943d662fbc421baf55ef0f50cda3c27ef56c4bec0ba35e93a6e5"),
        ("approvedTarget", "approved-target.json", "e73bd4f05b54eb528525eff0fce3b51bf4efacf2f00dee56f59b5de4d500e655"),
        ("restoreProof", "restore-proof.json", "2a213f64d3562c4b4e00c1951f82c4d263e924c7d0ee1153a94d49ae08db1e64"),
        ("officialInstall", "runtime-evidence/installation-status.json", "ef02f8499df0d50f692391e383513edcf9448cbcd10852b6fd0e568984787b5e"),
        ("nativeJ0Result", "native-perf-doc27-installed-j0-proof.log", "e41ea51ae4bbd8e7c8b0cb707bf8e382e3cfa41c5f3573854367cbf8238e02e5"),
        ("nativeJ0Binding", "natural-doc27-j0-binding.json", "8eaccc255b3a918ac108d0eebcdcb07a1e1a81d6dab835780368da5933329f9d"),
        ("baselineManifest", "native-perf-doc27-hash-baseline.json", "2aefa303767a53ade27a43ae7ebe588501f5a33c95f50496b79d474debd5fec7"),
        ("baselineProof", "native-perf-doc27-hash-baseline.sql", "59fe75d6e676512b8bfaffa3e649d53916254859ed5d2a571f56d02de4e82262"),
        ("baselineResult", "native-perf-doc27-hash-baseline.log", "996471f1d50a45d58bddc04534291d29ba41c9fac3e754d01e0656d069162abd"),
        ("plan", "forge-plan-result.json", "7ec2b542d4e6bd24484befc51c84d3067adfe74c00567533d78dabe3da5ba35c"),
        ("preflight", "forge-launcher-preflight-F-d88711b2/preflight-result.json", "eafb7f17834f3bf5eea19b0cfafd803903e27913e3e4e5a075c18abcf830b95c"),
        ("freshGate", "native-perf-doc27-launch-gate.log", "e41ea51ae4bbd8e7c8b0cb707bf8e382e3cfa41c5f3573854367cbf8238e02e5"),
        ("outerAttempt", "forge-lab-attempt.json", "599b76fafd10be2a13d3e92990ae97ca5efb11056b43cdbeb30ae19f11a48519"),
        ("attempt", RUN_F + "/run-attempt.json", "728df1f6ad0828af516198b28e8bbcd0c77e51b3b3e10d5fff969e181a314bcd"),
        ("processResult", RUN_F + "/observed-wrapper-result.json", "ec7e8c82dda553596ad71836db703e11007352fb6ad72bfb7a67b024252884c6"),
        ("ownProcessAbsence", RUN_F + "/own-process-absence.json", "a2da592d6948bc451750b73a235dab4cd716cbf6dc3b8317aba92b39a67e5c22"),
        ("physicalLog", RUN_F + "/role-diagnostic.log", "ad2ba6cc427cb5a3214f5d69ae0b72b2851bc009abbc181f1885153116bcb688"),
        ("observedReport", RUN_F + "/forge-perf-observed-report.json", "2a1a852bf904af953c94c7e704cbc70ae433c4226ccaa5c32f08c4455c5c0363"),
        ("nativeComparator", "native_perf_doc27_compare.py", "438d9cb669bce581a69f0eaa9efa8b3f330fd99fddaa9887647d01575fe3d6a5"),
        ("nativeTerminalProof", "native-perf-doc27-terminal-observation.sql", "b3f717e244b251afcd97ea282cd3d3cabe351ddbd3976e20be4680a3d36efed3"),
        ("nativeTerminalLog", "native-perf-doc27-terminal-observation.log", "b6a89c2bd81de8872f7d83f0412024bcf8686134a8e489823c26e4aac2e331f7"),
        ("nativeTerminalResult", "native-perf-doc27-terminal-result.json", "8e0bd95d3360ba6de924d460a6ed9fb9b59622208d3b5cb9941a8848b59e44c3"),
    ),
    case_name=PHYSICAL_DIAGNOSTIC_CASE,
    scope="bounded_single_live_wpf_generic_mixed_failed_j41_not_accepted",
    roles="WRAPPER_FAILED_APP_EXIT_UNKNOWN",
    native_postflight="INDEPENDENT_TERMINAL_NATIVE_READBACK",
    metrics=(
        ("clients", 1), ("documentRows", 2323), ("systems", 154), ("chaosSeed", 27001),
        ("attemptedSlots", 114), ("verifiedMarkerSlots", 41), ("editorRefusals", 73),
        ("markerSessions", 1), ("journalApplied", 41), ("distinctReceiptSessions", 1),
        ("receiptBindingsExact", 41), ("receiptAcksExact", 41), ("receiptMembershipAndDigestExact", True),
        ("unmatchedNativeReceipts", 0), ("duplicateReceiptBindings", 0),
        ("auditRows", 41), ("auditRowsInMatchedPositionScope", 41), ("perOperationAuditAttributionEstablished", False),
        ("originalCanonicalTables", 39), ("changedCanonicalTables", 2), ("changedPositionRows", 41),
        ("changedPositionFields", 49), ("unclassifiedFormulaChanges", 2), ("newCatalogRows", 6),
        ("newCatalogRowsBoundByExactIdentityDelta", 6), ("unexpectedTableChanges", 0),
        ("addedPositionRows", 0), ("removedPositionRows", 0), ("changedProcurementRows", 0),
        ("newPriceHistoryRows", 0), ("oldCatalogRowsChanged", 0), ("foreignPositionsEqual", True),
        ("foreignProcurementEqual", True), ("metaUnchanged", True), ("oldAuditPrefixUnchanged", True),
        ("fullComparatorInvoked", False), ("autoUndo", False), ("nativeRestored", False),
        ("independentSqlExitCode", 0), ("wrapperExitCode", 2), ("wrapperExitObserved", True),
        ("appExitCode", None), ("appExitObserved", False), ("ownProcessAbsentVerified", True),
        ("nativeTerminalObserved", True), ("strictScope", False), ("fullAcceptance", False),
        ("preflightAppStarted", False), ("preflightSqlAccessed", False),
    ),
    oracle_review="exact_native_receipts_scope_only_two_formula_deltas_and_per_operation_audit_unclassified",
    binaries=(
        ("apphost", "c5f2133af38101b6d277b956a31ffc5fdc93ea0b4f62e3912a9f83d9a8c25292"),
        ("managed", "eaf4c4941c31ff3187e316cc4de98f5f16c47657887f54bd9d3985d830d860a6"),
    ),
    status="FAILED_NOT_ACCEPTED",
    diagnostic=(("mode", "GENERIC_MIXED_DIAGNOSTIC"), ("finishMarker", "CHAOS_FINISH_FAIL"),
                ("terminalType", "WRAPPER_FAILED_APP_EXIT_UNKNOWN"),
                ("nativeVerdict", "INCOMPLETE_DIAGNOSTIC_FAILED_NOT_ACCEPTED"),
                ("wrapperReason", "F_ONE_SHOT_MARKER_OR_RUN_FAILED"),
                ("changedTables", "CATALOG_AND_POSITIONS"),
                ("productBugEstablished", False), ("latencyAcceptance", False)),
)


# Consumed G generic mixed diagnostic: logical campaign FAIL, independent
# J41 receipt scope confirmed. Wrapper timeout and later direct app handle
# exit are separate observations, not a natural exit or complete acceptance.
REVIEWED_G = ReviewedCase(
    REVIEWED_B.workspace,
    Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-doc27-diagnostic-fixture-3112g"),
    RUN_G,
    "acec5aeb97bbbed4e8d57d28dc2f26553b47eca8",
    "064de444a1ee20fc3e7deb97f5a7ace42cef3113",
    (
        ("labManifest", "forge-lab-manifest.json", "6f7bc4406fe9feec47adaaeb182c87672e6c478ce6dcb80b3f847632f47b5256"),
        ("buildLog", "app-checks-build-acec5aeb.log", "99b57f524164c783cc18b11befb819022d011fd9b8db395a0db8e129d8d5c923"),
        ("buildReview", "forge-build-review.json", "112f84545361dbddb30729674505249eeed5de08bfaf45a0959750550011b181"),
        ("approvedTarget", "approved-target.json", "d9240d6867a0a9f5f6157a5e84583e72da84b1111dd5c17a72f7f366bb63b060"),
        ("restoreProof", "restore-proof.json", "a86c797c5b22da0844ea80b0fc84f694a96bbf8ff0a1d17ac2f6adb1e863618b"),
        ("officialInstall", "runtime-evidence/installation-status.json", "7a75612b8f440018349acf0872898c7ff865534979a1fea4f2407631e6e45e7e"),
        ("nativeJ0Result", "native-perf-doc27-installed-j0-proof.log", "5d6faf1e8662e86ee39af68916c7a39735171bf9694e5b438d81f62cd1c0a279"),
        ("nativeJ0Binding", "natural-doc27-j0-binding.json", "73e1c87aee679f40c711211df5134e273729a9c7624f3b56298a3f4cb8ea1f08"),
        ("baselineManifest", "native-perf-doc27-hash-baseline.json", "8679fd2319e6e873de2d585e9d66c4b6e5bc1182084a0c9c2f94c883a742730f"),
        ("baselineProof", "native-perf-doc27-hash-baseline.sql", "b2148c3c9d6c27ea827a0cb43b1143a288726ee2ae45942d6b57b2a626570a39"),
        ("baselineResult", "native-perf-doc27-hash-baseline.log", "996471f1d50a45d58bddc04534291d29ba41c9fac3e754d01e0656d069162abd"),
        ("plan", "forge-plan-result.json", "edb1470dd57a6ca41a7d876b540d76821fad758f7aba012950c69874198cf300"),
        ("preflight", "forge-launcher-preflight-G-1227d153/preflight-result.json", "b90eaa17803c4a2f4ab985e2f704582de4b6601bd66e2253559f45b3816fc64f"),
        ("freshGate", "native-perf-doc27-launch-gate.log", "5d6faf1e8662e86ee39af68916c7a39735171bf9694e5b438d81f62cd1c0a279"),
        ("outerAttempt", "forge-lab-attempt.json", "489883d76f0cc2e770d3860b8d212742809bd28f9555617d9d874ed172750517"),
        ("attempt", RUN_G + "/run-attempt.json", "48d9985ece66d42ea12cdc92cb69f1e38c72c847c81e69d7bd706736548cd0c8"),
        ("processResult", "g-coordinator-wrapper-result.json", "528a90d58b8ea11d0eb2173ae5c3120b1ee89fc31547df75d72676e54974dc2d"),
        ("timeoutResult", RUN_G + "/run-result.json", "4202a0fc350325f0405a5fec1b60964ce0f8fc13e7b41a803dfabf3f7c7c4109"),
        ("directTerminationResult", "g-app-exit-observation-bound-1227d153.json", "e8267d5dae1eb95c51b9401e3665b464a7594522782c105bfd47f896c459cbcb"),
        ("ownProcessAbsence", "native-perf-doc27-terminal-process-absence.json", "bb1adb03faf032de2a68f45c81ecbcf260d1d2235ea96aef3c7f41d0341b5d11"),
        ("physicalLog", RUN_G + "/role-diagnostic.log", "f0fa290f01ca9d21bf6b89623093becdec032b92be4c4d87cca9e0aa62b044f2"),
        ("observedReport", RUN_G + "/forge-perf-observed-report.json", "c6b934b08e8c6bab7d6e2a0fabfd321f78b0fcfec41132c49967a08a9f6c9ddf"),
        ("nativeComparator", "native_perf_doc27_incomplete_compare.py", "274e8bb86c9a7612bfbc189022fea581fedcad2bbfbe3def2214ed7966ac22b8"),
        ("strictParser", "native_perf_doc27_compare.py", "fedbd6bf446e95643e2188516b214708a4685e56ced65690a522a68488b93670"),
        ("nativeTerminalProof", "native-perf-doc27-terminal-observation.sql", "52297881531799ceed29bd27585bf8ea4462cdf402ad4d1ab2f224df7da0fc8e"),
        ("nativeTerminalLog", "native-perf-doc27-terminal-observation.log", "a0b656ad2eadebf64ca34b1d9d913b9a01301a46489c65e1b5b3d26d6f486937"),
        ("nativeTerminalResult", "native-perf-doc27-terminal-result.json", "ae58efbbc6f7b243ad02e002ac1c8486f4cc22522dd2d060ab4889fc23ad6aa2"),
        ("physicalTrace", RUN_G + "/trace-diagnostic/input-performance-e360c98d69704b3f8a07a255e8b5e4ec-0.csv", "6b2b243d66e4bad7ee2c44462df4910f4db35341e8f82a201fa26b4053204894"),
    ),
    case_name=PHYSICAL_DIAGNOSTIC_CASE,
    scope="bounded_single_live_wpf_generic_mixed_failed_j41_not_accepted",
    roles="WRAPPER_TIMEOUT_DIRECT_TERMINATION_OBSERVED",
    native_postflight="INDEPENDENT_TERMINAL_NATIVE_READBACK",
    metrics=(
        ("clients", 1), ("documentRows", 2323), ("systems", 154), ("chaosSeed", 27001),
        ("attemptedSlots", 114), ("verifiedMarkerSlots", 41), ("editorRefusals", 73),
        ("markerSessions", 1), ("journalApplied", 41), ("distinctReceiptSessions", 1),
        ("receiptBindingsExact", 41), ("receiptAcksExact", 41), ("receiptMembershipAndDigestExact", True),
        ("unmatchedNativeReceipts", 0), ("duplicateReceiptBindings", 0),
        ("auditRows", 41), ("auditRowsInMatchedPositionScope", 41), ("perOperationAuditAttributionEstablished", False),
        ("originalCanonicalTables", 39), ("changedCanonicalTables", 2), ("changedPositionRows", 41),
        ("changedPositionFields", 49), ("unclassifiedFormulaChanges", 2), ("semanticFormulaKeyDelta", 0),
        ("wholeFormulaReceiptTargets", 32), ("newCatalogRows", 6),
        ("newCatalogRowsBoundByExactIdentityDelta", 6), ("unexpectedTableChanges", 0),
        ("addedPositionRows", 0), ("removedPositionRows", 0), ("changedProcurementRows", 0),
        ("priceHistoryRows", 10074), ("newPriceHistoryRows", 0), ("oldPriceHistoryRowsChanged", 0),
        ("oldCatalogRowsChanged", 0), ("foreignPositionsEqual", True), ("foreignProcurementEqual", True),
        ("metaUnchanged", True), ("oldAuditPrefixUnchanged", True),
        ("fullComparatorInvoked", False), ("autoUndo", False), ("nativeRestored", False),
        ("independentSqlExitCode", 0), ("wrapperExitCode", 124), ("wrapperExitObserved", True),
        ("wrapperTimeoutObserved", True), ("appExitCode", 1), ("appExitObserved", True),
        ("appDirectTerminationObserved", True), ("appExitAfterWrapperTimeout", True),
        ("appNaturalExitObserved", False), ("launcherAppExitObserved", False), ("launcherAppExitCode", None),
        ("wrapperProcessAbsentVerified", True), ("appProcessAbsentVerified", True),
        ("ownProcessAbsentVerified", True), ("nativeTerminalObserved", True),
        ("strictScope", False), ("fullAcceptance", False),
        ("preflightAppStarted", False), ("preflightSqlAccessed", False),
    ),
    oracle_review="exact_native_receipts_scope_only_two_raw_formula_deltas_zero_semantic_key_delta_per_operation_audit_unclassified",
    binaries=(
        ("apphost", "7ac139590eec39032cf55243dc80fe7322478588e9139a16e2bd6786edf50314"),
        ("managed", "ea34c7ed23ee4d92e9984197d40a9c945e96411e0fc2d057577e2775b4252166"),
    ),
    status="FAILED_NOT_ACCEPTED",
    diagnostic=(("mode", "GENERIC_MIXED_DIAGNOSTIC"), ("finishMarker", "CHAOS_FINISH_FAIL"),
                ("terminalType", "WRAPPER_TIMEOUT_DIRECT_TERMINATION_OBSERVED"),
                ("nativeVerdict", "INCOMPLETE_DIAGNOSTIC_FAILED_NOT_ACCEPTED"),
                ("wrapperReason", "G_ONE_SHOT_MARKER_OR_RUN_FAILED"),
                ("launcherResult", "LAUNCHER_TIMEOUT_APP_RESULT_UNKNOWN"),
                ("editorRefusalKind", "BEGINNING_EDIT_CANCELED"),
                ("changedTables", "CATALOG_AND_POSITIONS"),
                ("productBugEstablished", False), ("latencyAcceptance", False)),
)


# H uses the same accepted native triple contract as C. Product build and
# isolated tooling checkout were independently verified and are distinct.
# Two preceding pre-attempt refusals started no WPF and consumed nothing;
# the final one-command run was the only consumed attempt and passed J6.
REVIEWED_H = ReviewedCase(
    REVIEWED_B.workspace,
    Path(r"D:\GMC-S01-Dot-Cache-20261226\forge-triple-onecommand-fixture-3112h"),
    RUN_H,
    "5659a8479f479a83e6d163062a9484d73f5f1edc",
    "a9b807152c0ecaa9670ca541dd21bd3752cef612",
    (
        ("labManifest", "forge-lab-manifest.json", "fc0025d53963ba34fd5bb6a5b35d99f2a6081e7cd91b3d9b4154249b84b1536d"),
        ("buildLog", "app-checks-build-5659a847.log", "b2c89ad684311d6c455a321e0d606ad7a04928a85683f43f90e64ec7e054413c"),
        ("buildReview", "forge-build-review.json", "c3386574d986dedd8a3a1c8a18caa191e55724f62cf5654ed84042bf10896cbf"),
        ("approvedTarget", "approved-target.json", "772fbd1af08cff45166eaced04697de69dd951e7f2c27dea2ca1d238809a0ded"),
        ("restoreProof", "restore-proof.json", "faf786ec76132de05d8c79236a446b0319f4f66d3a91f8bbc9617935a2a0cd15"),
        ("officialInstall", "runtime-evidence/installation-status.json", "1cba400b099943ace1f462f9ca4385a9183989b0eb86dd248d37a05037222399"),
        ("nativeJ0Proof", "native-twin-installed-j0-proof.sql", "aee741927905fd013d2617edc9495ec2cba7dff7590477cb95ef8dc47b4c3ed9"),
        ("nativeJ0Result", "native-twin-installed-j0-proof.log", "6f2874609c71e2164a0c9941564dc779c3bc6a3ba446820af421ff023c7e0606"),
        ("nativeJ0Binding", "natural-twin-j0-binding.json", "e2c7f074c01d9ae1767037f5b5a5fe169a6913394f4165f237008196100d6c5c"),
        ("plan", "forge-plan-result.json", "2c0a4efa1902994c356fa65b81b980be26449d3676804e621c72d5843216153c"),
        ("preflight", "forge-launcher-preflight-H-12eba2ca/preflight-result.json", "b91f4252a394f18dc2c1d5db5cdd5221eb6a550c805015399954c43dc70f1e43"),
        ("liveJ0Result", "h-live-j0-proof.log", "6f2874609c71e2164a0c9941564dc779c3bc6a3ba446820af421ff023c7e0606"),
        ("liveJ0Gate", "forge-native-j0-gate-forge-run-6bf06d605efa40ffa0112bc18044d405.json", "ac92ea5d8d3b29e4749057609af6a2731650e70e993ff07ece50d8ada250dcb8"),
        ("harmlessGateA", "forge-harmless-gate-forge-run-6bf06d605efa40ffa0112bc18044d405-a.json", "2b1c29a7d2e9a314ead007519ec2929cf6be41753cb635eac85c2051592e6c5d"),
        ("harmlessGateB", "forge-harmless-gate-forge-run-6bf06d605efa40ffa0112bc18044d405-b.json", "37a77577bdbffd8ede1ebe8423a890172d86a9ac6c08f84b4cdd594960625e0e"),
        ("harmlessGateC", "forge-harmless-gate-forge-run-6bf06d605efa40ffa0112bc18044d405-c.json", "244e3082fc00cd82351e99c23cabda8d6a484c3610c11423d63709473788f51e"),
        ("previousRecipeRefusal", "forge-h-onecommand-result.json", "4643cd8cb7e0102a51906f9506ceaf76f1df8cf6c9e0b5792e7f93b8f8ebf45e"),
        ("previousDriverRefusal", "forge-h-onecommand-exact-bytes-result.json", "2ce2ff9814909f7cddaba2d3328a25f31cc4c034834ce7d2bd842dc2d2aa9757"),
        ("outerAttempt", "forge-lab-attempt.json", "2ec70494c312de7a8c4d1e868fec315b079a08c58e716b77197ea8547cc9a00b"),
        ("attempt", RUN_H + "/run-attempt.json", "a6930604d4dac3d501cd90fd2cce3c0e686ecfb75b544581f406b014b4126455"),
        ("roleProcesses", RUN_H + "/process-results.json", "1dfdcfcb40e416c02ab4e02e5359cd0b76783334463fc85339f69bb617d269ab"),
        ("roleA", RUN_H + "/role-a.log", "9bdb1e90e44e49eaddfd2c48c574cacd90244d50b29adcb2d51eef02ca8949b0"),
        ("roleB", RUN_H + "/role-b.log", "1fb090a62b316f85457ebe1c26c5a7ab79eb677bfd06dfe72748b25cf037c321"),
        ("roleC", RUN_H + "/role-c.log", "859451dffa3161a20c0b59e36aa786b67363e1aff309a2d9b8388015710ab11f"),
        ("terminalGate", RUN_H + "/native-terminal-gate.json", "d11434b2be2460cc260b075dafd9a738b3fe9a832d22bd637be16c69706048ae"),
        ("terminalBinding", RUN_H + "/terminal-j6-marker-binding.json", "d4030acd4616108c204b8c064ed114bb09ce5d43a08dbded54146a89a5479f38"),
        ("terminalTemplate", "native-twin-terminal-j6-proof.template.sql", "d2257e8e5f87c82168fdf744fe52f329e5c96bc8f85ef7d2d9ccc6c6b5a94dd1"),
        ("terminalProof", RUN_H + "/native-twin-terminal-j6-proof.bound.sql", "33bafe269b9214357448be8a6fbb4a6952da00531f77bba87d23706e2460b46a"),
        ("terminalResult", RUN_H + "/native-terminal-proof.log", "98d7b9c6bf13dd5e36b56ff4b0aac186ce76d696eb072f231dd3ef4370ad9425"),
        ("terminalSummary", RUN_H + "/terminal-evidence-summary.json", "ae63e2f431def193f34d5b1d46c793e74418b4a6afbf542a9ab2d700c52b3464"),
        ("stateSequence", RUN_H + "/state.jsonl", "05ffc65d56561d06ba67aabac186dc6b9d3efedc31cd1b50f0a4cb3a7528e67d"),
        ("oneCommandResult", "forge-h-onecommand-v2-result.json", "74321da12678a1707b2a003c8fc75dd7cb615941672cdd25453d600f016cd372"),
    ),
    case_name="natural-twin-three", scope="bounded_three_live_wpf_exact_native_triple_onecommand_only",
    roles="PASS_ALL_THREE_EXIT_ZERO", native_postflight="PASS_INDEPENDENT_J6_AND_EXACT_AUDIT",
    metrics=C_METRICS + (
        ("oneCommandExitCode", 0), ("wpfProcessesStarted", 3), ("simulatedRoleStarts", 0),
        ("preAttemptRefusals", 2), ("priorAttemptsConsumed", 0), ("roleExitFailures", 0),
        ("originalCanonicalTableDiffCount", 0), ("roleMarkerBindingsVerified", 15),
        ("ownProcessesAbsentVerified", True),
    ),
    oracle_review="exact_six_expected_audit_rows_two_pre_attempt_refusals_retained_one_consumed_attempt",
    binaries=(
        ("apphost", "5d3c79ab66eaba693e7a6fe5abf28b17661c2282052d943118d9a5cf97b5a064"),
        ("managed", "b4f85c17f7855ed31231ce7c0dccf5cd1a3f04c0919fab1ea34cbd63a675be3d"),
    ),
    diagnostic=(("reviewedToolSha", "9a39dffbdcf61cd9a87e0e157c891cbc486f6259"),
                ("reviewedToolAdmissionSha256", "1fb4e16ab1b8f9434d0f2a64f58b352c77960205c9d0f92ec0376a9fad4c880b"),
                ("oneCommandResult", "VERIFIED_PASS"), ("precedingPreAttemptRefusalsRetained", True)),
)


REVIEWED_CASES = {case.evidence_id: case for case in (REVIEWED_B, REVIEWED_C, REVIEWED_D, REVIEWED_E, REVIEWED_F, REVIEWED_G, REVIEWED_H)}


def canonical(record):
    return (json.dumps(record, sort_keys=True, ensure_ascii=True, separators=(",", ":"), allow_nan=False) + "\n").encode()


def workspace_hash(workspace):
    # Not a path selector; the actual verified workspace must also equal the
    # exact reviewed B workspace. No absolute root is serialized in evidence.
    return hashlib.sha256(os.path.normcase(str(workspace)).encode("utf-8")).hexdigest()


def require_terminal_review(case):
    # The production registry remains an explicit reviewed-case allowlist.
    # An incomplete/unknown scenario can never acquire an immutable published
    # verdict, even if a future developer mistakenly adds its ID prematurely.
    lab.need(case.status in {"ACCEPTED", "FAILED_NOT_ACCEPTED"}, "TERMINAL_REVIEW_REQUIRED")
    if case.case_name != PHYSICAL_DIAGNOSTIC_CASE:
        return
    lab.need(case.status == "FAILED_NOT_ACCEPTED", "PHYSICAL_DIAGNOSTIC_NOT_ACCEPTANCE")
    metrics = dict(case.metrics)
    diagnostic = dict(case.diagnostic)
    artifact_names = {name for name, _, _ in case.artifacts}
    artifact_paths = {path for _, path, _ in case.artifacts}
    lab.need(len(artifact_names) == len(case.artifacts) == len(artifact_paths)
             and len(metrics) == len(case.metrics) and len(diagnostic) == len(case.diagnostic)
             and all(lab.SHA256.fullmatch(digest) is not None for _, _, digest in case.artifacts),
             "PHYSICAL_REVIEWED_ARTIFACT_PINS_REQUIRED")
    required = {"buildLog", "attempt", "processResult", "physicalLog", "ownProcessAbsence",
                "nativeTerminalProof", "nativeTerminalResult"}
    counts = ("clients", "documentRows", "systems", "attemptedSlots", "verifiedMarkerSlots",
              "editorRefusals", "markerSessions", "journalApplied", "distinctReceiptSessions")
    observed = all(type(metrics.get(k)) is int and metrics[k] >= 0 for k in counts)
    wrapper_code, app_code = metrics.get("wrapperExitCode"), metrics.get("appExitCode")
    code = lambda value: type(value) is int and -(2**31) <= value <= 2**32-1
    terminal_type = diagnostic.get("terminalType")
    # Do not relabel an observed timeout/direct termination as a natural
    # application exit or as the older unknown-app-exit wrapper failure.
    termination_flags = ("wrapperTimeoutObserved", "appDirectTerminationObserved",
                         "appExitAfterWrapperTimeout")
    explicit_termination = any(metrics.get(k) is True for k in termination_flags)
    app_exit_known = (terminal_type == "APP_EXIT_OBSERVED" and metrics.get("appExitObserved") is True
                      and code(app_code) and not explicit_termination
                      and metrics.get("appNaturalExitObserved") is not False)
    wrapper_failed = (terminal_type == "WRAPPER_FAILED_APP_EXIT_UNKNOWN"
                      and metrics.get("appExitObserved") is False and "appExitCode" in metrics
                      and app_code is None and code(wrapper_code) and wrapper_code != 0
                      and not explicit_termination)
    timed_out_direct_termination = (
        terminal_type == "WRAPPER_TIMEOUT_DIRECT_TERMINATION_OBSERVED"
        and case.roles == terminal_type
        and {"timeoutResult", "directTerminationResult"} <= artifact_names
        and code(wrapper_code) and wrapper_code == 124
        and metrics.get("wrapperTimeoutObserved") is True
        and metrics.get("appExitObserved") is True and code(app_code) and app_code != 0
        and metrics.get("appDirectTerminationObserved") is True
        and metrics.get("appExitAfterWrapperTimeout") is True
        and metrics.get("appNaturalExitObserved") is False
        and metrics.get("wrapperProcessAbsentVerified") is True
        and metrics.get("appProcessAbsentVerified") is True
    )
    # Distinct pinned wrapper result, timeout result and direct app handle
    # observation must establish timeout/exit/order; absence evidence must
    # cover both own processes.
    # An elapsed deadline alone or a wrapper's exit code is not app exit.
    # Independent own-process absence AND native terminal evidence remain
    # mandatory for every terminal diagnostic before publication.
    lab.need(observed and required <= artifact_names
             and code(wrapper_code) and metrics.get("wrapperExitObserved") is True
             and (app_exit_known or wrapper_failed or timed_out_direct_termination)
             and metrics.get("ownProcessAbsentVerified") is True
             and metrics.get("nativeTerminalObserved") is True,
             "PHYSICAL_TERMINAL_EVIDENCE_REQUIRED")
    lab.need(metrics["clients"] == 1 and metrics["markerSessions"] == 1
             and metrics["documentRows"] > 0 and metrics["systems"] > 0
             and metrics["attemptedSlots"] > 0
             and metrics["verifiedMarkerSlots"] + metrics["editorRefusals"] == metrics["attemptedSlots"]
             and metrics.get("strictScope") is False and metrics.get("fullAcceptance") is False
             and diagnostic.get("finishMarker") == "CHAOS_FINISH_FAIL"
             and diagnostic.get("mode") == "GENERIC_MIXED_DIAGNOSTIC"
             and case.native_postflight == "INDEPENDENT_TERMINAL_NATIVE_READBACK",
             "PHYSICAL_DIAGNOSTIC_SCOPE_MISMATCH")


def reviewed_record(case):
    require_terminal_review(case)
    record = {
        "schema": SCHEMA, "evidenceId": case.evidence_id, "case": case.case_name,
        "workspaceSha256": workspace_hash(case.workspace), "buildSha": case.build_sha,
        ("acceptedAtSha" if case.status == "ACCEPTED" else "reviewedAtSha"): case.accepted_at_sha,
        "status": case.status, "scope": case.scope,
        "plan": case.plan_status, "preflight": case.preflight_status, "roles": case.roles,
        "nativePostflight": case.native_postflight,
        "executionAllowed": False, "attemptConsumed": True, "replayAllowed": False,
        "performanceAccepted": False, "freshRunClaim": False,
        "metrics": dict(case.metrics),
        "oracleReview": case.oracle_review,
        "artifactSha256": {name: digest for name, _, digest in case.artifacts},
        "binarySha256": dict(case.binaries),
    }
    # Keep the canonical B/C bytes exactly as originally published.
    if case.diagnostic:
        record["diagnostic"] = dict(case.diagnostic)
    return record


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
    require_terminal_review(case)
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
                "buildSha": case.build_sha, "evidenceStatus": case.status, "attemptConsumed": True, "executionAllowed": False}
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
            "buildSha": case.build_sha, "evidenceStatus": case.status, "attemptConsumed": True, "executionAllowed": False}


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
        require_terminal_review(case)
        root = configured_root(evidence_root, approved=approved_root)
        digest = _exact_record(root, case)
    except lab.Blocked as exc:
        # Fixed reason codes only, no path or raw exceptions.
        return unknown(str(exc))
    except (OSError, ValueError, UnicodeError):
        return unknown("REDACTED_EVIDENCE_UNAVAILABLE")
    record = reviewed_record(case)
    exact_build = verified_head == case.build_sha
    return {**record, "manifestSha256": digest, "verifiedRepoSha": verified_head,
            "proofAge": "EXACT_BUILD" if exact_build else "HISTORICAL",
            "acceptedCurrent": exact_build and case.status == "ACCEPTED",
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
