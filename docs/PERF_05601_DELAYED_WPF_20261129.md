# PERF-056.01 — controlled WPF late results (29.11.2026)

Existing guarded SQL fault cases cover command timeout and loopback pre-login reset/stall. PR #24 covers controlled HTTP offline/recovery/deadline/invalid response and pure delayed generation. This pass adds the missing integrated WPF ordering harness. The real estimate reload pauses AFTER SQL connection/slot release and BEFORE cancellation, generation/revision and publish gates, via a scoped internal callback available only on explicit isolated-account Pilot fixture. Normal application path has null callback; no new environment-only production fault path. The retention check's opt-in preflight opens A and B, waits for actual SQL snapshots, then opens and validates C, releases B then A, verifies same C, unchanged detached A/B revisions, no reusable stale snapshot and settled cache, and independently checks the original SQL revision. Existing default retention workload unchanged; opt-in run has a warmed preflight and must not be used as a comparable cold baseline.

Run only on dedicated Windows test account and a disposable `GmcSmetaPilot_*` fixture with at least four distinct non-stage documents:
```powershell
$env:GMC_SMETA_RETENTION_ISOLATED_ACCOUNT = '1'
$env:GMC_SMETA_RETENTION_CONTROLLED_ORDER = '1'
# Set GMC_SMETA_SQL_CONNECTION to the authorized Pilot fixture, never office SQL.
dotnet run --project tests/GmcSmeta.App.Checks -c Release -- --workspace-retention-check <private-evidence-dir>
```

No Windows/.NET build, SQL, WPF or physical network execution in this pass. CODE READY for controlled harness implementation; actual offline launcher, poor Wi-Fi, physical mid-transaction disconnect and real WPF/Pilot three-client acceptance remain PERF-056.02/.03 and must be run independently. No change to financial rules, DB schema, release or production connection.
