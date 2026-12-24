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
        var dispatch = source.IndexOf("deletion.ApplyAndRecord(conn, tx, intent)", StringComparison.Ordinal);
        var fallback = source.IndexOf("var receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal);
        Assert.True(replay >= 0 && dispatch > replay && fallback > dispatch);

        var deletion = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraDelete.cs"));
        var execute = deletion.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal);
        var record = deletion.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var check = deletion.IndexOf("VerifyTerminalDeletion(conn, tx, excluded, survivorAmounts)", StringComparison.Ordinal);
        Assert.True(execute >= 0 && record > execute && check > record);
        var proof = deletion[deletion.IndexOf("private void VerifyTerminalDeletion(", StringComparison.Ordinal)..
            deletion.IndexOf("internal bool CaptureConfirmedAbsence(", StringComparison.Ordinal)];
        Assert.Contains("ReadIndependentExtraDeleteOwner(", proof);
        Assert.Contains("SequenceEqual(expectedOrders)", proof);
        Assert.Contains("ExtraDeletionAbsent(conn, tx, ids, default, procurementIds)", proof);
        Assert.Contains("FROM dbo.systems sy", deletion);
        Assert.Contains("LEFT JOIN dbo.positions p", deletion);
        Assert.Contains("seenSystems.SetEquals(systems)", deletion);
        Assert.Contains("bool allowIndependentStage = false", deletion);
        Assert.Contains("positions && !reader.IsDBNull(reader.GetOrdinal(\"stage_src\"))", deletion);
        Assert.Contains("ReadIndependentExtraDeleteOwner(conn, tx, contract, default) != owner", proof);
        var apply = deletion[deletion.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal)..
            deletion.IndexOf("private void VerifyTerminalDeletion(", StringComparison.Ordinal)];
        Assert.Contains("ReadIndependentExtraDeleteOwner(conn, tx, contract, default) != owner", apply);
        Assert.Contains("new(SqlWriteEntity.Contract, identity.ContractId, \"stage_sum\"), owner.StageTarget", deletion);
        Assert.Contains("!MatchesSignedHistory(conn, tx, contract)", apply);
        Assert.Contains("!MatchesSignedHistory(conn, tx, contract)", proof);
        Assert.Contains("owner.HasSignedActs", deletion);
        Assert.Contains("ReadSignedExtraDeletionProof(conn, tx, contract, ids, ct)", deletion);
        Assert.Contains("signedHistoryProof is null ||", deletion);
        Assert.Contains("ReadForeignExtraDeletionProof(conn, tx, contract, ids, ct)", deletion);
        Assert.Contains("foreignHistoryProof is null ||", deletion);
        Assert.Contains("!MatchesForeignHistory(conn, tx, contract)", apply);
        Assert.Contains("!MatchesForeignHistory(conn, tx, contract)", proof);
        Assert.Contains("extra_delete_foreign_history", deletion);
        Assert.Contains("reader.FieldCount != 18", deletion);
        Assert.Contains("reader.GetName(17) != \"has_foreign_act_lines\"", deletion);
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
        Assert.Contains(",c.stage_sum,CONVERT(bit", extra);
        Assert.Contains("AND c.locked=0", extra);
        Assert.Contains("WHERE a.contract_id=c.id AND a.signed<>0) THEN 1 ELSE 0 END) AS has_signed_acts", extra);
        Assert.Contains("AS has_foreign_act_lines", extra);
        Assert.Contains("p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id", general);
        Assert.Contains("WHERE sy.contract_id=c.id AND (a.contract_id<>c.id OR a.signed<>0)", general);
        Assert.DoesNotContain("WHERE sy.contract_id=c.id AND (a.contract_id<>c.id OR a.signed<>0)", extra);
        Assert.Contains("p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id", extra);
        Assert.Contains("WHERE sy.contract_id=c.id AND a.contract_id<>c.id", extra);
        Assert.Contains("c.stage_rest=0 AND o.archived=0", extra);
        Assert.Contains("r.locked=0", extra);
        // The signed-line and exact parent<->stage cross-owner exceptions are
        // exclusively for the deletion adapter. The general structural reader
        // still rejects every cross-owner act line; malformed or non-direct
        // cross-owner references stay rejected by deletion as well.
        const string graph = "AND NOT EXISTS(SELECT 1 FROM dbo.systems sy";
        Assert.True(general.IndexOf(graph, StringComparison.Ordinal) >= 0 &&
            extra.IndexOf(graph, StringComparison.Ordinal) >= 0);
        Assert.Contains("WHERE a.contract_id<>d.id", general);
        Assert.Contains("AND (a.contract_id=c.id OR d.id=c.id OR owner.stage_of=c.id OR d.stage_of=c.id))", general);
        Assert.DoesNotContain("owner.stage_of=d.id AND", general);
        Assert.Contains("WHERE a.contract_id<>d.id", extra);
        Assert.Contains("AND NOT (p.parent_id IS NULL AND (", extra);
        Assert.Contains("(owner.stage_of=d.id AND (owner.id=c.id OR d.id=c.id))", extra);
        Assert.Contains("OR (d.stage_of=owner.id AND (owner.id=c.id OR d.id=c.id))", extra);
        Assert.Contains("LEFT JOIN dbo.contracts child ON child.id=a.contract_id", extra);
        Assert.Contains("(c.stage_of IS NULL AND child.stage_of IS NOT NULL AND child.stage_of=c.id)", extra);
        Assert.DoesNotContain("LEFT JOIN dbo.contracts child ON child.id=a.contract_id", general);
        Assert.Contains("OR (c.stage_of IS NOT NULL AND a.contract_id=c.stage_of)", extra);
    }

    [Fact]
    public void TerminalDeletionBindsNativeAmountsOfRetainedSiblings()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "GmcSmeta.Core", "Db", "SqlServerProcurement.OwnedExtraDelete.cs");
        var source = File.ReadAllText(path);
        Assert.Contains("p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost", source);
        Assert.Contains("pr.id,pr.cost_price", source);
        Assert.Contains("LEFT JOIN dbo.procurement pr", source);
        Assert.Contains("ON pr.position_id=p.id", source);
        Assert.Contains("witness.Write(SqlInteger.ReadInt64(reader, 9));", source);
        Assert.Contains("field < 11", source);
        Assert.Contains("extra-delete-survivor-amounts-v2", source);
        Assert.Contains("BitConverter.DoubleToInt64Bits(reader.GetDouble(field))", source);
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var terminal = source.IndexOf("private void VerifyTerminalDeletion(", StringComparison.Ordinal);
        Assert.Contains("excluded, out var survivorAmounts", source[apply..terminal]);
        Assert.Contains("string.Equals(survivorAmounts, actualSurvivorAmounts, StringComparison.Ordinal)", source[terminal..]);
    }

    [Fact]
    public void SignedExtraDeletionWitnessIsLocalBoundedAndExcludesOnlySelectedIds()
    {
        using var command = GmcSmeta.Core.Db.SqlServerProcurement.BuildSignedExtraDeletionProofQuery(7, [11L, 15L]);
        Assert.Contains("p.id NOT IN (", command.CommandText);
        Assert.Contains("11,15", command.CommandText);
        Assert.Contains("ORDER BY sy.[order],sy.id,p.[order],p.id", command.CommandText);
        Assert.Contains("a.contract_id=@id ORDER BY al.act_id,al.id", command.CommandText);
        Assert.Contains("p.qty,p.price,p.work_price,p.out_of_kp,p.basis,p.extra_json", command.CommandText);
        Assert.Contains("SELECT TOP(@limit) a.*", command.CommandText);
        Assert.Equal(7, command.Parameters["@id"].Value);
        Assert.Equal(GmcSmeta.Core.Db.SqlWriteBinaryCodec.MaxItems + 1, command.Parameters["@limit"].Value);
        Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
            GmcSmeta.Core.Db.SqlServerProcurement.BuildSignedExtraDeletionProofQuery(7, [11L, 11L]));
    }

    [Fact]
    public void ForeignExtraDeletionWitnessKeepsBothStageOwnersAndForeignOrderBounded()
    {
        using var command = GmcSmeta.Core.Db.SqlServerProcurement.BuildForeignExtraDeletionProofQuery(7, [11L, 15L]);
        Assert.Contains("WHERE g.id=@id OR g.stage_of=@id OR g.id=(SELECT stage_of FROM dbo.contracts WHERE id=@id)", command.CommandText);
        Assert.Contains("WHERE a.contract_id IN", command.CommandText);
        Assert.Contains("gmc_foreign_contract", command.CommandText);
        Assert.Contains("p.id NOT IN (", command.CommandText);
        Assert.Contains("11,15", command.CommandText);
        Assert.Contains("ORDER BY sy.contract_id,sy.[order],sy.id,p.[order],p.id", command.CommandText);
        Assert.Equal(7, command.Parameters["@id"].Value);
        Assert.Equal(GmcSmeta.Core.Db.SqlWriteBinaryCodec.MaxItems + 1, command.Parameters["@limit"].Value);
        Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
            GmcSmeta.Core.Db.SqlServerProcurement.BuildForeignExtraDeletionProofQuery(7, [11L, 11L]));
    }

    [Fact]
    public void ForeignExtraDeletionWitnessIsBoundedAndIgnoresOnlyLocalPositionOrder()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraDelete.Foreign.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        Assert.Contains("TOP(@limit)", source);
        Assert.Contains("for (var set = 0; set < 5; set++)", source);
        Assert.Contains("if (set != 0 && !reader.NextResult())", source);
        Assert.Contains("if (reader.NextResult())", source);
        Assert.Contains("++rows > SqlWriteBinaryCodec.MaxItems", source);
        Assert.Contains("localOrder = set == 4 && !reader.IsDBNull(0) && !reader.GetBoolean(0)", source);
        Assert.Contains("if (localOrder && reader.GetName(column) == \"order\")", source);
        Assert.Contains("budget.Charge(reader, column)", source);
        Assert.Contains("MaxPayloadBytes", source);
        Assert.Contains("extra-deletion-foreign-history-v1", source);
        Assert.Contains("p.id NOT IN (", source);
        Assert.Contains("ORDER BY sy.contract_id,sy.[order],sy.id,p.[order],p.id", source);
    }
}
