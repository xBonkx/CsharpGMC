using System.Collections;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateOpeningStructuralPassTests
{
    private sealed class CountedRows(IReadOnlyList<EditableEstimateRow> rows) : IReadOnlyList<EditableEstimateRow>
    {
        public int Count => rows.Count;
        public int Indexed { get; private set; }
        public int Enumerated { get; private set; }
        public EditableEstimateRow this[int index] { get { Indexed++; return rows[index]; } }
        public IEnumerator<EditableEstimateRow> GetEnumerator()
        {
            foreach (var row in rows) { Enumerated++; yield return row; }
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void FullColdKpResolvesAllAreaFoldsWithoutAThirdRowTraversal()
    {
        var sources=Enumerable.Range(0,2601).Select(id =>
        {
            int? parent=id switch {17 => 18, 51 => 50, _ => null};
            return new EstimateRow(id==0 ? RowKind.System : RowKind.Position, id==0 ? 0 : parent.HasValue ? 2 : 1,
                id,id,parent.HasValue,id.ToString(),"P"+id,"шт",1,10,10,null,false,"")
                { SystemId=1, IsAreaSummary=id==18, ParentPositionId=parent };
        }).ToArray();
        // Keep the full projection's existing behavior even when an area parent comes
        // after its child: area 18 is expanded; ordinary components remain collapsed.
        var models=EstimateRowViewIndex.PrepareUnpublished(sources, false, default);
        var counted=new CountedRows(models);
        var projection=EstimateRowViewIndex.PrepareInitialProjection(counted,sources,[],[18],true,default);
        Assert.True(models.Where(row=>row.Id!=51).SequenceEqual(projection.Visible,ReferenceEqualityComparer.Instance));
        Assert.Same(counted,projection.Index.Rows);
        Assert.Same(models[18],projection.Index.ByPositionId[18]);
        Assert.True(projection.Index.AreaSummaryIds.SetEquals(new[]{18}));
        Assert.Equal(2601,counted.Indexed);    // existing position/section/drag map, now includes areas
        Assert.Equal(2601,counted.Enumerated); // visible projection only, no second enumeration for areas
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void FullColdProjectionSkipsOnlyProvedHiddenNativeChildren(bool area, bool ordinaryCollapsed, bool expanded)
    {
        const int children = 2500;
        var source = new List<EstimateRow>();
        var builder = new EstimateReader.OpeningRows.Builder(source);
        void Add(int id, bool header = false, int? parent = null, bool areaRoot = false) =>
            source.Add(new EstimateRow(header ? RowKind.System : RowKind.Position, header ? 0 : parent.HasValue ? 2 : 1,
                source.Count, id, parent.HasValue, id.ToString(), $"P{id}", "шт", 1, 10, 10, null, false, "")
                { SystemId = 1, ParentPositionId = parent, IsAreaSummary = areaRoot });
        Add(0, header: true); Add(1, areaRoot: area);
        for (var i = 0; i < children; i++) Add(2+i, parent: 1);
        builder.FinishBranch(1);
        Add(children+2);
        var owned = Assert.IsType<EstimateReader.OpeningRows>(builder.Seal());
        HashSet<int> open = expanded ? [1] : [];
        var offered = new EstimateRowViewIndex.OpeningPrefix(owned,
            EstimateRowViewIndex.PrepareInitialViewport(owned, new HashSet<int>(), open, ordinaryCollapsed, 12, default), false);
        var models = EstimateRowViewIndex.PrepareUnpublished(owned, false, default, offered);
        var counted = new CountedRows(models);
        var plan = EstimateRowViewIndex.PrepareInitialProjection(counted, owned, [], open, ordinaryCollapsed, default, offered);
        bool show = area ? expanded : !ordinaryCollapsed;
        var expected = models.Where(row => show || !row.IsSub).ToList();
        Assert.True(expected.SequenceEqual(plan.Visible, ReferenceEqualityComparer.Instance));
        Assert.True(offered.Rows.SequenceEqual(plan.Visible.Take(offered.Rows.Length), ReferenceEqualityComparer.Instance));
        Assert.Same(models[children], plan.Index.ByPositionId[children]); // hidden rows still indexed
        Assert.Equal(0, counted.Enumerated);
        Assert.Equal(owned.Count + expected.Count, counted.Indexed);

        // A replaced model inside the run invalidates the owner, not just its start/end.
        models[20] = new EditableEstimateRow(owned[20] with { IsSub = false, ParentPositionId = null });
        counted = new CountedRows(models);
        plan = EstimateRowViewIndex.PrepareInitialProjection(counted, owned, [], open, ordinaryCollapsed, default);
        Assert.Contains(models[20], plan.Visible);
        Assert.Equal(owned.Count, counted.Indexed);
        Assert.Equal(owned.Count, counted.Enumerated);
    }
}
