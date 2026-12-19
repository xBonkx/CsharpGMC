using System.Collections.Immutable;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class RateTransferOwnedCommandTests
{
    private static RateRow Row(int id, decimal?[] prices, bool supplier = false) =>
        new(id, id, "Клапан", "", "шт", ["Вентиляция"], "", null, "", null,
            1, prices.ToImmutableArray(), "") { Supplier = supplier ? "Поставщик" : "", SupplierId = supplier ? 9 : null };

    private static SqlServerRateTransfer.OwnedOriginal Example(long? procurementId)
    {
        var source = new RateDocument(1, "Источник", 1, (false, 0), 0, [Row(11, [5, 6, 40, 100], true)]);
        var target = new RateDocument(2, "Получатель", 2, (false, 0), 0, [Row(22, [null, 8, 41, 101])]);
        return new("11111111111111111111111111111111", Guid.NewGuid(), new(source, target, []), true,
            [new(1, 11, 5, 6, 40, 100, null, 111, 9, null, null),
             new(2, 22, null, 8, 41.00000000000001d, 101, "{\"purchase_price\":\"1+2\",\"price\":null,\"qty\":\"2+2\"}",
                 procurementId, null, null, null)], 101, 102);
    }

    private static SqlServerRateTransfer.OwnedCommand Plan(SqlServerRateTransfer.OwnedOriginal original, Guid session) =>
        original.Prepare([.. RateFields.Work, .. RateFields.Material], true, new Dictionary<int, int>(),
            ImmutableHashSet<int>.Empty, ImmutableHashSet<int>.Empty, Guid.NewGuid(), session);

    [Fact]
    public void OneIntentCarriesAllSelectedPricesFormulaAndExistingSupplier()
    {
        var command = Plan(Example(122), Guid.NewGuid());
        var values = command.Intent.Changes.ToDictionary(c => c.Target.Field);
        Assert.Equal(8, values.Count);
        Assert.Equal(5d, values["work_cost"].Desired.Value);
        Assert.Equal(6d, values["work_sell"].Desired.Value);
        Assert.Equal(41.00000000000001d, values["purchase_price"].Expected.Value);
        Assert.Equal(40d, values["purchase_price"].Desired.Value);
        Assert.Equal(100d, values["price"].Desired.Value);
        using var formula = System.Text.Json.JsonDocument.Parse((string)values["formulas"].Desired.Value!);
        Assert.Equal("qty", Assert.Single(formula.RootElement.EnumerateObject()).Name);
        Assert.Equal("2+2", formula.RootElement.GetProperty("qty").GetString());
        Assert.Equal(122L, values["supplier_id"].Target.Id);
        Assert.Equal(9L, values["supplier_id"].Desired.Value);
    }

    [Fact]
    public void RequiredProcurementCreationFailsWholePacketBeforeAdmission() =>
        Assert.Throws<SqlWriteDependencyException>(() => Plan(Example(null), Guid.NewGuid()));

    [Fact]
    public void InverseRequiresOwnConfirmedReceiptAndReversesOnlyExactMutations()
    {
        var session = Guid.NewGuid();
        var command = Plan(Example(122), session);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Guid.NewGuid(), result));
        var inverse = command.CreateInverse(Guid.NewGuid(), session, result);
        Assert.Equal(command.Intent.Changes.Select(c => new SqlWriteChange(c.Target, c.Desired, c.Expected)).ToArray(), inverse.Intent.Changes);
    }
    [Fact]
    public void EitherDocumentChangingBelowDisplayPrecisionInvalidatesWholeBatch()
    {
        var original = Example(122);
        var command = Plan(original, Guid.NewGuid());
        command.RequireCurrent(original);
        foreach (var id in new[] { 11L, 22L })
        {
            var changed = original.Rows.Values.Select(r => r.Id != id ? r :
                r with { PurchasePrice = Math.BitIncrement(r.PurchasePrice!.Value) });
            var current = new SqlServerRateTransfer.OwnedOriginal(original.Nonce, original.Epoch,
                original.Data, true, changed, 101, 102);
            Assert.Throws<SqlWriteDependencyException>(() => command.RequireCurrent(current));
        }
    }

    [Fact]
    public void CompanyBearingOrdinaryPairUsesExactNativeOwnersWithoutRequiringSameCompany()
    {
        var baseline = Example(122);
        SqlServerRateTransfer.OwnedOriginal Pair(long? sourceCompany, long? targetCompany) =>
            new(baseline.Nonce, baseline.Epoch, baseline.Data, baseline.Materials, baseline.Rows.Values,
                baseline.SourceObject, baseline.TargetObject, sourceCompany, targetCompany);
        var original = Pair(19, 23);
        var command = Plan(original, Guid.NewGuid());
        command.RequireCurrent(Pair(19, 23));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireCurrent(Pair(null, 23)));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireCurrent(Pair(19, 24)));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireResult(original, Pair(19, 24)));
    }

    [Fact]
    public void OrdinaryPairExcludesRestAndArchiveButDoesNotRequireMissingCompany()
    {
        var snapshot = SqlServerRateTransfer.OwnedOrdinaryRateDocumentPredicate(hold: false);
        var locked = SqlServerRateTransfer.OwnedOrdinaryRateDocumentPredicate(hold: true);
        Assert.Contains("c.kind=N'kp'", snapshot);
        Assert.Contains("c.stage_of IS NULL", snapshot);
        Assert.Contains("ISNULL(c.stage_rest,0)=0", snapshot);
        Assert.Contains("ISNULL(o.archived,0)=0", snapshot);
        Assert.Contains("c.agreement_id IS NULL", snapshot);
        Assert.Contains("gmc_kp_archived:", snapshot);
        Assert.DoesNotContain("company_id", snapshot);
        Assert.DoesNotContain("HOLDLOCK", snapshot);
        Assert.Equal(snapshot.Replace("dbo.meta AS km", "dbo.meta AS km WITH (HOLDLOCK)"), locked);
    }

    [Fact]
    public void TerminalProofRejectsAnUnrelatedWriteOrTriggerChangingAnyTransferredValue()
    {
        var original = Example(122);
        var command = Plan(original, Guid.NewGuid());
        var values = command.Intent.Changes.ToDictionary(c => c.Target.Field, c => c.Desired.Value);
        var expected = original.Rows[22] with {
            WorkCost = (double)values["work_cost"]!, WorkSell = (double)values["work_sell"]!,
            PurchasePrice = (double)values["purchase_price"]!, Price = (double)values["price"]!,
            Formulas = (string)values["formulas"]!, Supplier = (long)values["supplier_id"]!,
            UpdatedAt = (DateTime)values["updated_at"]!, UpdatedBy = (string)values["updated_by"]! };
        SqlServerRateTransfer.OwnedOriginal Readback(SqlServerRateTransfer.NativeRateRow source, SqlServerRateTransfer.NativeRateRow target) =>
            new(original.Nonce, original.Epoch, original.Data, true, [source, target], 101, 102);
        Assert.Equal(8, command.RequireResult(original, Readback(original.Rows[11], expected)).Length);
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireResult(original,
            Readback(original.Rows[11], expected with { Price = 100.000000000001 })));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireResult(original,
            Readback(original.Rows[11] with { WorkCost = 8 }, expected)));
    }

}
