using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    internal const string AreaRootPriceManifestFlag="GMC_INPUT_AREA_ROOT_PRICE_MANIFEST";
    private const string AreaRootPriceModeFlag="GMC_INPUT_AREA_ROOT_PRICE_MODE";
    private sealed record AreaPriceFixture(string Mode,string Database,Guid Guid,string Deployment,Guid Epoch,int Root,int Children,double Qty,double Price,decimal ReviewedDerived,bool ExpectRefusal=false,bool Pending=false);
    private static AreaPriceFixture? areaPriceFixture;
    private static SqlRuntimeInstallTarget? areaPriceTarget;
    internal static void ValidateAreaRootPriceSelector()
    {
        var path=Environment.GetEnvironmentVariable(AreaRootPriceManifestFlag);
        var mode=Environment.GetEnvironmentVariable(AreaRootPriceModeFlag);
        if(path is null&&mode is null)return;
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??throw new InvalidOperationException("Exact area price selector missing");
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){AreaRootPriceManifestFlag,AreaRootPriceModeFlag,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        AreaNeed(path is {Length:>0}&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            Env("GMC_COST_DOCUMENT")=="20066"&&!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(key=>
                key.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(key)&&
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))),"exclusive area root price mode required");
        areaPriceFixture=mode switch
        {
            "estimate"=>new(mode,"GmcSmetaPilot_TxMeasure_20261228AreaPriceEstimate1",Guid.Parse("4ed0f867-2d68-43a5-8806-d88ae90238bb"),
                "56ec920c8d7c432099072113b0440f8f",Guid.Parse("d32e512a-2b5e-427f-b337-2a5d3d856493"),58141,33,728.1d,610d,756.2m),
            "summary"=>new(mode,"GmcSmetaPilot_TxMeasure_20261228AreaPriceSummary1",Guid.Parse("3c444be0-9108-451e-ac7d-0de8c39b690f"),
                "4c593c4824fe437795a954538663ff8c",Guid.Parse("2ef3fa76-f3fa-4882-b46d-dc52c7cb6ad9"),58140,341,3558d,1700d,3572.198m),
            "materials"=>new(mode,"GmcSmetaPilot_TxMeasure_20261228AreaPriceMaterials1",Guid.Parse("8e11a2e7-786b-4f9a-abd4-7fd5c642a81a"),
                "a09f65fd477c4efb967f0e2cc10ac10f",Guid.Parse("5f160324-fda6-4f61-bbd2-4cb421db7dfc"),58141,33,728.1d,610d,756.2m,ExpectRefusal:true),
            "materials-accepted"=>new("materials","GmcSmetaPilot_TxMeasure_20261228AreaPriceMaterials2",Guid.Parse("2aa456f2-63ee-4eed-8aa6-3ff4b347f488"),
                "2c0199fd89b04d4a8ba23a503de17838",Guid.Parse("582397e7-6e49-4dfa-9f45-52ef69a76b15"),58141,33,728.1d,610d,756.2m),
            "materials-pending"=>new("materials","GmcSmetaPilot_TxMeasure_20261228TwinAreaPendingMat1",Guid.Parse("b06156b9-2926-4675-8bc5-fafb451b0b98"),
                "c3de67d217e1420caca0531958118a0b",Guid.Parse("383e27a0-45cd-4e4f-9bfc-e8d6b597c2ec"),58141,33,728.1d,610d,756.2m,Pending:true),
            "summary-pending"=>new("summary","GmcSmetaPilot_TxMeasure_20261228TwinAreaPendingSum1",Guid.Parse("426ec543-4f07-4f6d-9e7b-f24fef67e4ad"),
                "b314966ec4054fa199e88d697c4c775d",Guid.Parse("6967f5e8-9650-4e08-bd46-ec8dbda1b7d8"),58140,341,3558d,1700d,3572.198m,Pending:true),
            _=>throw new InvalidOperationException("Unreviewed area price mode")
        };
        var fixture=areaPriceFixture;
        using var manifest=JsonDocument.Parse(File.ReadAllText(path!));
        string Read(string key)=>manifest.RootElement.GetProperty(key).GetString()??throw new InvalidOperationException("Area manifest missing identity");
        string connection=Read("ConnectionString");
        AreaNeed(Read("Database")==fixture.Database&&Guid.Parse(Read("DatabaseGuid"))==fixture.Guid&&
            Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==fixture.Guid&&Env("GMC_COST_DEPLOYMENT")==fixture.Deployment&&
            Guid.Parse(Env("GMC_COST_EPOCH"))==fixture.Epoch&&
            new SqlConnectionStringBuilder(connection).ConnectionString==new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION")).ConnectionString,
            "exact reviewed area price fixture identity required");
        areaPriceTarget=new SqlRuntimeInstallTarget(connection,Read("Server"),fixture.Database,fixture.Guid);
    }

    private static int RunAreaRootPrice(EstimateView page,string connection,string nonce,int document,Func<string,object?> state,Func<bool> idle)
    {
        string phase="preflight";
        try
        {
            var f=areaPriceFixture??throw new InvalidOperationException("Unreviewed fixture");
            AreaNeed(document==AreaDocument&&areaPriceTarget is not null&&(state("_scopedReadNonce") as string)==nonce&&
                state("_scopedSession") is Guid&&idle(),"exact mounted owner/session required");
            var session=(Guid)state("_scopedSession")!;
            bool Unsafe()=>state("_scopedUnresolved") is not null||state("_saveError") is not null||state("_serverConflict") is true||
                state("_scopedQueue") is ContractCellSaveQueue q&&(q.Blocked||q.FirstFailure is not null);
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>
                state(key) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
            AreaImage ReadNative()=>ReadAreaImage(connection,nonce,session,areaPriceTarget!,f.Epoch,f.Root,f.Children,totals:true);
            AreaNeed(session!=Guid.Empty&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"fresh local history required");
            var before=ReadNative();var root=before.Rows[f.Root];
            bool pristine=before.Journal==0&&before.SessionOperations.Count==0;
            bool priceBits=AreaNativeEqual(root["price"],f.Price),qtyBits=AreaNativeEqual(root["qty"],f.Qty);
            bool system=Convert.ToInt64(root["system_id"])==32647;
            decimal Derived(AreaImage image)=>AreaCellPresentation.SummaryQuantity(image.Rows.Where(p=>p.Key!=f.Root).OrderBy(p=>p.Key)
                .Select(p=>(p.Value["name"] as string??"",p.Value["unit"] as string??"",p.Value["qty"] as double? ??0d,p.Value["area_manual"] as double?)));
            decimal? Collapsed(AreaImage image)
            {
                try
                {
                    return AreaCollapsePlan.SumSourceRows(image.Rows.Where(p=>p.Key!=f.Root)
                        .OrderBy(p=>Convert.ToInt32(p.Value["order"])).ThenBy(p=>p.Key)
                        .Select(p=>new AreaCollapsePlan.SummaryComponent(p.Value["name"] as string??"",p.Value["unit"] as string??"",
                            Convert.ToDecimal(p.Value["qty"]??0d,CultureInfo.InvariantCulture),
                            Convert.ToDecimal(p.Value["price"]??0d,CultureInfo.InvariantCulture),
                            p.Value["purchase_price"] is null?null:Convert.ToDecimal(p.Value["purchase_price"],CultureInfo.InvariantCulture),
                            p.Value["area_manual"] as double?)).ToArray()).Qty;
                }
                catch(Exception ex) when(ex is InvalidOperationException or OverflowException or FormatException or ArgumentException)
                { return null; }
            }
            // These three specific historical copies have a known discrepancy
            // in the stored parent area. A price-only edit must neither repair
            // nor compound it. Every other shape still refuses before input.
            bool ReviewedArea(AreaImage image)=>AreaNativeEqual(image.Rows[f.Root]["qty"],f.Qty)&&
                Derived(image)==f.ReviewedDerived&&Collapsed(image)==f.ReviewedDerived&&
                Money.FromDouble(f.Qty)!=f.ReviewedDerived;
            decimal derived=Derived(before);decimal? collapsed=Collapsed(before);
            bool derivedMatches=root["qty"] is double rawQuantity&&Money.FromDouble(rawQuantity)==derived;
            string Bits(object? value)=>value is double x?$"{BitConverter.DoubleToInt64Bits(x):X16}":"non_double";
            string Number(object? value)=>value is double x?x.ToString("R",CultureInfo.InvariantCulture):"non_double";
            Console.WriteLine($"AREA_ROOT_PRICE_PREFLIGHT mode={f.Mode} root={f.Root} pristine={pristine} price_bits={priceBits} qty_bits={qtyBits} system={system} derived_matches_native={derivedMatches} expected_price_bits={Bits(f.Price)} actual_price_bits={Bits(root["price"])} expected_qty_bits={Bits(f.Qty)} actual_qty_bits={Bits(root["qty"])} stored_qty={Number(root["qty"])} derived_qty={derived.ToString(CultureInfo.InvariantCulture)} collapse_qty={collapsed?.ToString(CultureInfo.InvariantCulture)??"unsupported"} historical_area_mismatch={ReviewedArea(before)}");
            AreaNeed(pristine&&priceBits&&qtyBits&&system&&ReviewedArea(before),
                "exact reviewed historical stored and independently recomputed area mismatch required");
            var map=SqlWriteValue.From(root["formulas"]);var formula=SqlFormulaKeyEvidence.Read(map,"price");
            AreaNeed(formula.Value is null,"root price formula must be absent");
            string input=(f.Price+1.25d).ToString("0.##",CultureInfo.InvariantCulture);
            var expected=SqlPositionNumericPolicy.Prepare(SqlPositionNumericField.SalePrice,SqlWriteValue.From(f.Price),formula,input);
            var mapAfter=SqlFormulaKeyEvidence.Patch(map,"price",formula,expected.Formula);
            AreaNeed(expected.Value.Value is double&&mapAfter.Equals(map),"literal raw map must remain exact");
            double nextPrice=(double)expected.Value.Value!;
            string tab=char.ToUpperInvariant(f.Mode[0])+f.Mode[1..];
            if(f.Mode!="estimate")((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||idle()&&Equals(state("_visibleEstimateMode"),f.Mode),"exact idle area price tab");
            AreaNeed(!Unsafe()&&idle()&&Equals(state("_visibleEstimateMode"),f.Mode),"tab not idle");
            var grid=f.Mode=="estimate"?(DataGrid)page.FindName("EstimateGrid"):
                (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
            object Row()=>grid.Items.Cast<object>().Single(r=>r is EditableEstimateRow kp?
                kp.Id==f.Root&&kp.IsAreaSummary&&!kp.IsVirtual&&!kp.IsGroup&&!kp.IsSub&&!kp.OutOfKp:
                PhysicalId(r)==f.Root);
            bool ParentTotals(AreaImage image)=>image.Totals is {} totals&&state("_estimate") is EstimateDocument db&&
                db.ContractId==AreaDocument&&db.Totals==totals;
            bool KpRoot(double price)=>state("_estimate") is EstimateDocument db&&db.PositionsInOrder.Single(r=>r.Id==f.Root) is {} p&&
                p.IsAreaSummary&&p.Qty==Money.FromDouble(f.Qty)&&p.Price==Money.FromDouble(price)&&p.Amount==Money.Amount(p.Qty,p.Price);
            var initialSummary=state("_costSummaryData") as CostSummaryData;
            bool Display(AreaImage image,double price)
            {
                if(!ParentTotals(image)||!KpRoot(price))return false;
                var row=Row();
                if(row is EditableEstimateRow kp)return kp.Source.Price==Money.FromDouble(price)&&kp.Source.Amount==Money.Amount(kp.Source.Qty,kp.Source.Price);
                if(row is EstimateView.MaterialsRow mat)return mat.Source is {IsAreaSummary:true} material&&
                    material.Qty==Money.FromDouble(f.Qty)&&material.Price==Money.FromDouble(price)&&
                    mat.AmountText==MaterialOracle(material).AmountText;
                if(row is not EstimateView.SummaryRow summary||state("_costSummaryData") is not CostSummaryData data||
                    initialSummary is null||data.DocumentTotals!=image.Totals)return false;
                var canonical=SqlServerCostSummary.PreviewCell(initialSummary,[f.Root],"m_uprice",price.ToString(CultureInfo.InvariantCulture));
                var want=canonical.Rows.Single(r=>r.Id==f.Root);var actual=data.Rows.Single(r=>r.Id==f.Root);
                return actual.Qty==want.Qty&&actual.UPrice==want.UPrice&&actual.MSell==want.MSell&&actual.MCost==want.MCost&&
                    actual.ComponentCost==want.ComponentCost&&actual.UWcost==want.UWcost&&actual.UWsell==want.UWsell&&
                    summary.ShownMoney.Value.MSellText==SumText(want.MSell);
            }
            AreaNeed(Display(before,f.Price),"exact initial displayed root and canonical document totals required");
            var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&
                (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)=="price"||
                 RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")=="price"));
            ClaimChaos(document,f.Root);
            if(f.Pending)
            {
                phase="pending area price";
                return PendingAreaPrice();
            }
            phase="gesture";
            var sample=new Sample(new Slot(1,"price",f.Root,true)){Input=input};
            bool accepted=Gesture(grid,Row(),column,sample);
            Console.WriteLine($"AREA_ROOT_PRICE_GESTURE mode={f.Mode} root={f.Root} ready={sample.Ready} commits={sample.CommitEvents} immediate={accepted} reason={sample.Reason}");
            Program.PumpUntil(()=>Unsafe()||idle(),"own area price terminal");
            AreaNeed(!Unsafe()&&idle(),"unresolved area price; never retry");
            var after=ReadNative();
            if(f.ExpectRefusal)
            {
                AreaNeed(!sample.Ready&&sample.CommitEvents==0&&sample.Reason=="first_symbol_not_ready"&&
                    after.Journal==0&&after.SessionOperations.Count==0&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&
                    AreaRowsEqual(before.Rows,after.Rows)&&AreaRowsEqual(before.Purchases,after.Purchases)&&ReviewedArea(after)&&Display(after,f.Price),
                    "actual idle Materials refusal and zero native writes not proved");
                Console.WriteLine($"PASS AREA_ROOT_PRICE_REFUSAL mode={f.Mode} root={f.Root} rows={f.Children+1} native_unchanged=True historical_area_mismatch=True journal=0");
                return 0;
            }
            phase="forward proof";
            var history=History("_scopedUndo");
            AreaNeed(sample.Ready&&sample.CommitEvents==1&&history.Length==1&&history[0].Command.Adapter is SqlFinancialGraphCommand,
                "existing exact full financial history missing; do not retry/undo");
            var step=history[0];
            void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) actual,bool inverse)
            {
                var receipt=SqlWriteReceipt.RequireConfirmed(session,actual.Command.Intent,actual.Result);
                var amount=new SqlWriteTarget(SqlWriteEntity.Position,f.Root,"price");
                var formulas=new SqlWriteTarget(SqlWriteEntity.Position,f.Root,"formulas");
                AreaNeed(receipt.GeneratedIdentity is null&&receipt.Changes.Count==2&&receipt.Changes.All(c=>
                    c.Target==amount?c.Before.Equals(SqlWriteValue.From(inverse?nextPrice:f.Price))&&
                        c.After.Equals(SqlWriteValue.From(inverse?f.Price:nextPrice)):
                    c.Target==formulas&&c.Before.Equals(map)&&c.After.Equals(map)),"exact own scalar/formula receipt needed");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,actual.Command.Intent,actual.Result);
            }
            Receipt(step,false);
            var expectedRows=before.Rows.ToDictionary(p=>p.Key,p=>new Dictionary<string,object?>(p.Value,StringComparer.Ordinal));
            expectedRows[f.Root]["price"]=nextPrice;
            AreaNeed(after.Journal==1&&after.SessionOperations.SetEquals([step.Command.Intent.OperationId])&&
                AreaRowsEqual(expectedRows,after.Rows)&&AreaRowsEqual(before.Purchases,after.Purchases)&&ReviewedArea(after)&&Display(after,nextPrice)&&
                after.Totals!=before.Totals,"exact root-only native postimage and dependent totals required; do not undo");
            Console.WriteLine($"PASS AREA_ROOT_PRICE_FORWARD mode={f.Mode} root={f.Root} native_rows={f.Children+1} purchase_unchanged=True historical_area_mismatch_preserved=True display_exact=True immediate={accepted} journal=1");
            phase="own Undo";
            AreaNeed(page.FindName("UndoButton") is Button {IsVisible:true,IsEnabled:true},"own Undo unavailable");
            CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
            Program.PumpUntil(()=>Unsafe()||idle(),"own area root price Undo");
            AreaNeed(!Unsafe()&&idle(),"unresolved inverse; never retry");
            var restored=ReadNative();var redo=History("_scopedRedo");
            AreaNeed(History("_scopedUndo").Length==0&&redo.Length==1&&redo[0].Command.Adapter is SqlFinancialGraphCommand,"exact inverse missing");
            Receipt(redo[0],true);
            AreaNeed(restored.Journal==2&&restored.SessionOperations.SetEquals([step.Command.Intent.OperationId,redo[0].Command.Intent.OperationId])&&
                AreaRowsEqual(before.Rows,restored.Rows)&&AreaRowsEqual(before.Purchases,restored.Purchases)&&ReviewedArea(restored)&&
                restored.Totals==before.Totals&&Display(restored,f.Price),"inverse native and display image differs");
            Console.WriteLine($"PASS AREA_ROOT_PRICE_UNDO mode={f.Mode} root={f.Root} native_rows={f.Children+1} restored=True historical_area_mismatch_preserved=True journal=2");
            return 0;

            int PendingAreaPrice()
            {
                const int sourceId=57973;
                const double sourcePrice=1716d,sourceNext=1717.25d;
                var sourceTarget=new SqlWriteTarget(SqlWriteEntity.Position,sourceId,"price");
                var sourceMap=new SqlWriteTarget(SqlWriteEntity.Position,sourceId,"formulas");
                var areaTarget=new SqlWriteTarget(SqlWriteEntity.Position,f.Root,"price");
                var areaMap=new SqlWriteTarget(SqlWriteEntity.Position,f.Root,"formulas");
                object SourceRow()=>grid.Items.Cast<object>().Single(r=>PhysicalId(r)==sourceId);
                (SqlFinancialGraphOriginal Graph,SqlMaterialMarkupOriginal Source,object?[][] Purchases) NativeGraph()=>
                    SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
                    {
                        areaPriceTarget!.RequireIdentity(conn,tx);
                        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                        AreaNeed(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==f.Epoch,
                            "exact pending area native checkpoint required");
                        var g=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
                        AreaNeed(g.Identity is {Kind:"kp",CompanyId:2,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&
                            g.Identity.ContractId==AreaDocument&&g.Identity.ObjectId==10016&&g.Graph.HasCompleteNativeSnapshot&&!g.Graph.HasOtherContract,
                            "exact ordinary full native graph required");
                        var selected=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,document,[sourceId],
                            snapshotRead:true,token:ct,includeQuantity:true,includeWork:true).Single();
                        SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,g.Identity,sourceId,retainedRootPlan:selected.ProcurementId);
                        return (g,selected,ClickCommitProcurement(conn,tx,document,[sourceId]));
                    },default).GetAwaiter().GetResult();
                var nativeBefore=NativeGraph();
                var graph=nativeBefore.Graph;
                var cells=graph.Graph.Cells;
                var ownMap=cells.GetValueOrDefault(sourceMap)??throw new InvalidOperationException("Missing exact A formula map");
                bool Native(long id,string field,object? value)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var raw)&&raw.MatchesNative(value);
                AreaNeed(Native(sourceId,"price",sourcePrice)&&Native(sourceId,"qty",1d)&&Native(sourceId,"parent_id",null)&&
                    Native(sourceId,"stage_src",null)&&Native(sourceId,"out_of_kp",false)&&
                    SqlFormulaKeyEvidence.Read(ownMap,"price").Value is null&&
                    cells.TryGetValue(areaMap,out var nativeAreaMap)&&nativeAreaMap.Equals(map)&&
                    !cells.Any(c=>c.Key.Entity==SqlWriteEntity.Position&&c.Key.Field is "parent_id" or "stage_src"&&c.Value.MatchesNative(sourceId))&&
                    nativeBefore.Source is {ProcurementId:4255,Fact.Value:null}&&
                    nativeBefore.Source.Quantity?.MatchesNative(1d)==true&&nativeBefore.Source.Sale.Price.MatchesNative(sourcePrice)&&
                    nativeBefore.Source.Plan.Price.MatchesNative(858d)&&nativeBefore.Source.Plan.Formulas.Equals(ownMap)&&
                    nativeBefore.Source.Sale.Identity.SystemId==32560&&nativeBefore.Source.Sale.Identity.CatalogId.MatchesNative(55188L)&&
                    nativeBefore.Purchases.Length==1&&Convert.ToInt64(nativeBefore.Purchases[0][0])==sourceId,
                    "exact ordinary source and area proof before pending gesture");
                var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(graph,
                    new Dictionary<long,SqlMaterialMarkupOriginal>{{sourceId,nativeBefore.Source}}) ??
                    throw new InvalidOperationException("Native A reservation cohort unavailable");
                var literal=sourceNext.ToString("0.##",CultureInfo.InvariantCulture);
                if(!series.TryProject(graph,sourceId,"price",literal,null,out var ownTicket))
                    throw new InvalidOperationException("Native A exact price ticket unavailable");
                // No SQL lock, timer or forced wait: reserve A, then try the
                // actual independent B immediately. The observer never opens
                // an editor or changes the displayed collection.
                var operations=new HashSet<Guid>();
                bool ExactGraph(double a,double b)
                {
                    var current=NativeGraph();
                    return current.Graph.Identity==graph.Identity&&SqlLinkedFinancialGraph.Snapshot.SameMembership(graph.Graph,current.Graph.Graph)&&
                        cells.All(p=>current.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Key==sourceTarget?
                            SqlWriteValue.From(a):p.Key==areaTarget?SqlWriteValue.From(b):p.Value))&&
                        SqlFinancialGraphCommand.SameFinancialRootOperands(a==sourcePrice?nativeBefore.Source:ownTicket.After,current.Source)&&
                        SameClickProcurement(nativeBefore.Purchases,current.Purchases);
                }
                (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) ExactReceipt(
                    string stack,SqlWriteTarget target,SqlWriteValue expectedMap,double old,double next,bool addressed,int historyIndex=0)
                {
                    var history=History(stack);
                    AreaNeed(history.Length>historyIndex,"own history absent; no replay");
                    var step=history[historyIndex];
                    var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
                    var rawMap=new SqlWriteTarget(SqlWriteEntity.Position,target.Id,"formulas");
                    AreaNeed(step.Command.Adapter is SqlFinancialGraphCommand adapter&&
                        (!addressed||adapter.IsAddressedFinancialRoot&&adapter.OwnFinancialRootValue(receipt,session) is {} scalar&&
                            scalar.Target==target&&scalar.Before.MatchesNative(old)&&scalar.After.MatchesNative(next))&&
                        receipt.GeneratedIdentity is null&&receipt.Changes.Count==2&&
                        receipt.Changes.Any(c=>c.Target==target&&c.Before.MatchesNative(old)&&c.After.MatchesNative(next))&&
                        receipt.Changes.Any(c=>c.Target==rawMap&&c.Before.Equals(expectedMap)&&c.After.Equals(expectedMap))&&
                        operations.Add(step.Command.Intent.OperationId),"own exact scalar/map receipt absent; no replay");
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                    RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,step.Command.Intent,step.Result);
                    return step;
                }
                void Settle(string label)
                {
                    Program.PumpUntil(()=>Unsafe()||idle(),label);
                    AreaNeed(!Unsafe()&&idle(),"unresolved pending area operation; never retry");
                }
                void State(double a,double b,long journal)
                {
                    var image=ReadNative();
                    var expectedArea=before.Rows.ToDictionary(p=>p.Key,p=>new Dictionary<string,object?>(p.Value,StringComparer.Ordinal));
                    expectedArea[f.Root]["price"]=b;
                    AreaNeed(image.Journal==journal&&image.SessionOperations.SetEquals(operations)&&operations.Count==journal&&
                        AreaRowsEqual(expectedArea,image.Rows)&&AreaRowsEqual(before.Purchases,image.Purchases)&&ReviewedArea(image)&&
                        ExactGraph(a,b)&&Display(image,b),"pending exact native graph, family, receipt or displayed postimage differs; no replay");
                }
                void UndoPrice(SqlWriteTarget target,SqlWriteValue nativeMap,double old,double next,bool addressed)
                {
                    AreaNeed(page.FindName("UndoButton") is Button {IsVisible:true,IsEnabled:true},"own Undo unavailable");
                    CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
                    Settle("pending area own Undo");
                    ExactReceipt("_scopedRedo",target,nativeMap,old,next,addressed);
                }
                var a=new Sample(new Slot(1,"price",sourceId,true)){Input=literal};
                AreaNeed(Gesture(grid,SourceRow(),column,a)&&a.Ready&&a.CommitEvents==1&&!Unsafe(),"ordinary A not actually admitted");
                var burst=state("_scopedCellBurst");
                bool ExactPendingA()=>burst is not null&&ReferenceEquals(burst,state("_scopedCellBurst"))&&page.HasUnsettledCacheWrites&&!Unsafe()&&
                    Member(burst,"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> tickets&&
                    tickets.ToArray() is [var ticket]&&ticket.Position==sourceId&&ticket.Field=="price"&&
                    ticket.Change.Target==sourceTarget&&ticket.Change.Expected.MatchesNative(sourcePrice)&&ticket.Change.Desired.MatchesNative(sourceNext);
                bool pendingAfterA=ExactPendingA(),pendingAtInput=false,pendingAtBegin=false,beginSeen=false,beginCanceled=false,inputSeen=false;
                var target=Row();
                void ObserveFirst(object sender,TextCompositionEventArgs e)
                {
                    if(!inputSeen&&ReferenceEquals(grid.CurrentCell.Item,target)&&ReferenceEquals(grid.CurrentCell.Column,column))
                    {inputSeen=true;pendingAtInput=ExactPendingA();}
                }
                void ObserveBegin(object? sender,DataGridBeginningEditEventArgs e)
                {
                    if(ReferenceEquals(e.Row.Item,target)&&ReferenceEquals(e.Column,column))
                    {beginSeen=true;beginCanceled=e.Cancel;pendingAtBegin=ExactPendingA();}
                }
                var observer=new TextCompositionEventHandler(ObserveFirst);
                var b=new Sample(new Slot(2,"price",f.Root,true)){Input=input};
                bool bAccepted=false;
                grid.AddHandler(TextCompositionManager.PreviewTextInputEvent,observer,true);
                grid.BeginningEdit+=ObserveBegin;
                try { bAccepted=Gesture(grid,target,column,b,editorReady:()=>{}); }
                finally{grid.BeginningEdit-=ObserveBegin;grid.RemoveHandler(TextCompositionManager.PreviewTextInputEvent,observer);}
                Console.WriteLine($"AREA_ROOT_PRICE_PENDING mode={f.Mode} source={sourceId} target={f.Root} pending_after_a={pendingAfterA} input_seen={inputSeen} pending_at_input={pendingAtInput} begin_seen={beginSeen} begin_canceled={beginCanceled} pending_at_begin={pendingAtBegin} b_ready={b.Ready} b_commits={b.CommitEvents} b_immediate={bAccepted} reason={b.Reason}");
                Settle("pending area two gestures terminal");
                bool exercised=pendingAfterA&&inputSeen&&(pendingAtInput||pendingAtBegin);
                bool admitted=bAccepted&&b.Ready&&b.CommitEvents==1;
                if(admitted)
                {
                    AreaNeed(History("_scopedUndo").Length==2,"two exact own history steps required");
                    ExactReceipt("_scopedUndo",sourceTarget,ownMap,sourcePrice,sourceNext,true,historyIndex:1);
                    ExactReceipt("_scopedUndo",areaTarget,map,f.Price,nextPrice,false);
                    State(sourceNext,nextPrice,2);
                    UndoPrice(areaTarget,map,nextPrice,f.Price,false);State(sourceNext,f.Price,3);
                    UndoPrice(sourceTarget,ownMap,sourceNext,sourcePrice,true);State(sourcePrice,f.Price,4);
                }
                else
                {
                    AreaNeed(!b.Ready&&b.CommitEvents==0&&History("_scopedUndo").Length==1,"B outcome not an exact pre-editor refusal; no replay");
                    ExactReceipt("_scopedUndo",sourceTarget,ownMap,sourcePrice,sourceNext,true);
                    State(sourceNext,f.Price,1);
                    UndoPrice(sourceTarget,ownMap,sourceNext,sourcePrice,true);State(sourcePrice,f.Price,2);
                    if(!exercised)
                    {
                        Console.WriteLine("AREA_ROOT_PRICE_PENDING_NOT_EXERCISED ordinary_A_restored=True no_replay=True");
                        return 1;
                    }
                    // Distinct new idle action, only after B's zero commit
                    // and no native effect and A's own inverse were proved.
                    var idleB=new Sample(new Slot(3,"price",f.Root,true)){Input=input};
                    AreaNeed(Gesture(grid,Row(),column,idleB)&&idleB.Ready&&idleB.CommitEvents==1,
                        "new idle B did not accept; never retry");
                    Settle("new idle area price terminal");
                    ExactReceipt("_scopedUndo",areaTarget,map,f.Price,nextPrice,false);
                    State(sourcePrice,nextPrice,3);
                    UndoPrice(areaTarget,map,nextPrice,f.Price,false);State(sourcePrice,f.Price,4);
                }
                AreaNeed(History("_scopedUndo").Length==0&&ReadNative().Totals==before.Totals,"own terminal restore mismatch");
                Console.WriteLine($"{(exercised?"PASS":"NOT_EXERCISED")} AREA_ROOT_PRICE_PENDING_TERMINAL mode={f.Mode} concurrent_admitted={admitted} idle_new_action={!admitted} own_receipts=4 exact_native_restored=True no_replay=True");
                return exercised?0:1;
            }
        }
        catch(Exception ex){Console.WriteLine($"FAIL AREA_ROOT_PRICE phase={phase} error={ex.GetType().Name} reason={(ex is InvalidOperationException&&ex.Message.StartsWith("AREA_CHILD_QTY:",StringComparison.Ordinal)?ex.Message:"bounded failure")} no_replay=True");return 1;}
    }
}
