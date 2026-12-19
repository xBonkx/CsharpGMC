using Microsoft.Data.Sqlite;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AreaExpandBoundaryTests
{
    // Exercise the actual DELETE predicate on synthetic rows, without a server.
    // A sys expansion must never delete another section with the same display name.
    [Theory]
    [InlineData("sys", "10,11,12,13,14,15")]
    [InlineData("sys_rect", "10,11,12,13,14,15")]
    [InlineData("", "10,11,12,13,14,15")]
    [InlineData("all", "11,12,13,14,15")]
    [InlineData("all_rect", "11,12,13,14,15")]
    public void EmptySectionCleanupUsesActualSummarySystemAndMode(string mode, string expected)
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            ATTACH DATABASE ':memory:' AS dbo;
            CREATE TABLE dbo.systems(id INTEGER PRIMARY KEY,contract_id INTEGER,name TEXT,parent_id INTEGER);
            CREATE TABLE dbo.positions(id INTEGER PRIMARY KEY,system_id INTEGER);
            CREATE TABLE dbo.contracts(id INTEGER PRIMARY KEY,m2_mode TEXT);
            INSERT INTO dbo.contracts VALUES(1,@mode),(2,'all');
            INSERT INTO dbo.systems VALUES(10,1,@name,NULL),(11,1,@name,NULL),(12,2,@name,NULL),
                (13,1,@name,NULL),(14,1,@name,NULL),(15,1,'user',14);
            INSERT INTO dbo.positions VALUES(25,13);
            """;
        cmd.Parameters.AddWithValue("@mode", mode);
        cmd.Parameters.AddWithValue("@name", Area.AllSystems);
        cmd.ExecuteNonQuery();
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("@name", Area.AllSystems);
        cmd.Parameters.AddWithValue("@contract", 1);
        var system = cmd.Parameters.Add("@system", SqliteType.Integer);
        cmd.CommandText = SqlServerDatabase.AreaExpandCleanupSql;
        foreach (var id in new[]{10,12,13,14,15})
        {
            system.Value = id;
            cmd.ExecuteNonQuery();
        }
        cmd.Parameters.Clear();
        cmd.CommandText = "SELECT group_concat(id,',') FROM (SELECT id FROM dbo.systems ORDER BY id)";
        Assert.Equal(expected, cmd.ExecuteScalar());
    }

    [Fact]
    public void ModalApprovalUsesTheDisplayedSnapshotNotALaterReadAtTheSameRevision()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App/EstimateView.AreaCollapse.cs"));
        foreach (var signature in new[]{"private void TransformArea(", "private void ExpandArea("})
        {
            var method = ui.Split(signature)[1].Split("\n    }")[0];
            Assert.True(method.IndexOf("_estimate is not { } snapshot", StringComparison.Ordinal) >= 0);
            Assert.True(method.IndexOf("_estimate is not { } snapshot", StringComparison.Ordinal) <
                method.IndexOf("MessageBox.Show(", StringComparison.Ordinal));
            Assert.Contains("ExecuteAreaTransformAsync(snapshot,", method);
        }
        Assert.Contains("!CommandWriteCurrent(snapshot, revision)", ui);
    }

    [Fact]
    public void ExpandCoreCannotCommitAndCallerReviewsTheResult()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.Core/Db/SqlServerDatabase.AreaCollapse.cs"));
        const string signature = "internal static AreaTransformResult ExpandAreaInTransaction(";
        Assert.Contains(signature, source);
        var outer = source.Split("public static AreaTransformResult ExpandArea(")[1].Split(signature)[0];
        var call = outer.IndexOf("var result = ExpandAreaInTransaction(", StringComparison.Ordinal);
        var rejected = outer.IndexOf("if (!result.Saved) return result;", StringComparison.Ordinal);
        var receipt = outer.IndexOf("DocumentWriteReceipt(", StringComparison.Ordinal);
        var commit = outer.IndexOf("tx.Commit(", StringComparison.Ordinal);
        Assert.True(0 <= call && call < rejected && rejected < receipt && receipt < commit);
        var core = source.Split(signature)[1].Split("internal const string AreaExpandCleanupSql")[0];
        Assert.DoesNotContain("BumpPositionRevision(", core);
        Assert.DoesNotContain("tx.Commit(", core);
        Assert.DoesNotContain("DocumentWriteReceipt(", core);
        Assert.DoesNotContain("Open(connectionString)", core);
        Assert.Contains("RestoreAreaChild(conn, tx,", core);
        Assert.Contains("SqlDmlCount.Execute(restore)", core);
        Assert.Contains("DeleteAreaSummary(conn, tx, summary.Id);", core);
        Assert.Contains("SqlDmlCount.Execute(delete)", core);
        Assert.Contains("new SqlCommand(AreaExpandCleanupSql, conn, tx)", core);
        Assert.Contains("if (SqlFlag.Read(r, 3)) cleanupCandidates.Add(systemId)", core);
    }
}
