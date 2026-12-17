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

    [Fact]
    public void AllScopedAllocationsRecordAfterBusinessWritesAndBeforeNativeProof()
    {
        var path = Source();
        var source = File.ReadAllText(path);
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var record = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent,", apply, StringComparison.Ordinal);
        var writer = source.IndexOf("var moneyPlans = SqlServerStages.ApplyScopedAllocations(", apply, StringComparison.Ordinal);
        var after = source.IndexOf("var after = Read(", apply, StringComparison.Ordinal);
        var money = source.IndexOf("SqlServerStages.RequireAllocationMoney", after, StringComparison.Ordinal);
        var rows = source.IndexOf("VerifyScopedRemovedAllocationRows(conn, tx, removedPhysicalIds)", after, StringComparison.Ordinal);
        var sections = source.IndexOf("VerifyScopedRemovedAllocationSections(conn, tx, removedSections)", after, StringComparison.Ordinal);
        var clear = source.IndexOf("!MatchesClearMembership(", after, StringComparison.Ordinal);
        var receipt = source.IndexOf("var receipt = new SqlWriteReceipt(intent, applied)", after, StringComparison.Ordinal);
        var publish = source.IndexOf("confirmedReadback = after", after, StringComparison.Ordinal);
        Assert.True(record > apply && writer > record && after > writer && money > after &&
            rows > money && sections > rows && clear > sections && receipt > clear && publish > receipt);
        Assert.Equal(1, source[apply..publish].Split("SqlWriteReceiptStore.Record(").Length - 1);
        Assert.Equal(1, source[after..publish].Split("VerifyScopedRemovedAllocationRows(").Length - 1);
        Assert.Contains("afterFinalWrite: recordReceipt", source[writer..after]);

        var executor = File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "SqlWriteExecutor.cs"));
        var dispatch = executor.IndexOf("if (adapter is SqlStageAllocationCommand allocation)", StringComparison.Ordinal);
        var generic = executor.IndexOf("var receipt = adapter.Apply(", StringComparison.Ordinal);
        Assert.InRange(dispatch, 0, generic - 1);
        Assert.Contains("allocation.ApplyAndRecord(conn, tx, intent)", executor[dispatch..generic]);
    }

    [Fact]
    public void CreatedSectionProofConsumesItsOwnRecursiveInsertIdsBeforePublication()
    {
        var path = Source();
        var directory = Path.GetDirectoryName(path)!;
        var source = File.ReadAllText(path);
        var shared = File.ReadAllText(Path.Combine(directory, "SqlServerStages.ScopedAllocation.cs"));
        var kernel = File.ReadAllText(Path.Combine(directory, "SqlServerStages.cs"));
        Assert.Contains("onCreatedSection: onCreatedSection", shared);
        Assert.Contains("StageSystemFor(conn, tx, stageId, fullId, parent, creating, onCreated)", kernel);
        var insert = kernel.IndexOf("OUTPUT INSERTED.id INTO @created", kernel.IndexOf("private static long StageSystemFor", StringComparison.Ordinal), StringComparison.Ordinal);
        var callback = kernel.IndexOf("onCreated?.Invoke(stageId, srcSystemId, newId)", insert, StringComparison.Ordinal);
        Assert.InRange(callback, insert + 1, kernel.IndexOf("private static long CopyStageRow", insert, StringComparison.Ordinal) - 1);
        Assert.Contains("RequireCreatedIdentity(createdSections, key.Contract, key.Source, saved.Id, section: true)", source);
        Assert.Contains("createdPhysicalIds.Count != 0 || createdSections.Count != 0", source);

        var created = new Dictionary<(long Stage, long Source), long> { [(2, 10)] = 100, [(2, 11)] = 101 };
        GmcSmeta.Core.Db.SqlStageAllocationCommand.RequireCreatedIdentity(created, 2, 10, 100, section: true);
        Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
            GmcSmeta.Core.Db.SqlStageAllocationCommand.RequireCreatedIdentity(created, 2, 11, 102, section: true));
    }

    private static string Source([CallerFilePath] string test = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs"));
}
