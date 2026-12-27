using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAddressedPurchaseReadbackTests
{
    [Theory]
    [InlineData("exact",1)]
    [InlineData("clear",1)]
    [InlineData("postimage",1)]
    [InlineData("reverse",0)]
    [InlineData("silent",0)]
    [InlineData("foreign",0)]
    [InlineData("duplicate-root",0)]
    [InlineData("other-basis",0)]
    [InlineData("other-session",0)]
    [InlineData("partial",0)]
    public void GuardedOwnOnlyFifoAdvancesOnlyItsActualRoots(string mode,int expectedReads)
    {
        var (basis,proofs,epoch,session)=CreateBasis();
        var a=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[10],mode=="clear"?"":"8",Guid.NewGuid(),session);
        var b=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[mode=="duplicate-root"?10:20],"9",Guid.NewGuid(),session);
        var cmds=new[]{a,b};
        var writes=cmds.Select(c=>(Adapter:(ISqlWriteAdapter)c,Receipt:Receipt(c))).ToArray();
        var notifications=writes.Select((w,i)=>new SqlWriteNotification(w.Receipt.OperationId,
            mode=="foreign" && i==1 ? Guid.NewGuid() : session,epoch,w.Receipt.RequestFingerprint,11+i,
            w.Receipt.Changes.Where(d=>!d.After.Equals(d.Before)).Select(d=>d.Target).ToArray())).ToArray();
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,12,1,7),notifications,more:mode=="partial",silentJournalEntries:mode=="silent");
        if(mode=="reverse")Array.Reverse(writes);
        int reads=0;
        var result=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(mode=="other-basis"?basis with {}:basis,
            floor,page,writes,mode=="other-session"?Guid.NewGuid():session,expected=>
            {
                reads++;
                return mode!="postimage" && expected.Count==2 &&
                    expected[10].SameNative(proofs[10].Advance(a.ExpectedGraph)) &&
                    expected[20].SameNative(proofs[20].Advance(b.ExpectedGraph));
            });
        Assert.Equal(expectedReads,reads);
        if(mode is not ("exact" or "clear")){Assert.Null(result);return;}
        Assert.NotNull(result);
        var posted=result!.Original;
        Assert.Equal(V(mode=="clear"?null:8d),posted.Graph.Cells[new(SqlWriteEntity.Position,10,"purchase_price")]);
        Assert.Equal(V(9d),posted.Graph.Cells[new(SqlWriteEntity.Position,20,"purchase_price")]);
        Assert.Same(proofs[30],posted.AddressedPurchases![30]);
        Assert.Equal(V(7d),basis.Graph.Cells[new(SqlWriteEntity.Position,10,"purchase_price")]);
        Assert.True(result.Operations.SetEquals(writes.Select(w=>w.Receipt.OperationId)));
        Assert.All(writes,w=>Assert.True(((SqlFinancialGraphCommand)w.Adapter).MatchesAddressedPurchaseReceipt(posted,w.Receipt,session)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkedPurchaseReusesPreparedGraphOnlyAfterTerminalProof(bool terminalMatches)
    {
        var (basis,proofs,epoch,session)=CreateBasis(2500);
        var command=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[10],"8",Guid.NewGuid(),session);
        var receipt=Receipt(command);
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,11,1,7),
            [new(receipt.OperationId,session,epoch,receipt.RequestFingerprint,11,[Target(10)])]);
        int reads=0;
        var result=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(basis,floor,page,[(command,receipt)],session,roots=>
        {
            reads++;
            Assert.Equal(10L,Assert.Single(roots).Key);
            return terminalMatches;
        });
        Assert.Equal(1,reads);
        Assert.Equal(V(7d),basis.Graph.Cells[Target(10)]);
        if(!terminalMatches){Assert.Null(result);return;}
        Assert.NotNull(result);
        Assert.Same(command.ExpectedGraph,result.Original.Graph);
        Assert.Same(proofs[25000],result.Original.AddressedPurchases![25000]);
        Assert.True(command.MatchesAddressedPurchaseReceipt(result.Original,receipt,session));

        // A later disjoint price must survive own Undo of the reused singleton.
        var next=SqlFinancialGraphCommand.CreateAddressedPurchase(result.Original,proofs[20],"9",Guid.NewGuid(),session);
        var nextReceipt=Receipt(next);
        SqlWriteFeedPage Page(SqlWriteReceipt own,long version,long id)=>new(new(epoch,version,1,7),
            [new(own.OperationId,session,epoch,own.RequestFingerprint,version,[Target(id)])]);
        var secondPage=Page(nextReceipt,12,20);
        var second=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(result.Original,page.Cursor,secondPage,
            [(next,nextReceipt)],session,roots=>roots.Count==1 && roots.ContainsKey(20));
        Assert.NotNull(second);
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var undo=Receipt(inverse);
        var restored=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(second.Original,secondPage.Cursor,Page(undo,13,10),
            [(inverse,undo)],session,roots=>Assert.Single(roots).Value.SameNative(proofs[10]),history:true);
        Assert.NotNull(restored);
        Assert.Equal(V(7d),restored.Original.Graph.Cells[Target(10)]);
        Assert.Equal(V(9d),restored.Original.Graph.Cells[Target(20)]);
        Assert.True(inverse.MatchesAddressedPurchaseReceipt(restored.Original,undo,session));
    }

    [Theory]
    [InlineData(null,"8")]
    [InlineData("","8")]
    [InlineData("  \t ","8")]
    [InlineData("{}","8")]
    [InlineData(" { \"qty\":\"=2*4\", \"price\":\"=1+2\" } ","8")]
    [InlineData("","")]
    [InlineData(null,"")]
    public void LiteralAddressedPurchasePreservesRawMapThroughOwnReceiptAndInverse(string? raw,string input)
    {
        var (basis,proofs,epoch,session)=CreateBasis(formulaMap:raw);
        var map=Target(10,"formulas");var price=Target(10);var before=V(raw);
        var desired=V(input.Length==0?null:8d);
        var proof=proofs[10];
        Assert.True(proof.AllowsLiteral(basis,input));
        Assert.False(proof.AllowsLiteral(basis,"7"));
        Assert.False(proof.AllowsLiteral(basis,"=2*4"));
        var command=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proof,input,Guid.NewGuid(),session);
        Assert.True(command.IsAddressedPurchase);
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.Equal(new SqlWriteChange(price,V(7d),desired),command.Intent.Changes.Single(c=>c.Target==price));
        Assert.Equal(new SqlWriteChange(map,before,before),command.Intent.Changes.Single(c=>c.Target==map));
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChange(basis.Graph,command.ExpectedGraph,new(price,V(7d),desired)));
        Assert.Equal(before,command.ExpectedGraph.Cells[map]);
        var receipt=Receipt(command);
        Assert.Equal(before,receipt.Changes.Single(c=>c.Target==map).Before);
        Assert.Equal(before,receipt.Changes.Single(c=>c.Target==map).After);
        SqlWriteFeedPage Page(SqlWriteReceipt own,long version)=>new(new(epoch,version,1,7),
            [new(own.OperationId,session,epoch,own.RequestFingerprint,version,[price])]);
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var page=Page(receipt,11);
        var current=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(basis,floor,page,[(command,receipt)],session,
            roots=>roots.Count==1&&roots[10].SameNative(proof.Advance(command.ExpectedGraph)))!.Original;
        Assert.Equal(before,current.Graph.Cells[map]);
        Assert.True(command.MatchesAddressedPurchaseReceipt(current,receipt,session));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.Equal(new SqlWriteChange(map,before,before),inverse.Intent.Changes.Single(c=>c.Target==map));
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,inverse.ExpectedGraph));
        var undo=Receipt(inverse);
        var restored=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(current,page.Cursor,Page(undo,12),
            [(inverse,undo)],session,roots=>roots.Count==1&&roots[10].SameNative(proof),history:true)!.Original;
        Assert.True(inverse.MatchesAddressedPurchaseReceipt(restored,undo,session));
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,restored.Graph));
        Assert.Equal(before,restored.Graph.Cells[map]);
        // A different raw representation is stale, even when logically empty.
        var stale=basis with {Graph=basis.Graph.ProjectCell(new(map,before,V(raw=="{}"?" { } ":"{}")))};
        Assert.False(proof.AllowsLiteral(stale,input));
        Assert.False(proof.AllowsLiteral(basis with {Identity=basis.Identity with {Locked=true}},input));
        Assert.False(proof.AllowsLiteral(basis with {FixtureNonce=Guid.NewGuid().ToString("N")},input));
    }

    [Theory]
    [InlineData("{\"purchase_price\":\"=2*4\"}")]
    [InlineData("{\"purchase_price\":null}")]
    [InlineData("{\"purchase_price\":7}")]
    [InlineData("{\"Purchase_Price\":\"=2*4\"}")]
    [InlineData("{\"qty\":\"=1+2\",\"qty\":\"=3+4\"}")]
    [InlineData("{\"qty\":\"=1+2\",\"QTY\":\"=3+4\"}")]
    [InlineData("{broken")]
    [InlineData("[]")]
    public void LiteralAddressedPurchaseRefusesExistingOrAmbiguousFormulaMap(string raw)
    {
        var (basis,proofs,_,session)=CreateBasis(formulaMap:raw);
        var proof=proofs[10];
        Assert.False(proof.AllowsLiteral(basis,"8"));
        var failure=Record.Exception(()=>SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proof,"8",Guid.NewGuid(),session));
        Assert.True(failure is ArgumentException or InvalidDataException or SqlWriteDependencyException);
        Assert.Equal(V(raw),basis.Graph.Cells[Target(10,"formulas")]);
    }

    private static (SqlFinancialGraphOriginal Basis,Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase> Proofs,Guid Epoch,Guid Session) CreateBasis(int roots=3,string? formulaMap="{}")
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(1,2,epoch,"","kp",8,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>();
        foreach (long id in Enumerable.Range(1,roots).Select(i=>(long)i*10))
        {
            var native=new Dictionary<SqlWriteTarget,SqlWriteValue>{
                [new(SqlWriteEntity.Position,id,"system_id")]=V(3L),
                [new(SqlWriteEntity.Position,id,"parent_id")]=V(null),[new(SqlWriteEntity.Position,id,"stage_src")]=V(null),
                [new(SqlWriteEntity.Position,id,"out_of_kp")]=V(false),[new(SqlWriteEntity.Position,id,"name")]=V("A"),
                [new(SqlWriteEntity.Position,id,"unit")]=V("m"),[new(SqlWriteEntity.Position,id,"catalog_item_id")]=V(null),
                [new(SqlWriteEntity.Position,id,"purchase_price")]=V(7d),[new(SqlWriteEntity.Position,id,"formulas")]=V(formulaMap),
                [new(SqlWriteEntity.System,3,"name")]=V("S"),[new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
                [new(SqlWriteEntity.Contract,1,"name")]=V("KP")};
            // No public factory for forging SQL authority; exercise the real writer/receipt against a frozen fixture.
            var constructor=typeof(SqlFinancialGraphCommand.AddressedPurchase).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
            proofs.Add(id,(SqlFinancialGraphCommand.AddressedPurchase)constructor.Invoke([owner,nonce,id,native]));
            foreach(var pair in native.Where(p=>p.Key.Field!="catalog_item_id")) cells[pair.Key]=pair.Value;
        }
        cells[new(SqlWriteEntity.Contract,4,"stage_of")]=V(1L);
        var basis=new SqlFinancialGraphOriginal(nonce,owner,new(1,cells)){EstimateCells=true,AddressedPurchases=proofs};
        return (basis,proofs,epoch,session);
    }

    private static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
    private static SqlWriteReceipt Receipt(SqlFinancialGraphCommand c)=>new(c.Intent,
        c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
    private static SqlWriteTarget Target(long id,string field="purchase_price")=>new(SqlWriteEntity.Position,id,field);

    [Theory]
    [InlineData("exact")]
    [InlineData("clear")]
    [InlineData("foreign")]
    [InlineData("silent")]
    [InlineData("other-owner")]
    [InlineData("other-session")]
    [InlineData("foreign-formula")]
    [InlineData("stale-price")]
    [InlineData("forward-only")]
    [InlineData("history-burst")]
    [InlineData("terminal")]
    public void OwnInverseSharesTheNewDisplayedBasisWithoutRewindingDisjointPurchases(string mode)
    {
        var (basis,proofs,epoch,session)=CreateBasis();
        var a=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[10],"8",Guid.NewGuid(),session);
        var b=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[20],mode=="clear"?"":"9",Guid.NewGuid(),session);

        SqlWriteFeedCursor Cursor(long version)=>new(epoch,version,1,7);
        SqlWriteFeedPage Page(long from,bool silent,params SqlFinancialGraphCommand[] commands)=>new(Cursor(from+commands.Length),
            commands.Select((c,i)=>new SqlWriteNotification(c.Intent.OperationId,mode=="foreign" && from>10?Guid.NewGuid():session,
                epoch,c.Intent.RequestFingerprint,from+i+1,Receipt(c).Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())),
            silentJournalEntries:silent);
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt) Ticket(SqlFinancialGraphCommand c)=>(c,Receipt(c));
        SqlFinancialGraphCommand Reverse(SqlFinancialGraphCommand c)=>c.CreateInverse(session,
            new(SqlWriteExecutionState.ConfirmedApplied,Receipt(c)),Guid.NewGuid());
        var displayed=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(basis,Cursor(10),Page(10,false,a,b),
            [Ticket(a),Ticket(b)],session,_=>true)!.Original;
        Assert.Equal(V(8d),displayed.Graph.Cells[Target(10)]);
        Assert.Equal(V(mode=="clear"?null:9d),displayed.Graph.Cells[Target(20)]);
        var undoB=Reverse(b);
        Assert.NotSame(undoB.Original,displayed);
        Assert.Null(undoB.OwnAddressedPurchase(displayed,Receipt(undoB),session)); // never join forward lease

        var source=mode switch
        {
            "other-owner"=>displayed with { Identity=displayed.Identity with {CompanyId=9L} },
            "foreign-formula"=>displayed with { Graph=displayed.Graph.ProjectCell(new(Target(20,"formulas"),V("{}"),V("{\"purchase_price\":\"=3+6\"}"))) },
            "stale-price"=>displayed with { Graph=displayed.Graph.ProjectCell(new(Target(20),V(9d),V(15d))) },
            _=>displayed
        };
        var undoA=Reverse(a);
        SqlFinancialGraphCommand[] steps=mode=="history-burst"?[undoB,undoA]:[undoB];
        int reads=0;
        var restored=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(source,Cursor(12),Page(12,mode=="silent",steps),
            steps.Select(Ticket).ToArray(),mode=="other-session"?Guid.NewGuid():session,fresh=>
            {
                reads++;
                return mode!="terminal" && fresh.Count==1 && fresh[20].SameNative(proofs[20]);
            },history:mode!="forward-only");
        if(mode is not ("exact" or "clear"))
        {
            Assert.Null(restored);
            Assert.Equal(mode=="terminal"?1:0,reads);
            return;
        }
        Assert.NotNull(restored);
        Assert.Equal(1,reads);
        Assert.Equal(V(8d),restored!.Original.Graph.Cells[Target(10)]); // unrelated A remains
        Assert.Equal(V(7d),restored.Original.Graph.Cells[Target(20)]);
        Assert.Same(displayed.AddressedPurchases![10],restored.Original.AddressedPurchases![10]);
        Assert.True(undoB.MatchesAddressedPurchaseReceipt(restored.Original,Receipt(undoB),session));

        var redoB=Reverse(undoB);
        var reapplied=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(restored.Original,Cursor(13),Page(13,false,redoB),
            [Ticket(redoB)],session,fresh=>fresh[20].SameNative(displayed.AddressedPurchases![20]),history:true)!;
        Assert.Equal(V(mode=="clear"?null:9d),reapplied.Original.Graph.Cells[Target(20)]);
        Assert.Equal(V(8d),reapplied.Original.Graph.Cells[Target(10)]);
        var last=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(reapplied.Original,Cursor(14),Page(14,false,undoA),
            [Ticket(undoA)],session,fresh=>fresh[10].SameNative(proofs[10]),history:true)!;
        Assert.Equal(V(7d),last.Original.Graph.Cells[Target(10)]);
        Assert.Equal(V(mode=="clear"?null:9d),last.Original.Graph.Cells[Target(20)]);
        Assert.True(last.Operations.SetEquals([undoA.Intent.OperationId]));
        Assert.Equal(V(8d),displayed.Graph.Cells[Target(10)]);
    }

    [Theory]
    [InlineData("exact",1,1)]
    [InlineData("note-first",1,1)]
    [InlineData("clear",1,1)]
    [InlineData("purchase-refused",1,0)]
    [InlineData("postimage",1,1)]
    [InlineData("missing-note",1,1)]
    [InlineData("extra-note",1,1)]
    [InlineData("duplicate-note",1,1)]
    [InlineData("note-owner-changed",1,1)]
    [InlineData("stale-note-original",0,0)]
    [InlineData("foreign",0,0)]
    [InlineData("silent",0,0)]
    [InlineData("subset",0,0)]
    [InlineData("reverse",0,0)]
    [InlineData("overlap",0,0)]
    [InlineData("note-only",0,0)]
    [InlineData("history",0,0)]
    public void MixedSeriesProvesEveryReceiptInOneWindowBeforeEitherProjection(string mode,int expectedPurchaseReads,int expectedNoteReads)
    {
        var (basis,proofs,epoch,session)=CreateBasis(31);
        var notes=new Dictionary<long,SqlNoteWriteBaseline>();
        var terminal=new Dictionary<long,SqlNoteWriteBaseline>();
        var writes=new List<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>();
        for(int i=0;i<15;i++)
        {
            long purchaseId=(2*i+1)*10;
            long noteId=mode=="overlap" && i==0?purchaseId:purchaseId+10;
            var purchase=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[purchaseId],"8",Guid.NewGuid(),session);
            var original=NativeNote(noteId,basis.Identity,"before");
            var note=SqlSchema32NoteCommand.Create(basis.FixtureNonce,original,Guid.NewGuid(),session,mode=="clear" && i==0?"":"after");
            notes.Add(noteId,original);
            var receipt=new SqlWriteReceipt(note.Intent,note.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
            terminal.Add(noteId,original.WithConfirmedValue(receipt.Changes.Single().After));
            Assert.Equal<long?>(noteId,SqlFinancialGraphCommand.AddressedNoteTarget(basis,note,notes));
            Assert.NotNull(SqlFinancialGraphCommand.OwnAddressedNote(basis,note,receipt,session,notes));
            if(mode=="note-first") writes.Add((note,receipt));
            if(mode!="note-only") writes.Add((purchase,Receipt(purchase)));
            if(mode!="note-first") writes.Add((note,receipt));
        }
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,10+writes.Count,1,7),
            writes.Select((w,i)=>new SqlWriteNotification(w.Receipt.OperationId,
                mode=="foreign" && i==3?Guid.NewGuid():session,epoch,w.Receipt.RequestFingerprint,11+i,
                w.Receipt.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())),
            silentJournalEntries:mode=="silent");
        if(mode=="subset") writes.RemoveAll(w=>w.Adapter is SqlSchema32NoteCommand);
        if(mode=="reverse") writes.Reverse();
        if(mode=="stale-note-original") notes[20]=notes[20].WithConfirmedValue(V("stale"));
        var actual=terminal.Values.ToList();
        if(mode=="postimage") actual[0]=actual[0].WithConfirmedValue(V("peer"));
        if(mode=="missing-note") actual.RemoveAt(0);
        if(mode=="extra-note") actual.Add(NativeNote(310,basis.Identity,"untouched"));
        if(mode=="duplicate-note") actual.Add(actual[0]);
        if(mode=="note-owner-changed") actual[0]=NativeNote(actual[0].PositionId,basis.Identity with {CompanyId=9L},"after");
        int purchaseReads=0,noteReads=0;
        var read=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(basis,floor,page,writes,session,expected=>
        {
            purchaseReads++;
            Assert.Equal(15,expected.Count);
            Assert.All(expected.Keys,id=>Assert.Equal(1L,id/10%2));
            return mode!="purchase-refused";
        },history:mode=="history",notes:notes,readNotes:ids=>
        {
            noteReads++;
            Assert.True(ids.ToHashSet().SetEquals(terminal.Keys));
            return actual;
        });
        Assert.Equal(expectedPurchaseReads,purchaseReads);
        Assert.Equal(expectedNoteReads,noteReads);
        if(mode is not ("exact" or "note-first" or "clear"))
        {
            Assert.Null(read);
            Assert.Equal(V(7d),basis.Graph.Cells[Target(10)]);
            Assert.Same(proofs[10],basis.AddressedPurchases![10]);
            return;
        }
        Assert.NotNull(read);
        Assert.Equal(15,read!.Values.Count);
        Assert.NotNull(read.Notes);
        Assert.Equal(15,read.Notes!.Count);
        Assert.True(read.Operations.SetEquals(writes.Select(w=>w.Receipt.OperationId)));
        foreach(var (adapter,receipt) in writes)
        {
            if(adapter is SqlFinancialGraphCommand purchase)
                Assert.True(purchase.MatchesAddressedPurchaseReceipt(read.Original,receipt,session));
            else
                Assert.True(((SqlSchema32NoteCommand)adapter).MatchesEstimateTextReadback(receipt,read.Notes[receipt.Changes.Single().Target.Id]));
        }
        Assert.Equal(V(8d),read.Original.Graph.Cells[Target(10)]);
        Assert.Equal(V(7d),read.Original.Graph.Cells[Target(20)]);
        Assert.Equal(V("before"),notes[20].OriginalNote);
        Assert.Same(proofs[20],read.Original.AddressedPurchases![20]);
        Assert.Same(proofs[310],read.Original.AddressedPurchases![310]);
        Assert.Equal(V(7d),basis.Graph.Cells[Target(10)]);
    }

    [Theory]
    [InlineData("exact",1,1)]
    [InlineData("clear",1,1)]
    [InlineData("foreign",0,0)]
    [InlineData("silent",0,0)]
    [InlineData("partial",0,0)]
    [InlineData("session",0,0)]
    [InlineData("epoch",0,0)]
    [InlineData("stale-note",0,0)]
    [InlineData("missing-root",0,0)]
    [InlineData("signed-act",0,0)]
    [InlineData("unsigned-act",0,0)]
    [InlineData("locked-stage",0,0)]
    [InlineData("foreign-stage",0,0)]
    [InlineData("missing-state",0,0)]
    [InlineData("archive",0,0)]
    [InlineData("native-terms",1,0)]
    [InlineData("native-note",1,1)]
    [InlineData("missing-note",1,1)]
    public void SingleLinkedNoteReusesTheExactGraphAndOwnHistoryOnlyWithWholeNativeProof(string mode,int expectedRootReads,int expectedNoteReads)
    {
        var (basis,proofs,epoch,session)=CreateBasis();
        var cells=basis.Graph.Cells.ToDictionary();
        SqlWriteTarget C(long id,string field)=>new(SqlWriteEntity.Contract,id,field);
        foreach(long id in new[]{1L,4L})
        {
            cells[C(id,"object_id")]=V(id==4L && mode=="foreign-stage"?99L:2L);
            cells[C(id,"locked")]=V(id==4L && mode=="locked-stage");
            cells[C(id,"kind")]=V("kp");
        }
        cells[C(1,"stage_of")]=V(null);
        cells[new(SqlWriteEntity.Object,2,"archived")]=V(mode=="archive");
        if(mode=="missing-state")cells.Remove(C(4,"locked"));
        if(mode is "signed-act" or "unsigned-act")cells[new(SqlWriteEntity.Act,9,"signed")]=V(mode=="signed-act");
        basis=basis with {Graph=new(1,cells),AddressedPurchases=mode=="missing-root"?new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>():proofs};
        var before=NativeNote(10L,basis.Identity,"before");
        var note=SqlSchema32NoteCommand.Create(basis.FixtureNonce,before,Guid.NewGuid(),session,mode=="clear"?"":"after");
        SqlWriteReceipt ReceiptOf(SqlSchema32NoteCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var receipt=ReceiptOf(note);
        var after=before.WithConfirmedValue(receipt.Changes.Single().After);
        Guid readEpoch=mode=="epoch"?Guid.NewGuid():epoch;
        SqlWriteFeedCursor Cursor(long version)=>new(readEpoch,version,1,7);
        SqlWriteFeedPage Page(long from,SqlWriteReceipt own)=>new(Cursor(from+1),
            [new(mode=="foreign"?Guid.NewGuid():own.OperationId,session,Cursor(from).ProtocolEpoch,own.RequestFingerprint,from+1,[own.Changes.Single().Target])],
            more:mode=="partial",silentJournalEntries:mode=="silent");
        int roots=0,notes=0;
        var verified=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(basis,Cursor(10),Page(10,receipt),[(note,receipt)],
            mode=="session"?Guid.NewGuid():session,expected=>
            {
                roots++;
                Assert.Same(proofs[10],Assert.Single(expected).Value);
                return mode!="native-terms";
            },notes:new Dictionary<long,SqlNoteWriteBaseline>{{10L,mode=="stale-note"?before.WithConfirmedValue(V("peer")):before}},readNotes:ids=>
            {
                notes++;
                Assert.Equal(10L,Assert.Single(ids));
                return mode=="missing-note"?[]:[mode=="native-note"?after.WithConfirmedValue(V("peer")):after];
            });
        Assert.Equal(expectedRootReads,roots);
        Assert.Equal(expectedNoteReads,notes);
        if(mode is not ("exact" or "clear")){Assert.Null(verified);return;}
        Assert.NotNull(verified);
        Assert.Same(basis,verified.Original);
        Assert.Same(basis.Graph,verified.Original.Graph);
        Assert.Empty(verified.Values);
        Assert.Same(after,verified.Notes![10]);
        Assert.True(verified.Operations.SetEquals([receipt.OperationId]));
        Assert.Equal(V("before"),before.OriginalNote);

        var inverse=note.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var undo=ReceiptOf(inverse);
        var restored=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(verified.Original,Cursor(11),Page(11,undo),[(inverse,undo)],session,
            expected=>ReferenceEquals(expected[10],proofs[10]),history:true,notes:verified.Notes,readNotes:_=>[before]);
        Assert.NotNull(restored);
        Assert.Same(basis,restored.Original);
        Assert.Same(before,restored.Notes![10]);
        var redo=inverse.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,undo),Guid.NewGuid());
        var reapplied=ReceiptOf(redo);
        var redone=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(restored.Original,Cursor(12),Page(12,reapplied),[(redo,reapplied)],session,
            expected=>ReferenceEquals(expected[10],proofs[10]),history:true,notes:restored.Notes,readNotes:_=>[after]);
        Assert.NotNull(redone);
        Assert.Same(basis,redone.Original);
        Assert.Same(after,redone.Notes![10]);
    }

    [Fact]
    public void AddressedPurchaseStrictOwnerImpliesEstimateCellOwnerAndIsReadOnlyOnce()
    {
        // The only two differences from the previous broader query admit MORE numbered
        // main/base records. A new independent predicate must be reviewed before reuse.
        const string extraMain=" OR (r.kind=N'main' AND r.id=c.id AND r.base_contract_id IS NULL AND DATALENGTH(r.annex_number) BETWEEN 2 AND 400)";
        const string widerBase="DATALENGTH(b.annex_number) BETWEEN 0 AND 400";
        var broader=SqlSectionOrderOriginal.EstimateCellIdentitySql;
        Assert.Contains(extraMain,broader);
        Assert.Contains(widerBase,broader);
        Assert.Equal(SqlSectionOrderOriginal.RenameOrderIdentitySql,broader
            .Replace(extraMain,"",StringComparison.Ordinal)
            .Replace(widerBase,"DATALENGTH(b.annex_number)=0",StringComparison.Ordinal));

        var core=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db",
            "SqlFinancialGraphCommand.AddressedPurchaseReadback.cs"));
        var gate=core.Split("internal static AddressedPurchaseSeries? ReadOwnAddressedPurchaseSeries(")[1]
            .Split("internal static bool IsSingleAddressedNoteReadback")[0];
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,tx)",gate);
        Assert.Equal(1,gate.Split("ReadOwnedIdentity(",StringSplitOptions.None).Length-1);
        Assert.Contains("renameAndOrder:true)==basis.Identity &&",gate);
        Assert.Contains("AddressedPurchase.ConfirmSeries(conn,tx,basis,expected,token)",gate);
        var app=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseReadback.cs");
        Assert.Contains("identity.Owner!=prior.Original.Identity",app);
        Assert.Contains("SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token)",app);
        Assert.DoesNotContain("ReadOwnedIdentity(",app);
        Assert.DoesNotContain("ReadEstimateCellIdentity(",gate+app);
    }

    [Fact]
    public void LinkedSingleNoteUsesTheExistingSparsePurchaseProjectionBeforeFullRead()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var load=App("EstimateView.ScopedDiscount.cs");
        var branch=load.Split("bool addressedNoteOnly=")[1].Split("bool companySingle=")[0];
        Assert.Contains("HistoryOwnerCurrent:true",branch);
        Assert.Contains("ReferenceEquals(addressedNoteReceipt,ownNoteHistory.Receipt)",branch);
        Assert.Contains("!checkpoint.HistoryLost && enabled.SetEquals(probeKinds!)",branch);
        Assert.Contains("history:addressedHistory || addressedNoteHistory",branch);
        Assert.Contains("!addressedHistory && !addressedNoteOnly",branch);
        Assert.Contains("historicalSparse is not null?null:companySparse?.Financial ?? retainedHeaderFinancial ?? retainedSystemFinancial ?? retainedMixedSupplierFinancial ?? ReadScopedFinancialBasisForMarkupPublication",load);
        var projection=App("EstimateView.AddressedPurchaseReadback.cs");
        Assert.Contains("noteOnly && !sparse.Document.MoneyFromStages",projection);
        Assert.Contains("SqlFinancialGraphCommand.ReadOwnAddressedPurchaseSeries",projection);
        Assert.Contains("ProjectOwnPurchaseReadback(sparse,identity,prior",projection);
        Assert.Contains("old.Note!=(original.OriginalNote.Value as string",projection);
        Assert.Contains("var nextRow=(old with {Note=note.OriginalNote.Value as string",projection);
        Assert.Equal(2,projection.Split(".ConfirmUnchangedSaleReadback(old,prior.Original.Graph,terminal.Graph)",StringSplitOptions.None).Length-1);
    }

    private static SqlNoteWriteBaseline NativeNote(long id,SqlSectionIdentity owner,string? text)
    {
        using var rows=new DataTable();
        foreach(var type in new[]{typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),
            typeof(long),typeof(string),typeof(string),typeof(string),typeof(string),typeof(long)})
            rows.Columns.Add("c"+rows.Columns.Count,type);
        rows.Rows.Add(owner.ProtocolEpoch,3L,owner.ObjectId,"A","m",DBNull.Value,(object?)text??DBNull.Value,"KP","S","",DBNull.Value);
        using var reader=rows.CreateDataReader();reader.Read();
        return new(reader,owner.ContractId,id,schema32Fixture:true,field:"note",parentOrdinal:10,estimateScalarOnly:true,noteOwner:owner);
    }
}
