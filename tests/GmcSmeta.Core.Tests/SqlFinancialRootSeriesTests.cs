using System.Data;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFinancialRootSeriesTests
{
    private const string Raw = " { \"qty\":\"=2*4\", \"work_price\":\"=5*2\" } ";
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);

    private static SqlMaterialMarkupOriginal Operand(Guid epoch,long id,double sale=12,double plan=4,
        string? formulas=Raw,long? procurement=null,double? fact=null,string? name=null,string unit="m",long? catalog=null)
    {
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(long),typeof(double),typeof(long)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(epoch,22L,19L,name??"root"+id,unit,(object?)catalog??DBNull.Value,sale,"KP","system","",plan,
            (object?)formulas??DBNull.Value,procurement??(id+500), (object?)fact??DBNull.Value,id);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var identity=new SqlNoteWriteBaseline(reader,10,id,schema32Fixture:true);
        return new SqlMaterialMarkupOriginal(
            new SqlPurchasePriceOriginal(identity,V(sale),V(formulas),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(identity,V(plan),V(formulas),SqlPositionNumericField.PurchasePrice),
            procurement??(id+500),V(fact));
    }

    private static (SqlFinancialGraphOriginal Original,Dictionary<long,SqlMaterialMarkupOriginal> Operands) Basis()
    {
        var epoch=Guid.NewGuid();
        var identity=new SqlSectionIdentity(10,19,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void C(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        C(SqlWriteEntity.Object,19,"archived",false);C(SqlWriteEntity.Contract,10,"name","KP");
        C(SqlWriteEntity.Contract,10,"kind","kp");C(SqlWriteEntity.Contract,10,"stage_of",null);
        C(SqlWriteEntity.System,22,"contract_id",10L);C(SqlWriteEntity.System,22,"stage_sys_src",null);
        C(SqlWriteEntity.System,22,"name","system");
        var operands=new Dictionary<long,SqlMaterialMarkupOriginal>();
        foreach(long id in new[]{3L,4L,5L})
        {
            operands[id]=Operand(epoch,id);
            void Put(string f,object? value)=>C(SqlWriteEntity.Position,id,f,value);
            Put("system_id",22L);Put("parent_id",null);Put("stage_src",null);Put("out_of_kp",false);
            Put("name","root"+id);Put("unit","m");Put("price",12d);Put("purchase_price",4d);
            Put("qty",8d);Put("formulas",Raw);
        }
        return (new(Guid.NewGuid().ToString("N"),identity,new(10,cells)){EstimateCells=true},operands);
    }

    [Theory]
    [InlineData("price",false)]
    [InlineData("qty",false)]
    [InlineData("price",true)]
    [InlineData("qty",true)]
    public void SystemSmrRootReadsOneTermsPacketAndOnlyItsOwnRoot(string field,bool staleSibling)
    {
        var (plain,operands)=Basis();var epoch=plain.Identity.ProtocolEpoch;
        var cells=plain.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        void Put(SqlWriteEntity e,long id,string f,object? v)=>cells[new(e,id,f)]=V(v);
        Put(SqlWriteEntity.Contract,10,"smr_mode","systems");Put(SqlWriteEntity.Contract,10,"material_tag_id",null);
        Put(SqlWriteEntity.System,22,"smr_amount",100d);
        Put(SqlWriteEntity.System,23,"name","other");Put(SqlWriteEntity.System,23,"contract_id",10L);
        Put(SqlWriteEntity.System,23,"stage_sys_src",null);Put(SqlWriteEntity.System,23,"smr_amount",50d);
        var basis=plain with {Graph=new(10,cells)};var session=Guid.NewGuid();
        Assert.False(SqlFinancialGraphCommand.FinancialRootHasSystemTerms(plain.Graph));
        Assert.True(SqlFinancialGraphCommand.FinancialRootHasSystemTerms(basis.Graph));
        operands[3]=operands[3] with {Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var command=series.Prepare(basis,3,field,"17",Guid.NewGuid(),session);
        var receipt=Receipt(command);
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,11,1,7);
        var ev=SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,epoch),receipt.OperationId,
            session,epoch,receipt.RequestFingerprint,11);
        var current=new Dictionary<long,SqlMaterialMarkupOriginal>{{3,Operand(epoch,3,sale:field=="price"?17:12,
            formulas:(string?)command.ExpectedGraph.Cells[P(3,"formulas")].Value) with {Quantity=V(field=="qty"?17d:8d)}}};
        int packets=0,rootChecks=0;
        var result=SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,[(command,receipt)],current,session,
            floor,new(end,[ev]),end,()=>
            {
                packets++;
                using var r=ScriptedReader.Of(
                    (["id","smr_mode","material_tag_id"],[[10L,"systems",null]]),
                    (["id","key","rules"],[]),
                    (["id","name","contract_id","stage_sys_src","smr_amount"],
                        [[22L,"system",10L,null,100d],[23L,"other",10L,null,staleSibling?Math.BitIncrement(50d):50d]]));
                return SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(r,basis.Graph,default,
                    includeSystems:SqlFinancialGraphCommand.FinancialRootHasSystemTerms(basis.Graph));
            },roots=>{rootChecks++;return roots.SequenceEqual(new[]{(3L,(long?)503L)});});
        Assert.Equal(1,packets);Assert.Equal(staleSibling?0:1,rootChecks);
        if(staleSibling){Assert.Null(result);return;}
        Assert.NotNull(result);Assert.Same(command.ExpectedGraph,result.Graph);
        Assert.Equal(V(50d),result.Graph.Cells[new(SqlWriteEntity.System,23,"smr_amount")]);
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,inverse.ExpectedGraph));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(9.25d)]
    public void MaterialsRetainedInvoiceAllowsOnlyAddressedClientSale(double fact)
    {
        var (parent,operands)=Basis();var cost=parent with {EstimateCells=false};
        operands[3]=operands[3] with {Fact=V(fact)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(cost,operands,materialsSale:true)!;
        Assert.False(series.CanReserve(cost,3,"purchase_price"));
        Assert.False(series.CanReserve(cost,3,"qty"));
        Assert.True(series.TryProject(cost,3,"price","17",null,out var ticket));
        var session=Guid.NewGuid();var command=series.Prepare(cost,ticket!,Guid.NewGuid(),session);
        Assert.True(command.IsAddressedFinancialRoot);
        Assert.Equal(V(fact),ticket!.After.Fact);
        Assert.Equal(operands[3].Plan.Price,ticket.After.Plan.Price);
        Assert.Equal(V(17d),command.ExpectedGraph.Cells[P(3,"price")]);
        var receipt=Receipt(command);
        Assert.True(series.OwnsReceipt(command,receipt,session));
        Assert.False(series.OwnsReceipt(command,receipt,Guid.NewGuid()));
        Assert.True(SqlLinkedFinancialGraph.Same(cost.Graph,command.CreateInverse(session,Confirm(command),Guid.NewGuid()).ExpectedGraph));
    }

    private static SqlWriteReceipt Receipt(SqlFinancialGraphCommand c)=>new(c.Intent,
        c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand c)=>new(SqlWriteExecutionState.ConfirmedApplied,Receipt(c));

    private static SqlNoteWriteBaseline CompanyNote(SqlFinancialGraphOriginal basis,long id,string? text="old",long? catalog=null,string field="note")
    {
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),typeof(string),typeof(string),typeof(string),typeof(string),typeof(long)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(basis.Identity.ProtocolEpoch,22L,19L,"root"+id,"m",(object?)catalog??DBNull.Value,(object?)text??DBNull.Value,"KP","system","",DBNull.Value);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        return new(reader,basis.Identity.ContractId,id,schema32Fixture:true,field:field,parentOrdinal:10,estimateScalarOnly:true,noteOwner:basis.Identity);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void DistinctCompanyNoteKeepsExactGraphChainFeedAndOwnInverse(bool noteFirst,bool costTab)
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        operands[3]=operands[3] with{Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var displayed=costTab?basis with{Graph=new(basis.Graph.OwnerId,basis.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value))}:basis;
        var field=costTab?"cost_note":"note";
        SqlNoteWriteBaseline Native(long id,string? value="old",long? catalog=null)=>CompanyNote(basis,id,value,catalog,field);
        var noteOperands=new Dictionary<long,SqlMaterialMarkupOriginal>{{4,operands[4]}};
        var first=series.Prepare(basis,3,"qty","9",Guid.NewGuid(),session);
        var next=series.Prepare(basis,5,"price","18",Guid.NewGuid(),session,first,Confirm(first));
        var original=Native(4);var notes=new Dictionary<long,SqlNoteWriteBaseline>{{4,original}};
        var note=SqlSchema32NoteCommand.Create(basis.FixtureNonce!,original,Guid.NewGuid(),session,"changed");
        var noteReceipt=new SqlWriteReceipt(note.Intent,note.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var noteWrite=SqlWriteExecutor.Prepare(note.Intent,note);
        Assert.True(series.MatchesNoteNative(basis,4,original));Assert.Equal(4L,series.NoteTarget(basis,note,notes));
        Assert.False(series.MatchesNoteNative(basis,4,Native(4,catalog:73)));
        Assert.Null(series.NoteTarget(basis,note,new Dictionary<long,SqlNoteWriteBaseline>{{4,Native(4,"peer")}}));
        Assert.False(noteWrite.DomainScope.ConflictsWith(SqlWriteExecutor.Prepare(first.Intent,first).DomainScope));
        Assert.False(noteWrite.DomainScope.ConflictsWith(SqlWriteExecutor.Prepare(next.Intent,next).DomainScope));
        var graphFirst=((ISqlWriteAdapter)first,Receipt(first));var graphTail=((ISqlWriteAdapter)next,Receipt(next));var label=((ISqlWriteAdapter)note,noteReceipt);
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] window=noteFirst?[label,graphFirst,graphTail]:[graphFirst,label,graphTail];
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>{
            [3]=Operand(epoch,3,formulas:(string?)first.ExpectedGraph.Cells[P(3,"formulas")].Value) with{Quantity=V(9d)},
            [5]=Operand(epoch,5,sale:18)};
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,13,1,7);
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,version);
        var events=window.Select((w,i)=>Event(w.Receipt,11+i)).ToArray();var page=new SqlWriteFeedPage(end,events);
        if(costTab)
        {
            var journal=window.Select(w=>w.Receipt).ToArray();var maps=new HashSet<SqlWriteTarget>{P(3,"formulas")};
            Assert.False(page.ProvesCellWrites(floor,journal,exactFifo:true,ownedQtyMaps:maps));
            Assert.True(page.ProvesCellWrites(floor,journal,exactFifo:true,ownedQtyMaps:maps,ownedMaterialNoteReceipts:[noteReceipt]));
            Assert.False(page.ProvesCellWrites(floor,journal,ownedMaterialNoteReceipts:[noteReceipt]));
            Assert.False(page.ProvesCellWrites(floor,journal,exactFifo:true,ownedQtyMaps:maps,ownedMaterialNoteReceipts:[Receipt(first)]));
            Assert.False(page.ProvesCellWrites(floor,journal,exactFifo:true,ownedQtyMaps:maps,ownedMaterialNoteReceipts:[noteReceipt,noteReceipt]));
            var detached=new SqlWriteReceipt(note.Intent,noteReceipt.Changes);
            Assert.False(page.ProvesCellWrites(floor,journal,exactFifo:true,ownedQtyMaps:maps,ownedMaterialNoteReceipts:[detached]));
        }
        SqlFinancialGraphCommand.FinancialRootNoteRead? Read(SqlWriteFeedPage actual,SqlNoteWriteBaseline? current=null,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? native=null,Guid? actor=null,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? nativeNote=null,bool missingNote=false)=>
            SqlFinancialGraphCommand.AfterOwnFinancialRootMixedSeries(displayed,series,window,native??changed,notes,actor??session,floor,actual,end,
                ids=>ids.SequenceEqual(new[]{4L})?new Dictionary<long,SqlNoteWriteBaseline>{{4,current??Native(4,"changed")}}:new Dictionary<long,SqlNoteWriteBaseline>(),
                ()=>true,ids=>ids.SequenceEqual(new[]{(3L,(long?)503L),(5L,505L)}),proofBasis:basis,noteOperands:missingNote?null:nativeNote??noteOperands);
        var terminal=Read(page);Assert.NotNull(terminal);Assert.Same(next.ExpectedGraph,terminal.Original.Graph);
        Assert.Equal(3,terminal.Operations.Count);Assert.Equal(V("changed"),terminal.Notes[4].OriginalNote);
        // Equal detached native images are permitted, but a peer change even
        // outside the addressed roots invalidates the borrowed chain basis.
        var stale=displayed with {Graph=displayed.Graph.ProjectCell(new(P(4,"price"),V(12d),V(13d)))};
        var fork=series.Prepare(basis,5,"price","18",Guid.NewGuid(),session); // valid own receipt, wrong predecessor
        var forkedWindow=window.Select(w=>ReferenceEquals(w.Adapter,next)?
            ((ISqlWriteAdapter)fork,Receipt(fork)):w).ToArray();
        void RefusedBeforeNativeRead(SqlFinancialGraphOriginal opening,
            IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> attempted)
        {
            int reads=0;
            Assert.Null(SqlFinancialGraphCommand.AfterOwnFinancialRootMixedSeries(opening,series,attempted,changed,notes,session,
                floor,page,end,ids=>{reads++;return new Dictionary<long,SqlNoteWriteBaseline>{{4,Native(4,"changed")}};},
                ()=>{reads++;return true;},ids=>{reads++;return true;},proofBasis:basis,noteOperands:noteOperands));
            Assert.Equal(0,reads);
        }
        RefusedBeforeNativeRead(stale,window);RefusedBeforeNativeRead(displayed,forkedWindow);
        var undoTail=next.CreateInverse(session,Confirm(next),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(first.ExpectedGraph,undoTail.ExpectedGraph));
        Assert.Equal(V(Raw),terminal.Original.Graph.Cells[P(4,"formulas")]);Assert.Equal(V("old"),original.OriginalNote);
        Assert.Null(Read(new(end,events.Reverse())));Assert.Null(Read(new(end,events,silentJournalEntries:true)));
        Assert.Null(Read(page,Native(4,"peer")));Assert.Null(Read(page,Native(4,"changed",72)));
        Assert.Null(Read(page,native:new Dictionary<long,SqlMaterialMarkupOriginal>{{3,Operand(epoch,3,formulas:"{}") with{Quantity=V(9d)}},{5,changed[5]}}));
        Assert.Null(Read(page,actor:Guid.NewGuid()));
        Assert.Null(Read(page,nativeNote:new Dictionary<long,SqlMaterialMarkupOriginal>{{4,Operand(epoch,4,procurement:999)}}));
        Assert.Null(Read(page,nativeNote:new Dictionary<long,SqlMaterialMarkupOriginal>{{4,Operand(epoch,4,fact:0)}}));
        Assert.Null(Read(page,nativeNote:new Dictionary<long,SqlMaterialMarkupOriginal>{{4,Operand(epoch,4,formulas:"{}")}}));
        if(costTab)Assert.Null(Read(page,missingNote:true));
        var same=SqlSchema32NoteCommand.Create(basis.FixtureNonce!,Native(3),Guid.NewGuid(),session,"bad");
        var sameReceipt=new SqlWriteReceipt(same.Intent,same.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.Null(SqlFinancialGraphCommand.CaptureFinancialRootNotes(basis,series,[graphFirst,(same,sameReceipt),graphTail],
            new Dictionary<long,SqlNoteWriteBaseline>{{3,Native(3)}},session,out _));
        var inverse=note.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,noteReceipt),Guid.NewGuid());
        var delta=Assert.Single(inverse.Intent.Changes);Assert.Equal(P(4,field),delta.Target);Assert.Equal(V("changed"),delta.Expected);Assert.Equal(V("old"),delta.Desired);
        Assert.Throws<InvalidOperationException>(()=>note.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var noteOnlyEnd=new SqlWriteFeedCursor(epoch,11,1,7);
        var alone=SqlFinancialGraphCommand.AfterOwnFinancialRootMixedSeries(displayed,series,[label],new Dictionary<long,SqlMaterialMarkupOriginal>(),notes,session,floor,
            new(noteOnlyEnd,[Event(noteReceipt,11)]),noteOnlyEnd,ids=>new Dictionary<long,SqlNoteWriteBaseline>{{4,Native(4,"changed")}},()=>true,_=>false,proofBasis:basis,noteOperands:noteOperands);
        Assert.NotNull(alone);Assert.Same(displayed,alone.Original);
        var terminalBasis=basis with {Graph=alone.Original.Graph};
        var retained=series.RetainAfterOwnNotes(terminalBasis,alone);Assert.NotNull(retained);
        Assert.True(retained.MatchesNoteNative(terminalBasis,4,Native(4,"changed")));
    }

    [Theory]
    [InlineData("note","name",true,true)]
    [InlineData("note","unit",false,true)]
    [InlineData("note","unit",true,true)]
    [InlineData("note","name",false,true)]
    [InlineData("cost_note","name",true,true)]
    [InlineData("cost_note","unit",false,true)]
    [InlineData("cost_note","unit",true,true)]
    [InlineData("cost_note","name",false,true)]
    [InlineData("note","name",true,false)]
    [InlineData("note","unit",false,false)]
    [InlineData("cost_note","name",false,false)]
    [InlineData("cost_note","unit",true,false)]
    public void CompanyNotesAndLabelsPreserveExactNativeOwnerAndReceiptWindow(string noteField,string labelField,bool labelFirst,bool sameRow)
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        operands[3]=operands[3] with{Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,22,null,null,false,V("root"+id),V("m"),V(null),V(8d),V(null),V(null),V(Raw));
        var source=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,[Row(3),Row(4),Row(5)]){EstimateCells=true};
        var text=SqlEstimateIdentityCommand.CreateCostTabRootText(source,3,labelField,labelField=="name"?"new root":"шт",Guid.NewGuid(),session);
        var labelReceipt=new SqlWriteReceipt(text.Intent,text.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=text.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{3,new(null,72)}})};
        var after=text.CompanyFinancialRootTextAfter(source,labelReceipt,session)!;
        var noteId=sameRow?3L:4L;var original=CompanyNote(basis,noteId,field:noteField);
        var originalNotes=new Dictionary<long,SqlNoteWriteBaseline>{{noteId,original}};
        var rebased=sameRow?series.NoteAfterLabel(basis,source,original,text,labelReceipt,session):original;
        Assert.NotNull(rebased);
        if(sameRow){Assert.Equal(V(72L),rebased.CatalogId);Assert.Null(series.NoteAfterLabel(basis,source,original,text,labelReceipt,Guid.NewGuid()));}
        var note=SqlSchema32NoteCommand.Create(basis.FixtureNonce!,labelFirst?rebased:original,Guid.NewGuid(),session,"changed");
        var noteReceipt=new SqlWriteReceipt(note.Intent,note.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var noteWrite=SqlWriteExecutor.Prepare(note.Intent,note);var labelWrite=SqlWriteExecutor.Prepare(text.Intent,text);
        if(sameRow)
        {
            Assert.True(SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(source,labelFirst?labelWrite:noteWrite,
                labelFirst?noteWrite:labelWrite,3,labelField,labelFirst,number:false));
            if(labelFirst)
            {
                Assert.Equal(noteId,series.NoteTargetAfterLabel(basis,source,note,original,text,labelReceipt,session));
                Assert.Null(series.NoteTarget(basis,note,originalNotes));
            }
        }
        else Assert.True(SqlEstimateIdentityCommand.IndependentTextScopes(basis.Identity,noteWrite.DomainScope,labelWrite.DomainScope));
        var terminalGraph=basis.Graph.ProjectCell(text.Intent.Changes[0]);
        var terminalNative=Operand(epoch,3,name:after.Name.Value as string,unit:after.Unit.Value as string??"",catalog:72) with{Quantity=after.Quantity};
        var native=new Dictionary<long,SqlMaterialMarkupOriginal>{{3,terminalNative}};
        var observed=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,[after,Row(4),Row(5)]){EstimateCells=true};
        var writes=new List<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>();
        if(labelFirst){writes.Add((text,labelReceipt));writes.Add((note,noteReceipt));}
        else {writes.Add((note,noteReceipt));writes.Add((text,labelReceipt));}
        if(!sameRow)
        {
            native[4]=operands[4];
            var number=series.Prepare(basis,5,"price","19",Guid.NewGuid(),session);
            writes.Add((number,Receipt(number)));terminalGraph=number.ExpectedGraph.ProjectCell(text.Intent.Changes[0]);
            native[5]=Operand(epoch,5,sale:19);
        }
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,10+writes.Count,1,7);
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),
            r.OperationId,session,epoch,r.RequestFingerprint,version);
        var events=writes.Select((w,i)=>Event(w.Receipt,11+i)).ToArray();var page=new SqlWriteFeedPage(end,events);
        var terminal=basis with{Graph=terminalGraph};var currentNote=rebased.WithConfirmedValue(V("changed"));
        IReadOnlySet<Guid>? Read(SqlWriteFeedPage actual,SqlNoteWriteBaseline? noteNative=null,SqlMaterialMarkupOriginal? operand=null,
            IReadOnlySet<Guid>? persisted=null,Guid? actor=null)=>
            SqlFinancialGraphCommand.MatchFinancialRootIdentitySeries(basis,series,source,observed,terminal,writes,
                native.ToDictionary(p=>p.Key,p=>p.Key==3?operand??p.Value:p.Value),persisted??new HashSet<Guid>{labelReceipt.OperationId},actor??session,
                floor,actual,end,originalNotes,new Dictionary<long,SqlNoteWriteBaseline>{{noteId,noteNative??currentNote}});
        Assert.Equal(writes.Count,Read(page)!.Count);
        if(sameRow)Assert.False(page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true,
            ownedIdentityTextReceipts:[labelReceipt],ownedMaterialNoteReceipts:noteField=="cost_note"?[noteReceipt]:null));
        if(noteField=="cost_note")Assert.False(page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true,
            ownedIdentityTextReceipts:[labelReceipt],sameRootIdentityPair:sameRow));
        Assert.Null(Read(new(end,events.Reverse())));Assert.Null(Read(new(end,events,silentJournalEntries:true)));
        Assert.Null(Read(page,noteNative:rebased.WithConfirmedValue(V("peer"))));Assert.Null(Read(page,operand:terminalNative with{Fact=V(0d)}));
        Assert.Null(Read(page,operand:terminalNative with{ProcurementId=999}));Assert.Null(Read(page,persisted:new HashSet<Guid>()));
        Assert.Null(Read(page,actor:Guid.NewGuid()));
        if(sameRow)Assert.Null(Read(page,noteNative:original.WithConfirmedValue(V("changed"))));
        var inverse=note.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,noteReceipt),Guid.NewGuid());
        var delta=Assert.Single(inverse.Intent.Changes);Assert.Equal(P(noteId,noteField),delta.Target);Assert.Equal(V("changed"),delta.Expected);Assert.Equal(V("old"),delta.Desired);
    }

    [Theory]
    [InlineData("name","qty",false,false)]
    [InlineData("name","qty",false,true)]
    [InlineData("name","price",true,false)]
    [InlineData("name","price",true,true)]
    [InlineData("name","purchase_price",false,false)]
    [InlineData("name","purchase_price",false,true)]
    [InlineData("unit","qty",true,false)]
    [InlineData("unit","qty",true,true)]
    [InlineData("unit","price",false,false)]
    [InlineData("unit","price",false,true)]
    [InlineData("unit","purchase_price",true,false)]
    [InlineData("unit","purchase_price",true,true)]
    public void CompanyRootIdentitySharesIndependentFinancialFifoOnlyWithExactCatalogAndNativeGraph(string field,string amountField,bool textFirst,bool absentProcurement)
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        foreach(var id in operands.Keys.ToArray())operands[id]=operands[id] with{Quantity=V(8d)};
        long? oldCatalog=absentProcurement?161L:null;
        if(absentProcurement)
        {
            // NULL alone is not absence: use the same bounded native membership
            // carrier as the existing independent financial root numeric tests.
            basis=basis with {IndependentCompanyQuantities=new HashSet<long>{4L}};
            operands[4]=Operand(epoch,4,catalog:oldCatalog) with {Quantity=V(8d),ProcurementId=null};
        }
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,22,null,null,false,V("root"+id),V("m"),V(id==4?oldCatalog:null),V(8d),V(null),V(null),V(Raw));
        var source=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,[Row(3),Row(4),Row(5)]){EstimateCells=true};
        Assert.True(series.TryProject(basis,3,amountField,"19",null,out var first));
        Assert.True(series.TryProject(basis,5,"price","18",null,out var second));
        Assert.True(series.CanReserveIndependentIdentity(basis,source,4,field,[first,second]));
        Assert.False(series.CanReserveIndependentIdentity(basis,source,3,field,[first,second]));
        Assert.False(series.MatchesIdentityOriginal(basis with {},source,4,field));
        var wrongCatalog=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,
            [Row(3),Row(4) with {Catalog=V(991L)},Row(5)]){EstimateCells=true};
        Assert.False(series.MatchesIdentityOriginal(basis,wrongCatalog,4,field));
        if(absentProcurement)
        {
            var missing=basis with {IndependentCompanyQuantities=null};
            var foreign=basis with {IndependentCompanyQuantities=new HashSet<long>{3L}};
            Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(missing,operands)!.MatchesIdentityOriginal(missing,source,4,field));
            Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(foreign,operands)!.MatchesIdentityOriginal(foreign,source,4,field));
            Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,
                operands.ToDictionary(p=>p.Key,p=>p.Key==4?p.Value with{Fact=V(0d)}:p.Value))!.MatchesIdentityOriginal(basis,source,4,field));
            Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,
                operands.ToDictionary(p=>p.Key,p=>p.Key==4?p.Value with{ProcurementId=0}:p.Value))!.MatchesIdentityOriginal(basis,source,4,field));
        }

        var input=field=="name"?"new root":"шт";
        var command=SqlEstimateIdentityCommand.CreateFinancialRootText(source,basis,series,4,field,input,Guid.NewGuid(),session);
        Assert.Equal(absentProcurement,command.RequiresCompanyAbsentProcurement);
        Assert.Equal(absentProcurement,command.RequiresCompanyCostTabLeaf);
        Assert.True(command.MatchesCompanyFinancialRootText(source,4,field));
        Assert.True(series.MatchesIdentityCommandRole(basis,4,command));
        var text=SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.True(series.CanReserveIndependentIdentity(basis,source,4,field,[first,second],text));
        if(absentProcurement)
        {
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="cost_tab_company_independent_leaf"&&e.Expected.MatchesNative(true));
            // Prove the existing actual DML guard takes a native absence
            // range, not the retained-procurement branch.
            var guard=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true,exactPosition:true);
            Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.procurement pr WITH(HOLDLOCK) WHERE pr.position_id=p.id)",guard);
            Assert.DoesNotContain("@retainedRootPlan",guard);
        }
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{4,new(oldCatalog,72)}})};
        var after=command.CompanyFinancialRootTextAfter(source,receipt,session);Assert.NotNull(after);
        var numeric=series.Prepare(basis,first,Guid.NewGuid(),session);
        var tail=series.Prepare(basis,second,Guid.NewGuid(),session,numeric,Confirm(numeric));
        Assert.True(text.DomainScope.ConflictsWith(numeric.PrepareScope(numeric.Intent))); // real exclusive membership retained
        Assert.True(SqlEstimateIdentityCommand.IndependentTextScopes(basis.Identity,text.DomainScope,numeric.PrepareScope(numeric.Intent)));
        var label=((ISqlWriteAdapter)command,receipt);
        var head=((ISqlWriteAdapter)numeric,Receipt(numeric));var last=((ISqlWriteAdapter)tail,Receipt(tail));
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] window=textFirst?[label,head,last]:[head,label,last];
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,13,1,7);
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),
            r.OperationId,session,epoch,r.RequestFingerprint,version);
        var events=window.Select((w,i)=>Event(w.Receipt,11+i)).ToArray();var page=new SqlWriteFeedPage(end,events);
        var graph=tail.ExpectedGraph.ProjectCell(command.Intent.Changes[0]);
        var terminal=basis with{Graph=graph};
        var native=new Dictionary<long,SqlMaterialMarkupOriginal>{{3,first.After},{5,second.After},
            {4,Operand(epoch,4,name:after.Name.Value as string,unit:after.Unit.Value as string??"",catalog:72) with{Quantity=V(8d),ProcurementId=absentProcurement?null:504L}}};
        var changedRow=Row(3) with {Quantity=first.After.Quantity!,Formulas=first.After.Plan.Formulas};
        SqlEstimateIdentityOriginal Observed(SqlEstimateIdentityOriginal.Row row)=>new(basis.FixtureNonce!,basis.Identity,[changedRow,row,Row(5)]){EstimateCells=true};
        IReadOnlySet<Guid>? Read(SqlWriteFeedPage actual,SqlFinancialGraphOriginal? current=null,SqlEstimateIdentityOriginal? readIdentity=null,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? readOperands=null,IReadOnlySet<Guid>? journal=null)=>
            SqlFinancialGraphCommand.MatchFinancialRootIdentitySeries(basis,series,source,readIdentity??Observed(after),current??terminal,
                window,readOperands??native,journal??new HashSet<Guid>{receipt.OperationId},session,floor,actual,end);
        Assert.NotNull(Read(page));Assert.Equal(3,Read(page)!.Count);
        if(absentProcurement)
        {
            Assert.Null(Read(page,current:terminal with {IndependentCompanyQuantities=null}));
            Assert.Null(Read(page,current:terminal with {IndependentCompanyQuantities=new HashSet<long>{3L}}));
            Assert.True(command.MatchesRootTextReceipt(receipt,Observed(after),receipt.GeneratedIdentity!,false,terminal));
            Assert.False(command.MatchesRootTextReceipt(receipt,Observed(after),receipt.GeneratedIdentity!,false,
                terminal with {IndependentCompanyQuantities=new HashSet<long>()}));
            Assert.False(command.MatchesRootTextReceipt(receipt,Observed(after),receipt.GeneratedIdentity!,true,terminal));
            // A bare generic label can produce a valid catalog receipt, but
            // cannot authorize publication or queue admission of an absent
            // root whose immutable proof requires the DML absence guard.
            var bare=SqlEstimateIdentityCommand.CreateCostTabRootText(source,4,field,input,Guid.NewGuid(),session);
            Assert.False(series.MatchesIdentityCommandRole(basis,4,bare));
            Assert.False(series.CanReserveIndependentIdentity(basis,source,4,field,[first,second],SqlWriteExecutor.Prepare(bare.Intent,bare)));
            var bareReceipt=new SqlWriteReceipt(bare.Intent,bare.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=bare.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{4,new(oldCatalog,72)}})};
            (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] wrongWindow=textFirst?[((ISqlWriteAdapter)bare,bareReceipt),head,last]:[head,((ISqlWriteAdapter)bare,bareReceipt),last];
            var wrongPage=new SqlWriteFeedPage(end,wrongWindow.Select((w,i)=>Event(w.Receipt,11+i)).ToArray());
            Assert.Null(SqlFinancialGraphCommand.MatchFinancialRootIdentitySeries(basis,series,source,Observed(after),terminal,
                wrongWindow,native,new HashSet<Guid>{bareReceipt.OperationId},session,floor,wrongPage,end));

            // The first/only label uses that same native proof, without
            // assuming a predecessor numeric receipt or a procurement row.
            var onlyEnd=new SqlWriteFeedCursor(epoch,11,1,7);
            var onlyPage=new SqlWriteFeedPage(onlyEnd,[Event(receipt,11)]);
            var onlyTerminal=basis with {Graph=basis.Graph.ProjectCell(command.Intent.Changes[0])};
            var onlyIdentity=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,[Row(3),after,Row(5)]){EstimateCells=true};
            IReadOnlySet<Guid>? ReadOnlyLabel(SqlFinancialGraphOriginal current)=>
                SqlFinancialGraphCommand.MatchFinancialRootIdentitySeries(basis,series,source,onlyIdentity,current,[label],
                    new Dictionary<long,SqlMaterialMarkupOriginal>{{4,native[4]}},new HashSet<Guid>{receipt.OperationId},session,floor,onlyPage,onlyEnd);
            Assert.Equal(receipt.OperationId,Assert.Single(ReadOnlyLabel(onlyTerminal)!));
            Assert.Null(ReadOnlyLabel(onlyTerminal with {IndependentCompanyQuantities=null}));
        }
        Assert.Null(Read(new(end,events.Reverse())));Assert.Null(Read(new(end,events,silentJournalEntries:true)));
        Assert.Null(Read(page,journal:new HashSet<Guid>()));Assert.Null(Read(page,current:basis with{Graph=tail.ExpectedGraph}));
        Assert.Null(Read(page,readIdentity:Observed(after with{Catalog=V(73L)})));
        Assert.Null(Read(page,readIdentity:Observed(after with{Formulas=V("{}")})));
        Assert.Null(Read(page,readIdentity:Observed(after with{Quantity=V(9d)})));
        Assert.Null(Read(page,readOperands:native.ToDictionary(p=>p.Key,p=>p.Key==4?Operand(epoch,4,name:after.Name.Value as string,
            unit:after.Unit.Value as string??"",catalog:73) with{Quantity=V(8d),ProcurementId=absentProcurement?null:504L}:p.Value)));
        var foreignText=SqlEstimateIdentityCommand.CreateCostTabRootText(source,4,field,field=="name"?"new root":"шт",Guid.NewGuid(),session);
        var wrongArtifact=new SqlWriteReceipt(command.Intent,receipt.Changes)
            {GeneratedIdentity=foreignText.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{4,new(oldCatalog,72)}})};
        Assert.Null(command.CompanyFinancialRootTextAfter(source,wrongArtifact,session));
        Assert.Null(Read(page,readOperands:native.ToDictionary(p=>p.Key,p=>p.Key==4?p.Value with{Fact=V(0d)}:p.Value)));
        Assert.Null(Read(page,readOperands:native.ToDictionary(p=>p.Key,p=>p.Key==4?p.Value with{ProcurementId=999}:p.Value)));
        Assert.False(page.ProvesCellWrites(floor,window.Select(w=>w.Receipt).ToArray(),exactFifo:true));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var delta=Assert.Single(inverse.Intent.Changes);Assert.Equal(P(4,field),delta.Target);
        Assert.Equal(command.Intent.Changes[0].Expected,delta.Desired);
        Assert.Equal(absentProcurement,inverse.RequiresCompanyAbsentProcurement);
        Assert.Equal(absentProcurement,inverse.RequiresCompanyCostTabLeaf);
        if(absentProcurement)Assert.Contains(inverse.Intent.Expectations,e=>e.Target.Field=="cost_tab_company_independent_leaf"&&e.Expected.MatchesNative(true));
        Assert.Null(command.CompanyFinancialRootTextAfter(source,receipt,Guid.NewGuid()));
    }

    [Theory]
    [InlineData("name","work_cost",false,true)]
    [InlineData("unit","work_sell",false,true)]
    [InlineData("name","work_sell",true,true)]
    [InlineData("unit","work_cost",true,true)]
    [InlineData("name","qty",false,false)]
    [InlineData("name","qty",false,true)]
    [InlineData("name","price",false,false)]
    [InlineData("name","price",false,true)]
    [InlineData("name","purchase_price",false,false)]
    [InlineData("name","purchase_price",false,true)]
    [InlineData("unit","qty",false,false)]
    [InlineData("unit","qty",false,true)]
    [InlineData("unit","price",false,false)]
    [InlineData("unit","price",false,true)]
    [InlineData("unit","purchase_price",false,false)]
    [InlineData("unit","purchase_price",false,true)]
    [InlineData("name","qty",true,false)]
    [InlineData("name","qty",true,true)]
    [InlineData("name","price",true,false)]
    [InlineData("name","price",true,true)]
    [InlineData("name","purchase_price",true,false)]
    [InlineData("name","purchase_price",true,true)]
    [InlineData("unit","qty",true,false)]
    [InlineData("unit","qty",true,true)]
    [InlineData("unit","price",true,false)]
    [InlineData("unit","price",true,true)]
    [InlineData("unit","purchase_price",true,false)]
    [InlineData("unit","purchase_price",true,true)]
    public void CompanySameRootLabelAndFinancialNumberNeedExactConfirmedIntermediateCatalogAndMap(string field,string amountField,bool textFirst,bool absentProcurement)
    {
        bool work=amountField is "work_cost" or "work_sell";
        var (basis,operands)=work?WorkBasis():Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        operands[3]=operands[3] with{Quantity=V(8d)};
        long? oldCatalog=absentProcurement?161L:null;
        if(absentProcurement)
        {
            basis=basis with{IndependentCompanyQuantities=new HashSet<long>{3L}};
            operands[3]=Operand(epoch,3,catalog:oldCatalog) with{Quantity=V(8d),ProcurementId=null,
                WorkCost=operands[3].WorkCost,WorkSell=operands[3].WorkSell};
        }
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,22,null,null,false,V("root"+id),V("m"),V(id==3?oldCatalog:null),V(8d),V(null),V(null),V(Raw));
        var source=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,[Row(3),Row(4),Row(5)]){EstimateCells=true};
        var input=field=="name"?"new root":"шт";
        SqlEstimateIdentityCommand text;SqlFinancialGraphCommand number;SqlWriteReceipt labelReceipt;
        SqlWritePreparedCommand textWrite,numberWrite;SqlEstimateIdentityOriginal.Row after;
        SqlWriteReceipt TextReceipt(SqlEstimateIdentityCommand command)=>new(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{3,new(oldCatalog,72)}})};
        SqlLinkedFinancialGraph.Snapshot terminalGraph;
        if(textFirst)
        {
            text=SqlEstimateIdentityCommand.CreateFinancialRootText(source,basis,series,3,field,input,Guid.NewGuid(),session);
            textWrite=SqlWriteExecutor.Prepare(text.Intent,text);
            labelReceipt=TextReceipt(text);
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,labelReceipt);
            Assert.False(series.TryProjectAfterConfirmedLabel(basis,source,3,amountField,"19",textWrite,new(SqlWriteExecutionState.Unconfirmed),session,out _));
            Assert.False(series.TryProjectAfterConfirmedLabel(basis,source,3,amountField,"19",textWrite,result,Guid.NewGuid(),out _));
            Assert.True(series.TryProjectAfterConfirmedLabel(basis,source,3,amountField,"19",textWrite,result,session,out var token));
            Assert.True(series.OwnsConfirmedLabel(token,basis,source,textWrite,result,session));
            Assert.Equal(V(72L),token.Before.Sale.Identity.CatalogId);
            number=series.Prepare(basis,token,Guid.NewGuid(),session);
            numberWrite=SqlWriteExecutor.Prepare(number.Intent,number);
            Assert.True(series.FollowsConfirmedIdentityPrefix(number,source,textWrite,result,session));
            Assert.Contains(number.Intent.Expectations,e=>e.Target==P(3,"catalog_item_id") && e.Expected.Equals(V(72L)));
            after=text.CompanyFinancialRootTextAfter(source,labelReceipt,session)! with {Quantity=token.After.Quantity!,Formulas=token.After.Plan.Formulas};
            terminalGraph=number.ExpectedGraph;
        }
        else
        {
            number=series.Prepare(basis,3,amountField,"19",Guid.NewGuid(),session);
            numberWrite=SqlWriteExecutor.Prepare(number.Intent,number);
            Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateAfterConfirmedCompanyNumber(source,basis,series,3,field,input,
                Guid.NewGuid(),session,numberWrite,new(SqlWriteExecutionState.Unconfirmed)));
            var prior=series.ConfirmedIdentityAfterNumber(basis,source,3,number,Receipt(number),session);
            Assert.NotNull(prior);
            text=SqlEstimateIdentityCommand.CreateAfterConfirmedCompanyNumber(source,basis,series,3,field,input,Guid.NewGuid(),session,numberWrite,Confirm(number));
            textWrite=SqlWriteExecutor.Prepare(text.Intent,text);
            Assert.True(text.MatchesCompanyFinancialRootText(source,3,field,prior));
            Assert.Contains(text.Intent.Expectations,c=>c.Target==P(3,"formulas") && c.Expected.Equals(prior.Formulas));
            labelReceipt=TextReceipt(text);
            after=text.CompanyFinancialRootTextAfter(source,labelReceipt,session,prior)!;
            terminalGraph=number.ExpectedGraph.ProjectCell(text.Intent.Changes[0]);
        }
        Assert.Equal(absentProcurement,text.RequiresCompanyAbsentProcurement);
        Assert.True(series.MatchesIdentityCommandRole(basis,3,text));
        Assert.True(SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(source,textFirst?textWrite:numberWrite,
            textFirst?numberWrite:textWrite,3,field,textFirst));
        var amountReceipt=Receipt(number);
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] window=textFirst?[(text,labelReceipt),(number,amountReceipt)]:[(number,amountReceipt),(text,labelReceipt)];
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,12,1,7);
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),
            r.OperationId,session,epoch,r.RequestFingerprint,version);
        var events=window.Select((w,i)=>Event(w.Receipt,11+i)).ToArray();var page=new SqlWriteFeedPage(end,events);
        var terminal=basis with{Graph=terminalGraph};
        var native=Operand(epoch,3,sale:(double)terminalGraph.Cells[P(3,"price")].Value!,plan:(double)terminalGraph.Cells[P(3,"purchase_price")].Value!,
            formulas:after.Formulas.Value as string,name:after.Name.Value as string,unit:after.Unit.Value as string??"",catalog:72) with{Quantity=after.Quantity,ProcurementId=absentProcurement?null:503L,
                WorkCost=work?terminalGraph.Cells[P(3,"work_cost")]:null,WorkSell=work?terminalGraph.Cells[P(3,"work_sell")]:null};
        SqlEstimateIdentityOriginal Observed(SqlEstimateIdentityOriginal.Row row)=>new(basis.FixtureNonce!,basis.Identity,[row,Row(4),Row(5)]){EstimateCells=true};
        IReadOnlySet<Guid>? Read(SqlWriteFeedPage actual,SqlEstimateIdentityOriginal.Row? row=null,SqlMaterialMarkupOriginal? operand=null,IReadOnlySet<Guid>? persisted=null,SqlFinancialGraphOriginal? current=null)=>
            SqlFinancialGraphCommand.MatchFinancialRootIdentitySeries(basis,series,source,Observed(row??after),current??terminal,window,
                new Dictionary<long,SqlMaterialMarkupOriginal>{{3,operand??native}},persisted??new HashSet<Guid>{labelReceipt.OperationId},session,floor,actual,end);
        Assert.NotNull(Read(page));Assert.Equal(2,Read(page)!.Count);
        if(work)
        {
            // A same-id singleton that merely LOOKS like a work receipt cannot grant this window.
            var receipts=window.Select(w=>w.Receipt).ToArray();
            Assert.False(page.ProvesCellWrites(floor,receipts,exactFifo:true,ownedIdentityTextReceipts:[labelReceipt],sameRootIdentityPair:true));
            // The unedited sibling and raw map remain required terminal operands, including SQL NULL vs 0.
            Assert.Null(Read(page,operand:amountField=="work_sell"?native with{WorkCost=V(0d)}:native with{WorkSell=V(null)}));
        }
        if(absentProcurement)
        {
            Assert.Null(Read(page,current:terminal with {IndependentCompanyQuantities=null}));
            Assert.Null(Read(page,current:terminal with {IndependentCompanyQuantities=new HashSet<long>{4L}}));
        }
        Assert.Null(Read(new(end,events.Reverse())));Assert.Null(Read(new(end,events,silentJournalEntries:true)));
        Assert.Null(Read(page,row:after with{Catalog=V(73L)}));Assert.Null(Read(page,row:after with{Formulas=V("{}")}));
        Assert.Null(Read(page,operand:native with{ProcurementId=999}));Assert.Null(Read(page,operand:native with{Fact=V(0d)}));
        Assert.Null(Read(page,persisted:new HashSet<Guid>()));
        Assert.False(page.ProvesCellWrites(floor,window.Select(w=>w.Receipt).ToArray(),exactFifo:true,
            ownedQtyMaps:amountField=="qty"?new HashSet<SqlWriteTarget>{P(3,"formulas")}:null,ownedIdentityTextReceipts:[labelReceipt]));
        var inverse=text.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,labelReceipt),Guid.NewGuid());
        Assert.Equal(P(3,field),Assert.Single(inverse.Intent.Changes).Target);
        Assert.Equal(absentProcurement,inverse.RequiresCompanyAbsentProcurement);
        if(absentProcurement)Assert.Contains(inverse.Intent.Expectations,e=>e.Target.Field=="cost_tab_company_independent_leaf"&&e.Expected.MatchesNative(true));
        Assert.True(number.CreateInverse(session,Confirm(number),Guid.NewGuid()).IsAddressedFinancialRoot);
    }

    [Theory]
    [InlineData("qty","note")]
    [InlineData("price","note")]
    [InlineData("purchase_price","note")]
    [InlineData("qty","cost_note")]
    [InlineData("price","cost_note")]
    [InlineData("purchase_price","cost_note")]
    public void ReservedNumericScopeProvesIndependentNoteBeforeAnyNativeCommandIsPrepared(string field,string noteField)
    {
        var (basis,operands)=Basis();var session=Guid.NewGuid();
        operands[3]=operands[3] with{Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.True(series.TryProject(basis,3,field,"19",null,out var first));
        Assert.True(series.TryProject(basis,5,"price","18",null,out var second));
        var note=CompanyNote(basis,4,field:noteField);
        // No financial writer or receipt exists at admission. All targets
        // and scopes come from the sealed immutable native reservations.
        Assert.True(series.CanReserveIndependentNote(basis,note,[first,second]));
        Assert.False(series.CanReserveIndependentNote(basis,CompanyNote(basis,3,field:noteField),[first,second]));
        Assert.False(series.CanReserveIndependentNote(basis,note,[first,first]));
        Assert.False(series.CanReserveIndependentNote(basis,CompanyNote(basis,4,catalog:999,field:noteField),[first]));
        Assert.False(series.CanReserveIndependentNote(basis with{},note,[first]));
        var foreign=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.True(foreign.TryProject(basis,3,field,"19",null,out var detached));
        Assert.False(series.CanReserveIndependentNote(basis,note,[detached]));
        // Rechecking admission of an already sealed prefix must reuse exactly
        // the canonical plan, while still rejecting stale or foreign tickets.
        var firstScope=series.ReservationScope(basis,first)!;
        var secondScope=series.ReservationScope(basis,second)!;
        Assert.Same(firstScope,series.ReservationScope(basis,first));
        Assert.Same(secondScope,series.ReservationScope(basis,second));
        Assert.NotSame(firstScope,secondScope);
        Assert.Null(series.ReservationScope(basis with{},first));
        Assert.Null(foreign.ReservationScope(basis,first));
        Assert.Null(series.ReservationScope(basis,detached));
        Assert.True(series.CanReserveIndependentNote(basis,note,[first,second]));
        Assert.False(series.CanReserveIndependentNote(basis,CompanyNote(basis,3,field:noteField),[first,second]));

        var command=SqlSchema32NoteCommand.Create(basis.FixtureNonce!,note,Guid.NewGuid(),session,"new note");
        var preparedNote=SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.True(series.CanReserveIndependentNote(basis,note,[first,second],preparedNote.DomainScope));
        var firstCommand=series.Prepare(basis,first,Guid.NewGuid(),session);
        Assert.Equal(firstCommand.PrepareScope(firstCommand.Intent).Requests,series.ReservationScope(basis,first)!.Requests);
        var secondCommand=series.Prepare(basis,second,Guid.NewGuid(),session,firstCommand,Confirm(firstCommand));
        Assert.Equal(secondCommand.PrepareScope(secondCommand.Intent).Requests,series.ReservationScope(basis,second)!.Requests);
        Assert.False(preparedNote.DomainScope.ConflictsWith(firstCommand.PrepareScope(firstCommand.Intent)));
        Assert.False(preparedNote.DomainScope.ConflictsWith(secondCommand.PrepareScope(secondCommand.Intent)));
        Assert.False(series.CanReserveIndependentNote(basis,note,[first,second],firstCommand.PrepareScope(firstCommand.Intent)));
    }

    [Theory]
    [InlineData(SqlWriteExecutionState.Rejected,false)]
    [InlineData(SqlWriteExecutionState.Unconfirmed,false)]
    [InlineData(SqlWriteExecutionState.Rejected,true)]
    [InlineData(SqlWriteExecutionState.Unconfirmed,true)]
    public async Task HeldCompanyGraphCannotExecuteItsReservedNoteTailAfterFailure(SqlWriteExecutionState failure,bool costTab)
    {
        var (basis,operands)=Basis();var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var session=Guid.NewGuid();
        Assert.True(series.TryProject(basis,3,"price","20",null,out var reservation));
        var original=CompanyNote(basis,4,field:costTab?"cost_note":"note");
        var note=SqlSchema32NoteCommand.Create(basis.FixtureNonce!,original,Guid.NewGuid(),session,"changed");
        var tail=SqlWriteExecutor.Prepare(note.Intent,note);
        Assert.True(series.CanReserveIndependentNote(basis,original,[reservation],tail.DomainScope));
        var first=series.Prepare(basis,reservation,Guid.NewGuid(),session);
        var head=SqlWriteExecutor.Prepare(first.Intent,first);
        var gate=new OrderedWriteGate();using var hold=gate.Reserve();var attempts=new List<Guid>();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,basis.Identity.ProtocolEpoch,cmd=>
        {attempts.Add(cmd.Intent.OperationId);return Task.FromResult(new SqlWriteExecutionResult(failure));}));
        var a=queue.EnqueueScoped(head,gate.Reserve());var b=queue.EnqueueScoped(tail,gate.Reserve());
        Assert.False(a.IsCompleted);Assert.False(b.IsCompleted);Assert.Empty(attempts);
        hold.Dispose();var results=await Task.WhenAll(a,b).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[]{head.Intent.OperationId},attempts);Assert.True(queue.Blocked);
        Assert.Equal(failure==SqlWriteExecutionState.Unconfirmed,results[0].UnknownCommit);
        Assert.False(results[1].Saved);Assert.False(results[1].UnknownCommit);Assert.Null(results[1].ScopedResult);
    }

    [Fact]
    public void CompanyMaterialNoteHasOnlyUnsignedIndependentOwnerAndReusesNativeReceiptPredicate()
    {
        var (basis,_)=Basis();var note=CompanyNote(basis,4,field:"cost_note");
        Assert.True(note.IsIndependentCompanyRootMaterialNote);Assert.False(note.IsIndependentCompanyRootNote);
        Assert.Throws<SqlWriteDependencyException>(()=>CompanyNote(basis with{Identity=basis.Identity with{Locked=true}},4,field:"cost_note"));
        var legal=CompanyNote(basis with{Identity=basis.Identity with{Kind="main",Locked=true}},4,field:"cost_note");
        Assert.False(legal.IsIndependentCompanyRootMaterialNote);Assert.True(legal.NoteOwner!.Locked);
        var sql=SqlPlainPositionRead.EstimateScalarReceiptSql("cost_note");
        Assert.Contains("c.kind IN (N'main',N'dop')",sql);Assert.Contains("c.kind=N'kp' AND c.company_id>0",sql);
        Assert.Contains("pr.cost_price IS NULL",sql);Assert.Contains("p.extra_json",sql);
        Assert.Contains("dbo.positions ch WITH(HOLDLOCK) WHERE ch.parent_id=p.id)",sql);
        Assert.Contains("dbo.positions ch WITH(HOLDLOCK) WHERE ch.stage_src=p.id)",sql);
        Assert.DoesNotContain("ch.parent_id=p.id OR ch.stage_src=p.id",sql);
        Assert.DoesNotContain("meta.rev",sql);
    }

    [Fact]
    public void MixedNativeRootsRetainProcurementAndRawFormulaWitnessAndOwnInverse()
    {
        var (basis,operands)=Basis();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands);
        Assert.NotNull(series);
        Assert.True(series.CanReserve(basis,3,"purchase_price"));
        Assert.False(series.CanReserve(basis with {},3,"purchase_price"));
        Assert.False(series.TryLiteral(basis,3,"purchase_price","=1+2",out _));
        Assert.False(series.TryLiteral(basis,3,"purchase_price","4",out _));
        Assert.True(series.TryLiteral(basis,3,"purchase_price","9",out var a));
        var session=Guid.NewGuid();
        var first=series.Prepare(basis,3,"purchase_price","9",Guid.NewGuid(),session);
        Assert.True(first.IsAddressedFinancialRoot);
        Assert.Equal(a,Assert.Single(SqlLinkedFinancialGraph.Changes(basis.Graph,first.ExpectedGraph)));
        Assert.True(series.OwnsCommand(first,basis,3,"purchase_price"));
        Assert.True(series.OwnsReceipt(first,Receipt(first),session));
        Assert.False(series.OwnsReceipt(first,Receipt(first),Guid.NewGuid()));
        Assert.Equal(V(9d),first.OwnFinancialRootValue(Receipt(first),session)!.After);
        Assert.Equal(V(Raw),first.ExpectedGraph.Cells[P(3,"formulas")]);
        Assert.Contains(first.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,503,"cost_price") && e.Expected.Value is null);
        Assert.DoesNotContain(first.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,4,"price","18",Guid.NewGuid(),session,first));
        Assert.True(series.TryProject(basis,3,"price","18",null,out var stale));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,stale,Guid.NewGuid(),session,first,Confirm(first)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,4,"price","18",Guid.NewGuid(),Guid.NewGuid(),first,Confirm(first)));
        var second=series.Prepare(basis,4,"price","18",Guid.NewGuid(),session,first,Confirm(first));
        Assert.Same(first.ExpectedGraph,second.Original.Graph);
        Assert.Equal(V(9d),second.ExpectedGraph.Cells[P(3,"purchase_price")]);
        Assert.Equal(V(18d),second.ExpectedGraph.Cells[P(4,"price")]);
        var left=first.PrepareScope(first.Intent);var right=second.PrepareScope(second.Intent);
        Assert.InRange(left.Requests.Count,1,100);Assert.InRange(right.Requests.Count,1,100);
        Assert.False(left.ConflictsWith(right));
        Assert.True(left.ConflictsWith(left));
        Assert.True(SqlLinkedFinancialGraph.Same(second.ExpectedGraph,new SqlLinkedFinancialGraph.Snapshot(10,second.ExpectedGraph.Cells.ToDictionary())));
        var inverse=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.True(inverse.IsAddressedFinancialRoot);
        Assert.Equal(V(12d),inverse.OwnFinancialRootValue(Receipt(inverse),session)!.After);
        Assert.True(SqlLinkedFinancialGraph.Same(first.ExpectedGraph,inverse.ExpectedGraph));
        Assert.DoesNotContain(inverse.Intent.Changes,c=>c.Target.Id==3);
        Assert.Equal(V(Raw),inverse.ExpectedGraph.Cells[P(4,"formulas")]);
    }

    [Fact]
    public void ExactOwnFifoAndNativeTerminalOperandsAreBothNecessaryForReadback()
    {
        var (basis,operands)=Basis();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var session=Guid.NewGuid();var epoch=basis.Identity.ProtocolEpoch;
        var first=series.Prepare(basis,3,"purchase_price","9",Guid.NewGuid(),session);
        var second=series.Prepare(basis,4,"price","18",Guid.NewGuid(),session,first,Confirm(first));
        var writes=new[]{(first,Receipt(first)),(second,Receipt(second))};
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>
        {
            [3]=Operand(epoch,3,plan:9),[4]=Operand(epoch,4,sale:18)
        };
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,12,1,7);
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,version);
        var events=new[]{Event(writes[0].Item2,11),Event(writes[1].Item2,12)};
        var page=new SqlWriteFeedPage(end,events);
        SqlFinancialGraphOriginal? Read(SqlWriteFeedPage actual,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? current=null,SqlWriteFeedCursor? cursor=null,
            bool terms=true,bool roots=true)=>
            SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,current??changed,session,floor,actual,cursor??end,
                ()=>terms,r=>roots && r.SequenceEqual(new[]{(3L,(long?)503L),(4L,(long?)504L)}));
        var terminal=Read(page);Assert.NotNull(terminal);
        Assert.Same(second.ExpectedGraph,terminal.Graph);
        var next=series.AdvanceOwn(terminal,writes,changed,session);Assert.NotNull(next);
        Assert.True(next.CanReserve(terminal,5,"price"));
        Assert.True(next.CanReserve(terminal,3,"purchase_price"));
        Assert.Equal(V(9d),next.Operands[3].Plan.Price);Assert.Equal(V(4d),series.Operands[3].Plan.Price);
        Assert.Null(Read(new(end,events.Reverse())));
        Assert.Null(Read(new(end,events,silentJournalEntries:true)));
        Assert.Null(Read(new(end,[events[0],Event(writes[1].Item2,11)])));
        Assert.Null(Read(page,cursor:new(epoch,13,1,7)));
        Assert.Null(Read(page,terms:false));Assert.Null(Read(page,roots:false));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3],[4]=Operand(epoch,4,sale:18,fact:1)}));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3],[4]=Operand(epoch,4,sale:18,formulas:"{}")}));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3],[4]=Operand(epoch,4,sale:17)}));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3]}));
    }

    [Fact]
    public void DerivedMaterialRootSaleUsesStoredNativePriceAndQuantityButNotLeafAdmission()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        var root=new SqlEstimateIdentityOriginal.Row(3,22,null,null,false,V("root3"),V("m"),V(null),
            V(8d),V(null),V("""{"m2":"duct"}"""),V(Raw));
        var child=root with {Id=8,Parent=3,Extra=V("{}")};
        SqlEstimateIdentityOriginal Identity(params SqlEstimateIdentityOriginal.Row[] rows)=>
            new(basis.FixtureNonce,basis.Identity,rows){EstimateCells=true};
        var native=Identity(root,child);
        CostMaterialsPosition Source(double qty=8d,double price=12d,bool area=true,long? procurement=503L,decimal? fact=null)=>
            new CostMaterialsPosition(3,22,null,"root3","m",(decimal)qty,(decimal)price,4m,fact,"supplier","","",false)
                {IsAreaSummary=area,NativeProcurementId=procurement}.CaptureNativeSaleInputs(qty,price);
        var source=Source();
        Assert.True(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,native,source));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,Identity(root),source));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,Identity(root with {Quantity=V(9d)},child),source));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,Identity(root with {Extra=V("{}")},child),source));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,native,Source(qty:9d)));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,native,Source(price:13d)));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,native,Source(area:false)));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,native,Source(procurement:null)));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis,native,Source(fact:1m)));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis with{FixtureNonce=Guid.NewGuid().ToString("N")},native,source));
        var cells=basis.Graph.Cells.ToDictionary();
        // The reused full graph sale plans owner/stage money even when
        // no stage exists. Supply the actual native ordinary-owner fields,
        // just as the established complete scalar writer fixture does.
        cells[new(SqlWriteEntity.Contract,10,"object_id")]=V(19L);
        cells[new(SqlWriteEntity.Contract,10,"locked")]=V(false);
        foreach(var pair in basis.Graph.Cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Id==3))
            cells[P(8,pair.Key.Field)]=pair.Value;
        cells[P(8,"parent_id")]=V(3L);
        var composed=basis with {Graph=new(10,cells)};
        Assert.True(SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(composed,native,source));
        Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(composed,operands)?.CanReserve(composed,3,"price")==true);
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateCells(composed,"price",new Dictionary<long,string>{{3,"13"}},Guid.NewGuid(),session);
        Assert.False(command.IsAddressedFinancialRoot);
        Assert.Equal(V(8d),command.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(V(3L),command.ExpectedGraph.Cells[P(8,"parent_id")]);
        Assert.All(command.Intent.Changes,c=>Assert.True(c.Target==P(3,"price")||c.Target==P(3,"formulas")));
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(composed.Graph,inverse.ExpectedGraph));
        Assert.Null(inverse.OwnFinancialSaleHistoryValue(Receipt(inverse),session));
    }

    [Fact]
    public void DerivedMaterialPlanUsesOnlyTheExistingFullGraphAndFactGuard()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        var cells=basis.Graph.Cells.ToDictionary();
        cells[new(SqlWriteEntity.Contract,10,"object_id")]=V(19L);
        cells[new(SqlWriteEntity.Contract,10,"locked")]=V(false);
        cells[P(3,"formulas")]=V("");
        foreach(var pair in cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Id==3).ToArray())
            cells[P(8,pair.Key.Field)]=pair.Value;
        cells[P(8,"parent_id")]=V(3L);cells[P(8,"purchase_price")]=V(null);cells[P(8,"name")]=V("child");
        var composed=basis with {Graph=new(10,cells)};
        var root=new SqlEstimateIdentityOriginal.Row(3,22,null,null,false,V("root3"),V("m"),V(null),
            V(8d),V(null),V("""{"m2":"duct"}"""),V(""));
        var child=root with {Id=8,Parent=3,Name=V("child"),Extra=V("{}")};
        SqlEstimateIdentityOriginal Identity(params SqlEstimateIdentityOriginal.Row[] rows)=>
            new(composed.FixtureNonce,composed.Identity,rows){EstimateCells=true};
        CostMaterialsPosition Source(long id,long? parent,string name,bool area,decimal? plan,decimal? fact,long? procurement)=>
            new CostMaterialsPosition(id,22,parent,name,"m",8m,12m,plan,fact,"","","",false)
                {IsAreaSummary=area,NativeProcurementId=procurement}.CaptureNativeSaleInputs(8d,12d)
                .CaptureNativeCostInputs((double?)plan,(double?)fact,true,null);
        var source=Source(3,null,"root3",true,4m,null,503);
        var component=Source(8,3,"child",false,null,null,null);
        var native=Identity(root,child);
        var operand=Operand(epoch,3,formulas:"") with{Quantity=V(8d)};
        var proof=new SqlFinancialGraphCommand.DerivedMaterialsPlan(native,source,[component]);
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(composed,operand));
        Assert.True(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand,proof));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand with{Fact=V(0d)},proof));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand with{ProcurementId=999},proof));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand,proof with{Children=[]}));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand,proof with{Children=[component,component]}));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand,proof with{Children=[Source(8,3,"child",false,0m,null,null)]}));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand,proof with{Children=[Source(8,3,"child",false,null,0m,99)]}));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed,operand,proof with{Identity=Identity(root with{Extra=V("{}")},child)}));
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed with{FixtureNonce=Guid.NewGuid().ToString("N")},operand,proof));
        var linked=cells.ToDictionary();linked[P(4,"stage_src")]=V(3L);
        Assert.False(SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(composed with{Graph=new(10,linked)},operand,proof));
        Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(composed,new Dictionary<long,SqlMaterialMarkupOriginal>{{3,operand}})?.CanReserve(composed,3,"purchase_price")==true);
        var session=Guid.NewGuid();var command=SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(composed,operand,"13",Guid.NewGuid(),session,proof);
        Assert.True(command.IsDerivedMaterialsPlan);Assert.False(command.IsAddressedFinancialRoot);
        Assert.Null(command.OwnLiteralCompanyPlan(Receipt(command),session));
        Assert.Contains(command.Intent.Expectations,w=>w.Target==P(3,"material_plan_procurement_id")&&w.Expected.Equals(V(503L)));
        Assert.Contains(command.Intent.Expectations,w=>w.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,503,"cost_price")&&w.Expected.Equals(V(null)));
        Assert.All(command.Intent.Changes,c=>Assert.True(c.Target==P(3,"purchase_price")||c.Target==P(3,"formulas")));
        Assert.Equal(V(13d),command.ExpectedGraph.Cells[P(3,"purchase_price")]);
        Assert.Equal(V(null),command.ExpectedGraph.Cells[P(8,"purchase_price")]);
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(inverse.IsDerivedMaterialsPlan);Assert.Null(inverse.OwnLiteralCompanyPlan(Receipt(inverse),session));
        Assert.True(SqlLinkedFinancialGraph.Same(composed.Graph,inverse.ExpectedGraph));
        Assert.Equal(V(""),inverse.ExpectedGraph.Cells[P(3,"formulas")]);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),Confirm(command),Guid.NewGuid()));
    }

    [Fact]
    public void LiteralPlanHistoryAdvancesOnlyCurrentSelectedRootAndRefusesUnprovedCuts()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        foreach(var id in operands.Keys.ToArray())operands[id]=operands[id] with {Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var first=series.Prepare(basis,3,"purchase_price","9",Guid.NewGuid(),session);
        var second=series.Prepare(basis,4,"price","18",Guid.NewGuid(),session,first,Confirm(first));
        var writes=new[]{(first,Receipt(first)),(second,Receipt(second))};
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>
        {
            [3]=Operand(epoch,3,plan:9) with {Quantity=V(8d)},
            [4]=Operand(epoch,4,sale:18) with {Quantity=V(8d)}
        };
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,version);
        var initial=new SqlWriteFeedCursor(epoch,10,1,7);var floor=new SqlWriteFeedCursor(epoch,12,1,7);
        var page=new SqlWriteFeedPage(floor,[Event(writes[0].Item2,11),Event(writes[1].Item2,12)]);
        var current=SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,changed,session,initial,page,floor,()=>true,_=>true)!;
        var retained=series.AdvanceOwn(current,writes,changed,session)!;
        var inverse=first.CreateInverse(session,Confirm(first),Guid.NewGuid());var receipt=Receipt(inverse);
        var end=new SqlWriteFeedCursor(epoch,13,1,7);var ev=Event(receipt,13);
        var historyPage=new SqlWriteFeedPage(end,[ev]);
        var native=operands[3];
        SqlFinancialGraphOriginal? Read(SqlMaterialMarkupOriginal actual,SqlWriteFeedPage cut,
            bool terms=true,bool ranges=true,SqlFinancialGraphOriginal? displayed=null,Guid? owner=null)=>
            SqlFinancialGraphCommand.AfterOwnFinancialSelectedHistory(displayed??current,inverse,receipt,actual,
                owner??session,floor,cut,end,()=>terms,r=>ranges&&r.SequenceEqual(new[]{(3L,(long?)503L)}));
        Assert.NotNull(inverse.OwnFinancialPlanHistoryValue(receipt,session));
        Assert.Null(first.OwnFinancialPlanHistoryValue(Receipt(first),session));
        var saleInverse=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.Null(saleInverse.OwnFinancialPlanHistoryValue(Receipt(saleInverse),session));
        var terminal=Read(native,historyPage);Assert.NotNull(terminal);
        Assert.Equal(V(4d),terminal.Graph.Cells[P(3,"purchase_price")]);
        Assert.Equal(V(18d),terminal.Graph.Cells[P(4,"price")]);
        Assert.Equal(V(Raw),terminal.Graph.Cells[P(3,"formulas")]);
        Assert.False(SqlLinkedFinancialGraph.Same(inverse.ExpectedGraph,terminal.Graph));
        var next=retained.AdvanceOwnSelectedHistory(current,terminal,inverse,receipt,native,session,floor,historyPage,end);
        Assert.NotNull(next);Assert.Same(retained.Operands[4],next.Operands[4]);Assert.Same(retained.Operands[5],next.Operands[5]);
        Assert.True(next.CanReserve(terminal,3,"purchase_price"));
        Assert.Null(Read(native,historyPage,terms:false));
        Assert.Null(Read(native,historyPage,ranges:false));
        Assert.Null(Read(native,historyPage,displayed:basis));
        Assert.Null(Read(native,historyPage,owner:Guid.NewGuid()));
        Assert.Null(Read(native,new(end,[ev],silentJournalEntries:true)));
        Assert.Null(Read(native,new(end,[Event(writes[1].Item2,12),ev])));
        Assert.Null(Read(native with {ProcurementId=999L},historyPage));
        Assert.Null(Read(native with {Fact=V(1d)},historyPage));
        Assert.Null(Read(native with {Quantity=V(10d)},historyPage));
        Assert.Null(Read(Operand(epoch,3,sale:1) with {Quantity=V(8d)},historyPage));
        Assert.Null(Read(Operand(epoch,3,formulas:"{}") with {Quantity=V(8d)},historyPage));
        Assert.Null(retained.AdvanceOwnSelectedHistory(current,terminal with {Graph=inverse.ExpectedGraph},
            inverse,receipt,native,session,floor,historyPage,end));
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());var redReceipt=Receipt(redo);
        var redEnd=new SqlWriteFeedCursor(epoch,14,1,7);var redPage=new SqlWriteFeedPage(redEnd,[Event(redReceipt,14)]);
        var restored=SqlFinancialGraphCommand.AfterOwnFinancialSelectedHistory(terminal,redo,redReceipt,changed[3],
            session,end,redPage,redEnd,()=>true,_=>true);
        Assert.NotNull(restored);Assert.True(SqlLinkedFinancialGraph.Same(current.Graph,restored.Graph));
        Assert.NotNull(next.AdvanceOwnSelectedHistory(terminal,restored,redo,redReceipt,changed[3],session,end,redPage,redEnd));
    }

    [Theory]
    [InlineData("price")]
    [InlineData("purchase_price")]
    public void NewerCostRolePreparesOneIndependentPriceAndRetainsOnlyItsOwnReceiptAcrossPeerInverse(string field)
    {
        var (parent,operands)=Basis();var epoch=parent.Identity.ProtocolEpoch;
        foreach(var id in operands.Keys.ToArray())operands[id]=operands[id] with {Quantity=V(8d)};
        var aSession=Guid.NewGuid();var bSession=Guid.NewGuid();
        var parentSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(parent,operands)!;
        var a=parentSeries.Prepare(parent,3,"price","18",Guid.NewGuid(),aSession);
        var aUndo=a.CreateInverse(aSession,Confirm(a),Guid.NewGuid());
        // Model a separate, complete cost Snapshot after A's own commit, not
        // a graph advanced from B's stale parent by a display reservation.
        var cost=parent with {EstimateCells=false,Graph=new(10,a.ExpectedGraph.Cells.ToDictionary(p=>p.Key,p=>p.Value))};
        var costOperands=new Dictionary<long,SqlMaterialMarkupOriginal>(operands)
        {
            [3]=Operand(epoch,3,sale:18) with {Quantity=V(8d)}
        };
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(cost,costOperands)!;
        Assert.False(series.TryProject(parent,4,field,"23",null,out _));
        Assert.False(series.TryProject(cost with {FixtureNonce=Guid.NewGuid().ToString("N")},4,field,"23",null,out _));
        Assert.False(series.TryProject(cost,4,field,"=23",null,out _));
        Assert.Null(SqlFinancialGraphCommand.FinancialRootSeries.Capture(cost with
            {Identity=cost.Identity with {BaseContractId=99}},costOperands));
        Assert.Null(SqlFinancialGraphCommand.FinancialRootSeries.Capture(cost with
            {Identity=cost.Identity with {Locked=true}},costOperands));
        var familyCells=cost.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        familyCells[P(5,"parent_id")]=V(4L);
        var family=cost with {Graph=new(10,familyCells)};
        var familySeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(family,costOperands)!;
        Assert.False(familySeries.TryProject(family,4,field,"23",null,out _));
        var saleFormula="{\""+field+"\":\"=3*4\"}";
        var formulaCells=cost.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);formulaCells[P(4,"formulas")]=V(saleFormula);
        var formulaCost=cost with {Graph=new(10,formulaCells)};
        var formulaOperands=new Dictionary<long,SqlMaterialMarkupOriginal>(costOperands)
            {[4]=Operand(epoch,4,formulas:saleFormula) with {Quantity=V(8d)}};
        Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(formulaCost,formulaOperands)!
            .TryProject(formulaCost,4,field,"23",null,out _));
        var factOperands=new Dictionary<long,SqlMaterialMarkupOriginal>(costOperands)
            {[4]=costOperands[4] with {Fact=V(0d)}};
        Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(cost,factOperands)!
            .TryProject(cost,4,field,"23",null,out _));
        Assert.True(series.TryProject(cost,4,field,"23",null,out var ticket));
        var b=series.Prepare(cost,ticket!,Guid.NewGuid(),bSession);
        Assert.True(b.IsAddressedFinancialRoot);
        Assert.Same(cost,b.Original);
        Assert.False(b.PrepareScope(b.Intent).ConflictsWith(aUndo.PrepareScope(aUndo.Intent)));
        Assert.DoesNotContain(b.PrepareScope(b.Intent).Requests,r=>r.Key==SqlWriteScopeKey.ForField(P(3,"price"))||
            r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,3,SqlWriteScopeRole.Membership));
        Assert.Throws<InvalidOperationException>(()=>b.CreateInverse(aSession,Confirm(b),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>b.CreateInverse(bSession,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        // Full parent read includes the unrelated A inverse. Only B's own
        // exact receipt/typed operand and range may establish B's postimage.
        var actual=parent with {Graph=b.ExpectedGraph.ProjectCell(aUndo.Intent.Changes.Single(c=>c.Target==P(3,"price")))};
        var last=new Dictionary<long,(SqlFinancialGraphCommand,SqlWriteReceipt)>{{4,(b,Receipt(b))}};
        var native=new Dictionary<long,SqlMaterialMarkupOriginal>(costOperands);
        native[3]=operands[3];native[4]=ticket!.After;
        bool Verify(SqlFinancialGraphOriginal graph,SqlMaterialMarkupOriginal row,Guid session,bool ranges=true)
        {
            var current=new Dictionary<long,SqlMaterialMarkupOriginal>(native) {[4]=row};
            return SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(graph,current,last,session,
                roots=>ranges&&roots.SequenceEqual(new[]{(4L,(long?)504L)}));
        }
        Assert.True(Verify(actual,native[4],bSession));
        Assert.False(Verify(actual,native[4],aSession));
        Assert.False(Verify(actual,native[4],bSession,ranges:false));
        Assert.False(Verify(actual,native[4] with {Fact=V(0d)},bSession));
        Assert.False(Verify(actual,native[4] with {ProcurementId=999L},bSession));
        Assert.False(Verify(actual,native[4] with {Quantity=V(9d)},bSession));
        Assert.False(Verify(actual with {Identity=actual.Identity with {Locked=true}},native[4],bSession));
        var inverse=b.CreateInverse(bSession,Confirm(b),Guid.NewGuid());
        Assert.False(inverse.PrepareScope(inverse.Intent).ConflictsWith(aUndo.PrepareScope(aUndo.Intent)));
        Assert.True(SqlLinkedFinancialGraph.Same(parent.Graph,
            actual.Graph.ProjectCell(inverse.Intent.Changes.Single(c=>c.Target==P(4,field)))));
    }

    [Fact]
    public void LiteralSaleHistoryAdvancesOnlyCurrentSelectedRootAndRefusesUnprovedCuts()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        foreach(var id in operands.Keys.ToArray())operands[id]=operands[id] with {Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var first=series.Prepare(basis,3,"price","18",Guid.NewGuid(),session);
        var second=series.Prepare(basis,4,"purchase_price","9",Guid.NewGuid(),session,first,Confirm(first));
        var writes=new[]{(first,Receipt(first)),(second,Receipt(second))};
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>
        {
            [3]=Operand(epoch,3,sale:18) with {Quantity=V(8d)},
            [4]=Operand(epoch,4,plan:9) with {Quantity=V(8d)}
        };
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,r.ClientSessionId,epoch,r.RequestFingerprint,version);
        var initial=new SqlWriteFeedCursor(epoch,10,1,7);var floor=new SqlWriteFeedCursor(epoch,12,1,7);
        var page=new SqlWriteFeedPage(floor,[Event(writes[0].Item2,11),Event(writes[1].Item2,12)]);
        var current=SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,changed,session,initial,page,floor,()=>true,_=>true)!;
        var retained=series.AdvanceOwn(current,writes,changed,session)!;
        var inverse=first.CreateInverse(session,Confirm(first),Guid.NewGuid());var receipt=Receipt(inverse);
        var end=new SqlWriteFeedCursor(epoch,13,1,7);var ev=Event(receipt,13);
        var historyPage=new SqlWriteFeedPage(end,[ev]);
        var native=operands[3];
        int termReads=0,rangeReads=0;
        SqlFinancialGraphOriginal? Read(SqlMaterialMarkupOriginal actual,SqlWriteFeedPage cut,
            bool terms=true,bool ranges=true,SqlFinancialGraphOriginal? displayed=null,Guid? owner=null,
            SqlWriteFeedCursor? cursor=null)=>
            SqlFinancialGraphCommand.AfterOwnFinancialSelectedHistory(displayed??current,inverse,receipt,actual,
                owner??session,floor,cut,cursor??end,()=>{termReads++;return terms;},
                r=>{rangeReads++;return ranges&&r.SequenceEqual(new[]{(3L,(long?)503L)});});
        Assert.NotNull(inverse.OwnFinancialSaleHistoryValue(receipt,session));
        Assert.Null(first.OwnFinancialSaleHistoryValue(Receipt(first),session));
        Assert.Null(inverse.OwnFinancialPlanHistoryValue(receipt,session));
        Assert.Null(inverse.OwnFinancialWorkHistoryValue(receipt,session));
        var planInverse=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.Null(planInverse.OwnFinancialSaleHistoryValue(Receipt(planInverse),session));
        var generated=new SqlWriteReceipt(inverse.Intent,receipt.Changes){GeneratedIdentity=[1]};
        Assert.Null(inverse.OwnFinancialSaleHistoryValue(generated,session));
        var wrongSession=Guid.NewGuid();
        Assert.Null(inverse.OwnFinancialSaleHistoryValue(receipt,wrongSession));
        var terminal=Read(native,historyPage);Assert.NotNull(terminal);
        Assert.Equal(1,termReads);Assert.Equal(1,rangeReads);
        Assert.Equal(V(12d),terminal.Graph.Cells[P(3,"price")]);
        Assert.Equal(V(9d),terminal.Graph.Cells[P(4,"purchase_price")]);
        Assert.Equal(V(Raw),terminal.Graph.Cells[P(3,"formulas")]);
        Assert.False(SqlLinkedFinancialGraph.Same(inverse.ExpectedGraph,terminal.Graph));
        var next=retained.AdvanceOwnSelectedHistory(current,terminal,inverse,receipt,native,session,floor,historyPage,end);
        Assert.NotNull(next);Assert.Same(retained.Operands[4],next.Operands[4]);Assert.Same(retained.Operands[5],next.Operands[5]);
        Assert.True(next.CanReserve(terminal,3,"price"));
        Assert.Null(Read(native,historyPage,terms:false));
        Assert.Null(Read(native,historyPage,ranges:false));
        Assert.Null(Read(native,historyPage,displayed:basis));
        Assert.Null(Read(native,historyPage,displayed:current with {Identity=current.Identity with {Locked=true}}));
        Assert.Null(Read(native,historyPage,displayed:current with {FixtureNonce=Guid.NewGuid().ToString("N")}));
        Assert.Null(Read(native,historyPage,owner:wrongSession));
        Assert.Null(Read(native,new(end,[ev],silentJournalEntries:true)));
        Assert.Null(Read(native,new(end,[Event(writes[1].Item2,12),ev])));
        var peer=retained.Prepare(current,5,"price","19",Guid.NewGuid(),wrongSession);
        var peerEnd=new SqlWriteFeedCursor(epoch,14,1,7);
        Assert.Null(Read(native,new(peerEnd,[Event(Receipt(peer),13),Event(receipt,14)]),cursor:peerEnd));
        Assert.Null(Read(native,historyPage,cursor:peerEnd));
        Assert.Null(Read(native with {ProcurementId=null},historyPage));
        Assert.Null(Read(native with {ProcurementId=999L},historyPage));
        Assert.Null(Read(native with {Fact=V(0d)},historyPage));
        Assert.Null(Read(native with {Quantity=V(10d)},historyPage));
        Assert.Null(Read(Operand(epoch,3,sale:1) with {Quantity=V(8d)},historyPage));
        Assert.Null(Read(Operand(epoch,3,plan:1) with {Quantity=V(8d)},historyPage));
        Assert.Null(Read(Operand(epoch,3,formulas:"{}") with {Quantity=V(8d)},historyPage));
        Assert.Null(Read(Operand(epoch,3,formulas:"{\"price\":\"=2*6\"}") with {Quantity=V(8d)},historyPage));
        Assert.Null(retained.AdvanceOwnSelectedHistory(current,terminal with {Graph=inverse.ExpectedGraph},
            inverse,receipt,native,session,floor,historyPage,end));
        Assert.Null(retained.AdvanceOwnSelectedHistory(current,terminal,inverse,receipt,native with {ProcurementId=null},
            session,floor,historyPage,end));
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());var redReceipt=Receipt(redo);
        var redEnd=new SqlWriteFeedCursor(epoch,14,1,7);var redPage=new SqlWriteFeedPage(redEnd,[Event(redReceipt,14)]);
        var restored=SqlFinancialGraphCommand.AfterOwnFinancialSelectedHistory(terminal,redo,redReceipt,changed[3],
            session,end,redPage,redEnd,()=>true,_=>true);
        Assert.NotNull(restored);Assert.True(SqlLinkedFinancialGraph.Same(current.Graph,restored.Graph));
        Assert.NotNull(next.AdvanceOwnSelectedHistory(terminal,restored,redo,redReceipt,changed[3],session,end,redPage,redEnd));
    }


    [Fact]
    public void SelectedLiteralSaleHistoryRebasesOnlyAnExactIndependentMaterialsSibling()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        var openingCells=basis.Graph.Cells.ToDictionary();
        foreach(var id in operands.Keys.ToArray())
        {
            // Mirror the real singleton's native optional quantities and both
            // planning fields, distinguishing SQL NULL from missing operand.
            openingCells[P(id,"work_cost")]=V(500d);openingCells[P(id,"work_sell")]=V(null);
            operands[id]=operands[id] with {Quantity=V(8d),WorkCost=V(500d),WorkSell=V(null)};
        }
        basis=basis with {Graph=new(10,openingCells)};
        var initialTab=basis with {EstimateCells=false,Graph=new(10,basis.Graph.Cells.ToDictionary())};
        var initialTabSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(initialTab,operands,materialsSale:true)!;
        var forward=initialTabSeries.Prepare(initialTab,3,"price","18",Guid.NewGuid(),session);
        var write=Receipt(forward);
        var before=new SqlWriteFeedCursor(epoch,10,1,7);var floor=new SqlWriteFeedCursor(epoch,11,1,7);
        SqlWriteNotification Event(SqlWriteReceipt receipt,long version)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(receipt,epoch),receipt.OperationId,receipt.ClientSessionId,epoch,receipt.RequestFingerprint,version);
        var native=operands[3];
        var changed=Operand(epoch,3,sale:18) with {Quantity=V(8d),WorkCost=V(500d),WorkSell=V(null)};
        var parent=SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,[(forward,write)],
            new Dictionary<long,SqlMaterialMarkupOriginal>{{3,changed}},session,before,new(floor,[Event(write,11)]),floor,
            ()=>true,_=>true)!;
        Assert.NotNull(parent);
        // Actual Materials performs an independent, complete native tab read
        // after its forward parent ACK. Same values are NOT the same edge.
        var tab=parent with {EstimateCells=false,Graph=new(10,parent.Graph.Cells.ToDictionary())};
        var tabOperands=operands.ToDictionary(p=>p.Key,p=>p.Value);
        tabOperands[3]=changed;
        var mounted=SqlFinancialGraphCommand.FinancialRootSeries.Capture(tab,tabOperands,materialsSale:true)!;
        var inverse=forward.CreateInverse(session,Confirm(forward),Guid.NewGuid());var receipt=Receipt(inverse);
        var end=new SqlWriteFeedCursor(epoch,12,1,7);var ev=Event(receipt,12);
        var history=new SqlWriteFeedPage(end,[ev]);
        var parentTerminal=SqlFinancialGraphCommand.AfterOwnFinancialSelectedHistory(parent,inverse,receipt,native,
            session,floor,history,end,()=>true,_=>true)!;
        Assert.NotNull(parentTerminal);
        var terminal=tab with {Graph=parentTerminal.Graph};
        var delta=inverse.Intent.Changes.Single(c=>c.Target==P(3,"price"));
        Assert.NotSame(parent.Graph,tab.Graph);Assert.True(SqlLinkedFinancialGraph.Same(parent.Graph,tab.Graph));
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChange(parent.Graph,parentTerminal.Graph,delta));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(tab.Graph,terminal.Graph,delta));
        Assert.Null(mounted.AdvanceOwnSelectedHistory(parent,terminal,inverse,receipt,native,session,floor,history,end));

        SqlFinancialGraphCommand.FinancialRootSeries? Advance(SqlFinancialGraphCommand.FinancialRootSeries series,
            SqlFinancialGraphOriginal target,SqlMaterialMarkupOriginal observed,SqlWriteReceipt? actualReceipt=null,
            Guid? actualSession=null,SqlWriteFeedPage? page=null)
            =>series.AdvanceOwnSelectedHistory(parent,target,inverse,actualReceipt??receipt,observed,
                actualSession??session,floor,page??history,end,allowIndependentLiteralSaleSibling:true);
        var retained=Advance(mounted,terminal,native);
        Assert.NotNull(retained);
        Assert.True(retained.CanReserve(terminal,3,"price"));
        Assert.Same(native,retained.Operands[3]);
        Assert.Same(tabOperands[4],retained.Operands[4]);Assert.Same(tabOperands[5],retained.Operands[5]);
        Assert.False(terminal.EstimateCells);
        Assert.Equal(V(18d),mounted.Operands[3].Sale.Price);
        Assert.Equal(V(12d),retained.Operands[3].Sale.Price);
        Assert.Equal(V(Raw),retained.Operands[3].Sale.Formulas);

        // Equality of the selected scalar is insufficient: require the actual
        // exact parent overlay, every unrelated graph cell and native role.
        var staleCells=tab.Graph.Cells.ToDictionary();staleCells[P(4,"price")]=V(13d);
        var stale=tab with {Graph=new(10,staleCells)};
        var staleOperands=tabOperands.ToDictionary(p=>p.Key,p=>p.Value);
        staleOperands[4]=Operand(epoch,4,sale:13) with {Quantity=V(8d),WorkCost=V(500d),WorkSell=V(null)};
        var staleSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(stale,staleOperands,materialsSale:true)!;
        Assert.Null(Advance(staleSeries,stale with {Graph=terminal.Graph},native));
        Assert.Null(Advance(mounted,terminal with {Graph=new(10,terminal.Graph.Cells.ToDictionary())},native));
        Assert.Null(Advance(mounted,terminal with {Graph=terminal.Graph.ProjectCell(new(P(4,"price"),V(12d),V(13d)))},native));
        Assert.Null(Advance(mounted,terminal,native,actualReceipt:write));
        Assert.Null(Advance(mounted,terminal,native,actualSession:Guid.NewGuid()));
        Assert.Null(Advance(mounted,terminal,native,page:new(end,[ev],silentJournalEntries:true)));
        Assert.Null(Advance(mounted,terminal,native with {ProcurementId=null}));
        Assert.Null(Advance(mounted,terminal,native with {ProcurementId=999L}));
        Assert.Null(Advance(mounted,terminal,native with {Fact=V(0d)}));
        Assert.Null(Advance(mounted,terminal,native with {Quantity=V(9d)}));
        var notTab=tab with {EstimateCells=true};
        var estimateSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(notTab,tabOperands)!;
        Assert.Null(Advance(estimateSeries,notTab with {Graph=terminal.Graph},native));

        // Even if each stored role has an existing billed fact, the new
        // opt-in is the NULL-fact literal singleton only.
        var billedOperands=tabOperands.ToDictionary(p=>p.Key,p=>p.Value);
        billedOperands[3]=changed with {Fact=V(0d)};
        var billed=SqlFinancialGraphCommand.FinancialRootSeries.Capture(tab,billedOperands,materialsSale:true)!;
        Assert.True(billed.CanReserve(tab,3,"price"));
        Assert.Null(Advance(billed,terminal,native with {Fact=V(0d)}));

        // The inverse of the actual inverse can still advance the retained
        // roles on the common authoritative graph; no second tab SQL read.
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());var redReceipt=Receipt(redo);
        var redEnd=new SqlWriteFeedCursor(epoch,13,1,7);var redPage=new SqlWriteFeedPage(redEnd,[Event(redReceipt,13)]);
        var redParent=SqlFinancialGraphCommand.AfterOwnFinancialSelectedHistory(parentTerminal,redo,redReceipt,changed,
            session,end,redPage,redEnd,()=>true,_=>true)!;
        Assert.NotNull(redParent);
        var restored=retained.AdvanceOwnSelectedHistory(parentTerminal,terminal with {Graph=redParent.Graph},
            redo,redReceipt,changed,session,end,redPage,redEnd,allowIndependentLiteralSaleSibling:true);
        Assert.NotNull(restored);
        Assert.Same(tabOperands[4],restored.Operands[4]);
        Assert.Equal(V(18d),restored.Operands[3].Sale.Price);
    }

    [Fact]
    public void ConfirmedParentAndWarmTargetShareOneTerminalGraphOnlyWhenBothOldNativeBasesAgree()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        var source=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var session=Guid.NewGuid();
        var first=source.Prepare(basis,3,"price","18",Guid.NewGuid(),session);
        var second=source.Prepare(basis,4,"purchase_price","9",Guid.NewGuid(),session,first,Confirm(first));
        var writes=new[]{(first,Receipt(first)),(second,Receipt(second))};
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>
        {
            [3]=Operand(epoch,3,sale:18),[4]=Operand(epoch,4,plan:9)
        };
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,12,1,7);
        var events=writes.Select((w,i)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(w.Item2,epoch),w.Item2.OperationId,session,epoch,w.Item2.RequestFingerprint,11+i)).ToArray();
        var terminal=SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,changed,session,floor,new(end,events),end,
            ()=>true,roots=>roots.SequenceEqual(new[]{(3L,(long?)503L),(4L,(long?)504L)}));
        Assert.NotNull(terminal);

        // A warm sibling may have its own immutable graph and native
        // operands, not the same object instance or an estimate write role.
        var tab=basis with {EstimateCells=false,Graph=new(10,basis.Graph.Cells.ToDictionary())};
        var tabOperands=operands.Keys.ToDictionary(id=>id,id=>Operand(epoch,id));
        Assert.NotSame(basis.Graph,tab.Graph);Assert.NotSame(operands[3],tabOperands[3]);
        var warm=SqlFinancialGraphCommand.FinancialRootSeries.Capture(tab,tabOperands)!;
        var tabTerminal=tab with {Graph=terminal.Graph};
        var retained=warm.AdvanceOwn(tabTerminal,writes,changed,session);
        Assert.NotNull(retained);
        Assert.Equal(V(18d),retained.Operands[3].Sale.Price);
        Assert.Equal(V(9d),retained.Operands[4].Plan.Price);
        Assert.Equal(V(12d),warm.Operands[3].Sale.Price);
        Assert.Equal(V(4d),warm.Operands[4].Plan.Price);
        Assert.Same(tabOperands[5],retained.Operands[5]);
        Assert.True(retained.CanReserve(tabTerminal,5,"price"));
        Assert.Null(warm.AdvanceOwn(tabTerminal,[writes[1]],changed,session));
        Assert.Null(warm.AdvanceOwn(tabTerminal,writes.Reverse().ToArray(),changed,session));
        Assert.Null(warm.AdvanceOwn(tabTerminal,writes,changed,Guid.NewGuid()));

        // Matching affected scalar values are NOT enough: a foreign change
        // to an untouched graph cell or the selected native procurement
        // original must withhold the retained target's next cursor.
        var foreignCells=tab.Graph.Cells.ToDictionary();foreignCells[P(5,"price")]=V(13d);
        var foreignTab=tab with {Graph=new(10,foreignCells)};
        var foreignOperands=new Dictionary<long,SqlMaterialMarkupOriginal>(tabOperands){[5]=Operand(epoch,5,sale:13)};
        var foreign=SqlFinancialGraphCommand.FinancialRootSeries.Capture(foreignTab,foreignOperands)!;
        Assert.Null(foreign.AdvanceOwn(foreignTab with {Graph=terminal.Graph},writes,changed,session));
        var differentProc=new Dictionary<long,SqlMaterialMarkupOriginal>(tabOperands){[4]=Operand(epoch,4,procurement:999)};
        var wrongProc=SqlFinancialGraphCommand.FinancialRootSeries.Capture(tab,differentProc)!;
        Assert.Null(wrongProc.AdvanceOwn(tabTerminal,writes,changed,session));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CostOriginNativeFifoCanOnlyAdvanceAnExactIndependentParentGraph(bool absent)
    {
        // This is a core receipt/projection proof, not a UI navigation admission.
        // The source cost tab retains its series and the parent separately
        // captures its own immutable raw values at the same checkpoint.
        var (parent,seed)=Basis();var epoch=parent.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        const string literalMap="{}";
        var cells=parent.Graph.Cells.ToDictionary();
        foreach(var id in new[]{3L,4L})cells[P(id,"formulas")]=V(literalMap);
        parent=parent with {Graph=new(10,cells),IndependentCompanyQuantities=absent?new HashSet<long>{3L,4L}:null};
        var cost=parent with {EstimateCells=false,Graph=new(10,cells.ToDictionary())};
        Dictionary<long,SqlMaterialMarkupOriginal> Operands()=>seed.Keys.ToDictionary(id=>id,id=>
            id is 3L or 4L ? Operand(epoch,id,formulas:literalMap) with
                {Quantity=V(8d),ProcurementId=absent?null:id+500} : Operand(epoch,id));
        var sourceOperands=Operands();var parentOperands=Operands();
        var source=SqlFinancialGraphCommand.FinancialRootSeries.Capture(cost,sourceOperands)!;
        var target=SqlFinancialGraphCommand.FinancialRootSeries.Capture(parent,parentOperands)!;
        Assert.NotSame(cost.Graph,parent.Graph);Assert.NotSame(sourceOperands[3],parentOperands[3]);
        Assert.True(SqlFinancialGraphCommand.SameFinancialRootOperands(sourceOperands[3],parentOperands[3]));
        Assert.True(SqlFinancialGraphCommand.SameFinancialRootOperands(sourceOperands[4],parentOperands[4]));
        Assert.True(source.TryProject(cost,3,"qty","9",null,out var a));
        Assert.True(source.TryProject(cost,4,"price","18",null,out var b));
        Assert.True(target.TryProject(parent,4,"price","18",null,out var foreignTicket));
        Assert.False(source.OwnsReservation(cost,foreignTicket!,null)); // do not loan a target seal to the writer
        Assert.Equal(a!.Before.Sale.Formulas,a.After.Sale.Formulas);
        var first=source.Prepare(cost,a,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>source.Prepare(cost,b!,Guid.NewGuid(),session,first,
            new(SqlWriteExecutionState.Unconfirmed)));
        var second=source.Prepare(cost,b!,Guid.NewGuid(),session,first,Confirm(first));
        Assert.False(first.PrepareScope(first.Intent).ConflictsWith(second.PrepareScope(second.Intent)));
        var writes=new[]{(first,Receipt(first)),(second,Receipt(second))};
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,12,1,7);
        var events=writes.Select((w,i)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(w.Item2,epoch),
            w.Item2.OperationId,session,epoch,w.Item2.RequestFingerprint,11+i)).ToArray();
        var page=new SqlWriteFeedPage(end,events);
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=a.After,[4]=b!.After};
        int nativeReads=0;
        bool Native(IReadOnlyList<(long Position,long? Procurement)> roots)
        {
            nativeReads++;
            return roots.SequenceEqual(new[]{(3L,absent?(long?)null:503L),(4L,absent?(long?)null:504L)});
        }
        SqlFinancialGraphOriginal? Read(SqlFinancialGraphOriginal displayed,SqlWriteFeedPage window,Guid owner,bool terms=true)=>
            SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(displayed,writes,changed,owner,floor,window,end,()=>terms,Native);
        var terminal=Read(parent,page,session);Assert.NotNull(terminal);Assert.Equal(1,nativeReads);
        Assert.True(terminal.EstimateCells);Assert.Same(second.ExpectedGraph,terminal.Graph);
        var retained=target.AdvanceOwn(terminal,writes,changed,session);Assert.NotNull(retained);
        Assert.Equal(V(9d),retained.Operands[3].Quantity);Assert.Equal(V(18d),retained.Operands[4].Sale.Price);
        Assert.Equal(V(8d),target.Operands[3].Quantity);Assert.Equal(V(12d),target.Operands[4].Sale.Price);
        Assert.Same(parentOperands[5],retained.Operands[5]);
        Assert.Null(Read(parent,new(end,events.Reverse()),session));
        Assert.Null(Read(parent,new(end,events,silentJournalEntries:true),session));
        Assert.Null(Read(parent,page,Guid.NewGuid()));Assert.Null(Read(parent,page,session,terms:false));
        var stale=parent.Graph.Cells.ToDictionary();stale[P(5,"price")]=V(13d);
        Assert.Null(Read(parent with {Graph=new(10,stale)},page,session)); // unrelated peer native graph
        changed[3]=a.After with {ProcurementId=999L};Assert.Null(Read(parent,page,session));
        changed[3]=a.After with {Fact=V(0d)};Assert.Null(Read(parent,page,session)); // zero fact is not SQL NULL
        changed[3]=a.After;
        var inverseB=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(first.ExpectedGraph,inverseB.ExpectedGraph));
        Assert.Equal(V(9d),inverseB.ExpectedGraph.Cells[P(3,"qty")]);
        var inverseA=first.CreateInverse(session,Confirm(first),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(cost.Graph,inverseA.ExpectedGraph));
        Assert.Equal(V(8d),inverseA.ExpectedGraph.Cells[P(3,"qty")]);
    }

    [Fact]
    public void ActualFormulaKeyOrFactOrInboundLinkDoesNotGetLiteralCapability()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        var cells=basis.Graph.Cells.ToDictionary();
        const string saleFormula="{\"price\":\"=2*6\",\"qty\":\"=2*4\"}";
        cells[P(3,"formulas")]=V(saleFormula);operands[3]=Operand(epoch,3,formulas:saleFormula);
        operands[4]=Operand(epoch,4,fact:2);
        cells[P(9,"parent_id")]=V(5L);
        basis=basis with {Graph=new(10,cells)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands);
        Assert.NotNull(series);
        Assert.False(series.CanReserve(basis,3,"price"));
        Assert.True(series.CanReserve(basis,3,"purchase_price"));
        Assert.False(series.CanReserve(basis,4,"purchase_price"));
        Assert.False(series.CanReserve(basis,5,"price"));
        Assert.Null(SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis with {Identity=basis.Identity with {Locked=true}},operands));
        Assert.Null(SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis with {Identity=basis.Identity with {CompanyId=null}},operands));
    }

    [Fact]
    public void AbsentProcurementIsAnExactRootInTheSameNativeFifoAndUndo()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        operands[3]=operands[3] with {ProcurementId=null,Quantity=V(8d)};
        operands[4]=operands[4] with {Quantity=V(8d)};
        operands[5]=operands[5] with {ProcurementId=null,Quantity=V(8d)};
        // A NULL operand alone is not proof of an independent absent range.
        basis=basis with {IndependentCompanyQuantities=new HashSet<long>{3L}};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.True(series.CanReserve(basis,3,"qty"));
        Assert.True(series.CanReserve(basis,3,"price"));
        Assert.True(series.CanReserve(basis,3,"purchase_price"));
        Assert.False(series.CanReserve(basis,5,"price"));
        Assert.False(series.MatchesNoteNative(basis,3,CompanyNote(basis,3))); // no unrelated text expansion
        Assert.True(series.TryProject(basis,3,"price","18",null,out var a));
        Assert.True(series.TryProject(basis,4,"qty","9",null,out var b)); // reserved before A has any receipt
        var first=series.Prepare(basis,a!,Guid.NewGuid(),session);
        var second=series.Prepare(basis,b!,Guid.NewGuid(),session,first,Confirm(first));
        Assert.Equal(V(null),first.Intent.Expectations.Single(e=>e.Target==P(3,"financial_root_procurement_id")).Expected);
        Assert.DoesNotContain(first.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Procurement);
        var scope=first.PrepareScope(first.Intent);
        Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,3,SqlWriteScopeRole.Membership) && r.Mode==SqlWriteLockMode.Shared);
        Assert.True(scope.ConflictsWith(new SqlWriteScopePlan([new(new(SqlWriteEntity.Position,3,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)])));
        Assert.False(scope.ConflictsWith(second.PrepareScope(second.Intent)));

        var writes=new[]{(first,Receipt(first)),(second,Receipt(second))};
        var end=new SqlWriteFeedCursor(epoch,12,1,7);var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(end,writes.Select((w,i)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(w.Item2,epoch),w.Item2.OperationId,session,epoch,w.Item2.RequestFingerprint,11+i)));
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>{{3,a!.After},{4,b!.After}};
        bool Native(IReadOnlyList<(long Position,long? Procurement)> roots,bool appeared=false,bool fact=false)
        {
            Assert.Equal(new[]{(3L,(long?)null),(4L,(long?)504L)},roots);
            var targets=roots.ToDictionary(r=>r.Position,r=>new SqlFinancialGraphCommand.SummaryPlanClearTarget(
                new(r.Position,22L,"root"+r.Position,"m"),r.Procurement));
            // Same actual decoder as the SQL guard, with absence NULL, not 0.
            using var reader=ScriptedReader.Of((["id","extra","catalog","proc","fact","supplier","source","name"],
                new object?[][]{[3L,"{}",null,appeared?999L:null,fact?0d:null,null,null,null],
                    [4L,"{}",null,504L,null,null,"manual",null]}));
            return SqlFinancialGraphCommand.DecodeExactIndependentCompanyRows(reader,[3L,4L],planFacts:targets);
        }
        SqlFinancialGraphOriginal? Read(bool appeared=false,bool fact=false) =>
            SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,changed,session,floor,page,end,()=>true,
                roots=>Native(roots,appeared,fact));
        var terminal=Read();Assert.NotNull(terminal);
        Assert.Null(Read(appeared:true));Assert.Null(Read(fact:true));
        var next=series.AdvanceOwn(terminal,writes,changed,session);Assert.NotNull(next);
        Assert.Null(next.Operands[3].ProcurementId);
        Assert.Equal(V(18d),next.Operands[3].Sale.Price);
        Assert.True(next.CanReserve(terminal,3,"qty"));
        changed[3]=a.After with {ProcurementId=999L};Assert.Null(Read());
        changed[3]=a.After;

        var inverse=first.CreateInverse(session,Confirm(first),Guid.NewGuid());
        Assert.True(inverse.IsAddressedFinancialRoot);
        // Existing absent-procurement writer/Undo remains legal, but cannot
        // enter the narrower retained-positive-procurement history reader.
        Assert.Null(inverse.OwnFinancialSaleHistoryValue(Receipt(inverse),session));
        Assert.Null(inverse.OwnFinancialSelectedHistoryValue(Receipt(inverse),session));
        var latest=new Dictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>{{3L,(inverse,Receipt(inverse))}};
        var observed=basis with {Graph=terminal.Graph.ProjectCells(inverse.Intent.Changes)};
        Assert.True(SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(observed,operands,latest,session,
            roots=>roots.SequenceEqual(new[]{(3L,(long?)null)})));
        Assert.Equal(V(9d),observed.Graph.Cells[P(4,"qty")]);
        Assert.Equal(V(12d),observed.Graph.Cells[P(3,"price")]);
        var absentSql=SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,exactPosition:true);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.procurement pr WITH(HOLDLOCK) WHERE pr.position_id=p.id)",absentSql);
        Assert.DoesNotContain("@retainedRootPlan",absentSql);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnLegacyCompanyScalarSparseRetainsOnlyUntouchedPreparedRoots(bool capturedTouched)
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        var cells=basis.Graph.Cells.ToDictionary();cells[P(3,"formulas")]=V("{}");
        // Unlike the point-only addressed fixtures, the old complete price
        // writer plans the native owner/stage graph, even with no stages.
        cells[new(SqlWriteEntity.Contract,10,"object_id")]=V(19L);
        cells[new(SqlWriteEntity.Contract,10,"locked")]=V(false);
        basis=basis with {Graph=new(10,cells),IndependentCompanyQuantities=new HashSet<long>{3L,4L}};
        operands[3]=Operand(epoch,3,formulas:"{}") with {ProcurementId=null,Quantity=V(8d)};
        operands[4]=operands[4] with {ProcurementId=null,Quantity=V(8d)};
        operands[5]=operands[5] with {Quantity=V(8d)};
        if(!capturedTouched)operands.Remove(3); // old scalar is still supported; optional typed operand was incomplete
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.Equal(capturedTouched,series.CanReserve(basis,3,"price"));
        var legacy=SqlFinancialGraphCommand.CreateCells(basis,"price",new Dictionary<long,string>{{3,"21"}},Guid.NewGuid(),session);
        Assert.False(legacy.IsAddressedFinancialRoot);
        var receipt=Receipt(legacy);Assert.NotNull(legacy.OwnLiteralCompanySale(receipt,session));
        SqlWriteFeedPage Page(SqlWriteReceipt own,long version,bool silent=false)=>new(new(epoch,version,1,7),
            [SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(own,epoch),own.OperationId,session,epoch,own.RequestFingerprint,version)],
            silentJournalEntries:silent);
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var page=Page(receipt,11);
        SqlFinancialGraphOriginal Read(SqlFinancialGraphCommand command,SqlWriteReceipt own,SqlFinancialGraphOriginal prior,SqlWriteFeedCursor before,SqlWriteFeedPage window)
        {
            var row=new SqlEstimateIdentityOriginal.Row(3,22,null,null,false,V("root3"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
            var native=new SqlEstimateIdentityOriginal(prior.FixtureNonce,prior.Identity,[row]){EstimateCells=true};
            int rootReads=0,termReads=0;
            var result=command.AfterOwnCompanyQuantity(prior,native,before,window,own,session,
                id=>{Assert.Equal(3L,id);rootReads++;return true;},()=>{termReads++;return true;},command.ExpectedGraph.Cells[P(3,"price")]);
            Assert.Equal(1,rootReads);Assert.Equal(1,termReads);Assert.NotNull(result);
            return result!;
        }
        var terminal=Read(legacy,receipt,basis,floor,page);
        Assert.Same(legacy.ExpectedGraph,terminal.Graph);
        var retained=series.RetainAfterOwnScalar(basis,terminal,legacy,receipt,session,floor,page,page.Cursor);
        Assert.NotNull(retained);
        Assert.Equal(2,retained.Operands.Count);
        if(!capturedTouched)Assert.Same(series.Operands,retained.Operands); // zero extra operand copies
        Assert.False(retained.CanReserve(terminal,3,"price"));
        Assert.False(retained.CanReserve(basis,4,"qty")); // old exact owner cannot use the new series
        Assert.Same(operands[4],retained.Operands[4]);Assert.Same(operands[5],retained.Operands[5]);
        Assert.Equal(V(Raw),retained.Operands[4].Plan.Formulas);Assert.Null(retained.Operands[4].ProcurementId);
        Assert.Equal(505L,retained.Operands[5].ProcurementId);
        Assert.Equal(V(21d),terminal.Graph.Cells[P(3,"price")]);
        Assert.Equal(V(12d),basis.Graph.Cells[P(3,"price")]);

        // The next two independent roots can reserve before either ACK, then
        // use the actual shared native FIFO writer and its own exact inverse.
        Assert.True(retained.TryProject(terminal,4,"qty","9",null,out var a));
        Assert.True(retained.TryProject(terminal,5,"price","18",null,out var b));
        var first=retained.Prepare(terminal,a!,Guid.NewGuid(),session);
        var second=retained.Prepare(terminal,b!,Guid.NewGuid(),session,first,Confirm(first));
        Assert.True(first.IsAddressedFinancialRoot&&second.IsAddressedFinancialRoot);
        Assert.False(first.PrepareScope(first.Intent).ConflictsWith(second.PrepareScope(second.Intent)));
        Assert.Equal(V(21d),second.ExpectedGraph.Cells[P(3,"price")]);
        Assert.Equal(V(9d),second.ExpectedGraph.Cells[P(4,"qty")]);
        var undo=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.Equal(V(21d),undo.ExpectedGraph.Cells[P(3,"price")]);
        Assert.Equal(V(9d),undo.ExpectedGraph.Cells[P(4,"qty")]);
        Assert.Equal(V(12d),undo.ExpectedGraph.Cells[P(5,"price")]);

        // The original legacy Undo itself is also a proved one-scalar ACK; it
        // does not recapture or fabricate the previously dropped operand.
        var legacyUndo=legacy.CreateInverse(session,Confirm(legacy),Guid.NewGuid());var ownUndo=Receipt(legacyUndo);
        var undoPage=Page(ownUndo,12);var restored=Read(legacyUndo,ownUndo,terminal,page.Cursor,undoPage);
        var afterUndo=retained.RetainAfterOwnScalar(terminal,restored,legacyUndo,ownUndo,session,page.Cursor,undoPage,undoPage.Cursor);
        Assert.NotNull(afterUndo);Assert.Same(retained.Operands,afterUndo.Operands);
        Assert.Equal(V(12d),restored.Graph.Cells[P(3,"price")]);

        Assert.Null(series.RetainAfterOwnScalar(basis with {},terminal,legacy,receipt,session,floor,page,page.Cursor));
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal,legacy,receipt,Guid.NewGuid(),floor,page,page.Cursor));
        var silent=Page(receipt,11,silent:true);
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal,legacy,receipt,session,floor,silent,silent.Cursor));
        var foreign=new SqlWriteFeedPage(page.Cursor,[new(Guid.NewGuid(),session,epoch,receipt.RequestFingerprint,11,page.Notifications[0].Targets.ToArray())]);
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal,legacy,receipt,session,floor,foreign,foreign.Cursor));
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal,legacy,receipt,session,floor,page,new(epoch,11,1,7)));
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal with {FixtureNonce=Guid.NewGuid().ToString("N")},legacy,receipt,session,floor,page,page.Cursor));
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal with {Identity=terminal.Identity with {Locked=true}},legacy,receipt,session,floor,page,page.Cursor));
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal with {Graph=new(10,terminal.Graph.Cells.ToDictionary())},legacy,receipt,session,floor,page,page.Cursor));
        Assert.Null(series.RetainAfterOwnScalar(basis,terminal with {IndependentCompanyQuantities=new HashSet<long>{3L,4L}},legacy,receipt,session,floor,page,page.Cursor));
        if(capturedTouched)
        {
            var last=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,new Dictionary<long,SqlMaterialMarkupOriginal>{{3,operands[3]}})!;
            Assert.Null(last.RetainAfterOwnScalar(basis,terminal,legacy,receipt,session,floor,page,page.Cursor));
        }
    }

    [Theory]
    [InlineData("9",9d,2)]
    [InlineData("8",8d,1)]
    public void MixedQtyOwnsExactRawPairAndPreservesOtherRootAndUnrelatedLogicalKeys(
        string input,double value,int changedCount)
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        operands[3]=operands[3] with {Quantity=V(8d)};
        operands[4]=operands[4] with {Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.False(series.CanReserve(basis,5,"qty")); // uncaptured native qty, not SQL NULL
        Assert.True(series.CanReserve(basis,3,"qty"));
        Assert.False(series.TryLiteral(basis,3,"qty","2*4",out _));
        Assert.True(series.TryLiteral(basis,3,"qty",input,out var predicted));
        var session=Guid.NewGuid();
        var sale=series.Prepare(basis,4,"price","18",Guid.NewGuid(),session);
        var qty=series.Prepare(basis,3,"qty",input,Guid.NewGuid(),session,sale,Confirm(sale));
        Assert.True(qty.IsAddressedFinancialRoot);
        Assert.True(series.OwnsCommand(qty,basis,3,"qty"));
        Assert.True(series.OwnsReceipt(qty,Receipt(qty),session));
        Assert.Equal(predicted!.Desired,qty.OwnFinancialRootValue(Receipt(qty),session)!.After);
        Assert.Equal(V(value),qty.ExpectedGraph.Cells[P(3,"qty")]);
        var patched=qty.ExpectedGraph.Cells[P(3,"formulas")];
        Assert.Equal(V(null),SqlFormulaKeyEvidence.Read(patched,"qty"));
        Assert.Equal(SqlFormulaKeyEvidence.Read(V(Raw),"work_price"),SqlFormulaKeyEvidence.Read(patched,"work_price"));
        Assert.Equal(V(18d),qty.ExpectedGraph.Cells[P(4,"price")]);
        Assert.Equal(changedCount,SqlLinkedFinancialGraph.Changes(sale.ExpectedGraph,qty.ExpectedGraph).Count);
        Assert.Equal(SqlLinkedFinancialGraph.Digest(qty.ExpectedGraph),
            SqlLinkedFinancialGraph.Digest(new(10,qty.ExpectedGraph.Cells.ToDictionary())));
        Assert.Contains(qty.Intent.Expectations,e=>e.Target==P(3,"catalog_item_id") && e.Expected.Value is null);
        Assert.Contains(qty.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,503,"cost_price") && e.Expected.Value is null);
        Assert.DoesNotContain(qty.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.False(sale.PrepareScope(sale.Intent).ConflictsWith(qty.PrepareScope(qty.Intent)));

        var inverse=qty.CreateInverse(session,Confirm(qty),Guid.NewGuid());
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());
        Assert.True(inverse.IsAddressedFinancialRoot && redo.IsAddressedFinancialRoot);
        Assert.True(SqlLinkedFinancialGraph.Same(sale.ExpectedGraph,inverse.ExpectedGraph));
        Assert.True(SqlLinkedFinancialGraph.Same(qty.ExpectedGraph,redo.ExpectedGraph));
        Assert.Equal(V(Raw),inverse.ExpectedGraph.Cells[P(3,"formulas")]);
        Assert.DoesNotContain(inverse.Intent.Changes,c=>c.Target.Id==4);

        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,12,1,7);
        var writes=new[]{(sale,Receipt(sale)),(qty,Receipt(qty))};
        var receipts=writes.Select(w=>w.Item2).ToArray();
        var page=new SqlWriteFeedPage(end,receipts.Select((r,i)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,11+i)));
        Assert.False(page.ProvesCellWrites(floor,receipts,exactFifo:true)); // unchanged default policy
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>
        {
            [3]=Operand(epoch,3,formulas:(string?)patched.Value) with {Quantity=V(value)},
            [4]=Operand(epoch,4,sale:18) with {Quantity=V(8d)}
        };
        SqlFinancialGraphOriginal? Read(SqlWriteFeedPage actual)=>
            SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,changed,session,floor,actual,end,
                ()=>true,roots=>roots.SequenceEqual(new[]{(4L,(long?)504L),(3L,(long?)503L)}));
        var terminal=Read(page);Assert.NotNull(terminal);
        Assert.Same(qty.ExpectedGraph,terminal.Graph);
        var next=series.AdvanceOwn(terminal,writes,changed,session);
        Assert.NotNull(next);Assert.True(next.CanReserve(terminal,3,"qty"));
        Assert.Equal(patched,next.Operands[3].Plan.Formulas);Assert.Equal(V(value),next.Operands[3].Quantity);
        Assert.Null(Read(new(end,page.Notifications,silentJournalEntries:true)));
        changed[3]=changed[3] with {Quantity=null};
        Assert.Null(Read(page));
        changed[3]=changed[3] with {Quantity=V(value+1)};
        Assert.Null(Read(page));
        changed[3]=Operand(epoch,3) with {Quantity=V(value)};
        Assert.Null(Read(page));
    }

    [Fact]
    public void SqlNullQuantityAndRawMapRemainNativeThroughOwnReceiptAndInverse()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        var cells=basis.Graph.Cells.ToDictionary();
        cells[P(3,"qty")]=V(null);cells[P(3,"formulas")]=V(null);
        basis=basis with {Graph=new(10,cells)};
        operands[3]=Operand(epoch,3,formulas:null) with {Quantity=V(null)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.True(series.CanReserve(basis,3,"qty"));
        var session=Guid.NewGuid();
        var qty=series.Prepare(basis,3,"qty","9",Guid.NewGuid(),session);
        Assert.Equal(V(null),qty.ExpectedGraph.Cells[P(3,"formulas")]);
        Assert.Equal(V(9d),qty.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(V(null),qty.OwnFinancialRootValue(Receipt(qty),session)!.Before);
        var inverse=qty.CreateInverse(session,Confirm(qty),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,inverse.ExpectedGraph));
        Assert.Equal(V(null),inverse.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(V(null),inverse.ExpectedGraph.Cells[P(3,"formulas")]);
        Assert.Contains("pr.id,pr.cost_price,p.id,p.qty ",SqlMaterialMarkupOriginal.MaterialOperandSql(true,includeQuantity:true));
        Assert.DoesNotContain("pr.id,pr.cost_price,p.id,p.qty ",SqlMaterialMarkupOriginal.MaterialOperandSql(true));
    }


    [Fact]
    public void SameRootReservationChainsQtySalePlanAndRevertAcrossInterleavedOwnReceipt()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        operands[3]=operands[3] with {Quantity=V(8d)};operands[4]=operands[4] with {Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var session=Guid.NewGuid();
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation Preview(long id,string field,string input,
            SqlFinancialGraphCommand.FinancialRootSeries.Reservation? prior=null)
        {
            Assert.True(series.TryProject(basis,id,field,input,prior,out var result));return result;
        }
        // Every reservation is accepted before the first receipt. Only the
        // typed canonical preview is available at this stage, not SQL proof.
        var q=Preview(3,"qty","9");
        var other=Preview(4,"price","19");
        var p=Preview(3,"price","18",q);
        var plan=Preview(3,"purchase_price","9",p);
        var restorePrice=Preview(3,"price","12",plan);
        var restoreQty=Preview(3,"qty","8",restorePrice);
        Assert.Same(operands[3],q.Before);
        Assert.Same(q.After,p.Before);Assert.Same(p.After,plan.Before);
        Assert.Same(plan.After,restorePrice.Before);Assert.Same(restorePrice.After,restoreQty.Before);
        Assert.Same(p.Before.Plan,p.After.Plan); // unchanged exact native plan/bytes
        Assert.Same(plan.Before.Sale,plan.After.Sale); // unchanged exact native sale/bytes
        Assert.Same(restorePrice.Before.Plan,restorePrice.After.Plan);
        Assert.False(series.TryProject(basis,3,"qty","invalid",p,out _));
        Assert.False(series.TryProject(basis,3,"price","=2*3",p,out _));
        Assert.True(series.OwnsReservation(basis,p,q));
        Assert.False(series.OwnsReservation(basis,p,null));
        Assert.False(series.OwnsReservation(basis,p,other));
        Assert.False(series.OwnsReservation(basis with {},p,q));
        var foreign=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.False(foreign.OwnsReservation(basis,p,q));
        Assert.False(series.TryProject(basis,4,"qty","9",q,out _));
        Assert.False(series.TryProject(basis,3,"price","18",p,out _));
        Assert.False(series.TryLiteral(basis,3,"price","12",out _)); // initial value is a no-op, current projected value is not
        Assert.Equal(V(18d),restorePrice.Change.Expected);Assert.Equal(V(12d),restorePrice.Change.Desired);
        Assert.Equal(V(9d),p.Before.Quantity);
        Assert.Equal(V(null),SqlFormulaKeyEvidence.Read(p.Before.Plan.Formulas,"qty"));
        Assert.Equal(SqlFormulaKeyEvidence.Read(V(Raw),"work_price"),SqlFormulaKeyEvidence.Read(p.Before.Plan.Formulas,"work_price"));

        var first=series.Prepare(basis,q,Guid.NewGuid(),session);
        Assert.True(series.OwnsCommand(first,basis,3,"qty",q));
        Assert.True(series.FollowsConfirmedPrefix(first,[],session));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,p,Guid.NewGuid(),session));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,p,Guid.NewGuid(),session,first,
            new(SqlWriteExecutionState.Unconfirmed)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,p,first.Intent.OperationId,session,first,Confirm(first)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,p,Guid.NewGuid(),Guid.NewGuid(),first,Confirm(first)));
        var side=series.Prepare(basis,other,Guid.NewGuid(),session,first,Confirm(first));
        var wrongBranch=series.Prepare(basis,p,Guid.NewGuid(),session,first,Confirm(first));
        var sale=series.Prepare(basis,p,Guid.NewGuid(),session,side,Confirm(side));
        var prior=new[]{(first,Receipt(first)),(side,Receipt(side))};
        Assert.True(series.FollowsConfirmedPrefix(sale,prior,session));
        Assert.False(series.FollowsConfirmedPrefix(wrongBranch,prior,session));
        Assert.False(series.FollowsConfirmedPrefix(sale,prior.Reverse().ToArray(),session));
        Assert.False(series.FollowsConfirmedPrefix(sale,[(first,Receipt(first)),(side,Receipt(first))],session));
        Assert.True(first.PrepareScope(first.Intent).ConflictsWith(sale.PrepareScope(sale.Intent)));
        Assert.False(side.PrepareScope(side.Intent).ConflictsWith(sale.PrepareScope(sale.Intent)));
        Assert.Contains(sale.Intent.Expectations,e=>e.Target==P(3,"qty") && e.Expected.Equals(V(9d)));
        Assert.Contains(sale.Intent.Changes,c=>c.Target==P(3,"formulas") &&
            c.Expected.Equals(q.After.Plan.Formulas) && c.Desired.Equals(q.After.Plan.Formulas));
        Assert.Same(side.ExpectedGraph,sale.Original.Graph);
        var purchase=series.Prepare(basis,plan,Guid.NewGuid(),session,sale,Confirm(sale));
        var revert=series.Prepare(basis,restorePrice,Guid.NewGuid(),session,purchase,Confirm(purchase));
        var last=series.Prepare(basis,restoreQty,Guid.NewGuid(),session,revert,Confirm(revert));
        SqlFinancialGraphCommand[] commands=[first,side,sale,purchase,revert,last];
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation[] reservations=[q,other,p,plan,restorePrice,restoreQty];
        for(int i=0;i<commands.Length;i++)
        {
            var token=reservations[i];var post=commands[i].ExpectedGraph.Cells;var postOperand=token.After;
            Assert.Equal(postOperand.Quantity,post[P(token.Position,"qty")]);
            Assert.Equal(postOperand.Sale.Price,post[P(token.Position,"price")]);
            Assert.Equal(postOperand.Plan.Price,post[P(token.Position,"purchase_price")]);
            Assert.Equal(postOperand.Plan.Formulas,post[P(token.Position,"formulas")]);
            Assert.Equal(token.Before.ProcurementId,postOperand.ProcurementId);
            Assert.Equal(token.Before.Fact,postOperand.Fact);
        }
        var writes=commands.Select(c=>(c,Receipt(c))).ToArray();
        for(int i=1;i<commands.Length;i++)
            Assert.True(series.FollowsConfirmedPrefix(commands[i],writes.Take(i).ToArray(),session));
        Assert.Equal(V(8d),last.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(V(12d),last.ExpectedGraph.Cells[P(3,"price")]);
        Assert.Equal(V(9d),last.ExpectedGraph.Cells[P(3,"purchase_price")]);
        Assert.Equal(V(19d),last.ExpectedGraph.Cells[P(4,"price")]);
        var patched=last.ExpectedGraph.Cells[P(3,"formulas")];
        Assert.Equal(V(null),SqlFormulaKeyEvidence.Read(patched,"qty"));
        Assert.Equal(SqlFormulaKeyEvidence.Read(V(Raw),"work_price"),SqlFormulaKeyEvidence.Read(patched,"work_price"));

        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,10+writes.Length,1,7);
        var events=writes.Select((w,i)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(w.Item2,epoch),w.Item2.OperationId,session,epoch,w.Item2.RequestFingerprint,11+i)).ToArray();
        var page=new SqlWriteFeedPage(end,events);
        var row=Operand(epoch,3,sale:12,plan:9,formulas:(string?)patched.Value) with {Quantity=V(8d)};
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=row,[4]=Operand(epoch,4,sale:19) with {Quantity=V(8d)}};
        SqlFinancialGraphOriginal? Read(SqlWriteFeedPage actual)=>
            SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,changed,session,floor,actual,end,
                ()=>true,roots=>roots.SequenceEqual(new[]{(3L,(long?)503L),(4L,(long?)504L)}));
        var terminal=Read(page);Assert.NotNull(terminal);Assert.Same(last.ExpectedGraph,terminal.Graph);
        var advanced=series.AdvanceOwn(terminal,writes,changed,session);Assert.NotNull(advanced);
        Assert.True(advanced.CanReserve(terminal,3,"qty"));
        Assert.Equal(V(9d),advanced.Operands[3].Plan.Price);Assert.Equal(V(4d),series.Operands[3].Plan.Price);
        Assert.Null(Read(new(end,events.Reverse())));Assert.Null(Read(new(end,events,silentJournalEntries:true)));
        changed[3]=row with {Quantity=V(9d)};Assert.Null(Read(page)); // stale peer qty must not disappear behind final sale
        changed[3]=row with {Quantity=null};Assert.Null(Read(page));
        changed[3]=Operand(epoch,3,sale:12,plan:9,formulas:Raw) with {Quantity=V(8d)};Assert.Null(Read(page));
        changed[3]=row with {Fact=V(1d)};Assert.Null(Read(page));
        changed[3]=row with {ProcurementId=777};Assert.Null(Read(page));
        changed[3]=row;
        changed.Remove(4);Assert.Null(Read(page));

        var ownUndo=last.CreateInverse(session,Confirm(last),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(revert.ExpectedGraph,ownUndo.ExpectedGraph));
        Assert.Equal(V(19d),ownUndo.ExpectedGraph.Cells[P(4,"price")]);
        Assert.DoesNotContain(ownUndo.Intent.Changes,c=>c.Target.Id==4);
        var ownRedo=ownUndo.CreateInverse(session,Confirm(ownUndo),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(last.ExpectedGraph,ownRedo.ExpectedGraph));
    }

    [Fact]
    public void RepeatedPhysicalRootCannotExceedActualCommandBoundOrAdmitStaleReservation()
    {
        var (basis,operands)=Basis();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var session=Guid.NewGuid();
        SqlFinancialGraphCommand? predecessor=null;
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? prior=null;
        var writes=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
        for(int i=0;i<SqlWriteQueueMode.MaxPendingCommands;i++)
        {
            var input=i%2==0?"18":"12"; // return to the initial value is still a new literal after the previous reservation
            Assert.True(series.TryProject(basis,3,"price",input,prior,out var token));
            var command=series.Prepare(basis,token,Guid.NewGuid(),session,predecessor,
                predecessor is null?null:Confirm(predecessor));
            Assert.True(series.FollowsConfirmedPrefix(command,writes,session));
            writes.Add((command,Receipt(command)));predecessor=command;prior=token;
        }
        Assert.False(series.TryProject(basis,3,"price","99",prior,out _));
        Assert.True(series.TryProject(basis,4,"price","99",null,out var extra));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,extra,Guid.NewGuid(),session,predecessor,Confirm(predecessor!)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScalarReservationsPreserveCapturedSqlNullAndNeverInventMissingQty(bool captured)
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        var cells=basis.Graph.Cells.ToDictionary();cells[P(3,"qty")]=V(null);cells[P(3,"formulas")]=V(null);
        basis=basis with {Graph=new(10,cells),IndependentCompanyQuantities=new HashSet<long>{3L}};
        operands[3]=Operand(epoch,3,formulas:null) with {ProcurementId=null,Quantity=captured?V(null):null};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.True(series.TryProject(basis,3,"price","18",null,out var sale));
        Assert.True(series.TryProject(basis,3,"purchase_price","9",sale,out var plan));
        Assert.Same(sale!.After,plan!.Before);
        Assert.Equal(captured?V(null):null,sale.After.Quantity);
        Assert.Equal(captured?V(null):null,plan.After.Quantity);
        Assert.Equal(V(null),plan.After.Plan.Formulas);
        Assert.Null(plan.After.ProcurementId);
        Assert.False(series.TryProject(basis,3,"price","invalid",plan,out _));
        Assert.False(series.TryProject(basis,3,"purchase_price","9",plan,out _));
        Assert.False(series.TryProject(basis,3,"qty","=2+3",plan,out _));
        Assert.Equal(captured,series.TryProject(basis,3,"qty","2",plan,out var qty));
        var first=series.Prepare(basis,sale,Guid.NewGuid(),session);
        var second=series.Prepare(basis,plan,Guid.NewGuid(),session,first,Confirm(first));
        Assert.Equal(V(null),second.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(V(null),second.ExpectedGraph.Cells[P(3,"formulas")]);
        if(!captured){Assert.Null(qty);return;}
        Assert.NotNull(qty);Assert.Same(plan.After,qty.Before);Assert.Equal(V(2d),qty.After.Quantity);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,qty,Guid.NewGuid(),session,first,Confirm(first)));
        var third=series.Prepare(basis,qty,Guid.NewGuid(),session,second,Confirm(second));
        Assert.Equal(V(2d),third.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(qty.After.Plan.Formulas,third.ExpectedGraph.Cells[P(3,"formulas")]);
        var undo=third.CreateInverse(session,Confirm(third),Guid.NewGuid());
        Assert.Equal(V(null),undo.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(V(null),undo.ExpectedGraph.Cells[P(3,"formulas")]);
        Assert.Equal(V(18d),undo.ExpectedGraph.Cells[P(3,"price")]);
        Assert.Equal(V(9d),undo.ExpectedGraph.Cells[P(3,"purchase_price")]);
    }

    [Fact]
    public void SummaryIndependentRetainedQuantitiesReserveBeforePreparationAndKeepFormula()
    {
        var (opening,operands)=Basis();
        var basis=opening with {EstimateCells=false,IndependentCompanyQuantities=new HashSet<long>()};
        foreach(long id in new[]{3L,4L})operands[id]=operands[id] with {Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.False(series.TryProject(basis,3,"qty","=1+2",null,out _));
        Assert.True(series.TryProjectSummaryQuantity(basis,3,"=1+2",out var a));
        Assert.True(series.TryProjectSummaryQuantity(basis,4,"9",out var b));
        Assert.True(series.TryProjectSummaryQuantity(basis,3,"10",out var repeat));
        Assert.False(series.ReservationScope(basis,a)!.ConflictsWith(series.ReservationScope(basis,b)!));
        Assert.True(series.ReservationScope(basis,a)!.ConflictsWith(series.ReservationScope(basis,repeat)!));
        var session=Guid.NewGuid();
        var first=series.Prepare(basis,a,Guid.NewGuid(),session);
        var second=series.Prepare(basis,b,Guid.NewGuid(),session,first,Confirm(first));
        Assert.Equal(V(3d),second.ExpectedGraph.Cells[P(3,"qty")]);
        Assert.Equal(V(9d),second.ExpectedGraph.Cells[P(4,"qty")]);
        Assert.Equal(a.After.Plan.Formulas,second.ExpectedGraph.Cells[P(3,"formulas")]);
    }

    [Fact]
    public void PreAckReservationsUseNativeOperandInsteadOfAnIntermediateGraphOverlay()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlFinancialGraphCommand.FinancialRootSeries.cs"));
        var preview=source.Split("private bool TryProjectCore(")[1].Split("internal bool OwnsReservation(")[0];
        Assert.Contains("AddressedFinancialRoot.ProjectOperand(row,amount,next.Formulas,priceFormulaKey,allowPlanClear:materialsPlan)",preview);
        Assert.DoesNotContain("ProjectCell(",preview);Assert.DoesNotContain("ProjectCells(",preview);
        Assert.DoesNotContain("ProjectedGraph",source);
        // CPU/SQL preparation is still required to prove the actual complete
        // confirmed graph and exact physical postimage before dispatch.
        Assert.Contains("AddressedFinancialRoot.MatchesGraph(current,row,allowSaleFact:field is \"price\" or \"work_price\")",source);
        Assert.Contains("SameFinancialRootOperands(proof.Advance(command.ExpectedGraph).Row,reservation.After,requireWorkPrice:field==\"work_price\")",source);
    }

    [Theory]
    [InlineData(3,"exact",1,true)]
    [InlineData(128,"exact",1,true)]
    [InlineData(3,"owner",0,false)]
    [InlineData(3,"session",0,false)]
    [InlineData(3,"receipt",0,false)]
    [InlineData(3,"wrong-root",0,false)]
    [InlineData(3,"missing-operand",0,false)]
    [InlineData(3,"foreign-qty",0,false)]
    [InlineData(3,"foreign-formula",0,false)]
    [InlineData(3,"foreign-catalog",0,false)]
    [InlineData(3,"foreign-fact",0,false)]
    [InlineData(3,"foreign-procurement",0,false)]
    [InlineData(3,"missing-range",1,false)]
    [InlineData(3,"extra-range",1,false)]
    [InlineData(3,"duplicate-range",1,false)]
    [InlineData(3,"wrong-native-fact",1,false)]
    [InlineData(3,"wrong-native-procurement",1,false)]
    [InlineData(3,"area",1,false)]
    public void FullMixedReceiptReviewUsesOneExactNativeRangeForAllTerminalRoots(int count,string mode,int expectedReads,bool accepted)
    {
        var (basis,seed)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        var cells=basis.Graph.Cells.ToDictionary();
        var rootFields=cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position && p.Key.Id==3L).ToArray();
        var originalRoots=Enumerable.Range(10,count).Select(i=>(long)i).ToArray();
        // A separate physical peer root survives the full canonical refresh.
        foreach(long id in originalRoots)
        {
            foreach(var pair in rootFields)cells[P(id,pair.Key.Field)]=pair.Key.Field=="name"?V("root"+id):pair.Value;
            seed[id]=Operand(epoch,id) with {Quantity=V(8d)};
        }
        basis=basis with {Graph=new(10,cells)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,seed)!;
        var latest=new Dictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
        SqlFinancialGraphCommand? predecessor=null;
        for(int i=0;i<originalRoots.Length;i++)
        {
            var id=originalRoots[i];var field=(i%3) switch {0=>"qty",1=>"price",_=>"purchase_price"};
            var command=series.Prepare(basis,id,field,"9",Guid.NewGuid(),session,predecessor,
                predecessor is null?null:Confirm(predecessor));
            latest.Add(id,(command,Receipt(command)));
            predecessor=command;
        }
        var currentCells=predecessor!.ExpectedGraph.Cells.ToDictionary();
        currentCells[P(5,"price")]=V(29d); // unrelated peer value, not rewound
        var current=basis with {Graph=new(10,currentCells)};
        var operands=originalRoots.ToDictionary(id=>id,id=>Operand(epoch,id,
            sale:(double)currentCells[P(id,"price")].Value!,plan:(double)currentCells[P(id,"purchase_price")].Value!,
            formulas:(string?)currentCells[P(id,"formulas")].Value) with {Quantity=currentCells[P(id,"qty")]});
        operands[5]=Operand(epoch,5,sale:29);
        var first=originalRoots[0];var last=originalRoots[^1];var terminal=operands[last];
        if(mode=="owner")current=current with {Identity=current.Identity with {CompanyId=99L}};
        if(mode=="receipt")latest[last]=(latest[last].Command,latest[first].Receipt);
        if(mode=="wrong-root"){latest[5]=latest[last];latest.Remove(last);}
        if(mode=="missing-operand")operands.Remove(last);
        if(mode=="foreign-qty")operands[last]=terminal with {Quantity=V(Math.BitIncrement((double)terminal.Quantity!.Value!))};
        if(mode=="foreign-formula")operands[last]=Operand(epoch,last,sale:(double)terminal.Sale.Price.Value!,
            plan:(double)terminal.Plan.Price.Value!,formulas:"{}") with {Quantity=terminal.Quantity};
        if(mode=="foreign-catalog")operands[last]=Operand(epoch,last,catalog:90,sale:(double)terminal.Sale.Price.Value!,
            plan:(double)terminal.Plan.Price.Value!,formulas:(string?)terminal.Plan.Formulas.Value) with {Quantity=terminal.Quantity};
        if(mode=="foreign-fact")operands[last]=terminal with {Fact=V(0d)};
        if(mode=="foreign-procurement")operands[last]=terminal with {ProcurementId=999L};
        int reads=0;
        bool verified=SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(current,operands,latest,
            mode=="session"?Guid.NewGuid():session,roots=>
            {
                reads++;
                Assert.True(roots.SequenceEqual(originalRoots.Select(id=>(id,(long?)(id+500)))));
                // Actual shared SQL decoder, including exact TOP(2) membership
                // and NULL fact proof; result order is irrelevant to this set.
                var targets=roots.ToDictionary(r=>r.Position,r=>new SqlFinancialGraphCommand.SummaryPlanClearTarget(
                    new(r.Position,22L,"root"+r.Position,"m"),r.Procurement));
                var native=roots.Reverse().Select(r=>new object?[]{r.Position,"{}",null,r.Procurement,null,null,"manual",null}).ToList();
                if(mode=="missing-range")native.RemoveAt(0);
                if(mode=="extra-range")native.Add([5L,"{}",null,505L,null,null,"manual",null]);
                if(mode=="duplicate-range")native.Add(native[0]);
                if(mode=="wrong-native-fact")native[0][4]=0d;
                if(mode=="wrong-native-procurement")native[0][3]=999L;
                if(mode=="area")native[0][1]="{\"m2\":1}";
                using var reader=ScriptedReader.Of((["id","extra","catalog","proc","fact","supplier","source","name"],native.ToArray()));
                return SqlFinancialGraphCommand.DecodeExactIndependentCompanyRows(reader,roots.Select(r=>r.Position).ToArray(),planFacts:targets);
            });
        Assert.Equal(expectedReads,reads);
        Assert.Equal(accepted,verified);
        Assert.Equal(V(29d),current.Graph.Cells[P(5,"price")]);
        Assert.Equal(V(12d),basis.Graph.Cells[P(5,"price")]);
    }

    [Fact]
    public void FullReceiptRangeUsesTheExactOwnInverseTerminalRow()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        operands[3]=operands[3] with {Quantity=V(8d)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var forward=series.Prepare(basis,3,"qty","9",Guid.NewGuid(),session);
        var inverse=forward.CreateInverse(session,Confirm(forward),Guid.NewGuid());
        var latest=new Dictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>{{3L,(inverse,Receipt(inverse))}};
        var observed=basis with {Graph=new(10,inverse.ExpectedGraph.Cells.ToDictionary())};
        Assert.True(SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(observed,operands,latest,session,
            roots=>roots.SequenceEqual(new[]{(3L,(long?)503L)})));
        Assert.False(SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(observed,operands,latest,session,_=>false));
    }

    private static (SqlFinancialGraphOriginal Basis,Dictionary<long,SqlMaterialMarkupOriginal> Operands) WorkBasis()
    {
        var (basis,operands)=Basis();
        var cells=basis.Graph.Cells.ToDictionary();
        foreach(var id in new[]{3L,4L,5L})
        {
            cells[P(id,"work_cost")]=V(null);cells[P(id,"work_sell")]=V(0d);
            operands[id]=operands[id] with {Quantity=V(8d),WorkCost=V(null),WorkSell=V(0d),
                ProcurementId=id==5?operands[id].ProcurementId:null};
        }
        basis=basis with {Graph=new(10,cells),IndependentCompanyQuantities=new HashSet<long>{3L,4L}};
        return (basis,operands);
    }

    [Theory]
    [InlineData("work_cost","name")]
    [InlineData("work_sell","unit")]
    public void WorkLabelCanReservePendingButNativeSubmitRequiresExactPositiveWorkReceipt(string workField,string labelField)
    {
        var (basis,operands)=WorkBasis();var session=Guid.NewGuid();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,22,null,null,false,V("root"+id),V("m"),V(null),V(8d),V(null),V(null),V(Raw));
        var source=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,[Row(3),Row(4),Row(5)]){EstimateCells=true};
        Assert.True(series.TryProject(basis,3,workField,"19",null,out var ticket));
        var text=SqlEstimateIdentityCommand.CreateFinancialRootText(source,basis,series,3,labelField,
            labelField=="name"?"new pending label":"pc",Guid.NewGuid(),session);
        var label=SqlWriteExecutor.Prepare(text.Intent,text);
        Assert.True(series.CanReservePendingWorkBeforeLabel(basis,source,3,labelField,ticket,session));
        Assert.True(series.CanReservePendingWorkBeforeLabel(basis,source,3,labelField,ticket,session,label));
        Assert.False(series.CanReservePendingWorkBeforeLabel(basis,source,3,labelField,ticket,Guid.NewGuid(),label));
        Assert.False(series.CanReservePendingWorkBeforeLabel(basis,source,4,labelField,ticket,session,label));
        Assert.True(series.TryProject(basis,3,workField,"20",ticket,out var repeated));
        Assert.False(series.CanReservePendingWorkBeforeLabel(basis,source,3,labelField,repeated,session,label));
        Assert.True(series.TryProject(basis,3,"qty","19",null,out var quantity));
        Assert.False(series.CanReservePendingWorkBeforeLabel(basis,source,3,labelField,quantity,session,label));
        var number=series.Prepare(basis,ticket,Guid.NewGuid(),session);
        var first=SqlWriteExecutor.Prepare(number.Intent,number);
        Assert.False(series.CanSubmitPendingWorkBeforeLabel(basis,source,3,labelField,ticket,first,
            new(SqlWriteExecutionState.Unconfirmed),label,session));
        Assert.False(series.CanSubmitPendingWorkBeforeLabel(basis,source,3,labelField,ticket,first,null,label,session));
        Assert.True(series.CanSubmitPendingWorkBeforeLabel(basis,source,3,labelField,ticket,first,Confirm(number),label,session));
        Assert.Equal(source.Rows[3],series.ConfirmedIdentityAfterNumber(basis,source,3,number,Receipt(number),session));
        var other=series.Prepare(basis,3,workField,"20",Guid.NewGuid(),session);
        Assert.False(series.CanSubmitPendingWorkBeforeLabel(basis,source,3,labelField,ticket,first,Confirm(other),label,session));
        Assert.False(series.CanSubmitPendingWorkBeforeLabel(basis,source,3,labelField,ticket,
            SqlWriteExecutor.Prepare(other.Intent,other),Confirm(other),label,session));
    }

    [Theory]
    [InlineData("name","work_cost")]
    [InlineData("unit","work_sell")]
    public void PendingLabelWorkIsDisplayOnlyUntilTheRealGeneratedCatalogBindsTheNativeCommand(string labelField,string workField)
    {
        var (basis,operands)=WorkBasis();var session=Guid.NewGuid();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,22,null,null,false,V("root"+id),V("m"),V(null),V(8d),V(null),V(null),V(Raw));
        var source=new SqlEstimateIdentityOriginal(basis.FixtureNonce!,basis.Identity,[Row(3),Row(4),Row(5)]){EstimateCells=true};
        SqlWritePreparedCommand Label(string value)
        {
            var text=SqlEstimateIdentityCommand.CreateFinancialRootText(source,basis,series,3,labelField,value,Guid.NewGuid(),session);
            return SqlWriteExecutor.Prepare(text.Intent,text);
        }
        var first=Label(labelField=="name"?"new pending label":"pc");
        var text=(SqlEstimateIdentityCommand)first.Adapter;
        Assert.True(series.CanReservePendingLabelBeforeWork(basis,source,3,workField,first,session));
        Assert.False(series.CanReservePendingLabelBeforeWork(basis,source,4,workField,first,session));
        Assert.False(series.CanReservePendingLabelBeforeWork(basis,source,3,"qty",first,session));
        Assert.False(series.CanReservePendingLabelBeforeWork(basis,source,3,workField,first,Guid.NewGuid()));
        Assert.True(series.TryProjectPendingLabelWork(basis,source,3,workField,"19",first,session,out var projection));
        Assert.NotNull(projection.PendingLabel);Assert.Null(projection.Label);
        Assert.Equal(V(null),projection.Before.Sale.Identity.CatalogId);
        Assert.True(series.OwnsPendingLabelWork(basis,source,projection,first,session));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,projection,Guid.NewGuid(),session));
        Assert.False(series.TryProject(basis,3,workField,"20",projection,out _));
        Assert.False(series.TryProjectPendingLabelWork(basis,source,3,workField,"=1+2",first,session,out _));
        Assert.False(series.TryBindPendingLabelWork(basis,source,projection,first,null,session,out _));
        Assert.False(series.TryBindPendingLabelWork(basis,source,projection,first,new(SqlWriteExecutionState.Unconfirmed),session,out _));
        SqlWriteReceipt LabelReceipt(long afterCatalog,bool withPayload=true)=>
            new(text.Intent,text.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=withPayload?text.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{3,new(null,afterCatalog)}}):null};
        var own=LabelReceipt(72);
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
        Assert.False(series.TryBindPendingLabelWork(basis,source,projection,first,new(SqlWriteExecutionState.ConfirmedApplied,LabelReceipt(72,false)),session,out _));
        Assert.False(series.TryBindPendingLabelWork(basis,source,projection,first,result,Guid.NewGuid(),out _));
        var other=Label(labelField=="name"?"other pending label":"unit");
        Assert.False(series.TryBindPendingLabelWork(basis,source,projection,other,result,session,out _));
        Assert.True(series.TryBindPendingLabelWork(basis,source,projection,first,result,session,out var bound));
        Assert.NotSame(projection,bound);Assert.Same(projection,bound.PendingProjection);
        Assert.Null(bound.PendingLabel);Assert.Same(own,bound.Label!.Receipt);
        Assert.Equal(V(72L),bound.Before.Sale.Identity.CatalogId);
        Assert.Equal(V(72L),bound.After.Sale.Identity.CatalogId);
        Assert.Equal(V(null),projection.Before.Sale.Identity.CatalogId);
        Assert.Equal(projection.Change,bound.Change);
        Assert.Equal(projection.Before.Plan.Formulas,bound.Before.Plan.Formulas);
        var number=series.Prepare(basis,bound,Guid.NewGuid(),session);
        var prepared=SqlWriteExecutor.Prepare(number.Intent,number);
        Assert.Contains(number.Intent.Expectations,e=>e.Target==P(3,"catalog_item_id") && e.Expected.Equals(V(72L)));
        Assert.True(series.OwnsBoundPendingLabelWorkDisplay(basis,projection,number));
        Assert.False(series.OwnsCommand(number,basis,3,workField,projection));
        Assert.True(series.CanSubmitBoundPendingLabelWork(basis,source,projection,first,result,prepared,session));
        Assert.False(series.CanSubmitBoundPendingLabelWork(basis,source,projection,first,null,prepared,session));
        Assert.False(series.CanSubmitBoundPendingLabelWork(basis,source,projection,other,result,prepared,session));
        var differentResult=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,LabelReceipt(73));
        Assert.False(series.CanSubmitBoundPendingLabelWork(basis,source,projection,first,differentResult,prepared,session));
        Assert.True(series.TryProjectAfterConfirmedLabel(basis,source,3,workField,"19",first,result,session,out var ordinary));
        var ordinaryNumber=series.Prepare(basis,ordinary,Guid.NewGuid(),session);
        Assert.False(series.OwnsBoundPendingLabelWorkDisplay(basis,projection,ordinaryNumber));
    }

    [Fact]
    public void CompanyMarkupProjectsBeforeCostAckAndGuardsTheExactCost()
    {
        var (basis,operands)=WorkBasis();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var session=Guid.NewGuid();
        Assert.False(series.TryProjectMarkup(basis,3,23m,null,out _));
        Assert.True(series.TryProject(basis,3,"work_cost","123",null,out var cost));
        Assert.True(series.TryProjectMarkup(basis,3,123m,cost,out var markup));
        Assert.Equal(V(274.29d),markup.After.WorkSell);
        Assert.Equal(V(123d),markup.After.WorkCost);
        Assert.False(series.TryProjectMarkup(basis,3,123m,markup,out var duplicateMarkup,out var unchanged));
        Assert.True(unchanged);
        Assert.Null(duplicateMarkup);
        Assert.False(series.TryProjectMarkup(basis,4,123m,markup,out _,out var wrongOwner));
        Assert.False(wrongOwner);
        Assert.True(series.TryProjectMarkup(basis,3,-100m,markup,out var free));
        Assert.Equal(V(0d),free.After.WorkSell);
        Assert.False(series.TryProjectMarkup(basis,3,10001m,cost,out _));
        Assert.False(series.TryProjectMarkup(basis,4,50m,cost,out _));
        var first=series.Prepare(basis,cost,Guid.NewGuid(),session);
        Assert.True(series.ReservationScope(basis,markup)!.ConflictsWith(first.PrepareScope(first.Intent)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,markup,Guid.NewGuid(),session,first,new(SqlWriteExecutionState.Unconfirmed)));
        var sale=series.Prepare(basis,markup,Guid.NewGuid(),session,first,Confirm(first));
        Assert.Contains(sale.Intent.Expectations,e=>e.Target==P(3,"work_cost"));
        Assert.True(sale.PrepareScope(sale.Intent).ConflictsWith(first.PrepareScope(first.Intent)));
        Assert.False(sale.AllowsOppositeWorkPeerAcknowledgement(Receipt(sale),session,P(3,"work_cost")));
        Assert.Equal(markup.Change,Assert.Single(sale.Intent.Changes));
        var terminal=basis with {Graph=sale.ExpectedGraph};
        var latest=new Dictionary<long,(SqlFinancialGraphCommand,SqlWriteReceipt)>{{3,(sale,Receipt(sale))}};
        var native=new Dictionary<long,SqlMaterialMarkupOriginal>{{3,markup.After}};
        Assert.True(SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(terminal,native,latest,session,_=>true));
        // Even a self-consistent full read with the same sale cannot confirm
        // a markup computed from a different purchase price.
        native[3]=markup.After with {WorkCost=V(124d)};
        var changed=terminal.Graph.Cells.ToDictionary();
        changed[P(3,"work_cost")]=V(124d);
        Assert.False(SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(
            terminal with {Graph=new(10,changed)},native,latest,session,_=>true));
        var repeat=series.Prepare(basis,free,Guid.NewGuid(),session,sale,Confirm(sale));
        Assert.Equal(V(0d),Assert.Single(repeat.Intent.Changes).Desired);
    }

    [Fact]
    public void CompanyWorkUsesOneNativeFieldInTheSameSealedFifoAndIndependentInverse()
    {
        var (basis,operands)=WorkBasis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        var cells=basis.Graph.Cells.ToDictionary();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        Assert.True(series.CanReserve(basis,3,"work_cost"));Assert.True(series.CanReserve(basis,3,"work_sell"));
        Assert.True(series.CanReserve(basis,3,"price"));Assert.True(series.CanReserve(basis,3,"qty"));
        Assert.False(series.CanReserve(basis,5,"work_cost")); // retained procurement is not the independent absence lane
        var noWork=operands.ToDictionary();noWork[3]=operands[3] with {WorkCost=null,WorkSell=null};
        var missing=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,noWork)!;
        Assert.True(missing.CanReserve(basis,3,"price"));Assert.False(missing.CanReserve(basis,3,"work_cost"));
        var bad=operands.ToDictionary();bad[3]=operands[3] with {WorkCost=V(0d)};
        Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,bad)!.CanReserve(basis,3,"work_cost"));
        var absentNotProved=basis with {IndependentCompanyQuantities=new HashSet<long>{4L}};
        Assert.False(SqlFinancialGraphCommand.FinancialRootSeries.Capture(absentNotProved,operands)!.CanReserve(absentNotProved,3,"work_sell"));

        // All three reservations exist before the first receipt. SQL NULL is
        // distinct from 0, and a same-root other column uses the sealed postimage.
        Assert.True(series.TryProject(basis,3,"work_cost","0",null,out var a));
        Assert.Equal(V(null),a!.Change.Expected);Assert.Equal(V(0d),a.Change.Desired);
        Assert.True(series.TryProject(basis,3,"work_sell","17",a,out var b));
        Assert.True(series.TryProject(basis,4,"work_sell","6",null,out var other));
        Assert.Same(a.After,b!.Before);Assert.Equal(V(0d),b.After.WorkCost);Assert.Equal(V(17d),b.After.WorkSell);
        Assert.Same(a.Before.Plan,a.After.Plan);Assert.Equal(V(Raw),b.After.Plan.Formulas);
        Assert.False(series.TryProject(basis,3,"work_cost","0",a,out _));
        Assert.False(series.TryProject(basis,3,"work_sell","=2*3",a,out _));
        Assert.False(series.TryProject(basis,4,"work_cost","8",a,out _));
        Assert.False(series.OwnsReservation(basis,b,null));
        var first=series.Prepare(basis,a,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,b,Guid.NewGuid(),session,first,new(SqlWriteExecutionState.Unconfirmed)));
        var side=series.Prepare(basis,other!,Guid.NewGuid(),session,first,Confirm(first));
        var second=series.Prepare(basis,b,Guid.NewGuid(),session,side,Confirm(side));
        SqlFinancialGraphCommand[] commands=[first,side,second];
        foreach(var (command,reservation) in commands.Zip(new[]{a,other!,b}))
        {
            Assert.Equal(reservation.Change,Assert.Single(command.Intent.Changes));
            Assert.Equal(reservation.Change.Target,command.OwnFinancialRootValue(Receipt(command),session)!.Target);
            Assert.Equal(V(Raw),command.ExpectedGraph.Cells[P(reservation.Position,"formulas")]);
            Assert.Contains(command.Intent.Expectations,e=>e.Target==P(reservation.Position,"formulas")&&e.Expected.Equals(V(Raw)));
            Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target==P(reservation.Position,reservation.Field=="work_cost"?"work_sell":"work_cost"));
            Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        }
        // Two independent actual field scopes, even on the same row. The
        // unchanged formula/map, identity, absence and quantity remain guards.
        var firstScope=first.PrepareScope(first.Intent);
        var secondScope=second.PrepareScope(second.Intent);
        Assert.False(firstScope.ConflictsWith(secondScope));
        Assert.False(firstScope.ConflictsWith(side.PrepareScope(side.Intent)));
        var staleSame=series.Prepare(basis,3,"work_cost","8",Guid.NewGuid(),Guid.NewGuid());
        Assert.True(firstScope.ConflictsWith(staleSame.PrepareScope(staleSame.Intent)));
        Assert.True(firstScope.ConflictsWith(new SqlWriteScopePlan([new(new(SqlWriteEntity.Position,3,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)])));
        Assert.True(first.AllowsOppositeWorkPeerAcknowledgement(Receipt(first),session,P(3,"work_sell")));
        Assert.True(second.AllowsOppositeWorkPeerAcknowledgement(Receipt(second),session,P(3,"work_cost")));
        Assert.False(first.AllowsOppositeWorkPeerAcknowledgement(Receipt(first),session,P(3,"work_cost")));
        Assert.False(first.AllowsOppositeWorkPeerAcknowledgement(Receipt(first),session,P(3,"qty")));
        Assert.False(first.AllowsOppositeWorkPeerAcknowledgement(Receipt(first),session,P(4,"work_sell")));
        Assert.False(first.AllowsOppositeWorkPeerAcknowledgement(Receipt(first),Guid.NewGuid(),P(3,"work_sell")));

        var writes=commands.Select(c=>(c,Receipt(c))).ToArray();
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,13,1,7);
        var events=writes.Select((w,i)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(w.Item2,epoch),
            w.Item2.OperationId,session,epoch,w.Item2.RequestFingerprint,11+i)).ToArray();
        var page=new SqlWriteFeedPage(end,events);
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>{{3,b.After},{4,other!.After}};
        SqlFinancialGraphOriginal? Read(SqlWriteFeedPage actual)=>SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,changed,session,floor,actual,end,
            ()=>true,roots=>roots.ToHashSet().SetEquals(new[]{(3L,(long?)null),(4L,(long?)null)}));
        var terminal=Read(page);Assert.NotNull(terminal);Assert.Same(second.ExpectedGraph,terminal.Graph);
        // A full reload without a cached page must prove the original series,
        // including both work columns of the same position, before native checks.
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(end,new HashSet<string>(),false,false);
        bool Full(SqlFeedSnapshot.OwnedProjectionCheckpoint cut,SqlWriteFeedPage journal,SqlFinancialGraphOriginal current)=>
            SqlFinancialGraphCommand.MatchesFullWorkSeries(basis,writes,current,session,floor,cut,journal);
        Assert.True(Full(checkpoint,page,terminal));
        Assert.False(Full(checkpoint,page,basis));
        Assert.False(Full(checkpoint,new(end,events.Reverse()),terminal));
        Assert.False(Full(checkpoint,new(end,events.Skip(1)),terminal));
        Assert.False(Full(checkpoint with {HistoryLost=true},page,terminal));
        Assert.False(Full(checkpoint with {MinimumValidVersion=11},page,terminal));
        Assert.False(Full(checkpoint with {Cursor=floor},page,terminal));
        Assert.False(SqlFinancialGraphCommand.MatchesFullWorkSeries(basis,writes,terminal,Guid.NewGuid(),floor,checkpoint,page));
        Assert.True(SqlFinancialGraphCommand.MatchesFullWorkSeries(basis,writes[..1],
            basis with {Graph=first.ExpectedGraph},session,floor,checkpoint with {Cursor=new(epoch,11,1,7)},
            new(new(epoch,11,1,7),events.Take(1))));
        var advanced=series.AdvanceOwn(terminal,writes,changed,session);Assert.NotNull(advanced);
        Assert.Equal(V(0d),advanced.Operands[3].WorkCost);Assert.Equal(V(17d),advanced.Operands[3].WorkSell);
        Assert.Equal(V(null),series.Operands[3].WorkCost);Assert.True(advanced.CanReserve(terminal,3,"work_cost"));
        changed[3]=b.After with {WorkCost=V(null)};Assert.Null(Read(page));
        changed[3]=b.After with {WorkSell=V(18d)};Assert.Null(Read(page));
        changed[3]=b.After with {WorkCost=null,WorkSell=null};Assert.Null(Read(page));
        changed[3]=b.After;Assert.Null(Read(new(end,events.Reverse())));
        Assert.Null(Read(new(end,events,silentJournalEntries:true)));

        // An older own inverse restores only its selected field, even when
        // another committed work value on that same root now differs.
        var inverse=first.CreateInverse(session,Confirm(first),Guid.NewGuid());
        Assert.Equal(P(3,"work_cost"),Assert.Single(inverse.Intent.Changes).Target);
        Assert.Equal(V(null),inverse.Intent.Changes[0].Desired);
        var observed=basis with {Graph=terminal.Graph.ProjectCells(inverse.Intent.Changes)};
        var inverseOperand=b.After with {WorkCost=V(null)};
        var latest=new Dictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>{{3L,(inverse,Receipt(inverse))}};
        var actualOperands=new Dictionary<long,SqlMaterialMarkupOriginal>{{3L,inverseOperand}};
        Assert.True(SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(observed,actualOperands,latest,session,
            roots=>roots.SequenceEqual(new[]{(3L,(long?)null)})));
        Assert.Equal(V(17d),observed.Graph.Cells[P(3,"work_sell")]);
        actualOperands[3]=inverseOperand with {WorkCost=V(0d)};Assert.False(SqlFinancialGraphCommand.VerifyAddressedFinancialRootReceipts(observed,actualOperands,latest,session,_=>true));
        // Strict selected history uses the CURRENT mounted graph, not the
        // inverse's old graph. Both the later own work_sell and another row
        // remain exact; a peer event not in the displayed floor refuses it.
        var inverseReceipt=Receipt(inverse);
        Assert.NotNull(inverse.OwnFinancialWorkHistoryValue(inverseReceipt,session));
        Assert.True(inverse.AllowsOppositeWorkPeerAcknowledgement(inverseReceipt,session,P(3,"work_sell")));
        Assert.False(inverse.AllowsOppositeWorkPeerAcknowledgement(inverseReceipt,session,P(3,"work_cost")));
        Assert.False(inverse.AllowsOppositeWorkPeerAcknowledgement(inverseReceipt,session,P(3,"qty")));
        Assert.False(inverse.AllowsOppositeWorkPeerAcknowledgement(inverseReceipt,session,P(4,"work_sell")));
        Assert.False(inverse.AllowsOppositeWorkPeerAcknowledgement(inverseReceipt,Guid.NewGuid(),P(3,"work_sell")));
        var historyEnd=new SqlWriteFeedCursor(epoch,14,1,7);
        var historyEvent=SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(inverseReceipt,epoch),
            inverseReceipt.OperationId,session,epoch,inverseReceipt.RequestFingerprint,14);
        var historyPage=new SqlWriteFeedPage(historyEnd,[historyEvent]);
        SqlFinancialGraphOriginal? History(SqlMaterialMarkupOriginal native,SqlWriteFeedPage current,
            bool terms=true,bool ranges=true)=>SqlFinancialGraphCommand.AfterOwnFinancialWorkHistory(terminal,inverse,inverseReceipt,native,
                session,end,current,current.Cursor,()=>terms,_=>ranges);
        var history=History(inverseOperand,historyPage);Assert.NotNull(history);
        Assert.True(SqlLinkedFinancialGraph.Same(observed.Graph,history.Graph));
        Assert.False(SqlLinkedFinancialGraph.Same(inverse.ExpectedGraph,history.Graph));
        Assert.Equal(V(17d),history.Graph.Cells[P(3,"work_sell")]);
        Assert.Equal(V(6d),history.Graph.Cells[P(4,"work_sell")]);
        var historySeries=advanced.AdvanceOwnWorkHistory(terminal,history,inverse,inverseReceipt,inverseOperand,
            session,end,historyPage,historyEnd);
        Assert.NotNull(historySeries);
        Assert.Same(advanced.Operands[4],historySeries.Operands[4]);
        Assert.Same(advanced.Operands[5],historySeries.Operands[5]);
        Assert.Equal(V(null),historySeries.Operands[3].WorkCost);
        Assert.Equal(V(17d),historySeries.Operands[3].WorkSell);
        Assert.Null(History(inverseOperand with {WorkSell=V(18d)},historyPage));
        Assert.Null(History(inverseOperand,historyPage,terms:false));
        Assert.Null(History(inverseOperand,historyPage,ranges:false));
        Assert.Null(History(inverseOperand,new(historyEnd,[historyEvent],silentJournalEntries:true)));
        Assert.Null(first.OwnFinancialWorkHistoryValue(Receipt(first),session));
        Assert.Null(advanced.AdvanceOwnWorkHistory(terminal,history with {Graph=inverse.ExpectedGraph},inverse,inverseReceipt,
            inverseOperand,session,end,historyPage,historyEnd));

        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());
        var redoReceipt=Receipt(redo);var redoEnd=new SqlWriteFeedCursor(epoch,15,1,7);
        var redoEvent=SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(redoReceipt,epoch),
            redoReceipt.OperationId,session,epoch,redoReceipt.RequestFingerprint,15);
        var redoPage=new SqlWriteFeedPage(redoEnd,[redoEvent]);
        var redoNative=inverseOperand with {WorkCost=V(0d)};
        var redone=SqlFinancialGraphCommand.AfterOwnFinancialWorkHistory(history,redo,redoReceipt,redoNative,
            session,historyEnd,redoPage,redoEnd,()=>true,_=>true);
        Assert.NotNull(redone);Assert.True(SqlLinkedFinancialGraph.Same(terminal.Graph,redone.Graph));
        Assert.NotNull(historySeries.AdvanceOwnWorkHistory(history,redone,redo,redoReceipt,redoNative,
            session,historyEnd,redoPage,redoEnd));
    }

    [Fact]
    public void ConsecutiveSameRowWorkFieldsAndRepeatedOwnRateRetainOneExactTerminalNativeRow()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;var session=Guid.NewGuid();
        var cells=basis.Graph.Cells.ToDictionary();
        cells[P(3,"work_cost")]=V(null);cells[P(3,"work_sell")]=V(0d);
        operands[3]=operands[3] with {Quantity=V(8d),ProcurementId=null,WorkCost=V(null),WorkSell=V(0d)};
        basis=basis with {Graph=new(10,cells),IndependentCompanyQuantities=new HashSet<long>{3L}};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        // Every input is accepted before the SQL head confirms. No new native
        // command for the next physical scalar exists until its own prefix is confirmed.
        Assert.True(series.TryProject(basis,3,"work_cost","12",null,out var a));
        Assert.True(series.TryProject(basis,3,"work_sell","17",a,out var b));
        Assert.True(series.TryProject(basis,3,"work_cost","26",b,out var c));
        Assert.Same(a,b!.Previous);Assert.Same(a!.After,b.Before);Assert.Equal(2,b.Depth);
        Assert.Same(b,c!.Previous);Assert.Same(b.After,c.Before);Assert.Equal(3,c.Depth);
        Assert.Equal(V(12d),b.After.WorkCost);Assert.Equal(V(17d),b.After.WorkSell);
        Assert.Equal(V(12d),c.Change.Expected);Assert.Equal(V(26d),c.After.WorkCost);Assert.Equal(V(17d),c.After.WorkSell);
        Assert.Null(c.After.ProcurementId);Assert.Equal(V(null),c.After.Fact);Assert.Equal(V(8d),c.After.Quantity);
        Assert.Same(operands[3].Sale,c.After.Sale);Assert.Same(operands[3].Plan,c.After.Plan);
        var first=series.Prepare(basis,a,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,b,Guid.NewGuid(),session));
        var second=series.Prepare(basis,b,Guid.NewGuid(),session,first,Confirm(first));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,c,Guid.NewGuid(),session,first,Confirm(first)));
        var third=series.Prepare(basis,c,Guid.NewGuid(),session,second,Confirm(second));
        Assert.False(first.PrepareScope(first.Intent).ConflictsWith(second.PrepareScope(second.Intent)));
        Assert.True(first.PrepareScope(first.Intent).ConflictsWith(third.PrepareScope(third.Intent)));
        Assert.Equal(P(3,"work_cost"),Assert.Single(first.Intent.Changes).Target);
        Assert.Equal(P(3,"work_sell"),Assert.Single(second.Intent.Changes).Target);
        Assert.Equal(P(3,"work_cost"),Assert.Single(third.Intent.Changes).Target);
        var stale=series.Prepare(basis,3,"work_cost","26",Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal(V(null),stale.Intent.Changes[0].Expected);Assert.Equal(V(12d),third.Intent.Changes[0].Expected);
        Assert.True(stale.PrepareScope(stale.Intent).ConflictsWith(first.PrepareScope(first.Intent)));
        var writes=new[]{first,second,third}.Select(command=>(Command:command,Receipt:Receipt(command))).ToArray();
        Assert.True(series.FollowsConfirmedPrefix(second,writes[..1],session));
        Assert.True(series.FollowsConfirmedPrefix(third,writes[..2],session));
        Assert.False(series.FollowsConfirmedPrefix(third,writes[..1],session));
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,13,1,7);
        var events=writes.Select((w,i)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(w.Receipt,epoch),
            w.Receipt.OperationId,session,epoch,w.Receipt.RequestFingerprint,11+i)).ToArray();
        var page=new SqlWriteFeedPage(end,events);
        int termsReads=0,rangeReads=0;
        SqlFinancialGraphOriginal? Read(SqlMaterialMarkupOriginal native,SqlWriteFeedPage observed,Guid owner)=>
            SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,new Dictionary<long,SqlMaterialMarkupOriginal>{{3,native}},
                owner,floor,observed,end,()=>{termsReads++;return true;},ranges=>{
                    rangeReads++;return ranges.SequenceEqual(new[]{(3L,(long?)null)});
                });
        var terminal=Read(c.After,page,session);Assert.NotNull(terminal);
        Assert.Equal(1,termsReads);Assert.Equal(1,rangeReads); // three receipts, one physical row/range
        Assert.Same(third.ExpectedGraph,terminal.Graph);
        var advanced=series.AdvanceOwn(terminal,writes,new Dictionary<long,SqlMaterialMarkupOriginal>{{3,c.After}},session);
        Assert.NotNull(advanced);Assert.Equal(V(26d),advanced.Operands[3].WorkCost);Assert.Equal(V(17d),advanced.Operands[3].WorkSell);
        Assert.Same(series.Operands[4],advanced.Operands[4]);
        Assert.Null(Read(c.After with {WorkCost=V(12d)},page,session));
        Assert.Null(Read(c.After with {WorkSell=V(0d)},page,session));
        Assert.Null(Read(c.After with {Quantity=V(Math.BitIncrement(8d))},page,session));
        Assert.Null(Read(c.After with {ProcurementId=503L},page,session));
        Assert.Null(Read(c.After with {Fact=V(0d)},page,session));
        Assert.Null(Read(c.After,new(end,events.Reverse()),session));
        Assert.Null(Read(c.After,page,Guid.NewGuid()));
        Assert.Equal(1,termsReads);Assert.Equal(1,rangeReads);
        // Undo is the selected repeated scalar, never an old whole-row image.
        var inverse=third.CreateInverse(session,Confirm(third),Guid.NewGuid());
        Assert.Equal(V(26d),Assert.Single(inverse.Intent.Changes).Expected);Assert.Equal(V(12d),inverse.Intent.Changes[0].Desired);
        Assert.Equal(V(17d),inverse.ExpectedGraph.Cells[P(3,"work_sell")]);
    }

    [Fact]
    public void TypedWorkOperandsExtendExistingExactPacketsWithoutChangingOrdinaryOrdinals()
    {
        var (basis,_)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        string[] names=["epoch","system_id","object_id","name","unit","catalog_item_id","price","contract_name","system_name","form",
            "purchase_price","formulas","procurement_id","fact","id","qty","work_cost","work_sell"];
        object?[] row=[epoch,22L,19L,"root3","m",null,12d,"KP","system","",4d,Raw,null,null,3L,8d,null,0d];
        using(var reader=ScriptedReader.Of((names,[row])))
        {
            var actual=SqlMaterialMarkupOriginal.DecodePointOperand(reader,10,3,includeQuantity:true,includeWork:true);
            Assert.Equal(V(8d),actual.Quantity);Assert.Equal(V(null),actual.WorkCost);Assert.Equal(V(0d),actual.WorkSell);
            Assert.Null(actual.ProcurementId);Assert.Equal(V(Raw),actual.Plan.Formulas);
        }
        using var invalid=ScriptedReader.Of((names[..^1],[row[..^1]]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialMarkupOriginal.DecodePointOperand(invalid,10,3,true,true));
        Assert.Contains("pr.id,pr.cost_price,p.id,p.qty,p.work_cost,p.work_sell",SqlMaterialMarkupOriginal.MaterialOperandSql(true,true,true));
        Assert.DoesNotContain("p.work_cost",SqlMaterialMarkupOriginal.MaterialOperandSql(true,true));
        Assert.Contains("p.id,p.extra_json,p.qty,p.work_cost,p.work_sell",SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,summaryOperands:true,summaryQuantity:true,summaryWork:true));
        Assert.DoesNotContain("p.work_cost",SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,summaryOperands:true,summaryQuantity:true));
    }

    [Fact]
    public void FullMixedWindowStillValidatesOrderedReceiptsAndNetNativeCellsBeforeOneRangeRead()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        var app=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.FinancialRootReadback.cs"));
        var full=app.Split("private static IReadOnlySet<Guid>? ConfirmFinancialRootFullRead(")[1]
            .Split("private sealed record OwnFinancialRootRead(")[0];
        Assert.Contains("page.HasSilentJournalEntries",full);
        Assert.Contains("CaptureFinancialRootEffects(writes,session,token)",full);
        Assert.Contains("page.ProvesCellWrites(floor,receiptWindow,exactFifo:true",full);
        Assert.Contains("effects.Last.ContainsKey(t.Id)",full);
        Assert.Contains("values.Values.Concat(effects.FormulaMaps.Values)",full);
        Assert.Contains("FinancialRootOperand(operand,delta.Target.Field)",full);
        Assert.Contains("MatchesAddressedFinancialRootReceipts(conn,tx,current.Original,operands,",full);
        Assert.DoesNotContain("last.Command.MatchesAddressedFinancialRootReceipt(",full);
    }

}
