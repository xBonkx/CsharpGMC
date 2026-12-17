using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class KpDeleteLinkChecks
{
    internal static int Run(bool expectBlocked)
    {
        var token = Guid.NewGuid().ToString("N");
        var database = "GmcSmetaPilot_KpDelete_" + token[..12];
        var admin = new SqlConnectionStringBuilder { DataSource = @".\SQLEXPRESS", InitialCatalog = "master",
            IntegratedSecurity = true, Encrypt = false, ConnectTimeout = 15, ApplicationName = "Synthetic KP deletion check" };
        var builder = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database };
        using var master = new SqlConnection(admin.ConnectionString);
        var created = false;
        try
        {
            master.Open();
            using (var create = new SqlCommand($"CREATE DATABASE [{database}]", master)) create.ExecuteNonQuery();
            created = true;
            using var sql = new SqlConnection(builder.ConnectionString);
            sql.Open();
            void Execute(string text) { using var cmd = new SqlCommand(text, sql); cmd.CommandTimeout = 60; cmd.ExecuteNonQuery(); }
            long Scalar(string text) { using var cmd = new SqlCommand(text, sql); return Convert.ToInt64(cmd.ExecuteScalar()); }
            string Rev() => SqlServerDatabase.Revision(sql);
            Execute(PilotSchema.Ddl);
            Execute($"INSERT dbo.__pilot_provenance(token,database_name,server_name) VALUES(N'{token}',N'{database}',@@SERVERNAME)");
            Execute("ALTER TABLE dbo.contracts ADD CONSTRAINT FK_qa_source FOREIGN KEY(base_contract_id) REFERENCES dbo.contracts(id)");
            var cs = builder.ConnectionString;
            var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("Synthetic KP deletion"), Rev());
            var source = SqlServerWorkspace.CreateEmptyContract(cs, obj,
                new("kp", "SRC", "04.12.2026", "Исходное КП", null, null), Rev());
            var section = SqlServerDatabase.AddSection(cs, source, "2501 строка", false, null, Rev());
            Require(section.Saved, "Synthetic section was not created.");
            var sys = Scalar($"SELECT id FROM dbo.systems WHERE contract_id={source}");
            Execute($";WITH n AS(SELECT TOP(2501) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b) INSERT dbo.positions(system_id,name,qty,price,[order]) SELECT {sys},N'Строка '+CONVERT(nvarchar(16),i),2,17.5,i FROM n");
            var derived = SqlServerWorkspace.CopyContract(cs, source,
                new("main", "DERIVED", "04.12.2026", "Производный договор", null, source), Rev());
            // Current input policy clears BaseContractId on a standalone main.
            // Reproduce an already stored legacy provenance link explicitly.
            Execute($"UPDATE dbo.contracts SET base_contract_id={source} WHERE id={derived}");
            Require(Scalar($"SELECT base_contract_id FROM dbo.contracts WHERE id={derived}") == source,
                "The fixture must actually contain the legacy source link.");
            var before = Scalar($"SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={derived}");
            Require(before == 2501, "Copy fixture must contain 2501 independent rows.");
            var replacement = SqlServerWorkspace.CreateEmptyContract(cs, obj,
                new("kp", "OTHER", "04.12.2026", "Другой исходник", null, null), Rev());
            var originalRev = Rev();
            if (expectBlocked)
            {
                Reject(() => SqlServerWorkspace.PrepareContractDeleteWithDiscard(cs, source, obj, Rev()), "Есть ссылки из других документов");
                Require(Rev() == originalRev && Scalar($"SELECT COUNT(*) FROM dbo.contracts WHERE id={source}") == 1,
                    "Blocked baseline must not change data/revision.");
                Console.WriteLine("REPRODUCED: deleting a KP source is wrongly blocked solely by a draft derived document's base_contract_id; 2501 rows, no writes by preflight.");
                return 0;
            }
            Execute($"INSERT dbo.catalog_items([key],name,unit) VALUES(N'price-proof',N'Цена',N'шт'); INSERT dbo.price_history(item_id,contract_id,price,purchase_price,[date]) SELECT id,{source},17.5,NULL,N'04.12.2026' FROM dbo.catalog_items WHERE [key]=N'price-proof';");
            var priceHistoryId = Scalar($"SELECT id FROM dbo.price_history WHERE contract_id={source}");
            var preview = SqlServerWorkspace.PrepareContractDeleteWithDiscard(cs, source, obj, Rev());
            Require(Rev() == originalRev && Scalar("SELECT COUNT(*) FROM dbo.trash") == 0, "Preflight wrote data.");
            // Simulate post-DML collateral drift: the old terminal predicate
            // already sees no link to the deleted contract in each case.
            foreach (var drift in new[]
            {
                $"DELETE dbo.price_history WHERE id={priceHistoryId}",
                $"UPDATE dbo.price_history SET contract_id={derived} WHERE id={priceHistoryId}",
                $"UPDATE dbo.price_history SET purchase_price=0 WHERE id={priceHistoryId}",
                $"UPDATE dbo.price_history SET [date]=[date]+N' ' WHERE id={priceHistoryId}"
            })
            {
                Execute($"CREATE TRIGGER dbo.qa_contract_delete_price_drift ON dbo.meta AFTER UPDATE AS BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') {drift}; END;");
                try
                {
                    Reject(() => SqlServerWorkspace.DeleteContract(cs, source, Rev(), obj, preview.DiscardToken),
                        "Удаление документа или его запись в корзине не подтверждены");
                }
                finally { Execute("DROP TRIGGER dbo.qa_contract_delete_price_drift"); }
                Require(Rev() == originalRev && Scalar("SELECT COUNT(*) FROM dbo.trash") == 0 &&
                    Scalar($"SELECT COUNT(*) FROM dbo.price_history WHERE id={priceHistoryId} AND contract_id={source} AND purchase_price IS NULL AND DATALENGTH([date])=20") == 1,
                    "Rejected deletion did not roll back its own price, trash or revision changes.");
            }
            // The stored/confirmed link can drift before detachment, after
            // detachment, or a late non-witness link can be introduced.
            foreach (var (eventClause, drift, expectedError) in new[]
            {
                ("ON dbo.trash AFTER INSERT",
                    $"UPDATE dbo.contracts SET base_contract_id={replacement} WHERE id={derived}",
                    "Состав производных документов КП изменился"),
                ("ON dbo.meta AFTER UPDATE",
                    $"IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') UPDATE dbo.contracts SET kind=N'kp' WHERE id={derived}",
                    "Удаление документа или его запись в корзине не подтверждены"),
                ("ON dbo.change_log AFTER INSERT",
                    $"IF EXISTS(SELECT 1 FROM inserted WHERE entity=N'contract' AND entity_id={source} AND action=N'delete') UPDATE dbo.contracts SET base_contract_id={source} WHERE id={replacement}",
                    "Удаляемая запись изменилась")
            })
            {
                Execute($"CREATE TRIGGER dbo.qa_contract_delete_link_drift {eventClause} AS BEGIN SET NOCOUNT ON; {drift}; END;");
                try
                {
                    Reject(() => SqlServerWorkspace.DeleteContract(cs, source, Rev(), obj, preview.DiscardToken), expectedError);
                }
                finally { Execute("DROP TRIGGER dbo.qa_contract_delete_link_drift"); }
                Require(Rev() == originalRev && Scalar("SELECT COUNT_BIG(*) FROM dbo.trash") == 0 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id={source} AND object_id={obj}") == 1 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id={derived} AND kind=N'main' AND base_contract_id={source}") == 1 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id={replacement} AND base_contract_id IS NULL") == 1,
                    "Rejected deletion did not roll back its own trash, source links or revision.");
            }
            SqlServerWorkspace.DeleteContract(cs, source, Rev(), obj, preview.DiscardToken);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.price_history WHERE id={priceHistoryId} AND contract_id IS NULL AND price=17.5 AND purchase_price IS NULL AND DATALENGTH([date])=20") == 1,
                "Deleting a contract lost its exact detached price history.");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.contracts WHERE id={source}") == 0 &&
                Scalar($"SELECT COUNT(*) FROM dbo.contracts WHERE id={derived} AND base_contract_id IS NULL") == 1,
                "Source was not removed or derived provenance not detached.");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={derived}") == before &&
                Scalar($"SELECT CONVERT(bigint,SUM(p.qty*p.price)) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={derived}") == 87535,
                "Deleting the source changed the derived estimate.");
            var trash = Scalar("SELECT MAX(id) FROM dbo.trash");
            Execute($"UPDATE dbo.contracts SET base_contract_id={replacement} WHERE id={derived}");
            var changedRev = Rev();
            Reject(() => SqlServerTrash.Restore(cs, trash, Rev(), obj));
            Require(Rev() == changedRev && Scalar($"SELECT base_contract_id FROM dbo.contracts WHERE id={derived}") == replacement &&
                Scalar($"SELECT COUNT(*) FROM dbo.trash WHERE id={trash}") == 1, "Restore overwrote a changed relationship.");
            Execute($"UPDATE dbo.contracts SET base_contract_id=NULL WHERE id={derived}");
            var otherObject = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("Другой синтетический объект"), Rev());
            Reject(() => SqlServerTrash.Restore(cs, trash, Rev(), otherObject));
            Require(Scalar($"SELECT COUNT(*) FROM dbo.trash WHERE id={trash}") == 1 &&
                Scalar($"SELECT COUNT(*) FROM dbo.contracts WHERE id={derived} AND base_contract_id IS NULL") == 1,
                "Cross-object restoration changed a source relationship.");
            var restored = SqlServerTrash.Restore(cs, trash, Rev(), obj);
            Require(restored.Id != source && Scalar($"SELECT base_contract_id FROM dbo.contracts WHERE id={derived}") == restored.Id,
                "Restore failed to relink the new KP ID.");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={restored.Id}") == 2501,
                "Restore lost source rows.");
            foreach (var mutation in new[] { "locked=1", "kind=N'dop'", $"stage_of={replacement}" })
            {
                Execute($"UPDATE dbo.contracts SET {mutation} WHERE id={derived}");
                Reject(() => SqlServerWorkspace.PrepareContractDeleteWithDiscard(cs, restored.Id, obj, Rev()));
                Execute($"UPDATE dbo.contracts SET locked=0,kind=N'main',stage_of=NULL WHERE id={derived}");
            }
            Execute($"INSERT dbo.acts(contract_id,signed) VALUES({derived},1)");
            Reject(() => SqlServerWorkspace.PrepareContractDeleteWithDiscard(cs, restored.Id, obj, Rev()));
            Execute($"DELETE dbo.acts WHERE contract_id={derived}");
            var sourcePosition = Scalar($"SELECT MIN(p.id) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={restored.Id}");
            var targetPosition = Scalar($"SELECT MIN(p.id) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={derived}");
            Execute($"UPDATE dbo.positions SET stage_src={sourcePosition} WHERE id={targetPosition}");
            Reject(() => SqlServerWorkspace.PrepareContractDeleteWithDiscard(cs, restored.Id, obj, Rev()));
            Execute($"UPDATE dbo.positions SET stage_src=NULL WHERE id={targetPosition}");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.contracts WHERE id IN({restored.Id},{derived},{replacement})") == 3,
                "A blocked case deleted a document.");
            var spare = SqlServerWorkspace.CreateEmptyContract(cs, obj,
                new("kp", "SPARE", "04.12.2026", "Дополнительное КП", null, null), Rev());
            var spareCopy = SqlServerWorkspace.CopyContract(cs, spare,
                new("kp", "SPARE-COPY", "04.12.2026", "Копия КП", null, null), Rev(), withPositions: false);
            Execute($"UPDATE dbo.contracts SET base_contract_id={spare} WHERE id={spareCopy}");
            SqlServerWorkspace.DeleteContract(cs, spare, Rev(), obj);
            var spareTrash = Scalar("SELECT MAX(id) FROM dbo.trash");
            SqlServerWorkspace.DeleteContract(cs, spareCopy, Rev(), obj);
            Require(SqlServerTrash.Forget(cs, spareTrash, Rev()), "A deleted derived KP must not block forgetting its source snapshot.");
            Console.WriteLine("PASS KP source delete/restore: 2501 rows, real NO ACTION FK, read-only preflight, derived data/totals intact, new-ID relink, changed-link rollback, locked/dop/stage/signed/position guards. Isolated synthetic SQL only.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (created)
            {
                SqlConnection.ClearAllPools();
                if (!database.StartsWith("GmcSmetaPilot_KpDelete_", StringComparison.Ordinal) || database != "GmcSmetaPilot_KpDelete_" + token[..12])
                    throw new InvalidOperationException("Unsafe synthetic cleanup target.");
                using var owner = new SqlCommand($"SELECT COUNT(*) FROM [{database}].dbo.__pilot_provenance WHERE token=@token AND database_name=@name", master);
                owner.Parameters.AddWithValue("@token", token); owner.Parameters.AddWithValue("@name", database);
                if (Convert.ToInt32(owner.ExecuteScalar()) == 1)
                {
                    using var drop = new SqlCommand($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]", master);
                    drop.ExecuteNonQuery();
                }
            }
        }
    }
    private static void Reject(Action action, string? expectedMessage = null)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or DBConcurrencyException)
        {
            if (expectedMessage is not null && !ex.Message.Contains(expectedMessage, StringComparison.Ordinal)) throw;
            return;
        }
        throw new Exception("Expected a protected relationship rejection.");
    }
    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
