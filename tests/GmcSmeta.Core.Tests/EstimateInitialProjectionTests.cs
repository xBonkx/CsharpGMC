using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateInitialProjectionTests
{
    [Fact]
    public void ColdOpenPreparesBeforeBindingAndKeepsOneCompletePublication()
    {
        var view = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var preparation = view.IndexOf("EstimateRowViewIndex.PrepareInitialProjection", StringComparison.Ordinal);
        var publication = view.IndexOf("rowsPublished = SetDocument", StringComparison.Ordinal);
        Assert.True(preparation >= 0 && publication > preparation);
        var publish = view.Split("private bool SetDocument(", StringSplitOptions.None)[1]
            .Split("private void PublishEstimateMoney(", StringSplitOptions.None)[0];
        Assert.Contains("!token.IsCancellationRequested && visit == _scopedEstimateVisit", publish);
        Assert.Contains("initialProjection: initialOwnerCurrent ? initialProjection : null", publish);
        var filter = view.Split("private bool ApplyFilterCore(", StringSplitOptions.None)[1]
            .Split("private void ShowPendingKpPriceReadback()", StringSplitOptions.None)[0];
        Assert.Contains("CanPrepareInitialEstimateProjection()", filter);
        Assert.Contains("initialProjection.Matches(index, display.Rows, _collapsedSectionIds,", filter);
        Assert.Contains("initialProjection.Visible", filter);
        Assert.Contains("index.BuildVisibleDocumentRows(", filter);
        Assert.Single(filter.Split("EstimateGridRowUpdates.PublishFull(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void FullFoldedProjectionKeepsAuthoritativeIndicesAndRejectsChangedOptions()
    {
        static EstimateRow Row(int id, int system, RowKind kind, int depth, int? parent = null, bool area = false) =>
            new(kind, depth, id, id, parent is not null, id.ToString(), $"text{id}", "шт",
                1m, 10m, 10m, null, false, "")
            { SystemId = system, ParentPositionId = parent, IsAreaSummary = area };
        EstimateRow[] rows =
        [
            Row(1, 1, RowKind.System, 0), Row(2, 1, RowKind.Position, 1),
            Row(3, 3, RowKind.System, 0), Row(4, 3, RowKind.Position, 1, area: true),
            Row(5, 3, RowKind.Position, 2, parent: 4), Row(6, 3, RowKind.Position, 1),
            Row(7, 3, RowKind.Position, 2, parent: 6)
        ];
        var folded = new HashSet<int> { 1 };
        var expanded = new HashSet<int> { 4 };
        var unpublished = EstimateRowViewIndex.PrepareUnpublished(rows, false, default);
        var plan = EstimateRowViewIndex.PrepareInitialProjection(unpublished, rows, new(folded), new(expanded), true, default);

        Assert.Equal([1, 3, 4, 5, 6], plan.Visible.Select(r => r.Id));
        Assert.True(plan.Visible[0].IsCollapsed);
        Assert.False(plan.Visible[1].IsCollapsed);
        Assert.Same(unpublished[1], plan.Index.ByPositionId[2]);
        Assert.Same(unpublished[6], plan.Index.ByPositionId[7]);
        Assert.Same(rows[4], plan.Visible[3].Source);
        Assert.True(plan.Matches(plan.Index, rows, folded, expanded, true));
        Assert.False(plan.Matches(plan.Index, rows.ToArray(), folded, expanded, true));
        Assert.False(plan.Matches(new(unpublished), rows, folded, expanded, true));
        Assert.False(plan.Matches(plan.Index, rows, folded, expanded, false));
        Assert.False(plan.Matches(plan.Index, rows, folded, new HashSet<int>(), true));
        folded.Clear();
        Assert.False(plan.Matches(plan.Index, rows, folded, expanded, true));
        Assert.Throws<OperationCanceledException>(() => EstimateRowViewIndex.PrepareInitialProjection(
            unpublished, rows, folded, expanded, true, new CancellationToken(canceled: true)));
    }
}
