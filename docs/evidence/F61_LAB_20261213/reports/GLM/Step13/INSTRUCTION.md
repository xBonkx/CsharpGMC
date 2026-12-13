# Продолжение после13c

Сначала WORK_LOG.md, HANDOFF_STATE.json, LAB_CONSTRAINTS.json, затем RESULT.md. Source/GLM = текущий кандидат Step4+6b+8+12+13c. Установку/Git/релиз не делать без отдельного указания. Работать только в лаборатории; hosts не менять, базы не удалять.

Финальные два клиента в разных сметах (пройдено, без изменения повторять не нужно):

```powershell
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep13c/app -Check TwoClientMaterials -SqlPooling Enabled
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep13c/app -Check TwoClientSummary -SqlPooling Enabled
```

По одной команде за раз. Каждый coordinator запускает2 независимых WPF-процесса/desktop/profile на ноутбуке, документы1/2, общей owned SQL-lock задержкой синхронизирует принятие input, затем проверяет запись после навигации и Undo. Fixture сохраняется. Обработчик приложения при pending остаётся защищённым, успешный drain освобождает ненужный guard старой view.

BackgroundMaterials/BackgroundSummary — одноклиентная реальная SQL-lock проверка. AdmissionMaterials/AdmissionSummary — только настоящий UI при simulated application-gate wait с отклонением до SQL; не выдавать этот вариант за реальную SQL запись. Startup/FirstMaterials/FirstTotals/MaterialsCache — прежние read-only сценарии.

Два fixture различны: read-only metadata Manual/retained-fixture.json; write metadata Manual/retained-write-fixture.json. Write-прогоны автоматически используют второй. Пароль только Private и env дочернего процесса, не argv/отчёт/архив. Port14333, строгий TLS, имя WIN-PJILKU9M5U1, не TrustServerCertificate=True.

Dirty=true означает незавершённое восстановление owned write fixture: **не повторять**, не удалять базу и не править ownership-файл для обхода guard. Сначала сохранить логи и сравнить before/current snapshots. Explicit restore-diagnostic был одноразовым bounded recovery первого неудачного теста: только известные synthetic purchase_price inputs и existing CAS; не применять его к рабочим данным/произвольным отличиям и не запускать автоматически. Без точного ownership/состава изменений разбирать причину, а не угадывать восстановление.

Сохранённые statuses:202 initial tests PASS,41 close/recovery PASS,65 final lifecycle PASS (наборы пересекаются); одиночные реальные сценарии PASS; промежуточный13b двухклиентный Materials PASS; финальный13c Materials+Summary оба PASS с восстановлением обоих snapshots. Не повторять эти блоки без причины. Исторический первый TwoClientMaterials остаётся BLOCKED с отдельным audit восстановления.

Остаток: релизная интеграция/полный комплект отдельно; прочие массовые операции вне этого cell-edit/navigation шага. Общую приёмку F61 не объявлять закрытой. Следующее улучшение выбирать по WORK_LOG, не возвращаться к уже доказанной способности ordinary queues принимать следующую ячейку как к неизученной гипотезе.
