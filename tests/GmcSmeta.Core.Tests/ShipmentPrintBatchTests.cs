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
    public void ReadsScopedNativeIdentityIncludingNullableParentRawNoteAndQuantity()
    {
        var tables = Fixture();
        var rows = tables[1];
        foreach (var column in new[] { "line", "position", "contract", "system", "systemOrder", "positionOrder" })
            rows.Columns.Add(column, typeof(long));
        foreach (var column in new[] { "rawNumber", "rawContractName", "rawNote" })
            rows.Columns.Add(column, typeof(string));
        rows.Rows[0][9] = 9L;
        rows.Rows[0][10] = 10L;
        rows.Rows[0][11] = 7L;
        rows.Rows[0][12] = 5L;
        rows.Rows[0][14] = 1L;
        rows.Rows[0][15] = "7";
        rows.Rows[0][16] = "А";
        rows.Rows[1][9] = 22L;
        rows.Rows[1][10] = 20L;
        rows.Rows[1][11] = 8L;
        rows.Rows[1][12] = 5L;
        rows.Rows[1][13] = 0L;
        rows.Rows[1][16] = "Б";
        rows.Rows[1][17] = "Примечание";
        using var reader = new DataTableReader(tables);
        var native = Assert.IsAssignableFrom<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(
            SqlServerShipmentPrintData.ReadSnapshot(reader, captureNative: true).NativeLines);
        Assert.Equal(9L, native[0].LineId);
        Assert.Equal(10L, native[0].PositionId);
        Assert.Equal(7L, native[0].ContractId);
        Assert.Equal(5L, native[0].SystemId);
        Assert.Null(native[0].ParentId);
        Assert.Null(native[0].SystemOrder);
        Assert.Null(native[0].Note);
        Assert.Equal(BitConverter.DoubleToInt64Bits(2.5), native[0].QuantityBits);
        Assert.Equal(19L, native[1].ParentId);
        Assert.Equal(0L, native[1].SystemOrder);
        Assert.Null(native[1].QuantityBits);
    }

    [Fact]
    public void ExactDisplayedMembershipAndTerminalPrintRejectNativeDriftButAllowUnrelatedJournal()
    {
        var line = new SqlServerShipmentPrintData.NativeLine(9, 10, 7, 5, null, BitConverter.DoubleToInt64Bits(2.5),
            null, 1, "main", "7", "А", "В1", "Позиция", "шт", null);
        var second = line with { LineId = 22, PositionId = 20 };
        Assert.True(SqlServerShipmentPrintData.SameDisplayedLines([second, line], [line, second]));
        Assert.False(SqlServerShipmentPrintData.SameDisplayedLines([line], null));
        Assert.False(SqlServerShipmentPrintData.SameDisplayedLines([line, second], [line, line]));
        var changed = new[] { line with { LineId = 11 }, line with { ParentId = 0 }, line with { ContractId = 8 },
            line with { SystemOrder = 0 }, line with { Note = "" }, line with { SystemId = 6 },
            line with { QuantityBits = BitConverter.DoubleToInt64Bits(Math.BitIncrement(2.5)) } };
        foreach (var fresh in changed)
            Assert.False(SqlServerShipmentPrintData.SameDisplayedLines([line], [fresh]));

        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 10, 2, 9);
        var final = new SqlWriteFeedCursor(epoch, 11, 2, 9);
        IReadOnlySet<string> kinds = new HashSet<string>();
        var next = new SqlWriteFeedPage(final, [new(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 11,
            [new(SqlWriteEntity.Contract, 77, "number")])]);
        using var print = new DataTableReader(Fixture());
        var staged = SqlServerShipmentPrintData.ReadSnapshot(print) with
        { NativeLines = [line, second], ObjectId = 4, ShipmentId = 23, ReadCursor = cursor, ReadKinds = kinds };
        Assert.Same(final, SqlKpExportProjection.Confirm(cursor, kinds, next, 10, kinds, () =>
            SqlServerShipmentPrintData.SamePrint(staged, staged with { ReadCursor = final, ReadKinds = null })));
        Assert.False(final.IsCompletedContinuationOf(new SqlWriteFeedCursor(epoch, 12, 2, 9)));
        Assert.False(SqlServerShipmentPrintData.SamePrint(staged, staged with { NativeLines = [second, line] }));
        Assert.False(SqlServerShipmentPrintData.SamePrint(staged, staged with { ObjectId = 5 }));
        Assert.False(SqlServerShipmentPrintData.SamePrint(staged, staged with { Fixed = false }));
        foreach (var fresh in changed)
            Assert.False(SqlServerShipmentPrintData.SamePrint(staged, staged with { NativeLines = [fresh, second] }));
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
