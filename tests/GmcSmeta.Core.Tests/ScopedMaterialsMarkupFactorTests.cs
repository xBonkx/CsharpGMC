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

    [Theory]
    [InlineData(true, false, false, 0d, 100d, null, 144d)]
    [InlineData(true, false, true, 0d, null, 101d, 145d)]
    [InlineData(false, false, true, 144d, null, 999d, 100d)]
    [InlineData(false, true, false, 144d, null, null, 100d)]
    public void CompleteBulkUsesLegacyOperandsAndBothDirections(bool fromCost, bool onlyEmpty,
        bool wholeRubles, double retail, double? planned, double? fact, double expected)
    {
        var sale = Original("\"kept unless changed\"", SqlPositionNumericField.SalePrice, retail);
        var formulas = SqlWriteValue.From("{\"price\":\"p\",\"purchase_price\":\"c\",\"qty\":\"untouched\"}");
        var row = new SqlMaterialMarkupOriginal(
            new(sale.Identity, sale.Value, formulas, SqlPositionNumericField.SalePrice),
            new(sale.Identity, SqlWriteValue.From(planned), formulas, SqlPositionNumericField.PurchasePrice),
            fact is null ? null : 57L, SqlWriteValue.From(fact));
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialMarkup(Guid.NewGuid().ToString("N"),
            [row], Guid.NewGuid(), Guid.NewGuid(), 1.44m, fromCost, onlyEmpty, wholeRubles, out var skipped);
        Assert.NotNull(command);
        Assert.Equal(0, skipped);
        var field = fromCost ? "price" : "purchase_price";
        Assert.Equal(expected, command.Intent.Changes.Single(c => c.Target.Field == field).Desired.Value);
        Assert.Null(command.Intent.Changes.Single(c => c.Target.Field == "formula_" + field).Desired.Value);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "material_markup_procurement_id");
        Assert.Equal(2, command.Intent.Changes.Count);
    }

    [Fact]
    public void BulkRetainsSkippedAndEqualFormulaWitnessesBesideChangedRow()
    {
        var first = Original(null, SqlPositionNumericField.SalePrice, 0d);
        var secondIdentity = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        foreach (var property in typeof(SqlNoteWriteBaseline).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            property.SetValue(secondIdentity, property.GetValue(first.Identity));
        typeof(SqlNoteWriteBaseline).GetField("<PositionId>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(secondIdentity, 16L);
        SqlMaterialMarkupOriginal Row(SqlNoteWriteBaseline id, double retail) => new(
            new(id, SqlWriteValue.From(retail), SqlWriteValue.From("{\"price\":\"retain\"}"), SqlPositionNumericField.SalePrice),
            new(id, SqlWriteValue.From(100d), SqlWriteValue.From("{}"), SqlPositionNumericField.PurchasePrice),
            null, SqlWriteValue.From(null));
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialMarkup(Guid.NewGuid().ToString("N"),
            [Row(first.Identity, 0d), Row(secondIdentity, 144d)], Guid.NewGuid(), Guid.NewGuid(),
            1.44m, true, true, false, out var skipped);
        Assert.NotNull(command);
        Assert.Equal(1, skipped);
        var unchanged = command.Intent.Changes.Where(c => c.Target.Id == 16).ToArray();
        Assert.Equal(2, unchanged.Length);
        Assert.All(unchanged, c => Assert.Equal(c.Expected, c.Desired));
        Assert.Equal("\"retain\"", unchanged.Single(c => c.Target.Field == "formula_price").Desired.Value);
    }

    [Fact]
    public void CompleteNoopStillCarriesWitnessesAndRejectsChangedSourceOrProcurement()
    {
        var sale = Original(null, SqlPositionNumericField.SalePrice, 144d);
        var row = new SqlMaterialMarkupOriginal(
            new(sale.Identity, sale.Value, SqlWriteValue.From("{\"price\":\"keep\"}"), SqlPositionNumericField.SalePrice),
            new(sale.Identity, SqlWriteValue.From(100d), SqlWriteValue.From("{}"), SqlPositionNumericField.PurchasePrice),
            null, SqlWriteValue.From(null));
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialMarkup(Guid.NewGuid().ToString("N"),
            [row], Guid.NewGuid(), Guid.NewGuid(), 1.44m, true, false, false, out var skipped,
            fullRootMembership: [15L]);
        Assert.NotNull(command);
        Assert.Equal(0, skipped);
        Assert.All(command.Intent.Changes, change => Assert.Equal(change.Expected, change.Desired));
        command.RequireMaterialMarkupDependencies([row]);
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireMaterialMarkupDependencies(
            [row with { ProcurementId = 57L }]));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireMaterialMarkupDependencies(
            [row with { Plan = new(row.Plan.Identity, SqlWriteValue.From(101d), row.Plan.Formulas, row.Plan.Field) }]));
        Assert.Equal(new long[] { 15 }, command.MaterialMarkupRootMembership);
    }

    [Fact]
    public void NullInvoiceFactPlanUsesLegacyFallbackAndPreservesBothSourcesInUndoRedo()
    {
        const double rawPlan = 101.2345d;
        const decimal percent = -12.34m;
        const string formulas = """{"price":"20 + 30","purchase_price":"100 + 1.2345"}""";
        var sale = Original("\"20 + 30\"", SqlPositionNumericField.SalePrice, 50d);
        var plan = new SqlScopedNumericCell(sale.Identity, SqlPositionNumericField.PurchasePrice,
            SqlWriteValue.From(rawPlan), SqlWriteValue.From("\"100 + 1.2345\""));
        var fact = new SqlProcurementFieldOriginal(sale.Identity, 57, SqlProcurementField.FactCost,
            SqlWriteValue.From(null), null);
        var nonce = Guid.NewGuid().ToString("N");
        var owner = Guid.NewGuid();
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce, sale, plan, Guid.NewGuid(), owner, percent, fact);
        var absent = SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce, sale, plan, Guid.NewGuid(), owner, percent);

        Assert.True(command.RequiresOwnedMaterialsJournalProof);
        Assert.True(command.HasMaterialFactMarkupDependency);
        Assert.False(absent.HasMaterialFactMarkupDependency);
        var legacyCost = SqlServerCostSummary.EffectiveUnitCost(null, GmcSmeta.Core.Money.FromDouble(rawPlan))!.Value;
        Assert.Equal((double)SqlServerCostOperations.PriceFromMarkup(legacyCost, percent),
            Assert.IsType<double>(command.Intent.Changes.Single(c => c.Target.Field == "price").Desired.Value));
        Assert.Equal(absent.Intent.Changes.ToArray(), command.Intent.Changes.ToArray());
        Assert.DoesNotContain(command.Intent.Changes, change => change.Target.Entity == SqlWriteEntity.Procurement);
        Assert.Null(command.Intent.Expectations.Single(e => e.Target == fact.Target("cost_price")).Expected.Value);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement, 57, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            command.PrepareScope(command.Intent).Requests);
        Assert.Contains(SqlPlainPositionRead.FieldScope(fact.Target("cost_price"), SqlWriteLockMode.Shared),
            command.PrepareScope(command.Intent).Requests);

        var nativeSale = new SqlPurchasePriceOriginal(sale.Identity, sale.Value, SqlWriteValue.From(formulas), sale.Field);
        var nativePlan = new SqlPurchasePriceOriginal(plan.Identity, plan.Value, SqlWriteValue.From(formulas), plan.Field);
        var original = new SqlPlainPositionRead.MaterialFactMarkupOriginal(nativeSale, 57, fact.Value, nativePlan);
        command.RequireMaterialFactMarkupEvidence(original);
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireMaterialFactMarkupEvidence(original with { ProcurementId = 58 }));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireMaterialFactMarkupEvidence(original with { Actual = SqlWriteValue.From(0d) }));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireMaterialFactMarkupEvidence(original with { Plan = null }));
        var driftedPlan = new SqlPurchasePriceOriginal(plan.Identity, SqlWriteValue.From(double.BitIncrement(rawPlan)),
            nativePlan.Formulas, plan.Field);
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireMaterialFactMarkupEvidence(original with { Plan = driftedPlan }));
        var changedFormula = new SqlPurchasePriceOriginal(plan.Identity, plan.Value, SqlWriteValue.From("{}"), plan.Field);
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireMaterialFactMarkupEvidence(original with { Plan = changedFormula }));
        Assert.Throws<SqlWriteDependencyException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce,
            sale, plan, Guid.NewGuid(), owner, percent, Fact(sale.Identity, 0d)));

        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = command.CreateInverse(owner, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        undo.RequireMaterialFactMarkupEvidence(original);
        redo.RequireMaterialFactMarkupEvidence(original);
        Assert.Throws<SqlWriteDependencyException>(() => undo.RequireMaterialFactMarkupEvidence(original with { Actual = SqlWriteValue.From(0d) }));
        var owned = command.Intent.Changes.Select(change => change.Target).ToHashSet();
        Assert.Equal(command.Intent.Expectations.Where(expectation => !owned.Contains(expectation.Target)).ToArray(),
            undo.Intent.Expectations.Where(expectation => !owned.Contains(expectation.Target)).ToArray());
        Assert.Equal(command.Intent.Expectations.ToArray(), redo.Intent.Expectations.ToArray());
        Assert.Equal(sale.Value, undo.Intent.Changes.Single(c => c.Target.Field == "price").Desired);
        Assert.Equal(sale.FormulaEvidence, undo.Intent.Changes.Single(c => c.Target.Field == "formula_price").Desired);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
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
