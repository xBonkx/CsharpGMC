using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static partial class Program
{
    private static int checks;
    private static readonly string PasswordSafeDatabasePrefix = "GmcSmetaPilot_ProcurementCI_";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("PROCUREMENT SQL: " + message);
        checks++;
    }

    private static void Execute(string connection, string sql)
    {
        using var conn = new SqlConnection(connection);
        conn.Open();
        using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 120 };
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(string connection, string sql)
    {
        using var conn = new SqlConnection(connection);
        conn.Open();
        using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 120 };
        return cmd.ExecuteScalar();
    }

    private static long Count(string connection, string sql) =>
        Convert.ToInt64(Scalar(connection, sql) ?? 0, CultureInfo.InvariantCulture);

    private static string Revision(string connection) =>
        Convert.ToString(Scalar(connection, "SELECT [value] FROM dbo.meta WHERE [key]=N'rev'"),
            CultureInfo.InvariantCulture) ?? throw new InvalidOperationException("No meta.rev");

    private static void AssertCannotSave(SqlServerDatabase.SaveResult result, string details) =>
        Check(!result.Saved, details);

    private static void Run(string connection, string? provenanceToken = null)
    {
        PrepareSchema(connection, provenanceToken ?? Guid.NewGuid().ToString("N"));
        var initial = Revision(connection);
        // Reject stale, unknown and invalid movements before touching any row.
        AssertCannotSave(SqlServerProcurement.AddMovements(connection, 1,
            new[] { new SqlServerProcurement.MovementInput(1, 0m) },
            "in", DateTime.Today, "", "", initial), "Zero quantity accepted");
        AssertCannotSave(SqlServerProcurement.AddMovements(connection, 1,
            new[] { new SqlServerProcurement.MovementInput(1, 1m) },
            "out", DateTime.Today, "", "", initial), "Outgoing without shipment accepted");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements") == 0,
            "Invalid movements wrote rows");

        var batch = new[]
        {
            new SqlServerProcurement.MovementInput(1, 2.5m),
            new SqlServerProcurement.MovementInput(2, 1m)
        };
        var move = SqlServerProcurement.AddMovements(connection, 1, batch, "in",
            new DateTime(2026, 11, 21), "UPD-1", "Приёмка", initial);
        Check(move.Saved && move.Revision != initial, "Two-position arrival batch failed");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements WHERE kind=N'in'") == 2,
            "Arrival count mismatch");
        AssertCannotSave(SqlServerProcurement.AddMovements(connection, 1, batch, "in",
            DateTime.Today, "UPD-1", "duplicate", initial), "Stale revision accepted");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements") == 2,
            "Stale batch duplicated a movement");
        var rev = Revision(connection);
        var invalidScope = SqlServerProcurement.AddMovements(connection, 1,
            new[]
            {
                new SqlServerProcurement.MovementInput(1, 9m),
                new SqlServerProcurement.MovementInput(4, 9m)
            }, "back", DateTime.Today, "", "", rev);
        Check(!invalidScope.Saved, "Cross-contract movement accepted");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements") == 2,
            "Cross-contract batch was partially committed");

        var originalId = Count(connection,
            "SELECT TOP(1) id FROM dbo.movements WHERE kind=N'in' AND position_id=1");
        var edited = SqlServerProcurement.EditMovement(connection, 1, 1, originalId,
            3.5m, new DateTime(2026, 11, 20), "UPD-2", "Изменено", Revision(connection));
        Check(edited.Saved, "Independent movement edit failed");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE id={originalId} AND qty=3.5") == 1,
            "Movement edit was not persisted");

        // Fault injection in the disposable fixture: the statement succeeds,
        // but the final row differs. No prefix, audit or revision may survive.
        var faultRevision = Revision(connection);
        var faultMoves = Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements");
        var faultAudit = Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log");
        const string targetNameProof =
            "SELECT CONVERT(varchar(max),CONVERT(varbinary(max),name),2) FROM dbo.positions WHERE id=2";
        var faultTargetName = Scalar(connection, targetNameProof);
        Execute(connection, """
            CREATE TRIGGER dbo.qa_movement_insert_mismatch ON dbo.movements AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE m SET note=N'tampered'
                FROM dbo.movements m JOIN inserted i ON i.id=m.id
                WHERE i.position_id=2 AND i.doc=N'QA-FAULT-INSERT';
                UPDATE p SET name=p.name+N' '
                FROM dbo.positions p JOIN inserted i ON i.position_id=p.id
                WHERE i.position_id=2 AND i.doc=N'QA-FAULT-TARGET';
            END;
            """);
        try
        {
            foreach (var faultDoc in new[] { "QA-FAULT-INSERT", "QA-FAULT-TARGET" })
            {
                var refused = false;
                try
                {
                    var result = SqlServerProcurement.AddMovements(connection, 1, batch, "in",
                        null, faultDoc, "", faultRevision);
                    refused = !result.Saved;
                }
                catch (SqlException ex) when (ex.Number == 51007 &&
                    ex.Message.Contains("Independent movement batch readback mismatch", StringComparison.Ordinal))
                { refused = true; }
                Check(refused && Revision(connection) == faultRevision &&
                    Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements") == faultMoves &&
                    Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log") == faultAudit &&
                    Equals(faultTargetName, Scalar(connection, targetNameProof)),
                    "Movement insert after-image failure left a committed prefix, target change or audit");
            }
        }
        finally { Execute(connection, "DROP TRIGGER dbo.qa_movement_insert_mismatch"); }

        Execute(connection, """
            CREATE TRIGGER dbo.qa_movement_edit_mismatch ON dbo.movements AFTER UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted WHERE doc=N'QA-FAULT-EDIT' AND [user]<>N'tampered')
                    UPDATE m SET [user]=N'tampered'
                    FROM dbo.movements m JOIN inserted i ON i.id=m.id
                    WHERE i.doc=N'QA-FAULT-EDIT' AND i.[user]<>N'tampered';
                UPDATE m SET created_at=CONVERT(datetime2,'20000101',112)
                FROM dbo.movements m JOIN inserted i ON i.id=m.id
                WHERE i.doc=N'QA-FAULT-CREATED' AND
                      (i.created_at IS NULL OR i.created_at<>CONVERT(datetime2,'20000101',112));
            END;
            """);
        var originalMovement = SqlServerProcurement.MovementsForPosition(connection, 1, 1).Single(m => m.Id == originalId);
        var createdAtProof = $"SELECT created_at FROM dbo.movements WHERE id={originalId}";
        var originalCreatedAt = Scalar(connection, createdAtProof);
        try
        {
            foreach (var faultDoc in new[] { "QA-FAULT-EDIT", "QA-FAULT-CREATED" })
            {
                var refused = false;
                try
                {
                    var result = SqlServerProcurement.EditMovement(connection, 1, 1, originalId,
                        4m, null, faultDoc, "", faultRevision);
                    refused = !result.Saved;
                }
                catch (DBConcurrencyException ex) when (ex.Message.Contains("SQL не подтвердил точное изменение движения.", StringComparison.Ordinal))
                { refused = true; }
                Check(refused && Revision(connection) == faultRevision &&
                    SqlServerProcurement.MovementsForPosition(connection, 1, 1).Single(m => m.Id == originalId) == originalMovement &&
                    Equals(originalCreatedAt, Scalar(connection, createdAtProof)) &&
                    Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log") == faultAudit,
                    "Movement edit changed original fields or audit despite mismatched readback");
            }
        }
        finally { Execute(connection, "DROP TRIGGER dbo.qa_movement_edit_mismatch"); }

        Execute(connection, """
            CREATE TRIGGER dbo.qa_movement_delete_mismatch ON dbo.movements INSTEAD OF DELETE AS
            BEGIN
                SET NOCOUNT ON;
                RETURN;
            END;
            """);
        try
        {
            var refused = false;
            try
            {
                var result = SqlServerProcurement.DeleteMovement(connection, 1, 1, originalId, faultRevision);
                refused = !result.Saved;
            }
            catch (DBConcurrencyException ex) when (ex.Message.Contains("SQL не подтвердил удаление движения.", StringComparison.Ordinal))
            { refused = true; }
            Check(refused && Revision(connection) == faultRevision &&
                SqlServerProcurement.MovementsForPosition(connection, 1, 1).Single(m => m.Id == originalId) == originalMovement &&
                Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log") == faultAudit,
                "Movement delete falsely acknowledged a retained row or wrote audit");
        }
        finally { Execute(connection, "DROP TRIGGER dbo.qa_movement_delete_mismatch"); }

        const string deleteOwnerProof =
            "SELECT CONVERT(varchar(max),CONVERT(varbinary(max),name),2) FROM dbo.positions WHERE id=1";
        var originalDeleteOwner = Scalar(connection, deleteOwnerProof);
        Execute(connection, """
            CREATE TRIGGER dbo.qa_movement_delete_owner ON dbo.movements AFTER DELETE AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET name=p.name+N' '
                FROM dbo.positions p JOIN deleted d ON d.position_id=p.id
                WHERE d.position_id=1;
            END;
            """);
        try
        {
            var refused = false;
            try
            {
                var result = SqlServerProcurement.DeleteMovement(connection, 1, 1, originalId, faultRevision);
                refused = !result.Saved;
            }
            catch (DBConcurrencyException ex) when (ex.Message.Contains("SQL не подтвердил удаление движения.", StringComparison.Ordinal))
            { refused = true; }
            Check(refused && Revision(connection) == faultRevision &&
                SqlServerProcurement.MovementsForPosition(connection, 1, 1).Single(m => m.Id == originalId) == originalMovement &&
                Equals(originalDeleteOwner, Scalar(connection, deleteOwnerProof)) &&
                Equals(originalCreatedAt, Scalar(connection, createdAtProof)) &&
                Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log") == faultAudit,
                "Movement deletion committed with changed owner or audit");
        }
        finally { Execute(connection, "DROP TRIGGER dbo.qa_movement_delete_owner"); }

        var shipment = SqlServerProcurement.IssueViaListBatch(connection, 1,
            new[]
            {
                new SqlServerProcurement.MovementInput(1, 1m),
                new SqlServerProcurement.MovementInput(2, 2m)
            }, new DateTime(2026, 11, 21), "Инженер", true, Revision(connection));
        Check(shipment.ShipmentId > 0, "Fixed shipment not generated");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements WHERE kind=N'out' AND shipment_id IS NOT NULL") == 2,
            "Shipments and movements not linked");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.shipment_lines") == 2,
            "Shipment lines missing");
        var outId = Count(connection,
            "SELECT TOP(1) id FROM dbo.movements WHERE kind=N'out' AND position_id=1");
        Execute(connection, $"UPDATE dbo.movements SET [user]=N'Первоначальный автор' WHERE id={outId}");
        var repeatedIssue = SqlServerProcurement.IssueViaListBatch(connection, 1,
            new[] { new SqlServerProcurement.MovementInput(1, 0.5m) },
            new DateTime(2026, 11, 21), "Инженер", true, Revision(connection));
        Check(repeatedIssue.ShipmentId == shipment.ShipmentId, "Repeated issue created a second list");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE id={outId} AND qty=1.5 AND [user]=N'Первоначальный автор'") == 1,
            "Repeated issue lost identity or author");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={shipment.ShipmentId} AND position_id=1 AND qty=1.5") == 1,
            "Linked line not updated");
        Execute(connection, $"UPDATE dbo.movements SET qty=7 WHERE id={outId}");
        var corruptRevision = Revision(connection);
        var rejectedIssue = false;
        try
        {
            SqlServerProcurement.IssueViaListBatch(connection, 1,
                new[] { new SqlServerProcurement.MovementInput(2, 0.5m), new SqlServerProcurement.MovementInput(1, 0.5m) },
                new DateTime(2026, 11, 21), "Инженер", true, corruptRevision);
        }
        catch (InvalidOperationException) { rejectedIssue = true; }
        Check(rejectedIssue && Revision(connection) == corruptRevision, "Corrupt movement not rejected");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={shipment.ShipmentId} AND position_id=2 AND qty=2") == 1,
            "Batch was partially committed");
        Execute(connection, $"UPDATE dbo.movements SET qty=1.5 WHERE id={outId}");
        AssertCannotSave(SqlServerProcurement.EditMovement(connection, 1, 1, outId, 4m,
            DateTime.Today, "wrong", "", Revision(connection)),
            "Shipment-backed movement edited directly");
        AssertCannotSave(SqlServerProcurement.DeleteMovement(connection, 1, 1, outId,
            Revision(connection)), "Shipment-backed movement deleted directly");

        // A corrupt draft must never erase movements; simulate only in this disposable database.
        var draftId = Count(connection, "INSERT dbo.shipments(object_id,number,[date],fixed) OUTPUT INSERTED.id VALUES(1,N'QA-draft',CONVERT(date,GETDATE()),0)");
        var strayId = Count(connection, $"INSERT dbo.movements(position_id,kind,qty,shipment_id) OUTPUT INSERTED.id VALUES(1,N'out',1,{draftId})");
        var draftRev = Revision(connection);
        AssertCannotSave(SqlServerShipments.DeleteList(connection, draftId, draftRev), "Corrupt draft deleted");
        AssertCannotSave(SqlServerShipments.Unfix(connection, draftId, draftRev), "Draft unfix accepted");
        Check(Revision(connection) == draftRev &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE id={strayId}") == 1,
            "Draft operation removed movement or changed revision");
        Execute(connection, $"DELETE dbo.movements WHERE id={strayId}");
        AssertCannotSave(SqlServerShipments.DeleteList(connection, draftId, draftRev, 999999), "Wrong-object draft deleted");
        Check(Revision(connection) == draftRev &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipments WHERE id={draftId}") == 1,
            "Wrong-object delete modified the shipment or revision");
        Execute(connection, "UPDATE dbo.objects SET archived=1 WHERE id=1");
        AssertCannotSave(SqlServerShipments.DeleteList(connection, draftId, draftRev, 1), "Archived-object draft deleted");
        Check(Revision(connection) == draftRev &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipments WHERE id={draftId}") == 1,
            "Archived-object delete changed data");
        Execute(connection, "UPDATE dbo.objects SET archived=0 WHERE id=1");
        Check(SqlServerShipments.DeleteList(connection, draftId, draftRev, 1).Saved, "Clean draft deletion failed");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'shipment' AND entity_id={draftId} AND action=N'delete'") == 1,
            "Draft deletion missing audit");

        var extra = SqlServerProcurement.AddExtra(connection, 1, null,
            "Вне КП — вентилятор", "шт", 2m, 81m, Revision(connection));
        Check(extra.Saved && extra.Id > 0, "Extra purchase not created");
        var editExtra = SqlServerProcurement.EditExtra(connection, 1, extra.Id!.Value,
            "Докупленный вентилятор", "компл", 3m, Revision(connection));
        Check(editExtra.Saved, "Extra position edit failed");
        Check(Count(connection,
            $"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id={extra.Id} AND out_of_kp=1 AND qty=3") == 1,
            "Extra changed real KP or lost out-of-KP flag");
        var second = SqlServerProcurement.AddExtra(connection, 1, null,
            "Дополнительная решётка", "шт", 3m, 9m, Revision(connection));
        Check(second.Saved && second.Id > 0, "Second extra not created");
        var keepMovement = SqlServerProcurement.AddMovements(connection, 1,
            new[] { new SqlServerProcurement.MovementInput(extra.Id!.Value, 1m) },
            "in", DateTime.Today, "накладная", "", Revision(connection));
        Check(keepMovement.Saved, "Extra arrival failed");
        // Malformed cross-contract child must not be relocated or produce a partial supplementary agreement.
        Execute(connection, $"UPDATE dbo.positions SET parent_id={extra.Id} WHERE id=4");
        var malformedRev = Revision(connection);
        var contractCount = Count(connection, "SELECT COUNT_BIG(*) FROM dbo.contracts");
        var blockedDop = SqlServerProcurement.CreateDopFromExtras(connection, 1, malformedRev);
        Check(!blockedDop.Saved && Revision(connection) == malformedRev,
            "Malformed hierarchy accepted");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.contracts") == contractCount &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=4 AND system_id=2") == 1,
            "Malformed hierarchy created a partial agreement or moved a foreign position");
        Execute(connection, "UPDATE dbo.positions SET parent_id=NULL WHERE id=4");

        var scopeRev = Revision(connection);
        var wrongRoots = SqlServerProcurement.CreateDopFromExtras(connection, 1, scopeRev, new[] { extra.Id!.Value });
        Check(!wrongRoots.Saved && Revision(connection) == scopeRev, "Unconfirmed extra scope was moved");
        var dop = SqlServerProcurement.CreateDopFromExtras(connection, 1, scopeRev,
            new[] { extra.Id!.Value, second.Id!.Value });
        Check(dop.Saved && dop.Id > 2, "Supplementary agreement not created");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id={dop.Id} AND kind=N'dop' AND base_contract_id=1") == 1,
            "Supplement parent contract broken");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id={dop.Id} AND p.out_of_kp=0") == 2,
            "Extra source rows not moved into supplement");
        Check(Count(connection,
            $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE position_id={extra.Id} AND kind=N'in'") == 1,
            "Historical movement lost after supplement");
        Check(Count(connection,
            $"SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id={extra.Id} AND cost_price=81") == 1,
            "Extra procurement cost lost after supplement");

        var doomed = SqlServerProcurement.AddExtra(connection, 1, null,
            "Удаляемый материал", "шт", 5m, null, Revision(connection));
        Check(doomed.Saved, "Extra for deletion not created");
        var archiveRev = Revision(connection);
        Execute(connection, "UPDATE dbo.objects SET archived=1 WHERE id=1");
        AssertCannotSave(SqlServerProcurement.DeleteExtra(connection, 1, doomed.Id!.Value, archiveRev),
            "Archived extra deleted");
        AssertCannotSave(SqlServerProcurement.DeleteMovement(connection, 1, 1, originalId, archiveRev),
            "Archived movement deleted");
        AssertCannotSave(SqlServerProcurement.AddMovements(connection, 1,
            new[] { new SqlServerProcurement.MovementInput(1, 1m) }, "back",
            DateTime.Today, "", "", archiveRev), "Archived return accepted");
        Check(Revision(connection) == archiveRev &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id={doomed.Id}") == 1,
            "Archived operation changed data");
        Execute(connection, "UPDATE dbo.objects SET archived=0 WHERE id=1");
        var del = SqlServerProcurement.DeleteExtra(connection, 1, doomed.Id!.Value, Revision(connection));
        Check(del.Saved, "Extra deletion failed");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id={doomed.Id}") == 0,
            "Extra deletion left a position");

        var chosen = new[] { 1L, 2L };
        var order = SqlServerProcurement.SetProc(connection, 1, chosen, "Цех", "shop_queued",
            "Ц-77", "", null, null, null, null, null, Revision(connection),
            paidDate: new DateTime(2026, 11, 21), explicitSource: "shop");
        Check(order.Saved, "Bulk order/payment failed");
        Check(Count(connection,
            "SELECT COUNT_BIG(*) FROM dbo.procurement WHERE source=N'shop' AND stage=N'shop_queued' AND paid_date='2026-11-21'") == 2,
            "Paid date or source not written");

        var lockedStart = Revision(connection);
        Execute(connection, "UPDATE dbo.contracts SET locked=1 WHERE id=1");
        AssertCannotSave(SqlServerProcurement.DeleteMovement(connection, 1, 1, originalId, lockedStart), "Locked movement deleted");
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE id={originalId}") == 1, "Movement lost");
        AssertCannotSave(SqlServerProcurement.SetProc(connection, 1, chosen, "Other", "paid",
            "wrong", null, null, null, null, null, null, lockedStart),
            "Locked contract accepted order");
        AssertCannotSave(SqlServerProcurement.AddMovements(connection, 1,
            new[] { new SqlServerProcurement.MovementInput(1, 1m) }, "in",
            DateTime.Today, "", "", lockedStart),
            "Locked contract accepted movement");
        Check(!SqlServerProcurement.AddExtra(connection, 1, null, "Locked", "шт", 1m,
            null, lockedStart).Saved, "Locked contract accepted extra");
        Execute(connection, "UPDATE dbo.contracts SET locked=0 WHERE id=1");

        // Two editors starting with one revision: at most one can commit.
        var parallelRev = Revision(connection);
        var outcomes = new ConcurrentBag<bool>();
        Parallel.For(0, 2, i =>
        {
            try
            {
                var result = SqlServerProcurement.AddMovements(connection, 1,
                    new[] { new SqlServerProcurement.MovementInput(3, 1m) }, "in",
                    DateTime.Today, $"parallel-{i}", "", parallelRev);
                outcomes.Add(result.Saved);
            }
            catch (DBConcurrencyException) { outcomes.Add(false); }
        });
        Check(outcomes.Count == 2 && outcomes.Count(x => x) == 1,
            "Concurrent editors both committed or both failed");
        Check(Count(connection,
            "SELECT COUNT_BIG(*) FROM dbo.movements WHERE position_id=3") == 1,
            "Concurrent movements duplicated");

        // 2500+ real positions, 2500 moves; no large IN(...) command or SQL parameter limit.
        Execute(connection, @"
;WITH nums AS (
  SELECT TOP(2500) ROW_NUMBER() OVER(ORDER BY a.object_id,b.object_id) AS n
  FROM sys.all_objects a CROSS JOIN sys.all_objects b
)
INSERT dbo.positions (system_id,name,unit,qty,[order],out_of_kp)
SELECT 1,N'Bulk '+CONVERT(NVARCHAR(20),n),N'шт',1,1000+n,0 FROM nums;");
        var bulk = new List<SqlServerProcurement.MovementInput>();
        using (var cn = new SqlConnection(connection))
        {
            cn.Open();
            using var cmd = new SqlCommand("SELECT id FROM dbo.positions WHERE name LIKE N'Bulk %' ORDER BY id", cn);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) bulk.Add(new SqlServerProcurement.MovementInput(rd.GetInt64(0), 1m));
        }
        Check(bulk.Count == 2500, "2500 SQL positions not inserted");
        var beforeInvalidChunk = Revision(connection);
        var badChunk = bulk.Take(256).Append(new SqlServerProcurement.MovementInput(4, 1m)).ToArray();
        AssertCannotSave(SqlServerProcurement.AddMovements(connection, 1, badChunk, "back",
            DateTime.Today, "invalid-chunk-257", "", beforeInvalidChunk), "Foreign position in second chunk accepted");
        Check(Revision(connection) == beforeInvalidChunk &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.movements WHERE doc=N'invalid-chunk-257'") == 0 &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE details LIKE N'%invalid-chunk-257%'") == 0,
            "Rejected second chunk changed movement, audit or revision");
        var sw = Stopwatch.StartNew();
        var large = SqlServerProcurement.AddMovements(connection, 1, bulk, "in",
            DateTime.Today, "bulk-2500", "", Revision(connection));
        sw.Stop();
        Check(large.Saved, "2500-row movement batch failed");
        Check(Count(connection,
            "SELECT COUNT_BIG(*) FROM dbo.movements WHERE doc=N'bulk-2500'") == 2500,
            "2500 movements mismatch");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'movement' " +
            "AND action=N'in' AND contract_id=1 AND details LIKE N'%, bulk-2500'") == 2500,
            "2500 movement audits mismatch");
        Console.WriteLine($"PROCUREMENT LARGE BATCH {bulk.Count}: {sw.ElapsedMilliseconds} ms");

        // Cross both the 64-write and 256-read boundaries in one atomic issue.
        var issueRows = bulk.Take(257).ToArray();
        var issueDate = new DateTime(2026, 12, 12);
        var issuedBatch = SqlServerProcurement.IssueViaListBatch(connection, 1, issueRows,
            issueDate, "QA-bulk-257", true, Revision(connection));
        var sid = issuedBatch.ShipmentId;
        Check(Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={sid} AND qty=1") == 257 &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id={sid} AND kind=N'out' AND qty=1") == 257 &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.shipment_lines sl ON sl.position_id=pr.position_id WHERE sl.shipment_id={sid} AND pr.direct_to_site=1") == 257,
            "257-row issue missing lines, movements or direct-to-site records");
        var lastPosition = issueRows[^1].PositionId;
        var lastMovement = Count(connection, $"SELECT id FROM dbo.movements WHERE shipment_id={sid} AND position_id={lastPosition}");
        Execute(connection, $"UPDATE dbo.movements SET [user]=N'QA-original',qty=1000000000 WHERE id={lastMovement};" +
            $"UPDATE dbo.shipment_lines SET qty=1000000000 WHERE shipment_id={sid} AND position_id={lastPosition}");
        var issueRev = Revision(connection);
        var overrunRejected = false;
        try
        {
            SqlServerProcurement.IssueViaListBatch(connection, 1, issueRows,
                issueDate, "QA-bulk-257", true, issueRev);
        }
        catch (ArgumentException) { overrunRejected = true; }
        Check(overrunRejected && Revision(connection) == issueRev &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={sid} AND qty=1") == 256,
            "Overrun in later chunk partially changed earlier lines");
        Execute(connection, $"UPDATE dbo.movements SET qty=1 WHERE id={lastMovement};" +
            $"UPDATE dbo.shipment_lines SET qty=1 WHERE shipment_id={sid} AND position_id={lastPosition}");
        var repeatedBulk = SqlServerProcurement.IssueViaListBatch(connection, 1, issueRows,
            issueDate, "QA-bulk-257", true, Revision(connection));
        Check(repeatedBulk.ShipmentId == sid &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={sid} AND qty=2") == 257 &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id={sid} AND qty=2 AND kind=N'out'") == 257 &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE id={lastMovement} AND qty=2 AND [user]=N'QA-original'") == 1,
            "Bulk repeated issue lost quantities, original movement identity or author");
        // A separate 257-row shipment exercises the actual shipment-pane writers.
        var shipmentRows = bulk.Skip(257).Take(257).Select(row => (row.PositionId, Qty: 1m)).ToArray();
        var paneShipment = SqlServerShipments.Create(connection, 1, Revision(connection));
        var invalidRows = shipmentRows.Select((row, i) => (row.PositionId, Qty: i == 256 ? 2m : 1m)).ToArray();
        var paneRevision = Revision(connection);
        AssertCannotSave(SqlServerShipments.AddRowsBatch(connection, paneShipment, invalidRows, paneRevision),
            "Late overrun accepted by shipment add");
        Check(Revision(connection) == paneRevision &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={paneShipment}") == 0,
            "Late overrun partially added lines");
        Check(SqlServerShipments.AddRowsBatch(connection, paneShipment, shipmentRows, Revision(connection)).Saved,
            "257 draft lines not added");
        Check(SqlServerShipments.Fix(connection, paneShipment, Revision(connection)).Saved &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id={paneShipment} AND kind=N'out' AND qty=1") == 257,
            "257 draft lines not fixed");
        var removeIds = shipmentRows.Select(row => row.PositionId).ToArray();
        Check(SqlServerShipments.RemoveRowsBatch(connection, paneShipment, removeIds.Take(256).ToArray(),
            Revision(connection), expectedFixed: true).Saved &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={paneShipment}") == 1 &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id={paneShipment}") == 1,
            "Fixed removal did not preserve unselected row and its movement");
        Check(SqlServerShipments.AddRowsBatch(connection, paneShipment, shipmentRows.Take(256).ToArray(),
            Revision(connection), expectedFixed: true).Saved &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id={paneShipment}") == 257,
            "Fixed add did not restore exact selected movements");
        Check(SqlServerShipments.Unfix(connection, paneShipment, Revision(connection)).Saved &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id={paneShipment}") == 0 &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={paneShipment}") == 257,
            "Unfix changed line membership or left movements");
        Check(SqlServerShipments.RemoveRowsBatch(connection, paneShipment, removeIds, Revision(connection)).Saved &&
            Count(connection, $"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id={paneShipment}") == 0,
            "Draft removal left rows");
        // Extra deletion: preserve the entire group on a blocked row in a later read chunk.
        Execute(connection, @"
;WITH nums AS (SELECT TOP(257) ROW_NUMBER() OVER(ORDER BY a.object_id,b.object_id) AS n
 FROM sys.all_objects a CROSS JOIN sys.all_objects b)
INSERT dbo.positions(system_id,name,qty,out_of_kp,[order])
SELECT 1,N'QA-delete-'+CONVERT(nvarchar(20),n),1,1,10000+n FROM nums;");
        var extraIds = new List<long>();
        using (var cn = new SqlConnection(connection))
        {
            cn.Open();
            using var cmd = new SqlCommand("SELECT id FROM dbo.positions WHERE name LIKE N'QA-delete-%' ORDER BY id", cn);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) extraIds.Add(rd.GetInt64(0));
        }
        Check(extraIds.Count == 257, "Extra deletion fixture count");
        Execute(connection, $"UPDATE dbo.positions SET purchase_price=1 WHERE id={extraIds[^1]}");
        var extraPreview = SqlServerProcurement.PreviewDeleteExtras(connection, 1, extraIds);
        Check(extraPreview.Allowed == 256 && extraPreview.Blocked == 1 &&
            extraPreview.Decisions[^1].PositionId == extraIds[^1],
            "Extra preview lost order or late blocker");
        AssertCannotSave(SqlServerProcurement.DeleteExtras(connection, 1, extraIds, extraPreview.Revision),
            "Priced extra in late chunk deleted");
        Check(Revision(connection) == extraPreview.Revision &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.positions WHERE name LIKE N'QA-delete-%'") == 257,
            "Blocked extra deletion partially applied");
        Execute(connection, $"UPDATE dbo.positions SET purchase_price=NULL WHERE id={extraIds[^1]}");
        var cleanExtras = SqlServerProcurement.PreviewDeleteExtras(connection, 1, extraIds);
        var auditBefore = Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND action=N'delete' AND details=N'Пакетное удаление вне КП без движений и связей'");
        Check(cleanExtras.Allowed == 257 &&
            SqlServerProcurement.DeleteExtras(connection, 1, extraIds, cleanExtras.Revision).Saved &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.positions WHERE name LIKE N'QA-delete-%'") == 0 &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND action=N'delete' AND details=N'Пакетное удаление вне КП без движений и связей'") == auditBefore + 257,
            "Extra deletion or audit incomplete");
        SheetBatchChecks(connection);
        Console.WriteLine($"PROCUREMENT REAL SQL CHECKS PASSED {checks}/{checks}");
    }

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--retained-s1") return RunRetainedS1();
        if (args.Length != 0) return 1;
        var cs = Environment.GetEnvironmentVariable("GMC_PROCUREMENT_CI_SQL");
        if (string.IsNullOrWhiteSpace(cs))
        {
            Console.Error.WriteLine("Isolated SQL Server CI connection is required.");
            return 1;
        }
        var master = new SqlConnectionStringBuilder(cs)
        {
            InitialCatalog = "master",
            ConnectTimeout = 5,
            TrustServerCertificate = true
        };
        var ready = false;
        for (var i = 0; i < 60; i++)
        {
            try
            {
                using var conn = new SqlConnection(master.ConnectionString);
                conn.Open();
                ready = true;
                break;
            }
            catch (SqlException) { Thread.Sleep(2000); }
        }
        if (!ready)
        {
            Console.Error.WriteLine("CI SQL Server did not start.");
            return 1;
        }
        var db = PasswordSafeDatabasePrefix + Guid.NewGuid().ToString("N")[..10];
        var connection = new SqlConnectionStringBuilder(master.ConnectionString)
        {
            InitialCatalog = db
        }.ConnectionString;
        var created = false;
        try
        {
            Execute(master.ConnectionString, $"CREATE DATABASE [{db}]");
            created = true;
            Run(connection);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("PROCUREMENT REAL SQL FAILURE after " + checks + " checks: " + ex);
            return 1;
        }
        finally
        {
            if (created)
            {
                SqlConnection.ClearAllPools();
                Execute(master.ConnectionString, $"ALTER DATABASE [{db}] " +
                    "SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + db + "]");
            }
        }
    }
}
