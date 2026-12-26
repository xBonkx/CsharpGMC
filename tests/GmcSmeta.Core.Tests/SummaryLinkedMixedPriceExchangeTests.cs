using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryLinkedMixedPriceExchangeTests
{
    [Theory]
    [InlineData("main",false,false)]
    [InlineData("dop",true,false)]
    [InlineData("stage",true,false)]
    [InlineData("main",false,true)]
    [InlineData("dop",true,true)]
    [InlineData("parent",true,true)]
    public void LinkedMixedBookChangesDraftFamilySaleAndLeafPlanButKeepsSignedPeer(string shape,bool allocated,bool transport)
    {
        const long owner=10;
        var stage=shape=="stage";var parentGroup=shape=="parent";
        var kind=stage?"kp":parentGroup?"main":shape;
        var epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var id=new SqlSectionIdentity(owner,9,epoch,"",kind,null,4,kind=="dop"?6L:null,kind=="dop"?"1":"",
            "0000000000000001",kind=="dop"?"1":"C",kind=="dop"?"C":null,false,true,
            stage?6L:null,stage?"main":null);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Put(SqlWriteEntity entity,long key,string field,object? value)=>cells[new(entity,key,field)]=SqlWriteValue.From(value);
        void C(string field,object? value)=>Put(SqlWriteEntity.Contract,owner,field,value);
        C("object_id",9L);C("kind",kind);C("stage_of",id.StageOf);C("locked",false);C("stage_rest",false);C("form","");C("smr_mode","sum");C("transport_amount",14d);
        if(parentGroup)
        {
            C("smr_amount",12d);C("smr_percent",null);C("pnr_amount",2d);
            C("material_tag_id",null);C("stage_sum",null);
        }
        Put(SqlWriteEntity.Object,9,"archived",false);Put(SqlWriteEntity.System,5,"contract_id",owner);Put(SqlWriteEntity.System,5,"name","Раздел");
        void Position(long key,long? parent,double price,double? plan,long? inherited=null)
        {
            void P(string field,object? val)=>Put(SqlWriteEntity.Position,key,field,val);
            P("name","Материал");P("unit","шт");P("system_id",5L);P("parent_id",parent);P("stage_src",inherited);
            P("out_of_kp",false);P("qty",2d);P("price",price);P("purchase_price",plan);P("formulas",null);
        }
        Position(11,null,10d,5d);Position(12,11,1d,1d);Position(13,null,8d,3d);
        if(stage)Position(14,null,6d,2d,40L);
        if(parentGroup)
        {
            void Child(long child,long system,long pos,bool locked,double transportAmount)
            {
                void H(string f,object? v)=>Put(SqlWriteEntity.Contract,child,f,v);
                H("kind","kp");H("object_id",9L);H("stage_of",owner);H("stage_rest",false);H("locked",locked);
                H("form","");H("stage_sum",null);H("smr_mode","sum");H("smr_amount",1d);H("smr_percent",null);
                H("transport_amount",transportAmount);H("pnr_amount",0d);H("material_tag_id",null);
                Put(SqlWriteEntity.System,system,"contract_id",child);Put(SqlWriteEntity.System,system,"name","Этап");
                Position(pos,null,5d,2d);
                Put(SqlWriteEntity.Position,pos,"system_id",system);
            }
            Child(21,51,121,false,3.5d);Child(22,52,122,true,7d);
        }
        void Act(long act,long line,double price,double qty,bool signed)
        {
            Put(SqlWriteEntity.Act,act,"signed",signed);Put(SqlWriteEntity.Act,act,"contract_id",owner);
            Put(SqlWriteEntity.ActLine,line,"act_id",act);Put(SqlWriteEntity.ActLine,line,"position_id",11L);
            Put(SqlWriteEntity.ActLine,line,"qty",qty);Put(SqlWriteEntity.ActLine,line,"price",price);Put(SqlWriteEntity.ActLine,line,"work_price",0d);
        }
        Act(80,81,10,2,false);Act(90,91,8,1,true);
        var original=new SqlFinancialGraphOriginal(nonce,id,new(owner,cells))
            {EstimateCells=true,SummaryLink=new(id.Number,id.AnnexNumber,kind=="dop"?"2":null)};
        var date=new DateTime(2026,1,1);
        var a=KsFinancialPolicy.Calculate(20,3,2,1,20,false);
        var draft=new SqlServerActs.ActInfo(80,"2",date,date,date,false,1,a.Gross,ContractId:owner,
            Ks3Net:a.Ks3Net,Vat:a.Vat,Materials:20,Smr:3,Transport:2,Pnr:1,VatRate:20,RowsExact:true,SmrBySystem:allocated);
        var priorMoney=KsFinancialPolicy.Calculate(8,3,2,1,20,false);
        var signed=draft with {Id=90,Number="1",Date=date.AddDays(-1),Signed=true,Materials=8,Total=priorMoney.Gross,
            Vat=priorMoney.Vat,Ks3Net=priorMoney.Ks3Net};
        var document=new SqlServerKsContractScope.Document(owner,9,kind,id.Number!,"",id.BaseContractId,"",20,"","sum");
        var docs=kind=="dop" || stage?new[]{new SqlServerKsContractScope.Document(6,9,"main","C","",null,"",20,""),document}:new[]{document};
        var legalOwner=stage?id with{ContractId=6,Kind="main",StageOf=null,ParentKind=null}:id;
        var scope=new SqlServerKsContractScope.Scope(legalOwner.ContractId,"C",docs,[signed,draft]){LegalAgreementId=4,Storage=new(null,null,null)};
        var charges=new Dictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>();
        if(allocated)charges.Add(80,(SqlWriteValue.From(3d),SqlWriteValue.From(2d)));
        var legal=new SqlFinancialGraphCommand.LinkedSaleBasis(original,legalOwner,scope,[new(5,owner,null,0)],"native-peer",charges);
        var family=new CostSummaryRow(11,5,"Материал","шт",2,"",12,20,0,0,false,false,false,false,5,10,null,null,false,5,true,false)
            {ProcurementIdentityKnown=true};
        var leaf=new CostSummaryRow(13,5,"Материал","шт",2,"",6,16,0,0,false,false,false,false,3,8,null,null,false,3,false,false)
            {ProcurementIdentityKnown=true,NativeProcurementId=99L};
        CostSummaryRow[] rows=stage?[family,leaf,leaf with{Id=14,UPrice=6,Plan=2,UCost=2,MCost=4,MSell=12}]:[family,leaf];
        var data=new CostSummaryData([(5,"Раздел",false)],rows,[],[],0)
            {Origin=new((int)owner,"server","db","",true),PlanComponents=[new(12,11,5,null,false)]};
        var cursor=new SqlWriteFeedCursor(epoch,12,2,9);
        var sale=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CaptureLinkedSale(legal,data,cursor,"server","db"));
        Assert.Equal(new long[]{11,13},sale.Rows.Select(r=>r.Id));
        var mixed=Assert.IsType<SqlSummaryPriceExchange.MixedSource>(SqlSummaryPriceExchange.CaptureLinkedMixed(sale,data));
        Assert.Equal(13L,Assert.Single(mixed.Plan.Rows).Id);
        Assert.True(mixed.Plan.LinkedLeafPlan);
        var sales=new Dictionary<long,string>{{11,"12.5"}};var plans=new Dictionary<long,string>{{13,"4.25"}};
        var transportEdits=new Dictionary<long,string>();
        if(transport)
        {
            var values=SqlTotalsArticlePolicy.Articles.Select(_=>SqlWriteValue.From(null)).ToArray();
            values[(int)SqlTotalsArticle.TransportCost]=SqlWriteValue.From(11d);
            values[(int)SqlTotalsArticle.TransportAmount]=SqlWriteValue.From(14d);
            if(parentGroup)
            {
                values[(int)SqlTotalsArticle.SmrAmount]=SqlWriteValue.From(12d);
                values[(int)SqlTotalsArticle.PnrAmount]=SqlWriteValue.From(2d);
            }
            var articles=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
                .GetConstructors(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                .Single().Invoke([owner,9L,epoch,SqlWriteValue.From(""),values,SqlWriteValue.From(false),
                    SqlWriteValue.From("sum"),true,SqlWriteValue.From("Нативная заметка"),id,true,parentGroup,false,false]);
            SqlSummaryPriceExchange.TransportStageBasis? group=null;
            if(parentGroup)
            {
                SqlStageTargetCommand.StageMoney Stage(long key,bool locked,double amount)=>new(key,false,locked,"",
                    SqlWriteValue.From(null),SqlWriteValue.From("sum"),SqlWriteValue.From(null),SqlWriteValue.From(1d),SqlWriteValue.From(amount),SqlWriteValue.From(0d));
                var money=new SqlStageTargetCommand.NativeMoney(SqlWriteValue.From("sum"),SqlWriteValue.From(12d),SqlWriteValue.From(14d),
                    [Stage(21,false,3.5d),Stage(22,true,7d)],true){ParentPnr=SqlWriteValue.From(2d),ParentPercent=SqlWriteValue.From(null)};
                var native=SqlLinkedFinancialGraph.ProjectExactMaterialBasis(original.Graph,[owner,21]);
                Assert.Equal(36m,native[owner].Amount);Assert.Equal(10m,native[21L].Amount);
                var members=native.OrderBy(p=>p.Key).Select(p=>new SqlStageTargetCommand.ParentArticleMaterial(p.Key,p.Value.Amount,p.Value.Evidence)).ToArray();
                SqlStageTargetCommand.TagWitness[] tags=[new(owner,"",null,null,null,false),new(21,"",null,null,null,false)];
                var parent=new SqlStageTargetCommand.ParentArticleOriginal(articles,money,tags,members,
                    SqlStageTargetCommand.ParentSelectionDigest(articles,money,SqlTotalsArticle.TransportAmount,tags,members));
                Assert.True(SqlStageTargetCommand.MatchesMixedParentGraph(parent,original.Graph));
                group=new(null,parent);
            }
            var transportData=data with{Extra=[("Транспорт",11m,14m,"trans")]};
            var transportSource=Assert.IsType<SqlSummaryPriceExchange.Source>(
                SqlSummaryPriceExchange.CaptureTransport(articles,transportData,cursor,"server","db",nonce,group));
            var masked=legal with{DirectTransportMasked=true,Native="masked-native-peer"};
            mixed=mixed with
            {
                Sale=mixed.Sale with{LinkedSale=masked},
                Transport=transportSource with{Owner="mixed-transport:"+mixed.Sale.Owner["mixed-sale:".Length..]},
                TransportBefore=new(articles,SqlWriteValue.From(2d))
            };
            Assert.True(SqlSummaryPriceExchange.LegalMixedTransportSource(mixed));
            Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateLinkedSummarySaleExchange(mixed.Sale,
                sales,Guid.NewGuid(),session));
            transportEdits.Add((long)SqlTotalsArticle.TransportCost,"12.5");
            transportEdits.Add((long)SqlTotalsArticle.TransportAmount,"16");
        }
        SqlFinancialGraphCommand Prepare(SqlSummaryPriceExchange.MixedSource s,IReadOnlyDictionary<long,string>? plan=null)=>
            SqlFinancialGraphCommand.CreateSummaryMixedExchange(s,sales,plan??plans,transportEdits,Guid.NewGuid(),session);
        var command=Prepare(mixed);
        var changes=command.Intent.Changes;
        Assert.Contains(changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,81,"price") && c.Desired.MatchesNative(12.5d));
        Assert.Contains(changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,13,"purchase_price") && c.Desired.MatchesNative(4.25d));
        Assert.DoesNotContain(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id is 12 or 14);
        Assert.DoesNotContain(changes,c=>c.Target.Entity==SqlWriteEntity.ActLine && c.Target.Id==91);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="summary_plan_linked_leaf" && e.Target.Id==13);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="linked_sale_legal");
        if(transport)
        {
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="legal_mixed_transport_header");
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="legal_mixed_transport_intent");
            Assert.Equal(16d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Contract,owner,"transport_amount")].Value);
            Assert.Contains(changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Contract,owner,"transport_cost") && c.Desired.MatchesNative(12.5d));
            Assert.Contains(changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Contract,owner,"transport_note") && c.Desired.MatchesNative(""));
            Assert.Single(changes.Where(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Contract,owner,"transport_amount")));
            if(parentGroup)
            {
                var stageShare=SqlStageTargetCommand.ProjectParentShare(SqlWriteValue.From(16d),41m,10m);
                Assert.Equal(stageShare,command.ExpectedGraph.Cells[new(SqlWriteEntity.Contract,21,"transport_amount")]);
                Assert.Equal(7d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Contract,22,"transport_amount")].Value);
                Assert.DoesNotContain(changes,c=>c.Target.Id==22 && c.Target.Entity==SqlWriteEntity.Contract);
                Assert.True(command.PrepareScope(command.Intent).TryGetMode(new(SqlWriteEntity.Contract,21,SqlWriteScopeRole.State),out var mode));
                Assert.Equal(SqlWriteLockMode.Exclusive,mode);
            }
        }
        var projected=SqlFinancialGraphCommand.ProjectLinkedSaleLegal(legal,command.ExpectedGraph)!;
        Assert.Equal(signed,projected.Acts[0]);
        Assert.Equal(25m,projected.Acts[1].Materials);
        Assert.Equal(draft.Smr,projected.Acts[1].Smr);Assert.Equal(draft.Transport,projected.Acts[1].Transport);
        var receipt=new SqlWriteReceipt(command.Intent,changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        if(transport)
        {
            Assert.Equal(14d,undo.ExpectedGraph.Cells[new(SqlWriteEntity.Contract,owner,"transport_amount")].Value);
            Assert.Contains(undo.Intent.Changes,c=>c.Target.Field=="transport_note" && c.Desired.MatchesNative("Нативная заметка"));
            Assert.Contains(undo.Intent.Changes,c=>c.Target.Field=="transport_cost" && c.Desired.MatchesNative(11d));
            Assert.Single(undo.Intent.Changes.Where(c=>c.Target.Field=="transport_amount" && c.Target.Id==owner));
            if(parentGroup)
            {
                Assert.Equal(3.5d,undo.ExpectedGraph.Cells[new(SqlWriteEntity.Contract,21,"transport_amount")].Value);
                Assert.Single(undo.Intent.Changes.Where(c=>c.Target.Field=="transport_amount" && c.Target.Id==21));
                var proof=mixed.Transport!.TransportGroup!.Parent!;
                var stale=proof with{Materials=proof.Materials.Select(m=>m.Id==21?m with{Amount=999m}:m).ToArray()};
                Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{Transport=mixed.Transport with
                    {TransportGroup=new(null,stale)}}));
                var approved=proof with{Money=proof.Money with{Stages=proof.Money.Stages.Select(e=>e.Id==21?
                    e with{Target=SqlWriteValue.From(100d)}:e).ToArray()}};
                Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{Transport=mixed.Transport with
                    {TransportGroup=new(null,approved)}}));
            }
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{TransportBefore=null}));
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{Sale=mixed.Sale with{LinkedSale=legal}}));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed,new Dictionary<long,string>{{11,"4.25"}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{Plan=mixed.Plan with
            {Rows=[mixed.Plan.Rows[0] with{Price=99m}]}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{Plan=mixed.Plan with
            {Rows=[mixed.Plan.Rows[0] with{Id=12}]}}));
        if(stage)Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{Plan=mixed.Plan with
            {Rows=[mixed.Plan.Rows[0] with{Id=14}]}}));
        if(allocated)
        {
            var inexact=new Dictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>
                {{80,(SqlWriteValue.From(3.0000001d),SqlWriteValue.From(2d))}};
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mixed with{Sale=mixed.Sale with{LinkedSale=mixed.Sale.LinkedSale! with{AllocatedCharges=inexact}}}));
        }
    }

    [Fact]
    public void LinkedLeafPlanSqlPinsNativeRootAndProcurementWithoutReusingOldForbiddenActAbsence()
    {
        var sql=SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:false,independentRoot:true,linkedWorkbookLeaf:true);
        Assert.Contains("p.extra_json",sql);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL",sql);
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)",sql);
        Assert.Contains("child WITH(HOLDLOCK) WHERE child.parent_id=p.id",sql);
        Assert.DoesNotContain("NOT EXISTS(SELECT 1 FROM dbo.act_lines",sql);
        Assert.DoesNotContain("HOLDLOCK",SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:true,independentRoot:true,linkedWorkbookLeaf:true));
    }
}
