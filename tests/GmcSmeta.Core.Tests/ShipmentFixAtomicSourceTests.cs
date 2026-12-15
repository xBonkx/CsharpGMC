using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentFixAtomicSourceTests
{
    [Fact]
    public void FixConfirmsTerminalLedgerAfterEveryWriteAndBeforeCommit()
    {
        const string file = "SqlServerShipments.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        var start = source.IndexOf("public static SqlServerDatabase.SaveResult Fix(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("public static SqlServerDatabase.SaveResult Unfix(", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var method = source[start..end];
        var audit = method.IndexOf("log.ExecuteNonQuery();", StringComparison.Ordinal);
        var bump = method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var proof = method.IndexOf("RequireFixedShipmentTerminal(conn, tx, shipmentId, objectId, expected);", StringComparison.Ordinal);
        var commit = method.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(audit >= 0 && bump > audit && proof > bump && commit > proof);
        Assert.Contains("BitConverter.DoubleToInt64Bits(row.NativeQty)", method[..audit]);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("wrong-header")]
    [InlineData("unfixed")]
    [InlineData("extra-line")]
    [InlineData("duplicate-line")]
    [InlineData("wrong-line-float")]
    [InlineData("wrong-line-owner")]
    [InlineData("missing-movement")]
    [InlineData("extra-movement")]
    [InlineData("duplicate-movement")]
    [InlineData("wrong-kind")]
    [InlineData("wrong-movement-float")]
    [InlineData("extra-result")]
    public void TerminalProofRequiresExactHeaderAndFullNativeLedgers(string change)
    {
        const double parameter = 0.1d;
        var rawDraft = Math.BitIncrement(parameter);
        var expected = new Dictionary<long, (long Line, long Movement)>
        {
            [7] = (BitConverter.DoubleToInt64Bits(rawDraft), BitConverter.DoubleToInt64Bits(parameter)),
            [9] = (BitConverter.DoubleToInt64Bits(2d), BitConverter.DoubleToInt64Bits(2d))
        };
        var header = new DataTable();
        header.Columns.Add("object_id", typeof(long));
        header.Columns.Add("fixed", typeof(bool));
        header.Rows.Add(change == "wrong-header" ? 11L : 10L, change != "unfixed");

        var lines = new DataTable();
        lines.Columns.Add("position_id", typeof(long));
        lines.Columns.Add("qty", typeof(double));
        lines.Columns.Add("in_owner_scope", typeof(bool));
        lines.Rows.Add(7L, change == "wrong-line-float" ? parameter : rawDraft, change != "wrong-line-owner");
        lines.Rows.Add(9L, 2d, true);
        if (change == "extra-line") lines.Rows.Add(99L, 1d, false);
        if (change == "duplicate-line") lines.Rows.Add(7L, rawDraft, true);

        var movements = new DataTable();
        movements.Columns.Add("position_id", typeof(long));
        movements.Columns.Add("kind", typeof(string));
        movements.Columns.Add("qty", typeof(double));
        if (change != "missing-movement") movements.Rows.Add(9L, "out", 2d);
        movements.Rows.Add(7L, change == "wrong-kind" ? "OUT" : "out",
            change == "wrong-movement-float" ? rawDraft : parameter);
        if (change == "extra-movement") movements.Rows.Add(99L, "out", 1d);
        if (change == "duplicate-movement") movements.Rows.Add(7L, "out", parameter);

        using var reader = new DataTableReader(change == "extra-result"
            ? new[] { header, lines, movements, header } : new[] { header, lines, movements });
        if (change == "exact")
            SqlServerShipments.RequireFixedShipmentTerminal(reader, 10, expected);
        else
            Assert.Throws<DBConcurrencyException>(() =>
                SqlServerShipments.RequireFixedShipmentTerminal(reader, 10, expected));
    }
}
