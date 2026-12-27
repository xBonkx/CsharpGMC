using System.Reflection;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAddressedLinkedSaleTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field="price")=>new(SqlWriteEntity.Position,id,field);
    private static SqlFinancialGraphCommand.AddressedLinkedSale.Indexes Indexes()
    {
        // Native admission has no public constructor; the unit tests exercise
        // the intended plan without pretending to have executed SQL metadata.
        var ctor=typeof(SqlFinancialGraphCommand.AddressedLinkedSale.Indexes)
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlFinancialGraphCommand.AddressedLinkedSale.Indexes)ctor.Invoke([new[]{
            "IX_s1_subject_stage","ix_positions_stage_src","ix_positions_parent_id","IX_act_position",
            "IX_s1_subject_acts","IX_proc_position","IX_ship_position","IX_move_position"}]);
    }
    private static SqlFinancialGraphOriginal Basis(string? rawFormulas="{}")
    {
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var nonce=Guid.NewGuid().ToString("N");
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        void Header(long id,object? stage,object? target,bool locked,bool rest=false)
        {
            void C(string field,object? value)=>Set(SqlWriteEntity.Contract,id,field,value);
            C("object_id",2L);C("kind","kp");C("stage_of",stage);C("stage_rest",rest);C("stage_sum",target);C("locked",locked);
        }
        Header(1,null,null,false);Header(4,1L,100d,true);Header(5,1L,null,false);Header(6,1L,null,true);
        Set(SqlWriteEntity.Object,2,"archived",false);
        Set(SqlWriteEntity.System,3,"stage_sys_src",null);
        for(int i=4;i<=6;i++)Set(SqlWriteEntity.System,i*10,"contract_id",(long)i);
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>();
        foreach(long id in new[]{10L,20L})
        {
            var native=new Dictionary<SqlWriteTarget,SqlWriteValue>
            {
                [P(id,"system_id")]=V(3L),[P(id,"parent_id")]=V(null),[P(id,"stage_src")]=V(null),
                [P(id,"out_of_kp")]=V(false),[P(id,"name")]=V("A"),[P(id,"unit")]=V("m"),
                [P(id,"catalog_item_id")]=V(null),[P(id,"purchase_price")]=V(3d),[P(id,"formulas")]=V(rawFormulas),
                [new(SqlWriteEntity.System,3,"name")]=V("S"),[new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
                [new(SqlWriteEntity.Contract,1,"name")]=V("KP")
            };
            var ctor=typeof(SqlFinancialGraphCommand.AddressedPurchase).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
            proofs.Add(id,(SqlFinancialGraphCommand.AddressedPurchase)ctor.Invoke([owner,nonce,id,native]));
            foreach(var pair in native.Where(p=>p.Key.Field!="catalog_item_id"))cells[pair.Key]=pair.Value;
            cells[P(id,"qty")]=V(2d);cells[P(id)]=V(7d);
        }
        void Link(long id,long root,long sy,object? amount)
        {
            cells[P(id,"stage_src")]=V(root);cells[P(id,"system_id")]=V(sy);cells[P(id)]=V(amount);
            cells[P(id,"parent_id")]=V(null);cells[P(id,"out_of_kp")]=V(false);
        }
        Link(110,10,50,8d); // eligible but already desired
        Link(120,10,50,null); // SQL <> UNKNOWN; no price DML
        Link(130,10,40,9d); // fixed stage excluded
        Link(140,10,60,11d); // locked stage excluded
        return new(nonce,owner,new(1,cells)){EstimateCells=true,AddressedPurchases=proofs};
    }
    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command)=>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Fact]
    public void ZeroCopySaleMatchesFullCanonicalGraphAndLocksOnlyItsExactRange()
    {
        var basis=Basis();var indexes=Indexes();var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,indexes,10,"8",Guid.NewGuid(),session);
        Assert.True(command.IsAddressedLinkedSale);
        var full=SqlFinancialGraphCommand.CreateCells(basis,"price",new Dictionary<long,string>{{10,"8"}},Guid.NewGuid(),session);
        Assert.True(SqlLinkedFinancialGraph.Same(full.ExpectedGraph,command.ExpectedGraph));
        Assert.Equal(full.Intent.Changes.ToArray(),command.Intent.Changes.ToArray());
        var scope=command.PrepareScope(command.Intent);
        bool Holds(SqlWriteEntity e,long id,SqlWriteScopeRole role,SqlWriteLockMode mode,string? field=null)=>
            scope.Requests.Any(r=>r.Key==new SqlWriteScopeKey(e,id,role,field) && r.Mode==mode);
        Assert.True(Holds(SqlWriteEntity.Position,10,SqlWriteScopeRole.Field,SqlWriteLockMode.Exclusive,"price"));
        Assert.True(Holds(SqlWriteEntity.Position,10,SqlWriteScopeRole.Field,SqlWriteLockMode.Exclusive,"formulas"));
        Assert.True(Holds(SqlWriteEntity.Position,110,SqlWriteScopeRole.Field,SqlWriteLockMode.Shared,"price"));
        Assert.True(Holds(SqlWriteEntity.Position,120,SqlWriteScopeRole.Field,SqlWriteLockMode.Shared,"price"));
        Assert.False(Holds(SqlWriteEntity.Position,130,SqlWriteScopeRole.Field,SqlWriteLockMode.Shared,"price"));
        Assert.False(Holds(SqlWriteEntity.Position,140,SqlWriteScopeRole.Field,SqlWriteLockMode.Shared,"price"));
        Assert.False(Holds(SqlWriteEntity.Position,20,SqlWriteScopeRole.Membership,SqlWriteLockMode.Shared));
        foreach(long id in new[]{1L,4L,5L,6L})
            Assert.True(Holds(SqlWriteEntity.Contract,id,SqlWriteScopeRole.State,SqlWriteLockMode.Shared));
        var other=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,indexes,20,"9",Guid.NewGuid(),session);
        Assert.True(other.IsAddressedLinkedSale);
        Assert.False(scope.ConflictsWith(other.PrepareScope(other.Intent)));
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="linked_sale_complete_membership");
        Assert.Contains(command.Intent.Expectations,e=>e.Target==P(120) && e.Expected.Value is null);
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(inverse.IsAddressedLinkedSale);
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,inverse.ExpectedGraph));
        // Undo is the exact own scalar inverse, not another linked price sync.
        Assert.Equal(V(8d),inverse.ExpectedGraph.Cells[P(110)]);
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,redo.ExpectedGraph));
    }

    [Fact]
    public void MissingFixedStageCannotSupplyProofAndNullOriginalHasExactInverse()
    {
        var basis=Basis();var cells=basis.Graph.Cells.ToDictionary();var indexes=Indexes();
        cells[new(SqlWriteEntity.Contract,4,"stage_sum")]=V(null);
        var nonfixed=basis with {Graph=new(1,cells)};
        Assert.Null(SqlFinancialGraphCommand.AddressedLinkedSale.TryCreate(nonfixed,indexes,10,new(P(10),V(7d),V(8d))));
        cells[new(SqlWriteEntity.Contract,4,"stage_sum")]=V(100d);cells[P(10)]=V(null);
        basis=basis with {Graph=new(1,cells)};var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,indexes,10,"8",Guid.NewGuid(),session);
        Assert.True(command.IsAddressedLinkedSale);
        var undo=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.Null(undo.ExpectedGraph.Cells[P(10)].Value);
        Assert.Equal(V(8d),undo.ExpectedGraph.Cells[P(110)]);
    }
    [Theory]
    [InlineData("changed-copy")]
    [InlineData("missing-index")]
    [InlineData("rest-link")]
    [InlineData("signed-stage")]
    [InlineData("act-line")]
    [InlineData("child")]
    [InlineData("formula")]
    public void UnsupportedEffectsRetainFullGraphWriter(string mode)
    {
        var basis=Basis();var cells=basis.Graph.Cells.ToDictionary();
        switch(mode)
        {
            case "changed-copy":cells[P(110)]=V(7d);break;
            case "rest-link":cells[new(SqlWriteEntity.Contract,5,"stage_rest")]=V(true);break;
            case "signed-stage":
                cells[new(SqlWriteEntity.Act,8,"contract_id")]=V(5L);
                cells[new(SqlWriteEntity.Act,8,"signed")]=V(true);break;
            case "act-line":
                cells[new(SqlWriteEntity.ActLine,8,"position_id")]=V(110L);
                cells[new(SqlWriteEntity.ActLine,8,"act_id")]=V(9L);
                cells[new(SqlWriteEntity.ActLine,8,"price")]=V(8d);
                cells[new(SqlWriteEntity.Act,9,"contract_id")]=V(5L);
                cells[new(SqlWriteEntity.Act,9,"signed")]=V(false);break;
            case "child":cells[P(999,"parent_id")]=V(10L);break;
        }
        basis=basis with {Graph=new(1,cells)};
        var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,mode=="missing-index"?null:Indexes(),
            10,mode=="formula"?"2+6":"8",Guid.NewGuid(),Guid.NewGuid());
        Assert.False(command.IsAddressedLinkedSale);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        if(mode=="changed-copy")Assert.Equal(V(8d),command.ExpectedGraph.Cells[P(110)]);
    }

    [Fact]
    public void NativeSeekHintUsesTheReviewedLeadingAddress()
    {
        var indexes=Indexes();
        Assert.Equal(" WITH(HOLDLOCK,FORCESEEK([ix_positions_stage_src]([stage_src])))",
            indexes.Hold("positions","stage_src"));
        Assert.Throws<ArgumentException>(()=>indexes.Hold("positions","price"));
    }

    [Theory]
    [InlineData("","{}")]
    [InlineData(null,"{}")]
    [InlineData("  \t ","{}")]
    [InlineData(" { \"price\":\"=3+4\", \"qty\":\"=2*1\" } ","{\"qty\":\"=2*1\"}")]
    public void FixedLockedLeafNormalizesOnlyEmptyMapOrReplacesOwnPriceKeyWithExactInverse(
        string? raw,string desiredMap)
    {
        var basis=Basis(raw);var cells=basis.Graph.Cells.ToDictionary();
        // Both existing copies of selected root in eligible stage are absent.
        // Another leaf does have a Rest copy: the selected root may not alter it.
        foreach(var key in cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Position && k.Id is 110 or 120).ToArray())
            cells.Remove(key);
        void C(string field,object? value)=>cells[new(SqlWriteEntity.Contract,7,field)]=V(value);
        C("object_id",2L);C("kind","kp");C("stage_of",1L);C("stage_rest",true);C("stage_sum",null);C("locked",false);
        cells[new(SqlWriteEntity.System,70,"contract_id")]=V(7L);
        cells[P(220,"system_id")]=V(70L);cells[P(220,"stage_src")]=V(20L);
        cells[P(220,"parent_id")]=V(null);cells[P(220,"out_of_kp")]=V(false);cells[P(220)]=V(22d);
        basis=basis with {Graph=new(1,cells)};
        var indexes=Indexes();var session=Guid.NewGuid();
        var canonical=SqlFinancialGraphCommand.CreateCells(basis,"price",new Dictionary<long,string>{{10,"8"}},Guid.NewGuid(),session);
        var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,indexes,10,"8",Guid.NewGuid(),session);
        Assert.True(command.IsAddressedLinkedSale);
        Assert.Same(basis.Graph.Cells.Keys,command.ExpectedGraph.Cells.Keys);
        Assert.True(SqlLinkedFinancialGraph.Same(canonical.ExpectedGraph,command.ExpectedGraph));
        Assert.Equal(canonical.Intent.Changes.ToArray(),command.Intent.Changes.ToArray());
        Assert.Equal(V(desiredMap),command.ExpectedGraph.Cells[P(10,"formulas")]);
        Assert.Equal(V(raw),basis.Graph.Cells[P(10,"formulas")]);
        Assert.Equal(V(22d),command.ExpectedGraph.Cells[P(220)]);
        Assert.Equal(V(9d),command.ExpectedGraph.Cells[P(130)]);
        Assert.Equal(V(11d),command.ExpectedGraph.Cells[P(140)]);
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(basis.Graph,command.ExpectedGraph,command.Intent.Changes));
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Id!=10);
        Assert.DoesNotContain(command.PrepareScope(command.Intent).Requests,
            r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,220,SqlWriteScopeRole.Field,"price"));
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,7,SqlWriteScopeRole.Membership) && r.Mode==SqlWriteLockMode.Shared);
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(inverse.IsAddressedLinkedSale);
        Assert.Equal(V(raw),inverse.ExpectedGraph.Cells[P(10,"formulas")]);
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,inverse.ExpectedGraph));
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,redo.ExpectedGraph));
    }

    [Theory]
    [InlineData(" { \"qty\":\"=2*1\" } ")]
    [InlineData("{\"PRICE\":\"=3+4\"}")]
    public void NonemptyUnrelatedNormalizationOrAmbiguousLogicalKeyRetainsFullWriter(string raw)
    {
        var basis=Basis(raw);
        var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,Indexes(),10,"8",Guid.NewGuid(),Guid.NewGuid());
        Assert.False(command.IsAddressedLinkedSale);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="financial_graph");
    }

    [Theory]
    [InlineData("changed-copy")]
    [InlineData("rest-link")]
    [InlineData("signed-stage")]
    public void FormulaRemovalDoesNotWidenAnyLinkedCopyOrSignedGuard(string mode)
    {
        var basis=Basis("{\"price\":\"=3+4\",\"qty\":\"=2*1\"}");
        var cells=basis.Graph.Cells.ToDictionary();
        if(mode=="changed-copy")cells[P(110)]=V(7d);
        if(mode=="rest-link")cells[new(SqlWriteEntity.Contract,5,"stage_rest")]=V(true);
        if(mode=="signed-stage")
        {
            cells[new(SqlWriteEntity.Act,8,"contract_id")]=V(5L);
            cells[new(SqlWriteEntity.Act,8,"signed")]=V(true);
        }
        basis=basis with {Graph=new(1,cells)};
        var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,Indexes(),10,"8",Guid.NewGuid(),Guid.NewGuid());
        Assert.False(command.IsAddressedLinkedSale);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="financial_graph");
    }

    [Fact]
    public void FixedSeriesPostimageRebaseAndOwnInverseShareOnlyStructuralWitnesses()
    {
        var basis=Basis();var cells=basis.Graph.Cells.ToDictionary();
        foreach(var key in cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Position && k.Id is 110 or 120).ToArray())
            cells.Remove(key);
        // Maximal fixed-only slice: 3 stage headers, 64 copies (two distinct systems).
        var exemplar=cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position && p.Key.Id==130).ToArray();
        for(long id=1000;id<1062;id++)
            foreach(var pair in exemplar)cells[P(id,pair.Key.Field)]=pair.Value;
        basis=basis with {Graph=new(1,cells)};
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(basis,Indexes(),10,"8",Guid.NewGuid(),session);
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());
        static SqlFinancialGraphCommand.AddressedLinkedSale Proof(SqlFinancialGraphCommand c)=>
            Assert.IsType<SqlFinancialGraphCommand.AddressedLinkedSale>(typeof(SqlFinancialGraphCommand)
                .GetField("addressedLinkedSale",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(c));
        static IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Members(SqlFinancialGraphCommand.AddressedLinkedSale p)=>
            Assert.IsAssignableFrom<IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>>(p.GetType()
                .GetField("membership",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(p));
        var before=Proof(command);var post=Proof(inverse);var restored=Proof(redo);
        Assert.True(before.FixedOnly);
        var shared=Members(before);
        Assert.Equal(276,shared.Count); // 3*6 + 64*4 + 2 system owners
        Assert.Same(shared,Members(post));Assert.Same(shared,Members(restored));
        Assert.False(shared.ContainsKey(P(10)));Assert.False(shared.ContainsKey(P(10,"qty")));
        var published=basis with {Graph=command.ExpectedGraph};
        Assert.True(before.MatchesPublished(basis));Assert.False(before.MatchesPublished(published));
        Assert.True(post.MatchesPublished(published));Assert.False(post.MatchesPublished(basis));
        Assert.True(restored.MatchesPublished(basis));Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,inverse.ExpectedGraph));
        var peer=published with {Graph=published.Graph.ProjectCell(new(P(20),V(7d),V(9d)))};
        var rebased=post.Rebase(peer);
        Assert.NotNull(rebased);Assert.Same(shared,Members(rebased!));
        Assert.Null(post.Rebase(published with {Graph=published.Graph.ProjectCell(new(P(10,"qty"),V(2d),V(3d)))}));
        var stale=published.Graph.Cells.ToDictionary();
        stale[P(1061,"parent_id")]=V(999L);
        Assert.False(post.MatchesPublished(published with {Graph=new(1,stale)}));
        stale=published.Graph.Cells.ToDictionary();stale[new(SqlWriteEntity.Contract,4,"locked")]=V(false);
        Assert.False(post.MatchesPublished(published with {Graph=new(1,stale)}));
    }

    [Fact]
    public void LinkedTopologyIsReusedOnlyAcrossExactNumericOrMapEdges()
    {
        var basis=Basis();var graph=basis.Graph;
        var topology=graph.LinkedTopology();
        Assert.Same(topology,graph.LinkedTopology());
        var price=graph.ProjectCell(new(P(10),V(7d),V(8d)));
        Assert.Same(topology,price.LinkedTopology());
        var map=price.ProjectCell(new(P(10,"formulas"),V("{}"),V("{\"qty\":\"=2\"}")));
        Assert.Same(topology,map.LinkedTopology());
        var membership=graph.ProjectCell(new(P(140,"stage_src"),V(10L),V(20L)));
        var changed=membership.LinkedTopology();
        Assert.NotSame(topology,changed);
        Assert.Contains(140L,topology.Incoming(10));
        Assert.DoesNotContain(140L,changed.Incoming(10));
        Assert.Contains(140L,changed.Incoming(20));
        Assert.Same(topology,graph.LinkedTopology());
    }

}
