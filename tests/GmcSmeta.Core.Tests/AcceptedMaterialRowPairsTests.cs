using System.Collections;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AcceptedMaterialRowPairsTests
{
    private sealed class CountedRows<T>(IReadOnlyList<T> rows) : IReadOnlyList<T>
    {
        internal int Enumerated { get; private set; }
        public int Count=>rows.Count;
        public T this[int index]=>rows[index];
        public IEnumerator<T> GetEnumerator()
        {
            foreach(var row in rows){Enumerated++;yield return row;}
        }
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void DirectAcceptedMaterialRowsReuseActualSparsePairsAfterNativeMoneyAndInverse(bool inverse,bool equalDisplayNative)
    {
        const int n=10000,id=5432,system=7,contract=41;
        var q0=equalDisplayNative?2d:inverse?4d:2d;
        var q1=equalDisplayNative?2d:inverse?2d:4d;
        var p0=equalDisplayNative?(inverse?2.67500049d:2.67499951d):inverse?11.125d:7.25d;
        var p1=equalDisplayNative?(inverse?2.67499951d:2.67500049d):inverse?7.25d:11.125d;
        decimal D(double value)=>Money.FromDouble(value);
        (double Qty,double Price) Value(int row)=>row==id?(q0,p0):(2d,7.25d);
        EstimateRow Estimate(int row)
        {
            var (q,p)=Value(row);
            return new EstimateRow(RowKind.Position,1,row-1,row,false,row.ToString(),"Item","m",D(q),D(p),
                Money.Amount(D(q),D(p)),3m,false,"own note"){SystemId=system}
                .CaptureNativeSaleInputs(Totals.NativeClientValues.Read(q,p,null));
        }
        CostMaterialsPosition Material(int row,double? priceOverride=null)
        {
            var (q,p)=Value(row);p=priceOverride??p;
            return new CostMaterialsPosition(row,system,null,"Item","m",D(q),D(p),3m,null,"","",
                "own cost_note",false).CaptureNativeSaleInputs(q,p).CaptureNativeCostInputs(3d,null,true,null);
        }
        var original=Enumerable.Range(1,n).Select(Estimate).ToArray();
        var next=original.ToArray();
        next[id-1]=original[id-1] with {Qty=D(q1),Price=D(p1),Amount=Money.Amount(D(q1),D(p1))};
        var beforeTotal=original.Sum(row=>row.Amount);
        var afterTotal=next.Sum(row=>row.Amount);
        var doc=new EstimateDocument(contract,"","","","","kp",0m,false,false,"",1,n,original,original,
            new(contract,"kp","kp",0m,beforeTotal,0m,beforeTotal,beforeTotal,0m,n))
            {SmrMode="sum",RoundRows=true};
        var image=doc with {Rows=next,PositionsInOrder=next,Totals=new(contract,"kp","kp",0m,
            afterTotal,0m,afterTotal,afterTotal,0m,n)};
        SqlWriteChange Change(string field,double before,double after)=>
            new(new(SqlWriteEntity.Position,id,field),SqlWriteValue.From(before),SqlWriteValue.From(after));
        // The actual accepted native money operands exclude note/cost_note.
        // The inverse case starts anew from a native observed input.
        IReadOnlyList<SqlWriteChange>[] operations=[[Change("qty",q0,q1)],[Change("price",p0,p1)]];
        var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(doc,image,operations,default));

        var rows=Enumerable.Range(1,n).Select(row=>Material(row)).ToArray();
        var counted=new CountedRows<CostMaterialsPosition>(rows);
        var source=new CostMaterialsData([],counted,0m,null,false);
        var projected=Assert.IsType<CostMaterialsData>(delta.Materials(source,default,out var selected));
        var pairs=Assert.IsType<AcceptedMoneyImage.MaterialRows>(selected);
        Assert.Equal(0,counted.Enumerated);
        Assert.Single(pairs.Before);Assert.Single(pairs.After);
        Assert.Same(rows[id-1],pairs.Before[id]);Assert.Same(projected.Positions[id-1],pairs.After[id]);
        Assert.Equal(D(q1),pairs.After[id].Qty);Assert.Equal(D(p1),pairs.After[id].Price);
        Assert.Equal("own cost_note",pairs.After[id].CostNote);Assert.Equal(3m,pairs.After[id].Plan);
        Assert.Null(pairs.After[id].NativeReadValues); // a preview, not a native writer original
        for(var i=0;i<n;i++)
            if(i!=id-1)
            {
                Assert.Same(rows[i],projected.Positions[i]);
                Assert.True(rows[i].SameNativeInputs(projected.Positions[i]));
            }

        // Old before/after extraction, isolated from the common projection:
        // two complete source enumerations for exactly the same reference pair.
        var afterCounted=new CountedRows<CostMaterialsPosition>(projected.Positions);
        Assert.Same(pairs.Before[id],counted.Where(r=>r.Id==id).Single());
        Assert.Same(pairs.After[id],afterCounted.Where(r=>r.Id==id).Single());
        Assert.Equal(2*n,counted.Enumerated+afterCounted.Enumerated);

        var wrong=rows.ToArray();
        wrong[id-1]=Material(id,Math.BitIncrement(p0)); // equal display, other native bits
        Assert.Equal(rows[id-1].Price,wrong[id-1].Price);
        Assert.Null(delta.Materials(source with {Positions=wrong},default,out var refused));
        Assert.Null(refused);
        Assert.Null(delta.Materials(source with {Positions=rows.Append(rows[id-1]).ToArray()},default,out var duplicate));
        Assert.Null(duplicate);
    }

    [Fact]
    public void SharedSelectedObserverReturnsRetainedActualNoOpRowExactlyOnce()
    {
        CostMaterialsPosition before=new(1,7,null,"Item","m",2m,3m,null,null,"","","",false);
        IReadOnlyList<CostMaterialsPosition> rows=[before];
        var selected=0;
        var result=CostRowPreview.MapSelected(rows,new HashSet<long>{1},r=>r.Id,r=>r with {},
            (old,actual)=>{selected++;Assert.Same(before,old);Assert.Same(before,actual);});
        Assert.Equal(1,selected);Assert.Same(rows,result);
    }
}
