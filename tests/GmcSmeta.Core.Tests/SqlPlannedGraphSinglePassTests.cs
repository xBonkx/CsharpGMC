using System.Collections;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlPlannedGraphSinglePassTests
{
    private static SqlWriteTarget Target(SqlWriteEntity entity, long id, string field) => new(entity,id,field);
    private static SqlWriteValue V(object? value) => SqlWriteValue.From(value);

    // Independent root/linked material shares; signed and unsigned historical lines.
    private static SqlLinkedFinancialGraph.Snapshot Graph(bool stage, string mode, bool foreign = false)
    {
        var cells = new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity e,long id,string f,object? v) => cells[Target(e,id,f)] = V(v);
        Set(SqlWriteEntity.Object,9,"archived",false);
        for (long id=1; id <= (stage ? 2 : 1); id++)
        {
            void C(string f,object? v)=>Set(SqlWriteEntity.Contract,id,f,v);
            C("object_id",9L); C("kind","kp"); C("stage_of",id==1 ? null : 1L);
            C("stage_sum",null); C("stage_rest",false); C("locked",false);
            C("form",null); C("material_tag_id",null); C("smr_mode",mode);
            C("smr_percent",null); C("smr_amount",id==1 ? 120d : 19d);
            C("transport_amount",id==1 ? 40d : 1d); C("pnr_amount",id==1 ? 30d : 2d);
            Set(SqlWriteEntity.System,id,"contract_id",id);
            Set(SqlWriteEntity.System,id,"stage_sys_src",id==1 ? null : 1L);
            Set(SqlWriteEntity.System,id,"smr_amount",id==1 ? 20d : 3d);
            void P(string f,object? v)=>Set(SqlWriteEntity.Position,id+10,f,v);
            P("system_id",id); P("parent_id",null); P("out_of_kp",false); P("stage_src",id==1 ? null : 11L);
            P("qty",id==1 ? 10d : 4d); P("price",id==1 ? 7d : 4.25d); P("purchase_price",3d);
        }
        foreach (var id in new[]{1L,2L})
        {
            Set(SqlWriteEntity.Act,id,"signed",id==2);
            Set(SqlWriteEntity.Act,id,"contract_id",foreign ? 99L : 1L);
            Set(SqlWriteEntity.ActLine,id,"act_id",id); Set(SqlWriteEntity.ActLine,id,"position_id",11L);
            Set(SqlWriteEntity.ActLine,id,"price",1d);
        }
        return new(1,cells);
    }

    private sealed class CountedChanges(params SqlWriteChange[] items) : IReadOnlyList<SqlWriteChange>
    {
        internal int Traversals { get; private set; }
        public int Count => items.Length;
        public SqlWriteChange this[int i] => items[i];
        public IEnumerator<SqlWriteChange> GetEnumerator()
        {
            Traversals++;
            return ((IEnumerable<SqlWriteChange>)items).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(false,true,"sum",false,false,false,0)]    // standalone: planner returns no stages
    [InlineData(true,false,"sum",false,false,false,0)]    // planned purchase: no money/linked price refresh
    [InlineData(true,true,"sum",false,false,false,1)]     // linked price + stage header
    [InlineData(true,true,"systems",false,true,false,1)]  // linkedSourceIds excludes this price; systems still planned
    [InlineData(true,true,"sum",true,false,true,1)]       // single clear: unsigned line price=0
    [InlineData(true,true,"sum",true,false,false,1)]      // mass clear: unsigned line price=NULL
    public void SameReceiptAndGraphWithOneDirectProjection(bool stage,bool refresh,string mode,
        bool clear,bool skipLink,bool zeroForNull,int stageCount)
    {
        var before=Graph(stage,mode);
        var field=refresh ? "price" : "purchase_price";
        var key=Target(SqlWriteEntity.Position,11,field);
        var change=new SqlWriteChange(key,before.Cells[key],V(clear ? null : 12.5d));
        var legacy=new CountedChanges(change);
        var once=new CountedChanges(change);
        IReadOnlySet<long>? filter=skipLink ? new HashSet<long>{99} : null;
        var intermediate=SqlLinkedFinancialGraph.Project(before,legacy,zeroForNull,refresh,[],filter);
        IReadOnlyList<SqlServerStages.StageMoneyRefresh> plan=refresh ? SqlLinkedFinancialGraph.PlanMoney(intermediate) : [];
        Assert.Equal(stageCount,plan.Count);
        var original=SqlLinkedFinancialGraph.Project(before,legacy,zeroForNull,refresh,plan,filter);
        var prepared=SqlLinkedFinancialGraph.ProjectPlanned(before,once,zeroForNull,refresh,filter);
        Assert.True(once.Traversals>0);
        Assert.Equal(once.Traversals*2,legacy.Traversals);
        Assert.True(SqlLinkedFinancialGraph.Same(original,prepared));
        Assert.True(SqlLinkedFinancialGraph.Same(Graph(stage,mode),before));
        Assert.Equal(1d,prepared.Cells[Target(SqlWriteEntity.ActLine,2,"price")].Value); // signed
        if (refresh) Assert.Equal(clear && zeroForNull ? V(0d) : change.Desired,prepared.Cells[Target(SqlWriteEntity.ActLine,1,"price")]);
        var operation=Guid.NewGuid();var session=Guid.NewGuid();var epoch=Guid.NewGuid();
        SqlWriteReceipt Receipt(SqlLinkedFinancialGraph.Snapshot snapshot)
        {
            var diff=SqlLinkedFinancialGraph.Changes(before,snapshot);
            var intent=new SqlWriteIntent(operation,session,SqlPurchasePriceKeyCommand.FixtureKind,diff,protocolEpoch:epoch);
            return new(intent,intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        }
        var expected=Receipt(original); var actual=Receipt(prepared);
        Assert.Equal(expected.RequestFingerprint,actual.RequestFingerprint);
        Assert.Equal(expected.Changes.ToArray(),actual.Changes.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleBeforeImageOrForeignUnsignedLineRejectsWithoutPublishing(bool foreign)
    {
        var graph=Graph(true,"sum",foreign);
        var price=Target(SqlWriteEntity.Position,11,"price");
        Assert.Throws<SqlWriteDependencyException>(()=>SqlLinkedFinancialGraph.ProjectPlanned(graph,
            [new(price,V(foreign ? 7d : Math.BitIncrement(7d)),V(9d))],true,true));
        Assert.Equal(V(7d),graph.Cells[price]);
    }
}
