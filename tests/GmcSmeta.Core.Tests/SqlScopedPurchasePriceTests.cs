using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedPurchasePriceTests
{
    private static (SqlWriteValue Price, SqlWriteValue Formulas) Prepare(object? price, string? map, string input) =>
        SqlServerDatabase.PrepareScopedPurchasePrice(SqlWriteValue.From(price), SqlWriteValue.From(map), input);

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, " { } ", null)]
    [InlineData(0d, "{\"qty\":\"=1+2\"}", 0d)]
    [InlineData(null, "{\"price\":null,\"qty\":\"=1+2\"}", 0d)]
    [InlineData(null, "{\"price\":\"\"}", 0d)]
    [InlineData(1e-80, null, 0d)]
    [InlineData(20d, "{\"price\":\"=10+10\"}", 0d)]
    public void MaterialsSaleClearUsesNativeLegacyNoOp(double? price, string? map, double? expected)
    {
        var original = SqlWriteValue.From(price);
        var formulaMap = SqlWriteValue.From(map);
        var oldKey = SqlFormulaKeyEvidence.Read(formulaMap, "price");
        var result = SqlPurchasePriceKeyCommand.PrepareMaterialsSaleClear(original, oldKey);
        Assert.Equal(SqlWriteValue.From(expected), result.Value);
        Assert.Null(result.Formula.Value);
        var cleared = SqlFormulaKeyEvidence.Patch(formulaMap, "price", oldKey, result.Formula);
        if (oldKey.Value is null) Assert.Equal(formulaMap, cleared);
        else Assert.False(JsonNode.Parse((string)cleared.Value!)!.AsObject().ContainsKey("price"));
        if (map?.Contains("qty") == true)
            Assert.Equal("=1+2", JsonNode.Parse((string)cleared.Value!)!["qty"]!.GetValue<string>());
        if (price is null)
            Assert.Equal(0d, SqlPositionNumericPolicy.Prepare(
                SqlPositionNumericField.SalePrice, original, oldKey, "0").Value.Value);
    }

    [Fact]
    public void MaterialsSaleClearUsesTerminalProofEvenForStandaloneNoOpsAndInverse()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName, "src", path));
        var app = Read("GmcSmeta.App/EstimateView.Materials.cs");
        Assert.Equal(1, app.Split("clearSalePrice: field == \"price\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("ClearMaterialsAsync", app);
        Assert.Contains("clearMaterialsSalePrice: clearSalePrice", app);
        var command = Read("GmcSmeta.Core/Db/SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("materialsSaleClear || Field == SqlPositionNumericField.PurchasePrice", command);
        Assert.Contains("Field, displayGroup, FixtureNonce, materialsSaleClear);", command);
        Assert.Contains("materialsSaleClear: materialsSaleClear);", command);
        var writer = Read("GmcSmeta.Core/Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("verifyUnchangedEstimatePrice || materialsSaleClear", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("terminalGroup is null ? replay + finalRead", writer[journal..]);
        Assert.Contains("replay + finalRead + terminalGroup!.BindCurrent(cmd)", writer[journal..]);
    }

    [Fact]
    public void TypedMaterialsSaleGroupUsesPostJournalMembershipEvenForNoOps()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
        var command = Read("SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("IsOwnedMaterialsSaleGroup;", command);
        Assert.Contains("FixtureNonce is not null && Field == SqlPositionNumericField.SalePrice && displayGroup?.IsOwnedMaterials == true", command);
        Assert.Contains("displayGroup?.RequireCurrent(connection, transaction);", command);
        Assert.Contains("RequiresOwnedMaterialsJournalProof || IsOwnedSummarySupplierWorkCost ? displayGroup : null", command);
        var writer = Read("SqlPurchasePriceWriteSql.cs");
        Assert.Contains("verifyUnchangedEstimatePrice || materialsSaleClear || materialsSaleGroup", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("finalRead + terminalGroup!.BindCurrent(cmd)", writer[journal..]);
        Assert.Contains("terminalGroup!.ReadCurrentResult(reader)", writer[journal..]);
    }

    [Fact]
    public void EstimatePurchaseAndSalePriceTransferAndInverseUseTerminalJournalProof()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));

        var command = Read("SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("FixtureNonce is not null && (Field is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice) &&", command);
        Assert.Contains("displayGroup?.Mode == SqlCostGroupMode.EstimateCatalog", command);
        Assert.Contains("Field, displayGroup, FixtureNonce, materialsSaleClear);", command);
        Assert.Contains("SqlPurchasePriceKeyCommand { RequiresOwnedEstimatePriceLikeJournalProof: true }", Read("SqlWriteExecutor.cs"));
        var writer = Read("SqlPurchasePriceWriteSql.cs");
        Assert.Contains("var estimatePriceLike = (field is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice) &&", writer);
        Assert.Contains("terminalGroup?.Mode == SqlCostGroupMode.EstimateCatalog", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        var terminal = writer.IndexOf("finalRead + terminalGroup!.BindCurrent(cmd)", StringComparison.Ordinal);
        Assert.True(journal >= 0 && terminal > journal);
    }

    [Fact]
    public void MaterialSaleUndoKeepsTheRawReadOnlyFactDependency()
    {
        var owner = Guid.NewGuid();
        var sale = new SqlWriteTarget(SqlWriteEntity.Position, 7, "price");
        var fact = new SqlWriteTarget(SqlWriteEntity.Procurement, 9, "cost_price");
        var rawFact = SqlWriteValue.From(Math.BitIncrement(100d));
        var before = SqlWriteValue.From(110d);
        var after = SqlWriteValue.From(120d);
        var intent = new SqlWriteIntent(Guid.NewGuid(), owner, SqlPurchasePriceKeyCommand.FixtureKind,
            [new(sale, before, after)], [new(fact, rawFact)], protocolEpoch: Guid.NewGuid());
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(intent, [new(sale, before, after)]));
        var inverse = SqlWriteUndoStep.FromConfirmed(owner, intent, result)
            .CreateInverse(Guid.NewGuid(), intent.Kind);
        var change = Assert.Single(inverse.Changes);
        Assert.Equal(sale, change.Target);
        Assert.Equal(after, change.Expected);
        Assert.Equal(before, change.Desired);
        var actual = Assert.Single(inverse.Expectations.Where(e => e.Target == fact));
        Assert.Equal(rawFact, actual.Expected);
        Assert.NotEqual(SqlWriteValue.From(100d), actual.Expected);
    }

    [Fact]
    public void PlannedMaterialsMarkupKeepsExactPlanThroughOwnedSaleAndItsHistory()
    {
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
        Set(nameof(identity.Schema32Fixture), true);
        Set(nameof(identity.ProtocolEpoch), Guid.NewGuid());
        Set(nameof(identity.ContractId), 12L);
        Set(nameof(identity.ObjectId), 13L);
        Set(nameof(identity.SystemId), 14L);
        Set(nameof(identity.PositionId), 15L);
        Set(nameof(identity.Field), "note");
        Set(nameof(identity.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(identity.Unit), SqlWriteValue.From("шт"));
        Set(nameof(identity.CatalogId), SqlWriteValue.From(null));
        Set(nameof(identity.Form), SqlWriteValue.From(null));

        var sale = new SqlScopedNumericCell(identity, SqlPositionNumericField.SalePrice, SqlWriteValue.From(110d),
            SqlWriteValue.From("\"55*2\""));
        var plan = new SqlScopedNumericCell(identity, SqlPositionNumericField.PurchasePrice, SqlWriteValue.From(Math.BitIncrement(100d)),
            SqlWriteValue.From("\"50*2\""));
        var owner = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        SqlPurchasePriceKeyCommand PreparePlan(SqlScopedNumericCell cost) =>
            SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce, sale, cost, Guid.NewGuid(), owner, 20m);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var write = PreparePlan(plan);
        var receipt = Confirm(write);
        var inverse = write.CreateInverse(owner, receipt, Guid.NewGuid());
        var redo = inverse.CreateInverse(owner, Confirm(inverse), Guid.NewGuid());
        Assert.Equal(120d, write.Intent.Changes.Single(c => c.Target.Field == "price").Desired.Value);
        Assert.Equal(sale.FormulaEvidence, inverse.Intent.Changes.Single(c => c.Target.Field == "formula_price").Desired);
        Assert.Equal(write.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        foreach (var command in new[] { write, inverse, redo })
        {
            Assert.True(command.RequiresOwnedMaterialsJournalProof);
            Assert.All(command.Intent.Changes, change => Assert.Contains(change.Target.Field, new[] { "price", "formula_price" }));
            Assert.Equal(plan.Value, command.Intent.Expectations.Single(e => e.Target.Field == "purchase_price").Expected);
            Assert.Equal(plan.FormulaEvidence, command.Intent.Expectations.Single(e => e.Target.Field == "formula_purchase_price").Expected);
        }

        Assert.Throws<SqlWriteDependencyException>(() => PreparePlan(new(identity, plan.Field,
            SqlWriteValue.From(null), plan.FormulaEvidence)));
        Assert.Throws<SqlWriteDependencyException>(() => PreparePlan(new(identity, plan.Field,
            SqlWriteValue.From(0d), plan.FormulaEvidence)));
        Assert.Throws<InvalidOperationException>(() => write.CreateNextConfirmed(owner, receipt, Guid.NewGuid(), "17"));
        Assert.Throws<InvalidOperationException>(() => write.AdvanceOwnedLogical(owner, receipt));
        var confirmedSale = new SqlScopedNumericCell(identity, sale.Field, SqlWriteValue.From(120d), SqlWriteValue.From(null));
        var numbers = new Dictionary<(long Id, string Field), SqlScopedNumericCell> { [(15, "price")] = confirmedSale };
        Assert.False(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
        numbers[(15, "purchase_price")] = plan;
        Assert.True(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
        numbers[(15, "purchase_price")] = new(identity, plan.Field, SqlWriteValue.From(100d), plan.FormulaEvidence);
        Assert.False(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
        numbers[(15, "purchase_price")] = new(identity, plan.Field, plan.Value, SqlWriteValue.From("\"25*4\""));
        Assert.False(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
    }

    [Fact]
    public void FilteredSupplierMarkupKeepsExactOwnCostAndOnlySelectedSellInHistory()
    {
        var epoch = Guid.NewGuid();
        SqlNoteWriteBaseline Identity(long position)
        {
            var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
                .GetField($"<{property}>k__BackingField", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
            Set(nameof(identity.Schema32Fixture), true);
            Set(nameof(identity.ProtocolEpoch), epoch);
            Set(nameof(identity.ContractId), 12L);
            Set(nameof(identity.ObjectId), 13L);
            Set(nameof(identity.SystemId), 14L);
            Set(nameof(identity.PositionId), position);
            Set(nameof(identity.Field), "note");
            Set(nameof(identity.Name), SqlWriteValue.From("Фланец"));
            Set(nameof(identity.Unit), SqlWriteValue.From("шт"));
            Set(nameof(identity.CatalogId), SqlWriteValue.From(null));
            Set(nameof(identity.Form), SqlWriteValue.From(null));
            return identity;
        }
        SqlScopedNumericCell Cell(SqlNoteWriteBaseline identity, SqlPositionNumericField field, double? value) =>
            new(identity, field, SqlWriteValue.From(value), SqlWriteValue.From(null));

        var first = Identity(15);
        var second = Identity(16);
        var sell = Cell(first, SqlPositionNumericField.WorkSell, 90d);
        var cost = Cell(first, SqlPositionNumericField.WorkCost, Math.BitIncrement(100d));
        var skippedSell = Cell(second, SqlPositionNumericField.WorkSell, null);
        var skippedCost = Cell(second, SqlPositionNumericField.WorkCost, null);
        var membership = SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost([sell, skippedSell], "Поставщик",
            new Dictionary<long, SqlCostGroupOriginal.SummarySupplierMember>
            { [15] = new(101, 200, "buy"), [16] = new(102, 200, "buy"), [17] = new(103, 200, "buy") });
        var owner = Guid.NewGuid();
        var write = SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(Guid.NewGuid().ToString("N"),
            [(sell, cost), (skippedSell, skippedCost)], Guid.NewGuid(), owner, 20m, Guid.NewGuid(), membership);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var confirmed = Confirm(write);
        var inverse = write.CreateInverse(owner, confirmed, Guid.NewGuid());
        var redo = inverse.CreateInverse(owner, Confirm(inverse), Guid.NewGuid());
        Assert.Equal(120d, write.Intent.Changes.Single(c => c.Target.Id == 15).Desired.Value);
        Assert.Null(write.Intent.Changes.Single(c => c.Target.Id == 16).Desired.Value);
        Assert.Equal(write.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        foreach (var command in new[] { write, inverse, redo })
        {
            Assert.True(command.IsOwnedSummarySupplierWorkCost);
            Assert.All(command.Intent.Changes, change => Assert.Equal("work_sell", change.Target.Field));
            Assert.Equal(new long[] { 15, 16 }, command.Intent.Changes.Select(c => c.Target.Id));
            Assert.Equal(cost.Value, command.Intent.Expectations.Single(e => e.Target.Id == 15 && e.Target.Field == "work_cost").Expected);
            Assert.Contains(membership.Evidence, command.Intent.Expectations);
        }
        var values = new Dictionary<(long Id, string Field), SqlScopedNumericCell>
        {
            [(15, "work_sell")] = Cell(first, SqlPositionNumericField.WorkSell, 120d),
            [(15, "work_cost")] = cost, [(16, "work_sell")] = skippedSell, [(16, "work_cost")] = skippedCost
        };
        Assert.True(write.MatchesOwnedReadback(confirmed.Receipt!, values));
        values[(15, "work_cost")] = Cell(first, SqlPositionNumericField.WorkCost, 100d);
        Assert.False(write.MatchesOwnedReadback(confirmed.Receipt!, values));
    }

    [Fact]
    public void MaterialSaleReceiptUsesTheExistingOwnershipExclusionsExceptTheProvedProcurementRow()
    {
        var scoped = SqlPlainPositionRead.MaterialFactMarkupReceiptEligibility;
        Assert.Contains("mf.cost_price IS NOT NULL", scoped);
        Assert.DoesNotContain("NOT EXISTS(SELECT 1 FROM dbo.procurement", scoped);
        Assert.Contains("ch.parent_id=p.id OR ch.stage_src=p.id", scoped);
        Assert.Contains("al.position_id=p.id", scoped);
        Assert.Contains("sl.position_id=p.id", scoped);
        Assert.Contains("m.position_id=p.id", scoped);
        Assert.Contains("gmc_kp_archived:", scoped);
        Assert.Contains("agreement_migration_links", scoped);
    }

    [Theory]
    [InlineData("12*1,15", 13.8d, "=12*1,15")]
    [InlineData("1 234,5", 1234.5d, null)]
    [InlineData("=4+5", 9d, "=4+5")]
    public void UsesLegacyParsingAndPreservesUnrelatedFormulaEntries(string input, double price, string? formula)
    {
        var result = Prepare(2d, """{"qty":"=1+2","purchase_price":"=1+1","unknown":{"key":[1,2]}}""", input);
        Assert.Equal(price, Assert.IsType<double>(result.Price.Value));
        var json = JsonNode.Parse(Assert.IsType<string>(result.Formulas.Value))!.AsObject();
        Assert.Equal("=1+2", json["qty"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(json["unknown"], JsonNode.Parse("""{"key":[1,2]}""")));
        if (formula is null) Assert.False(json.ContainsKey("purchase_price"));
        else Assert.Equal(formula, json["purchase_price"]!.GetValue<string>());
    }

    [Fact]
    public void ClearKeepsSqlNullAndRemovesOnlyPurchaseFormula()
    {
        var result = Prepare(25d, """{"qty":"=2*3","purchase_price":"=5*5"}""", " ");
        Assert.Null(result.Price.Value);
        Assert.Equal("""{"qty":"=2*3"}""", result.Formulas.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  {}  ")]
    public void ExactNoopRetainsOriginalSqlFormulaRepresentation(string? map)
    {
        var result = Prepare(null, map, "");
        Assert.Null(result.Price.Value);
        Assert.Equal(map, result.Formulas.Value);
    }

    [Fact]
    public void FormulaOnlyEditIsNotANoop()
    {
        var result = Prepare(15d, """{"purchase_price":"=10+5"}""", "=3*5");
        Assert.Equal(15d, result.Price.Value);
        Assert.Equal("""{"purchase_price":"=3*5"}""", result.Formulas.Value);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1/0")]
    [InlineData("hello")]
    [InlineData("1000000000001")]
    public void InvalidInputRejectedBeforeAnySql(string input) =>
        Assert.Throws<ArgumentException>(() => Prepare(5d, "{}", input));

    [Theory]
    [InlineData("{broken")]
    [InlineData("[]")]
    [InlineData("null")]
    public void MalformedFormulaMapFailsClosed(string map) =>
        Assert.Throws<ArgumentException>(() => Prepare(5d, map, "12"));
}
