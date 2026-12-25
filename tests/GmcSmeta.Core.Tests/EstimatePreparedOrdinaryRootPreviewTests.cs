using System.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePreparedOrdinaryRootPreviewTests
{
    private readonly Guid epoch=Guid.NewGuid(),session=Guid.NewGuid();
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static EstimateDocument Source(bool roundRows,bool native=true)
    {
        var rows=new List<EstimateRow>();var positions=new List<EstimateRow>();
        for(int section=7;section<=8;section++)
        {
            rows.Add(new EstimateRow(RowKind.System,section==7?0:1,rows.Count,0,false,"","Section "+section,"",0m,0m,0m,null,false,"")
                {SystemId=section,ParentSystemId=section==8?7:null});
            for(int j=0;j<(section==7?15:16);j++)
            {
                int id=positions.Count+1;decimal q=2m+id,price=3.25m+id;
                var row=new EstimateRow(RowKind.Position,1,rows.Count,id,false,"","Material "+id,"u",q,price,Money.Amount(q,price),null,false,""){SystemId=section};
                if(native)row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read((double)q,(double)price,null));
                positions.Add(row);rows.Add(row);
            }
        }
        var doc=new EstimateDocument(13,"","","","","kp",0m,false,false,"",2,positions.Count,rows,positions,
            new ContractTotals(13,"kp","kp",0m,0m,0m,0m,0m,0m,positions.Count)){RoundRows=roundRows,SmrMode="pos"};
        return EstimateDeletePreview.Calculate(doc,doc.Rows,roundRows);
    }
    private EstimateEditPreview.Edit Prepared(EstimateRow row,string field,string input,double? stale=null,string? formula=null)
    {
        using var table=new DataTable();
        table.Columns.Add("epoch",typeof(Guid));table.Columns.Add("system",typeof(long));table.Columns.Add("object",typeof(long));
        foreach(string name in new[]{"name","unit"})table.Columns.Add(name,typeof(string));
        table.Columns.Add("catalog",typeof(long));foreach(string name in new[]{"note","doc","section","form"})table.Columns.Add(name,typeof(string));
        table.Rows.Add(epoch,(long)row.SystemId,9L,row.Name,row.Unit,DBNull.Value,"","KP","section","kp");
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var identity=new SqlNoteWriteBaseline(reader,13,row.Id,schema32Fixture:true);
        var original=new SqlScopedNumericCell(identity,field=="qty"?SqlPositionNumericField.Quantity:SqlPositionNumericField.SalePrice,
            V(stale??(double)(field=="qty"?row.Qty:row.Price)),V(formula));
        var command=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,original,Guid.NewGuid(),session,input,
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        // The native command already validated input. The prepared display
        // algorithm must use that command, not parse this arbitrary label.
        return Assert.IsType<EstimateEditPreview.Edit>(command.PreparedEstimatePreviewEdit(row.Id,field,"NOT A NUMBER"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThirtyDistinctPreparedRootsMatchFullCanonicalPrefixWithoutReparse(bool roundRows)
    {
        var source=Source(roundRows);var initial=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(EstimateDeletePreview.RootSaleProjection.Capture(source,default));
        var projection=initial;var edits=new List<EstimateEditPreview.Edit>();
        foreach(var row in source.PositionsInOrder.Take(30))
        {
            var field=row.Id%2==0?"price":"qty";var edit=Prepared(row,field,"50.25");edits.Add(edit);
            projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(projection.Append(edit));
            var full=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,edits));
            Assert.Equal(full.Totals,projection.Document.Totals);Assert.Equal(full.Statistics,projection.Document.Statistics);
            Assert.Equal(full.Rows.ToArray(),projection.Document.Rows.ToArray());
            Assert.Same(source.PositionsInOrder[^1],projection.Document.PositionsInOrder[^1]);
            Assert.Null(projection.Document.PositionsInOrder.Single(r=>r.Id==row.Id).NativeReadValues);
            Assert.Equal(row.SystemId==7?new[]{7}:new[]{8,7},projection.AffectedSections(edits.Count-1));
        }
        Assert.Equal(30,projection.Applied);Assert.Equal(0,initial.Applied);Assert.Same(source,initial.Document);
        Assert.Null(projection.Append(Prepared(source.PositionsInOrder[0],"price","21"))); // same root
        Assert.Null(projection.Append(new(source.PositionsInOrder[^1].Id,"price","12"))); // pure/typed mix
    }

    [Fact]
    public void PreparedSparseRejectsMissingNativeAndStaleBitsOrMixedPrefix()
    {
        var source=Source(false);var first=source.PositionsInOrder[0];var next=source.PositionsInOrder[1];
        var initial=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(EstimateDeletePreview.RootSaleProjection.Capture(source,default));
        Assert.Null(initial.Append(Prepared(first,"qty","19",Math.BitIncrement((double)first.Qty))));
        var valid=Prepared(first,"qty","19");
        Assert.Null(initial.Append(valid with {PreparedNumber=valid.PreparedNumber! with {Formula=valid.PreparedNumber.Formula with {Desired=V("\"=1+2\"")}}}));
        var without=Source(false,native:false);
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(without,default)!.Append(valid));
        var displayOnly=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(initial.Append(new(first.Id,"qty","19")));
        Assert.Null(displayOnly.Append(Prepared(next,"price","17")));
        var prepared=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(initial.Append(valid));
        Assert.Null(prepared.Append(Prepared(first,"price","17")));
        Assert.Null(prepared.Append(new(next.Id,"price","17")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneExactBeforeProofServesBothExistingCalculatorsAndNeverRelabelsCopies(bool roundRows)
    {
        var source=Source(roundRows);
        var opening=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(EstimateDeletePreview.RootSaleProjection.Capture(source,default));
        var projection=opening;var withoutProof=opening;var edits=new List<EstimateEditPreview.Edit>();
        foreach(var row in source.PositionsInOrder.Take(30))
        {
            var field=row.Id%2==0?"price":"qty";var unbound=Prepared(row,field,"50.25");
            Assert.False(unbound.HasCurrentPreparedBefore(source,row));
            var bound=Assert.IsType<EstimateEditPreview.Edit>(unbound.BindPreparedBefore(source,row));
            Assert.True(bound.HasCurrentPreparedBefore(source,row));
            Assert.True(bound.MatchesPreparedBefore(source,row));
            Assert.Same(unbound.PreparedNumber,bound.PreparedNumber);
            edits.Add(bound);
            projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(projection.Append(bound));
            withoutProof=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(withoutProof.Append(unbound));
            var full=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,edits));
            Assert.Equal(withoutProof.Document.Totals,projection.Document.Totals);
            Assert.Equal(withoutProof.Document.Statistics,projection.Document.Statistics);
            Assert.Equal(withoutProof.Document.Rows.ToArray(),projection.Document.Rows.ToArray());
            Assert.Equal(full.Rows.ToArray(),projection.Document.Rows.ToArray());
            Assert.Equal(full.Totals,projection.Document.Totals);
        }
        var first=source.PositionsInOrder[0];var exact=edits[0];var native=exact.PreparedNumber!;
        Assert.False(exact.HasCurrentPreparedBefore(source with {},first));
        Assert.False(exact.HasCurrentPreparedBefore(source,first with {}));
        Assert.False(exact.HasCurrentPreparedBefore(source,first,native));
        Assert.False(exact.HasCurrentPreparedBefore(source,first,Prepared(first,"qty","19").PreparedNumber));
        Assert.False((exact with {Input="different label"}).HasCurrentPreparedBefore(source,first));
        Assert.False((exact with {PreparedNumber=native with {}}).HasCurrentPreparedBefore(source,first));
        var stale=exact with {PreparedNumber=Prepared(first,"qty","50.25",Math.BitIncrement((double)first.Qty)).PreparedNumber};
        Assert.False(stale.HasCurrentPreparedBefore(source,first));
        Assert.False(stale.MatchesPreparedBefore(source,first));
        Assert.Null(stale.BindPreparedBefore(source,first));
        Assert.Null(opening.Append(stale));
        var formulaChanged=first with {Formulas="{\"qty\":\"=2+2\"}"};
        Assert.False(exact.HasCurrentPreparedBefore(source,formulaChanged));
        Assert.False(exact.MatchesPreparedBefore(source,formulaChanged));
        Assert.Null(exact.BindPreparedBefore(source,formulaChanged));
        var missing=Source(roundRows,native:false);var missingRow=missing.PositionsInOrder[0];
        var legacy=Assert.IsType<EstimateEditPreview.Edit>(Prepared(missingRow,"qty","19").BindPreparedBefore(missing,missingRow));
        Assert.False(legacy.HasCurrentPreparedBefore(missing,missingRow));
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(missing,default)!.Append(legacy));
        Assert.Null(projection.Append(exact)); // still reject a repeated root even with an old valid proof
    }

}
