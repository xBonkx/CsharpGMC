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
