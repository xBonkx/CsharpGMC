using GmcSmeta.Core.Db;
namespace GmcSmeta.Core.Tests;

public sealed class RestComponentFormulaReadbackTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("{\"price\":\"=2*3\"}", true)]
    [InlineData("{\"qty\":\"\"}", false)]
    [InlineData("{\"qty\":null}", false)]
    [InlineData("{\"qty\":5}", false)]
    [InlineData("[]", false)]
    public void DerivedComponentMustNotRetainQuantityProperty(string? raw, bool accepted) =>
        Assert.Equal(accepted, SqlServerStages.RestComponentFormulaIsDerived(raw));

    [Fact]
    public void BrokenPayloadRejectsRatherThanPassingAsAbsentFormula() =>
        Assert.Throws<InvalidDataException>(() => SqlServerStages.RestComponentFormulaIsDerived("{"));
    [Fact]
    public void FinalRestVerificationRejectsDriftWithoutWritingAnotherRepair()
    {
        SqlServerStages.RequireFinalRestVerification(0, rootsUnchanged: true);
        Assert.Throws<InvalidDataException>(() =>
            SqlServerStages.RequireFinalRestVerification(1, rootsUnchanged: true));
        Assert.Throws<InvalidDataException>(() =>
            SqlServerStages.RequireFinalRestVerification(0, rootsUnchanged: false));
    }
    [Fact]
    public void ScopedLifecycleVerifiesRestAfterParentMoneyEvenIfRestDidNotWrite()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerStages.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var stagesPath = Path.Combine(root!.FullName, relative);
        var stages = File.ReadAllText(stagesPath);
        var start = stages.IndexOf("internal static void RefreshStageGroup", StringComparison.Ordinal);
        var end = stages.IndexOf("// All allocations and derived amounts/rest", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var group = stages[start..end];
        var scoped = group.IndexOf("if (verifyMoney)", StringComparison.Ordinal);
        var parent = group.IndexOf("var wroteParent = SyncParentMoney(conn, tx, fullId) is not null;", StringComparison.Ordinal);
        var completion = group.IndexOf("afterRefresh?.Invoke();", parent, StringComparison.Ordinal);
        var proofAfterCompletion = group.IndexOf("return wroteParent || afterRefresh is not null;", completion, StringComparison.Ordinal);
        var exit = group.IndexOf("return;", StringComparison.Ordinal);
        var legacy = group.IndexOf("SyncParentMoney(conn, tx, fullId);", StringComparison.Ordinal);
        Assert.True(scoped >= 0 && parent > scoped && completion > parent &&
            proofAfterCompletion > completion && exit > proofAfterCompletion && legacy > exit);
        var restore = File.ReadAllText(Path.Combine(Path.GetDirectoryName(stagesPath)!, "SqlServerTrashRestore.cs")).ReplaceLineEndings("\n");
        var restoreRefresh = restore.IndexOf("afterRefresh: scoped ? CompleteRestore : null", StringComparison.Ordinal);
        var verifyRestored = restore.IndexOf("VerifyRestoredRows(conn, tx, kind, restoredId, decoded, columns, procurementRestore);", StringComparison.Ordinal);
        Assert.True(restoreRefresh >= 0 && verifyRestored > restoreRefresh);
        Assert.Contains("if (!scoped || stageParent is null)\n            CompleteRestore();", restore);
        Assert.Contains("void CompleteRestore()", restore);
        var batch=restore[restore.IndexOf("internal static IReadOnlyList<SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity> RestoreStageBatchCore",StringComparison.Ordinal)..
            restore.IndexOf("// Verify the exact remapped rows",StringComparison.Ordinal)];
        var batchRefresh=batch.IndexOf("RefreshStageGroup(conn,tx,fullId,verifyMoney:true,distribution:distribution.Rows,afterRefresh:",StringComparison.Ordinal);
        var completeBatch=batch.IndexOf("CompleteRemappedSnapshot(",batchRefresh,StringComparison.Ordinal);
        var recordBatch=batch.IndexOf("recordReceipt(identities.AsReadOnly());",completeBatch,StringComparison.Ordinal);
        var verifyBatch=batch.IndexOf("VerifyRestoredRows(conn,tx,\"contract\"",recordBatch,StringComparison.Ordinal);
        Assert.True(batchRefresh>=0&&completeBatch>batchRefresh&&recordBatch>completeBatch&&verifyBatch>recordBatch);
        Assert.Single(batch.Split("RefreshStageGroup(").Skip(1));
        Assert.Contains("RepairAndConfirmRestRefresh(conn, tx, fullId, restId, rows, actual, afterRestMoney, componentPlan!, deferredMoney)", stages);
        var capture = stages.IndexOf("ReadRestRootsAndComponents(conn, tx, fullId, restId, rows, out componentPlan)", StringComparison.Ordinal);
        var firstWrite = stages.IndexOf("componentPlan?.Prepare(row.SrcId);", capture, StringComparison.Ordinal);
        Assert.True(capture >= 0 && firstWrite > capture);
        Assert.Contains("onCreatedComponent: recordCreated", stages);
        Assert.Contains("!MatchesNativeStageChildQuantity(existing!.NativeQuantity, (double)want)", stages);
        Assert.Contains("RequireStageUncommitted(conn, tx, mine.Value);", stages);
        Assert.Contains("saved.Id != expectedId", stages);
        Assert.Contains("!MatchesNativeStageChildQuantity(saved.NativeQuantity, (double)wanted)", stages);
        Assert.Contains("var affected = SqlDmlCount.Execute(update);", stages);
        Assert.Contains("RequireNoAllocationCascade(conn, tx, rowId, capturePhysicalIds: true)", stages);
        Assert.Contains("VerifyScopedRemovedAllocationRows(conn, tx, removedRows!);", stages);
        Assert.Contains("VerifyScopedRemovedAllocationSections(conn, tx, removedSections!);", stages);

        var proof = File.ReadAllText(Path.ChangeExtension(stagesPath, ".RestReadback.cs"));
        var refresh = proof.IndexOf("var wroteMoney = RefreshMoney", StringComparison.Ordinal);
        var outer = proof.IndexOf("var wroteParentMoney = afterRestMoney?.Invoke() == true;", StringComparison.Ordinal);
        var needsProof = proof.IndexOf("if (repairs.Count != 0 || wroteMoney || wroteParentMoney)", StringComparison.Ordinal);
        var verify = proof.IndexOf("Scan(confirm: true);", StringComparison.Ordinal);
        Assert.True(refresh >= 0 && outer > refresh && needsProof > outer && verify > needsProof);
        Assert.Equal(1, proof.Split("afterRestMoney?.Invoke()").Length - 1);
        Assert.Equal(1, proof.Split("Scan(confirm: true);").Length - 1);
        Assert.Contains("StageExistingRowReader.ReadStageSql + \";\"", proof);
        Assert.Contains("StageExistingRowReader.ReadStageRows(reader)", proof);
        Assert.Contains("onCreated: componentPlan.RecordCreated", proof);
        Assert.Contains("items[source] = component with { DestinationId = destination };", proof);
        Assert.Contains("componentPlan.Matches(childSource, source, sourceQuantity, destinationId, formula, sourceFormula,", proof);
        Assert.Contains("seenChildren.Count == componentPlan.Count", proof);
        Assert.Contains("var inputs = new RestMoneyInputs(SqlInteger.ReadInt64(reader, 2), reader.GetDouble(9)", proof);
        Assert.Contains("reader.IsDBNull(12) ? null : reader.GetString(12),", proof);
        Assert.Contains("SystemId == other.SystemId", proof);
        Assert.Contains("string.Equals(Formula, other.Formula, StringComparison.Ordinal)", proof);

        Assert.Contains("onCreated?.Invoke(child.Id, created);", stages);
    }

    [Fact]
    public void ResidualComponentRetainsOwnPricesAndNewCopyUsesExactSourceRates()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerStages.RestReadback.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        foreach (var column in new[] { "price", "purchase_price", "work_price", "work_sell", "work_cost" })
        {
            Assert.Contains($"CASE WHEN d.id IS NULL THEN src.{column} ELSE d.{column} END", source);
            Assert.Contains($"CASE WHEN d.id IS NULL THEN s.{column} ELSE d.{column} END", source);
        }
        var capture=source.IndexOf("ReadRestComponentRates(reader, 7)",StringComparison.Ordinal);
        var confirm=source.IndexOf("Scan(confirm: true);",StringComparison.Ordinal);
        var rates=source.IndexOf("expected.Rates.MatchesNative(rates)",StringComparison.Ordinal);
        Assert.True(capture>=0 && rates>capture && confirm>rates);
        Assert.Contains("ReadRestComponentRates(reader, 14), confirm,",source);

        var captured=new SqlServerStages.RestComponentRates(120d,null,10d,15d,null);
        Assert.True(captured.MatchesNative(captured));
        Assert.False(captured.MatchesNative(captured with { Price=Math.BitIncrement(120d) }));
        Assert.False(captured.MatchesNative(captured with { PurchasePrice=0d }));
        Assert.False(captured.MatchesNative(captured with { WorkPrice=Math.BitIncrement(10d) }));
        Assert.False(captured.MatchesNative(captured with { WorkSell=Math.BitIncrement(15d) }));
        Assert.False(captured.MatchesNative(captured with { WorkCost=0d }));
        Assert.False((captured with { PurchasePrice=-0d }).MatchesNative(captured with { PurchasePrice=0d }));
    }

    [Fact]
    public void TerminalRootScanChecksNativePurchasePriceAfterMoneyWrites()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerStages.RestReadback.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("END,p.purchase_price", source);
        Assert.Contains("reader.IsDBNull(19) ? null : reader.GetDouble(19)", source);
        Assert.Contains("SameNullableRestInput(PurchasePrice, other.PurchasePrice)", source[source.IndexOf("record struct RestMoneyInputs", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void RootFormulaAndInternalWorkPricesAreCapturedBeforeRestDml()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerStages.RestReadback.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("CASE WHEN dst.id IS NULL THEN src.formulas ELSE dst.formulas END", source);
        Assert.Contains("CASE WHEN dst.id IS NULL OR {{RestFieldsDifferSql}}", source);
        foreach (var column in new[] { "price", "purchase_price", "work_price" })
            Assert.Contains($"CASE WHEN copy.copy_rates=1 THEN src.{column} ELSE dst.{column} END", source);
        Assert.Contains("ReadRestComponentRates(reader, 3)", source);
        Assert.Contains("WHERE {{RestFieldsDifferSql}};", File.ReadAllText(Path.Combine(root!.FullName,
            "src/GmcSmeta.Core/Db/SqlServerStages.cs")));
        Assert.Contains("if (destination != existing?.Id)", source);
        Assert.Contains("if (existing is null || !MatchesNativeStageChildQuantity(existing.NativeQuantity, (double)wanted))", source);
        Assert.Contains("original = original.WithQuantityWrite();", source);
        Assert.Contains("rootInputs.Count != retained.Count", source);
        Assert.Contains("!componentPlan.MatchesRoot(source, new RestRootOriginal(inputs.Formula,", source);
        Assert.Contains("reader.IsDBNull(20) ? null : reader.GetDouble(20)", source);
        Assert.Contains("reader.IsDBNull(21) ? null : reader.GetDouble(21)", source);
        Assert.Contains("plan = new RestComponentRefreshPlan(components, rootInputs)", source);

        var captured = new SqlServerStages.RestRootOriginal("{\"price\":\"=2*3\",\"qty\":\"=1+2\"}",
            new SqlServerStages.RestComponentRates(120d, null, 2d, 10d, null), AreaManual: null, Order: 0);
        var normalized = captured.WithQuantityWrite();
        Assert.Equal("{\"price\":\"=2*3\"}", normalized.Formula);
        Assert.True(normalized.MatchesNative(normalized));
        Assert.False(normalized.MatchesNative(captured));
        Assert.False(normalized.MatchesNative(normalized with { Formula = "{\"price\":\"=6\"}" }));
        Assert.False(normalized.MatchesNative(normalized with { Rates = normalized.Rates with { WorkSell = Math.BitIncrement(10d) } }));
        Assert.False(normalized.MatchesNative(normalized with { Rates = normalized.Rates with { WorkCost = 0d } }));
        Assert.False(normalized.MatchesNative(normalized with { Rates = normalized.Rates with { PurchasePrice = 0d } }));
        Assert.False(normalized.MatchesNative(normalized with { Rates = normalized.Rates with { Price = Math.BitIncrement(120d) } }));
        var noFormula = new SqlServerStages.RestRootOriginal(null, default, AreaManual: null, Order: 0);
        Assert.False(noFormula.MatchesNative(noFormula with { Formula = "" }));
        Assert.Equal("{}", noFormula.WithQuantityWrite().Formula);
        var negativeZero = BitConverter.Int64BitsToDouble(long.MinValue);
        Assert.False((noFormula with { Rates = noFormula.Rates with { WorkCost = negativeZero } }).MatchesNative(
            noFormula with { Rates = noFormula.Rates with { WorkCost = 0d } }));
        // No quantity write: exact original spelling and NULLs are preserved.
        var untouched = new SqlServerStages.RestRootOriginal(" { \"price\" : \"=2*3\" } ",
            new SqlServerStages.RestComponentRates(null, null, null, null, 0d), AreaManual: null, Order: 0);
        Assert.False(untouched.MatchesNative(untouched.WithQuantityWrite()));
    }

    [Fact]
    public void RootAreaSharesTheExistingCopyPredicateAndIsProvedAfterJournal()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerStages.RestReadback.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("CASE WHEN copy.copy_rates=1 THEN src.area_manual ELSE dst.area_manual END", source);
        Assert.Contains("CASE WHEN dst.id IS NULL OR {{RestFieldsDifferSql}}", source);
        Assert.Contains("reader.IsDBNull(8) ? null : reader.GetDouble(8)", source);
        Assert.Contains("END,p.purchase_price,p.work_sell,p.work_cost,p.area_manual", source);
        var journal = source.IndexOf("var wroteParentMoney = afterRestMoney?.Invoke() == true;", StringComparison.Ordinal);
        var verify = source.IndexOf("Scan(confirm: true);", journal, StringComparison.Ordinal);
        var area = source.IndexOf("reader.IsDBNull(22) ? null : reader.GetDouble(22)", verify, StringComparison.Ordinal);
        Assert.True(journal >= 0 && verify > journal && area > verify);
        Assert.Contains("SameNullableRestInput(AreaManual, other.AreaManual)", source);
        var writers = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs"));
        Assert.Contains("afterFinalWrite: recordReceipt", writers);
        Assert.Contains("confirmedHistory: true", writers);
    }

    [Fact]
    public void RefreshProvesUserOrderForExistingRowsAndSourceOrderForNewComponents()
    {
        var route = AppResourceSource.AppDirectory().Replace("GmcSmeta.App", "GmcSmeta.Core");
        var source = File.ReadAllText(Path.Combine(route, "Db", "SqlServerStages.RestReadback.cs"));
        Assert.Contains("CASE WHEN dst.id IS NULL THEN src.[order] ELSE dst.[order] END", source);
        Assert.Contains("CASE WHEN d.id IS NULL THEN src.[order] ELSE d.[order] END", source);
        Assert.Contains("p.[order],d.[order]", source);
        var retained = new SqlServerStages.RestRootOriginal("{}", default, null, Order: 19);
        Assert.Equal(19, retained.WithQuantityWrite().Order);
        Assert.False(retained.MatchesNative(retained with { Order = 7 }));
        var existing = new SqlServerStages.RestComponentRefresh(3, 10d, 25, "{}", default, Order: -4, AreaManual: null);
        Assert.True(existing.MatchesOrder(25, -4));
        Assert.False(existing.MatchesOrder(25, 7));
        Assert.False(existing.MatchesOrder(25, null));
        var pending = existing with { DestinationId = null, Order = 0 };
        Assert.True(pending.MatchesOrder(null, null));
        Assert.False(pending.MatchesOrder(null, 0));
        Assert.True((pending with { DestinationId = 29 }).MatchesOrder(29, 0));
        Assert.False((pending with { DestinationId = 29 }).MatchesOrder(29, -4));
    }

    [Fact]
    public void ResidualComponentManualAreaIsReadFromTheRightPhysicalRowBeforeAndAfterTheJournal()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerStages.RestReadback.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        // Do not fall back to the source if the retained component's area is NULL.
        Assert.Contains("CASE WHEN d.id IS NULL THEN src.area_manual ELSE d.area_manual END", source);
        Assert.Contains("CASE WHEN d.id IS NULL THEN s.area_manual ELSE d.area_manual END", source);
        Assert.Contains("expected.MatchesArea(areaManual)", source);
        Assert.Contains("reader.IsDBNull(25) ? null : reader.GetDouble(25)", source);
    }

    [Fact]
    public void ResidualComponentManualAreaPreservesNullAndExactFloat()
    {
        var retained = new SqlServerStages.RestComponentRefresh(3, 10d, 25, "{}", default, Order: 2, AreaManual: null);
        Assert.True(retained.MatchesArea(null));
        Assert.False(retained.MatchesArea(0d));
        var pendingCopy = retained with { DestinationId = null, AreaManual = 2.5d };
        var created = pendingCopy with { DestinationId = 29 };
        Assert.True(created.MatchesArea(2.5d));
        Assert.False(created.MatchesArea(Math.BitIncrement(2.5d)));
        Assert.False(created.MatchesArea(null));
        Assert.False((created with { AreaManual = 0d }).MatchesArea(BitConverter.Int64BitsToDouble(long.MinValue)));
    }

    [Fact]
    public void RestRootManualAreaRetainsNullZeroAndNativeBits()
    {
        var retainedZero = new SqlServerStages.RestRootOriginal("{\"qty\":\"=1+2\"}", default, AreaManual: 0d, Order: 0);
        var copiedNull = retainedZero with { AreaManual = null };
        var nativeArea = retainedZero with { AreaManual = 2.5d };
        Assert.True(retainedZero.MatchesNative(retainedZero));
        Assert.True(copiedNull.MatchesNative(copiedNull));
        Assert.False(retainedZero.MatchesNative(copiedNull));
        Assert.False(copiedNull.MatchesNative(retainedZero));
        Assert.False(retainedZero.MatchesNative(retainedZero with { AreaManual = BitConverter.Int64BitsToDouble(long.MinValue) }));
        Assert.False(nativeArea.MatchesNative(nativeArea with { AreaManual = Math.BitIncrement(2.5d) }));
        Assert.True(retainedZero.WithQuantityWrite().MatchesNative(retainedZero with { Formula = "{}" }));
        Assert.True(copiedNull.WithQuantityWrite().MatchesNative(copiedNull with { Formula = "{}" }));
    }

    [Fact]
    public void RootInputProofUsesNativeQuantityAndRatesRatherThanDisplayedAmounts()
    {
        var original = new SqlServerStages.RestMoneyInputs(20, 7d, 12d, null, null, null);
        var purchased = original with { PurchasePrice = 120d };
        Assert.True(purchased.MatchesNative(purchased));
        Assert.False(purchased.MatchesNative(purchased with { PurchasePrice = Math.BitIncrement(120d) }));
        Assert.False(original.MatchesNative(original with { PurchasePrice = 0d }));
        Assert.Throws<InvalidDataException>(() =>
            SqlServerStages.RequireFinalRestVerification(0, original.MatchesNative(original with { PurchasePrice = 0d })));
        Assert.NotEqual(original, original with { Quantity = Math.BitIncrement(7d) });
        Assert.NotEqual(original, original with { Price = Math.BitIncrement(12d) });
        Assert.NotEqual(original, original with { WorkPrice = 0d });
        Assert.True(original.MatchesNative(original));
        Assert.False(original.MatchesNative(original with { Quantity = Math.BitIncrement(7d) }));
        Assert.False(original.MatchesNative(original with { Price = Math.BitIncrement(12d) }));
        Assert.False(original.MatchesNative(original with { WorkPrice = 0d }));
        Assert.False((original with { Price = -0d }).MatchesNative(original with { Price = 0d }));
        Assert.False(original.MatchesNative(original with { SystemId = 21 }));
        Assert.False(original.MatchesNative(original with { Formula = "" }));
        var priced = original with { Formula = "{\"price\":\"=2*3\"}" };
        Assert.True(priced.MatchesNative(priced));
        Assert.False(priced.MatchesNative(priced with { Formula = priced.Formula + " " }));
        // A substituted property still passes the generic derived-formula
        // rule. The terminal pre-COMMIT witness must reject the exact drift.
        var rewritten = priced with { Formula = "{\"Price\":\"=2*3\"}" };
        Assert.True(SqlServerStages.RestComponentFormulaIsDerived(rewritten.Formula));
        Assert.Throws<InvalidDataException>(() =>
            SqlServerStages.RequireFinalRestVerification(0, priced.MatchesNative(rewritten)));
        Assert.False(SqlServerStages.MatchesNativeStageChildQuantity(Math.BitIncrement(7d), 7d));
        Assert.False(SqlServerStages.MatchesNativeStageChildQuantity(null, 0d));

        var component = new SqlServerStages.RestComponentRefresh(10, 7d, 25, "{\"price\":\"=2*3\"}", default, Order: 0, AreaManual: null);
        Assert.True(component.Matches(10, 7d, 25, component.Formula));
        Assert.False(component.Matches(11, 7d, 25, component.Formula));
        Assert.False(component.Matches(10, Math.BitIncrement(7d), 25, component.Formula));
        Assert.False(component.Matches(10, 7d, 26, component.Formula));
        Assert.False(component.Matches(10, 7d, 25, "{}"));
        Assert.False((component with { DestinationId = null }).Matches(10, 7d, null, component.Formula));
        Assert.False((component with { SourceQuantity = null }).Matches(10, 0d, 25, component.Formula));
        Assert.False((component with { Formula = null }).Matches(10, 7d, 25, ""));
        var missing = component with { DestinationId = null };
        Assert.True(missing.MatchesBeforeRepair(10, 7d, null, null, component.Formula));
        Assert.False(missing.MatchesBeforeRepair(10, 7d, null, null, "{}"));
        Assert.False(missing.MatchesBeforeRepair(10, 7d, 25, component.Formula, component.Formula));
    }
}
