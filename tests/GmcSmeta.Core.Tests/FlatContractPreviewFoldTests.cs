using System.Collections;
using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class FlatContractPreviewFoldTests
{
    private sealed class CountedRows(IReadOnlyList<EstimateRow> rows) : IReadOnlyList<EstimateRow>
    {
        public int Count => rows.Count;
        public EstimateRow this[int index] => rows[index];
        public int Scans { get; set; }
        public IEnumerator<EstimateRow> GetEnumerator() { Scans++; return rows.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(true,"percent")]
    [InlineData(false,"pos")]
    public void IndependentQuantityAndPriceUseOnlyOneFullDisplayProjection(bool roundAndVatTop,string mode)
    {
        const int n=2500, sys=7;
        using var settings=new DataTable();
        settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test",roundAndVatTop ? """{"round_rows":true,"vat_top":true}""" : "{}");
        using var reader=settings.CreateDataReader();
        var rules=TagRules.Read(reader);
        var terms=new TotalsContract(5,"kp","test",22m,mode,11m,4.5m,5m,9m,2.5m);
        var positions=Enumerable.Range(1,n).Select(id=>new EstimateRow(RowKind.Position,id,id,id,false,"","Клапан","шт",
            3m,1.005m,Money.Amount(3m,1.005m),null,false,""){ SystemId=sys, WorkPrice=.125m }).ToArray();
        ContractTotals Total(bool edited)=>Totals.CalculateOne(rules,terms,[new(sys,0m)],positions.Select(r=>
            new TotalsPosition(sys,edited && r.Id==1 ? 5.555m : r.Qty,edited && r.Id==n ? 42.025m : r.Price,
                .125m,false,false)).ToArray(),n);
        var before=Total(false); var expected=Total(true);
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,before.Materials,null,false,""){SystemId=sys};
        var counted=new CountedRows([header,..positions]);
        var estimate=new EstimateDocument(5,"","","","","test",22m,roundAndVatTop,false,"",1,n,counted,positions,before)
        {RoundRows=roundAndVatTop,SmrMode=mode,SmrPercent=terms.SmrPercent,Statistics=new(before.Materials,before.Smr,0m)};
        var summary=new CostSummaryData([],positions.Select(r=>new CostSummaryRow(r.Id,sys,r.Name,r.Unit,r.Qty,"",
            0m,r.Amount,0m,0m,true,false,true,true,null,r.Price,null,null,false,null,false,false)).ToArray(),
            [],[],before.Smr) {DocumentTotals=before};
        var materials=new CostMaterialsData([],positions.Select(r=>new CostMaterialsPosition(r.Id,sys,null,r.Name,r.Unit,
            r.Qty,r.Price,null,null,"","","",false)).ToArray(),before.Transport,null,false);
        IReadOnlyList<SqlWriteChange>[] ops=[
            [new(new(SqlWriteEntity.Position,1,"qty"),SqlWriteValue.From(3d),SqlWriteValue.From(5.555d))],
            [new(new(SqlWriteEntity.Position,n,"price"),SqlWriteValue.From(1.005d),SqlWriteValue.From(42.025d))]];

        // The former baseline Calculate alone did these three complete walks (and built two arrays).
        Assert.Equal(before,EstimateDeletePreview.Calculate(estimate,counted,roundAndVatTop).Totals);
        Assert.Equal(3,counted.Scans);
        foreach (var fromMaterials in new[]{false,true})
        {
            counted.Scans=0;
            EstimateDocument? shared=null;
            var result=fromMaterials ? SqlServerCostSummary.PreviewMaterialsContract(estimate,materials,ops,default,share:d=>shared=d)
                : SqlServerCostSummary.PreviewContract(estimate,summary,ops,default,share:d=>shared=d);
            Assert.Equal(expected,result);
            Assert.Same(shared!.Totals,result);
            Assert.Equal(5.555m,shared.PositionsInOrder[0].Qty);
            Assert.Equal(42.025m,shared.PositionsInOrder[^1].Price);
            // Match source operands, index exact display rows, project final rows: 6 walks -> 3.
            Assert.Equal(3,counted.Scans);
        }
        // Reusing the partition is not a bypass for a corrupt confirmed financial basis.
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate with {Statistics=new(0m,0m,0m)},materials,ops,default));
    }
}
