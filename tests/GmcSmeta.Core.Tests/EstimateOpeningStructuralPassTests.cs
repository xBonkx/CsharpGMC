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
}
