# Forge lab planning (read-only)

`python -B tools/gmc-forge/lab/lab_plan.py --repo ROOT --case ordinary-two-wpf --fixture EXTERNAL/forge-lab-manifest.json --run-dir EXTERNAL/forge-run-UUIDHEX --exe ROOT/tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe`

This is a **review-only plan**. It does not create a fixture, run SQL, restore,
activate, build or launch. `READY_FOR_REVIEW` is not PASS or authorization, and
`executionAllowed` is always false. A failed/unknown outcome cannot be retried
against the same fixture. The December 26 ordinary fixture is consumed; a new
reviewed test-only pin and exact approved fresh copy are required first. The
actual existing runner admits the pinned catalog/GUID/deployment/epoch and two
separate a/b WPF processes; this is a 47-row case, not a 2500-row performance test.

## Explicit metadata-only sidecar

`forge-lab-manifest.json` lives **outside the checkout**, in the new approved
fixture's directory. The proposed run directory is a nonexistent direct child
`forge-run-` plus a nonzero, lowercase 32-hex UUID. No connection string,
credentials, arbitrary arguments, executable or SQL text belong in this JSON.
Do not use it to create/approve a fixture: record already verified evidence of
an independently approved restore, installation, native J0 and reviewed build.
The planner hashes the existing approved target and evidence as opaque files;
it never parses their contents or presents their data. A hash match proves only
file identity, not the truth of claims. Actual native preflight and review remain
mandatory. Native J0 must have been observed in the last 15 minutes; the planner
cannot independently verify its current truth without SQL.

Exact top-level keys, and required child keys (unknown keys refused):

- `schema`: `gmc-forge.lab-plan.v1`; `case`: `ordinary-two-wpf`.
- `approval`: `reviewed: true`, `freshDisposableCopy: true`.
- `identity`: `machine` (exact local hostname), `transport` (`localhost` or
  `tcp:localhost,1433`), `integratedWindows: true`, `database` (fresh exact
  `GmcSmetaPilot_Test_Dot_...`), `databaseGuid` (nonzero UUID), `deploymentId`
  (nonzero lowercase 32 hex), `epoch` (nonzero UUID), `documentId: 30072`,
  `positions: [71128, 71130]`.
- `restore`: `newDatabase: true`, `withReplace: false`, `sourceBackupSha256`
  (64 hex), `headerOnly: true`, `verifyOnlyWithChecksum: true`.
- `native`: `verifiedIdentity: true`, `journalCount: 0`, `originalEqual: true`,
  `runtimeReady: true`, `rowCount: 47`, `observedAtUtc` (`YYYY-MM-DDTHH:MM:SSZ`).
- `build`: `repoSha` (current exact clean tracked HEAD, 40 hex),
  `apphostSha256`, `managedSha256`, `runnerSha256` (64 hex each). Managed DLL
  is independently hashed because the apphost alone is not the compiled code.
- `evidence`: `approvedTarget`, `restore`, `nativeJ0`, `officialStatus`, `build`,
  each `{ "file": "exact-existing-safe-basename.json-or.log", "sha256": "64 hex" }`.
  The approved target must be `approved-target.json`. Each artifact is distinct,
  under the same fixture directory, bounded, and exact SHA-256. These are existing
  approved-target/restore/native/status/build artifacts, not new SQL readers.

The literal mode is `--runtime-financial-root-series-concurrent-check`;
`RuntimeFinancialRootSeriesConcurrentChecks` and
`RuntimeOrdinaryTwoWpfClientsChecks` remain the authority for native identity,
J0, WPF behavior, own/peer session receipts and exact final inverse. Reuse
`tools/local-qa/Clear-ReleaseAcceptanceEnvironment.ps1`, the existing isolated
WPF launcher (currently uses a cmd string; a future execution path must bind
fixed safe arguments and exclusive logs), and the official RuntimeSetup target
validator. Do not feed arbitrary args, inherited GMC_* values, or production
targets into these scripts. Neither role can be started until the distinct
fresh approved identity is verified by `SqlRuntimeInstallTarget.RequireIdentity`,
actual native J0 is rechecked, and an exclusive one-shot attempt marker recorded.

Both independent real WPF processes must exit 0 and emit distinct terminal
`PASS WPF_PEER` with `local_before_ACK=True peer_observed=True own_inverse=True
native_restored=True applied=4`; independent native postflight must confirm two
receipts per session, J4, restored exact pair. On uncertain COMMIT, timeout,
missing proof or refusal, hold fixture and logs and do not replay, reset or drop.
No generic fresh-copy provisioning or automatic acceptance is implemented.

