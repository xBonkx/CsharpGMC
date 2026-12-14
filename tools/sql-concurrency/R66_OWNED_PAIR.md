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
