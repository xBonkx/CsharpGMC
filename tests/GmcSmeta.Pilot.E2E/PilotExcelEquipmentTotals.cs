using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class PilotExcelEquipmentTotals
{
    internal static void Run(PilotRunner p)
    {
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var rows = new List<IReadOnlyList<object?>>
        {
            new object?[] { "Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего", "Цена", "Всего" }
        };
        for (var index = 0; index < 2501; index++)
            rows.Add(new object?[] { index + 1, "Вентилятор QA equipment", "шт", 2, 60, 120, 100, 200 });
        rows.Add(new object?[] { null, "ИТОГО за оборудование:", null, null, null, 300120, null, 500200 });
        rows.Add(new object?[] { null, "Транспорт:", null, null, null, 10000, null, 20000 });
        rows.Add(new object?[] { null, "СМР:", null, null, null, 80000, null, 115000 });
        rows.Add(new object?[] { null, "Всего:", null, null, null, 390120, null, 635200 });
        var parsed = ExcelImportParser.ParseWorkbook("equipment.xlsx", [("Вариант 1", rows)]);
        var block = parsed.Blocks.Single();
        PilotRunner.Check(block.Ok && block.CalculatedTotal == 635200m && block.PositionCount == 2501,
            "Equipment parser did not preserve all money/rows");
        var revision = p.Revision();
        var saved = SqlServerExcelImport.Import(p.PilotConnection, null, "QA equipment", "equipment.xlsx",
            [new(block, "kp", "", "", "QA equipment")], revision);
        var id = saved.ContractIds.Single();
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT(*) FROM dbo.contracts WHERE id=@id AND smr_amount=115000 AND transport_amount=20000 AND declared_material=500200 AND declared_total=635200",
            ("@id", id)) == 1, "SQL lost transport/SMR/source totals");
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.qty=2 AND p.price=100 AND p.purchase_price=60",
            ("@id", id)) == 2501, "SQL lost/changed client or purchase prices");
        using (var reopened = p.Conn())
        {
            var estimate = EstimateReader.Load(reopened, checked((int)id));
            PilotRunner.Check(estimate.Positions == 2501 && estimate.Totals.Total == 635200m &&
                estimate.DeclaredMaterial == 500200m && estimate.DeclaredTotal == 635200m &&
                estimate.SourceCheck.Matches == true, "Public reader disagrees with imported Excel money");
        }
        var count = PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.contracts");
        try
        {
            SqlServerExcelImport.Import(p.PilotConnection, null, "stale", "stale.xlsx",
                [new(block, "kp", "", "", "stale")], revision);
            throw new Exception("A stale second client imported a document");
        }
        catch (DBConcurrencyException) { }
        PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.contracts") == count,
            "Stale client left a partial document");
        PilotRunner.Execute(conn, "CREATE TRIGGER dbo.qa_equipment_rollback ON dbo.positions AFTER INSERT AS BEGIN THROW 51000,'QA equipment rollback',1; END");
        var beforeRevision = p.Revision();
        try
        {
            try
            {
                SqlServerExcelImport.Import(p.PilotConnection, null, "rollback", "rollback.xlsx",
                    [new(block, "kp", "", "", "rollback")], beforeRevision);
                throw new Exception("An injected import failure was ignored");
            }
            catch (SqlException) { }
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.contracts") == count &&
                p.Revision() == beforeRevision, "Failed import left a partial document/revision");
        }
        finally { PilotRunner.Execute(conn, "DROP TRIGGER dbo.qa_equipment_rollback"); }

        // OUTPUT alone would certify the identity even when a trigger silently
        // changed its financial header. The new post-DML proof rejects it.
        var beforeObjects = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.objects");
        var beforePositions = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.positions");
        var beforeSystems = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.systems");
        var beforeAudit = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.change_log");
        PilotRunner.Execute(conn, """
            CREATE TRIGGER dbo.qa_equipment_header ON dbo.contracts AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE c SET transport_amount=transport_amount+1
                FROM dbo.contracts c JOIN inserted i ON i.id=c.id
                WHERE i.name=N'QA header fault';
            END
            """);
        try
        {
            try
            {
                SqlServerExcelImport.Import(p.PilotConnection, null, "QA header fault", "header.xlsx",
                    [new(block, "kp", "", "", "QA header fault")], beforeRevision);
                throw new InvalidOperationException("Altered imported contract header was accepted");
            }
            catch (SqlException ex) when (ex.Number == 51007) { }
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.objects") == beforeObjects &&
                PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.contracts") == count &&
                PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.systems") == beforeSystems &&
                PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.positions") == beforePositions &&
                PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.change_log") == beforeAudit &&
                p.Revision() == beforeRevision, "Altered header left a partial Excel import");
        }
        finally { PilotRunner.Execute(conn, "DROP TRIGGER dbo.qa_equipment_header"); }
    }
}
