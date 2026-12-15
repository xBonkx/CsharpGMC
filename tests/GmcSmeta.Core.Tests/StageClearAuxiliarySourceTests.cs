using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class StageClearAuxiliarySourceTests
{
    [Fact]
    public void WholeClearProjectsProcurementIdentityWithExistingPositionRead()
    {
        var source = File.ReadAllText(Source());
        var start = source.IndexOf("private static ClearMembership ReadClearMembership", StringComparison.Ordinal);
        var end = source.IndexOf("private void RequireIntent", start, StringComparison.Ordinal);
        var membership = source[start..end];
        Assert.Contains("pr.id AS procurement_id", membership);
        Assert.Contains("LEFT JOIN dbo.procurement pr ON pr.position_id=p.id", membership);
        Assert.Contains("WHERE sy.contract_id=@stage ORDER BY p.id", membership);
        Assert.Contains("OptionalId(5)", membership);
        Assert.Contains("FROM dbo.movements", membership);
        Assert.Contains("FROM dbo.shipment_lines", membership);
        Assert.Contains("FROM dbo.act_lines", membership);
        Assert.Contains("ORDER BY kind,id", membership);
        Assert.Contains("p.[order],p.qty", membership);
        Assert.Contains("preserveClearMembership: preserveClearMembership", source);

    }

    [Fact]
    public void OrdinaryClearUndoBindsNativePostimageToItsOwnInsertIds()
    {
        var path = Source();
        var source = File.ReadAllText(path);
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var writer = source.IndexOf("SqlServerStages.ApplyScopedAllocations(", apply, StringComparison.Ordinal);
        var read = source.IndexOf("var after = Read(", writer, StringComparison.Ordinal);
        var proof = source.IndexOf("RequireCreatedIdentity(createdPhysicalIds", read, StringComparison.Ordinal);
        var receipt = source.IndexOf("var receipt = new SqlWriteReceipt", read, StringComparison.Ordinal);
        Assert.True(writer > apply && read > writer && proof > read && receipt > proof);
        var directory = Path.GetDirectoryName(path)!;
        var shared = File.ReadAllText(Path.Combine(directory, "SqlServerStages.ScopedAllocation.cs"));
        Assert.Contains("onCreatedComponent: recordCreated, onCreatedRoot: recordCreated", shared);
        var kernel = File.ReadAllText(Path.Combine(directory, "SqlServerStages.cs"));
        var insert = kernel.IndexOf("currentId = CopyStageRow(", StringComparison.Ordinal);
        Assert.True(insert >= 0);
        Assert.Contains("onCreatedRoot?.Invoke(sourceId, currentId.Value)", kernel[insert..]);
    }

    private static string Source([CallerFilePath] string test = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs"));
}
