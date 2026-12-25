using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class NativeWarmSummaryTests
{
    private static readonly Guid Epoch=Guid.NewGuid();
    private const long Owner=17;
    private static object?[] Identity()=>[Epoch,9L,"kp","dop",3L,4L,99L,"ДС-1","0123456789ABCDEF","ДС-17","BASE",false,null,null,null];
    private static readonly string[] ContractColumns=["id","name","object_id","kind","stage_of","stage_rest","stage_sum","locked",
        "form","smr_mode","smr_percent","smr_amount","transport_amount","pnr_amount","material_tag_id"];
    private static readonly string[] SystemColumns=["id","name","contract_id","stage_sys_src","smr_amount"];
    private static readonly string[] PositionColumns=["id","name","unit","system_id","stage_src","parent_id","out_of_kp",
        "qty","price","purchase_price","formulas","work_price","work_sell","work_cost"];
    private static readonly string[] ActColumns=["id","contract_id","signed","smr_amount"];
    private static readonly string[] LineColumns=["id","act_id","position_id","price","qty","work_price"];
    private static (string[] Names,object?[][] Rows)[] NativeGraph() =>
    [
        (ContractColumns,[[Owner,"ДС",9L,"dop",null,false,null,false,"kp","systems",0d,3d,4d,5d,23L],
            [18L,"Этап",9L,"kp",Owner,false,25d,false,"kp","sum",0d,1d,2d,3d,23L]]),
        (SystemColumns,[[5L,"Раздел",Owner,null,3d],[6L,"Этап",18L,5L,1d]]),
        (PositionColumns,[[11L,"Материал","шт",5L,null,null,false,2d,Math.BitIncrement(12.5d),9d,null,0d,0d,0d],
            [12L,"Материал","шт",6L,11L,null,false,1d,12.5d,9d,"{}",0d,0d,0d]]),
        (ActColumns,[[40L,Owner,false,3d],[41L,18L,true,1d],[42L,99L,true,2d]]),
        (LineColumns,[[80L,40L,11L,12.5d,1d,0d],[81L,41L,12L,12d,1d,0d],[82L,42L,11L,11d,1d,0d]]),
        (["id","archived"],[[9L,false]]),
        (["id","key","rules"],[[23L,"kp","{}"]])
    ];

    [Theory]
    [InlineData("price","systems","ok")]
    [InlineData("price","systems","position")]
    [InlineData("price","systems","missing")]
    [InlineData("price","systems","extra")]
    [InlineData("price","systems","signed")]
    [InlineData("price","systems","stage-money")]
    [InlineData("price","systems","foreign")]
    [InlineData("price","systems","silent")]
    [InlineData("qty","sum","ok")]
    [InlineData("qty","percent","ok")]
    [InlineData("qty","pos","ok")]
    [InlineData("qty","systems","ok")]
    [InlineData("qty","systems","position")]
    [InlineData("qty","systems","formulas")]
    [InlineData("qty","systems","missing")]
    [InlineData("qty","systems","extra")]
    [InlineData("qty","systems","signed")]
    [InlineData("qty","systems","stage-money")]
    [InlineData("qty","systems","foreign")]
    [InlineData("qty","systems","silent")]
    public void FullLinkedRootReadbackRetainsOnlyExactConfirmedGraphAndChangedPositions(string field,string mode,string drift)
    {
        var native=NativeGraph();
        native[0].Rows[0][3]="kp";native[0].Rows[0][9]=mode;
        if(field=="price")native[0].Rows[1][6]=null;
        using var sourceReader=ScriptedReader.Of(native);
        var graph=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(SqlLinkedFinancialGraph.Read(Owner,sourceReader,null));
        var owner=new SqlSectionIdentity(Owner,9,Epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,graph){EstimateCells=true};
        var session=Guid.NewGuid();
        var command=field=="qty" ?
            SqlFinancialGraphCommand.CreateEstimateRootQuantity(original,11,"3.25",Guid.NewGuid(),session) :
            SqlFinancialGraphCommand.CreateCells(original,"price",new Dictionary<long,string>{{11,"15.25"}},Guid.NewGuid(),session);
        Assert.Equal(field=="price"?15.25d:12.5d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,12,"price")].Value);
        if(field=="qty")
        {
            Assert.Equal(3.25d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,11,"qty")].Value);
            foreach(var (target,value) in graph.Cells)
                if(target.Id!=11 || target.Entity!=SqlWriteEntity.Position || target.Field is not ("qty" or "formulas"))
                    Assert.Equal(value,command.ExpectedGraph.Cells[target]); // signed/other stage, KS and all articles
        }
        Assert.Equal(12d,command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,81,"price")].Value); // signed peer
        Assert.Equal(11d,command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,82,"price")].Value); // foreign signed peer
        SqlWriteReceipt Receipt(SqlFinancialGraphCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlFinancialGraphOriginal? Advance(SqlFinancialGraphCommand cmd,SqlFinancialGraphOriginal prior,long version,string fault)
        {
            var receipt=Receipt(cmd);
            var floor=new SqlWriteFeedCursor(Epoch,version,1,7);var cursor=new SqlWriteFeedCursor(Epoch,version+1,1,7);
            var page=new SqlWriteFeedPage(cursor,[new(fault=="foreign"?Guid.NewGuid():receipt.OperationId,session,Epoch,
                receipt.RequestFingerprint,version+1,receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray())],
                silentJournalEntries:fault=="silent");
            return cmd.AdvanceOwnLinkedRootPublication(original.FixtureNonce,prior,owner,floor,page,receipt,session,(expected,ids)=>
            {
                Assert.Equal(field=="qty"?new[]{11L}:new[]{11L,12L},ids.Order());
                var sets=NativeGraph();
                SqlWriteEntity[] entities=[SqlWriteEntity.Contract,SqlWriteEntity.System,SqlWriteEntity.Position,
                    SqlWriteEntity.Act,SqlWriteEntity.ActLine,SqlWriteEntity.Object,SqlWriteEntity.Tag];
                for(int set=0;set<sets.Length;set++)
                    foreach(var row in sets[set].Rows)
                        for(int col=1;col<row.Length;col++)
                            row[col]=expected.Cells[new(entities[set],(long)row[0]!,sets[set].Names[col])].Value;
                if(fault=="position")
                {
                    var r=sets[2].Rows[field=="qty"?0:1];
                    var col=field=="qty"?7:8;
                    r[col]=Math.BitIncrement((double)r[col]!);
                }
                if(fault=="formulas")sets[2].Rows[0][10]="{ }";
                sets[2]=(sets[2].Names,sets[2].Rows.Where(r=>ids.Contains((long)r[0]!)).ToArray());
                if(fault=="missing")sets[2]=(sets[2].Names,sets[2].Rows.SkipLast(1).ToArray());
                if(fault=="extra")sets[2]=(sets[2].Names,[..sets[2].Rows,sets[2].Rows[0]]);
                if(fault=="signed")sets[4].Rows[1][3]=Math.BitIncrement(12d);
                if(fault=="stage-money")sets[0].Rows[1][12]=Math.BitIncrement((double)sets[0].Rows[1][12]!);
                using var reader=ScriptedReader.Of(sets[0],sets[1],sets[3],sets[4],sets[5],sets[6],sets[2]);
                return SqlLinkedFinancialGraph.DecodeLinkedTerminalCurrent(reader,expected,ids,default);
            });
        }
        var result=Advance(command,original,10,drift);
        if(drift!="ok"){Assert.Null(result);return;}
        var terminal=Assert.IsType<SqlFinancialGraphOriginal>(result);
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,terminal.Graph));
        Assert.Equal(12.5d,graph.Cells[new(SqlWriteEntity.Position,12,"price")].Value);
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        var restored=Assert.IsType<SqlFinancialGraphOriginal>(Advance(inverse,terminal,11,"ok"));
        Assert.True(SqlLinkedFinancialGraph.Same(graph,restored.Graph));
    }

    [Theory]
    [InlineData("both",true,true,true)]
    [InlineData("plan-only",true,false,true)]
    [InlineData("financial-only",true,true,false)]
    [InlineData("wrong-owner",false,false,false)]
    [InlineData("foreign-act",false,false,false)]
    [InlineData("signature",false,false,false)]
    [InlineData("native-rate",false,false,false)]
    [InlineData("stage-money",false,false,false)]
    [InlineData("stage-system",false,false,false)]
    [InlineData("missing-system",false,false,false)]
    [InlineData("duplicate-act",false,false,false)]
    [InlineData("tag",false,false,false)]
    [InlineData("missing-tag",false,false,false)]
    [InlineData("extra-resultset",false,false,false)]
    public void FullWarmTermsPreserveIndependentRolesAndRejectNativeLinkOrFinancialDrift(string fault,bool expected,bool general,bool plan)
    {
        var native=NativeGraph();
        using var sourceReader=ScriptedReader.Of(native);
        var graph=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(SqlLinkedFinancialGraph.Read(Owner,sourceReader,null));
        // Scripted or projected maps can prove decoder behavior, but cannot
        // supply the actual application's warm Snapshot provenance.
        Assert.False(graph.HasCompleteNativeSnapshot);
        var id=new SqlSectionIdentity(Owner,9,Epoch,"kp","dop",3,4,99,"ДС-1","0123456789ABCDEF","ДС-17","BASE",false,true);
        var source=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),id,graph){EstimateCells=true};
        Assert.False(SqlFinancialGraphOriginal.SupportsWarmNativeSummary(source));
        var cursor=new SqlWriteFeedCursor(Epoch,10,1,7);
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor,kinds,false,false);
        Assert.False(SqlFinancialGraphOriginal.CanTryWarmNativeSummary(new(source,cursor,kinds),source.FixtureNonce,Owner,checkpoint,true));
        var sets=NativeGraph();
        object?[] fresh=Identity();
        object?[] planRow=[..Identity(),"ДС-17","ДС-1","Прил. 1"];
        if(fault=="wrong-owner") fresh[8]="1111111111111111";
        if(fault=="foreign-act") sets[3].Rows[2][1]=100L;
        if(fault=="signature") sets[3].Rows[1][2]=false;
        if(fault=="native-rate") sets[4].Rows[2][3]=Math.BitIncrement(11d);
        if(fault=="stage-money") sets[0].Rows[1][12]=Math.BitIncrement(2d);
        if(fault=="stage-system") sets[1].Rows[1][3]=null;
        if(fault=="missing-system") sets[1]=(sets[1].Names,[sets[1].Rows[0]]);
        if(fault=="duplicate-act") sets[3]=(sets[3].Names,[..sets[3].Rows,sets[3].Rows[0]]);
        if(fault=="tag") sets[6].Rows[0][2]="{ }";
        if(fault=="missing-tag") sets[6]=(sets[6].Names,[]);
        var read=new List<(string[] Names,object?[][] Rows)>{
            (Enumerable.Range(0,fresh.Length).Select(i=>"c"+i).ToArray(),fault=="plan-only"?[]:[fresh]),
            (Enumerable.Range(0,planRow.Length).Select(i=>"c"+i).ToArray(),fault=="financial-only"?[]:[planRow]),
            sets[0],sets[1],sets[3],sets[4],sets[5],sets[6]};
        if(fault=="extra-resultset") read.Add((["junk"],[[1]]));
        using var reader=ScriptedReader.Of(read.ToArray());
        var roles=SqlFinancialGraphOriginal.DecodeWarmSummaryRoles(reader,source,general:true,plan:true,narrow:false,default);
        Assert.Equal(expected,roles is not null);
        if(roles is { } actual)
        {
            Assert.True(actual.PlanRead);
            Assert.Equal(general,actual.Financial is not null);
            Assert.Equal(plan,actual.Plan is not null);
            if(actual.Financial is { } financial)
            {
                Assert.Same(graph,financial.Graph);Assert.False(financial.EstimateCells);Assert.Null(financial.SummaryLink);
            }
            if(actual.Plan is { } planned)
            {
                Assert.Same(graph,planned.Graph);Assert.True(planned.EstimateCells);
                Assert.Equal(new SqlFinancialGraphOriginal.PlanLink("ДС-17","ДС-1","Прил. 1"),planned.SummaryLink);
            }
        }
        var sql=SqlFinancialGraphOriginal.WarmSummaryRolesSql(true,true,false);
        Assert.Contains(SqlFinancialGraphOriginal.IdentitySql,sql);
        Assert.Contains(SqlSectionOrderOriginal.SummaryPlanIdentitySql.TrimEnd(';'),sql);
        Assert.Contains("SELECT a.id,a.contract_id,a.signed,a.smr_amount",sql);
        Assert.Contains("SELECT l.id,l.act_id,l.position_id,l.price,l.qty,l.work_price",sql);
        Assert.DoesNotContain("SELECT p.id,p.name,p.unit,p.system_id",sql);
        Assert.EndsWith(SqlLinkedFinancialGraph.WarmLinkedTermsSql,sql);
    }
}
