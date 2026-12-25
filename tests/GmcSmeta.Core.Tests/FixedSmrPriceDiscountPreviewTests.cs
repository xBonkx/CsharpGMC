using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class FixedSmrPriceDiscountPreviewTests
{
    private static readonly Guid Session=Guid.NewGuid();
    private const int Contract=42,SystemId=7,Position=19;
    private static readonly SqlSectionIdentity Owner=new(Contract,8,Guid.NewGuid(),"kp","kp",null,null,null,"",null,null,null,false,true);

    internal static (SqlFinancialGraphOriginal Native,EstimateDocument Source) Basis(bool vatTop=true,double sale=123.45d,
        string mode="sum",string name="Труба",double smr=34.57d)
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Add(SqlWriteEntity entity,long id,string key,object? value) => cells.Add(new(entity,id,key),SqlWriteValue.From(value));
        void Head(string key,object? value) => Add(SqlWriteEntity.Contract,Contract,key,value);
        void Row(string key,object? value) => Add(SqlWriteEntity.Position,Position,key,value);
        Head("object_id",8L);Head("kind","kp");Head("form","kp");Head("name","Расчёт");
        Head("stage_of",null);Head("stage_rest",false);Head("locked",false);
        Head("smr_mode",mode);Head("smr_amount",smr);Head("transport_amount",2.5d);Head("pnr_amount",1d);
        Add(SqlWriteEntity.Object,8,"archived",false);Add(SqlWriteEntity.System,SystemId,"contract_id",(long)Contract);
        Add(SqlWriteEntity.System,SystemId,"stage_sys_src",null);Add(SqlWriteEntity.System,SystemId,"smr_amount",34.57d);
        Row("system_id",(long)SystemId);Row("parent_id",null);Row("stage_src",null);Row("out_of_kp",false);
        Row("qty",3d);Row("price",sale);Row("work_price",4d);Row("formulas","{}");Row("name",name);
        var original=new SqlFinancialGraphOriginal("11111111111111111111111111111111",Owner,new(Contract,cells)){EstimateCells=true};
        decimal price=Money.FromDouble(sale);
        EstimateRow[] rows=[new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,0,null,false,""){SystemId=SystemId},
            new EstimateRow(RowKind.Position,1,1,Position,false,"",name,"шт",3,price,Money.Amount(3,price),null,false,"")
                {SystemId=SystemId,WorkPrice=4m,Formulas="{}"}];
        var document=new EstimateDocument(Contract,"Расчёт","","","","kp",20,vatTop,false,"",1,1,rows,rows[1..],
            new(Contract,"kp","kp",20,0,Money.FromDouble(smr),0,0,0,1,2.5m,1m)){RoundRows=true,SmrMode=mode,
            NativeSectionOrders=new Dictionary<int,int?>{[SystemId]=0},NativeSectionSources=new Dictionary<int,long?>{[SystemId]=null},
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[Position]=(SystemId,null,0,null,false)}};
        var read=EstimateDeletePreview.Calculate(document,rows,true);
        return (original,read with {Statistics=EstimateReader.Statistics(read.Totals)});
    }

    [Theory]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,false,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlWriteExecutionState.Rejected,false,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlWriteExecutionState.Unconfirmed,false,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,true,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlWriteExecutionState.Rejected,true,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlWriteExecutionState.Unconfirmed,true,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,true,SqlWriteExecutionState.Rejected,false)]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,true,SqlWriteExecutionState.Unconfirmed,false)]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,false,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,true,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlWriteExecutionState.Rejected,false,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlWriteExecutionState.Unconfirmed,false,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,false,SqlWriteExecutionState.Rejected,true)]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,false,SqlWriteExecutionState.Unconfirmed,true)]
    public async Task WarmMaterialsNoteHasItsOwnFifoAdmissionAndCannotSurviveFailedDiscount(
        SqlWriteExecutionState firstResult,bool samePriceRow,SqlWriteExecutionState noteResult,bool firstInvoice)
    {
        const int other=Position+1;
        var (native,doc)=Basis();
        // A positive whole-ruble price may remain exactly unchanged by the
        // actual discount. Its previously missing cost can then leave a
        // filtered group when the separate invoice arrives.
        var groupedInvoice=firstInvoice && samePriceRow;
        var otherName=groupedInvoice ? "Труба" : "Без цены";
        var otherPrice=groupedInvoice ? 1m : 0m;
        var rows=doc.Rows.Append(doc.Rows[1] with {Id=other,SortKey=2,Name=otherName,Price=otherPrice,Amount=3m*otherPrice}).ToArray();
        var orders=doc.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        orders[other]=(SystemId,null,1,null,false);
        doc=doc with { Rows=rows,PositionsInOrder=rows[1..],Positions=2,NativePositionOrders=orders,Totals=doc.Totals with {Positions=2} };
        if (groupedInvoice) doc=EstimateDeletePreview.Calculate(doc,rows,true);
        var cells=native.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        cells[new(SqlWriteEntity.Position,Position,"purchase_price")]=SqlWriteValue.From(null);
        cells[new(SqlWriteEntity.Position,Position,"unit")]=SqlWriteValue.From("шт");
        foreach(var (target,value) in cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position).ToArray())
            cells[new(target.Entity,other,target.Field)]=target.Field switch
            { "name"=>SqlWriteValue.From(otherName), "price"=>SqlWriteValue.From((double)otherPrice), _=>value };
        native=native with {Graph=new(Contract,cells)};
        var graph=Discount(native);
        var prefix=SqlWriteExecutor.Prepare(graph.Intent,graph);
        var preview=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(graph.PreviewEstimatePriceDiscount(doc));
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(doc,graph,preview,default));

        SqlNoteWriteBaseline Original(int id,string name,string? old=null,long system=SystemId,string field="cost_note")
        {
            using var table=new System.Data.DataTable();
            foreach(var t in new[]{typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),typeof(string),typeof(string),typeof(string),typeof(string)})
                table.Columns.Add("c"+table.Columns.Count,t);
            table.Rows.Add(native.Identity.ProtocolEpoch,system,8L,name,"шт",DBNull.Value,(object?)old??DBNull.Value,"Расчёт","Раздел",doc.Form);
            using var reader=table.CreateDataReader();Assert.True(reader.Read());
            return new(reader,Contract,id,true,field);
        }
        SqlWritePreparedCommand Prepare(SqlNoteWriteBaseline row,Guid? session=null)
        {
            var n=SqlSchema32NoteCommand.Create(native.FixtureNonce,row,Guid.NewGuid(),session??Session,"Заказать");
            return SqlWriteExecutor.Prepare(n.Intent,n);
        }
        var id=samePriceRow ? Position : other;
        var name=samePriceRow ? "Труба" : "Без цены";
        var original=Original(id,name);
        var note=Prepare(original);
        CostMaterialsPosition Priced(double raw)=>new CostMaterialsPosition(Position,SystemId,null,"Труба","шт",3,123.45m,null,null,"","","",false)
            .CaptureNativeSaleInputs(3d,raw);
        var source=samePriceRow ? Priced(123.45d) : null;
        var shown=source is null ? null : image.Materials(new CostMaterialsData([], [source],doc.Totals.Transport,null,false),default)!.Positions.Single();
        Assert.True(image.AllowsMaterialNote(prefix,note,original,source,shown));
        Assert.DoesNotContain(note.Intent.Expectations,e=>graph.Intent.Changes.Any(c=>c.Target==e.Target && !c.Expected.Equals(c.Desired)));
        var priceOriginal=Original(Position,"Труба");
        Assert.False(image.AllowsMaterialNote(prefix,Prepare(priceOriginal),priceOriginal)); // no published price witness
        Assert.False(image.AllowsMaterialNote(prefix,Prepare(original,Guid.NewGuid()),original,source,shown));
        Assert.False(image.AllowsMaterialNote(prefix,note,Original(id,"переименовано"),source,shown));
        Assert.False(image.AllowsMaterialNote(prefix,note,Original(id,name,"чужая"),source,shown));
        if (source is not null && shown is not null)
        {
            Assert.False(image.AllowsMaterialNote(prefix,note,original,Priced(Math.BitIncrement(123.45d)),shown));
            Assert.False(image.AllowsMaterialNote(prefix,note,original,source with {},shown));
            Assert.False(image.AllowsMaterialNote(prefix,note,original,source,shown with {CostNote="чужая"}));
            Assert.False(image.AllowsMaterialNote(prefix,note,original,source,shown with {Price=source.Price}));
            Assert.False(image.AllowsMaterialNote(prefix,note,original,source,shown with {SystemId=99}));
            var dependsOnPrice=new SqlWriteScopePlan(note.DomainScope.Requests.Append(
                new(new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Field,"price"),SqlWriteLockMode.Shared)));
            var conflict=new SqlWritePreparedCommand(note.Intent,note.Adapter,dependsOnPrice,note.ExecutionScope,note.FixtureNonce);
            Assert.False(image.AllowsMaterialNote(prefix,conflict,original,source,shown));
            var linked=Discount(native with {Identity=native.Identity with {CompanyId=52}});
            var projected=linked.PreviewEstimatePriceDiscount(doc);
            var held=projected is null ? null : AcceptedMoneyImage.FromSmrDiscount(doc,linked,projected,default);
            Assert.False(held?.IsDiscountedMaterialSale(source,shown)==true);
            var signed=cells.ToDictionary(p=>p.Key,p=>p.Value);
            signed[new(SqlWriteEntity.Act,7,"signed")]=SqlWriteValue.From(true);
            Assert.Null(Discount(native with {Graph=new(Contract,signed)}).PreviewEstimatePriceDiscount(doc));
        }
        if (firstInvoice)
        {
            var identity=Original(other,otherName,field:"note");
            SqlProcurementFieldOriginal Fact(long procurement=99, double? previous=null, bool signed=false) =>
                new(identity,procurement,SqlProcurementField.FactCost,SqlWriteValue.From(previous),null,documentLocked:signed);
            SqlWritePreparedCommand PrepareInvoice(SqlProcurementFieldOriginal original,Guid session,string value="27.25")
            {
                var c=SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(native.FixtureNonce,original,Guid.NewGuid(),session,value);
                return SqlWriteExecutor.Prepare(c.Intent,c);
            }
            var fact=Fact(); var plan=SqlWriteValue.From(null);
            var root=new CostMaterialsPosition(other,SystemId,null,otherName,"шт",3,otherPrice,null,null,groupedInvoice?"Снаб":"","","",false)
                {NativeProcurementId=99}.CaptureNativeSaleInputs(3d,(double)otherPrice);
            var paid=root with {Fact=27.25m};
            note=PrepareInvoice(fact,Session);
            Assert.True(image.AllowsFirstInvoice(prefix,note,fact,root,paid,plan));
            Assert.False(image.AllowsFirstInvoice(prefix,note,fact,root,paid,SqlWriteValue.From(0d)));
            Assert.False(image.AllowsFirstInvoice(prefix,note,fact,root with {},paid,plan));
            Assert.False(image.AllowsFirstInvoice(prefix,note,Fact(100),root,paid,plan));
            Assert.False(image.AllowsFirstInvoice(prefix,note,Fact(previous:0d),root,paid,plan));
            Assert.False(image.AllowsFirstInvoice(prefix,note,Fact(signed:true),root,paid,plan));
            Assert.False(image.AllowsFirstInvoice(prefix,note,fact,root,paid with {Price=otherPrice+1m},plan));
            Assert.False(image.AllowsFirstInvoice(prefix,PrepareInvoice(fact,Guid.NewGuid()),fact,root,paid,plan));
            var extra=new SqlWriteScopePlan(note.DomainScope.Requests.Append(
                new(new SqlWriteScopeKey(SqlWriteEntity.Position,Position,SqlWriteScopeRole.Field,"price"),SqlWriteLockMode.Shared)));
            Assert.False(image.AllowsFirstInvoice(prefix,new(note.Intent,note.Adapter,extra,note.ExecutionScope,note.FixtureNonce),fact,root,paid,plan));

            var priced=Priced(123.45d);
            var materials=new CostMaterialsData([], [priced,root],doc.Totals.Transport,null,false);
            var before=new Dictionary<long,CostMaterialsPosition>{{root.Id,root}};
            var invoiceAfter=new Dictionary<long,CostMaterialsPosition>{{root.Id,paid}};
            var mixed=Assert.IsType<AcceptedMoneyImage>(image.WithFirstInvoice(prefix,note,fact,materials,before,invoiceAfter,plan,default));
            Assert.True(mixed.HasDiscountFacts);
            Assert.Same(image.Document,mixed.Document);Assert.Same(doc,mixed.Basis);
            Assert.Equal(new long[]{Position,other},mixed.AffectedSummaryIds.Order().ToArray());
            Assert.Equal(new long[]{Position,other},mixed.AffectedMaterialIds.Order().ToArray());
            var projectedMaterials=Assert.IsType<CostMaterialsData>(mixed.Materials(materials,default));
            Assert.Equal(111m,projectedMaterials.Positions[0].Price);
            Assert.Equal(27.25m,projectedMaterials.Positions[1].Fact);
            Assert.Equal(otherPrice,projectedMaterials.Positions[1].Price);
            Assert.Equal(81.75m,MaterialsTileTotals.CountBySystem(projectedMaterials.Positions).BySystem[SystemId].Cost);
            Assert.Null(materials.Positions[1].Fact);
            Assert.Equal(123.45m,materials.Positions[0].Price);
            Assert.Null(mixed.Materials(materials with {},default));
            Assert.Null(image.WithFirstInvoice(prefix,note,fact,materials with {Positions=[priced,root with {}]},before,invoiceAfter,plan,default));
            Assert.Null(image.WithFirstInvoice(prefix,note,fact,materials,before,invoiceAfter,SqlWriteValue.From(0d),default));

            CostSummaryRow SummaryRow(CostMaterialsPosition p,double price) => SqlServerCostSummary.FinalizeRow(
                new CostSummaryRow(p.Id,p.SystemId,p.Name,p.Unit,p.Qty,p.Supplier,0,0,0,0,false,false,false,false,p.UnitCost,p.Price,
                    null,null,p.Fact.HasValue,p.Plan,false,false,FactPrice:p.Fact)
                    {ProcurementIdentityKnown=true,NativeProcurementId=p.NativeProcurementId},roundClientRows:true)
                .CaptureNativeSaleInputs(3d,price);
            var sum=new CostSummaryData([], [SummaryRow(priced,123.45),SummaryRow(root,(double)otherPrice)],[],[],doc.Totals.Smr)
                {DocumentTotals=doc.Totals,RoundClientRows=true};
            var sums=Assert.IsType<CostSummaryAmounts.Snapshot>(mixed.ProjectSummary(sum,CostSummaryAmounts.PrepareSnapshot(sum),default,materials));
            Assert.Equal(333m,sums.Data.Rows[0].MSell);
            Assert.Equal(81.75m,sums.Amounts.MaterialCost);
            Assert.Equal(27.25m,sums.Data.Rows[1].FactPrice);
            Assert.True(sums.Data.Rows[1].Fact);
            Assert.Same(mixed.Document.Totals,sums.Data.DocumentTotals);
            var totals=SqlServerCostTotals.ProjectTotals(sum.Amounts,doc.Totals,0,false,false,false,0,0,0,0,0,0,0);
            var projectedTotals=mixed.TotalsView(totals,sums);
            Assert.Equal(81.75m,projectedTotals.Lines.Single(r=>r.Key=="mat").Cost);
            Assert.Equal(333m+3m*otherPrice,projectedTotals.Lines.Single(r=>r.Key=="mat").Sell);
            Assert.Equal(mixed.Document.Totals.Smr,projectedTotals.Lines.Single(r=>r.Key=="smr").Sell);
            // Exercise the common grouping inputs on the real prepared mixed
            // postimage, with both a merged identity and a separate supplier.
            var sameGroups=CostViewGroups.InFirstSeenOrder(sums.Data.Rows,r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
            Assert.Equal(groupedInvoice?1:2,sameGroups.Count);
            Assert.Equal(new long[]{Position,other},sameGroups.SelectMany(g=>g.Members).Select(r=>r.Id).Order().ToArray());
            Assert.Equal(81.75m,sameGroups.Sum(g=>g.Members.Sum(r=>r.MCost)));
            Assert.Equal(333m+3m*otherPrice,sameGroups.Sum(g=>g.Members.Sum(r=>r.MSell)));
            var suppliers=SummaryProjectionGroups.InViewOrder(sums.Data.Rows,[],new Dictionary<long,string>(),
                true,r=>r,default).ToDictionary(g=>g.SupplierKey!,g=>g.Items.ToArray());
            Assert.Equal(groupedInvoice?2:1,suppliers.Count);
            Assert.Equal(81.75m,suppliers[groupedInvoice?"Снаб":""].Sum(r=>r.MCost));
            Assert.Equal(groupedInvoice,sum.Rows[1].NoCost);
            Assert.False(sums.Data.Rows[1].NoCost);
            if (groupedInvoice)
            {
                Assert.Equal(new long[]{Position,other},sum.Rows.Where(r=>CostMissingPriceIndex.MatchesAny(r,CostMissingPrice.MaterialCost)).Select(r=>r.Id));
                Assert.Equal(new long[]{Position},sums.Data.Rows.Where(r=>CostMissingPriceIndex.MatchesAny(r,CostMissingPrice.MaterialCost)).Select(r=>r.Id));
            }
            Assert.Null(mixed.Summary(sum,default,materials with {}));
            Assert.Null(mixed.Summary(sum with {Rows=[sum.Rows[0],sum.Rows[1] with {NativeProcurementId=100}]},default,materials));
            Assert.Null(mixed.Summary(sum with {Rows=[sum.Rows[0],sum.Rows[1] with {Fact=true,FactPrice=0m}]},default,materials));

            var cursor=new SqlWriteFeedCursor(native.Identity.ProtocolEpoch,80,7,48);
            HashSet<string> kinds=[prefix.Intent.Kind,note.Intent.Kind];
            var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor,kinds,false,false);
            Assert.True(mixed.OwnsColdCheckpoint(prefix,doc,native.FixtureNonce,Session,cursor,kinds,checkpoint));
            Assert.False(mixed.OwnsColdCheckpoint(note,doc,native.FixtureNonce,Session,cursor,kinds,checkpoint));
            HashSet<string> onlyDiscount=[prefix.Intent.Kind];
            Assert.False(mixed.OwnsColdCheckpoint(prefix,doc,native.FixtureNonce,Session,cursor,onlyDiscount,
                checkpoint with {EnabledKinds=onlyDiscount}));

        }
        var gate=new OrderedWriteGate();using var hold=gate.Reserve();await hold.WaitAsync();
        var calls=new List<SqlWritePreparedCommand>();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(Session,native.Identity.ProtocolEpoch,c=>
        {
            calls.Add(c);
            var outcome=ReferenceEquals(c,prefix) ? firstResult : noteResult;
            return Task.FromResult(outcome==SqlWriteExecutionState.ConfirmedApplied ? new SqlWriteExecutionResult(outcome,
                new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)))) :
                new SqlWriteExecutionResult(outcome,errorType:"fixture"));
        }));
        var first=queue.EnqueueScoped(prefix,gate.Reserve());var next=queue.EnqueueScoped(note,gate.Reserve());
        Assert.False(first.IsCompleted);Assert.False(next.IsCompleted);hold.Dispose();
        var head=await first.WaitAsync(TimeSpan.FromSeconds(5));var tail=await next.WaitAsync(TimeSpan.FromSeconds(5));
        if (firstResult!=SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.Equal(new[]{prefix},calls);Assert.False(tail.Saved);Assert.Same(note.Intent,tail.ScopedIntent);
            Assert.False(tail.RequiresScopedReconciliation(Session,note.Intent));
            Assert.Equal(firstResult==SqlWriteExecutionState.Unconfirmed,head.RequiresScopedReconciliation(Session,prefix.Intent));
            return;
        }
        Assert.Equal(new[]{prefix,note},calls);Assert.True(head.Saved);
        if (noteResult!=SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.False(tail.Saved);Assert.Equal(noteResult==SqlWriteExecutionState.Unconfirmed,tail.RequiresScopedReconciliation(Session,note.Intent));
            Assert.True(graph.MatchesReadback(graph.Advance(Session,head.ScopedResult!)));
            if (firstInvoice) Assert.Throws<InvalidOperationException>(()=>((SqlProcurementFieldCommand)note.Adapter).CreateInverse(Session,tail.ScopedResult!,Guid.NewGuid()));
            else Assert.Throws<InvalidOperationException>(()=>((SqlSchema32NoteCommand)note.Adapter).CreateInverse(Session,tail.ScopedResult!,Guid.NewGuid()));
            return;
        }
        Assert.True(tail.Saved);
        Assert.False(head.RequiresScopedReconciliation(Session,prefix.Intent));Assert.False(tail.RequiresScopedReconciliation(Session,note.Intent));
        if (firstInvoice)
        {
            var factUndo=((SqlProcurementFieldCommand)note.Adapter).CreateInverse(Session,tail.ScopedResult!,Guid.NewGuid());
            Assert.Equal(note.Intent.Changes.Single().Desired,factUndo.Intent.Changes.Single().Expected);
            Assert.Null(factUndo.Intent.Changes.Single().Desired.Value);
            Assert.True(graph.MatchesReadback(graph.Advance(Session,head.ScopedResult!)));
            return;
        }
        var command=(SqlSchema32NoteCommand)note.Adapter;var receipt=tail.ScopedResult!.Receipt!;
        var after=command.AdvanceConfirmed(tail.ScopedResult).Single();
        Assert.True(command.MatchesSingleMaterialNoteReadback(receipt,new Dictionary<(long,string),SqlNoteWriteBaseline>{{(id,"cost_note"),after}}));
        Assert.False(command.MatchesSingleMaterialNoteReadback(receipt,new Dictionary<(long,string),SqlNoteWriteBaseline>{{(id,"cost_note"),Original(id,name,"Заказать",99)}}));
        var inverse=command.CreateInverse(Session,tail.ScopedResult,Guid.NewGuid());
        Assert.Equal(original.OriginalNote,inverse.Intent.Changes.Single().Desired);
        Assert.True(graph.MatchesReadback(graph.Advance(Session,head.ScopedResult!)));
        Assert.False(graph.MatchesReadback(native));
    }

    private static SqlFinancialGraphCommand Discount(SqlFinancialGraphOriginal basis,decimal percent=10,bool whole=true) =>
        SqlFinancialGraphCommand.CreateEstimatePriceDiscount(basis,percent,true,whole,Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(true,"Труба")]
    [InlineData(false,"Монтаж труб")]
    public void WholeRubleUnitPriceDoesNotRoundFixedSmrToRublesAndBothRoundTripThroughExactOwnHistory(bool vatTop,string name)
    {
        var (native,source)=Basis(vatTop:vatTop,name:name);
        var cmd=Discount(native);
        Assert.Equal("sum",cmd.PriceDiscountSmrMode);
        var displayed=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(cmd.PreviewEstimatePriceDiscount(source));
        Assert.Equal(111m,displayed.Prices[Position]);Assert.Equal(333m,displayed.Money.Rows[0].Amount);
        Assert.Equal(333m,displayed.Money.PositionsInOrder[0].Amount);
        Assert.Equal(31.11m,displayed.Money.Totals.Smr); Assert.Equal(367.61m,displayed.Money.Totals.Net);
        Assert.Equal(vatTop?73.52m:367.61m*20m/120m,displayed.Money.Totals.Vat);
        Assert.Equal(vatTop?441.13m:367.61m,displayed.Money.Totals.Total);
        Assert.Equal(31.11m,displayed.Money.Statistics.Smr); // «Монтаж …» is still a priced row.
        Assert.Equal(0m,displayed.Money.Statistics.WorkRows);
        Assert.Equal(34.57m,source.Totals.Smr);
        var ack=Confirm(cmd);
        Assert.True(cmd.MatchesReadback(cmd.Advance(Session,ack)));
        Assert.False(cmd.MatchesReadback(native));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var undo=cmd.CreateInverse(Session,ack,Guid.NewGuid());
        Assert.Equal("sum",undo.PriceDiscountSmrMode);
        var restored=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(undo.PreviewEstimatePriceDiscount(displayed.Money));
        Assert.Equal(source.Totals,restored.Money.Totals);Assert.Equal(source.Statistics,restored.Money.Statistics);
        Assert.Equal(123.45m,restored.Prices[Position]);
        var redo=undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(displayed.Money.Totals,redo.PreviewEstimatePriceDiscount(restored.Money)!.Money.Totals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WarmCostTabsUseBothEffectsOfTheExactFixedDiscountAndItsConfirmedInverse(bool vatTop)
    {
        var (native,doc)=Basis(vatTop:vatTop,smr:34.575123d);
        var writer=Discount(native);
        var preview=writer.PreviewEstimatePriceDiscount(doc)!;
        // Generic cell bursts may not smuggle a contract write in among position edits.
        Assert.Null(AcceptedMoneyImage.Create(doc,preview.Money,[writer.Intent.Changes],default));
        var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(doc,writer,preview,default));
        Assert.Same(preview.Money,delta.Document);
        var old=doc.PositionsInOrder.Single();
        var material=new CostMaterialsPosition(old.Id,old.SystemId,null,old.Name,old.Unit,old.Qty,old.Price,
            old.PurchasePrice,null,"","","",false);
        var mat=new CostMaterialsData([], [material],doc.Totals.Transport,null,false);
        var sr=new CostSummaryRow(old.Id,old.SystemId,old.Name,old.Unit,old.Qty,"",0,old.Amount,0,0,
            true,false,true,true,null,old.Price,null,null,false,null,false,false);
        var sum=new CostSummaryData([], [sr],[],[],doc.Totals.Smr) {DocumentTotals=doc.Totals,RoundClientRows=true};
        var nextMat=Assert.IsType<CostMaterialsData>(delta.Materials(mat,default));
        var nextSum=Assert.IsType<CostSummaryData>(delta.Summary(sum,default));
        Assert.Equal(111m,nextMat.Positions.Single().Price);Assert.Equal(333m,nextSum.Rows.Single().MSell);
        Assert.Equal(31.12m,nextSum.SmrContract);Assert.Same(preview.Money.Totals,nextSum.DocumentTotals);
        Assert.Equal(preview.Money.Totals.Smr,CostSummaryAmounts.PrepareSnapshot(nextSum).Amounts.DocumentWorkSell);
        Assert.Equal(vatTop ? 441.14m : 367.62m,nextSum.DocumentTotals!.Total);
        Assert.Null(AcceptedMoneyImage.FromSmrDiscount(doc,Discount(native),preview,default));
        Assert.Null(AcceptedMoneyImage.FromSmrDiscount(doc with {},writer,preview,default));
        Assert.Null(delta.Materials(mat with {Positions=[material with {Price=1m}]},default));
        Assert.Null(delta.Summary(sum with {SmrContract=34.57m},default));

        var reverse=writer.CreateInverse(Session,Confirm(writer),Guid.NewGuid());
        var back=reverse.PreviewEstimatePriceDiscount(preview.Money)!;
        var undo=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(preview.Money,reverse,back,default));
        Assert.Equal(old.Price,undo.Materials(nextMat,default)!.Positions.Single().Price);
        var restored=undo.Summary(nextSum,default)!;
        Assert.Equal(doc.Totals,restored.DocumentTotals);Assert.Equal(34.575123m,restored.SmrContract);
        Assert.Equal(old.Amount,restored.Rows.Single().MSell);
        var redo=reverse.CreateInverse(Session,Confirm(reverse),Guid.NewGuid());
        var again=redo.PreviewEstimatePriceDiscount(back.Money)!;
        Assert.Equal(nextSum.DocumentTotals,AcceptedMoneyImage.FromSmrDiscount(back.Money,redo,again,default)!
            .Summary(restored,default)!.DocumentTotals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstColdCostTabUsesOnlyItsAdmittedGraphAtAnExactFullCheckpoint(bool materials)
    {
        var (native,doc)=Basis();
        var graph=Discount(native);
        var write=SqlWriteExecutor.Prepare(graph.Intent,graph);
        var display=graph.PreviewEstimatePriceDiscount(doc)!;
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(doc,graph,display,default));
        var cursor=new SqlWriteFeedCursor(native.Identity.ProtocolEpoch,80,7,48);
        HashSet<string> kinds=[write.Intent.Kind];
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(new(cursor.ProtocolEpoch,80,7,48),kinds,false,false);
        bool Exact(SqlFeedSnapshot.OwnedProjectionCheckpoint ck) =>
            image.OwnsColdCheckpoint(write,doc,native.FixtureNonce,Session,cursor,kinds,ck);
        Assert.True(Exact(checkpoint));
        Assert.False(Exact(checkpoint with {HistoryLost=true}));
        Assert.False(Exact(checkpoint with {EnabledKinds=new HashSet<string>()}));
        foreach (var foreign in new SqlWriteFeedCursor[] {new(cursor.ProtocolEpoch,81,7,48),new(cursor.ProtocolEpoch,79,7,48),
            new(Guid.NewGuid(),80,7,48),new(cursor.ProtocolEpoch,80,8,48),new(cursor.ProtocolEpoch,80,7,49),
            new(cursor.ProtocolEpoch,80,7,48,81,81,Guid.NewGuid())})
            Assert.False(Exact(checkpoint with {Cursor=foreign}));
        Assert.False(image.OwnsColdCheckpoint(write,doc with {},native.FixtureNonce,Session,cursor,kinds,checkpoint));
        Assert.False(image.OwnsColdCheckpoint(write,doc,"other",Session,cursor,kinds,checkpoint));
        Assert.False(image.OwnsColdCheckpoint(write,doc,native.FixtureNonce,Guid.NewGuid(),cursor,kinds,checkpoint));
        var different=Discount(native);
        Assert.False(image.OwnsColdCheckpoint(SqlWriteExecutor.Prepare(different.Intent,different),doc,native.FixtureNonce,Session,cursor,kinds,checkpoint));
        var row=doc.PositionsInOrder.Single();
        if (materials)
        {
            var position=new CostMaterialsPosition(row.Id,row.SystemId,null,row.Name,row.Unit,row.Qty,row.Price,row.PurchasePrice,null,"","","",false);
            var baseline=new CostMaterialsData([], [position],doc.Totals.Transport,null,false);
            var projected=Assert.IsType<CostMaterialsData>(image.Materials(baseline,default));
            Assert.Equal(111m,projected.Positions.Single().Price);
            Assert.Equal(123.45m,baseline.Positions.Single().Price);
        }
        else
        {
            var position=new CostSummaryRow(row.Id,row.SystemId,row.Name,row.Unit,row.Qty,"",0,row.Amount,0,0,
                true,false,true,true,null,row.Price,null,null,false,null,false,false);
            var baseline=new CostSummaryData([], [position],[],[],doc.Totals.Smr) {DocumentTotals=doc.Totals,RoundClientRows=true};
            var projected=Assert.IsType<CostSummaryData>(image.Summary(baseline,default));
            Assert.Same(display.Money.Totals,projected.DocumentTotals);
            Assert.Equal(333m,projected.Rows.Single().MSell);
            Assert.Equal(row.Amount,baseline.Rows.Single().MSell);
        }
    }

    [Fact]
    public void TinyUnitPriceMayStayUnchangedWhileTheOnlyRealDeltaIsTheHeader()
    {
        var (native,source)=Basis(sale:0.01d);
        var command=Discount(native,percent:1m,whole:false);
        Assert.Equal("smr_amount",Assert.Single(command.Intent.Changes).Target.Field);
        var display=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(command.PreviewEstimatePriceDiscount(source));
        Assert.Empty(display.Prices);Assert.Equal(34.22m,display.Money.Totals.Smr);
        Assert.Null(AcceptedMoneyImage.FromSmrDiscount(source,command,display,default));
        Assert.Equal(source.Totals.Materials,display.Money.Totals.Materials);
    }

    [Fact]
    public void UndoRestoresAllReadableContractSmrDigitsNotJustTheRoundedComparisonInTheDialog()
    {
        var (native,source)=Basis(smr:34.575123d);
        var cmd=Discount(native);var next=cmd.PreviewEstimatePriceDiscount(source)!.Money;
        var undo=cmd.CreateInverse(Session,Confirm(cmd),Guid.NewGuid());
        var restored=undo.PreviewEstimatePriceDiscount(next)!.Money;
        Assert.Equal(34.575123m,restored.Totals.Smr);
        Assert.Equal(source.Statistics,restored.Statistics);
        Assert.Equal(source.Totals,restored.Totals);
    }

    [Fact]
    public void ChangedOrPartialHeaderTreeAndForeignFinancialEvidenceCannotPaint()
    {
        var (native,source)=Basis();
        var cmd=Discount(native);
        foreach (var bad in new[]{source with {Locked=true},source with {MoneyFromStages=true},
            source with {NativePositionOrders=null},source with {SmrMode="systems"},
            source with {Totals=source.Totals with {Smr=34m}}, source with {Totals=source.Totals with {Total=0m}},
            source with {Rows=[source.Rows[0] with {Amount=6m},source.Rows[1]]}})
            Assert.Null(cmd.PreviewEstimatePriceDiscount(bad));
        var changes=new Dictionary<SqlWriteTarget,object?>
        {
            [new(SqlWriteEntity.Position,Position,"stage_src")]=3L,
            [new(SqlWriteEntity.Position,Position,"formulas")]="{\"qty\":\"=2+1\"}",
            [new(SqlWriteEntity.Act,2,"signed")]=true,
            [new(SqlWriteEntity.Object,8,"archived")]=true,
            [new(SqlWriteEntity.Contract,Contract,"transport_amount")]=0d
        };
        foreach (var (target,value) in changes)
        {
            var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);cells[target]=SqlWriteValue.From(value);
            Assert.Null(Discount(native with {Graph=new(Contract,cells)}).PreviewEstimatePriceDiscount(source));
        }
    }

    [Theory]
    [InlineData("percent")]
    [InlineData("pos")]
    [InlineData("systems")]
    public void OtherSmrModesCannotReceiveFixedArticleProvenance(string mode)
    {
        var (native,_)=Basis(mode:mode);
        Assert.NotEqual("sum",Discount(native).PriceDiscountSmrMode);
    }

    [Fact]
    public void WpfDispatchRechecksOwnerAndDisplaysOnlyAfterAdmissionInBothDirections()
    {
        var submit=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("if (await TryRunSmrPriceDiscountHistoryAsync(undo,previous)) return;",submit);
        Assert.Contains("paint && (!result.Smr || command.PriceDiscountSmrMode==estimate.SmrMode)",submit);
        var history=AppResourceSource.ReadSource("EstimateView.PriceDiscountPreview.cs");
        Assert.Contains("discount.CreateInverse(session,previous.Result,Guid.NewGuid())",history);
        Assert.Contains("discount.MatchesReadback(basis.Original) ? inverse.PreviewEstimatePriceDiscount(document) : null",history);
        Assert.Contains("ownerBeforeAdmission:Owner,displayAccepted:display.Begin,cellOutcome:display.Complete",history);
        Assert.Contains("if (outcome != PendingCellOutcome.Confirmed) { Withdraw(); return; }",history);
    }
}
