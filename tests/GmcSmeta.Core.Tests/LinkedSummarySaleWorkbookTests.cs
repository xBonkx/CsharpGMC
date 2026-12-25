using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedSummarySaleWorkbookTests
{
    [Theory]
    [InlineData("main",false)]
    [InlineData("dop",true)]
    public void LegalComponentParentBookChangesExactDraftPriceAndKeepsSignedPeer(string kind,bool allocated)
    {
        const long owner=10;
        var epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var id=new SqlSectionIdentity(owner,9,epoch,"",kind,null,4,kind=="dop"?6L:null,kind=="dop"?"1":"",
            "0000000000000001",kind=="dop"?"1":"C",kind=="dop"?"C":null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Put(SqlWriteEntity entity,long key,string field,object? value)=>cells[new(entity,key,field)]=SqlWriteValue.From(value);
        void C(string field,object? value)=>Put(SqlWriteEntity.Contract,owner,field,value);
        C("object_id",9L);C("kind",kind);C("stage_of",null);C("locked",false);C("stage_rest",false);C("form","");C("smr_mode","sum");
        Put(SqlWriteEntity.Object,9,"archived",false);Put(SqlWriteEntity.System,5,"contract_id",owner);Put(SqlWriteEntity.System,5,"name","Раздел");
        void Position(long key,long? parent,double price)
        {
            void P(string field,object? val)=>Put(SqlWriteEntity.Position,key,field,val);
            P("name","Материал");P("unit","шт");P("system_id",5L);P("parent_id",parent);P("stage_src",null);
            P("out_of_kp",false);P("qty",2d);P("price",price);P("formulas",null);
        }
        Position(11,null,10d);Position(12,11,1d);
        void Act(long act,long line,double price,double qty,bool signed)
        {
            Put(SqlWriteEntity.Act,act,"signed",signed);Put(SqlWriteEntity.Act,act,"contract_id",owner);
            Put(SqlWriteEntity.ActLine,line,"act_id",act);Put(SqlWriteEntity.ActLine,line,"position_id",11L);
            Put(SqlWriteEntity.ActLine,line,"qty",qty);Put(SqlWriteEntity.ActLine,line,"price",price);Put(SqlWriteEntity.ActLine,line,"work_price",0d);
        }
        Act(80,81,10,2,false);Act(90,91,8,1,true);
        var original=new SqlFinancialGraphOriginal(nonce,id,new(owner,cells))
            {EstimateCells=true,SummaryLink=new(id.Number,id.AnnexNumber,kind=="dop"?"":null)};
        var date=new DateTime(2026,1,1);
        var a=KsFinancialPolicy.Calculate(20,3,2,1,20,false);
        var draft=new SqlServerActs.ActInfo(80,"2",date,date,date,false,1,a.Gross,ContractId:owner,
            Ks3Net:a.Ks3Net,Vat:a.Vat,Materials:20,Smr:3,Transport:2,Pnr:1,VatRate:20,RowsExact:true,SmrBySystem:allocated);
        var priorMoney=KsFinancialPolicy.Calculate(8,3,2,1,20,false);
        var signed=draft with {Id=90,Number="1",Date=date.AddDays(-1),Signed=true,Materials=8,Total=priorMoney.Gross,
            Vat=priorMoney.Vat,Ks3Net=priorMoney.Ks3Net};
        var document=new SqlServerKsContractScope.Document(owner,9,kind,id.Number!,"",id.BaseContractId,"",20,"","sum");
        var docs=kind=="dop"?new[]{new SqlServerKsContractScope.Document(6,9,"main","C","",null,"",20,""),document}:new[]{document};
        var scope=new SqlServerKsContractScope.Scope(owner,"C",docs,[signed,draft]){LegalAgreementId=4,Storage=new(null,null,null)};
        var charges=new Dictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>();
        if(allocated) charges.Add(80,(SqlWriteValue.From(3d),SqlWriteValue.From(2d)));
        var legal=new SqlFinancialGraphCommand.LinkedSaleBasis(original,id,scope,[new(5,owner,null,0)],"native-peer",charges);
        var row=new CostSummaryRow(11,5,"Материал","шт",2,"",12,20,0,0,false,false,false,false,5,10,null,null,false,5,true,false);
        var data=new CostSummaryData([(5,"Раздел",false)],[row],[],[],0)
            {Origin=new((int)owner,"server","db","",true)};
        var cursor=new SqlWriteFeedCursor(epoch,12,2,9);
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CaptureLinkedSale(legal,data,cursor,"server","db"));
        Assert.Single(source.Rows);
        SqlFinancialGraphCommand Prepare(SqlSummaryPriceExchange.Source s)=>SqlFinancialGraphCommand.CreateLinkedSummarySaleExchange(s,
            new Dictionary<long,string>{{11,"12.5"}},Guid.NewGuid(),session);
        var command=Prepare(source);
        var changes=command.Intent.Changes;
        Assert.Contains(changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,81,"price") && c.Desired.MatchesNative(12.5d));
        Assert.DoesNotContain(changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,91,"price"));
        Assert.DoesNotContain(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==12);
        Assert.True(command.PrepareScope(command.Intent).TryGetMode(new(SqlWriteEntity.Agreement,4,SqlWriteScopeRole.Aggregate),out var mode));
        Assert.Equal(SqlWriteLockMode.Exclusive,mode);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="linked_sale_legal");
        var projected=SqlFinancialGraphCommand.ProjectLinkedSaleLegal(legal,command.ExpectedGraph)!;
        Assert.Equal(signed,projected.Acts[0]);
        Assert.Equal(25m,projected.Acts[1].Materials);
        var money=KsFinancialPolicy.Calculate(25,3,2,1,20,false);
        Assert.Equal(money.Gross,projected.Acts[1].Total);
        var receipt=new SqlWriteReceipt(command.Intent,changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.All(undo.Intent.Changes,c=>Assert.Contains(receipt.Changes,r=>r.Target==c.Target && r.Before.Equals(c.Desired) && r.After.Equals(c.Expected)));
        if(allocated)
        {
            var inexact=new Dictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>
                {{80,(SqlWriteValue.From(3.0000001d),SqlWriteValue.From(2d))}};
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(source with {LinkedSale=legal with {AllocatedCharges=inexact}}));
            inexact[80]=(SqlWriteValue.From(3d),SqlWriteValue.From(2.0000001d));
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(source with {LinkedSale=legal with {AllocatedCharges=inexact}}));
            inexact.Clear();
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(source with {LinkedSale=legal with {AllocatedCharges=inexact}}));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(source with {LinkedSale=legal with {Legal=null}}));
        var laterSigned=scope with {Acts=[signed with {Date=date.AddDays(1),Number="3"},draft]};
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(source with {LinkedSale=legal with {Legal=laterSigned}}));
    }
}
