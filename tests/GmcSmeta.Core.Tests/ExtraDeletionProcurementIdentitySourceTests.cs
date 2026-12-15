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
    [Fact]
    public void FreshOwnedExtraDeletionProvesTerminalStateAfterJournalInsertWithoutRecheckingReplay()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlWriteExecutor.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var replay = source.IndexOf("if (prior.State != SqlWriteJournalState.NotRecorded)", StringComparison.Ordinal);
        var record = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var check = source.IndexOf("deletion.VerifyTerminalDeletion(conn, tx)", StringComparison.Ordinal);
        var success = source.IndexOf("return (SqlWriteJournalResult.Recorded(receipt), false)", StringComparison.Ordinal);
        Assert.True(replay >= 0 && record > replay && check > record && success > check);

        var deletion = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraDelete.cs"));
        Assert.Contains("internal void VerifyTerminalDeletion(", deletion);
        var proof = deletion[deletion.IndexOf("internal void VerifyTerminalDeletion(", StringComparison.Ordinal)..
            deletion.IndexOf("internal bool CaptureConfirmedAbsence(", StringComparison.Ordinal)];
        Assert.Contains("ReadExtraDeleteOwner(", proof);
        Assert.Contains("SequenceEqual(expectedOrders)", proof);
        Assert.Contains("ExtraDeletionAbsent(conn, tx, ids, default, procurementIds)", proof);
        Assert.Contains("FROM dbo.systems sy", deletion);
        Assert.Contains("LEFT JOIN dbo.positions p", deletion);
        Assert.Contains("seenSystems.SetEquals(systems)", deletion);
        Assert.Contains("bool allowIndependentStage = false", deletion);
        Assert.Contains("positions && !reader.IsDBNull(reader.GetOrdinal(\"stage_src\"))", deletion);
        Assert.Contains("ReadExtraDeleteOwner(conn, tx, contract, default, allowIndependentStage: true) != owner", proof);
        var apply = deletion[deletion.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal)..
            deletion.IndexOf("internal void VerifyTerminalDeletion(", StringComparison.Ordinal)];
        Assert.Contains("ReadExtraDeleteOwner(conn, tx, contract, default, allowIndependentStage: true) != owner", apply);
        Assert.Contains("new(SqlWriteEntity.Contract, identity.ContractId, \"stage_sum\"), owner.StageTarget", deletion);
    }

    [Fact]
    public void ExtraDeletionHasNarrowIndependentOwnerQueryWithoutWeakeningStructuralOrSignedKsGuards()
    {
        var general = GmcSmeta.Core.Db.SqlSectionOrderOriginal.OwnedIdentitySql;
        var extra = GmcSmeta.Core.Db.SqlSectionOrderOriginal.IndependentExtraDeleteIdentitySql;
        Assert.Contains("c.stage_of IS NULL OR c.stage_sum IS NULL", general);
        Assert.Contains("a.signed<>0 OR c.kind=N'kp'", general);
        Assert.DoesNotContain("c.stage_of IS NULL OR c.stage_sum IS NULL", extra);
        Assert.DoesNotContain("a.signed<>0 OR c.kind=N'kp'", extra);
        Assert.Contains(",c.stage_sum ", extra);
        Assert.Contains("AND c.locked=0", extra);
        Assert.Contains("WHERE a.contract_id=c.id AND a.signed<>0", extra);
        Assert.Contains("al.position_id=p.id AND (a.contract_id<>c.id OR a.signed<>0)", extra);
        Assert.Contains("c.stage_rest=0 AND o.archived=0", extra);
        Assert.Contains("r.locked=0", extra);
        // Every structure/ownership/manifest predicate after the isolated
        // admission clause remains identical, including cross-owner act links.
        const string graph = "AND NOT EXISTS(SELECT 1 FROM dbo.systems sy";
        Assert.Equal(general[general.IndexOf(graph, StringComparison.Ordinal)..],
            extra[extra.IndexOf(graph, StringComparison.Ordinal)..]);
    }
}