### Read-only preparation of a fresh reviewed binding (draft)

For a **future code-reviewed fixed fixture** only (not the consumed A–F
fixtures), reduce manual copying of identity/native/evidence/source SHA fields.
Use the same explicit repository, nonexistent manifest path, run directory,
case and App.Checks path as the normal plan, with two additional flags:

```text
python -B tools/gmc-forge/lab/lab_plan.py --repo ROOT --case CASE --fixture EXTERNAL/forge-lab-manifest.json --run-dir EXTERNAL/forge-run-UUIDHEX --exe ROOT/tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --draft-build-review EXTERNAL/forge-build-review.json --draft-build-sha SHA256
```

The reviewer records **observed** common-build and restore review evidence in
the exact same fixture directory's `forge-build-review.json`:

```json
{
  "repoSha": "exact-40-hex-current-HEAD",
  "apphostSha256": "observed-64-hex-built-apphost",
  "managedSha256": "observed-64-hex-built-DLL",
  "exitCode": 0,
  "buildLog": {"file": "build.log", "sha256": "exact-64-hex-log"},
  "restoreReview": {
    "newDatabase": true, "withReplace": false,
    "headerOnly": true, "verifyOnlyWithChecksum": true
  }
}
```

The build review is explicitly hash-pinned. No binary provenance or
HEADERONLY/CHECKSUM outcome is inferred from filenames, current bytes or exit
alone. The helper uses only the existing code-owned reviewed fixture binding,
derives exact source hashes via the same case inventory, and validates with
the same normal planner gates (including consumed identities, exact target,
fresh observed J0, build log, clean current HEAD, apphost/DLL and source pin).
It emits `DRAFT_REVIEW_REQUIRED` and a metadata-only `manifest` in stdout
with `approval.reviewed=false`; it creates no files. The normal planner
rejects that manifest until an explicit reviewer authorizes it. The draft's
expiry and no-replay gates still apply.

This does not provision a target or admit a live backend. The ordinary case
has no code-owned binding suitable for draft generation. Natural concurrency
tests still require exact source-owned database/GUID/deployment/epoch and
approved-target path/hash pins; the reviewed evidence registry and fresh J0
must be updated explicitly for a new fixture. An arbitrary JSON
`reviewed:true`, stale binary, old proof or deleted attempt marker cannot
authorize a new run.

### Natural Twin (`natural-twin-two`)

Distinct reviewed case, not an ordinary `pos` override: exact new natural H copy
B, company KP 20066/object 10016/company 2, 1248 rows, retained roots
57957/57973 and procurement 4587/4255. Use the same CLI with
`--case natural-twin-two`. Historical ordinary/Twin fixtures, consumed A (despite its unchanged J0), and
any prior claim/profile remain forbidden. The source must have the separate literal
NaturalTwin fixture pin and approved-target SHA/path; no caller-supplied mode.

For this case the metadata sidecar uses document 20066, positions `[57957,57973]`,
rowCount 1248 and transport `localhost`. `build` also requires `twinRunnerSha256`
(the separate Twin test source), and an observed `exitCode: 0`; the existing
compact parser must verify the exact build log's complete terminal summary.
Evidence adds `naturalBinding` (`natural-twin-j0-binding.json`). The approved
fixture's exact restore proof, native-twin-installed-j0-proof.log/SQL, official
`runtime-evidence/installation-status.json` and binding hashes are pinned; the
one exact nested status path is allowed, not arbitrary nested evidence. Native
J0 must match the immutable binding and actual proof timestamp (<=15 minutes).
The draft without a pinned build is blocked, never READY. Native binding
confirms both IEEE witnesses, SQL NULL work/fact, original39/meta/audit and
exact retained procurement; no live validation or acceptance is inferred.

The fixed role selector is `GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL=1`
with WPF=1, no historical TWIN/stale/etc selectors. The existing runner uses
`forgeNaturalTwinWpf-barriers-{guid N}` under its UserProfile temp base, with
exclusive `a-claimed`/`b-claimed` and isolated `profile-a`/`profile-b`. Both
actual terminal `FORGE_NATURAL_TWIN_PAIR` markers, own/peer J4 and independent
native postflight remain required. Before either role claims anything, the
separate exact harmless launcher preflight must PASS with this manifest SHA
and App.Checks SHA, using verified Windows PowerShell 5.1 portable SHA and
process-local isolation. It is after manifest/plan creation, not a circular
input to the planner. This planner never starts either role.

