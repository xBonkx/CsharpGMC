using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStagePlanRuleReuseTests
{
    private sealed class Cells : Dictionary<SqlWriteTarget,SqlWriteValue>, IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>
    {
        internal readonly Dictionary<long,int> RuleReads = [];
        SqlWriteValue IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>.this[SqlWriteTarget key]
        {
            get
            {
                if (key.Entity == SqlWriteEntity.Tag && key.Field == "rules")
                    RuleReads[key.Id] = RuleReads.GetValueOrDefault(key.Id) + 1;
                return this[key];
            }
        }
    }

    [Fact]
    public void LinkedPricePlanUsesEachParticipatingOwnersDecodedRuleAndStillChecksExcludedOwner()
    {
        var cells = new Cells();
        void Set(SqlWriteEntity entity, long id, string field, object? value) =>
            cells.Add(new(entity,id,field),SqlWriteValue.From(value));
        Set(SqlWriteEntity.Object,88,"archived",false);
        for (long id=1; id<=3; id++)
        {
            void C(string field, object? value) => Set(SqlWriteEntity.Contract,id,field,value);
            C("object_id",88L); C("kind","kp"); C("stage_of",id==1 ? null : 1L);
            C("stage_rest",false); C("stage_sum",null); C("locked",id==3);
            C("smr_mode","systems"); C("smr_percent",null); C("smr_amount",100d);
            C("transport_amount",100d); C("pnr_amount",0d);
            C("form","t"+id); C("material_tag_id",id);
            Set(SqlWriteEntity.Tag,id,"key","t"+id);
            Set(SqlWriteEntity.Tag,id,"rules",id==1 ? "{\"round_rows\":true}" : "{}");
            void S(string f,object? v) => Set(SqlWriteEntity.System,100+id,f,v);
            S("contract_id",id); S("stage_sys_src",id==1 ? null : 101L); S("smr_amount",100d);
        }
        // Interleave 2,500 ordinary rows of the two planned owners. Owner 3 is
        // locked and absent from the returned material basis but not from the graph.
        for (long p=1;p<=2501;p++)
        {
            void P(string f,object? v) => Set(SqlWriteEntity.Position,p,f,v);
            P("system_id",p==2501 ? 103L : 101L + p%2); P("parent_id",null);
            P("out_of_kp",false); P("qty",1d); P("price",.125d);
        }
        var plan = typeof(SqlLinkedFinancialGraph).GetMethod("PlanMoney",BindingFlags.Static|BindingFlags.NonPublic,null,
            [typeof(long),typeof(IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>)],null)!
            .CreateDelegate<Func<long,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>,IReadOnlyList<SqlServerStages.StageMoneyRefresh>>>();
        var stage = Assert.Single(plan(1,cells));
        Assert.Equal(2L,stage.StageId);
        Assert.Equal(96.15m,stage.Systems![102]); // stage rounds .125 at the end; owner rounds each row to .13
        Assert.Equal(1,cells.RuleReads[1]);
        Assert.Equal(1,cells.RuleReads[2]);
        Assert.Equal(1,cells.RuleReads[3]); // old per-row fallback for excluded owners
        cells.Remove(new(SqlWriteEntity.Tag,3,"rules"));
        Assert.Throws<KeyNotFoundException>(() => plan(1,cells));
    }
}
