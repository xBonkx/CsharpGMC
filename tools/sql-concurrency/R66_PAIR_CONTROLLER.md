# R66: bounded paired request controller

SqlR66PairedController is test-only. Its default caller is absent; the only
entry point is a pure self-check (no real database access):

    dotnet tests/GmcSmeta.Pilot.E2E/bin/Debug/net10.0/GmcSmeta.Pilot.E2E.dll --r66-pair-controller-self-check

It bounds 30–100 edits per client, one excluded warmup, exactly two different
targets in different documents on the same owned fixture, distinct lease objects,
shared monotonic Stopwatch clock and two rendezvous for each operation. Each next
operation must capture the exact previous authoritative value; mismatches stop
both workers. Returned overlap is only host request envelope overlap, never
server-side overlap, isolation, waits, or switch readiness. Callback cancellation
must be cooperative: do not abandon either task or reuse a fixture on unknown commit.

The live adapter remains unconnected. The ordinary scoped rehearsal's second
document is deliberately linked and denied for notes. A safe next step is
explicit opt-in seeding of two separate eligible documents and target checks,
retaining the existing nonce/guard ownership. Wire distinct connections and
validate their live DB/session identity, instrument raw provider COMMIT and
authoritative reread, and record actual elapsed/cross-arm evidence. Do not feed
this pure self-check to the serial or paired acceptance validators.
