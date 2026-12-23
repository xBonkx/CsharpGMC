# ГМЦ‑Смета · S‑01

[Правила](AGENTS.md) · [Команды и карточки](docs/S1_START.md) · [Карта](docs/README.md)

Приоритет у КП, Материалов, Сводной, Итогов и КС‑2/КС‑3. Не ждать Pilot для реализации. Сохранить защиту совместной записи. Первый экран по высоте таблицы, отклик сразу, тяжёлые расчёты и SQL в фоне. Предпросмотр не подтверждает сохранение.

S-01 · Частичный ACK, проверенные read-only семьи и BUG «Новое КП» 8622: [№A1065–A1071](docs/S1_ACCEPT_A1000.md#s01-accept-a1065). Следующий independent price в warm КП→Материалы при смешанном confirmed/pending FIFO, общий delta; repeat import read-only root+child; supplier batch prefix, локальная @ID КС, viewport prefix, Ctrl+D siblings. RuntimeSetup знает folder index/status/explicit safe prepare, synthetic 8622→index подтверждён, существующая DEMO не идентифицирована/не изменена. Windows Release 0 ошибок; RuntimeSetup 0 ошибок; 199/206 xUnit по двум прогонам (7 baseline source failures), WPF 3/3, live index test 2/2. №01–17 открыты; live WPF/maintenance/release отдельно.
