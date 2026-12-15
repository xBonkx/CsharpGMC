namespace GmcSmeta.Core.Tests;

public sealed class ExtraDeletionProcurementIdentitySourceTests
{
    [Fact]
    public void OwnedExtraDeletionChecksItsNativeProcurementPrimaryKeysBeforeAndAfterCommit()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraDelete.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        Assert.Contains("reader.GetOrdinal(\"id\")", source);
        Assert.Contains("reader.GetOrdinal(\"position_id\")", source);
        Assert.Contains("procurementIds.TryAdd(positionId, procurementId)", source);
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var readback = source.IndexOf("internal bool CaptureConfirmedAbsence(", StringComparison.Ordinal);
        Assert.True(apply >= 0 && readback > apply);
        Assert.Contains("ApplyExtraDeletion(conn, tx, contract, plan, procurementIds);", source[apply..readback]);
        Assert.Contains("ExtraDeletionAbsent(conn, tx, ids, token, procurementIds)", source[readback..]);
        var bulk = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerProcurement.BulkExtras.cs"));
        Assert.Contains("BuildExtraDeletionAbsenceQuery(chunk, procurementIds)", bulk);
        Assert.Contains("OR id IN (", bulk);
        Assert.Contains("SqlDbType.BigInt).Value = physicalIds[i]", bulk);
    }
}
