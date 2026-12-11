using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class UndoSnapshotRowReadTests
{
    [Fact]
    public void LargeSnapshotPreservesSqlScalarTypesNullsColumnOrderAndExclusions()
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("qty", typeof(double));
        table.Columns.Add("price", typeof(decimal));
        table.Columns.Add("updated_by", typeof(string));
        table.Columns.Add("blob", typeof(byte[]));
        for (var i = 1; i <= 2501; i++)
            table.Rows.Add((long)i, i % 2 == 0 ? (object)DBNull.Value : "item",
                i * 0.5, 12.3400m, "ignored", new byte[] { 1, 2 });
        using var reader = table.CreateDataReader();
        var rows = SqlServerUndo.ReadRows(reader, new[] { "updated_by" });
        Assert.Equal(2501, rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            Assert.Equal(new[] { "id", "name", "qty", "price" }, row.Keys.ToArray());
            Assert.Equal((long)i + 1, Assert.IsType<long>(row["id"]));
            Assert.Equal((i + 1) * 0.5, Assert.IsType<double>(row["qty"]));
            Assert.Equal(12.3400m, Assert.IsType<decimal>(row["price"]));
            if (i % 2 == 1) Assert.Null(row["name"]);
            else Assert.Equal("item", Assert.IsType<string>(row["name"]));
        }
    }

    [Fact]
    public void SnapshotReadStillObservesCancellation()
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Rows.Add(1L);
        using var reader = table.CreateDataReader();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerUndo.ReadRows(reader, token: cancellation.Token));
    }
}
