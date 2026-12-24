using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MixedCostQuantityTextTests
{
    [Theory]
    [InlineData(SqlPositionNumericField.Quantity,false)]
    [InlineData(SqlPositionNumericField.Quantity,true)]
    [InlineData(SqlPositionNumericField.SalePrice,false)]
    [InlineData(SqlPositionNumericField.SalePrice,true)]
    [InlineData(SqlPositionNumericField.PurchasePrice,true)]
    [InlineData(SqlPositionNumericField.WorkPrice,false)]
    public void OnlyOwnConfirmedLiteralNumberCanHandOffToPlainIdentity(SqlPositionNumericField field,bool costTab)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        static SqlEstimateIdentityOriginal.Row Row(long id)=>
            new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2)]){EstimateCells=true};
        var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
            BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
        Set(nameof(native.Schema32Fixture),true);Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);
        Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);Set(nameof(native.PositionId),1L);
        Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.Field),"note");
        Set(nameof(native.CatalogId),V(null));Set(nameof(native.Form),V(""));
        var cell=new SqlScopedNumericCell(native,field,V(8d),V(null));
        var quantity=field is SqlPositionNumericField.PurchasePrice || costTab && field==SqlPositionNumericField.SalePrice
            ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),session,"9")
            : SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,"9",requireInEstimate:true,protectCostTabQuantity:costTab,formulaCreationFromEstimateEditor:!costTab);
        var q=SqlWriteExecutor.Prepare(quantity.Intent,quantity);
        var own=new SqlWriteReceipt(q.Intent,q.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
        Assert.True(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,ack,cell,session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,ack,cell,Guid.NewGuid()));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,new(SqlWriteExecutionState.Unconfirmed),cell,session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,ack,new(native,cell.Field,V(7d),V(null)),session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(new(nonce,owner with{Locked=true},source.Rows.Values){EstimateCells=true},q,ack,cell,session));
        SqlWritePreparedCommand Text(long id,string field,Guid actor)
        {
            var command=costTab?SqlEstimateIdentityCommand.CreateCostTabRootText(source,id,field,field=="name"?"B":"kg",Guid.NewGuid(),actor):
                SqlEstimateIdentityCommand.Create(source,field,[id],field=="name"?"B":"kg",Guid.NewGuid(),actor);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"name",session),source,ack,cell));
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"unit",session),source,ack,cell));
        foreach(var textField in new[]{"name","unit"})
        {
            var next=Text(1,textField,session);
            Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,next,source,ack,cell));
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,next,source,new(SqlWriteExecutionState.Unconfirmed),cell));
            var text=(SqlEstimateIdentityCommand)next.Adapter;
            var payload=text.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{1,new(null,72L)}});
            var changed=next.Intent.Changes.Single();
            var textReceipt=new SqlWriteReceipt(next.Intent,[new(changed.Target,changed.Expected,changed.Desired)]){GeneratedIdentity=payload};
            var textAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,textReceipt);
            var terminal=Row(1) with{Quantity=V(field==SqlPositionNumericField.Quantity?9d:8d),Name=textField=="name"?V("B"):V("A"),Unit=textField=="unit"?V("kg"):V("m"),Catalog=V(72L)};
            Set(nameof(native.Name),terminal.Name);Set(nameof(native.Unit),terminal.Unit);Set(nameof(native.CatalogId),terminal.Catalog);
            var current=new SqlScopedNumericCell(native,cell.Field,V(9d),V(null));
            Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
            bool Matches(SqlEstimateIdentityOriginal.Row row,SqlWriteExecutionResult result)=>
                text.MatchesNumberThenText(q,ack,cell,next,result,new(nonce,owner,[row,Row(2)]){EstimateCells=true},current,session);
            Assert.True(Matches(terminal,textAck));
            Assert.False(Matches(terminal,new(SqlWriteExecutionState.Unconfirmed)));
            Assert.False(Matches(terminal with{Quantity=V(7d)},textAck));
            Assert.False(Matches(terminal with{Formulas=V("{ }")},textAck));
            Assert.False(Matches(terminal with{Catalog=V(73L)},textAck));
        }
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(1,"name",session),source,null,cell));
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"name",Guid.NewGuid()),source,ack,cell));
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"name",session),
            new(nonce,owner,source.Rows.Values){EstimateCells=true},ack,cell));
        // An existing raw key (including other keys/styles) is not erased or
        // regenerated. Same-row text + protected numeric formula replacement
        // or removal each carries the original native token and a terminal map.
        if(costTab)
        {
            var column=SqlPositionNumericPolicy.Column(field);
            var raw=SqlFormulaKeyEvidence.Patch(V("{ \"note\": \"x\" }"),column,V(null),SqlFormulaKeyEvidence.FromInput(column,"=4+4"));
            var mapped=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1) with{Formulas=raw},Row(2)]){EstimateCells=true};
            var mappedCell=new SqlScopedNumericCell(cell.Identity,field,V(8d),SqlFormulaKeyEvidence.Read(raw,column));
            var label=SqlEstimateIdentityCommand.CreateCostTabRootText(mapped,1,"unit","kg",Guid.NewGuid(),session);
            var preparedLabel=SqlWriteExecutor.Prepare(label.Intent,label);
            var labelReceipt=new SqlWriteReceipt(label.Intent,label.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=label.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{1,new(null,72L)}})};
            var labelAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,labelReceipt);
            var advanced=Assert.IsType<SqlScopedNumericCell>(SqlEstimateIdentityCommand.RebaseConfirmedTextNumber(mapped,preparedLabel,labelAck,mappedCell,session));
            foreach(var input in new[]{"=4+5","9"})
            {
                var adapter=field==SqlPositionNumericField.Quantity?SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,advanced,Guid.NewGuid(),session,input,
                    requireInEstimate:true,formulaCreationFromEstimateEditor:true):SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,advanced,Guid.NewGuid(),session,input);
                var write=SqlWriteExecutor.Prepare(adapter.Intent,adapter);
                Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(preparedLabel,write,mapped,labelAck,mappedCell));
                var ownNumber=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(adapter.Intent,
                    adapter.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
                var key=adapter.Intent.Changes[0];var map=SqlFormulaKeyEvidence.Patch(raw,column,key.Expected,key.Desired);
                var final=new SqlScopedNumericCell(advanced.Identity,field,V(9d),key.Desired);
                var proof=new SqlEstimateIdentityCommand.MixedTextNumberReadback(preparedLabel,labelAck,mappedCell,write,ownNumber,mapped,final,session);
                var terminal=Row(1) with{Unit=V("kg"),Catalog=V(72L),Quantity=V(field==SqlPositionNumericField.Quantity?9d:8d),Formulas=map};
                Assert.Equal(map,proof.TerminalMap(new(nonce,owner,[terminal,Row(2)]){EstimateCells=true}));
                Assert.Null(proof.TerminalMap(new(nonce,owner,[terminal with{Formulas=V("{}")},Row(2)]){EstimateCells=true}));
            }
        }
        // A confirmed changing formula may advance exactly its own raw key
        // for the next text writer, without rebuilding the catalog or other keys.
        foreach(var input in new[]{"=4+5","9","=4+4+0"})
        {
            var column=SqlPositionNumericPolicy.Column(field);
            var raw=SqlFormulaKeyEvidence.Patch(V("{ \"note\": \"keep\" }"),column,V(null),SqlFormulaKeyEvidence.FromInput(column,"=4+4"));
            var mapped=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1) with{Formulas=raw},Row(2)]){EstimateCells=true};
            var prior=new SqlScopedNumericCell(cell.Identity,field,V(8d),SqlFormulaKeyEvidence.Read(raw,column));
            var number=field==SqlPositionNumericField.PurchasePrice || costTab&&field==SqlPositionNumericField.SalePrice
                ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,prior,Guid.NewGuid(),session,input)
                : SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,prior,Guid.NewGuid(),session,input,requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            var first=SqlWriteExecutor.Prepare(number.Intent,number);
            var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(number.Intent,
                number.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
            var key=number.Intent.Changes[0];var scalar=number.Intent.Changes[1].Desired;
            var map=SqlFormulaKeyEvidence.Patch(raw,column,key.Expected,key.Desired);
            foreach(var textField in new[]{"name","unit"})
            {
                var originalText=costTab?SqlEstimateIdentityCommand.CreateCostTabRootText(mapped,1,textField,"B",Guid.NewGuid(),session):
                    SqlEstimateIdentityCommand.Create(mapped,textField,[1],"B",Guid.NewGuid(),session);
                Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(first,SqlWriteExecutor.Prepare(originalText.Intent,originalText),mapped,confirmed,prior));
                Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateAfterConfirmedNumber(mapped,1,textField,"B",Guid.NewGuid(),session,costTab,first,new(SqlWriteExecutionState.Unconfirmed),prior));
                var label=SqlEstimateIdentityCommand.CreateAfterConfirmedNumber(mapped,1,textField,"B",Guid.NewGuid(),session,costTab,first,confirmed,prior);
                var next=SqlWriteExecutor.Prepare(label.Intent,label);
                Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(first,next,mapped,confirmed,prior));
                if(costTab)Assert.Contains(next.Intent.Expectations,e=>e.Target.Field=="formulas"&&e.Expected.Equals(map));
                Assert.Contains(next.Intent.Expectations,e=>e.Target.Field=="catalog_item_id"&&e.Expected.Equals(V(null)));
                var receipt=new SqlWriteReceipt(label.Intent,label.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                    {GeneratedIdentity=label.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{1,new(null,72L)}})};
                var labelAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
                var terminal=Row(1) with {Name=textField=="name"?V("B"):V("A"),Unit=textField=="unit"?V("B"):V("m"),Catalog=V(72L),
                    Quantity=field==SqlPositionNumericField.Quantity?scalar:V(8d),Formulas=map};
                var current=new SqlScopedNumericCell(prior.Identity.WithConfirmedRootIdentity(mapped.Rows[1],mapped.Rows[1] with{Name=terminal.Name,Unit=terminal.Unit,Catalog=terminal.Catalog}),field,scalar,key.Desired);
                bool Matches(SqlEstimateIdentityOriginal.Row row)=>label.MatchesNumberThenText(first,confirmed,prior,next,labelAck,
                    new(nonce,owner,[row,Row(2)]){EstimateCells=true},current,session);
                Assert.True(Matches(terminal));Assert.False(Matches(terminal with{Formulas=raw}));
                Assert.False(Matches(terminal with{Catalog=V(73L)}));Assert.Equal(raw,mapped.Rows[1].Formulas);
                if(costTab)
                {
                    var undo=label.CreateInverse(session,labelAck,Guid.NewGuid());
                    Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="formulas"&&e.Expected.Equals(map));
                }
            }
        }
        // The same old numeric command stays forbidden on the renamed row;
        // only its replacement with that receipt's exact identity may follow.
        foreach(long id in new[]{1L,2L})
        {
            var text=Text(id,"name",session);var adapter=(SqlEstimateIdentityCommand)text.Adapter;
            var proof=adapter.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{id,new(null,72L)}});
            var receipt=new SqlWriteReceipt(text.Intent,text.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=proof};
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
            Assert.True(SqlEstimateIdentityCommand.IsConfirmedPlainRootText(source,text,result,session));
            Assert.Equal(id==2L,SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text,q,source,result,cell));
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text,q,source,new(SqlWriteExecutionState.Unconfirmed),cell));
            var rebased=SqlEstimateIdentityCommand.RebaseConfirmedTextNumber(source,text,result,cell,session);
            Assert.NotNull(rebased);
            if(id==1L)
            {
                Assert.Equal(V("B"),rebased!.Identity.Name);Assert.Equal(V(72L),rebased.Identity.CatalogId);
                Assert.Equal(V("A"),cell.Identity.Name);Assert.Equal(V(null),cell.Identity.CatalogId);
                Assert.Equal(cell.Value,rebased.Value);Assert.Equal(cell.FormulaEvidence,rebased.FormulaEvidence);
                var next=field is SqlPositionNumericField.PurchasePrice || costTab && field==SqlPositionNumericField.SalePrice
                    ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,rebased,Guid.NewGuid(),session,"9")
                    : SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,rebased,Guid.NewGuid(),session,"9",requireInEstimate:true,
                        protectCostTabQuantity:costTab,formulaCreationFromEstimateEditor:!costTab);
                var number=SqlWriteExecutor.Prepare(next.Intent,next);
                Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text,number,source,result,cell));
                Assert.Null(SqlEstimateIdentityCommand.RebaseConfirmedTextNumber(source,text,result,cell,Guid.NewGuid()));
                var numberAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(next.Intent,
                    next.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
                var current=new SqlScopedNumericCell(rebased.Identity,field,V(9d),V(null));
                var nativeAfter=Row(1) with{Name=V("B"),Catalog=V(72L),Quantity=V(field==SqlPositionNumericField.Quantity?9d:8d)};
                bool Matches(SqlEstimateIdentityOriginal.Row row,SqlWriteExecutionResult known)=>SqlEstimateIdentityCommand.MatchesTextThenNumber(
                    text,result,cell,number,known,source,new(nonce,owner,[row,Row(2)]){EstimateCells=true},current,session);
                Assert.True(Matches(nativeAfter,numberAck));Assert.False(Matches(nativeAfter with{Catalog=V(73L)},numberAck));
                Assert.False(Matches(nativeAfter with{Formulas=V("{ }")},numberAck));Assert.False(Matches(nativeAfter,new(SqlWriteExecutionState.Unconfirmed)));
                // All ordinary numeric roots use their protected formula writer.
                // The same old owner is insufficient: use the exact detached text receipt.
                var formulaCommand=field==SqlPositionNumericField.PurchasePrice || costTab&&field==SqlPositionNumericField.SalePrice
                    ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,rebased,Guid.NewGuid(),session,"=4+5")
                    : SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,rebased,Guid.NewGuid(),session,"=4+5",requireInEstimate:true,
                        formulaCreationFromEstimateEditor:true);
                var formulaWrite=SqlWriteExecutor.Prepare(formulaCommand.Intent,formulaCommand);
                Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text,formulaWrite,source,result,cell));
                if(costTab && field==SqlPositionNumericField.PurchasePrice)
                {
                    var row=new CostSummaryRow(1,14,"A","m",8,"",64,64,0,0,false,false,true,true,8,8,null,null,false,8,false,false){ProcurementIdentityKnown=true};
                    var summary=new CostSummaryData([], [row],[],[],0);
                    var rows=SqlServerCostSummary.PreparedMoneyRows(summary,[1],formulaWrite.Intent.Changes);
                    Assert.True(SqlServerCostSummary.CompleteSummaryMoneyScope(formulaWrite.Intent.Changes,rows,out var fixedDocument));
                    Assert.True(fixedDocument);Assert.Equal(9m,rows[1].Plan);
                }
                {
                    var formulaResult=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(formulaCommand.Intent,
                        formulaCommand.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
                    var key=formulaCommand.Intent.Changes[0];var map=SqlFormulaKeyEvidence.Patch(V("{}"),SqlPositionNumericPolicy.Column(field),key.Expected,key.Desired);
                    var final=new SqlScopedNumericCell(rebased.Identity,field,V(9d),key.Desired);
                    var mixed=new SqlEstimateIdentityCommand.MixedTextNumberReadback(text,result,cell,formulaWrite,formulaResult,source,final,session);
                    Assert.Equal(map,mixed.TerminalMap(new(nonce,owner,[nativeAfter with{Formulas=map},Row(2)]){EstimateCells=true}));
                    Assert.Null(mixed.TerminalMap(new(nonce,owner,[nativeAfter,Row(2)]){EstimateCells=true}));
                    if(costTab && field is (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice))
                    {
                        var detached=Assert.IsType<SqlEstimateIdentityCommand.ConfirmedTextNumberProjection>(
                            SqlEstimateIdentityCommand.ConfirmedTextNumberProjection.Capture(source,text,result,cell,formulaWrite,session));
                        Assert.Null(SqlEstimateIdentityCommand.ConfirmedTextNumberProjection.Capture(source,text,new(SqlWriteExecutionState.Unconfirmed),cell,formulaWrite,session));
                        var header=new EstimateRow(RowKind.System,0,0,0,false,"","Section","",0,0,0,null,false,""){SystemId=14};
                        EstimateRow Root(int position)=>new(RowKind.Position,1,position,position,false,"","A","m",8,8,64,2,false,""){SystemId=14,Formulas="{}"};
                        var r1=Root(1);var r2=Root(2);
                        var totals=new ContractTotals(12,"kp","",0,128,0,128,128,0,2);
                        var estimate=new EstimateDocument(12,"","","","","",0,false,false,"",1,2,[header,r1,r2],[r1,r2],totals){SmrMode="sum",RoundRows=true,Statistics=new(128,0,0)};
                        var m=new CostMaterialsPosition(1,14,null,"A","m",8,8,2,null,"","","",false);
                        var materials=new CostMaterialsData([], [m,m with{Id=2}],0,null,false);
                        var sr=new CostSummaryRow(1,14,"A","m",8,"",16,64,0,0,false,false,true,true,2,8,null,null,false,2,false,false);
                        var summary=new CostSummaryData([], [sr,sr with{Id=2}],[],[],0){DocumentTotals=totals};
                        var expected=EstimateEditPreview.TryCreate(estimate,[new(1,"name","B"),new(1,SqlPositionNumericPolicy.Column(field),"9")])!;
                        Assert.NotNull(expected);
                        IReadOnlyList<SqlWriteChange>[] operations=[formulaWrite.Intent.Changes];
                        EstimateDocument? fromMaterials=null,fromSummary=null;
                        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate,materials,operations,default,rootWriter:formulaWrite));
                        Assert.Null(SqlServerCostSummary.PreviewContract(estimate,summary,operations,default,rootWriter:formulaWrite));
                        Assert.Equal(expected.Totals,SqlServerCostSummary.PreviewMaterialsContract(estimate,materials,operations,default,
                            rootWriter:formulaWrite,share:doc=>fromMaterials=doc,detachedTextOwner:detached));
                        Assert.Equal(expected.Totals,SqlServerCostSummary.PreviewContract(estimate,summary,operations,default,
                            rootWriter:formulaWrite,share:doc=>fromSummary=doc,detachedTextOwner:detached));
                        Assert.Equal(expected.Rows,fromMaterials!.Rows);Assert.Equal(expected.Rows,fromSummary!.Rows);
                        Assert.Equal("A",estimate.PositionsInOrder[0].Name);Assert.Equal("A",materials.Positions[0].Name);Assert.Equal("A",summary.Rows[0].Name);
                        Assert.Null(SqlServerCostSummary.PreviewContract(estimate,summary with{Rows=[sr with{Name="peer"},sr with{Id=2}]},operations,default,rootWriter:formulaWrite,detachedTextOwner:detached));
                        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate with{Rows=[header,r1 with{Formulas="{ }"},r2]},materials,operations,default,rootWriter:formulaWrite,detachedTextOwner:detached));
                        Assert.Null(SqlServerCostSummary.PreviewContract(estimate,summary,[formulaWrite.Intent.Changes.ToArray()],default,rootWriter:formulaWrite,detachedTextOwner:detached));
                    }
                }
                if(field==SqlPositionNumericField.PurchasePrice)
                {
                    var generic=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,rebased,Guid.NewGuid(),session,"9",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
                    Assert.False(generic.IsOrdinaryInputLiteral); // does not widen the full generic FIFO
                    Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text,SqlWriteExecutor.Prepare(generic.Intent,generic),source,result,cell));
                }
            }
            else Assert.Same(cell,rebased);
        }
    }
}
