# Текущая работа S‑01

**Актуальная цель:** закрывать оставшиеся критерии из [S1_START](docs/S1_START.md), приоритет №01/№05. Совместные правки, signed docs, own Undo и неизвестный COMMIT не ослаблять; рабочую БД, release и версию не трогать.

- 27.12 15:43 — одиннадцатая пачка: final Release0/599, Core123/123, product +36/−22. Actual large КП2500 first762.9/ready1379.8ms, 586246→796 reads, exact167668 cells; empty owner10266→103 reads. Candidate wide memory regression130168KB reverted, final86416KB still open. Mixed native journal8 PASS, cold first key65.56/Enter109.80 vs warm19.60/24.67; actual ordinary 30 RED (16 UI, 4 durable, missing fixture indexes), no replay. Native bulk Del and fixed-stage switch/cancel PASS; complete tail RED. A1935/A1936/A1940 accepted, A1937-A1939 open; six parent and 28 numbered+7 phase audit remain.
- Следом: exact owner/tag once narrow wide route, common FIFO cold startup without delays, fresh indexed ordinary fixture and measured 30/30, stage complete diagnostics, physical named-root bulk Del. Не заявлять общий ≤50ms/two-client/готовность к релизу без доказательств.
- [Отчёт и доказательства](docs/CHANGELOG.md), [аудит SQL и ввода](docs/S1_INPUT_BURST.md), [приёмка](docs/S1_ACCEPT_A1000.md), [принято](docs/S1_COMPLETED.md), [передача по шагам](docs/S1_HANDOFF.md).
- [Предыдущие подробности CURRENT_TASK](https://github.com/xBonkx/CsharpGMC/blob/364ce7671922b61b0e82077ea4e85a077b7c8093/CURRENT_TASK.md).
