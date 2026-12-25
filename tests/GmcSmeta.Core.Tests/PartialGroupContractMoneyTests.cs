using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class PartialGroupContractMoneyTests
{
    public static IEnumerable<object[]> Terms()
    {
        foreach(string mode in new[]{"sum","pos","percent","systems"})
        foreach(bool roundRows in new[]{false,true})
        foreach(bool vatTop in new[]{false,true})
            yield return new object[]{mode,roundRows,vatTop};
    }

    [Theory]
    [MemberData(nameof(Terms))]
    public void PartialPhysicalGroupUsesWholeContractDiscountSmrAndVat(string mode,bool roundRows,bool vatTop)
    {
        using var settings=new DataTable();
        settings.Columns.Add("key");settings.Columns.Add("rules");
        settings.Rows.Add("test",System.Text.Json.JsonSerializer.Serialize(new{round_rows=roundRows,vat_top=vatTop}));
        using var reader=settings.CreateDataReader();
        var rules=TagRules.Read(reader);
        var terms=new TotalsContract(41,"kp","test",22m,mode,19.125m,7.5m,8.5m,9.25m,12.5m);
        TotalsSystem[] systems=[new(7,11.125m),new(8,3.825m)];
        EstimateRow Row(int id,int section,string name,decimal qty,decimal price,decimal work,int? parent=null) =>
            new(RowKind.Position,1,id,id,parent.HasValue,id.ToString(),name,"шт",qty,price,
                Money.Amount(qty,price),2m,false,""){SystemId=section,WorkPrice=work,ParentPositionId=parent};
        var a=Row(1,7,"Клапан",3m,1.005m,.125m);
        var b=Row(2,7,"Клапан",2m,1.005m,.135m);
        var omitted=Row(3,7,"Клапан",7m,1.005m,.145m); // same group, not selected or visible
        var other=Row(4,8,"Решётка",4m,2.675m,.075m);
        var component=Row(5,7,"Крепление",9m,17.01m,1.25m,omitted.Id);
        EstimateRow[] rows=[a,b,omitted,component,other];
        ContractTotals Total(IEnumerable<EstimateRow> physical) => Totals.CalculateOne(rules,terms,systems,
            physical.Select(r=>new TotalsPosition(r.SystemId,r.Qty,r.Price,r.WorkPrice!.Value,r.OutOfKp,r.ParentPositionId.HasValue)).ToArray(),rows.Length);
        var confirmed=Total(rows);
        EstimateRow Header(int section,string title,decimal smr) =>
            new(RowKind.System,0,0,0,false,"",title,"",0,0,
                rows.Where(r=>r.SystemId==section&&r.ParentPositionId is null)
                    .Sum(r=>roundRows?Money.Round2(r.Qty*r.Price):r.Qty*r.Price),null,false,"")
                {SystemId=section,SystemSmrBasis=(smr,null)};
        var h7=Header(7,"П1",11.125m);var h8=Header(8,"П2",3.825m);
        var estimate=new EstimateDocument(41,"","","","","test",22m,vatTop,false,"",2,rows.Length,
            [h7,a,b,omitted,component,h8,other],rows,confirmed)
        {RoundRows=roundRows,RowRounding=rules.RowRounding("test"),SmrMode=mode,SmrPercent=terms.SmrPercent,
            Statistics=new(confirmed.Materials,confirmed.Smr,0m)};
        CostMaterialsPosition Material(EstimateRow row)=>new(row.Id,row.SystemId,row.ParentPositionId,row.Name,row.Unit,row.Qty,row.Price,
            row.PurchasePrice,null,"","","",false);
        CostSummaryRow Summary(EstimateRow row)=>new(row.Id,row.SystemId,row.Name,row.Unit,row.Qty,"",
            0m,row.Amount,0m,0m,false,false,true,true,row.PurchasePrice,row.Price,null,null,false,null,false,false);
        var partialMaterials=new CostMaterialsData([], [Material(a),Material(b)],terms.Transport,null,false);
        var partialSummary=new CostSummaryData([], [Summary(a),Summary(b)],[],[],confirmed.Smr)
            {DocumentTotals=confirmed,RoundClientRows=roundRows,RowRounding=estimate.RowRounding};
        SqlWriteChange Change(EstimateRow row)=>new(new(SqlWriteEntity.Position,row.Id,"price"),
            SqlWriteValue.From((double)row.Price),SqlWriteValue.From(4.005d));
        IReadOnlyList<SqlWriteChange>[] operations=[[Change(a),Change(b)]];
        EstimateRow NewPrice(EstimateRow r)=>r.Id is 1 or 2?r with{Price=4.005m,Amount=Money.Amount(r.Qty,4.005m)}:r;
        var canonical=Total(rows.Select(NewPrice));

        foreach(bool materialView in new[]{true,false})
        {
            EstimateDocument? shared=null;
            var total=materialView?
                SqlServerCostSummary.PreviewMaterialsContract(estimate,partialMaterials,operations,default,share:image=>shared=image):
                SqlServerCostSummary.PreviewContract(estimate,partialSummary,operations,default,share:image=>shared=image);
            var expected=Assert.IsType<ContractTotals>(total);
            Assert.Equal(canonical.DiscountAmount,expected.DiscountAmount);
            Assert.Equal(canonical.Smr,expected.Smr);
            Assert.Equal(canonical.Vat,expected.Vat);
            Assert.Equal(canonical,expected);
            var image=Assert.IsType<EstimateDocument>(shared);
            Assert.Same(image.Totals,total);
            Assert.Equal(EstimateReader.Statistics(canonical),image.Statistics);
            Assert.Same(omitted,image.PositionsInOrder.Single(r=>r.Id==omitted.Id));
            Assert.Same(component,image.PositionsInOrder.Single(r=>r.Id==component.Id));
            Assert.Same(other,image.PositionsInOrder.Single(r=>r.Id==other.Id));
            var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(estimate,image,operations,default));
            var materials=Assert.IsType<CostMaterialsData>(delta.Materials(partialMaterials,default));
            var summary=Assert.IsType<CostSummaryData>(delta.Summary(partialSummary,default));
            Assert.All(materials.Positions,r=>Assert.Equal(4.005m,r.Price));
            Assert.All(summary.Rows,r=>Assert.Equal(4.005m,r.UPrice));
            Assert.Same(image.Totals,summary.DocumentTotals);

            // A missing physical source row or an equal-value impostor is not
            // a complete basis, even when the arithmetic total is identical.
            var forged=estimate with{Rows=[h7,a,b,omitted with{Id=77},component,h8,other]};
            Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(forged,partialMaterials,operations,default));
            Assert.Null(SqlServerCostSummary.PreviewContract(forged,partialSummary,operations,default));
            var incomplete=estimate with{PositionsInOrder=[a,b,component,other]};
            Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(incomplete,partialMaterials,operations,default));
            Assert.Null(SqlServerCostSummary.PreviewContract(incomplete,partialSummary,operations,default));
        }
        if(mode=="sum")
        {
            // Fixed SMR retains the actual value from SQL; rounded display
            // statistics are not evidence of the original immutable basis.
            Assert.Equal(19.125m,confirmed.Smr);
            var rounded=estimate with{Statistics=estimate.Statistics with{Smr=Money.Round2(confirmed.Smr)}};
            Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(rounded,partialMaterials,operations,default));
            Assert.Null(SqlServerCostSummary.PreviewContract(rounded,partialSummary,operations,default));
        }
        // An omitted unchanged row is permitted on the cost projection;
        // every edited physical row must still be present, unique and exact.
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate,partialMaterials with{Positions=[Material(a)]},operations,default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate,partialSummary with{Rows=[Summary(a)]},operations,default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate,partialMaterials with
            {Positions=[Material(a) with{Name="Чужая маркировка"},Material(b)]},operations,default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate,partialSummary with
            {Rows=[Summary(a),Summary(b) with{Unit="м"}]},operations,default));

        // Native terminal projection changes only the two actual physical
        // IDs. Other root contributions remain in the full immutable basis.
        var roots=rows.Where(r=>r.ParentPositionId is null).ToArray();
        Totals.ClientRow Native(EstimateRow r)=>new(r.Id,r.SystemId,r.Qty,r.Price,r.WorkPrice!.Value)
            {Native=Totals.NativeClientValues.Read((double)r.Qty,(double)r.Price,(double)r.WorkPrice!.Value)};
        var basis=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,roundRows,vatTop,
            systems.Sum(s=>s.SmrAmount),rows.Length,roots.Select(Native),confirmed));
        var physicalSummary=roots.Select(Summary).ToArray();
        Assert.True(basis.MatchesDisplayed(physicalSummary));
        Assert.False(basis.MatchesDisplayed([physicalSummary[0],physicalSummary[0],physicalSummary[2],physicalSummary[3]]));
        Assert.False(basis.MatchesDisplayed(partialSummary.Rows));
        var observations=new Dictionary<long,Totals.ClientRow>();
        var mask=new Dictionary<long,SqlPositionFeedFields>();
        foreach(var row in new[]{a,b})
        {
            Assert.True(basis.TryProjectLiteral(Change(row),Native(NewPrice(row)),out var observed));
            observations.Add(row.Id,observed);mask.Add(row.Id,SqlPositionFeedFields.SalePrice);
        }
        var terminal=Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(mask,observations,default));
        Assert.Equal(canonical,terminal.Document);
        Assert.Null(basis.TryAdvance(mask,new Dictionary<long,Totals.ClientRow>{{a.Id,observations[a.Id]}},default));
        // The second operation must use the first confirmed group, even
        // when a filtered view still holds the original physical rows.
        foreach (bool quantityFirst in new[]{true,false})
        {
            var current=basis;
            var physical=rows;
            var document=estimate;
            foreach (bool quantity in new[]{quantityFirst,!quantityFirst})
            {
                var before=current;
                var batch=new List<SqlWriteChange>();
                var updated=physical.Select(r=>r.Id is 1 or 2
                    ? (quantity ? r with {Qty=r.Qty+1.25m} : NewPrice(r)) : r).ToArray();
                var changes=new Dictionary<long,SqlPositionFeedFields>();
                var actual=new Dictionary<long,Totals.ClientRow>();
                foreach (var old in physical.Take(2))
                {
                    var value=Native(updated.Single(r=>r.Id==old.Id));
                    var edit=quantity ? new SqlWriteChange(new(SqlWriteEntity.Position,old.Id,"qty"),
                        SqlWriteValue.From((double)old.Qty),SqlWriteValue.From((double)value.Qty)) : Change(old);
                    batch.Add(edit);
                    Assert.True(before.TryProjectLiteral(edit,value,out var result));
                    Assert.Equal(value,result);
                    changes.Add(old.Id,quantity ? SqlPositionFeedFields.Quantity : SqlPositionFeedFields.SalePrice);
                    actual.Add(old.Id,result);
                    if (quantity!=quantityFirst)
                    {
                        var stale=quantity ? value with {Price=a.Price} : value with {Qty=old.Qty-1.25m};
                        Assert.False(before.TryProjectLiteral(edit,stale,out _));
                        Assert.Null(before.TryAdvance(changes,new Dictionary<long,Totals.ClientRow>(actual)
                            {[old.Id]=stale},default));
                    }
                }
                current=Assert.IsType<Totals.ClientBasis>(before.TryAdvance(changes,actual,default));
                Assert.Equal(Total(updated),current.Document);
                Assert.Equal(Total(physical),before.Document);
                var materialView=partialMaterials with {Positions=physical.Take(2).Select(Material).ToArray()};
                var summaryView=partialSummary with {Rows=physical.Take(2).Select(Summary).ToArray(),
                    DocumentTotals=before.Document,SmrContract=before.Document.Smr};
                EstimateDocument? sharedDocument=null;
                Assert.Equal(current.Document,SqlServerCostSummary.PreviewMaterialsContract(
                    document,materialView,[batch],default,share:d=>sharedDocument=d));
                Assert.Equal(current.Document,SqlServerCostSummary.PreviewContract(document,summaryView,[batch],default));
                document=Assert.IsType<EstimateDocument>(sharedDocument);
                physical=updated;
            }
        }
        Assert.Equal(confirmed,basis.Document);
    }
}
