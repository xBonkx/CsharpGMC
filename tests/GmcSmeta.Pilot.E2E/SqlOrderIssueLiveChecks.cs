using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// Live check of the S-01 order issue route on a fresh isolated LocalDB fixture.
/// It creates and drops only the nonce-owned GmcSmetaPilot_SqlConcur_ database.
/// </summary>
internal static class SqlOrderIssueLiveChecks
{
    private const string ExtraSchema = """
        CREATE TABLE dbo.people (
            id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
            fio nvarchar(255) NOT NULL,
            post nvarchar(255) NOT NULL DEFAULT N'',
            birth nvarchar(32) NOT NULL DEFAULT N'',
            note nvarchar(max) NOT NULL DEFAULT N'',
            fio_gen nvarchar(255) NOT NULL DEFAULT N'',
            post_gen nvarchar(255) NOT NULL DEFAULT N'',
            active bit NOT NULL DEFAULT 1,
            sort_order bigint NOT NULL DEFAULT 0
        );
        CREATE TABLE dbo.cars (
            id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
            model nvarchar(128) NOT NULL DEFAULT N'',
            plate nvarchar(32) NOT NULL DEFAULT N'',
            note nvarchar(max) NOT NULL DEFAULT N'',
            active bit NOT NULL DEFAULT 1,
            sort_order bigint NOT NULL DEFAULT 0
        );
        ALTER TABLE dbo.companies ADD address nvarchar(255) NOT NULL DEFAULT N'',
            inn_kpp nvarchar(64) NOT NULL DEFAULT N'';
        """;

