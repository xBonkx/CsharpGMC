# PERF-050.03 — KS movement projection (29.11.2026)

Integrated prepared patch fb0daf7f after exact base grid blob match. ActSheet's read of issued/tracked now shares the existing scoped row projection: two fewer SQL commands by source inspection. Existing standalone ReadIssued, signed act values, numbering, order and cancellation retained. Any movement remains tracked at zero net; procurement stage checked with EXISTS.

Added read-only Pilot independent correlated reference: actual act lines, populated issue fixture with nonzero issued/tracked rows, 10000-row fixture with untracked rows. Assert exact row order, IDs, system, issued and tracking, unchanged revision. Existing procurement large correlated parity and shipment ledger cases preserved. Two original source tests plus one registered Pilot case authored; .NET build, tests and SQL not run. No application write, DB, schema or release change. Full remaining query inventory and live parity/measurements pending; PARTIAL.
