# S-1 — массовое удаление дополнительных закупок (13.12.2026)

Scope .28/.29/.38/.40. Existing preview revision fence, SERIALIZABLE writer, strict meta.rev and no-cascade check unchanged. No schema, release or production connection.

- InspectExtras reads all original dependency/price/order/status/ownership predicates with the same hints in 256-ID queries; returns system identity alongside decision. Missing rows blocked; duplicates fail closed. Input order retained.
- DeleteExtras validates the entire group before DML, uses captured system/contract identity in exact delete, batches up to64 rows (192 statements), preserves individual procurement delete / position delete / audit order, checks exact position affected counts and retains the original per-system renumber. No added Undo support; existing writer behavior retained.
- Static call count at 2500 selected rows: preview 2500 -> 10; writer 5N -> ceil(N/256)+ceil(N/64) = 12500 -> 50, excluding unchanged guards, revision, renumber, open/commit; not measured provider roundtrips or latency.
- Source regression and owned SQL 257-row preview order, late price blocker, all-or-none deletion and exact audit scenario prepared, not run. Build/SQL/WPF acceptance and real measurements remain open. No full test suite until requested release.
- Remaining exact scoped structural protocol, receipts/Undo, trigger/schema compatibility and two-client proof. PARTIAL.
