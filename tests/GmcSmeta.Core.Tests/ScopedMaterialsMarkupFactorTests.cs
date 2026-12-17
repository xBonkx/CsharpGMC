using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedMaterialsMarkupFactorTests
{
    [Theory]
    [InlineData(null, "\"100*1\"", 100d, 1.44, false, true, 144)]
    [InlineData(0d, null, 100d, 1.44, true, false, 144)]
    [InlineData(0d, null, 101d, 1.44, true, false, 145.44)]
    [InlineData(null, "\"100*1\"", 101d, 1.44, false, true, 145)]
    [InlineData(50d, null, 100d, 1.25, false, false, 125)]
    public void FactorMarkupPreservesLegacyTargetAndOwnInverse(
        double? retail, string? formula, double cost, double factorValue, bool onlyEmpty, bool wholeRubles, double expected)
    {
        var owner = Guid.NewGuid();
        var sale = Original(formula, SqlPositionNumericField.SalePrice, retail);
        var fact = Fact(sale.Identity, cost);
        var factor = (decimal)factorValue;
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(Guid.NewGuid().ToString("N"),
            sale, fact, Guid.NewGuid(), owner, factor, onlyEmpty, wholeRubles, out var skipped);
        Assert.NotNull(command);
        Assert.False(skipped);
        Assert.True(command.RequiresOwnedMaterialsJournalProof);
        Assert.True(command.HasMaterialFactMarkupDependency);
        Assert.Equal(fact.Value, command.Intent.Expectations.Single(e => e.Target == fact.Target("cost_price")).Expected);
        var price = command.Intent.Changes.Single(c => c.Target.Field == "price");
        Assert.Equal(expected, Assert.IsType<double>(price.Desired.Value));
        Assert.Equal(SqlServerCostOperations.PriceFromFactor(Convert.ToDecimal(cost), factor, wholeRubles),
            Convert.ToDecimal(price.Desired.Value, System.Globalization.CultureInfo.InvariantCulture));
        var formulaChange = command.Intent.Changes.Single(c => c.Target.Field == "formula_price");
        Assert.Null(formulaChange.Desired.Value);
        Assert.Equal(formula, formulaChange.Expected.Value);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));

        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = command.CreateInverse(owner, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        Assert.True(undo.RequiresOwnedMaterialsJournalProof);
        Assert.True(undo.HasMaterialFactMarkupDependency);
        Assert.True(redo.RequiresOwnedMaterialsJournalProof);
        Assert.True(redo.HasMaterialFactMarkupDependency);
        Assert.Equal(formula, undo.Intent.Changes.Single(c => c.Target.Field == "formula_price").Desired.Value);
        Assert.Equal(sale.Value, undo.Intent.Changes.Single(c => c.Target.Field == "price").Desired);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData(125d, "\"100*1.25\"", true, 100d, 1.25, 125d)]
    [InlineData(130d, null, true, 100d, 1.44, 144d)]
    public void FactorMarkupSkipsOnlyEmptyWithoutRemovingTheRetainedFormula(
        double retail, string? formula, bool onlyEmpty, double cost, double factorValue, double expected)
    {
        var sale = Original(formula, SqlPositionNumericField.SalePrice, retail);
        var fact = Fact(sale.Identity, cost);
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(Guid.NewGuid().ToString("N"),
            sale, fact, Guid.NewGuid(), Guid.NewGuid(), (decimal)factorValue, onlyEmpty, true, out var skipped);
        Assert.Null(command);
        Assert.True(skipped);
        Assert.Equal(retail, sale.Value.Value);
        Assert.Equal(formula, sale.FormulaEvidence.Value);
        Assert.Equal(SqlServerCostOperations.PriceFromFactor(Convert.ToDecimal(cost), (decimal)factorValue, true), (decimal)expected);
    }

    [Fact]
    public void FactorMarkupReturnsExactNoOpWithoutTouchingTheFormula()
    {
        var sale = Original("\"100*1.25\"", SqlPositionNumericField.SalePrice, 125d);
        var fact = Fact(sale.Identity, 100d);
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(Guid.NewGuid().ToString("N"),
            sale, fact, Guid.NewGuid(), Guid.NewGuid(), 1.25m, false, false, out var skipped);
        Assert.Null(command);
        Assert.False(skipped);
    }

    [Fact]
    public void FactorMarkupRejectsInvalidFactorZeroFactAndForeignOriginal()
    {
        var sale = Original(null, SqlPositionNumericField.SalePrice, null);
        var fact = Fact(sale.Identity, 100d);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(
            Guid.NewGuid().ToString("N"), sale, fact, Guid.NewGuid(), Guid.NewGuid(), 0m, false, true, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(
            Guid.NewGuid().ToString("N"), sale, fact, Guid.NewGuid(), Guid.NewGuid(), 101.01m, false, true, out _));
        Assert.Throws<SqlWriteDependencyException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(
            Guid.NewGuid().ToString("N"), sale, Fact(sale.Identity, 0d), Guid.NewGuid(), Guid.NewGuid(), 1.44m, false, true, out _));
        var other = Original(null, SqlPositionNumericField.SalePrice, null);
        Assert.Throws<SqlWriteDependencyException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(
            Guid.NewGuid().ToString("N"), sale, Fact(other.Identity, 100d), Guid.NewGuid(), Guid.NewGuid(), 1.44m, false, true, out _));
        Assert.Throws<SqlWriteDependencyException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkupFactor(
            "not-a-nonce", sale, fact, Guid.NewGuid(), Guid.NewGuid(), 1.44m, false, true, out _));
    }

    [Fact]
    public void ScopedBulkMarkupIsBoundedAndFailsClosedOutsideTheAdmittedRow()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        var selection = grid[grid.IndexOf("private (MaterialsRow Row, long[] Ids)? ScopedMaterialsMarkupSelection()",
            StringComparison.Ordinal)..grid.IndexOf("private async Task ApplyScopedMaterialsMarkupAsync()",
            StringComparison.Ordinal)];
        Assert.Contains("if (_scopedReadNonce is null || _scopedMaterialsCursor is not { } cursor || MaterialsGrid is not { } grid)", selection);
        Assert.Contains("if (selected.Length != 1 || ids.Count != 1) return null;", selection);
        Assert.Contains("row.IsSystemHeader || row.IsGroup || row.IsSub || row.PositionId != ids[0]", selection);
        Assert.Contains("ScopedMaterialFactMarkupTarget(row, cursor) is not { Length: 1 } fact || fact[0] != row.PositionId", selection);
        Assert.Contains("ScopedMaterialsTargets(row, \"material_fact_markup\") is not { Length: 1 } exact || exact[0] != row.PositionId", selection);
        Assert.DoesNotContain("ScopedMaterialPlanMarkupTarget", selection);
        Assert.DoesNotContain("MarkupMaterials", selection);

        var apply = grid[grid.IndexOf("private async Task ApplyScopedMaterialsMarkupAsync()",
            StringComparison.Ordinal)..grid.IndexOf("private async void MaterialsMarkup_Click(",
            StringComparison.Ordinal)];
        Assert.Contains("if (!dialog.PriceFromCost)", apply);
        Assert.Contains("Наценка с пересчётом закупа из розницы пока недоступна в S-01.", apply);
        Assert.Contains("basis.MarkupSales is not { } sales || !sales.TryGetValue(row.PositionId, out var sale)", apply);
        Assert.Contains("CreateOwnedMaterialFactMarkupFactor(nonce, sale, fact,", apply);
        Assert.Contains("SubmitScopedCellAsync(prepared, markup.Ids, \"Массовая наценка материалов\", \"material_fact_markup\", input,", apply);
        Assert.Contains("Смета подписана и заблокирована: цену клиенту не пересчитать.", apply);
        Assert.Contains("Массовая наценка S-01 пока доступна только для одной независимой позиции Материалов с фактом по счёту.", apply);
        Assert.DoesNotContain("MarkupMaterials", apply);

        var legacy = grid[grid.IndexOf("private async void MaterialsMarkup_Click(",
            StringComparison.Ordinal)..grid.IndexOf("private async void MaterialsRequest_Click(", StringComparison.Ordinal)];
        Assert.Contains("await ApplyScopedMaterialsMarkupAsync();", legacy);
        Assert.DoesNotContain("Массовая наценка пока недоступна в S-01: требуется точная проверка исходных цен.", grid);
        Assert.Contains("SqlServerCostOperations.MarkupMaterials(", legacy);
        Assert.Contains("var scopedMarkup = scoped && ids.Count == 1 && ScopedMaterialsMarkupSelection() is not null;", grid);
        Assert.Contains("else if (scopedMarkup || scopedRequest || scopedSupplier)", grid);
        Assert.Contains("if (scopedMarkup) Add(\"Наценка для выделенных…\", MaterialsMarkup_Click, \"List\");", grid);
        Assert.DoesNotContain("MarkupMaterials", grid[..grid.IndexOf("private (MaterialsRow Row, long[] Ids)? ScopedMaterialsMarkupSelection()", StringComparison.Ordinal)]);

        var core = Source("Core/Db/SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("SqlServerCostOperations.MaterialMarkupTarget(retail, null, cost, factor,", core);
        Assert.Contains("priceFromCost: true, onlyEmpty, wholeRubles)", core);
        Assert.DoesNotContain("CostFromRetail", core);
    }

    private static SqlProcurementFieldOriginal Fact(SqlNoteWriteBaseline identity, double cost) =>
        new(identity, 57, SqlProcurementField.FactCost, SqlWriteValue.From(cost), null);

    private static SqlScopedNumericCell Original(string? nativeFormula, SqlPositionNumericField field, double? value)
    {
        var basis = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(basis, value);
        Set(nameof(basis.Schema32Fixture), true);
        Set(nameof(basis.ProtocolEpoch), Guid.NewGuid());
        Set(nameof(basis.ContractId), 12L);
        Set(nameof(basis.ObjectId), 13L);
        Set(nameof(basis.SystemId), 14L);
        Set(nameof(basis.PositionId), 15L);
        Set(nameof(basis.Field), "note");
        Set(nameof(basis.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(basis.Unit), SqlWriteValue.From("шт"));
        Set(nameof(basis.CatalogId), SqlWriteValue.From(null));
        Set(nameof(basis.Form), SqlWriteValue.From(null));
        return new(basis, field, SqlWriteValue.From(value), SqlWriteValue.From(nativeFormula));
    }

    private static string Source(string file)
    {
        var path = "src/GmcSmeta." + file;
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var full = Path.Combine(root!.FullName, path);
        return File.Exists(full) ? File.ReadAllText(full) : "";
    }
}
