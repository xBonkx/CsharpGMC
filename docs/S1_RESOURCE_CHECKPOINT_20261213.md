# S-1 — ресурсы протокола и checkpoint уведомлений

13.12.2026 · S-1.08/.17/.18/.40 PARTIAL. Изменения поверх 8baa9889, только candidate Core и адресные тесты. Рабочие WPF writers, схема, права, SQL locks и миграции не изменены.

1. [d992e40](https://github.com/xBonkx/CsharpGMC/commit/d992e40a6a099c224755b29f65844edae3b7514b): Fingerprint — versioned SHA-256 формируется потоково, без MemoryStream всего сообщения и его ToArray. Бюджет 16 MiB проверяется перед каждой порцией, v1/v2 layout сохранён. UTF-16 пишет до 256 code units за вызов, включая unpaired surrogates. Чтение проверяет длину до выделения строки, поле target ограничено 64 символами.
2. Intent: перечисление changes останавливается после MaxItems+1 вместо полного ToArray произвольной последовательности. Дубликаты/оригиналы и атомарность прежние.
3. Scope conflict: два уже отсортированных immutable плана сравниваются merge-проходом O(n+m), без нового dictionary и с сохранением Shared/Exclusive.
4. [72b9894](https://github.com/xBonkx/CsharpGMC/commit/72b989444dd06060fe9010bca5500135eb63b143): Feed — после всех metadata/epoch/retention/admission checks завершённый cursor равный current version пропускает CHANGETABLE. Это минус одна provider command для такого idle poll, не обещание для любого опроса (global CT version может расти от других таблиц).
5. Checkpoint: фиксированные 105 bytes, версия и SHA-256 checksum для случайной порчи, полное сохранение epoch/table/begin/base/window/after/operation. Структурно невозможная partial continuation отклоняется. Checksum не аутентифицирует, checkpoint не receipt. Сохранять атомарно вместе с успешно опубликованной проекцией, identity БД и view; без совпадения — bootstrap. SQL min/current проверяются как прежде.

Подготовлены 6 адресных xUnit cases (checkpoint/порча, invalid continuation, bounded input, combined payload, exact UTF-16, scope oracle). Существующий Pilot same-COMMIT paging case дополнен checkpoint roundtrip перед продолжением. Сборка, xUnit, SQL, WPF и allocation/latency measurements в текущей среде не выполнены: .NET SDK/Windows/Pilot недоступны. Прежние 68/68 SQL результаты относятся к прежнему коммиту, не к этим изменениям.

Открыто: реальная атомарная persistence проекции/checkpoint, reconnect/UI publication, retention, тест фактического idle command count, GC/производительность, остальные adapters, FIFO и приёмка. Статусы не повышены; 20 PARTIAL/34 NOT STARTED/0 DONE.
