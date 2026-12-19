using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpCopySourceSnapshotTests
{
    [Fact]
    public void CaptureUsesTheSameBoundedSourceReaderBeforeDialogAndUnderTheWriter()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlKpCopySourceSnapshot.cs");
        Assert.True(File.Exists(path), "There is no captured source graph to carry through the copy dialog.");
        var file = File.ReadAllText(path);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", file);
        Assert.Contains("cursor.IsCompletedContinuationOf(displayed)", file);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Serializable", file);
        Assert.Contains("SqlServerWorkspace.KpArchiveExistsInSnapshotSql", file);
        Assert.Contains("c.stage_of IS NULL AND c.stage_rest=0", file);
        Assert.Contains("c.base_contract_id IS NULL AND c.agreement_id IS NULL", file);
        Assert.Contains("FROM dbo.agreement_migration_links ml WITH (FORCESEEK) WHERE ml.document_id=c.id", file);
        Assert.DoesNotContain("c.locked=0", file); // locked source may be copied; destination is unsigned

        Assert.Contains("c.stage_no IS NULL OR c.stage_no=0", file);
        Assert.Contains("c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0", file);
        Assert.Contains("FROM dbo.systems sy WITH (FORCESEEK)", file);
        Assert.Contains("FROM (SELECT TOP(@systems) id FROM dbo.systems WITH (FORCESEEK) WHERE contract_id=@source) sy", file);
        Assert.Contains("JOIN dbo.positions p WITH (FORCESEEK) ON p.system_id=sy.id", file);
        Assert.Contains("OPTION (FORCE ORDER, LOOP JOIN)", file);
        Assert.Contains("MaxSystems + 1", file);
        Assert.Contains("MaxPositions + 1", file);
        Assert.Contains("p.cost_note,p.cost_color,p.work_sell,p.work_cost", file);
        Assert.DoesNotContain("meta.rev", file);
        Assert.Contains("try { cmd.Cancel(); }", file);
    }
    [Fact]
    public void DigestBindsNativeFinancialValuesFormulasAndBothHierarchyLevels()
    {
        using var data = Projection();
        var original = Read(data);
        Assert.Equal(original, Read(data));
        foreach (var (table, ordinal, value) in new (int, int, object)[]
        {
            (0, 4, 9L), (0, 5, double.BitIncrement(22d)), (0, 19, "form "),
            (1, 2, 1L), (1, 3, 5L),
            (2, 2, 2L), (2, 3, 1L), (2, 4, true), (2, 11, double.BitIncrement(3d)),
            (2, 13, 0d), (2, 15, "{\"area\":{\"system_id\":2}}"), (2, 17, "=1+2 "),
            (2, 22, 0d), (2, 23, 0d)
        })
        {
            var row = data.Tables[table].Rows[0];
            var prior = row[ordinal];
            row[ordinal] = value;
            Assert.NotEqual(original, Read(data));
            row[ordinal] = prior;
        }
        data.Tables[2].Rows.Clear();
        Assert.NotEqual(original, Read(data));
    }

    [Fact]
    public void SnapshotRejectsMissingWrongOrOverBudgetSourceAndDuplicateEdges()
    {
        using var data = Projection();
        Assert.Throws<SqlWriteDependencyException>(() => Read(data, 98));
        data.Tables[0].Rows[0][1] = SqlKpCopySourceSnapshot.MaxNativeTextBytes;
        Assert.Throws<SqlWriteDependencyException>(() => Read(data)); // aggregate, not just per-row bytes
        data.Tables[0].Rows[0][1] = 12L;
        data.Tables[2].Rows.Add(data.Tables[2].Rows[0].ItemArray);
        Assert.Throws<SqlWriteDependencyException>(() => Read(data));
        data.Tables[0].Rows.Clear();
        Assert.Throws<SqlWriteDependencyException>(() => Read(data));
    }

    private static string Read(DataSet data, long id = 42)
    {
        using var reader = data.CreateDataReader();
        return SqlKpCopySourceSnapshot.ReadDigest(reader, id);
    }

    private static DataSet Projection()
    {
        var data = new DataSet();
        // Concrete DataTables model the three native result shapes, without a SQL Server.
        Add("header", 42L, 12L, "Папка", 77L, 6L, 22d, "kp", "08", "19.12.2026", "КП", "sum",
            7d, 8d, 9d, "", 10d, 11d, "", "", "form", 12d, false);
        Add("sections", 10L, 8L, DBNull.Value, 4L, "Section", "", 0d, "");
        Add("positions", 100L, 12L, 10L, DBNull.Value, false, 1L, 666L, "", "basis", "Name", "ea",
            3d, 100d, DBNull.Value, "", "{\"area\":{\"system_id\":1}}", 22L, "=1+2", 0d, 12d, "", "", DBNull.Value, DBNull.Value);
        return data;

        void Add(string name, params object[] values)
        {
            var table = data.Tables.Add(name);
            for (var i = 0; i < values.Length; i++)
                table.Columns.Add($"c{i}", values[i] == DBNull.Value
                    ? name == "positions" && i >= 13 ? typeof(double) : typeof(long)
                    : values[i].GetType());
            table.Rows.Add(values);
        }
    }
}
