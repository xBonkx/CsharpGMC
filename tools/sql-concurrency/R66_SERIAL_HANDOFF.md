# Compare recorded R66 opt-in serial handoffs

Use the existing explicit R66 LocalDB opt-in in each mode on the same source
commit and different disposable fixtures. Save the two complete baseline.json
reports. Then run offline:

    node tools/sql-concurrency/compare_serial_note.cjs legacy-baseline.json scoped-baseline.json

The tool accepts current versioned reports, not the pre-contract baseline,
protocol-only PASS labels, SQL text or office database settings. It cross-checks
all four exact source/desired/authoritative values and compares reported
provider counts with observed phase events. Failures or incomplete/extra
phase evidence do not emit a comparison. It does not start SQL or verify
that two computers or database environments are comparable.
Durations are unadjusted, no speedup is inferred. This is one serial client
per arm, not a paired benchmark or two-client concurrency evidence.

    node tools/sql-concurrency/test_compare_serial_note.cjs
