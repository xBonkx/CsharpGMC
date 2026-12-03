# CTX-047.02 — Python menu/keyboard inventory, 29.11.2026

Pinned reference: [xBonkx/gmcsmeta@90df9b26](https://github.com/xBonkx/gmcsmeta/tree/90df9b265950ff52bb49a04ec3f3c50343ee99a7).

## Completed inventory

[Machine-readable inventory](CTX_04702_PYTHON_INVENTORY_20261129.json) covers all **163** tracked regular Python files: 114 runtime-source, 37 test, 12 tool files, including 87 files with zero lexical candidates. 48,744 physical lines / 2,460,765 UTF-8 bytes were read. Every file's returned blob identity and byte length were checked against the non-truncated pinned Git tree; all paths, line ranges and per-file candidate identities were checked after combining 11 batches. No missing files, duplicate file paths, duplicate candidate lines or unclassified lexical candidates. The JSON defines its exact whole-word rules and column schema; each entry has source path, blob, line, categories, lexical role, advisory owner context and inventory classification.

| Inventory classification | Lines |
|---|---:|
| UI source candidates | 1072 |
| UI definitions | 82 |
| Import references | 146 |
| Theme/style resources | 29 |
| Incidental non-UI occurrences | 17 |
| Test references | 59 |
| Tool references | 10 |
| Total | 1415 |

Category counts overlap: menu 307, context route 30, keyboard 45, dialog 523, editor 330, default/focus 94, dialog result 213. These are candidate-line counts, not counts of distinct commands.

Reviewed module groups include main/tree/tray and card navigation, estimate and clipboard/table delegates, KS, procurement and movement, shipment, cost and SMR/summary, stages, catalog, companies and tags, history/trash, letters, PTO/certificates/VOR, passports, metal, people/admissions/orders, quick search, dialogs, standard editor helpers and theme. Explicitly reviewed non-UI matches of `done` in acts, backup, procurement/export, people, specification and undo sources, retained them with reasons; theme selectors are separate style evidence, not command routes. Imports and test/tool references are not treated as independent runtime commands.

## Boundary of result

Full pinned file and candidate inventory completed via GitHub contents reads because this runtime cannot clone the repository. This is classification for the inventory (lexical family and source role), not semantic proof of each command, no claim of manual end-to-end command traversal or one-to-one C#/Python parity. In particular indirect/dynamic calls, standard editors and false positives in UI literals must be resolved at command-level mapping in CTX-047.03 / CTX-048; a zero-hit source is not proof of no menu. The existing `menu_inventory.py` was not executed against a local clone, no Python reference source changed. No runtime GUI, xUnit, SQL, database, app code or release changes. Parent CTX-047 remains PARTIAL. The inventory can serve as the pinned candidate source for the separate mapping and acceptance tasks.

## Контрольная приёмка 03.12.2026

Независимо получено полное Git-дерево закреплённой ревизии `90df9b26` (truncated=false), сверены все **163/163** Python-файла по пути, blob SHA и размеру (**2 460 765 байт**). Затем из каждого файла на той же ревизии повторно вычислен набор кандидатов по правилам JSON: совпали **1415/1415** номеров строк и категорий. Проверены уникальность путей и строк, допустимые номера строк и наличие класса у каждого кандидата. CTX-047.02 принят. Это подтверждает инвентарь, не соответствие команд; CTX-047.03 и родитель остаются открытыми. Рабочие БД и релиз не менялись.
