using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActFinancialFormulaDeletionTests
{
    private static SqlWriteValue V(double n)=>SqlWriteValue.From(n);

    [Theory]
    [InlineData("sum",50000L,false)]
    [InlineData("percent",50000L,true)]
    [InlineData("systems",-1L,false)]
    [InlineData("pos",-1L,true)]
    [InlineData("pos",50000L,false)]
    public void ZeroExtraInputProvesAllSurvivingNativeFormulasAndAllocatedLegalMoney(string mode,long cents,bool explicitShares)
    {
        var date=new DateTime(2026,1,1);
        var pos=mode=="pos";
        var smr=pos ? 7.5m : 3m;
        var json=!explicitShares ? "" : pos ? "{\"transport\":{\"71\":2}}" :
            "{\"smr\":{\"71\":1},\"transport\":{\"72\":2}}";
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,mode,"main",null,"7",null,false,
            DiscountOverride:true,ManualTotalCents:cents,SmrBySystem:true,SectionJson:json);
        var header=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single()
            .Invoke([scope,51L,SqlActChargeField.Pnr,V(7),true,new[]{V(5),V((double)smr)},null,null]);
        var root=new SqlActQuantityCommand.Row(51,61,71,V(2),V(500),V(10),V(2.5));
        var stale=root with {PositionId=62,Quantity=V(1),Formula="@61*2"};
        var remove=new SqlActQuantityCommand.FixedExtra(80,90,V(2),V(15),V(0),"@61");
        var survive=new SqlActQuantityCommand.FixedExtra(83,91,V(1),V(12),V(0),"@61*3");
        var retained=new SqlActExtraCommand.Position(90,1,"Доп","шт",4,15,true,true,true,false,false,"",true,2,"",false,true,72);
        var change=retained with {Id=91,Order=2,Qty=1,Price=12,Shared=false,RemainingQty=0,Unsafe=false,RetainOnDelete=false,CanonicalNew=true};
        var evidence=new SqlActExtraCommand.FormulaDeletionEvidence([retained,change],
            [new(41,41,true,remove.NativeLine with {Id=99,Formula="@61",Qty=2})],[80,83],new(1,"native-protected","native-hierarchy"))
            {SectionRows=[new(71,null,0),new(72,null,1)]};
        var before=KsFinancialPolicy.Calculate(72m,smr,5,7,20,false,manualTotalCents:cents);
        var act=new SqlServerActs.ActInfo(51,"1",date,date,date,false,4,before.Gross,ContractId:41,
            Ks3Net:before.Ks3Net,Vat:before.Vat,Materials:before.Materials,Smr:before.Smr,Transport:5,Pnr:7,
            VatRate:20,RowsExact:true,ManualTotalCents:cents,DiscountOverride:true,SectionAmountsJson:json,SmrBySystem:true);
        var peer=act with {Id=41,Number="2",Date=date.AddDays(-1),Signed=true,Lines=1};
        var legalScope=new SqlServerKsContractScope.Scope(41,"X",[new(41,7,"main","X","",null,"",20,"")],[peer,act])
            {LegalAgreementId=31,Storage=new(null,null,null)};
        SqlActExtraCommand.PayableLegalProof Legal(SqlServerKsContractScope.Scope s)=>
            new(s,new("headers","","native-peer",""),51);
        var graph=new SqlActQuantityCommand.Original(header,[root,stale],[],true,pos?V(7.5):null,[remove,survive],evidence)
        {
            StructuralLegal=Legal(legalScope),OrdinaryReadbackLineIds=new Dictionary<long,long>{{61,81},{62,82}},
            ExtraReadbackOwners=new Dictionary<long,SqlActQuantityCommand.ExtraReadbackOwner>{{90,new(72,V(4))},{91,new(72,V(1))}}
        };
        SqlActQuantityCommand Prepare(SqlActQuantityCommand.Original g)=>
            SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),g,Guid.NewGuid(),Guid.NewGuid(),
                [new(90,0m,"",false)],Guid.NewGuid());
        var cmd=Prepare(graph);
        Assert.True(cmd.IsStructural);
        Assert.True(cmd.RequiresTerminalGraph);
        Assert.True(cmd.PrepareScope(cmd.Intent).TryGetMode(new(SqlWriteEntity.Agreement,31,SqlWriteScopeRole.Aggregate),out var modeLock));
        Assert.Equal(SqlWriteLockMode.Exclusive,modeLock);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="quantity_extra_financial_legal");
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==stale.Target && c.Desired.MatchesNative(4d));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,83,"qty") && c.Desired.MatchesNative(6d));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,90,"qty") && c.Desired.MatchesNative(2d));
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.ActLine && c.Target.Id==99);
        var expected=KsFinancialPolicy.Calculate(132m,pos?15m:smr,5,7,20,false,manualTotalCents:cents);
        Assert.Equal(expected,cmd.FinancialDeletionPreview(act));
        var final=SqlActExtraCommand.PayableLegalProof.FinancialPostimage(act,3,expected);
        SqlServerActs.ActSheetRow Row(long id,long sys,long line,double qty,double price,double work,string formula)=>
            new(id,sys,"","x","шт",0m,(decimal)price,(decimal)work,id>=90,"",line,(decimal)qty,formula,(decimal)price,(decimal)work,0,0,false)
            {NativeLineBits=(BitConverter.DoubleToInt64Bits(qty),BitConverter.DoubleToInt64Bits(price),BitConverter.DoubleToInt64Bits(work))};
        var sheet=new SqlServerActs.ActSheetData([new(71,"A",false,0),new(72,"B",false,0)],
            [Row(61,71,81,2,10,2.5,""),Row(62,71,82,4,10,2.5,"@61*2"),Row(91,72,83,6,12,0,"@61*3")],
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,"") {NativeOwner=(41,51)};
        Assert.True(cmd.MatchesFinancialDeletionAfter(final,sheet));
        Assert.False(cmd.MatchesFinancialDeletionAfter(final with {Materials=final.Materials+.01m},sheet));
        Assert.False(cmd.MatchesFinancialDeletionAfter(final,sheet with {Positions=[sheet.Positions[0],sheet.Positions[1],sheet.Positions[2] with {SystemId=71}]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(graph with {StructuralLegal=null}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(graph with {LinkedExtraEvidence=evidence with {SectionRows=null}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(graph with {StructuralLegal=Legal(legalScope with {Acts=[peer,act with {Materials=72.01m}]})}));
        var sameGroup=legalScope with {Acts=[peer with {Number=act.Number,Date=act.Date},act]};
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(graph with {StructuralLegal=Legal(sameGroup)}));
    }
}
