using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// Creates and removes ONLY uniquely named GmcSmetaPilot_* databases on the ephemeral CI server.
/// Never connects to or modifies a production database. Linux Core-only test, no WPF needed.
/// </summary>
internal static class Program
{
    private static void Check(bool result, string reason)
    {
        if (!result) throw new Exception("SQL pilot regression: " + reason);
    }

    private static void Expect<T>(Action action, string reason) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name + ": " + reason);
    }

    private static string CreatePilot(SqlConnectionStringBuilder master, string name)
    {
        if (!name.StartsWith("GmcSmetaPilot_", StringComparison.Ordinal) ||
            !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new InvalidOperationException("Illegal CI database name.");
        using (var conn = new SqlConnection(master.ConnectionString))
        {
            conn.Open();
            using var cmd = new SqlCommand($"CREATE DATABASE [{name}]", conn);
            cmd.CommandTimeout = 45;
            cmd.ExecuteNonQuery();
        }
        var builder = new SqlConnectionStringBuilder(master.ConnectionString)
        {
            InitialCatalog = name,
            ConnectTimeout = 10
        };
        using (var conn = new SqlConnection(builder.ConnectionString))
        {
            conn.Open();
            using var cmd = new SqlCommand(
                "CREATE TABLE dbo.meta([key] nvarchar(128) NOT NULL PRIMARY KEY, " +
                "[value] nvarchar(128) NOT NULL); " +
                "INSERT INTO dbo.meta ([key],[value]) VALUES (N'schema_version',N'28')", conn);
            cmd.ExecuteNonQuery();
        }
        return builder.ConnectionString;
    }

    private static void DropPilot(SqlConnectionStringBuilder master, string name)
    {
        if (!name.StartsWith("GmcSmetaPilot_", StringComparison.Ordinal)) return;
        try
        {
            SqlConnection.ClearAllPools();
            using var conn = new SqlConnection(master.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(
                $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}];", conn);
            cmd.CommandTimeout = 45;
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex) { Console.Error.WriteLine("CI cleanup warning: " + ex.Message); }
    }

    private static int Main()
    {
        var source = Environment.GetEnvironmentVariable("GMC_LETTERS_CI_SQL_SERVER");
        if (string.IsNullOrWhiteSpace(source))
        {
            Console.Error.WriteLine("GMC_LETTERS_CI_SQL_SERVER is required (isolated CI SQL Server only).");
            return 2;
        }
        var builder = new SqlConnectionStringBuilder(source)
        {
            InitialCatalog = "master", ConnectTimeout = 5
        };
        var ready = false;
        for (var i = 0; i < 35; i++)
        {
            try { using var probe = new SqlConnection(builder.ConnectionString); probe.Open(); ready = true; break; }
            catch (SqlException) { Thread.Sleep(2000); }
        }
        if (!ready) throw new TimeoutException("Ephemeral SQL Server container did not start.");
        var root = Guid.NewGuid().ToString("N")[..9];
        var firstName = "GmcSmetaPilot_LettersCI_" + root;
        var secondName = "GmcSmetaPilot_RestoreCI_" + root;
        var createdFirst = false;
        var createdSecond = false;
        var passed = 0;
        try
        {
            var connection = CreatePilot(builder, firstName);
            createdFirst = true;
            // Deliberately partial protocol in a newly provisioned disposable CI database.
            using (var probe = new SqlConnection(connection))
            {
                probe.Open();
                using (var create = new SqlCommand("CREATE TABLE dbo.gmc_write_operations(probe_id int NOT NULL);", probe))
                    create.ExecuteNonQuery();
                try
                {
                    var blocked = false;
                    try { _ = new SqlServerLetters(connection); }
                    catch (SqlException ex) when (ex.Number == 51006) { blocked = true; }
                    Check(blocked, "a partial protocol footprint must block runtime letter DDL");
                    using var untouched = new SqlCommand(
                        "SELECT CASE WHEN OBJECT_ID(N'dbo.gmc_letters',N'U') IS NULL THEN 1 ELSE 0 END;", probe);
                    Check(Convert.ToInt32(untouched.ExecuteScalar(), CultureInfo.InvariantCulture) == 1,
                        "letter DDL ran against a partial protocol");
                }
                finally
                {
                    using var remove = new SqlCommand("DROP TABLE dbo.gmc_write_operations;", probe);
                    remove.ExecuteNonQuery();
                }
            }
            passed++;
            var sql = new SqlServerLetters(connection);
            _ = new SqlServerLetters(connection); // repeated migration must be safe
            Check(sql.List().Count == 0, "new schema is not empty");
            passed++;

            var concurrent = new ConcurrentBag<LetterDocument>();
            Parallel.For(0, 10, _ =>
            {
                // Two+ independent clients allocate the same calendar day in parallel.
                concurrent.Add(new SqlServerLetters(connection).Create());
            });
            var all = concurrent.ToArray();
            Check(all.Length == 10 &&
                  all.Select(x => x.Number).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 10,
                  "two or more clients received duplicate outgoing numbers");
            passed++;

            var primary = sql.Get(all[0].Id);
            primary.Subject = "Согласование инженерных систем";
            primary.Body = "<p>Просим согласовать изменения.</p>";
            primary.Recipient = "ООО Заказчик";
            primary.Sender = "ООО ГМЦ";
            primary.Signer = "Руководитель — Иванов";
            sql.Save(primary);
            var reopened = new SqlServerLetters(connection).Get(primary.Id);
            Check(reopened.Subject == primary.Subject && reopened.Revision == primary.Revision,
                "roundtrip or revision lost after reopening");
            passed++;

            var stale = sql.Get(primary.Id);
            reopened.Subject = "Версия A";
            sql.Save(reopened);
            stale.Subject = "Версия B";
            Expect<DBConcurrencyException>(() => sql.Save(stale), "stale writer must not overwrite changes");
            Check(sql.Get(primary.Id).Subject == "Версия A", "failed conflict rolled back valid data");
            passed++;

            var manual = sql.Get(all[1].Id);
            manual.NumberAuto = false;
            manual.Number = "Мой-123";
            sql.Save(manual);
            var duplicate = sql.Get(all[2].Id);
            duplicate.NumberAuto = false;
            duplicate.Number = "мой-123";
            duplicate.Date = manual.Date;
            var duplicateRevision = duplicate.Revision;
            var duplicateReleases = duplicate.Releases.ToArray();
            var rejectedRelease = new LetterRelease($"exports/{duplicate.Id:N}/rejected",
                LettersRules.Fingerprint(duplicate), false, new string('b', 64));
            var duplicateRejectedBySql = false;
            try { sql.Save(duplicate, rejectedRelease); }
            catch (InvalidOperationException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            { duplicateRejectedBySql = true; }
            Check(duplicateRejectedBySql, "duplicate must fail at SQL after release staging");
            var persistedDuplicate = sql.Get(duplicate.Id);
            Check(persistedDuplicate.Number != duplicate.Number &&
                  persistedDuplicate.Revision == duplicateRevision &&
                  persistedDuplicate.Releases.SequenceEqual(duplicateReleases), "duplicate transaction did not roll back");
            Check(duplicate.Revision == duplicateRevision && duplicate.Releases.SequenceEqual(duplicateReleases),
                "rejected release leaked transaction-only metadata into the editor");
            passed++;

            var auto = sql.Get(all[3].Id);
            var date = LettersRules.ParseDate(auto.Date).AddDays(1);
            auto.Date = date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            sql.Save(auto);
            Check(auto.Number.StartsWith(date.ToString("dd.MM-", CultureInfo.InvariantCulture), StringComparison.Ordinal),
                "date change did not allocate a new daily number");
            passed++;

            // Advisory preview must not wait on another writer's year lock.
            // No rows are locked by the holder; actual Save retains its exclusive gate.
            using (var holder = new SqlConnection(connection))
            {
                holder.Open();
                using var hold = holder.BeginTransaction();
                try
                {
                    using var acquire = new SqlCommand(
                        "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@name,@LockMode='Exclusive'," +
                        "@LockOwner='Transaction',@LockTimeout=0; SELECT @r;", holder, hold);
                    acquire.Parameters.AddWithValue("@name", "GMC.Letters.Number." + date.Year);
                    Check(Convert.ToInt32(acquire.ExecuteScalar(), CultureInfo.InvariantCulture) >= 0,
                        "second client did not obtain numbering lock");
                    var suggested = Task.Run(() => sql.SuggestNumber(auto.Date, auto.Id))
                        .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    Check(suggested.StartsWith(date.ToString("dd.MM-", CultureInfo.InvariantCulture), StringComparison.Ordinal),
                        "number preview failed without reserving the year");
                }
                finally { hold.Rollback(); }
            }
            passed++;

            var releaseDocument = sql.Get(primary.Id);
            var snapshot = LettersRules.Fingerprint(releaseDocument);
            var relPath = $"exports/{primary.Id:N}/sql-integration-test";
            var release = new LetterRelease(relPath, snapshot, false, new string('a', 64));
            sql.Save(releaseDocument, release);
            var forged = sql.Get(primary.Id);
            forged.Subject += " changed after release";
            forged.Status = "Отправлено";
            forged.Sent = new LetterSending { Date = forged.Date, Channel = "ЭДО", Destination = "Заказчик", Release = relPath };
            Expect<InvalidOperationException>(() => sql.Save(forged), "direct Save must not bypass release fingerprint");
            Check(sql.Get(primary.Id).Sent is null, "invalid send must not reach DB");
            var revisionBeforeSend = releaseDocument.Revision;
            using (var probe = new SqlConnection(connection))
            {
                probe.Open();
                using (var install = new SqlCommand("""
                    CREATE TRIGGER dbo.test_letter_sending_after_insert ON dbo.gmc_letter_sending AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE s SET destination=s.destination + N' '
                        FROM dbo.gmc_letter_sending s INNER JOIN inserted i ON i.letter_id=s.letter_id;
                    END
                    """, probe))
                    install.ExecuteNonQuery();
                try
                {
                    Expect<DBConcurrencyException>(
                        () => sql.MarkSent(releaseDocument, releaseDocument.Date, "ЭДО", "Заказчик", relPath),
                        "sending must roll back when a trigger alters even one trailing code unit");
                    Check(releaseDocument.Sent is null && releaseDocument.Revision == revisionBeforeSend &&
                        sql.Get(primary.Id).Sent is null && sql.Get(primary.Id).Revision == revisionBeforeSend &&
                        sql.ReadHistory(primary.Id).All(h => h.Revision <= revisionBeforeSend),
                        "sending rollback must preserve the editor state, SQL revision and history");
                    using var read = new SqlCommand(
                        "SELECT COUNT(*) FROM dbo.gmc_letter_sending WHERE letter_id=@id", probe);
                    read.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = primary.Id;
                    Check((int)read.ExecuteScalar()! == 0, "sending row survived rollback");
                }
                finally
                {
                    using var remove = new SqlCommand("DROP TRIGGER dbo.test_letter_sending_after_insert", probe);
                    remove.ExecuteNonQuery();
                }
            }
            sql.MarkSent(releaseDocument, releaseDocument.Date, "ЭДО", "Заказчик", relPath);
            Check(sql.Get(primary.Id).Status == "Отправлено" && releaseDocument.Sent?.Release == relPath &&
                releaseDocument.Revision == revisionBeforeSend + 1, "sending status was not committed and published");
            passed++;

            var sent = sql.Get(primary.Id);
            sent.Subject += " CHANGED";
            Expect<InvalidOperationException>(() => sql.Save(sent), "sent letter must be immutable");
            Check(sql.Get(primary.Id).Subject == "Версия A", "sent mutation reached DB");
            passed++;

            var copy = sql.Copy(primary.Id);
            Check(copy.Id != primary.Id && copy.Sent is null && copy.Files.Count == 0 &&
                  copy.Releases.Count == 0 && copy.Number != sent.Number &&
                  copy.Status == "Черновик", "sent copy inherited protected state");
            passed++;

            var history = sql.ReadHistory(primary.Id);
            Check(history.Count >= 3 && history.All(h => h.Revision > 0),
                "history snapshots were not preserved");
            passed++;

            // The archive backup must pair document revisions and history.
            // First exercise the default legacy database (Snapshot is not enabled).
            var legacyCapture = SqlServerLettersBackup.Capture(connection);
            Check(legacyCapture.Letters.Count == sql.List().Count &&
                  legacyCapture.History.Count == SqlServerLettersBackup.ExportHistory(connection).Count &&
                  legacyCapture.Letters.All(d => legacyCapture.History.Where(h => h.LetterId == d.Id)
                      .Max(h => h.Revision) == d.Revision),
                "legacy backup returned inconsistent letter/history revisions");
            passed++;

            // Enable Snapshot ONLY on this disposable CI-owned database.
            using (var setup = new SqlConnection(connection))
            {
                setup.Open();
                using var enable = new SqlCommand($"ALTER DATABASE [{firstName}] SET ALLOW_SNAPSHOT_ISOLATION ON", setup);
                enable.ExecuteNonQuery();
            }
            SqlServerLettersBackup.ArchiveSnapshot captured;
            using (var writer = new SqlConnection(connection))
            {
                writer.Open();
                using var pending = writer.BeginTransaction();
                try
                {
                    using var update = new SqlCommand(
                        "UPDATE dbo.gmc_letters SET revision=revision+1 WHERE id=@id", writer, pending);
                    update.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = primary.Id;
                    Check(update.ExecuteNonQuery() == 1, "backup probe did not hold the letter row");
                    captured = Task.Run(() => SqlServerLettersBackup.Capture(connection))
                        .WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                    Check(captured.Letters.Single(d => d.Id == primary.Id).Revision ==
                          legacyCapture.Letters.Single(d => d.Id == primary.Id).Revision,
                        "snapshot backup waited for or exposed an uncommitted writer");
                }
                finally { pending.Rollback(); }
            }
            Check(captured.Letters.All(d => captured.History.Where(h => h.LetterId == d.Id)
                      .Max(h => h.Revision) == d.Revision),
                "snapshot backup mixed letter/history revisions");
            passed++;

            var restoreConnection = CreatePilot(builder, secondName);
            createdSecond = true;
            var archive = captured.Letters;
            var historyEntries = captured.History;
            var releases = captured.Releases;
            Check(releases.Count == 1 && releases.Single() ==
                  new SqlServerLettersBackup.ReleaseRecord(primary.Id, relPath, snapshot, new string('a', 64), false),
                "backup lost exact SQL release receipt");
            // The archive is already installed. Exercise direct write calls, not
            // the missing-schema installer, against a partial protocol footprint.
            var emptyRestore = new SqlServerLetters(restoreConnection);
            Check(emptyRestore.List().Count == 0, "archive fixture was not installed empty");
            using (var probe = new SqlConnection(restoreConnection))
            {
                probe.Open();
                using (var create = new SqlCommand("CREATE TABLE dbo.gmc_write_operations(probe_id int NOT NULL);", probe))
                    create.ExecuteNonQuery();
                try
                {
                    void RequireProtocolRejection(Action mutate)
                    {
                        try { mutate(); }
                        catch (InvalidOperationException error) when (
                            error.Message.Contains("неполную установку", StringComparison.Ordinal)) { return; }
                        throw new InvalidOperationException("The ready archive writer skipped legacy protocol admission.");
                    }
                    var attempted = new LetterDocument { Subject = "Partial protocol must refuse this draft" };
                    RequireProtocolRejection(() => emptyRestore.Save(attempted));
                    RequireProtocolRejection(() => SqlServerLettersBackup.Restore(
                        restoreConnection, archive, historyEntries, releases));
                    Check(emptyRestore.List().Count == 0, "denied writes changed the ready archive");
                }
                finally
                {
                    using var remove = new SqlCommand("DROP TABLE dbo.gmc_write_operations;", probe);
                    remove.ExecuteNonQuery();
                }
            }
            passed++;
            SqlServerLettersBackup.Restore(restoreConnection, archive, historyEntries, releases);
            var restored = new SqlServerLetters(restoreConnection);
            Check(restored.List().Count == archive.Count &&
                  restored.Get(primary.Id).Status == "Отправлено" &&
                  restored.ReadHistory(primary.Id).Count == history.Count,
                  "restore lost sending, history or letters");
            Expect<InvalidOperationException>(
                () => SqlServerLettersBackup.Restore(restoreConnection, archive, historyEntries, releases),
                "restore must refuse non-empty SQL archive");
            passed++;

            Console.WriteLine($"LETTERS REAL SQL SERVER PILOT CHECKS PASSED: {passed}/{passed}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("LETTERS REAL SQL SERVER PILOT CHECK FAILED: " + ex);
            Console.Error.WriteLine($"Successful SQL checks before failure: {passed}");
            return 1;
        }
        finally
        {
            if (createdSecond) DropPilot(builder, secondName);
            if (createdFirst) DropPilot(builder, firstName);
        }
    }
}
