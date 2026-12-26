using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedStageClientMoneyTests
{
    [Theory]
    [InlineData("sum",false,false)]
    [InlineData("pos",false,true)]
    [InlineData("percent",true,false)]
    [InlineData("systems",true,true)]
    public void NativeParentAndStageUseSeparateCanonicalTerms(string mode,bool top,bool round)
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Put(SqlWriteEntity e,long id,string f,object? v)=>cells[new(e,id,f)]=SqlWriteValue.From(v);
        string form="reviewed";
        Put(SqlWriteEntity.Tag,90,"key",form);
        Put(SqlWriteEntity.Tag,90,"rules",$"{{\"vat_top\":{top.ToString().ToLowerInvariant()},\"round_rows\":{round.ToString().ToLowerInvariant()}}}");
        Put(SqlWriteEntity.Object,7,"archived",false);
        foreach(long id in new[]{1L,2L})
        {
            void C(string f,object? v)=>Put(SqlWriteEntity.Contract,id,f,v);
            C("object_id",7L);C("kind","kp");C("stage_of",id==1?null:1L);C("stage_rest",false);
            C("name",id==1?"Полное КП":"Этап");
            C("stage_sum",null);C("locked",false);C("form",form);C("material_tag_id",90L);
            C("smr_mode",mode);C("smr_amount",10d);C("smr_percent",10d);C("transport_amount",5d);C("pnr_amount",2d);
            long sy=id+10,p=id+20;
            Put(SqlWriteEntity.System,sy,"contract_id",id);Put(SqlWriteEntity.System,sy,"smr_amount",8d);
            Put(SqlWriteEntity.System,sy,"name","Раздел");
            Put(SqlWriteEntity.System,sy,"stage_sys_src",id==1?null:11L);
            Put(SqlWriteEntity.Position,p,"system_id",sy);Put(SqlWriteEntity.Position,p,"parent_id",null);
            Put(SqlWriteEntity.Position,p,"stage_src",id==1?null:21L);Put(SqlWriteEntity.Position,p,"out_of_kp",false);
            Put(SqlWriteEntity.Position,p,"qty",id==1?4d:2d);Put(SqlWriteEntity.Position,p,"price",25.125d);
            Put(SqlWriteEntity.Position,p,"work_price",3d);
            Put(SqlWriteEntity.Position,p,"name","Материал");Put(SqlWriteEntity.Position,p,"unit","шт");
            Put(SqlWriteEntity.Position,p,"formulas",null);Put(SqlWriteEntity.Position,p,"purchase_price",null);
        }
        var original=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var terms=new Dictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)> {
            [1]=(SqlWriteValue.From(20d),SqlWriteValue.From(5d)),[2]=(SqlWriteValue.From(10d),SqlWriteValue.From(3d))};
        var orders=new Dictionary<long,long?>{[21]=1,[22]=1};
        var model=Assert.IsType<LinkedStageClientMoney>(LinkedStageClientMoney.FromNative(original,terms,orders));
        var after=new SqlLinkedFinancialGraph.Snapshot(1,cells.ToDictionary());
        var next=after.Cells.ToDictionary();
        next[new(SqlWriteEntity.Position,21,"price")]=SqlWriteValue.From(30.125d);
        next[new(SqlWriteEntity.Position,22,"price")]=SqlWriteValue.From(30.125d);
        var projected=new SqlLinkedFinancialGraph.Snapshot(1,next);
        var frame=Assert.IsType<LinkedStageClientMoney.Frame>(model.Project(original,projected,default));
        Assert.Equal(2,frame.After.Count);
        Assert.Equal(20m,frame.After[1].Totals.VatRate);Assert.Equal(10m,frame.After[2].Totals.VatRate);
        Assert.Equal(5m,frame.After[1].Totals.DiscountPercent);Assert.Equal(3m,frame.After[2].Totals.DiscountPercent);
        Assert.Equal(120.5m,frame.After[1].Totals.Materials);
        Assert.Equal(60.25m,frame.After[2].Totals.Materials);
        Assert.Equal(top,frame.After[2].VatTop);
        // A mixed quantity/work rate and header/section rate can belong to
        // either owner. Compare its entire client record with a fresh full
        // computation, including source-specific VAT/discount/rounding.
        foreach(int edited in new[]{1,2})
        {
            var mixed=cells.ToDictionary();
            void Set(SqlWriteEntity entity,long id,string field,double amount)=>
                mixed[new(entity,id,field)]=SqlWriteValue.From(amount);
            Set(SqlWriteEntity.Position,edited+20,"qty",3.125d);
            Set(SqlWriteEntity.Position,edited+20,"work_price",4.235d);
            Set(SqlWriteEntity.System,edited+10,"smr_amount",9.355d);
            Set(SqlWriteEntity.Contract,edited,"smr_amount",12.115d);
            Set(SqlWriteEntity.Contract,edited,"smr_percent",4.015d);
            var terminal=new SqlLinkedFinancialGraph.Snapshot(1,mixed);
            var result=Assert.IsType<LinkedStageClientMoney.Frame>(model.Project(original,terminal,default));
            var independent=Assert.IsType<LinkedStageClientMoney>(LinkedStageClientMoney.FromNative(terminal,terms,orders));
            var full=Assert.IsType<LinkedStageClientMoney.Frame>(independent.Project(terminal,terminal,default));
            Assert.Equal(full.Before[1],result.After[1]);Assert.Equal(full.Before[2],result.After[2]);
            Assert.NotSame(result.Before[edited],result.After[edited]);
            Assert.Same(result.Before[3-edited],result.After[3-edited]);
            Assert.Same(result,model.Project(original,terminal,default));
            mixed[new(SqlWriteEntity.System,edited+10,"contract_id")]=SqlWriteValue.From((long)(3-edited));
            Assert.Null(model.Project(original,new(1,mixed),default));
        }
        // Exercise the real typed price command and its complete mounted
        // owner projection, not only the pure family arithmetic. A nonfixed
        // family has MoneyFromStages=false in the actual SQL reader.
        foreach(int id in new[]{1,2})
        {
            var ownerGraph=id==1?original:new SqlLinkedFinancialGraph.Snapshot(2,cells.Where(x=>x.Key.Entity switch
            {
                SqlWriteEntity.Contract=>x.Key.Id==2,SqlWriteEntity.System=>x.Key.Id==12,
                SqlWriteEntity.Position=>x.Key.Id==22,_=>true
            }).ToDictionary());
            var ownModel=id==1?model:Assert.IsType<LinkedStageClientMoney>(LinkedStageClientMoney.FromNative(ownerGraph,
                new Dictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)>{[2]=terms[2]},new Dictionary<long,long?>{[22]=1}));
            var own=Assert.IsType<LinkedStageClientMoney.Frame>(ownModel.Project(ownerGraph,ownerGraph,default)).Before[id];
            var owner=new SqlSectionIdentity(id,7,Guid.NewGuid(),form,"kp",null,null,null,"",null,null,null,false,true, id==1?null:1L);
            var basis=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,ownerGraph){EstimateCells=true,ClientStageMoney=ownModel};
            var sy=id+10;var position=id+20;var qty=id==1?4d:2d;
            var row=new EstimateRow(RowKind.Position,1,1,position,false,"1","Материал","шт",(decimal)qty,25.125m,
                Money.Amount((decimal)qty,25.125m),null,false,""){SystemId=sy,WorkPrice=3m};
            row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(qty,25.125d,null));
            row.CaptureNativeWorkBits(BitConverter.DoubleToInt64Bits(3d));
            var section=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0m,0m,own.Totals.Materials,null,false,""){SystemId=sy};
            var document=new EstimateDocument(id,"КП","КП","Объект","",form,own.Totals.VatRate,top,false,"",1,1,[section,row],[row],own.Totals)
            {
                SmrMode=mode,SmrPercent=10m,RoundRows=round,RowRounding=TagRules.ParseRoundRows(own.Rules!.Value.Raw),
                FormRuleEvidence=own.Rules,NativeVatRate=own.Vat,NativeDiscountRate=own.Discount,
                NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[position]=(sy,null,1,id==1?null:21L,false)}
            };
            document=EstimateDeletePreview.Calculate(document,document.Rows,round);
            if(id==1)
            {
                var cursor=new SqlWriteFeedCursor(owner.ProtocolEpoch,15,2,7);
                var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
                var offer=new LinkedStageClientMoney.ReadSource(basis,cursor,kinds);
                var stages=new[]{new SqlServerStages.StageInfo(2,1,false,"Этап","Этап",null)};
                var rows=new[]{new SqlServerStages.StageTableRow(11,"Раздел",21,"Материал","шт",4m,25.125m,[2m],2m){StageFormulas=[""]}};
                var cards=Assert.IsAssignableFrom<IReadOnlyList<ContractTotals>>(offer.TryStageTotals(basis.FixtureNonce,1,cursor,"Полное КП",stages,null,rows,default));
                Assert.Null(offer.TryStageTotals(basis.FixtureNonce,1,new(owner.ProtocolEpoch,14,2,7),"Полное КП",stages,null,rows,default));
                Assert.Equal(frame.Before[2].Totals,Assert.Single(cards));
                Assert.Equal(3m,cards[0].DiscountPercent);Assert.Equal(10m,cards[0].VatRate);
                Assert.Null(offer.TryStageTotals(basis.FixtureNonce,1,new(owner.ProtocolEpoch,16,2,7),"Полное КП",stages,null,rows,default));
                Assert.Null(offer.TryStageTotals(Guid.NewGuid().ToString("N"),1,cursor,"Полное КП",stages,null,rows,default));
                Assert.Null(offer.TryStageTotals(basis.FixtureNonce,1,cursor,"Полное КП",[stages[0] with {StageSum=10m}],null,rows,default));
                Assert.Null(offer.TryStageTotals(basis.FixtureNonce,1,cursor,"Полное КП",stages,null,[rows[0] with {PerStage=[1m],Rest=3m}],default));
                Assert.Null(offer.TryStageTotals(basis.FixtureNonce,1,cursor,"Полное КП",stages,null,[rows[0] with {StageFormulas=["1+1"]}],default));
                Assert.Null(offer.TryStageTotals(basis.FixtureNonce,1,cursor,"Полное КП",[],null,rows,default));
            }
            else
            {
                // Fresh child graph is a different immutable object. Only
                // raw sidecar terms and one canonical owner amount transfer.
                var borrowed=Assert.IsType<LinkedStageClientMoney>(model.MatchStageOwner(ownerGraph,document,default));
                Assert.True(borrowed.Owns(ownerGraph));Assert.False(borrowed.Owns(original));
                Assert.Equal(own,Assert.IsType<LinkedStageClientMoney.Frame>(borrowed.Project(ownerGraph,ownerGraph,default)).Before[2]);
                Assert.Null(model.MatchStageOwner(ownerGraph,document with {NativeDiscountRate=SqlWriteValue.From(Math.BitIncrement(3d))},default));
                Assert.Null(model.MatchStageOwner(ownerGraph,document with {NativeVatRate=SqlWriteValue.From(Math.BitIncrement(10d))},default));
                Assert.Null(model.MatchStageOwner(ownerGraph,document with {NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[22]=(12,null,2,21L,false)}},default));
                var drift=ownerGraph.Cells.ToDictionary();drift[new(SqlWriteEntity.Position,22,"price")]=SqlWriteValue.From(Math.BitIncrement(25.125d));
                Assert.Null(model.MatchStageOwner(new(2,drift),document,default));
                drift=ownerGraph.Cells.ToDictionary();drift[new(SqlWriteEntity.Contract,2,"smr_amount")]=SqlWriteValue.From(Math.BitIncrement(10d));
                Assert.Null(model.MatchStageOwner(new(2,drift),document,default));
                // A caller-supplied map cannot act as the actual child's SQL
                // Snapshot even when its rows and figures are exactly equal.
                var nonce=Guid.NewGuid().ToString("N");var cursor=new SqlWriteFeedCursor(owner.ProtocolEpoch,15,2,7);
                var parentBasis=new SqlFinancialGraphOriginal(nonce,owner with {ContractId=1,StageOf=null},original){EstimateCells=true,ClientStageMoney=model};
                var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
                Assert.Null(new LinkedStageClientMoney.ReadSource(parentBasis,cursor,kinds).TryBorrowStage(basis with {FixtureNonce=nonce},document,cursor,kinds,default));
                basis=basis with {ClientStageMoney=borrowed};
            }
            var command=SqlFinancialGraphCommand.CreateCells(basis,"price",new Dictionary<long,string>{[position]="30.125"},Guid.NewGuid(),Guid.NewGuid());
            Assert.True(command.HasLinkedClientMoney);
            var preview=Assert.IsType<SqlFinancialGraphCommand.LinkedClientPreview>(command.PreviewLinkedClientMoney(document,default,selected:[position]));
            Assert.Equal(own.Totals.DiscountPercent,preview.Parent.Totals.DiscountPercent);
            Assert.Equal(own.Totals.VatRate,preview.Parent.Totals.VatRate);
            Assert.Equal(preview.Owners.After[id].Totals,preview.Parent.Totals);
            Assert.Equal(id==1?2:1,preview.Owners.After.Count);
            // Real Materials/Summary contract display entry points, not another
            // calculation in the test. The complete writer intent reaches both.
            var material=new CostMaterialsPosition(position,sy,null,row.Name,row.Unit,row.Qty,row.Price,null,null,"","","",false)
                .CaptureNativeSaleInputs(qty,25.125d);
            var summaryRow=SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(
                position,sy,row.Name,row.Unit,qty,25.125d,null,null,3d,null,"","","",true,null),roundClientRows:round);
            var materials=new CostMaterialsData([], [material],own.Totals.Transport,null,false)
                {NativeRowRounding=new(form,document.RowRounding)};
            var summary=new CostSummaryData([], [summaryRow],[],[],own.Totals.Smr)
                {DocumentTotals=own.Totals,RowRounding=document.RowRounding,RoundClientRows=round};
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            Assert.Equal(preview.Parent.Totals,SqlServerCostSummary.PreviewMaterialsContract(document,materials,
                [prepared.Intent.Changes],default,rootWriter:prepared));
            Assert.Equal(preview.Parent.Totals,SqlServerCostSummary.PreviewContract(document,summary,
                [prepared.Intent.Changes],default,rootWriter:prepared));
            var beforeModel=basis.ClientStageMoney!;
            Assert.Same(preview.Owners,beforeModel.Project(ownerGraph,command.ExpectedGraph,default));
            var exactTerms=terms.Where(x=>id==1 || x.Key==id).ToDictionary();
            var exactOrders=orders.Where(x=>id==1 || x.Key==position).ToDictionary();
            LinkedStageClientMoney Fresh(SqlLinkedFinancialGraph.Snapshot g)=>Assert.IsType<LinkedStageClientMoney>(
                LinkedStageClientMoney.FromNative(g,exactTerms,exactOrders));
            var terminal=Fresh(command.ExpectedGraph);
            Assert.True(terminal.TryReuseTerminalCalculation(command,default));
            Assert.Same(preview.Owners.After,terminal.Project(command.ExpectedGraph,command.ExpectedGraph,default)!.Before);
            var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
            var inverse=command.CreateInverse(command.Intent.ClientSessionId,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
            Assert.Same(ownerGraph,inverse.ExpectedGraph);
            var restored=Fresh(inverse.ExpectedGraph);
            Assert.True(restored.TryReuseTerminalCalculation(inverse,default));
            Assert.Same(preview.Owners.Before,restored.Project(ownerGraph,ownerGraph,default)!.Before);
            Assert.False(Fresh(new(command.ExpectedGraph.OwnerId,command.ExpectedGraph.Cells.ToDictionary())).TryReuseTerminalCalculation(command,default));
            exactTerms[id]=(SqlWriteValue.From(Math.BitIncrement((double)terms[id].Vat.Value!)),terms[id].Discount);
            Assert.False(Fresh(command.ExpectedGraph).TryReuseTerminalCalculation(command,default));
            exactTerms[id]=(terms[id].Vat,SqlWriteValue.From(Math.BitIncrement((double)terms[id].Discount.Value!)));
            Assert.False(Fresh(command.ExpectedGraph).TryReuseTerminalCalculation(command,default));
            exactTerms[id]=terms[id];exactOrders[position]=2;
            Assert.False(Fresh(command.ExpectedGraph).TryReuseTerminalCalculation(command,default));
            Assert.Null(command.PreviewLinkedClientMoney(document with {MoneyFromStages=true},default,selected:[position]));
            if(mode=="pos")
            {
                var work=SqlFinancialGraphCommand.CreateCells(basis,"work_price",
                    new Dictionary<long,string>{[position]="5.125"},Guid.NewGuid(),Guid.NewGuid());
                var workPreview=Assert.IsType<SqlFinancialGraphCommand.LinkedClientPreview>(
                    work.PreviewLinkedClientMoney(document,default,selected:[position]));
                Assert.Equal((decimal)qty*5.125m,workPreview.Parent.Totals.Smr);
                Assert.Equal(own.Totals.Materials,workPreview.Parent.Totals.Materials);
                Assert.Equal(own.Totals.VatRate,workPreview.Parent.Totals.VatRate);
                Assert.Equal(own.Totals.DiscountPercent,workPreview.Parent.Totals.DiscountPercent);
                if(id==1)Assert.Same(workPreview.Owners.Before[2],workPreview.Owners.After[2]);
            }
        }
        Assert.Null(model.Project(after,projected,default)); // exact original reference
        Assert.Null(LinkedStageClientMoney.FromNative(original,terms,new Dictionary<long,long?>{[21]=1}));
        foreach (long protectedId in new[]{1L,2L})
        {
            var signed=cells.ToDictionary();
            signed[new(SqlWriteEntity.Contract,protectedId,"locked")]=SqlWriteValue.From(true);
            Assert.Null(LinkedStageClientMoney.FromNative(new(1,signed),terms,orders));
            Assert.Equal(SqlWriteValue.From(false),original.Cells[new(SqlWriteEntity.Contract,protectedId,"locked")]);
        }
        next[new(SqlWriteEntity.Contract,2,"locked")]=SqlWriteValue.From(true);
        Assert.Null(model.Project(original,new(1,next),default));
    }

    [Fact]
    public void ActualStageNavigationAndCardsUseSameConfirmedOwnerCheckpointWithoutNewAuthority()
    {
        var app=AppResourceSource.AppDirectory();var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var handoff=File.ReadAllText(Path.Combine(db,"SqlLinkedFinancialGraph.ClientMoney.Handoff.cs"));
        Assert.Contains("actual.IsSameCompletedCheckpoint(Cursor)",handoff);
        Assert.Contains("!child.Graph.HasCompleteNativeSnapshot",handoff);
        Assert.Contains("!Kinds.SetEquals(kinds)",handoff);
        Assert.Contains("owner.CompanyId!=Original.Identity.CompanyId",handoff);
        Assert.Contains("!actual.Equals(pair.Value)",handoff);
        Assert.Contains("money.Totals!=document.Totals",handoff);
        Assert.Contains("new StageDistributionProjection(stages,allocations,formulas)",handoff);
        var shell=File.ReadAllText(Path.Combine(app,"MainWindow.SqlServer.cs"));
        Assert.Contains("parentPage.CaptureLinkedMoneySource(connection,nonce,cursor,navigation:true)",shell);
        Assert.Contains("page.RequireScopedRefreshOnAttach(cursor,linkedOpening)",shell);
        Assert.Contains("new EstimateView(_serverConn, restored, connection, nonce, cursor,linkedOpening)",shell);
        Assert.Contains("if (!CanLeaveScopedEstimate())",shell);
        var read=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedDiscount.cs"));
        Assert.Contains("var linkedOpening=_linkedStageOpening;",read);
        Assert.Contains("_linkedStageOpening=null;",read);
        Assert.Contains("linkedOpening:pending is null && !hasCellReadbacks && !checkpoint.HistoryLost",read);
        var finance=File.ReadAllText(Path.Combine(app,"EstimateView.FinancialGraph.cs"));
        Assert.Contains("HasUnsettledCacheWrites || navigation && !CanTransferDocument",finance);
        Assert.Contains("linkedOpening?.TryBorrowStage(original,linkedDocument,cursor,kinds,token)",finance);
        Assert.Contains("borrowed??LinkedStageClientMoney.TryRead(connection,transaction,original,token,fullParentOrders)",finance);
        var stages=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedStages.cs"));
        Assert.Contains("CaptureLinkedMoneySource(connection,nonce,floor,navigation:false)",stages);
        var distribution=File.ReadAllText(Path.Combine(db,"SqlServerStages.ScopedRead.cs"));
        Assert.Contains("source.TryStageTotals(nonce,fullId,cursor,name,stages,rest,rows,ct)",distribution);
        Assert.Contains("borrowed??Totals.ReadSelected(conn, selected, ct, tx, rehearsalSchema: 32)",distribution);
    }

    [Fact]
    public void ActualScalarEstimateAdmissionPaintsAndRollsBackTheSameCanonicalFooterAsGroup()
    {
        var app=AppResourceSource.AppDirectory();
        var finance=File.ReadAllText(Path.Combine(app,"EstimateView.FinancialGraph.cs"))
            .Split("private async Task SubmitFinancialInputAsync(")[1]
            .Split("private async Task SubmitFinancialSummaryMarkupInputAsync(")[0];
        Assert.Contains("(!groupWork && ids.Count==1 || groupRates is not null)",finance);
        Assert.Contains("ReferenceEquals(command.Intent,linked.Intent)",finance);
        Assert.Contains("linked.PreviewLinkedClientMoney(document,CancellationToken.None,ids)",finance);
        Assert.Contains("return WithFinancialDisplay(SqlWriteExecutor.Prepare(command.Intent, command));",finance);
        var scalar=finance[(finance.IndexOf("var target=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,field);",StringComparison.Ordinal))..];
        var accepted=scalar.IndexOf("displayAccepted:()=>",StringComparison.Ordinal);
        var native=scalar.IndexOf("source.MatchesNativeNumber(field,native.Expected)",StringComparison.Ordinal);
        var paint=scalar.IndexOf("BeginAdmittedFinancialFooterPreview(document,linked,MoneySourceCurrent)",StringComparison.Ordinal);
        Assert.True(accepted>=0 && native>accepted && paint>native);
        Assert.Contains("if(native is null || !OwnerCurrent() || !ReferenceEquals(row.Source,source))return;",scalar);
        Assert.Contains("NotifyPendingCellOutcome(moneyPreview,outcome);",scalar);
        var display=File.ReadAllText(Path.Combine(app,"EstimateView.PricePreview.cs"));
        var footer=display.Split("private Action<PendingCellOutcome>? BeginAdmittedFinancialFooterPreview(")[1]
            .Split("private Task SubmitScopedGroupedPriceAsync(")[0];
        Assert.Contains("if(document is null || !sourceCurrent())return null;",footer);
        Assert.Contains("PublishCellMoneyTotals(image,preserveEditor:true);",footer);
        Assert.Contains("if(outcome==PendingCellOutcome.Confirmed || !painted || !sourceCurrent())return;",footer);
        Assert.Contains("PublishEstimateMoney(document,preserveEditor:true);",footer);
        Assert.Contains("moneyPreview=BeginAdmittedFinancialFooterPreview(document,linked,SourceCurrent)",display);
    }

    [Fact]
    public void ActualThreeDisplayPathsRetainOneFullIntentAndUseCanonicalParentProjection()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var common=File.ReadAllText(Path.Combine(db,"SqlLinkedFinancialGraph.ClientMoney.cs"));
        Assert.Contains("Totals.CalculateOne(rules,header,sy,rows,rows.Length)",common);
        Assert.Contains("SELECT p.id,p.[order]",common);
        Assert.DoesNotContain("SELECT p.id,p.qty,p.price",common);
        Assert.Contains("model.Project(original.Graph,expected,token)",common);
        Assert.Contains("model.MatchesOrder(row.Id,coordinate.Order)",common);
        var kp=File.ReadAllText(Path.Combine(app,"EstimateView.FinancialGraph.cs"));
        Assert.Contains("linked.PreviewLinkedClientMoney(document,CancellationToken.None,ids)",kp);
        Assert.Contains("SqlFinancialGraphCommand {HasLinkedClientMoney:true} linked",kp);
        Assert.Contains("original.Graph.HasOtherContract || original.Identity.StageOf is not null",kp);
        Assert.DoesNotContain("document is {MoneyFromStages:true}",kp);
        var reader=File.ReadAllText(Path.Combine(db,"..","Domain","Estimate.cs"));
        Assert.Contains("st.stage_sum IS NOT NULL AND ISNULL(st.stage_rest,0)=0",reader);
        Assert.Contains("if(source.MoneyFromStages || source.Locked",common);
        Assert.Contains("original.Graph.HasCompleteNativeSnapshot && !ownTerminal",common);
        var shared=File.ReadAllText(Path.Combine(db,"SqlServerCostSummary.ContractPreview.cs"));
        Assert.Contains("linked.PreviewLinkedClientMoney(estimate,token,materials:materials,summary:summary)",shared);
        Assert.Contains("ReferenceEquals(operation,rootWriter.Intent.Changes)",shared);
        Assert.Contains("if(rootWriter?.Adapter is SqlFinancialGraphCommand {HasLinkedClientMoney:true} linked)",shared);
        Assert.Contains("if(estimate.MoneyFromStages)return null;",shared);
        var materials=File.ReadAllText(Path.Combine(app,"EstimateView.Materials.PricePreview.cs"));
        Assert.Contains("Inputs = changes, NativeWriter=linked is not null?writer:null",materials);
        var summary=File.ReadAllText(Path.Combine(app,"EstimateView.CostSummary.Aggregates.cs"));
        Assert.Contains("Inputs:prepared.Intent.Changes,RootWriter:writer",summary);
        Assert.Contains("graph.LinkedParentChanges(rows.Keys.ToArray())",summary);
    }
}