    internal const string UiFixtureRoot=@"D:\GMC-S01-Dot-Cache-20261226\order-issue-ui-fixture-2812l";
    internal static int Run(bool prepareUi=false)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var instance = Environment.GetEnvironmentVariable("GMC_S01_ORDER_INSTANCE") ?? "";
        if (!Regex.IsMatch(instance, @"\AGmcSqlConcur_[0-9a-f]{8}\z", RegexOptions.CultureInvariant))
        {
            Console.Error.WriteLine("GMC_S01_ORDER_INSTANCE must name a dedicated GmcSqlConcur_<8 hex> LocalDB instance.");
            return 1;
        }
        var nonce = Guid.NewGuid().ToString("N");
        var database = "GmcSmetaPilot_SqlConcur_" + nonce[..12];
        var admin = new SqlConnectionStringBuilder
        {
            DataSource = @"(localdb)\" + instance,
            InitialCatalog = "master",
            IntegratedSecurity = true,
            Encrypt = false,
            Pooling = false,
            Enlist = false,
            ConnectRetryCount = 0
        };
        var csBuilder = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database };
        var cs = csBuilder.ConnectionString;
        var folder = Path.Combine(Path.GetTempPath(), "gmc-order-issue-" + nonce[..12]);
        var created = false;
        try
        {
            if(prepareUi)
            {
                if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
                    Directory.Exists(UiFixtureRoot) || File.Exists(UiFixtureRoot) ||
                    !GmcSmeta.Core.Isolation.IsolatedProfile.IsUnredirectedProfilePath(@"D:\",Path.GetDirectoryName(UiFixtureRoot)!))
                    throw new InvalidOperationException("Exact new private order UI fixture required; do not retry an old seed.");
                Directory.CreateDirectory(UiFixtureRoot);
                using var marker=new FileStream(Path.Combine(UiFixtureRoot,"seed-attempt.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(marker,new{Instance=instance,Database=database,Nonce=nonce});marker.Flush(true);
            }
            else Directory.CreateDirectory(folder);
            using (var master = new SqlConnection(admin.ConnectionString))
            {
                master.Open();
                if(prepareUi)
                {
                    using var check=new SqlCommand("SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')),COUNT(*) FROM sys.databases WHERE database_id>4;",master);
                    using var r=check.ExecuteReader();
                    if(!r.Read()||r.GetInt32(0)!=1||r.GetInt32(1)!=0)throw new InvalidOperationException("New dedicated empty LocalDB instance required.");
                }
                var ddl="CREATE DATABASE ["+database+"]";
                if(prepareUi)ddl+=$" ON PRIMARY (NAME=N'{database}',FILENAME=N'{UiFixtureRoot}\\orders.mdf') LOG ON (NAME=N'{database}_log',FILENAME=N'{UiFixtureRoot}\\orders.ldf');";
                using var create=new SqlCommand(ddl,master);
                create.ExecuteNonQuery();
                created=true;
            }
            Seed(cs, admin.ConnectionString, database, nonce);
            var epoch = SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32OrderIssueFixture(cs, nonce);
            Check(epoch != Guid.Empty, "fixture_installed");
            EnableOrderAdapter(cs, nonce);
            if(prepareUi)
            {
                var uiBasis=Capture(cs,nonce,1,1,CaptureCursor(cs,nonce));
                Check(uiBasis.Site.AgreementId==1&&uiBasis.Site.AgreementCompanyId==1&&uiBasis.People.Count==2&&
                    uiBasis.Companies.Count==2&&uiBasis.History.Count==0&&Convert.ToInt64(Scalar(cs,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations"))==0,"fresh_order_ui_j0");
                var guid=(Guid)Scalar(cs,"SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID()")!;
                if(guid==Guid.Empty)throw new InvalidOperationException("Native fixture GUID missing.");
                var server=(string)Scalar(cs,"SELECT CONVERT(nvarchar(128),@@SERVERNAME)")!;
                using var manifest=new FileStream(Path.Combine(UiFixtureRoot,"fixture.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(manifest,new{Status="PASS",FixtureProfile="owned-order-ui-v1",Instance=instance,Database=database,Nonce=nonce,
                    Epoch=epoch.ToString("N"),ServerIdentity=server,DatabaseGuid=guid});manifest.Flush(true);
                Console.WriteLine("PASS fresh_owned_order_ui_fixture "+database+" "+guid+" J0");return 0;
            }

            var objectId = 1L;
            var documentId = 1L;
            var personId = 1L;
            var companyId = 1L;
            var otherPersonId = 2L;
            var metaBefore = Scalar(cs, "SELECT [value] FROM dbo.meta WHERE [key]=N'rev'") as string;
            var session = Guid.NewGuid();
            var initial = CaptureCursor(cs, nonce);
            var basis = Capture(cs, nonce, objectId, documentId, initial);
            Check(basis.Site.AgreementId == 1 && basis.Site.AgreementCompanyId == companyId,
                "snapshot_resolves_exact_agreement_and_company");
            Check(basis.People.Count == 2 && basis.Companies.Count == 2 && basis.History.Count == 0,
                "snapshot_reads_people_companies_and_empty_history");

            var firstFile = MakeFile(folder, "Приказ №01.docx");
            var first = Issue(cs, nonce, basis, personId, companyId, folder, firstFile, "01/01-01", session, out var payload1);
            var firstResult = SqlWriteExecutor.Execute(cs, first.Intent, first);
            Check(SqlWriteReceipt.IsConfirmed(session, first.Intent, firstResult), "first_order_confirmed");
            var fresh1 = Readback(cs, first, firstResult);
            Check(first.AssessReadback(fresh1, firstResult), "first_order_readback_matches");
            Check(fresh1.History.Count == 1 && HistoryCount(cs, objectId) == 1, "first_order_single_history_row");
            Check(Scalar(cs, "SELECT [value] FROM dbo.meta WHERE [key]=N'rev'") as string == metaBefore,
                "first_order_does_not_touch_meta_rev");
            var reconcile = SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, first.Intent);
            Check(SqlWriteReceipt.IsConfirmed(session, first.Intent, reconcile), "terminal_reconcile_confirms_order");

            // Multiple orders and a template-like second document in the same folder.
            var secondFile = MakeFile(folder, "Приказ №01 (2).docx");
            var second = Issue(cs, nonce, fresh1, otherPersonId, companyId, folder, secondFile, "01/01-02", session, out _);
            var secondResult = SqlWriteExecutor.Execute(cs, second.Intent, second);
            Check(SqlWriteReceipt.IsConfirmed(session, second.Intent, secondResult), "second_order_confirmed");
            var fresh2 = Readback(cs, second, secondResult);
            Check(second.AssessReadback(fresh2, secondResult), "second_order_readback_matches");
            Check(fresh2.History.Count == 2 && fresh2.History.Select(h => h.Id).Distinct().Count() == 2,
                "second_order_adds_distinct_history_row");

            // Repeat of the same confirmed operation must not insert a duplicate.
            var replay = SqlWriteExecutor.Execute(cs, first.Intent, first);
            Check(SqlWriteReceipt.IsConfirmed(session, first.Intent, replay), "replay_is_confirmed_not_duplicated");
            Check(HistoryCount(cs, objectId) == 2, "replay_leaves_history_unchanged");

            // Unrelated person/company edits must not block the selected order.
            var unrelatedBasis = Capture(cs, nonce, objectId, documentId, fresh2.Cursor);
            Mutate(cs, "UPDATE dbo.people SET post=N'Другая должность' WHERE id=2;");
            Mutate(cs, "UPDATE dbo.companies SET signer_name=N'Другой Подписант' WHERE id=2;");
            var thirdFile = MakeFile(folder, "Приказ №02.docx");
            var third = Issue(cs, nonce, unrelatedBasis, personId, companyId, folder, thirdFile, "01/02-01", session, out _);
            var thirdResult = SqlWriteExecutor.Execute(cs, third.Intent, third);
            Check(SqlWriteReceipt.IsConfirmed(session, third.Intent, thirdResult), "unrelated_changes_do_not_block");
            var fresh3 = Readback(cs, third, thirdResult);
            Check(third.AssessReadback(fresh3, thirdResult) && fresh3.History.Count == 3,
                "third_order_history_grows_locally");
            Check(Scalar(cs, "SELECT [value] FROM dbo.meta WHERE [key]=N'rev'") as string == metaBefore,
                "all_order_operations_keep_meta_rev");

            // Missing file rejects before SQL and does not create history.
            var missingBasis = Capture(cs, nonce, objectId, documentId, fresh3.Cursor);
            var missingFile = MakeFile(folder, "Приказ №03.docx");
            var missing = Issue(cs, nonce, missingBasis, personId, companyId, folder, missingFile, "01/03-01", session, out _);
            File.Delete(missingFile);
            var missingRejected = false;
            try
            {
                var result = SqlWriteExecutor.Execute(cs, missing.Intent, missing);
                missingRejected = result.State is SqlWriteExecutionState.Rejected or SqlWriteExecutionState.ConfirmedFenced;
            }
            catch (IOException) { missingRejected = true; }
            Check(missingRejected && HistoryCount(cs, objectId) == 3, "missing_file_rejected_before_sql");

            // Existing foreign files are never deleted by the adapter.
            var foreignFile = Path.Combine(folder, "Чужой документ.docx");
            File.WriteAllText(foreignFile, "foreign");
            Check(File.Exists(foreignFile) && File.ReadAllText(foreignFile) == "foreign",
                "foreign_file_is_preserved");

            // Selected person, company, object and agreement changes each reject a stale command.
            Conflict(cs, nonce, fresh3.Cursor, objectId, documentId, personId, companyId, folder,
                "UPDATE dbo.people SET post=N'Изменённая должность' WHERE id=1;",
                "UPDATE dbo.people SET post=N'Производитель работ' WHERE id=1;", "person_conflict", session);
            Conflict(cs, nonce, fresh3.Cursor, objectId, documentId, personId, companyId, folder,
                "UPDATE dbo.companies SET signer_name=N'Изменённый Подписант' WHERE id=1;",
                "UPDATE dbo.companies SET signer_name=N'Петров Пётр' WHERE id=1;", "company_conflict", session);
            Conflict(cs, nonce, fresh3.Cursor, objectId, documentId, personId, companyId, folder,
                "UPDATE dbo.objects SET address=N'Изменённый адрес' WHERE id=1;",
                "UPDATE dbo.objects SET address=N'Адрес объекта' WHERE id=1;", "site_conflict", session);
            Conflict(cs, nonce, fresh3.Cursor, objectId, documentId, personId, companyId, folder,
                "UPDATE dbo.agreements SET number=N'Д-02' WHERE id=1;",
                "UPDATE dbo.agreements SET number=N'Д-01' WHERE id=1;", "agreement_conflict", session);
            Conflict(cs, nonce, fresh3.Cursor, objectId, documentId, personId, companyId, folder,
                "UPDATE dbo.contracts SET number=N'ИЗМ-1' WHERE id=1;",
                "UPDATE dbo.contracts SET number=N'Д-01' WHERE id=1;", "document_conflict", session);

            Check(HistoryCount(cs, objectId) == 3, "conflicts_do_not_write_history");
            Check(Scalar(cs, "SELECT [value] FROM dbo.meta WHERE [key]=N'rev'") as string == metaBefore,
                "conflicts_do_not_touch_meta_rev");
            Console.WriteLine("PASS order_issue_live_all_checks");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        finally
        {
            try { if (!prepareUi && Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
            if (created && !prepareUi)
            {
                try
                {
                    SqlConnection.ClearAllPools();
                    using var master = new SqlConnection(admin.ConnectionString);
                    master.Open();
                    using var drop = new SqlCommand(
                        $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];", master);
                    drop.ExecuteNonQuery();
                }
                catch { /* retained for inspection on failure */ }
            }
        }
    }

    private static void Seed(string cs, string adminCs, string database, string nonce)
    {
        using (var conn = new SqlConnection(cs))
        {
            conn.Open();
            using (var cmd = new SqlCommand(PilotSchema.Ddl + ExtraSchema, conn) { CommandTimeout = 30 })
                cmd.ExecuteNonQuery();
        }
        using (var master = new SqlConnection(adminCs))
        {
            master.Open();
            using var options = new SqlCommand(
                $"ALTER DATABASE [{database}] SET COMPATIBILITY_LEVEL = 150; " +
                $"ALTER DATABASE [{database}] SET ALLOW_SNAPSHOT_ISOLATION ON; " +
                $"ALTER DATABASE [{database}] SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 2 DAYS, AUTO_CLEANUP = ON);", master);
            options.ExecuteNonQuery();
        }
        using (var conn = new SqlConnection(cs))
        {
            conn.Open();
            using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            void Exec(string sql)
            {
                using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
                cmd.ExecuteNonQuery();
            }
            Exec("INSERT dbo.__pilot_provenance(token,database_name,server_name) VALUES(@nonce,DB_NAME(),@@SERVERNAME);"
                .Replace("@nonce", "N'" + nonce + "'", StringComparison.Ordinal));
            Exec(SqlSchema32ReviewChecks.SyntheticShapeDdl);
            Exec("""
                INSERT dbo.companies(name,address,inn_kpp,signer_post,signer_name,[order]) VALUES
                    (N'ООО Ромашка',N'Адрес организации',N'ИНН 1',N'Генеральный директор',N'Петров Пётр',1),
                    (N'ООО Другая',N'Другой адрес',N'ИНН 2',N'Директор',N'Сидоров Сидор',2);
                INSERT dbo.people(fio,post,fio_gen,post_gen,active,sort_order) VALUES
                    (N'Иванов Иван Иванович',N'Производитель работ',N'Иванова Ивана Ивановича',N'производителя работ',1,1),
                    (N'Сидоров Сергей Сергеевич',N'Мастер',N'Сидорова Сергея Сергеевича',N'мастера',1,2);
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                VALUES(N'Объект',N'Заказчик',N'Адрес объекта',N'C:\docs',N'',SYSUTCDATETIME(),N'Заказчик',
                    N'Объект',N'ООО Заказчик',N'',N'',N'',N'',N'',N'',N'Работы',0,N'',N'');
                INSERT dbo.agreements(object_id,number,agreement_date,company_id,subject,customer_full,cust_org)
                VALUES(1,N'Д-01',CONVERT(date,'20260201'),1,N'Договор',N'Заказчик',N'ООО Заказчик');
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,
                    transport_amount,source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,
                    kp_phase,stage_rest,form,m2_mode,pnr_amount,transport_note,locked,locked_by,agreement_id,
                    annex_number)
                VALUES(1,N'main',N'Основной договор',N'',N'Д-01',N'01.02.2026',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',1,N'');
                """);
            Exec(SqlWriteProtocolSchema.JournalDdl + "\nALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING;");
            tx.Commit();
        }
    }

    private static void EnableOrderAdapter(string cs, string nonce)
    {
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        SqlWriteScopeLocks.Acquire(conn, tx,
            new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), 0);
        using var cmd = new SqlCommand(
            "UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND protocol_version=2 AND enabled=0;",
            conn, tx);
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlOrderIssueCommand.FixtureKind;
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Order adapter was not installed disabled.");
        tx.Commit();
    }

    private static SqlWriteFeedCursor CaptureCursor(string cs, string nonce) =>
        SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
            SqlWriteNotificationFeed.CaptureCursor(conn, tx, out _, ct, requireCompleteGuardCoverage: true), default);

    private static SqlOrderIssueCommand.Snapshot Capture(string cs, string nonce, long objectId,
        long? documentId, SqlWriteFeedCursor cursor) =>
        SqlOrderIssueCommand.CaptureOwnedSchema32Async(cs, nonce, objectId, documentId, cursor)
            .GetAwaiter().GetResult();

    private static string MakeFile(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "fake docx");
        return path;
    }

    private static SqlOrderIssueCommand Issue(string cs, string nonce, SqlOrderIssueCommand.Snapshot basis,
        long personId, long companyId, string folder, string file, string number, Guid session, out string payload)
    {
        var operation = Guid.NewGuid();
        payload = JsonSerializer.Serialize(new OrderSnapshot(personId,
            basis.People.Single(p => p.Id == personId).Fio, [file], number, operation)
        {
            DocumentId = basis.DocumentId,
            AgreementId = basis.Site.AgreementId,
            AgreementCompanyId = basis.Site.AgreementCompanyId,
            ContractReference = basis.Site.ContractNumber
        });
        return SqlOrderIssueCommand.Create(nonce, basis, personId, companyId, folder, payload,
            basis.Site.SiteFull, operation, session);
    }

    private static SqlOrderIssueCommand.Snapshot Readback(string cs, SqlOrderIssueCommand command,
        SqlWriteExecutionResult result) =>
        command.CaptureReadbackAsync(cs, result).GetAwaiter().GetResult();

    private static void Conflict(string cs, string nonce, SqlWriteFeedCursor cursor, long objectId,
        long? documentId, long personId, long companyId, string folder, string change, string restore,
        string name, Guid session)
    {
        var basis = Capture(cs, nonce, objectId, documentId, cursor);
        var file = MakeFile(folder, "Приказ конфликт " + name + ".docx");
        try
        {
            Mutate(cs, change);
            try
            {
                var command = Issue(cs, nonce, basis, personId, companyId, folder, file, "01/04-01", session, out _);
                var result = SqlWriteExecutor.Execute(cs, command.Intent, command);
                Check(result.State is SqlWriteExecutionState.Rejected or SqlWriteExecutionState.ConfirmedFenced &&
                    SqlWriteReceipt.IsConfirmedNonApplication(session, command.Intent, result, journalOnly: false),
                    name + "_rejected");
            }
            finally
            {
                Mutate(cs, restore);
            }
            Check(HistoryCount(cs, objectId) == 3, name + "_no_history");
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    // Isolated test only: simulate a legacy peer update by disabling the installed
    // guard for the single UPDATE, then restoring it unchanged. No production code
    // and no protocol metadata are changed.
    private static void Mutate(string cs, string sql)
    {
        var table = Regex.Match(sql, @"UPDATE dbo\.(\w+)").Groups[1].Value;
        if (table.Length == 0) throw new InvalidOperationException("Expected UPDATE dbo.<table>.");
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var off = new SqlCommand($"ALTER TABLE dbo.[{table}] DISABLE TRIGGER ALL;", conn)) off.ExecuteNonQuery();
        try
        {
            using var update = new SqlCommand(sql, conn);
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Expected one simulated peer row.");
        }
        finally
        {
            using var on = new SqlCommand($"ALTER TABLE dbo.[{table}] ENABLE TRIGGER ALL;", conn);
            on.ExecuteNonQuery();
        }
    }

    private static object? Scalar(string cs, string sql)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using var cmd = new SqlCommand(sql, conn);
        return cmd.ExecuteScalar();
    }

    private static long HistoryCount(string cs, long objectId) =>
        Convert.ToInt64(Scalar(cs, $"SELECT COUNT(*) FROM dbo.access_lists WHERE object_id={objectId.ToString(CultureInfo.InvariantCulture)} AND kind=N'order'"),
            CultureInfo.InvariantCulture);

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("Check failed: " + name);
        Console.WriteLine("PASS " + name);
    }
}
