# S-01 / R66: single note diagnostic (opt-in)

From repository root, on an authorized Windows LocalDB test stand only:

    tools/sql-concurrency/Invoke-Baseline.ps1 -R66SingleNoteObservation
    tools/sql-concurrency/Invoke-Baseline.ps1 -Schema32NoteWriter -R66SingleNoteObservation

The wrapper creates and retains its own nonce-owned LocalDB fixture. No office/working
database, empty default SQL instance, or ordinary connection fallback is supported.
The optional NoteObservation is a diagnostic one serial client with four fixed writes including restoration of the empty seed, not a paired benchmark.
In legacy it runs after regular metrics; scoped uses the existing confirmed writer.
The exact seeded position is selected by document, section, seed order and label; a missing
or ambiguous match is rejected and no identity offset is trusted. The known source,
commit and authoritative readback safety checks execute on the owned fixture only.
Each write requires the exact preceding reread. The report gives monotonic
source, write-to-returned-ACK, readback and end-to-end durations per operation.
A failure stops the sequence; earlier confirmed writes can remain in the retained
fixture. The write-to-ACK duration is not a physical SQL COMMIT timestamp.
Without the option no extra DML or measurement is performed.
The current scoped option runs existing synthetic writer checks, not a release workflow.

Pure self-check on a built Pilot, without database access:

    dotnet tests/GmcSmeta.Pilot.E2E/bin/Debug/net10.0/GmcSmeta.Pilot.E2E.dll --r66-observation-self-check

When the opt-in emits a series, baseline.json also emits NoteProviderEvidence.
SqlClient diagnostic events are attributed to exactly one edit and phase
(source, write, readback). Commands, commits and errors are reported separately.
Source and readback Snapshot commits are not counted as business commits.
Complete=false means a positive command count in every phase and exactly one
successful write COMMIT without sampled errors were not observed; it is not
a failed business writer and the series must not be used as provider evidence.
These are observed provider events, not network packets or concurrency proof.

Do not feed this single observation to the paired comparator or claim concurrent clients.