### Natural Twin three (`natural-twin-three`)

C is a separately reviewed disposable copy of the same natural KP 20066
(1248 rows), with independent roots 57957/57973/58123 and J0 proof.
The same planner requires `twinRunnerSha256` plus `tripleRunnerSha256`
and an exact common App.Checks build. The fixed roles are a/b/c, selector
`GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL=1`. Every role must prove
local input, own receipt, peer observation and own Undo; the independent
terminal oracle requires original39/meta exact, 3 distinct sessions,
6 unique receipts and 6 exact new audit rows. A plan or build is not acceptance.

The shared `runner/run_reviewed.py`, `role_recipe.py` and `reviewed_backend.py`
are the sole launch state machine. Historical H proved one-command triple launch:
three real WPF clients, independent exact native J0 → J6, three distinct sessions
with two receipts each, six position-audit rows and restored original39. H is
consumed, not a live admission for reuse; synthetic tests alone are not acceptance.

Reuse `runner/natural_triple/` for the same fixed natural triple (document 20066,
roles a/b/c, roots 57957/57973/58123). These are the proven H v2 driver bodies,
with **only** the per-fixture/build/runtime pins replaced by fail-closed placeholders.
For a different fresh reviewed specimen:

1. Use the existing official restore/install, independent original39/J0 and
   exactly reviewed `RuntimeTwinThreeWpfClientsChecks` source pin. Preserve its
   separate native J0 SQL and J6 template with nine named GUID slots (12 uses).
2. Build the exact clean product checkout; prepare/review metadata manifest,
   exact harmless launcher preflight and all three existing role recipes.
   Fill the common pin block from that reviewed evidence; only then set
   `Reviewed=$true`, hash common and replace the common SHA in each driver.
   Review AST and bytes before copying the four drivers to the exact fixture.
3. In a separate reviewed tooling checkout, pin the static literal `Admission`
   and `BackendPins` (wrapper/J0/terminal driver/oracle, WinPS/cmd, manifest,
   preflight, recipe, original39 and explicit approval); reuse `ReviewedBackend`
   and existing `run_reviewed`. Do not load admission authority from JSON/env/CLI.
   Product checkout remains exact build SHA. Make the tooling `portable_digest.ps1`
   byte-identical to the reviewed product helper (LF versus CRLF changes SHA even
   for the same Git blob); verify the actual recipe pin, never bypass it.
4. From the tooling checkout use the existing fixed `gmc lab --run-reviewed`
   command with exact repo/case/manifest/run/preflight-dir/confirmation. It alone
   runs the harmless role gates, fresh native J0, CreateNew attempt, owned WPF
   processes and independent terminal proof. On unknown/consumed refusal retain
   evidence, no replay. Review and retire the specimen identity permanently.

### Natural five, two documents (`natural-five-two-docs`)

One reviewed D copy, two exact owners/documents: Twin group a/b/c
(doc 20066, 1248 rows) and Summary group d/e (doc 37, 616 rows).
The planner binds `fiveRunnerSha256` in addition to the existing runner
hashes, exact role targets and the independent final J0 binding. Five fresh
sessions are required. The test coordinator proves J0 pending inputs,
three independent peer commits before both held writers release, global
J5, then own inverse order A,D,B,E,C with both native group witnesses at
each cut. Independent final J10 requires 10 exact receipts and 10 audit
rows, original39/meta exact. Consumed B/C are never eligible for new plans.

`runner/reviewed_backend.py` and `owned_winps.py` are source/mock-tested
only; no live admission is installed. Actual D uses the previously reviewed
fixed one-shot wrapper with exact manifest/build/preflight and fresh native
gate. Do not equate synthetic backend results with actual WPF or SQL.

### Natural physical-input diagnostic (`natural-doc27-diagnostic`)

F is one independently reviewed local copy, document 27 / owner 2 / company 2,
2323 physical positions and 154 systems. It is not a strict 2500-row test.
The planner binds the baseline hash-only field evidence, exact fresh J0 and
three source hashes; one fixed diagnostic role uses `--runtime-input-burst-check`,
`GMC_INPUT_PHYSICAL_MIXED=1`, `GMC_INPUT_PHYSICAL_CHAOS_SEED=27001`.
The separate harmless launcher preflight and exclusive attempt marker remain
mandatory. Real routed WPF input logs and independent native postflight are
required; a plan, partial execution or parser output is not acceptance.
