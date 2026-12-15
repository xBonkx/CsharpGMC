# R66: authorized owned two-client note probe

    tools/sql-concurrency/Invoke-Baseline.ps1 -R66PairedNoteObservation
    tools/sql-concurrency/Invoke-Baseline.ps1 -Schema32NoteWriter -R66PairedNoteObservation

Only use with explicit permission for the disposable Windows LocalDB stand.
Wrapper creates a fresh exact-owned fixture. Before the old seed builds any
documents, this opt-in creates its own two ordinary eligible drafts with
2500 synthetic rows each. In scoped mode only the existing fixture-only note
adapter is enabled; no working database is touched or released.
Each primary worker uses native legacy or scoped capture/commit, validates its
own authoritative reread on another connection, and writes 30 measured pairs
after one excluded warmup. Command diagnostics must show 31 distinct observed
write connections per logical client with pooling disabled and disjoint sets.
Request interval overlap is host evidence only; not SQL transaction overlap.
Raw fixture and source remain in baseline.json, under PairedNote. This is one
probe per arm, not a paired benchmark; host provenance, run repetitions, waits,
physical independence/isolation, switch, and actual integration remain open.

Compare two saved version-2 reports offline, without opening any database:

    node tools/sql-concurrency/compare_owned_pair.cjs legacy-baseline.json scoped-baseline.json
    node tools/sql-concurrency/test_compare_owned_pair.cjs

The comparison checks the same source SHA and native seeded target IDs in two
different fresh fixtures, all 30 measured pairs and their exact predecessor,
requested and confirmed values, the raw host intervals, and each of the 62
observed write-provider IDs (hashed, including warmup). A version-1 report does
not contain per-operation ownership evidence and is refused, not upgraded.
Incomplete or failed reports are refused. No SQL waits, transaction overlap,
environment equivalence, speedup or rollout readiness is inferred.

## Metric scope and budget eligibility (R66.03)

`hostCommitCallbackMs` summarizes the 30 measured write callbacks separately
for each logical client and arm; the warmup is excluded. The controller starts
the timer after capture and the start barrier, and stops before readback.
Durations are derived from raw safe-integer ticks using each arm's own
`StopwatchFrequency`. As in RemoteSqlBench's BenchmarkStatistics, p50 averages
the middle two, p95 uses nearest rank, and max is the largest observation.
The same physical catalog name in both arms is refused, even if full nonces
differ. The previous comparison schema is retained with additive fields.

These are host-side write callback times only, including the callback's
confirmation path. They are not end-to-end, pure SQL/COMMIT, UI latency, or
evidence of independent SQL transactions. No speedup or budget PASS is emitted.
`budgetAssessment.status = NOT_EVALUATED` identifies the missing prerequisites.
The proposed budgets remain in the [canonical S-1.05 TODO](../../docs/SQL_CONCURRENCY_TODO_20261213.md):
matched SQL/client/fixture and three repeated workloads, equivalent
original+write provider commands (COMMIT separate), complete end-to-end and
UI phases, actual resource/lock evidence, and correctness. A single diagnostic
must not substitute for the paired benchmark or revise those budgets.

Offline validation: Node 22.16.0, 27 synthetic replay scenarios and two CLI
scenarios (valid diagnostic and same-catalog refusal), syntax and diff checks.
No Windows, .NET build, SQL, WPF, or live performance measurements performed.
Context7 quota exhausted; MDN numeric sort and safe-integer documentation
checked; percentile convention reused from the existing BenchmarkStatistics.
