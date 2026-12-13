using GmcSmeta.Core.Db;

internal static class PilotDmlCountRegression
{
    internal static void QuantityAndCharges(PilotRunner p)
    {
        using var conn = p.Conn();
        PilotRunner.Execute(conn, """
            ;WITH n AS(SELECT TOP(257) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i
                FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
              SELECT @sys,N'Owned count regression',10,100,2,i FROM n;
            UPDATE dbo.contracts SET smr_mode=N'pos' WHERE id=@contract;
            """, ("@sys", p.LargeSystem), ("@contract", p.LargeContract));
        var ids = new List<long>();
        using (var read = new Microsoft.Data.SqlClient.SqlCommand("SELECT id FROM dbo.positions WHERE system_id=@id ORDER BY [order],id", conn))
        {
            read.Parameters.AddWithValue("@id", p.LargeSystem);
            using var reader = read.ExecuteReader();
            while (reader.Read()) ids.Add(SqlInteger.ReadInt64(reader, 0));
        }
        PilotRunner.Check(ids.Count == 257, "Quantity/changing-charge fixture must cross 250-row batch boundary");
        var act = SqlServerActs.Create(p.PilotConnection, p.LargeContract, p.Revision());
        var initial = SqlServerActs.SetQuantitiesAndChargesBatch(p.PilotConnection, p.LargeContract, act,
            ids.Select(id => (id, 3m)).ToArray(), new(null, 17m, 23m), p.Revision());
        PilotRunner.Check(initial.Saved, initial.Error ?? "Quantity/charge save rejected after set-based DML");
        string State() => PilotRunner.Text(conn, """
            SELECT a.id,a.smr_amount,a.transport_amount,a.pnr_amount,
              JSON_QUERY((SELECT l.* FROM dbo.act_lines l WHERE l.act_id=a.id ORDER BY l.id FOR JSON PATH,INCLUDE_NULL_VALUES)) lines
            FROM dbo.acts a WHERE a.id=@act FOR JSON PATH,INCLUDE_NULL_VALUES
            """, ("@act", act));
        PilotRunner.Check(PilotRunner.Double(conn, "SELECT smr_amount FROM dbo.acts WHERE id=@id", ("@id", act)) == 1542 &&
            PilotRunner.Double(conn, "SELECT transport_amount FROM dbo.acts WHERE id=@id", ("@id", act)) == 17 &&
            PilotRunner.Double(conn, "SELECT pnr_amount FROM dbo.acts WHERE id=@id", ("@id", act)) == 23,
            "Quantity/charge amounts differ from independent expected result");
        var before = State(); var revision = p.Revision();
        var rejected = SqlServerActs.SetQuantitiesAndChargesBatch(p.PilotConnection, p.LargeContract, act,
            ids.Select((id, i) => (id, i == 256 ? 11m : 4m)).ToArray(), new(null, 99m, 98m), revision);
        PilotRunner.Check(!rejected.Saved && p.Revision() == revision && State() == before,
            "Late quantity overrun partially changed a charge or line");
        var updated = SqlServerActs.SetQuantitiesAndChargesBatch(p.PilotConnection, p.LargeContract, act,
            ids.Select((id, i) => (id, i == 0 ? 0m : 4m)).ToArray(), new(null, 29m, 31m), revision);
        PilotRunner.Check(updated.Saved && PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE act_id=@id AND qty=4 AND price=100 AND work_price=2", ("@id", act)) == 256 &&
            PilotRunner.Double(conn, "SELECT smr_amount FROM dbo.acts WHERE id=@id", ("@id", act)) == 2048,
            "Mixed quantity insert/update/delete plus charges rejected or miscalculated");
    }

    internal static void CopySection(PilotRunner p)
    {
        using var conn = p.Conn();
        PilotRunner.Execute(conn, """
            ;WITH n AS(SELECT TOP(129) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i
                FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT dbo.positions(system_id,name,qty,price,[order])
              SELECT @sys,N'Owned copied root',2,3,i FROM n;
            INSERT dbo.positions(system_id,parent_id,name,qty,price,[order])
              SELECT system_id,id,N'Owned copied child',4,5,0 FROM dbo.positions WHERE system_id=@sys;
            """, ("@sys", p.LargeSystem));
        var copied = SqlServerSystemCopy.CopySystem(p.PilotConnection, p.LargeContract, p.LargeSystem, "Copied owned section", p.Revision());
        PilotRunner.Check(copied.Saved, copied.Error ?? "System copy rejected after batched inserts");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@contract AND s.name=N'Copied owned section'
            """, ("@contract", p.LargeContract)) == 258, "Copied row closure incomplete");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions ch JOIN dbo.systems s ON s.id=ch.system_id
            WHERE s.contract_id=@contract AND s.name=N'Copied owned section' AND ch.parent_id IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.positions root WHERE root.id=ch.parent_id AND root.system_id=ch.system_id AND root.parent_id IS NULL)
            """, ("@contract", p.LargeContract)) == 0, "Copied child kept foreign source parent");
    }
}
