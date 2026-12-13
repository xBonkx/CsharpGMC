# S-1.42/.43 — независимость двух SQL-процессов

13.12.2026 · PARTIAL. [План](SQL_CONCURRENCY_TODO_20261213.md). Проверен backend через два отдельных dotnet процесса; это ещё не два WPF-клиента и не сеть.36 PARTIAL/18 NOT STARTED/0 CODE READY/0 DONE.

Parent выполняет настоящий SqlNoteWriteAdapter и намеренно удерживает весь доказанный logical scope после Validate до UPDATE. Child — новый процесс той же test assembly, со своей session/operation и независимо прочитанным frozen original. Для разных документов, разных строк одной сметы и note/purchase_price одной строки child получил ACK и завершился **до** освобождения parent scope. Проверены process ID, operation/session identity и оба окончательных SQL значения. Используются реальные note/numeric key adapters и общий executor, не синтетическая замена записи.

Same-cell: child сам считывает original, сигнализирует о его фиксации, затем выполняет свой CAS. Parent завершается с ACK, child получает Rejected/Isolated с точным original/current/entered. Победившее SQL значение сохранено. Исходный снимок child не передаётся готовым от parent и не перечитывается после ожидания SQL lock.

Child entrypoint допускает только Integrated Security на собственном GmcSqlConcur LocalDB, точное имя GmcSmetaPilot_SqlConcur из nonce и проверку nonce/database/server provenance до domain API. Доступны только два фиксированных поля. Каждый дочерний процесс ограничен временем; finally освобождает parent и дожидается своего child, при зависании завершает только созданный helper. Обычная работа приложения/пользовательские процессы не затрагиваются. Child JSON/ready файлы сохранены вместе с fixture; provider trace parent не включает команды другого процесса, поэтому новые cases не используются для сравнения command count/latency.

Итог185/185 combined protocol SQL PASS (181 прежних +4 cross-process). Артефакты: `baseline-20261213T115448Z/baseline.json`, `separate-process-final.log`; LocalDB `GmcSqlConcur_acd41f5a`, DB `GmcSmetaPilot_SqlConcur_aff776cbe660`, base f96131f7 + данный patch. Retained/stopped, hosts untouched; полный suite не запускался. Промежуточный compile error shadowed reader в новом case исправлен до итогового PASS.

Открыто: WPF publication/FIFO/history integration, schema31/32 и cutover, другие виды действительно связанных правок, реальные deadlocks/transport COMMIT failure и повторяемые performance/wait измерения. Успех этих ограниченных writers не доказывает независимость всех старых операций, которые пока сохраняют meta.rev.
