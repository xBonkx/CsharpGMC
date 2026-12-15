namespace GmcSmeta.Core.Tests;

public sealed class ShipmentObjectScopeSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", name));
    }

    [Theory]
    [InlineData("SetQty")]
    [InlineData("AddRowsBatch")]
    [InlineData("RemoveRowsBatch")]
    [InlineData("Fix")]
    [InlineData("Unfix")]
    [InlineData("DeleteList")]
    [InlineData("SaveDetails")]
    public void SqlMutationChecksExpectedObjectInsideTransaction(string method)
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        var start = source.IndexOf("public static SqlServerDatabase.SaveResult " + method + "(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var guard = source.IndexOf("if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))", start, StringComparison.Ordinal);
        var transaction = source.IndexOf("BeginTransaction(IsolationLevel.Serializable)", start, StringComparison.Ordinal);
        var next = source.IndexOf("public static SqlServerDatabase.SaveResult ", start + 1, StringComparison.Ordinal);
        Assert.True(transaction > start && guard > transaction && (next < 0 || guard < next));
        Assert.Contains("long? expectedObjectId = null", source[start..transaction]);
        Assert.Contains("AND (@object IS NULL OR sh.object_id=@object)", source);
    }

    [Fact]
    public void AddRowsRequiresExactPersistedLineAndMovementQuantitiesBeforeCommit()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        var start = sql.IndexOf("public static SqlServerDatabase.SaveResult AddRowsBatch(", StringComparison.Ordinal);
        var end = sql.IndexOf("public static SqlServerDatabase.SaveResult RemoveRowsBatch(", start, StringComparison.Ordinal);
        var route = sql[start..end];
        var freeze = route.IndexOf("rows = rows.ToArray()", StringComparison.Ordinal);
        var transaction = route.IndexOf("BeginTransaction(IsolationLevel.Serializable)", StringComparison.Ordinal);
        var audit = route.IndexOf("INSERT INTO dbo.change_log", StringComparison.Ordinal);
        var bump = route.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var proof = route.IndexOf("ReadLinkedLineQuantities(conn, tx, shipmentId, ids, fixedList, expectedNative, header)", StringComparison.Ordinal);
        var commit = route.IndexOf("tx.Commit()", StringComparison.Ordinal);
        Assert.True(freeze >= 0 && transaction > freeze && audit > transaction && bump > audit && proof > bump && commit > proof);
        Assert.Contains("rows.ToDictionary(row => row.PositionId, row => (double)row.Qty)", route);
        var readerStart = sql.IndexOf("internal static Dictionary<long, decimal> ReadLinkedLineQuantities(", StringComparison.Ordinal);
        var readerEnd = sql.IndexOf("internal static decimal LineQty(", readerStart, StringComparison.Ordinal);
        var reader = sql[readerStart..readerEnd];
        Assert.Contains("native != expected", reader);
        Assert.Contains("Convert.ToDouble(reader.GetValue(2), CultureInfo.InvariantCulture) != expected", reader);
        Assert.Contains("quantities.Count != expectedNative.Count", reader);
        Assert.Contains("!matched.Add(id)", reader);
        Assert.Contains("!fixedList || !quantities.TryGetValue", reader);
        Assert.Contains("!matched.Contains(id)", reader);
        Assert.Contains("header = ReadNativeRow(reader, ShipmentHeaderCount)", route);
        Assert.Contains("SqlDmlCount.Execute(log) != 1", route);
        Assert.Contains("cmd.CommandText += ShipmentHeaderSql", reader);
        Assert.Contains("RequireNativeShipmentRow(reader, expectedHeader!, mismatch)", reader);
        Assert.Contains("checkHeader = false", reader);
    }

    [Fact]
    public void WholeShipmentCommandsComparePublishedMembershipAndHeader()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerShipments.WholeScope.cs");
        Assert.Contains("scope.Rows.Count != scope.Shipment.Lines", sql);
        Assert.Contains("current != scope.Shipment", sql);
        Assert.Contains("MatchesRowWriteScope(conn, tx, shipmentId", sql);
        var ui = Source("GmcSmeta.App/ShipmentsPane.WholeScope.cs");
        Assert.Contains("rows.Length != current.Lines", ui);
        Assert.Contains("row.WriteEvidence?.Line is null", ui);
        var writers = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        Assert.Contains("ShipmentsOf(conn, objectId, transaction: tx).SequenceEqual(originalShipments)", writers);
        Assert.Contains("MatchesDraftHeaderScope(conn, tx, shipmentId, expectedObjectId, scope)", writers);
    }

    [Theory]
    [InlineData("SaveDetails", "current.Fixed, revision, _objectId, scope)")]
    [InlineData("Fix", "current.Id, revision, _objectId, scope)")]
    [InlineData("Unfix", "current.Id, revision, _objectId, scope)")]
    [InlineData("DeleteList", "current.Id, revision, _objectId, scope)")]
    [InlineData("AddRowsBatch", "entries, revision, current.Fixed, _objectId, scope)")]
    [InlineData("SetQty", "qty, false, revision, current.Fixed, _objectId, scope)")]
    [InlineData("SetQty", "qty, allowOver, revision, current.Fixed, _objectId, scope)")]
    public void UiPassesItsObjectToSqlMutation(string method, string target)
    {
        var source = Source("GmcSmeta.App/ShipmentsPane.xaml.cs").Replace("\r\n", "\n");
        var start = source.IndexOf("SqlServerShipments." + method + "(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Contains(target, source[start..]);
        Assert.DoesNotContain("IsActiveShipment(conn, tx, shipmentId, null)", Source("GmcSmeta.Core/Db/SqlServerShipments.cs"));
    }
}
