namespace GmcSmeta.Core.Tests;

public sealed class AgreementProcurementScopeSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void HistoricalShipmentLinesRequireObjectIdentityBeforeMapping()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        Assert.Contains("CASE WHEN c.object_id=sh.object_id THEN c.id END AS contract_id", sql);
        var start = sql.IndexOf("public static List<ShipmentLineRow> LinesOf", StringComparison.Ordinal);
        var guard = sql.IndexOf("if (r.IsDBNull(9))", start, StringComparison.Ordinal);
        var map = sql.IndexOf("var line = new ShipmentLineRow(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && guard > start && map > guard);
        Assert.Contains("ContractId = SqlInteger.ReadInt64(r, 9)", sql);
        Assert.Contains("ContractId = line.ContractId, PositionId = line.PositionId",
            Source("GmcSmeta.App/ShipmentsPane.Loading.cs"));
    }

    [Fact]
    public void PricedExtraAndSupplementPreserveProcurementAndLegalIdentity()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerProcurement.Extras.cs");
        Assert.Contains("updated_at,updated_by,responsible,buy_name", sql);
        Assert.Contains("cost.Parameters.Add(\"@name\", SqlDbType.NVarChar, 255).Value = name.Trim();", sql);
        Assert.Contains("SqlServerAgreements.AttachNewDocument(conn, tx, dopId);", sql);
        Assert.Contains("UPDATE dbo.positions SET system_id=@target,out_of_kp=0,price=@price", sql);
        Assert.DoesNotContain("DELETE FROM dbo.movements", sql);
    }
}
