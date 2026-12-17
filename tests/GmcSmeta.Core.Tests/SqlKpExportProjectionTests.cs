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
