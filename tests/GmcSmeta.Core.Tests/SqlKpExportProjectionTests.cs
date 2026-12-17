using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpExportProjectionTests
{
    private static readonly Guid Epoch = Guid.NewGuid();
    private static readonly IReadOnlySet<string> Kinds = new HashSet<string> { "fixture32_note" };
    private static SqlWriteFeedCursor Cursor(long version = 20) => new(Epoch, version, 5, 10);
    private static SqlWriteFeedPage Page(SqlWriteEntity entity, long id, string field) =>
        new(Cursor(21), [new(Guid.NewGuid(), Guid.NewGuid(), Epoch, "", 21, [new(entity, id, field)])]);

    private static EstimateDocument Estimate()
    {
        EstimateRow row = new(RowKind.Position, 2, 1, 21, true, "1.1", "child", "шт", 2m, 4m, 8m, null, false, "")
            { SystemId = 15, ParentPositionId = 9, WorkPrice = null, Formulas = "{\"qty\":\"1+1\"}" };
        return new(1, "A", "КП", "site", "supplier", "r4", 20m, true, false, "", 1, 1,
            [row], [row], new(1, "kp", "r4", 20m, 8m, 0m, 8m, 9.6m, 1.6m, 1))
        {
            PrintManualNumbering = true, NativeSectionOrders = new Dictionary<int, int?> { [15] = null },
            NativePositionOrders = new Dictionary<int, (int, int?, int?, long?, bool?)> { [21] = (15, 9, null, null, false) }
        };
    }

    private static SqlServerKpRequisites.Values Requisites() =>
        new(["Office", "Street"], [3, 5], "Office", "Chief", "Name", "Customer", "Chief", "Name", "13", "Date")
        { RawSmrPercent = 1.0000001, Legal = new("91", "Date", "2") };

    [Fact]
    public void EmptyAndOnlyTrashWindowsKeepFastPathWithoutRereadingA()
    {
        foreach (var page in new[] { new SqlWriteFeedPage(Cursor(), []), Page(SqlWriteEntity.Trash, 98, "snapshot") })
            Assert.Same(page.Cursor, SqlKpExportProjection.Confirm(Cursor(), Kinds, page, 19, Kinds,
                () => throw new InvalidOperationException("No reread needed")));
    }

    [Fact]
    public void ChangedIndependentKpRequiresExactARereadAndPublishesFinalWatermark()
    {
        var otherKp = Page(SqlWriteEntity.Contract, 2, "smr_percent");
        var renders = 0;
        var current = SqlKpExportProjection.Confirm(Cursor(), Kinds, otherKp, 19, Kinds, () =>
        {
            ++renders;
            return SqlKpExportProjection.SameEstimate(Estimate(), Estimate()) &&
                SqlKpExportProjection.SameRequisites(Requisites(), Requisites());
        });
        Assert.Equal(1, renders);
        Assert.Same(otherKp.Cursor, current);
        Assert.True(current.IsCompletedContinuationOf(Cursor(21)));
        Assert.False(current.IsCompletedContinuationOf(Cursor(22)));
    }

    [Fact]
    public void OwnChildFormulaOrLinkedLegalAndPresentationChangesRejectPublication()
    {
        var formula = Page(SqlWriteEntity.Position, 21, "formula");
        var rendered = Estimate();
        var changed = rendered with { Rows = [rendered.Rows[0] with { Formulas = "{\"qty\":\"2\"}" }] };
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(Cursor(), Kinds, formula, 19, Kinds,
            () => SqlKpExportProjection.SameEstimate(rendered, changed)));
        Assert.False(SqlKpExportProjection.SameEstimate(rendered,
            rendered with { NativePositionOrders = new Dictionary<int, (int, int?, int?, long?, bool?)> { [21] = (15, 9, 0, null, false) } }));
        Assert.False(SqlKpExportProjection.SameEstimate(rendered, rendered with { PrintManualNumbering = false }));
        Assert.False(SqlKpExportProjection.SameAmounts(new Dictionary<int, decimal> { [15] = 0m }, new Dictionary<int, decimal>()));

        var shared = Page(SqlWriteEntity.Agreement, 99, "number");
        var requisites = Requisites();
        var linked = requisites with { Legal = requisites.Legal! with { Number = "92" } };
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(Cursor(), Kinds, shared, 19, Kinds,
            () => SqlKpExportProjection.SameRequisites(requisites, linked)));
        Assert.False(SqlKpExportProjection.SameRequisites(requisites, requisites with { CompanyLogo = [3, 6] }));
        Assert.False(SqlKpExportProjection.SameRequisites(requisites, requisites with { RawSmrPercent = 1d }));
        Assert.False(SqlKpExportProjection.SameRequisites(requisites, requisites with { CompanyHeader = ["Street", "Office"] }));
    }

    [Fact]
    public void ComparisonUnrelatedThirdDocumentRetainsExactPairAndPublishedCursor()
    {
        var row = new CompareRow("changed", ["qty"], "S", "", "N", "m", 1, 2, null, null, 1, 2, 1, 0);
        var report = new CompareResult([row], 0, 0, 1, 0, 3m, 4m, 5m, 6m, 8m, 10m, "A", "B");
        var other = Page(SqlWriteEntity.Contract, 3, "smr_percent");
        Assert.Same(other.Cursor, SqlKpExportProjection.Confirm(Cursor(), Kinds, other, 19, Kinds, () =>
            SqlKpExportProjection.SameComparison(report, report with { Rows = [row with { Changed = ["qty"] }] })));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(Cursor(), Kinds,
            Page(SqlWriteEntity.Position, 21, "qty"), 19, Kinds, () =>
                SqlKpExportProjection.SameComparison(report, report with { Rows = [row with { Changed = ["price"] }] })));
        Assert.False(SqlKpExportProjection.SameComparison(report, report with { TitleB = "C" }));
        Assert.False(SqlKpExportProjection.SameComparison(report, report with { TotalB = 11m }));
    }

    [Fact]
    public void SummaryUnrelatedDocumentKeepsProjectionButNativeFinancialOrGroupingChangeDoesNot()
    {
        var row = new CostSummaryRow(21, 15, "Unit", "m", 2m, "Supplier", 2m, 3m, 4m, 5m,
            false, false, false, false, 1m, 1.5m, 2m, 2.5m, false, null, true, false)
            { ComponentCost = 0.000001m };
        var baseline = new CostSummaryData([(15L, "S", true)], [row],
            [("PNR", 11m, 12m, "works")], ["Exact"], 3m)
        {
            SystemParents = new Dictionary<long, long> { [15] = 9 },
            Origin = new CostSummaryOrigin(1, "server", "pilot", "guest", false),
            DocumentTotals = new(1, "kp", "r4", 20m, 4m, 6m, 10m, 12m, 2m, 1)
        };
        var fresh = baseline with
        {
            Systems = [(15L, "S", true)], Rows = [row with { }], Extra = [("PNR", 11m, 12m, "works")],
            Notes = ["Exact"], SystemParents = new Dictionary<long, long> { [15] = 9 }
        };
        var other = Page(SqlWriteEntity.Position, 9, "qty");
        Assert.Same(other.Cursor, SqlKpExportProjection.Confirm(Cursor(), Kinds, other, 19, Kinds, () =>
            SqlKpExportProjection.SameSummary(baseline, fresh)));
        Assert.False(SqlKpExportProjection.SameSummary(baseline,
            fresh with { Rows = [row with { ComponentCost = 0.000002m }] }));
        Assert.False(SqlKpExportProjection.SameSummary(baseline,
            fresh with { Rows = [row with { Supplier = "Other" }] }));
        Assert.False(SqlKpExportProjection.SameSummary(baseline,
            fresh with { SystemParents = new Dictionary<long, long> { [15] = 7 } }));
        Assert.False(SqlKpExportProjection.SameSummary(baseline,
            fresh with { DocumentTotals = fresh.DocumentTotals! with { Total = 13m } }));
        Assert.False(SqlKpExportProjection.SameSummary(baseline, fresh with { Notes = ["Edited"] }));
        Assert.False(SqlKpExportProjection.SameSummary(baseline,
            fresh with { Origin = fresh.Origin! with { ContractId = 2 } }));
    }

    [Fact]
    public void ExpiredPartialForeignOrIncompleteJournalAndKindDriftNeverRereadOrPublish()
    {
        void Reject(SqlWriteFeedPage page, long minimum = 19, IReadOnlySet<string>? kinds = null) =>
            Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(Cursor(), Kinds, page, minimum,
                kinds ?? Kinds, () => throw new InvalidOperationException("Invalid checkpoint cannot reread")));
        Reject(Page(SqlWriteEntity.Contract, 2, "smr_percent"), 21);
        Reject(new(Cursor(), [], reason: "CompleteWindowBudgetExceeded"));
        Reject(new(new(Epoch, 20, 5, 10, 23, 21, Guid.NewGuid()), [], more: true));
        Reject(new(new(Epoch, 21, 6, 10), []));
        Reject(new(new(Epoch, 21, 5, 11), []));
        Reject(new(Cursor(21), []), kinds: new HashSet<string>());
        Reject(new(Cursor(21), [new(Guid.NewGuid(), Guid.NewGuid(), Epoch, "", 22, [new(SqlWriteEntity.Position, 9, "qty")])]));
    }
}
