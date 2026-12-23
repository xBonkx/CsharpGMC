using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateOpeningSiblingOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullOpeningKeepsSiblingOrderVisibilityNumberingAndFinancialOwnership(bool manual)
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        Database.EnsureSchema(conn);
        var obj = LegacyDocuments.CreateObject(conn, "Opening", form: manual ? "r4" : "");
        var contract = (int)LegacyDocuments.CreateContract(conn, obj, "kp");
        var section = LegacyDocuments.AddSystem(conn, contract, "Root");
        var sub = LegacyDocuments.AddSystem(conn, contract, "Sub", section);
        var a = LegacyDocuments.AddPosition(conn, section, "A", qty: 2m, price: 10m);
        var b = LegacyDocuments.AddPosition(conn, section, "B", price: 5m);
        var c = LegacyDocuments.AddPosition(conn, section, "C", parentPositionId: a);
        var d = LegacyDocuments.AddPosition(conn, section, "D", parentPositionId: a);
        var outside = LegacyDocuments.AddPosition(conn, section, "Outside", price: 99m);
        var subPosition = LegacyDocuments.AddPosition(conn, sub, "E", qty: 2m, price: 3m);
        var deep = LegacyDocuments.AddPosition(conn, section, "Grandchild");
        var foreign = LegacyDocuments.AddPosition(conn, sub, "Cross-section child");
        // Shadow only this connection's synthetic rows. Native NULL precedes -1 in SQL;
        // the reader normalizes NULL to zero and sorts each actual sibling group.
        const string imported = """{"B":"R4","m2":false}""";
        Database.Exec(conn, $"""
            CREATE TEMP TABLE positions AS SELECT * FROM main.positions;
            UPDATE temp.positions SET num='N'||id, basis='', extra_json='{imported}',
                "order"=CASE WHEN id IN ({a},{c}) THEN NULL WHEN id IN ({b},{d}) THEN -1 ELSE 10 END;
            UPDATE temp.positions SET out_of_kp=1 WHERE id={outside};
            UPDATE temp.positions SET parent_id={c} WHERE id={deep};
            UPDATE temp.positions SET parent_id={a} WHERE id={foreign};
            UPDATE systems SET source_num='S'||id;
            """);

        var document = EstimateReader.Load(conn, contract);
        Assert.Equal(new[] { "Root", "B", "A", "D", "C", "Outside", "Sub", "E" }, document.Rows.Select(row => row.Name));
        Assert.Equal(manual ? new[] { $"S{section}", $"N{b}", $"N{a}", $"N{d}", $"N{c}", $"N{outside}", $"S{sub}", $"N{subPosition}" }
            : new[] { "1", "2", "3", "", "", "", "4", "5" }, document.Rows.Select(row => row.Num));
        Assert.Equal(new[] { 0,1,1,2,2,1,1,2 }, document.Rows.Select(r => r.Level));
        Assert.Equal(31m, document.Totals.Materials);
        Assert.Equal(new[] { 31m, 6m }, document.Rows.Where(r => r.IsSystem).Select(r => r.Amount));
        Assert.Equal(8, document.Totals.Positions); // financial source includes even non-displayed children
        Assert.Equal(6, document.Positions);
        Assert.All(document.PositionsInOrder, r =>
        {
            Assert.Same(r, document.Rows[r.SortKey]);
            Assert.True(r.IsAreaSummary);
            Assert.Equal(manual ? "R4" : "", r.Basis);
        });
    }
}
