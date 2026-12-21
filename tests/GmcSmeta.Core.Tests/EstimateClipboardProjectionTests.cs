using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateClipboardProjectionTests
{
    private static EstimateRow Row(int id, int section, bool system = false, int? parent = null) =>
        new(system ? RowKind.System : RowKind.Position, system ? 0 : parent.HasValue ? 2 : 1,
            id, id, parent.HasValue, id.ToString(), $"Строка {id}", "шт", 2m, 17m, 34m,
            11m, false, "Примечание") { SystemId = section, ParentPositionId = parent,
            WorkPrice = 4m, Formulas = "{\"qty\":\"=1+1\"}" };

    [Fact]
    public void SeveralCopiedFamiliesAreCertifiedAsOneForestOrEntirelyRefused()
    {
        var native=new Dictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>
        {
            [11]=(1,null,0,null,false),[12]=(1,11,1,null,false),
            [21]=(2,null,0,null,false),[22]=(2,21,1,null,false),[23]=(2,null,2,null,false)
        };
        var first=new EstimateClipboardProjection.FamilySource(11,1,1,[12]);
        var second=new EstimateClipboardProjection.FamilySource(21,2,1,[22]);
        var plain=new EstimateClipboardProjection.FamilySource(23,2,0,[]);
        Assert.Equal(EstimateClipboardProjection.FamilyShape.Complete,
            EstimateClipboardProjection.ClassifyFamilies([first,second,plain],5,native));
        var rejected=EstimateClipboardProjection.FamilyShape.Unproven;
        Assert.Equal(rejected,EstimateClipboardProjection.ClassifyFamilies([first with {CopiedChildren=0,DisplayedChildren=[]},second,plain],5,native));
        Assert.Equal(rejected,EstimateClipboardProjection.ClassifyFamilies([first,second with {DisplayedChildren=[12]},plain],5,native));
        Assert.Equal(rejected,EstimateClipboardProjection.ClassifyFamilies([first,second,first],5,native));
        native[24]=(2,22,3,null,false);
        Assert.Equal(rejected,EstimateClipboardProjection.ClassifyFamilies([first,second,plain],6,native));
        native[24]=(1,21,2,null,false);
        Assert.Equal(rejected,EstimateClipboardProjection.ClassifyFamilies([first,second with {CopiedChildren=2,DisplayedChildren=[22,24]},plain],6,native));
    }

    [Fact]
    public void FamilyStampRequiresAllOriginalDirectIdsInOrderAndNeverTreatsMissingChildrenAsAnOrdinaryRoot()
    {
        var native=new Dictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>
            { [11]=(1,null,0,null,false),[12]=(1,11,1,null,false),[13]=(1,11,2,null,false) };
        EstimateClipboardProjection.FamilyShape Classify(int[] shown,int copied,int total=3) =>
            EstimateClipboardProjection.ClassifyFamily(11,1,total,native,shown,copied);
        var rejected=EstimateClipboardProjection.FamilyShape.Unproven;
        Assert.Equal(EstimateClipboardProjection.FamilyShape.Complete,Classify([12,13],2));
        Assert.Equal(rejected,Classify([12],1));
        Assert.Equal(rejected,Classify([],0));
        Assert.Equal(rejected,Classify([13,12],2));
        Assert.Equal(rejected,Classify([12,12],2));
        Assert.Equal(rejected,Classify([12,13],2,4));
        native[14]=(1,12,3,null,false); Assert.Equal(rejected,Classify([12,13],2,4));
        native.Remove(14);
        native[13]=(2,11,1,null,false); Assert.Equal(rejected,Classify([12,13],2));
        native[13]=(1,11,2,4,false); Assert.Equal(rejected,Classify([12,13],2));
        native.Remove(13); native.Remove(12);
        Assert.Equal(EstimateClipboardProjection.FamilyShape.None,Classify([],0,1));
    }

    [Fact]
    public void BatchSourceRequiresDistinctRootsFromACompleteNativeTree()
    {
        var native=new Dictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>
            { [11]=(1,null,0,null,false),[12]=(1,null,1,null,false),[13]=(1,null,2,null,false) };
        bool Can(params int[] ids)=>EstimateClipboardProjection.IsOrdinaryRootBundle(ids,2,3,native);
        Assert.True(Can(11,12));
        Assert.False(Can(11,11)); Assert.False(Can(11)); Assert.False(Can(11,14));
        native[13]=(1,11,2,null,false);
        Assert.False(Can(11,12)); // hidden child below an ordinary-looking row
        Assert.False(Can(12,13)); // legacy Ctrl+C flattens this selected component
        native[13]=(1,null,2,90,false); Assert.False(Can(12,13));
        native[13]=(1,null,2,null,true); Assert.False(Can(12,13));
        native.Remove(13); Assert.False(Can(11,12)); // incomplete document, not proof of no children
    }

    [Fact]
    public void MixedSelectionPreservesOrderAndCopiesChildrenOnce()
    {
        var rows = new[] { Row(1, 10, true), Row(2, 10), Row(3, 10, parent: 2),
            Row(4, 10), Row(5, 20, true), Row(6, 20), Row(7, 20, parent: 6) };
        var chosen = new HashSet<int> { 1, 2, 3, 7 };
        var copied = EstimateClipboardProjection.Build(rows, r => r, r => chosen.Contains(r.Id));
        Assert.Equal(new[] { "Строка 2", "Строка 4", "Строка 7" }, copied.Select(r => r.Name));
        Assert.Equal("Строка 3", Assert.Single(copied[0].Children!).Name);
        Assert.Equal(17m, copied[0].Price);
        Assert.Equal(11m, copied[0].PurchasePrice);
        Assert.Equal(4m, copied[0].WorkPrice);
        Assert.Equal(rows[1].Formulas, copied[0].Formulas);
        Assert.Equal(0m, copied[2].Price);
        Assert.Null(copied[2].WorkPrice);
        Assert.Null(copied[2].Children);
        Assert.Equal(rows[6].Formulas, copied[2].Formulas);
    }

    [Fact]
    public void LargeSectionSelectionPreservesAll25000RowsInLinearProjection()
    {
        var rows = new List<EstimateRow>();
        var next = 1;
        for (var section = 1; section <= 100; section++)
        {
            rows.Add(Row(next++, section, true));
            for (var n = 0; n < 125; n++)
            {
                var id = next++;
                rows.Add(Row(id, section));
                rows.Add(Row(next++, section, parent: id));
            }
        }
        var visits = 0;
        var copied = EstimateClipboardProjection.Build(rows, r => { visits++; return r; }, r => r.IsSystem);
        Assert.Equal(12500, copied.Count);
        Assert.Equal(25000, copied.Sum(r => 1 + r.Children!.Count));
        Assert.Equal(rows.Where(r => !r.IsSystem && !r.IsSub).Select(r => r.Name), copied.Select(r => r.Name));
        Assert.All(copied, r => Assert.Single(r.Children!));
        Assert.True(visits <= rows.Count * 6);
    }

    [Fact]
    public void NoSelectedRowsProducesNoCopy()
    {
        var rows = new[] { Row(1, 10, true), Row(2, 10), Row(3, 10, parent: 2) };
        Assert.Empty(EstimateClipboardProjection.Build(rows, r => r, _ => false));
    }
}
