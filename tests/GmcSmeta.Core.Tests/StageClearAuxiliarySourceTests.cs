using System.Data;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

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
        Assert.Contains("var procurement = OptionalId(5);", source);
        Assert.Contains("FROM dbo.movements", membership);
        Assert.Contains("FROM dbo.shipment_lines", membership);
        Assert.Contains("FROM dbo.act_lines", membership);
        Assert.Contains("ORDER BY kind,id", membership);
        Assert.Contains("p.[order],p.qty", membership);
        Assert.Contains("preserveClearMembership: preserveClearMembership", source);

    }

    [Fact]
    public void WholeClearChecksNativeSurvivorOperandsBeforeAndAfterTheSameWrite()
    {
        var source = File.ReadAllText(Source());
        var start = source.IndexOf("private static ClearMembership ReadClearMembership", StringComparison.Ordinal);
        var end = source.IndexOf("private void RequireIntent", start, StringComparison.Ordinal);
        var membership = source[start..end];
        Assert.Contains("p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,p.area_manual", membership);
        Assert.Contains("pr.supplier_id,pr.cost_price,pr.stage,pr.source,pr.order_ref,pr.invoice_ref", membership);
        Assert.Contains("pr.paid_date,pr.due_date,pr.updated_at,pr.updated_by", membership);
        Assert.Contains("ReadClearPosition(reader)", membership);
        Assert.Equal(1, membership.Split("cmd.ExecuteReader(").Length - 1);
    }

    [Fact]
    public void ExactSurvivorReaderRejectsSameIdsWithDifferentPositionOrProcurementValues()
    {
        using var rows = new DataTable();
        Type[] types = [
            typeof(long), typeof(long), typeof(long), typeof(long), typeof(bool), typeof(long), typeof(int), typeof(double),
            typeof(double), typeof(double), typeof(double), typeof(double), typeof(double), typeof(double),
            typeof(long), typeof(double), typeof(string), typeof(string), typeof(string), typeof(string),
            typeof(DateTime), typeof(DateTime), typeof(DateTime), typeof(string)];
        for (var i = 0; i < types.Length; i++) rows.Columns.Add("col" + i, types[i]);
        var at = new DateTime(2026, 12, 17);
        object[] original = [1L, 10L, DBNull.Value, DBNull.Value, true, 100L, 2, 1d,
            1.5d, DBNull.Value, 3d, 4d, 5d, DBNull.Value, 70L, DBNull.Value,
            "none", "buy", "", "счёт ", DBNull.Value, at, at.AddTicks(3), "инженер"];
        SqlStageAllocationCommand.ClearPosition Decode(object[] values)
        {
            rows.Clear();
            rows.Rows.Add(values);
            using var reader = rows.CreateDataReader();
            Assert.True(reader.Read());
            return SqlStageAllocationCommand.ReadClearPosition(reader);
        }
        var survivor = Decode(original);
        var removed = new SqlStageAllocationCommand.ClearPosition(2, 10, null, 3, false);
        var section = new SqlStageAllocationCommand.ClearSection(10, null, null);
        var before = new SqlStageAllocationCommand.ClearMembership([survivor, removed], [section]);
        var after = new SqlStageAllocationCommand.ClearMembership([Decode(original)], [section]);
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(before, after, [2]));
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(after, before, [], [2]));
        (int Ordinal, object Changed)[] drift = [
            (8, Math.BitIncrement(1.5d)), (9, 0d), (10, 0d), (11, 0d), (12, 0d), (13, 0d),
            (14, 71L), (15, 0d), (16, "paid"), (17, "own"), (18, "1"), (19, "счёт"),
            (20, at), (21, at.AddDays(1)), (22, at.AddTicks(4)), (23, "Инженер")];
        foreach (var (ordinal, changed) in drift)
        {
            object[] values = [.. original];
            values[ordinal] = changed;
            var peer = Decode(values);
            Assert.Equal(survivor.Id, peer.Id);
            Assert.Equal(survivor.ProcurementId, peer.ProcurementId);
            Assert.False(SqlStageAllocationCommand.MatchesClearMembership(before,
                after with { Positions = [peer] }, [2]));
            Assert.False(SqlStageAllocationCommand.MatchesClearMembership(after,
                before with { Positions = [peer, removed] }, [], [2]));
        }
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
