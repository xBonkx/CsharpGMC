# ГМЦ‑Смета · S‑01

[Правила](AGENTS.md) · [Команды и карточки](docs/S1_START.md) · [Карта](docs/README.md)

Приоритет у КП, Материалов, Сводной, Итогов и КС‑2/КС‑3. Не ждать Pilot для реализации. Сохранить защиту совместной записи. Первый экран по высоте таблицы, отклик сразу, тяжёлые расчёты и SQL в фоне. Предпросмотр не подтверждает сохранение.

S-01 · Общий exact native price editor и интерактивные сценарии: [№A1108–A1111](docs/S1_ACCEPT_A1000.md#s01-accept-a1108). КП/Материалы/Сводная обычная цена: точный raw input/no-op, WPF verifies 2.67500049→2.675; 1:1 Excel reference-only row без вставки; drag planning worker/сокращённые обходы; KS historical equal bits без 3 SELECT. Windows Release 0 ошибок, 52/54 xUnit (2 прежних source checks), 3/3 WPF. №17.1 row amounts still open (SharedSaleFrame.Capture drops price display-equal, full raw A+B proof before cold/ACK/Undo needed); 8622 actual DEMO target pending, №01–17 открыты; live WPF/maintenance/release отдельно.
