using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentPrintBatchTests
{
    private static DataTable Table(params Type[] columns)
    {
        var table = new DataTable();
        for (var i = 0; i < columns.Length; i++)
            table.Columns.Add("c" + i, columns[i]);
        return table;
    }

    private static DataTable[] Fixture(long count = 2)
    {
        var header = Table(typeof(string), typeof(DateTime), typeof(string), typeof(string),
            typeof(string), typeof(string), typeof(bool));
        header.Rows.Add("42", new DateTime(2026, 11, 29), "Объект", "Получатель", "Выдал", "", true);
        var lines = Table(typeof(string), typeof(string), typeof(string), typeof(string),
            typeof(string), typeof(string), typeof(decimal), typeof(long), typeof(string));
        lines.Rows.Add("main", "7", "А", "В1", "Позиция", "шт", 2.5m, DBNull.Value, "");
        lines.Rows.Add("dop", "", "Б", "В1", "Компонент", DBNull.Value, DBNull.Value, 19L, "Примечание");
        var total = Table(typeof(long));
        total.Rows.Add(count);
        return new[] { header, lines, total };
    }

    [Fact]
    public void ReadsAllThreeResultSetsWithoutChangingOrderOrNullConversions()
    {
        using var reader = new DataTableReader(Fixture());
        var data = SqlServerShipmentPrintData.ReadSnapshot(reader);
        Assert.Equal("42", data.Number);
        Assert.Equal(new DateTime(2026, 11, 29), data.Date);
        Assert.Equal("Объект", data.ObjectName);
        Assert.Equal("Получатель", data.Recipient);
        Assert.Equal("Выдал", data.IssuedBy);
        Assert.True(data.Fixed);
        Assert.Collection(data.Lines,
            line => Assert.Equal(new SqlServerShipmentPrintData.Line("Договор № 7 — А", "В1",
                "Позиция", "шт", 2.5m, "", false), line),
            line => Assert.Equal(new SqlServerShipmentPrintData.Line("ДС — Б", "В1",
                "Компонент", "", 0m, "Примечание", true), line));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(3L)]
    public void RejectsMismatchedUnfilteredCount(long count)
    {
        using var reader = new DataTableReader(Fixture(count));
        Assert.Throws<InvalidOperationException>(() => SqlServerShipmentPrintData.ReadSnapshot(reader));
    }

    [Fact]
    public void RejectsMissingHeaderOrResultSetButAllowsEmptyShipment()
    {
        var absent = Fixture();
        absent[0].Rows.Clear();
        using (var reader = new DataTableReader(absent))
            Assert.Throws<InvalidOperationException>(() => SqlServerShipmentPrintData.ReadSnapshot(reader));
        using (var reader = new DataTableReader(Fixture().Take(2).ToArray()))
            Assert.Throws<InvalidOperationException>(() => SqlServerShipmentPrintData.ReadSnapshot(reader));
        var empty = Fixture(0);
        empty[1].Rows.Clear();
        using var valid = new DataTableReader(empty);
        Assert.Empty(SqlServerShipmentPrintData.ReadSnapshot(valid).Lines);
    }
}
