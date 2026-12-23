using System.Collections;
using System.Globalization;
using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageMaterialTraversalTests
{
    // Observe the actual read-only input to the native planner, without giving production
    // callers a new public way to supply an uncaptured dictionary as a financial basis.
    private sealed class ObservedCells(Dictionary<SqlWriteTarget,SqlWriteValue> cells) : IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>
    {
        public int PositionOwnerReads { get; private set; }
        public SqlWriteValue this[SqlWriteTarget key]
        {
            get
            {
                if (key.Entity==SqlWriteEntity.Position && key.Field=="system_id") PositionOwnerReads++;
                return cells[key];
            }
        }
        public int Count=>cells.Count;
        public IEnumerable<SqlWriteTarget> Keys=>cells.Keys;
        public IEnumerable<SqlWriteValue> Values=>cells.Values;
        public bool ContainsKey(SqlWriteTarget key)=>cells.ContainsKey(key);
        public bool TryGetValue(SqlWriteTarget key,out SqlWriteValue value)=>cells.TryGetValue(key,out value!);
        public IEnumerator<KeyValuePair<SqlWriteTarget,SqlWriteValue>> GetEnumerator()=>cells.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("systems")]
    public void ThirtyTwoStagesUseOnePositionPartitionAndKeepExactMaterialShares(string mode)
    {
        const int documents=33, count=10000;
        const double transport=108.75d, pnr=39.27d;
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var rows=new List<StageSystemMoneyPolicy.Row>();
        var documentMaterials=new decimal[documents+1];
        void Set(SqlWriteEntity e,long id,string f,object? v)=>cells[new(e,id,f)]=SqlWriteValue.From(v);
        Set(SqlWriteEntity.Object,88,"archived",false);
        for (long id=1; id<=documents; id++)
        {
            void C(string f,object? v)=>Set(SqlWriteEntity.Contract,id,f,v);
            C("object_id",88L); C("kind","kp"); C("stage_of",id==1 ? null : 1L);
            C("stage_rest",false); C("stage_sum",null); C("locked",false);
            C("smr_mode",mode); C("smr_percent",null); C("smr_amount",100d);
            C("transport_amount",id==1 ? transport : 2d); C("pnr_amount",id==1 ? pnr : 1d);
            C("form","t"+id); C("material_tag_id",id);
            Set(SqlWriteEntity.Tag,id,"key","t"+id); Set(SqlWriteEntity.Tag,id,"rules",id%2==0 ? "{\"round_rows\":true}" : null);
            Set(SqlWriteEntity.System,100+id,"contract_id",id);
            Set(SqlWriteEntity.System,100+id,"stage_sys_src",id==1 || id%9==0 ? null : 101L);
            Set(SqlWriteEntity.System,100+id,"smr_amount",id==1 ? 250d : -0d);
        }
        static decimal Raw(double? d)=>d.HasValue ?
            decimal.Parse(d.Value.ToString("R",CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture) : 0m;
        // Interleave owners in position-id order, put components/outside rows between roots.
        for(int p=1;p<=count;p++)
        {
            int id=1+p%documents;
            long sy=100L+id;
            double? qty=p%79==0 ? null : p%8==0 ? -1d : 2.75d;
            double? price=p%113==0 ? null : p%3==0 ? .335d : 4.375000000000001d;
            bool child=p%17==0, outside=p%31==0;
            void P(string f,object? v)=>Set(SqlWriteEntity.Position,p,f,v);
            P("system_id",sy); P("parent_id",child ? 1L : null); P("out_of_kp",outside); P("qty",qty); P("price",price);
            if(child||outside) continue;
            bool round=id%2==0;
            documentMaterials[id]+=StageMoneyAllocation.MaterialLine(Money.FromDouble(qty.GetValueOrDefault()),
                Money.FromDouble(price.GetValueOrDefault()),round);
            rows.Add(new(sy,Raw(qty),Raw(price),round));
        }
        var observed=new ObservedCells(cells);
        var planner=typeof(SqlLinkedFinancialGraph).GetMethod("PlanMoney",BindingFlags.Static|BindingFlags.NonPublic,null,
            [typeof(long),typeof(IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>)],null)!
            .CreateDelegate<Func<long,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>,IReadOnlyList<SqlServerStages.StageMoneyRefresh>>>();
        var plans=planner(1,observed);
        Assert.Equal(Enumerable.Range(2,32).Select(n=>(long)n),plans.Select(p=>p.StageId));
        // One owner lookup to partition every row, and one in the independent native-SMR row route.
        // Formerly the first term was 33 * count for this same snapshot.
        Assert.Equal(count+rows.Count,observed.PositionOwnerReads);
        foreach(var plan in plans)
        {
            var id=plan.StageId;
            var share=StageMoneyAllocation.Share(Money.Round2(documentMaterials[1]),Money.Round2(documentMaterials[id]));
            Assert.Equal((double)StageMoneyAllocation.Proportional((decimal)transport,share),plan.Transport);
            Assert.Equal((double)StageMoneyAllocation.Proportional((decimal)pnr,share),plan.Pnr);
            if(mode=="sum")
            {
                Assert.Equal((double)StageMoneyAllocation.Proportional(100m,share),plan.Smr);
                Assert.Null(plan.Systems); Assert.Null(plan.TerminalSystems); continue;
            }
            // Independent old per-stage calculation, including an unlinked system with a -0.0 witness.
            var source=id%9==0 ? (long?)null : 101L;
            var old=StageSystemMoneyPolicy.Calculate([new(101L,250m)],[new(id+100,source)],rows);
            Assert.Equal(old.ToArray(),plan.Systems!.ToArray());
            var target=Assert.Single(plan.TerminalSystems!);
            Assert.Equal(source,target.Value.SourceId);
            Assert.Equal(SqlWriteValue.From(source.HasValue ? (double)old[id+100] : -0d),target.Value.Amount);
        }
    }

    [Fact]
    public void SystemAmountsReuseTheSameNativeSumsForEveryDestination()
    {
        int traversed=0;
        IEnumerable<StageSystemMoneyPolicy.Row> Rows()
        {
            for(int i=0;i<10000;i++)
            {
                traversed++;
                yield return new(101+i%33,1.25m,i%11==0 ? -.335m : .335m,i%2==0);
            }
        }
        var sums=StageSystemMoneyPolicy.MaterialsBySystem(Rows());
        for(int stage=0;stage<32;stage++)
        {
            long sy=102+stage;
            var prepared=StageSystemMoneyPolicy.CalculateFromMaterials([new(101,250m)],[new(sy,101)],sums);
            Assert.True(prepared.ContainsKey(sy));
        }
        Assert.Equal(10000,traversed);
    }
}
