using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlRestStageSinglePriceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneSourceIsExactNativeBigIntAndBatchesKeepTheirCodec(bool scoped)
    {
        const long id=9007199254740993L;
        using var one=new SqlCommand();
        Assert.Equal("AND src.id=@source",SqlServerStages.BindLinkedPriceSources(one,[id],scoped));
        var p=Assert.Single(one.Parameters.Cast<SqlParameter>());
        Assert.Equal(SqlDbType.BigInt,p.SqlDbType);
        Assert.Equal("@source",p.ParameterName);
        Assert.Equal(id,Assert.IsType<long>(p.Value));

        using var many=new SqlCommand();
        var join=SqlServerStages.BindLinkedPriceSources(many,[4485,4486],scoped);
        var ids=Assert.Single(many.Parameters.Cast<SqlParameter>());
        Assert.Equal(scoped?SqlDbType.Xml:SqlDbType.NVarChar,ids.SqlDbType);
        Assert.Contains(scoped?"@ids.nodes":"OPENJSON(@ids)",join);
        Assert.Equal(scoped?"<r><p id=\"4485\" /><p id=\"4486\" /></r>":"[4485,4486]",ids.Value);
    }

    // Controlled replay of the topology, not a claim about uncaptured native
    // values in KP13. Price is prepared AFTER the predecessor's quantity; both
    // share parent system 590 but contribute differently to the stage's share.
    [Theory]
    [InlineData("sum",false,false)]
    [InlineData("systems",false,false)]
    [InlineData("sum",true,false)]
    [InlineData("systems",false,true)]
    public void OldFullWriterKeepsRestCopyStageMoneyOwnerAndOwnUndo(string mode,bool fixedSibling,bool actOnRest)
    {
        const SqlWriteEntity C=SqlWriteEntity.Contract,S=SqlWriteEntity.System,P=SqlWriteEntity.Position;
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var archive=new SqlWriteTarget(SqlWriteEntity.Object,8,"archived");
        cells[archive]=SqlWriteValue.From(false);
        void Put(SqlWriteEntity e,long id,string field,object? value)=>cells[new(e,id,field)]=SqlWriteValue.From(value);
        foreach(long id in new[]{13L,14L,17L})
        {
            void H(string f,object? v)=>Put(C,id,f,v);
            H("kind","kp"); H("object_id",8L);H("stage_of",id==13?null:13L); H("stage_rest",id==17);
            H("stage_sum",id==14 && fixedSibling?123d:null); H("locked",id==14);H("form",null);H("material_tag_id",null);
            H("smr_mode",mode);H("smr_percent",null);H("smr_amount",id==13?120d:3d);
            H("transport_amount",id==13?40d:2d);H("pnr_amount",id==13?30d:1d);
        }
        foreach(var (sys,owner) in new[]{(590L,13L),(90L,17L)})
        {
            Put(S,sys,"contract_id",owner);Put(S,sys,"stage_sys_src",owner==13?null:590L);
            Put(S,sys,"smr_amount",owner==13?550d:10d);
        }
        foreach(var (id,sys,src,qty,price) in new (long,long,long?,double,double)[]
            {(4485,590,null,1,1325),(4486,590,null,1,19210),(7845,90,4485,1,1325),(7846,90,4486,1,19210)})
        {
            Put(P,id,"system_id",sys);Put(P,id,"stage_src",src);Put(P,id,"parent_id",null);Put(P,id,"out_of_kp",false);
            Put(P,id,"price",price);Put(P,id,"qty",qty);Put(P,id,"formulas","{}");
        }
        if(actOnRest){Put(SqlWriteEntity.Act,1,"contract_id",17L);Put(SqlWriteEntity.Act,1,"signed",false);}
        var identity=new SqlSectionIdentity(13,8,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var session=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        var old=ApplyPrecedingRootQuantity(identity,nonce,session,new(13,cells));
        var basis=new SqlFinancialGraphOriginal(nonce,identity,old){EstimateCells=true};
        var command=SqlFinancialGraphCommand.CreateCells(basis,"price",new Dictionary<long,string>{{4485,"1430"}},Guid.NewGuid(),session);
        Assert.False(command.IsAddressedLinkedSale);
        SqlWriteTarget K(SqlWriteEntity e,long id,string f)=>new(e,id,f);
        var root=K(P,4485,"price"); var map=K(P,4485,"formulas");
        SqlWriteChange[] direct=[new(root,cells[root],SqlWriteValue.From(1430d)),new(map,cells[map],cells[map])];
        var scope=new HashSet<long>{4485};
        var interim=SqlLinkedFinancialGraph.Project(old,direct,true,true,[],scope);
        var plan=SqlLinkedFinancialGraph.PlanMoney(interim);
        var reference=SqlLinkedFinancialGraph.Project(old,direct,true,true,plan,scope);
        Assert.True(SqlLinkedFinancialGraph.Same(reference,command.ExpectedGraph));
        var expected=command.ExpectedGraph.Cells;
        Assert.Equal(actOnRest?1325d:1430d,expected[K(P,7845,"price")].Value);
        Assert.Equal(19210d,expected[K(P,7846,"price")].Value);
        Assert.Equal(2d,expected[K(P,4486,"qty")].Value);
        Assert.Equal(120d,expected[K(C,13,"smr_amount")].Value);
        var amounts=SqlLinkedFinancialGraph.ProjectExactMaterialBasis(command.ExpectedGraph,[13L,17L]);
        Assert.Equal(39850m,amounts[13].Amount);
        Assert.Equal(actOnRest?20535m:20640m,amounts[17].Amount);
        if(fixedSibling || actOnRest)Assert.Empty(plan);
        else
        {
            Assert.Equal(17L,Assert.Single(plan).StageId);
            const decimal share=20640m/39850m;
            Assert.Equal((double)decimal.Round(40m*share,2),expected[K(C,17,"transport_amount")].Value);
            if(mode=="sum")Assert.Equal((double)decimal.Round(120m*share,2),expected[K(C,17,"smr_amount")].Value);
            else Assert.Equal((double)decimal.Round(550m*share,2),expected[K(S,90,"smr_amount")].Value);
        }
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.True(SqlLinkedFinancialGraph.Same(old,command.CreateInverse(session,ack,Guid.NewGuid()).ExpectedGraph));
    }

    // Exercise the real identity command and its own inverse before preparing
    // price. Unlike a stage allocation command, SaveCellCore(qty) on a native
    // root has no area parent and neither synchronizes nor edits its rest copy.
    private static SqlLinkedFinancialGraph.Snapshot ApplyPrecedingRootQuantity(SqlSectionIdentity owner,
        string nonce,Guid session,SqlLinkedFinancialGraph.Snapshot before)
    {
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var row=new SqlEstimateIdentityOriginal.Row(4486,590,null,null,false,V("A"),V("u"),V(71L),V(1d),V(null),V(null),V("{}"));
        var shown=new SqlEstimateIdentityOriginal(nonce,owner,[row]){EstimateCells=true};
        var command=SqlEstimateIdentityCommand.Create(shown,"qty",[4486],"2",Guid.NewGuid(),session);
        Assert.All(command.Intent.Changes,c=>Assert.Equal(4486L,c.Target.Id));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
        {
            GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{4486,new(71,71)}})
        };
        var delta=Assert.IsType<SqlWriteAppliedChange>(command.OwnLiteralCompanyQuantity(receipt,session,shown));
        Assert.Null(command.OwnLiteralCompanyQuantity(receipt,Guid.NewGuid(),shown));
        var physical=new SqlWriteChange(delta.Target,delta.Before,delta.After);
        var after=SqlLinkedFinancialGraph.Project(before,[physical],true,false,[]);
        Assert.Equal(before.Cells.Count,after.Cells.Count);
        foreach(var (key,value) in before.Cells)
            Assert.Equal(key==physical.Target?V(2d):value,after.Cells[key]); // includes both rest copies and every stage
        var totals=SqlLinkedFinancialGraph.ProjectExactMaterialBasis(after,[13L,17L]);
        Assert.Equal(39745m,totals[13].Amount);
        Assert.Equal(20535m,totals[17].Amount);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlLinkedFinancialGraph.Project(after,[physical],true,false,[]));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var restore=Assert.Single(inverse.Intent.Changes,c=>c.Target==physical.Target);
        Assert.True(SqlLinkedFinancialGraph.Same(before,SqlLinkedFinancialGraph.Project(after,[restore],true,false,[])));
        return after;
    }
}
