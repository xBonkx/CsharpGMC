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
