using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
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
    private sealed record AreaPriceFixture(string Mode,string Database,Guid Guid,string Deployment,Guid Epoch,int Root,int Children,double Qty,double Price,decimal ReviewedDerived,bool ExpectRefusal=false);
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
        }
        catch(Exception ex){Console.WriteLine($"FAIL AREA_ROOT_PRICE phase={phase} error={ex.GetType().Name} reason={(ex is InvalidOperationException&&ex.Message.StartsWith("AREA_CHILD_QTY:",StringComparison.Ordinal)?ex.Message:"bounded failure")} no_replay=True");return 1;}
    }
}
