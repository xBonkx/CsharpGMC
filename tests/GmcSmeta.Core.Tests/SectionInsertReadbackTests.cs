using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SectionInsertReadbackTests
{
    private static EstimateRow Position(int id) =>
        new(RowKind.Position,1,id,id,false,id.ToString(),"Труба","м",2m,3m,6m,null,false,"") { SystemId=7 };

    [Theory]
    [InlineData(300)]
    [InlineData(2500)]
    [InlineData(10000)]
    public void ConfirmedSlotKeepsUnchangedRowsButReplacesNewMoneyAndHierarchy(int count)
    {
        var before=Enumerable.Range(1,count).Select(Position).ToArray();
        var previous=before.Select(r=>new EditableEstimateRow(r)).ToList();
        var next=before.Select((r,i)=>i==0 ? r : r with { SortKey=r.SortKey+1, Num=(i+2).ToString() }).ToList();
        next.Insert(1,new EstimateRow(RowKind.System,1,2,0,false,"1.1","Подраздел","",0,0,0,null,false,"")
            { SystemId=8, ParentSystemId=7 });
        next[2]=next[2] with { Amount=9m };
        next[3]=next[3] with { SystemId=8 };
        var result=EstimateRowViewIndex.Reconcile(previous,next,true,insertedSlot:1);
        Assert.Equal(count+1,result.Count);
        Assert.Same(previous[0],result[0]);
        Assert.Same(next[1],result[1].Source);
        Assert.NotSame(previous[1],result[2]);
        Assert.NotSame(previous[2],result[3]);
        Assert.Same(previous[^1],result[^1]);
        Assert.Same(next[^1],result[^1].Source);
        Assert.Equal(count,before[^1].SortKey);
        Assert.Equal(next[^1].Num,result[^1].DisplayNum);
    }

    [Fact]
    public void NoConfirmedSlotDoesNotInferIdentityFromMatchingNames()
    {
        var old=new EditableEstimateRow(Position(1));
        var result=EstimateRowViewIndex.Reconcile([old],[Position(1),Position(2)],true);
        Assert.NotSame(old,result[0]);
        Assert.Equal(2,result[1].Id);
    }
}
