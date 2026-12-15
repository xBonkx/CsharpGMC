using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentSetQtyTerminalTests
{
    [Fact]
    public void SetQtyProofFollowsAuditAndRevisionBeforeCommit()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerShipments.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var method = source[source.IndexOf("public static SqlServerDatabase.SaveResult SetQty(", StringComparison.Ordinal)..
            source.IndexOf("public static SqlServerDatabase.SaveResult AddRowsBatch(", StringComparison.Ordinal)];
        var audit = method.IndexOf("log.ExecuteNonQuery()", StringComparison.Ordinal);
        var revision = method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var proof = method.IndexOf("RequireSetQtyTerminal(conn, tx,", StringComparison.Ordinal);
        Assert.True(audit >= 0 && revision > audit && proof > revision && method.IndexOf("tx.Commit()", StringComparison.Ordinal) > proof);
        Assert.Contains("OUTPUT INSERTED.id INTO @created", method);
        var terminal = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerShipments.WholeScope.cs"));
        Assert.Contains("WHERE id=@line AND (shipment_id<>@sid OR position_id<>@pid)", terminal);
        Assert.Contains("WHERE id=@movement AND (shipment_id IS NULL OR shipment_id<>@sid OR position_id<>@pid)", terminal);
    }

    [Theory]
    [InlineData("fixed")]
    [InlineData("draft")]
    [InlineData("deleted")]
    [InlineData("changed-source-qty")]
    [InlineData("changed-source-null")]
    [InlineData("native-null-source")]
    [InlineData("changed-system")]
    [InlineData("changed-contract")]
    [InlineData("changed-parent")]
    [InlineData("changed-fix")]
    [InlineData("wrong-line-id")]
    [InlineData("escaped-line")]
    [InlineData("duplicate-line")]
    [InlineData("changed-line-qty")]
    [InlineData("missing-movement")]
    [InlineData("changed-movement-qty")]
    [InlineData("wrong-movement-id")]
    [InlineData("wrong-movement-kind")]
    [InlineData("detached-movement")]
    [InlineData("draft-movement")]
    [InlineData("deleted-escaped-movement")]
    [InlineData("deleted-escaped-line")]
    [InlineData("extra-result")]
    public void TerminalProofRejectsChangedSourceOrNonExactPhysicalPair(string scenario)
    {
        const double quantity = 0.1d, sourceQuantity = 4d;
        bool fixedList = scenario is not ("draft" or "draft-movement");
        bool deleted = scenario.StartsWith("deleted", StringComparison.Ordinal);

        static DataTable Columns(params Type[] types)
        {
            var table = new DataTable();
            foreach (var type in types) table.Columns.Add(null, type);
            return table;
        }

        var source = Columns(typeof(long), typeof(long), typeof(long), typeof(double), typeof(bool), typeof(string));
        source.Rows.Add(scenario == "changed-system" ? 9L : 10L, scenario == "changed-contract" ? 21L : 20L,
            scenario == "changed-parent" ? 30L : DBNull.Value,
            scenario is "native-null-source" or "changed-source-null" ? DBNull.Value :
                scenario == "changed-source-qty" ? Math.BitIncrement(sourceQuantity) : sourceQuantity,
            scenario == "changed-fix" ? !fixedList : fixedList, "Материал");

        var line = Columns(typeof(long), typeof(long), typeof(long), typeof(double));
        if (!deleted || scenario == "deleted-escaped-line")
            line.Rows.Add(scenario == "wrong-line-id" ? 201L : 200L,
                scenario is "escaped-line" or "deleted-escaped-line" ? 31L : 30L, 40L,
                scenario == "changed-line-qty" ? Math.BitIncrement(quantity) : quantity);
        if (scenario == "duplicate-line") line.Rows.Add(201L, 30L, 40L, quantity);

        var movement = Columns(typeof(long), typeof(long), typeof(long), typeof(double), typeof(string));
        if ((fixedList && !deleted && scenario != "missing-movement") ||
            scenario is "draft-movement" or "deleted-escaped-movement")
            movement.Rows.Add(scenario == "wrong-movement-id" ? 301L : 300L,
                scenario is "detached-movement" or "deleted-escaped-movement" ? DBNull.Value : 30L, 40L,
                scenario == "changed-movement-qty" ? Math.BitIncrement(quantity) : quantity,
                scenario == "wrong-movement-kind" ? "OUT" : "out");

        var tables = new[] { source, line, movement };
        using var reader = new DataTableReader(scenario == "extra-result" ? [.. tables, Columns(typeof(long))] : tables);
        void Verify() => SqlServerShipments.RequireSetQtyTerminal(reader, 30L, 40L, fixedList,
            new(10L, 20L, null, scenario == "native-null-source" ? null : BitConverter.DoubleToInt64Bits(sourceQuantity)),
            deleted ? null : BitConverter.DoubleToInt64Bits(quantity), 200L, fixedList ? 300L : 0L);
        if (scenario is "fixed" or "draft" or "deleted" or "native-null-source") Verify();
        else Assert.Throws<DBConcurrencyException>(Verify);
    }
}
