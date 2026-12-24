using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedLiteralPriceSeriesTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field="price")=>new(SqlWriteEntity.Position,id,field);

    internal static (SqlFinancialGraphOriginal Basis,EstimateDocument Document,EstimateRow[] Rows) Basis(string raw="{}",bool fixedOnly=false)
    {
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var nonce=Guid.NewGuid().ToString("N");
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        void Header(long id,object? stage,object? target,bool locked,bool rest=false)
        {
            void C(string field,object? value)=>Set(SqlWriteEntity.Contract,id,field,value);
            C("object_id",2L);C("kind","kp");C("stage_of",stage);C("stage_rest",rest);C("stage_sum",target);C("locked",locked);
        }
        Header(1,null,null,false);
        Header(4,1L,100d,true); // fixed non-rest target blocks proportional money refresh
        Header(5,1L,null,false);
        Header(6,1L,null,true); // linked position in a signed/locked stage must be untouched
        Set(SqlWriteEntity.Object,2,"archived",false);
        Set(SqlWriteEntity.System,3,"stage_sys_src",null);
        for(int i=5;i<=6;i++)
            Set(SqlWriteEntity.System,i*10,"contract_id",(long)i);
        var rows=new[]{10,20,30}.Select((id,i)=>new EstimateRow(RowKind.Position,1,i+1,id,false,$"{id}","A","m",
            2m,7m,14m,3m,false,""){SystemId=3,Formulas=raw}).ToArray();
        foreach(var row in rows)
        {
            var id=row.Id;
            var native=new Dictionary<SqlWriteTarget,SqlWriteValue>
            {
                [P(id,"system_id")]=V(3L),[P(id,"parent_id")]=V(null),[P(id,"stage_src")]=V(null),
                [P(id,"out_of_kp")]=V(false),[P(id,"name")]=V(row.Name),[P(id,"unit")]=V(row.Unit),
                [P(id,"catalog_item_id")]=V(null),[P(id,"purchase_price")]=V(3d),[P(id,"formulas")]=V(raw),
                [new(SqlWriteEntity.System,3,"name")]=V("S"),[new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
                [new(SqlWriteEntity.Contract,1,"name")]=V("KP")
            };
            var ctor=typeof(SqlFinancialGraphCommand.AddressedPurchase).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
            proofs.Add(id,(SqlFinancialGraphCommand.AddressedPurchase)ctor.Invoke([owner,nonce,(long)id,native]));
            foreach(var pair in native.Where(p=>p.Key.Field!="catalog_item_id")) cells[pair.Key]=pair.Value;
            cells[P(id,"qty")]=V(2d);cells[P(id)]=V(7d);
        }
        void Link(long id,long root,long sy)
        {
            cells[P(id,"stage_src")]=V(root);cells[P(id,"system_id")]=V(sy);cells[P(id)]=V(7d);
            cells[P(id,"parent_id")]=V(null);cells[P(id,"out_of_kp")]=V(false);
        }
        if(fixedOnly)
        {
            Header(7,1L,null,false,true);Set(SqlWriteEntity.System,70,"contract_id",7L);
            Link(110,10,60);Link(120,20,60);Link(210,30,70);
        }
        else {Link(110,10,50);Link(120,20,50);Link(210,10,60);}
        var basis=new SqlFinancialGraphOriginal(nonce,owner,new(1,cells)){EstimateCells=true,AddressedPurchases=proofs};
        var document=new EstimateDocument(1,"KP","kp","","","",0m,true,false,"",1,rows.Length,rows,rows,
            new(1,"kp","",0m,42m,0m,42m,42m,0m,rows.Length)){MoneyFromStages=true,RoundRows=true};
        return (basis,document,rows);
    }

    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command)=>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Fact]
    public void HistoricalSeriesRequiresTwoDistinctRootsConfirmedChainAndExactParentAndChildProof()
    {
        var (other,linked,rows)=Basis(" { } ");
        var cells=other.Graph.Cells.Where(p=>p.Key.Entity switch
        {
            SqlWriteEntity.Position=>rows.Any(row=>row.Id==p.Key.Id),
            SqlWriteEntity.Contract=>p.Key.Id==1,SqlWriteEntity.System=>p.Key.Id==3,_=>true
        }).ToDictionary();
        var doc=linked with{MoneyFromStages=false};
        var shape=typeof(SqlFinancialGraphCommand.HistoricalKpSale);
        // Model the private Snapshot evidence, not a way to create a runtime capability.
        Type Nested(string name)=>shape.GetNestedType(name,BindingFlags.NonPublic)!;
        object Build(Type t,params object?[] args)=>Activator.CreateInstance(t,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,
            null,args,null)!;
        SqlFinancialGraphOriginal Native(SqlLinkedFinancialGraph.Snapshot graph,string version="v1")
        {
            var rowType=Nested("Row");
            var list=(System.Collections.IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(long),rowType))!;
            foreach(var r in rows)list[(long)r.Id]=Build(rowType,(long)r.Id,3L,V(2d),graph.Cells[P(r.Id)],V(" { } "),null);
            var ranges=Build(Nested("NativeRanges"),new Dictionary<int,string>{{1,"position_id"}});
            return new(other.FixtureNonce,other.Identity,graph){HistoricalSale=(SqlFinancialGraphCommand.HistoricalKpSale)
                Build(shape,Build(Nested("Link"),99L,100L,version),list,ranges)};
        }
        var original=Native(new(1,cells));
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(original,doc)!;
        Assert.NotNull(series);Assert.True(series.IsHistorical);Assert.False(series.IsAddressedOnly);
        Assert.True(series.CanReserve(original,doc,rows[0]));Assert.True(series.CanReserve(original,doc,rows[1]));
        Assert.False(series.CanReserve(original,doc,rows[1] with{}));Assert.False(series.TryLiteral(original,doc,rows[1],"=8+1",out _));
        var session=Guid.NewGuid();var a=series.Prepare(original,doc,rows[0],"8",Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(original,doc,rows[1],"9",Guid.NewGuid(),session,a,new(SqlWriteExecutionState.Unconfirmed)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(original,doc,rows[0],"9",Guid.NewGuid(),session,a,Confirm(a)));
        var b=series.Prepare(original,doc,rows[1],"9",Guid.NewGuid(),session,a,Confirm(a));
        Assert.False(a.PrepareScope(a.Intent).ConflictsWith(b.PrepareScope(b.Intent)));
        var writes=new[]{(a,Confirm(a).Receipt!),(b,Confirm(b).Receipt!)};
        Assert.True(series.CanFollowConfirmed(b,a,Confirm(a),session));
        Assert.False(series.CanFollowConfirmed(b,a,new(SqlWriteExecutionState.Unconfirmed),session));
        Assert.False(series.CanFollowConfirmed(b,a,Confirm(a),Guid.NewGuid()));
        Assert.False(series.CanFollowConfirmed(a,b,Confirm(b),session));
        Assert.Equal(P(rows[0].Id),a.OwnRootOnlyLinkedSaleValue(writes[0].Item2,session)!.Target);
        Assert.Null(a.OwnAddressedLinkedSaleValue(writes[0].Item2,session)); // never broad financial admission
        Assert.Null(a.OwnRootOnlyLinkedSaleValue(writes[1].Item2,session));
        var epoch=original.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);var cursor=new SqlWriteFeedCursor(epoch,12,1,7);
        var page=new SqlWriteFeedPage(cursor,writes.Select((w,i)=>new SqlWriteNotification(w.Item2.OperationId,session,epoch,
            w.Item2.RequestFingerprint,11+i,w.Item2.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray())));
        bool Matches(SqlFinancialGraphOriginal current)=>SqlFinancialGraphCommand.MatchesLinkedPriceSeries(original,writes,current,session,floor,page,cursor);
        Assert.True(Matches(Native(b.ExpectedGraph)));Assert.False(Matches(Native(a.ExpectedGraph)));
        Assert.False(Matches(Native(b.ExpectedGraph,"peer")));
        var peerCells=b.ExpectedGraph.Cells.ToDictionary();peerCells[P(rows[2].Id)]=V(18d);
        Assert.False(Matches(Native(new(1,peerCells)))); // peer price on an untouched root needs the full image
        var peerCursor=new SqlWriteFeedCursor(epoch,13,1,7);
        var peerPage=new SqlWriteFeedPage(peerCursor,page.Notifications.Append(new SqlWriteNotification(Guid.NewGuid(),Guid.NewGuid(),epoch,
            writes[0].Item2.RequestFingerprint,13,[P(rows[2].Id)])));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPriceSeries(original,writes,Native(b.ExpectedGraph),session,floor,peerPage,peerCursor));
        Array.Reverse(writes);Assert.False(Matches(Native(b.ExpectedGraph)));
    }

    [Fact]
    public void LiteralSeriesUsesConfirmedFullGraphChainAndKeepsLockedStageAndOwnInverse()
    {
        var (basis,doc,rows)=Basis();
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc)!;
        Assert.NotNull(series);
        Assert.True(series.CanReserve(basis,doc,rows[0]));
        Assert.False(series.CanReserve(basis,doc,rows[0] with {}));
        Assert.False(series.CanReserve(basis with {},doc,rows[0]));
        Assert.False(series.CanReserve(basis,doc with {},rows[0]));
        Assert.False(series.TryLiteral(basis,doc,rows[0],"=2+3",out _));
        Assert.False(series.TryLiteral(basis,doc,rows[0],"7",out _));
        Assert.True(series.TryLiteral(basis,doc,rows[0],"8",out var a));
        Assert.Equal(V(8d),a!.Desired);
        var session=Guid.NewGuid();
        var first=series.Prepare(basis,doc,rows[0],"8",Guid.NewGuid(),session);
        Assert.Contains(first.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.Equal(V(8d),first.ExpectedGraph.Cells[P(10)]);
        Assert.Equal(V(8d),first.ExpectedGraph.Cells[P(110)]);
        Assert.Equal(V(7d),first.ExpectedGraph.Cells[P(210)]);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),Guid.NewGuid(),first,Confirm(first)));
        var second=series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first,Confirm(first));
        Assert.Same(first.ExpectedGraph,second.Original.Graph);
        Assert.Equal(V(8d),second.ExpectedGraph.Cells[P(110)]);
        Assert.Equal(V(9d),second.ExpectedGraph.Cells[P(120)]);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[0],"12",Guid.NewGuid(),session,second,Confirm(second)));
        var undo=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(first.ExpectedGraph,undo.ExpectedGraph));
        Assert.Equal(V(7d),undo.ExpectedGraph.Cells[P(120)]);
        Assert.Equal(V(7d),basis.Graph.Cells[P(110)]);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("reverse")]
    [InlineData("silent")]
    [InlineData("peer")]
    [InlineData("same-commit")]
    [InlineData("wrong-target")]
    [InlineData("missing")]
    [InlineData("wrong-receipt")]
    [InlineData("different-branch")]
    [InlineData("stale-terminal")]
    [InlineData("wrong-basis")]
    [InlineData("wrong-nonce")]
    [InlineData("wrong-cursor")]
    [InlineData("one")]
    public void FullReadbackNeedsEveryActualOwnedReceiptInItsAcceptedOrder(string mode)
    {
        var (basis,doc,rows)=Basis();
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc)!;
        var session=Guid.NewGuid();var epoch=basis.Identity.ProtocolEpoch;
        var first=series.Prepare(basis,doc,rows[0],"8",Guid.NewGuid(),session);
        var second=mode=="different-branch"
            ? series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session)
            : series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first,Confirm(first));
        var commands=mode=="one" ? new[]{first} : new[]{first,second};
        var writes=commands.Select(c=>(Command:c,Receipt:Confirm(c).Receipt!)).ToArray();
        var notices=writes.Select((w,i)=>new SqlWriteNotification(w.Receipt.OperationId,
            mode=="peer" && i==1?Guid.NewGuid():session,epoch,w.Receipt.RequestFingerprint,
            mode=="same-commit"?11:11+i,
            w.Receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target)
                .Where(t=>mode!="wrong-target" || t.Id!=110).ToArray())).ToArray();
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var cursor=new SqlWriteFeedCursor(epoch,10+writes.Length,1,7);
        var page=new SqlWriteFeedPage(cursor,mode=="missing"?notices.Take(1):notices,
            silentJournalEntries:mode=="silent");
        var current=basis with {Graph=mode=="stale-terminal"?first.ExpectedGraph:commands[^1].ExpectedGraph};
        if(mode=="reverse")Array.Reverse(writes);
        if(mode=="wrong-receipt")writes[1]=(second,writes[0].Receipt);
        if(mode=="wrong-nonce")current=current with {FixtureNonce=Guid.NewGuid().ToString("N")};
        var observed=mode=="wrong-cursor"?new SqlWriteFeedCursor(epoch,cursor.Version+1,1,7):cursor;
        Assert.Equal(mode is "exact" or "one",SqlFinancialGraphCommand.MatchesLinkedPriceSeries(
            mode=="wrong-basis"?basis with {}:basis,writes,current,session,floor,page,observed));
    }

    [Theory]
    [InlineData("no-fixed")]
    [InlineData("signed-stage")]
    [InlineData("linked-act")]
    [InlineData("rest-stage")]
    [InlineData("area")]
    [InlineData("child")]
    [InlineData("missing-native")]
    [InlineData("malformed-map")]
    public void UnprovedRootCannotReserve(string mode)
    {
        var (basis,doc,rows)=Basis();
        var cells=basis.Graph.Cells.ToDictionary();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        switch(mode)
        {
            case "no-fixed":Set(SqlWriteEntity.Contract,4,"stage_sum",null);break;
            case "signed-stage":
                Set(SqlWriteEntity.Act,8,"contract_id",5L);Set(SqlWriteEntity.Act,8,"signed",true);break;
            case "linked-act":Set(SqlWriteEntity.ActLine,8,"position_id",110L);break;
            case "rest-stage":Set(SqlWriteEntity.Contract,5,"stage_rest",true);break;
            case "child":Set(SqlWriteEntity.Position,999,"parent_id",10L);break;
            case "area":
                rows[0]=rows[0] with {IsAreaSummary=true};break;
            case "missing-native":
                basis=basis with {AddressedPurchases=basis.AddressedPurchases!.Where(p=>p.Key!=10).ToDictionary()};break;
            case "malformed-map":
                cells[P(10,"formulas")]=V("invalid");break;
        }
        var actual=basis with {Graph=new(1,cells)};
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(actual,doc);
        Assert.False(series?.CanReserve(actual,doc,rows[0])==true);
        if(mode!="no-fixed") Assert.True(series?.CanReserve(actual,doc,rows[2])==true);
    }

    internal static SqlFinancialGraphCommand.AddressedLinkedSale.Indexes Indexes()
    {
        var ctor=typeof(SqlFinancialGraphCommand.AddressedLinkedSale.Indexes)
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlFinancialGraphCommand.AddressedLinkedSale.Indexes)ctor.Invoke([new[]{
            "IX_s1_subject_stage","ix_positions_stage_src","ix_positions_parent_id","IX_act_position",
            "IX_s1_subject_acts","IX_proc_position","IX_ship_position","IX_move_position"}]);
    }

    [Fact]
    public void NativeFixedOnlySeriesAcceptsTwoBlankMapRootsBeforeAckAndRetainsExactHistory()
    {
        var (basis,doc,rows)=Basis("",fixedOnly:true);
        // Without exact native seek evidence the blank map normalization was
        // never admitted by the old full literal reservation.
        Assert.Null(SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc));
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc,indexes:Indexes());
        Assert.NotNull(series);Assert.True(series.IsAddressedOnly);
        Assert.True(series.CanReserve(basis,doc,rows[0]));
        Assert.True(series.CanReserve(basis,doc,rows[1]));
        Assert.False(series.CanReserve(basis,doc,rows[2])); // Rest copy is not this tested slice
        Assert.True(series.TryLiteral(basis,doc,rows[0],"8",out var a));
        Assert.True(series.TryLiteral(basis,doc,rows[1],"9",out var b));
        var session=Guid.NewGuid();var epoch=basis.Identity.ProtocolEpoch;
        var first=series.Prepare(basis,doc,rows[0],"8",Guid.NewGuid(),session);
        Assert.True(first.IsAddressedLinkedSale);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first,
            new(SqlWriteExecutionState.Unconfirmed)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),Guid.NewGuid(),first,Confirm(first)));
        var second=series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first,Confirm(first));
        Assert.True(second.IsAddressedLinkedSale);Assert.Same(first.ExpectedGraph,second.Original.Graph);
        Assert.Same(basis.Graph.Cells.Keys,second.ExpectedGraph.Cells.Keys);
        Assert.Equal(a!.Desired,second.ExpectedGraph.Cells[P(10)]);
        Assert.Equal(b!.Desired,second.ExpectedGraph.Cells[P(20)]);
        Assert.Equal(V("{}"),second.ExpectedGraph.Cells[P(10,"formulas")]);
        Assert.Equal(V("{}"),second.ExpectedGraph.Cells[P(20,"formulas")]);
        Assert.Equal(V(7d),second.ExpectedGraph.Cells[P(110)]);
        Assert.Equal(V(7d),second.ExpectedGraph.Cells[P(120)]);
        Assert.Equal(V(7d),second.ExpectedGraph.Cells[P(210)]);
        Assert.DoesNotContain(first.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.DoesNotContain(second.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.False(first.PrepareScope(first.Intent).ConflictsWith(second.PrepareScope(second.Intent)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[0],"10",Guid.NewGuid(),session,second,Confirm(second)));
        var canonical=SqlFinancialGraphCommand.CreateCells(basis,"price",new Dictionary<long,string>{{10,"8"},{20,"9"}},Guid.NewGuid(),session);
        Assert.True(SqlLinkedFinancialGraph.Same(canonical.ExpectedGraph,second.ExpectedGraph));

        var writes=new[]{(first,Confirm(first).Receipt!),(second,Confirm(second).Receipt!)};
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var cursor=new SqlWriteFeedCursor(epoch,12,1,7);
        var events=writes.Select((w,i)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(w.Item2,epoch),
            w.Item2.OperationId,session,epoch,w.Item2.RequestFingerprint,11+i)).ToArray();
        var page=new SqlWriteFeedPage(cursor,events);
        Assert.False(page.ProvesCellWrites(floor,writes.Select(w=>w.Item2).ToArray(),exactFifo:true));
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>(basis.AddressedPurchases!);
        proofs[10]=proofs[10].AdvancePriceSeriesRoot(first.ExpectedGraph);
        proofs[20]=proofs[20].AdvancePriceSeriesRoot(second.ExpectedGraph);
        var current=basis with {Graph=second.ExpectedGraph,AddressedPurchases=proofs};
        Assert.True(SqlFinancialGraphCommand.MatchesLinkedPriceSeries(basis,writes,current,session,floor,page,cursor));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPriceSeries(basis,writes,current with {AddressedPurchases=basis.AddressedPurchases},session,floor,page,cursor));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPriceSeries(basis,writes.Reverse().ToArray(),current,session,floor,page,cursor));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPriceSeries(basis,writes,current,session,floor,new(cursor,events,silentJournalEntries:true),cursor));
        var inverse=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.True(inverse.IsAddressedLinkedSale);
        Assert.Equal(V(""),inverse.ExpectedGraph.Cells[P(20,"formulas")]);
        Assert.Equal(V("{}"),inverse.ExpectedGraph.Cells[P(10,"formulas")]);
        Assert.Equal(V(7d),inverse.OwnAddressedLinkedSaleValue(Confirm(inverse).Receipt!,session)!.After);
        Assert.Null(inverse.OwnAddressedLinkedSaleValue(Confirm(inverse).Receipt!,Guid.NewGuid()));
        Assert.True(SqlLinkedFinancialGraph.Same(first.ExpectedGraph,inverse.ExpectedGraph));
    }

    [Fact]
    public void AddressedSelectionNeverMixesTheLegacyFullWriterOrAdmitsPriceFormulaReplacement()
    {
        var (basis,doc,rows)=Basis();
        var full=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc)!;
        Assert.False(full.IsAddressedOnly);Assert.True(full.CanReserve(basis,doc,rows[0]));
        var addressed=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc,indexes:Indexes())!;
        Assert.True(addressed.IsAddressedOnly);
        Assert.False(addressed.CanReserve(basis,doc,rows[0])); // eligible non-rest change remains old protected writer
        Assert.True(addressed.CanReserve(basis,doc,rows[2]));
        var (formulaBasis,formulaDoc,formulaRows)=Basis("{\"price\":\"=3+4\"}",fixedOnly:true);
        Assert.Null(SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(formulaBasis,formulaDoc,indexes:Indexes()));
    }

}
