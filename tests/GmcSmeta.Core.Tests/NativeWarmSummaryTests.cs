using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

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
    [InlineData("price-company","sum","ok")]
    [InlineData("price-company","systems","foreign")]
    [InlineData("price-company-group","sum","ok")]
    [InlineData("price-company-group","systems","position")]
    [InlineData("work_price","pos","ok")]
    [InlineData("work_price","pos","signed")]
    [InlineData("work_price-company","pos","ok")]
    [InlineData("work_price-company-group","pos","ok")]
    [InlineData("work_price-company-group","pos","act-work")]
    [InlineData("work_price-company-group","pos","formulas")]
    [InlineData("purchase_price-company-group","sum","ok")]
    [InlineData("purchase_price-company-group","sum","missing")]
    [InlineData("purchase_price-company-book","sum","ok")]
    [InlineData("work_price-company-group","pos","receipt")]
    public void FullLinkedRootReadbackRetainsOnlyExactConfirmedGraphAndChangedPositions(string field,string mode,string drift)
    {
        var company=field.Contains("-company");var group=field.EndsWith("-group");var book=field.EndsWith("-book");
        field=field.Split('-')[0];
        (string[] Names,object?[][] Rows)[] Native()
        {
            var rows=NativeGraph();
            rows[0].Rows[0][3]="kp";rows[0].Rows[0][9]=mode;
            if(field=="price")rows[0].Rows[1][6]=null;
            if(group)rows[2]=(rows[2].Names,[..rows[2].Rows,
                [13L,"Второй материал","шт",5L,null,null,false,2d,7d,4d,null,0d,0d,0d]]);
            return rows;
        }
        var native=Native();
        using var sourceReader=ScriptedReader.Of(native);
        var graph=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(SqlLinkedFinancialGraph.Read(Owner,sourceReader,null));
        var owner=new SqlSectionIdentity(Owner,9,Epoch,"kp","kp",company?3L:null,null,null,"",null,null,null,false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,graph){EstimateCells=true};
        // Company/display companion proofs are separate; an exact full graph
        // must never publish an old capability map under its new reference.
        if(company) original=original with {IndependentCompanyQuantities=new HashSet<long>(),
            AddressedPurchases=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>()};
        var session=Guid.NewGuid();
        var inputs=new Dictionary<long,string>{{11,"15.25"}};
        if(group)inputs.Add(13,"15.25");
        // Cost tab may have its own stricter writer authority; only the
        // original parent *display* retains EstimateCells, not the command.
        var writer=book?original with {EstimateCells=false}:original;
        var command=field=="qty" ?
            SqlFinancialGraphCommand.CreateEstimateRootQuantity(writer,11,"3.25",Guid.NewGuid(),session) :
            SqlFinancialGraphCommand.CreateCells(writer,field,inputs,Guid.NewGuid(),session);
        Assert.Equal(field=="price"?15.25d:12.5d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,12,"price")].Value);
        if(field=="qty")
        {
            Assert.Equal(3.25d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,11,"qty")].Value);
            foreach(var (target,value) in graph.Cells)
                if(target.Id!=11 || target.Entity!=SqlWriteEntity.Position || target.Field is not ("qty" or "formulas"))
                    Assert.Equal(value,command.ExpectedGraph.Cells[target]); // signed/other stage, KS and all articles
        }
        if(field=="work_price")
        {
            Assert.Equal(15.25d,command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,80,"work_price")].Value);
            Assert.Equal(15.25d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Act,40,"smr_amount")].Value);
            Assert.Equal(0d,command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,81,"work_price")].Value);
            Assert.Equal(0d,command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,82,"work_price")].Value);
        }
        if(group)Assert.Equal(15.25d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,13,field)].Value);
        Assert.Equal(12d,command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,81,"price")].Value); // signed peer
        Assert.Equal(11d,command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,82,"price")].Value); // foreign signed peer
        SqlWriteReceipt Receipt(SqlFinancialGraphCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlFinancialGraphOriginal? Advance(SqlFinancialGraphCommand cmd,SqlFinancialGraphOriginal prior,long version,string fault)
        {
            var receipt=Receipt(cmd);
            var floor=new SqlWriteFeedCursor(Epoch,version,1,7);var cursor=new SqlWriteFeedCursor(Epoch,version+1,1,7);
            var targets=receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray();
            if(fault=="receipt")targets=targets.SkipLast(1).ToArray();
            var page=new SqlWriteFeedPage(cursor,[new(fault=="foreign"?Guid.NewGuid():receipt.OperationId,session,Epoch,
                receipt.RequestFingerprint,version+1,targets)],
                silentJournalEntries:fault=="silent");
            return cmd.AdvanceOwnLinkedRootPublication(original.FixtureNonce,prior,owner,floor,page,receipt,session,(expected,ids)=>
            {
                var addressed=field=="price"?new List<long>{11,12}:new List<long>{11};
                if(group)addressed.Add(13);
                Assert.Equal(addressed,ids.Order());
                var sets=Native();
                SqlWriteEntity[] entities=[SqlWriteEntity.Contract,SqlWriteEntity.System,SqlWriteEntity.Position,
                    SqlWriteEntity.Act,SqlWriteEntity.ActLine,SqlWriteEntity.Object,SqlWriteEntity.Tag];
                for(int set=0;set<sets.Length;set++)
                    foreach(var row in sets[set].Rows)
                        for(int col=1;col<row.Length;col++)
                            row[col]=expected.Cells[new(entities[set],(long)row[0]!,sets[set].Names[col])].Value;
                if(fault=="position")
                {
                    var r=sets[2].Rows[field=="qty"?0:1];
                    var col=Array.IndexOf(PositionColumns,field);
                    r[col]=Math.BitIncrement((double)r[col]!);
                }
                if(fault=="formulas")sets[2].Rows[0][10]="{ }";
                sets[2]=(sets[2].Names,sets[2].Rows.Where(r=>ids.Contains((long)r[0]!)).ToArray());
                if(fault=="missing")sets[2]=(sets[2].Names,sets[2].Rows.SkipLast(1).ToArray());
                if(fault=="extra")sets[2]=(sets[2].Names,[..sets[2].Rows,sets[2].Rows[0]]);
                if(fault=="signed")sets[4].Rows[1][3]=Math.BitIncrement(12d);
                if(fault=="act-work")sets[3].Rows[0][3]=Math.BitIncrement((double)sets[3].Rows[0][3]!);
                if(fault=="stage-money")sets[0].Rows[1][12]=Math.BitIncrement((double)sets[0].Rows[1][12]!);
                using var reader=ScriptedReader.Of(sets[0],sets[1],sets[3],sets[4],sets[5],sets[6],sets[2]);
                return SqlLinkedFinancialGraph.DecodeLinkedTerminalCurrent(reader,expected,ids,default);
            });
        }
        var result=Advance(command,original,10,drift);
        if(drift!="ok"){Assert.Null(result);return;}
        var terminal=Assert.IsType<SqlFinancialGraphOriginal>(result);
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,terminal.Graph));
        Assert.True(terminal.EstimateCells);
        Assert.Null(terminal.AddressedPurchases);Assert.Null(terminal.IndependentCompanyQuantities);
        Assert.Null(terminal.ClientStageMoney); // independent native sidecar is captured by SQL wrapper
        Assert.Equal(12.5d,graph.Cells[new(SqlWriteEntity.Position,12,"price")].Value);
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        var restored=Assert.IsType<SqlFinancialGraphOriginal>(Advance(inverse,terminal,11,"ok"));
        Assert.True(SqlLinkedFinancialGraph.Same(graph,restored.Graph));
    }

    [Theory]
    [InlineData("price","ok",true)]
    [InlineData("work_price","ok",false)]
    [InlineData("price","source-postimage",true)]
    [InlineData("work_price","system-source-postimage",false)]
    [InlineData("price","raw-price",true)]
    [InlineData("work_price","terms",true)]
    [InlineData("price","missing",true)]
    [InlineData("work_price","extra",false)]
    [InlineData("price","foreign",true)]
    [InlineData("price","silent",false)]
    [InlineData("work_price","changed-owner",true)]
    [InlineData("price","fixed",true)]
    [InlineData("work_price","acts",true)]
    [InlineData("price","detached-model",false)]
    [InlineData("price","wrong-parent",true)]
    [InlineData("work_price","no-source",false)]
    [InlineData("price","child",true)]
    [InlineData("price","group",true)]
    public void LeafStageOwnScalarAndInverseReuseTheSameNativeTerminalReader(string field,string fault,bool company)
    {
        const long stage=18,position=12,other=14;
        (string[] Names,object?[][] Rows)[] Native()
        {
            var data=NativeGraph();
            var header=data[0].Rows[1];header[6]=fault=="fixed"?25d:null;header[9]=field=="work_price"?"pos":"sum";
            data[0]=(data[0].Names,[header]);
            data[1]=(data[1].Names,[data[1].Rows[1]]);
            var row=data[2].Rows[1];
            if(fault=="no-source")row[4]=null;
            data[2]=(data[2].Names,[row,[other,"Other","pc",6L,13L,fault=="child"?position:null,false,3d,7d,4d,"{}",2d,0d,0d]]);
            data[3]=(data[3].Names,fault=="acts"?[data[3].Rows[1]]:[]);
            data[4]=(data[4].Names,fault=="acts"?[data[4].Rows[1]]:[]);
            return data;
        }
        using var sourceReader=ScriptedReader.Of(Native());
        var graph=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(SqlLinkedFinancialGraph.Read(stage,sourceReader,null));
        Assert.False(graph.HasOtherContract);
        var owner=new SqlSectionIdentity(stage,9,Epoch,"kp","kp",company?3L:null,null,null,"",null,null,null,false,true,
            StageOf:Owner,ParentKind:fault=="wrong-parent"?"main":"kp");
        var terms=new Dictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)> { [stage]=(SqlWriteValue.From(10d),SqlWriteValue.From(3d)) };
        var orders=new Dictionary<long,long?>{[position]=1,[other]=2};
        LinkedStageClientMoney? Fresh(SqlLinkedFinancialGraph.Snapshot g)=>LinkedStageClientMoney.FromNative(g,terms,orders);
        var model=Fresh(fault=="detached-model"?new(stage,graph.Cells.ToDictionary()):graph);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,graph)
            {EstimateCells=true,ClientStageMoney=model};
        bool scope=fault is not ("fixed" or "acts" or "detached-model" or "wrong-parent");
        Assert.Equal(scope,SqlFinancialGraphCommand.HasLinkedRootPublicationGraph(original));
        var session=Guid.NewGuid();
        var inputs=new Dictionary<long,string>{{position,"15.25"}};
        if(fault=="group")inputs.Add(other,"15.25");
        var command=SqlFinancialGraphCommand.CreateCells(original,field,inputs,Guid.NewGuid(),session);
        Assert.Equal(15.25d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,position,field)].Value);
        Assert.Equal(fault=="group"?15.25d:field=="price"?7d:2d,
            command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,other,field)].Value);
        Assert.Equal(graph.Cells[new(SqlWriteEntity.Contract,stage,"smr_amount")],
            command.ExpectedGraph.Cells[new(SqlWriteEntity.Contract,stage,"smr_amount")]);
        int calls=0;
        SqlWriteReceipt Receipt(SqlFinancialGraphCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlFinancialGraphOriginal? Advance(SqlFinancialGraphCommand cmd,SqlFinancialGraphOriginal prior,long version,string drift)
        {
            var receipt=Receipt(cmd);
            var floor=new SqlWriteFeedCursor(Epoch,version,1,7);var cursor=new SqlWriteFeedCursor(Epoch,version+1,1,7);
            var page=new SqlWriteFeedPage(cursor,[new(drift=="foreign"?Guid.NewGuid():receipt.OperationId,session,Epoch,
                receipt.RequestFingerprint,version+1,receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray())],
                silentJournalEntries:drift=="silent");
            return cmd.AdvanceOwnLinkedRootPublication(original.FixtureNonce,prior,
                drift=="changed-owner"?(owner with {StageOf=Owner+100}):owner,floor,page,receipt,session,(expected,ids)=>
            {
                calls++;
                Assert.Equal(new[]{position},ids.Order());
                var sets=Native();
                SqlWriteEntity[] entities=[SqlWriteEntity.Contract,SqlWriteEntity.System,SqlWriteEntity.Position,
                    SqlWriteEntity.Act,SqlWriteEntity.ActLine,SqlWriteEntity.Object,SqlWriteEntity.Tag];
                for(int set=0;set<sets.Length;set++)
                    foreach(var row in sets[set].Rows)
                        for(int col=1;col<row.Length;col++)
                            row[col]=expected.Cells[new(entities[set],(long)row[0]!,sets[set].Names[col])].Value;
                if(drift=="source-postimage")sets[2].Rows[0][4]=99L;
                if(drift=="system-source-postimage")sets[1].Rows[0][3]=99L;
                if(drift=="raw-price")sets[2].Rows[0][8]=Math.BitIncrement((double)sets[2].Rows[0][8]!);
                if(drift=="terms")sets[0].Rows[0][12]=Math.BitIncrement((double)sets[0].Rows[0][12]!);
                if(drift=="missing")sets[2]=(sets[2].Names,[]);
                else if(drift!="extra")sets[2]=(sets[2].Names,sets[2].Rows.Where(r=>ids.Contains((long)r[0]!)).ToArray());
                using var reader=ScriptedReader.Of(sets[0],sets[1],sets[3],sets[4],sets[5],sets[6],sets[2]);
                return SqlLinkedFinancialGraph.DecodeLinkedTerminalCurrent(reader,expected,ids,default);
            });
        }
        LinkedStageClientMoney.Frame? frame=fault=="ok"?model!.Project(graph,command.ExpectedGraph,default):null;
        var retained=Advance(command,original,20,fault);
        if(fault!="ok")
        {
            Assert.Null(retained);
            Assert.Equal(fault is "source-postimage" or "system-source-postimage" or "raw-price" or "terms" or "missing" or "extra"?1:0,calls);
            return;
        }
        var canonical=Assert.IsType<LinkedStageClientMoney.Frame>(frame);
        var before=canonical.Before[(int)stage].Totals;var after=canonical.After[(int)stage].Totals;
        Assert.Equal(10m,after.VatRate);Assert.Equal(3m,after.DiscountPercent);
        Assert.Equal(field=="price"?before.Materials+2.75m:before.Materials,after.Materials);
        Assert.Equal(field=="work_price"?before.Smr+15.25m:before.Smr,after.Smr);
        var terminal=Assert.IsType<SqlFinancialGraphOriginal>(retained);
        Assert.Same(command.ExpectedGraph,terminal.Graph);
        Assert.Null(terminal.ClientStageMoney); // independent terms/order must be read before publishing
        Assert.Null(terminal.IndependentCompanyQuantities);Assert.Null(terminal.AddressedPurchases);
        var fresh=Assert.IsType<LinkedStageClientMoney>(Fresh(terminal.Graph));
        Assert.True(fresh.TryReuseTerminalCalculation(command,default));
        terminal=terminal with {ClientStageMoney=fresh};
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        var restored=Assert.IsType<SqlFinancialGraphOriginal>(Advance(inverse,terminal,21,"ok"));
        Assert.Same(graph,restored.Graph);Assert.Equal(2,calls);
        var inverseMoney=Assert.IsType<LinkedStageClientMoney>(Fresh(restored.Graph));
        Assert.True(inverseMoney.TryReuseTerminalCalculation(inverse,default));
        Assert.Equal(before,inverseMoney.Project(graph,graph,default)!.Before[(int)stage].Totals);
    }

    [Fact]
    public void FullLinkedPublicationUsesOneTerminalGraphAndFreshIndependentCapabilities()
    {
        var app=AppResourceSource.AppDirectory();
        var core=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var reader=File.ReadAllText(Path.Combine(core,"SqlFinancialGraphCommand.LinkedPublication.cs"));
        var read=reader.Split("internal SqlFinancialGraphOriginal? ReadOwnLinkedRootPublication(")[1];
        Assert.Contains("(terminal=LinkedStageClientMoney.TerminalRead.Capture(conn,tx,graph,ids,token)) is not null",read);
        Assert.DoesNotContain("SqlLinkedFinancialGraph.Read(conn,tx",read);
        Assert.Contains("ReadIndependentCompanyQuantities(conn,tx,current,token:token)",read);
        Assert.Contains("AddressedPurchase.CaptureAll(conn,tx,retained,token)",read);
        Assert.Contains("LinkedStageClientMoney.TryReadOwnTerminal(conn,tx,retained,this,own,session,token,fullParentOrders,terminal)",read);
        var sql=File.ReadAllText(Path.Combine(core,"SqlLinkedFinancialGraph.cs"));
        Assert.Contains("WarmLinkedTermsSql+\"\\n\"+PositionGraphSql+\" WHERE p.id IN (\"",sql);
        var ui=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedDiscount.cs"));
        var branch=ui.Split("if(pendingReadback is not {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand fullSale}")[1]
            .Split("if(addressedCost is null && capturedSummaryPlanning")[0];
        Assert.Contains("linkedPage.Cursor.IsSameCompletedCheckpoint(cursor)",branch);
        Assert.Contains("fullSale.ReadOwnLinkedRootPublication(conn,tx,nonce,linkedBefore.Original,linkedOwner,linkedFloor,",branch);
        Assert.Contains("SqlFinancialGraphCommand.HasLinkedRootPublicationGraph(linkedBefore.Original)",branch);
        Assert.Contains("estimate_scoped_full_linked_leaf_stage_graph_retained",branch);
        Assert.DoesNotContain("linkedOwner.CompanyId is not null",branch);
        Assert.Contains("return new(cursor,retainedLinked);",branch);
    }

    [Theory]
    [InlineData("systems","ok")]
    [InlineData("sum","ok")]
    [InlineData("pos","ok")]
    [InlineData("percent","ok")]
    [InlineData("systems","stage-system")]
    [InlineData("systems","stage-header")]
    [InlineData("systems","source")]
    [InlineData("systems","order")]
    [InlineData("systems","rate")]
    [InlineData("systems","raw-position")]
    [InlineData("systems","foreign")]
    [InlineData("systems","direct")]
    public void LinkedAggregateSystemReadbackKeepsExactStageModelAndOwnInverse(string mode,string drift)
    {
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var native=NativeGraph();
        native[0].Rows[0][3]="kp";native[0].Rows[0][9]=mode;
        native[0].Rows[1][6]=null;
        native[1]=(native[1].Names,[..native[1].Rows,[7L,"Другой",Owner,null,Math.BitIncrement(100d)]]);
        native[3]=(native[3].Names,[]);native[4]=(native[4].Names,[]);
        using var sourceReader=ScriptedReader.Of(native);
        var graph=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(SqlLinkedFinancialGraph.Read(Owner,sourceReader,null));
        var owner=new SqlSectionIdentity(Owner,9,Epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var terms=new Dictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)>{{Owner,(V(20d),V(5d))},{18,(V(10d),V(3d))}};
        var orders=new Dictionary<long,long?>{{11,1},{12,2}};
        var model=Assert.IsType<LinkedStageClientMoney>(LinkedStageClientMoney.FromNative(graph,terms,orders));
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,graph){EstimateCells=true,ClientStageMoney=model};
        var session=Guid.NewGuid();var direct=drift=="direct";
        var articleValues=Enum.GetValues<SqlTotalsArticle>().Select(_=>V(null)).ToArray();
        articleValues[(int)SqlTotalsArticle.SmrAmount]=V(3d);articleValues[(int)SqlTotalsArticle.SmrPercent]=V(0d);
        articleValues[(int)SqlTotalsArticle.TransportAmount]=V(4d);articleValues[(int)SqlTotalsArticle.PnrAmount]=V(5d);
        SqlSystemSmrTransferOriginal Native(string currentMode,double currentAmount,bool staleSource=false)
        {
            var article=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Single().Invoke(
                [Owner,9L,Epoch,V("kp"),articleValues,V(false),V(currentMode),true,null,owner,false,true,false,false]);
            return (SqlSystemSmrTransferOriginal)typeof(SqlSystemSmrTransferOriginal).GetConstructors(
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Single().Invoke(
                [article,new SqlSystemSmrTransfer.Entry[]{new(5,direct?0m:12m,V(currentAmount),direct?V("Раздел"):null)},
                    direct?(long?)5:null,null,direct?null:staleSource?"different-source":"native-source",null]);
        }
        var start=Native(mode,3d);
        var command=direct?SqlSystemSmrTransferCommand.CreateOwnedDirect(original.FixtureNonce,start,Guid.NewGuid(),session,12m):
            SqlSystemSmrTransferCommand.CreateOwnedSchema32(original.FixtureNonce,start,Guid.NewGuid(),session,Guid.NewGuid());
        SqlWriteReceipt Receipt(SqlSystemSmrTransferCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlFinancialGraphOriginal? Advance(SqlSystemSmrTransferCommand cmd,SqlFinancialGraphOriginal prior,long version,string fault)
        {
            var receipt=Receipt(cmd);
            var floor=new SqlWriteFeedCursor(Epoch,version,1,7);var cursor=new SqlWriteFeedCursor(Epoch,version+1,1,7);
            var page=new SqlWriteFeedPage(cursor,[new(fault=="foreign"?Guid.NewGuid():receipt.OperationId,session,Epoch,
                receipt.RequestFingerprint,version+1,receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray())]);
            var actual=receipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
            double system=(double)actual[new(SqlWriteEntity.System,5,"smr_amount")].Value!;
            var terminalMode=actual.GetValueOrDefault(new(SqlWriteEntity.Contract,Owner,"smr_mode"))?.Value as string??"systems";
            var totals=Totals.CalculateOne(new TagRules(),new((int)Owner,"kp","kp",20m,terminalMode,3m,0m,4m,5m,5m),
                [new(5,(decimal)system),new(7,100m)],[new(5,2m,12.5m,0m,false,false)],1);
            var row=new EstimateRow(RowKind.Position,1,1,11,false,"1","Материал","шт",2m,12.5m,25m,9m,false,"")
                {SystemId=5,WorkPrice=0m};
            row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(2d,fault=="raw-position"?12.5d:Math.BitIncrement(12.5d),null));
            Totals.NativeClientValues.Bits(0d,out var bits);row.CaptureNativeWorkBits(bits);
            var document=new EstimateDocument((int)Owner,"","","","","kp",20m,false,false,"",2,1,[row],[row],totals)
            {SmrMode=terminalMode,RoundRows=false,RowRounding=TagRules.ParseRoundRows("{}"),FormRuleEvidence=new(true,"{}"),
                NativeVatRate=V(fault=="rate"?Math.BitIncrement(20d):20d),NativeDiscountRate=V(5d),
                NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{{11,(5,null,fault=="order"?3:1,null,false)}}};
            return cmd.AdvanceOwnSystemReadback(original.FixtureNonce,prior,owner,floor,page,receipt,session,actual,document,projected=>
            {
                var sets=NativeGraph();sets[1]=(sets[1].Names,[..sets[1].Rows,[7L,"Другой",Owner,null,0d]]);
                sets[3]=(sets[3].Names,[]);sets[4]=(sets[4].Names,[]);
                SqlWriteEntity[] entities=[SqlWriteEntity.Contract,SqlWriteEntity.System,SqlWriteEntity.Position,
                    SqlWriteEntity.Act,SqlWriteEntity.ActLine,SqlWriteEntity.Object,SqlWriteEntity.Tag];
                for(int set=0;set<sets.Length;set++)
                    foreach(var raw in sets[set].Rows)
                        for(int col=1;col<raw.Length;col++)raw[col]=projected.Cells[new(entities[set],(long)raw[0]!,sets[set].Names[col])].Value;
                if(fault=="stage-system")sets[1].Rows[1][4]=Math.BitIncrement(1d);
                if(fault=="stage-header")sets[0].Rows[1][12]=Math.BitIncrement(2d);
                using var reader=ScriptedReader.Of(sets[0],sets[1],sets[3],sets[4],sets[5],sets[6]);
                return SqlLinkedFinancialGraph.DecodeWarmLinkedTermsCurrent(reader,projected,default);
            },Native(terminalMode,system,fault=="source"));
        }
        var result=Advance(command,original,10,drift);
        if(drift!="ok"){Assert.Null(result);return;}
        var terminal=Assert.IsType<SqlFinancialGraphOriginal>(result);
        Assert.True(terminal.ClientStageMoney!.Owns(terminal.Graph));
        Assert.False(terminal.Graph.HasCompleteNativeSnapshot);
        Assert.Equal(V(12d),terminal.Graph.Cells[new(SqlWriteEntity.System,5,"smr_amount")]);
        Assert.Equal(V(1d),terminal.Graph.Cells[new(SqlWriteEntity.System,6,"smr_amount")]);
        Assert.Equal(V(Math.BitIncrement(100d)),terminal.Graph.Cells[new(SqlWriteEntity.System,7,"smr_amount")]);
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        var restored=Assert.IsType<SqlFinancialGraphOriginal>(Advance(inverse,terminal,11,"ok"));
        Assert.True(SqlLinkedFinancialGraph.Same(graph,restored.Graph));
        Assert.True(restored.ClientStageMoney!.Owns(restored.Graph));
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
