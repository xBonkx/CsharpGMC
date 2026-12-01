# НЕАКТИВНО: механика отложена владельцем 01.12.2026

01.12.2026 — Область активного TODO: АОСР/ПТО, его сертификаты/реестры, паспорта, склад и учёт/реестр металла отложены по прямому решению владельца. Их отдельные задачи сняты с активных списков; из смешанных критериев исключены эти механики. Не брать их в работу и не возвращать до отдельного запроса. Прежние статусы и критерии: [архив области](DEFERRED_PTO_METAL_20261201.md). Исторические упоминания ниже не являются новым поручением.

# GMC-Смета №14 — перенос исполнительной документации / ПТО

28.11.2026 ChatGPT/main (base 48b9071) — AGR-08/11 PARTIAL: new PTO packages read active explicit same-object agreement number/date and parties on schema 32; selected annex/DS ID remains the source of quantities, its own number retained in label. Missing/archived/cross-object mapping blocks new package; incomplete legal fields remain blank for manual review, not copied from legacy annex or object profile. Object-only and legacy paths retained; no existing snapshots rewritten, no planned work dates inserted as actual dates. Picker identity revalidated and object/requisites/positions read within one revision fence. Five domain cases and one source guard added, not run; static review only. Remaining: real schema 28/32 SQL, two clients, PTO preview/print and archived snapshots. No DB/schema/financial calculations/icons/release changes.

28.11.2026 ChatGPT/main (base a9f1c79) — AGR-07/08/11 PARTIAL: PTO KS selection captures a stable SQL revision, raw positive work rows (source IDs and quantity format retained) and single-act print snapshot share that revision; recheck after XLSX render before archive attachment. Removed grouped KS-3 read from PTO VOR; single-act export keeps existing opening/ownership guards. VOR template resolution uses selected act only even in a mixed-form group; no change to official KS-3 grouping or finance. One source regression and two offline XLSX roundtrip scenarios added, not run; static review only. Remaining: real SQL two-client changes during selection/read/render, archive failures, Windows XLSX/GUI. No DB, schema, icons or release changes. Scope is snapshot consistency, not a transaction spanning SMB/PTO attachment publication; an edit after the last revision check can still occur.

Срез 21.11.2026 · Python-эталон: python/sql-server-current/smeta/pto/
Ветка feature/pto-parity от main bac70e0a. Только Microsoft SQL Server (GmcSmetaPilot_* для всех записей и DDL); исторический pto.sqlite3 не открывается.

## Матрица Python → C#

| Операция Python | Система C# | Тест / статус |
|---|---|---|
| Режим ПТО | MainWindow.Pto.cs, PtoUserSettings.Enabled | Ручной UX |
| Список комплектов, поиск, статусы | PtoWindow.xaml(.cs) | Windows UI |
| АОСР по объекту, договору/ДС | PtoSqlSource.Snapshot, SqlServerPto.Save | SQL |
| Пять вкладок редактора | PtoEditorWindow.xaml(.cs) | Windows UI |
| 28 основных реквизитов и подписанты | PtoRules.Fields, PtoEditorWindow | xUnit, Excel |
| Уникальный номер, копирование с очисткой дат и работ | PtoRules/SqlServerPto.Copy | SQL concurrency |
| История версий / optimistic revision | SqlServerPto.History, gmc_pto_history | SQL |
| Реквизиты объекта, отдельные заготовки ПТО | PtoSqlSource, PtoWindow.ObjectCard_Click | SQL |
| Работы договора, реальные количества КС | PtoSqlSource, KsVorForms.Create | SQL / ручная проверка |
| Внешняя ВОР, лист, строка и явная карта столбцов | PtoVor, PtoVorWindow (некорректные объёмы и дубли исключаются с предупреждением) | Windows XLSX |
| Оригинал XLSX АОСР с ячейками/слияниями | PtoExcel, embedded aosr.xlsx | Windows XLSX |
| Оригинал реестра XLSX, отдельный реестр при >5 качества | PtoExcel, embedded registry.xlsx | Windows XLSX |
| Перечень исполнительных схем, реестр сертификатов, перечень для сдачи | PtoExcel.CreateIndex из оригинального registry.xlsx | Windows XLSX |
| Сертификаты, декларации, паспорта, отказные документы | PtoCertificatesWindow, SqlServerPto, PtoArchive | SQL / Windows UI |
| Отметка проверки только вручную | PtoCertificate.Verified, PtoPackage.ManualReview | xUnit |
| SHA-256 приложений, включение, порядок, системы схем | PtoArchive, PtoEditorWindow | Windows/UI |
| Проверка перед выпуском (ошибки и предупреждения) | PtoRules.Check, PtoArchive.Inspect | xUnit |
| Папка сдачи, опись SHA, исключение файлов | PtoArchive.BuildDelivery | Windows / ручная проверка |
| Общий PDF качества с закладками и проверкой страниц | PtoArchive.MergeQuality | Windows PDF + pypdf |
| SQL Server только на тестовой базе | SqlServerPto, SqlServerPtoBackup | SQL |
| SQL версии, архивы и библиотека | 5 таблиц dbo.gmc_pto_* | SQL |
| Безопасная ZIP-копия и восстановление в пустую БД/папку | PtoBackup, SqlServerPtoBackup | SQL + Windows ZIP (traversal/symlink/duplicate) |
| Исторический pto.sqlite3 | В рабочей версии отсутствует | Офлайн-конвертер отдельно |

