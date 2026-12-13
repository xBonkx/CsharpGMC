# S-1 — пакетные операции вкладки «Выдача» (13.12.2026)

Scope .28/.38/.40. Transitional existing writer only; global meta.rev, object/row/whole scopes, SERIALIZABLE and revision/audit order retained. No schema or release.

- AddRowsBatch uses selected linked-line evidence, narrow exact issuable position and remaining quantities (separate out/back SQL SUM, existing Money and ShipmentQuantityPolicy), 256 IDs per read. All selected rows checked before DML. 64 positions per SqlBatch; existing statement boundaries, insert guard and fixed movement metadata retained.
- RemoveRowsBatch validates selected ledger membership and retains exact object/contract-kind predicate in each DELETE; selected movement deletion is exact, with affected counts checked before commit. Draft corruption guard remains.
- Fix uses the same eligibility projection without reading movement totals; previous object count, duplicate, empty and draft guards remain. 64 statements per provider batch, captured date fallback and TitleOf(number) preserved (not direct-issue metadata).
- Source estimates for 2500 rows, excluding unchanged header, scope, audit and revision calls: draft add after previous linked-evidence optimization 10+4*2500 -> 10+10+40=60 provider executions; fixed add formerly 10+6*2500 -> 60. Fix 5000 -> 50; fixed remove 10+5000 -> 50. Counts are API executions, not measured network latency or verified roundtrips. No automatic replay.
- Regression source checks and owned SQL scenario 257 rows, late overrun, Fix, fixed partial remove/re-add, Unfix and draft remove authored, not run. No SDK/SQL runtime validation here. Full suite deferred to explicit release.
- Remaining: scoped writer activation, whole-scope read reduction, two-client/undo/unknown COMMIT and actual performance measurement. PARTIAL.
