using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using static GmcSmeta.Core.Domain.SummaryRoundTripPlan;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryRoundTripPlanTests
{
    private static readonly SummaryRoundTrip.Identity Id = new(12, 4, "2026-11-29T00:00:00.0000000");
    private static Snapshot Data(bool linked = false, bool children = false)
    {
        var row = new CostSummaryRow(7, 8, "Материал", "шт", 2m, "Поставщик",
            10m, 20m, 0m, 6m, false, false, true, false, 5m, 10m, null, 3m,
            true, 4m, children, false, FactPrice: 5m);
        return new(new(Id, "КП", false, false, false, false, false, null, 30m),
            new([(8L, "П1", false)], [row], [("Транспорт", 0m, 30m, "trans")], [], 6m),
            new Dictionary<long, Dependencies> { [7] = new(linked, children) }, "42");
    }

    private static SummaryRoundTrip.Edit Edit(string field, object? old, object? value,
        decimal? basis = null) => new(7, 8, "Материал", "шт", field, old, value, basis);
    private static Preview Plan(Snapshot s, params SummaryRoundTrip.Edit[] edits) =>
        Build(s, new(Id with { CreatedAt = "2026-11-29T00:00:00" }, edits));

    [Fact]
    public void CorrectOriginalValuesAllowChangesAndUsePlanNotFact()
    {
        var preview = Plan(Data(), Edit("purchase_price", 4m, 6m), Edit("supplier", "Поставщик", "Новый"));
        Assert.Equal("42", preview.Revision);
        Assert.Equal(2, preview.ApplicableCount);
        Assert.Equal(4m, preview.Changes[0].Current);
    }

    [Fact]
    public void StaleAndAlreadyAppliedValuesAreDistinguished()
    {
        var result = Plan(Data(), Edit("purchase_price", 3m, 6m), Edit("price", 8m, 10m));
        Assert.Equal(Status.StaleValue, result.Changes[0].Status);
        Assert.Equal(Status.AlreadyApplied, result.Changes[1].Status);
    }

    [Fact]
    public void MissingMovedAndRenamedRowsReject()
    {
        Assert.Equal(Status.MissingOrMoved, Assert.Single(Plan(Data(),
            Edit("price", 10m, 11m) with { SystemId = 9 }).Changes).Status);
        Assert.Equal(Status.IdentityChanged, Assert.Single(Plan(Data(),
            Edit("price", 10m, 11m) with { OriginalName = "Другой" }).Changes).Status);
    }

    [Fact]
    public void LinkedAndComponentQuantityAreBlockedButInternalCostsRemain()
    {
        Assert.Equal(Status.Linked, Assert.Single(Plan(Data(linked: true),
            Edit("price", 10m, 11m)).Changes).Status);
        Assert.Equal(Status.HasChildren, Assert.Single(Plan(Data(children: true),
            Edit("qty", 2m, 3m)).Changes).Status);
        Assert.Equal(1, Plan(Data(linked: true), Edit("purchase_price", 4m, 7m)).ApplicableCount);
    }

    [Fact]
    public void PriceBasedOnTotalRequiresQuantityThatWillActuallyBeApplied()
    {
        var price = Edit("price", 10m, 12m, 3m);
        Assert.Equal(Status.QuantityChanged, Assert.Single(Plan(Data(), price).Changes).Status);
        Assert.Equal(2, Plan(Data(), Edit("qty", 2m, 3m), price).ApplicableCount);
        Assert.Equal(Status.QuantityChanged, Plan(Data(children: true),
            Edit("qty", 2m, 3m), price).Changes[1].Status);
    }

    [Fact]
    public void TransportFromStagesIsNotEditable()
    {
        var s = Data();
        s = s with { Document = s.Document with { MoneyFromStages = true } };
        Assert.Equal(Status.StageMoney, Assert.Single(Plan(s,
            new SummaryRoundTrip.Edit(null, null, null, null, "transport_amount", 30m, 40m)).Changes).Status);
    }

    [Fact]
    public void LockedArchivedStageAndRestRejectEntirePreview()
    {
        var s = Data();
        foreach (var doc in new[] { s.Document with { Locked = true }, s.Document with { Archived = true },
            s.Document with { IsStage = true }, s.Document with { IsRest = true } })
            Assert.Throws<InvalidOperationException>(() => Plan(s with { Document = doc }, Edit("price", 10m, 11m)));
    }

    [Fact]
    public void ConfirmationRequiresExactPreviewAndReturnsOnlyApplicableChanges()
    {
        var preview = Plan(Data(), Edit("price", 10m, 12m), Edit("supplier", "Старый", "Новый"));
        Assert.Equal("price", Assert.Single(Confirm(preview, preview)).Field);
        Assert.Throws<System.Data.DBConcurrencyException>(() =>
            Confirm(preview, preview with { Revision = "43" }));
        Assert.Throws<System.Data.DBConcurrencyException>(() =>
            Confirm(preview, preview with { Changes = preview.Changes.Reverse().ToArray() }));
        Assert.Throws<System.Data.DBConcurrencyException>(() =>
            Confirm(preview, preview with { Changes = preview.Changes.Select(c =>
                c with { Current = c.Edit.Field == "price" ? 10.0000001m : c.Current }).ToArray() }));
        var none = Plan(Data(), Edit("price", 10m, 10m));
        Assert.Throws<InvalidOperationException>(() => Confirm(none, none));
    }

    [Fact]
    public void ApplyRejectsNonPilotBeforeOpeningSql()
    {
        var preview = Plan(Data(), Edit("price", 10m, 12m));
        Assert.Throws<InvalidOperationException>(() => SqlServerSummaryExcel.Apply(
            "Server=invalid;Database=Production;Integrated Security=true", 12,
            new(Id, [Edit("price", 10m, 12m)]), preview));
    }

    [Fact]
    public void ExportUsesExactInputsWithoutChangingFinancialTotals()
    {
        var financial = Data();
        var input = financial.Summary.Rows[0] with { Qty = 2.000000123m, UPrice = 10.000000321m,
            Plan = 4.000000123m, UWsell = 3.000000123m };
        var raw = financial with { Summary = financial.Summary with { Rows = [input] } };
        var result = CombineExportInputs(raw, financial.Summary);
        Assert.Equal(input.Qty, result.Summary.Rows[0].Qty);
        Assert.Equal(input.UPrice, result.Summary.Rows[0].UPrice);
        Assert.Equal(input.Plan, result.Summary.Rows[0].Plan);
        Assert.Equal(input.UWsell, result.Summary.Rows[0].UWsell);
        Assert.Equal(financial.Summary.TotalCost, result.Summary.TotalCost);
        Assert.Equal(financial.Summary.TotalSell, result.Summary.TotalSell);
        Assert.Throws<System.Data.DBConcurrencyException>(() => CombineExportInputs(raw,
            financial.Summary with { Rows = [] }));
    }

    [Fact]
    public void WrongIdentityDuplicateEditsAndInvalidTypesReject()
    {
        Assert.Throws<InvalidDataException>(() => Build(Data(), new(Id with { ObjectId = 5 }, [])));
        Assert.Throws<InvalidDataException>(() => Plan(Data(), Edit("price", 10m, 11m), Edit("price", 10m, 12m)));
        Assert.Throws<InvalidDataException>(() => Plan(Data(), Edit("price", 10m, "11")));
    }
}