## Схема SQL

- gmc_pto_packages: сериализованный снимок АОСР с объектом/договором, номером, статусом и revision. Встроенные JSON-массивы: приложения, исходные работы, выбранные системы, снимки сертификатов, вручную заданный порядок.
- gmc_pto_history: каждое подтверждённое изменение/удаление.
- gmc_pto_certificates: глобальная библиотека подтверждающих PDF, SHA и revision.
- gmc_pto_object_profiles: проектная/подписная заготовка на объект, не меняет базовые объекты.
- gmc_pto_releases: история каталогов выпусков, контрольный SHA описи.

Отчётный номер уникален в пределах object_id по SQL индексу, с сериализуемой транзакцией, SQL sp_getapplock и контролем ревизии. Конкурентная запись не перетирает другой клиент. Ни одна операция ПТО не делает UPDATE финансовых таблиц.

## Файловые архивы

Оригиналы вложений копируются под UUID-именами в files/ и сохраняют SHA. Пользовательский общий каталог выбирается отдельно; для нескольких компьютеров необходимо одно защищённое сетевое хранилище с одними путями и SMB ACL. Исключённые документы не попадают в реестры и сборку, но оригиналы не уничтожаются.

Выпуск составляется в отдельной временной папке и публикуется переносом только после проверок всех файлов. Состав: АОСР XLSX, общий реестр XLSX, перечень исполнительных схем, реестр сертификатов и паспортов, перечень документов для сдачи, реестр качества при более пяти включённых документах, все включённые оригиналы, объединённый PDF документов о качестве (если есть) с закладками и JSON-опись с SHA каждого файла. Копии не сохраняют электронные подписи оригинальных PDF.

ZIP v2 содержит JSON из SQL Server, файлы, пользовательские шаблоны и выпуски. Восстановление допускается исключительно в пустые таблицы ПТО базы GmcSmetaPilot_* и новую пустую папку, с проверкой путей/ссылок/размера и SHA до SQL-коммита. Объекты с исходными object_id должны уже существовать в целевой пилотной SQL базе.

## Ограничения и приёмка

- Встроенный режим ПТО — локальный UI-переключатель, как в Python, а не замена разрешения SQL Server. Реальное разделение полномочий обеспечивается отдельным логином/ролями SQL и SMB ACL. Автоматическое серверное разграничение прав ПТО в этой ветке не введено.
- Общее редактирование основных реквизитов объекта остаётся в штатной карточке объекта; окно ПТО изменяет только свои заготовки. Уже выпущенные акты не переписываются после исправления объекта.
- В отличие от Python, сертификат проверяется по файлу при загрузке; страницы PDF не угадываются. Применимость материалов, полномочия подписантов, содержание схем остаются только для ручной проверки.
- История выпусков хранится в SQL, требуется доработать отдельное удобное окно просмотра выпусков и ручную проверку восстановления из реального архива.
- Отдельный офлайн-импорт из исторического pto.sqlite3 пока не реализован. SQLite никогда не должен становиться runtime backend C#.
- Проверка ZIP подтверждает защиту от ../, дублированных имён и symlink в автоматизированном Windows-тесте; фактическое ZIP+SQL-восстановление в файловую папку на SMB остаётся ручной приёмкой.
- Не выполнен ручной UI тест на одном пилотном объекте при 1920x1080 и 1366x768, реальные шаблоны/печать в Microsoft Excel, SMB, сквозное добавление ВОР из КС и подписи. Статус полной production-приёмки остаётся открытым.
- Автоматические тесты: PtoRulesTests, GmcSmeta.Pto.Checks, GmcSmeta.Pto.SqlChecks; Windows/SQL workflow: .github/workflows/pto-parity.yml. Цифры указывать только по завершённым CI.
- PR не сливать самостоятельно: координатор выполняет интеграцию в main. Рабочую базу не изменять.
