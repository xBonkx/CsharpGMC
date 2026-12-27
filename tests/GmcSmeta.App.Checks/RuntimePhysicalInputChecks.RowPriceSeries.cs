using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A separate scope of the existing routed physical gesture loop: no generated
// rows, BeginEdit/CurrentCell assignments, delayed SQL or skipped group headings.
internal static partial class RuntimePhysicalInputChecks
{
    private const string RowPriceSeriesFlag="GMC_INPUT_PHYSICAL_ROW_PRICE_SERIES";
    private sealed record PriceSeriesFixture(string Database,Guid Guid,string Deployment,Guid Epoch,int Document,long ObjectId,
        long? Company,long System,long[] Roots,long[] Catalogs,string Filter,bool Diagnostic=false);
    private sealed record PriceSeriesPlan(int Start,long[] Ids);
    private sealed record PriceSeriesFrame(SqlFinancialGraphOriginal Native,object?[][] Procurement);
    private sealed class PriceSeriesObservation
    {
        internal long CurrentAfterEnter,ExpectedNext;
        internal bool SameColumnAfterEnter,NextVisibleAfterEnter,NextFocusedAfterEnter,AutoAtInput;
        internal double BeforeInputV=double.NaN,BeforeInputH=double.NaN,BeforeEnterV=double.NaN,BeforeEnterH=double.NaN,
            AfterEnterV=double.NaN,AfterEnterH=double.NaN,AfterEnterReturnMs=double.NaN;
    }
    // Only the explicit diagnostic allocates these dictionaries. Inclusive
    // observer intervals can nest; do not sum them as exclusive dispatcher time.
    // The existing DispatcherWaitPhases supplies exclusive priority buckets.
    private sealed class PriceSeriesPhases
    {
        private readonly Dictionary<string,(double Ms,int Count)> queue=new(StringComparer.Ordinal),
            first=new(StringComparer.Ordinal),enter=new(StringComparer.Ordinal);
        private static void Record(Dictionary<string,(double Ms,int Count)> target,string name,double ms)
        {
            var prior=target.GetValueOrDefault(name);
            target[name]=(prior.Ms+ms,prior.Count+1);
        }
        internal void RecordQueue(string name,double ms)=>Record(queue,name,ms);
        internal void RecordFirst(string name,double ms)=>Record(first,name,ms);
        internal void RecordEnter(string name,double ms)=>Record(enter,name,ms);
        internal void Log(string tab,Sample sample)
        {
            string Group(Dictionary<string,(double Ms,int Count)> source)=>string.Join(' ',source.OrderBy(p=>p.Key)
                .Select(p=>FormattableString.Invariant($"{p.Key}_ms={p.Value.Ms:F2} {p.Key}_count={p.Value.Count}")));
            Console.WriteLine($"ROW_PRICE_DIAGNOSTIC_QUEUE {tab} index={sample.Slot.Index} inclusive=true {Group(queue)}");
            Console.WriteLine($"ROW_PRICE_DIAGNOSTIC_FIRST {tab} index={sample.Slot.Index} inclusive=true {Group(first)}");
            Console.WriteLine($"ROW_PRICE_DIAGNOSTIC_ENTER {tab} index={sample.Slot.Index} inclusive=true {Group(enter)}");
        }
    }
    private static void PriceSeriesNeed(bool condition,string cause)
    {if(!condition)throw new InvalidOperationException("ROW_PRICE "+cause);}
    private static PriceSeriesFixture? ReadPriceSeriesFixture(string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        if(Environment.GetEnvironmentVariable(RowPriceSeriesFlag) is null)return null;
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){RowPriceSeriesFlag,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        bool diagnostic=Env(RowPriceSeriesFlag)=="2";
        if(diagnostic)
        {
            allowed.Add("GMC_INPUT_PHYSICAL_NATIVE_PHASES");
            allowed.Add("GMC_INPUT_PHYSICAL_DISPATCHER_PHASES");
        }
        PriceSeriesNeed((Env(RowPriceSeriesFlag)=="1"||diagnostic)&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            (!diagnostic||!StartupTrace.Enabled&&Env("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&Env("GMC_INPUT_PHYSICAL_DISPATCHER_PHASES")=="1")&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!=""),
            "exclusive routed price-only mode");
        var f=new PriceSeriesFixture("GmcSmetaPilot_Test_Dot_FinalQA_ContextSequentialPrice_20261229A",
            new("1ec9ec1e-73e4-4d28-aecd-f835f9fb91c7"),"10cd300e1a774923ac8ed2cec5283d53",new("4fa1ebcb-038e-406d-839a-92dd7d2cb4ab"),
            37,12,2,1640,Enumerable.Range(15866,31).Select(id=>(long)id).ToArray(),
            [3725,3726,3726,3725,3726,3726,3725,3726,3726,3725,3726,3726,3725,3704,3704,3704,3725,3704,3704,3704,3725,3705,3705,3725,3705,3705,3725,3705,3705,3725,3705],"unfiltered");
        if(diagnostic)
            f=f with {Database="GmcSmetaPilot_Test_Dot_FinalQA_ContextSequentialPrice_20261229B",
                Guid=new("a3063828-4a05-43ce-ab84-112d1e44b633"),Deployment="b1bb442b0d984b46bcf55c6cb605d2a2",
                Epoch=new("f44c2bf2-46ca-42fc-b903-b4ed08da1659"),Diagnostic=true};
        PriceSeriesNeed(document==f.Document&&Env("GMC_COST_DOCUMENT")==document.ToString(CultureInfo.InvariantCulture)&&
            Env("GMC_COST_DEPLOYMENT")==f.Deployment&&Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var db)&&db==f.Guid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==f.Epoch&&new SqlConnectionStringBuilder(connection).InitialCatalog==f.Database&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&f.Roots.Length>=NumericQuota+1&&
            f.Roots.SequenceEqual(Enumerable.Range(15866,31).Select(id=>(long)id))&&f.Catalogs.Length==f.Roots.Length&&f.Filter=="unfiltered",
            "exact reviewed native fixture and unfiltered contiguous witness");
        return f;
    }
    private static bool PriceSeriesOwner(PriceSeriesFixture f,Func<string,object?> state)
    {
        return state("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal identity&&
            identity.Nonce==state("_scopedReadNonce") as string&&
            identity.Owner is {Kind:"kp",StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
            identity.Owner.ContractId==f.Document&&identity.Owner.ObjectId==f.ObjectId&&identity.Owner.CompanyId==f.Company&&
            identity.Owner.ProtocolEpoch==f.Epoch&&ReferenceEquals(state("_scopedIdentityCursor"),state("_scopedCursor"))&&
            state("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false};
    }
    private static void RequirePriceSeriesFresh(PriceSeriesFixture f,string connection,string nonce,EstimateDocument owner,
        Func<string,object?> state,Guid session)
    {
        PriceSeriesNeed(owner.ContractId==f.Document&&PriceSeriesOwner(f,state)&&
            session!=Guid.Empty&&!owner.Locked&&state("_scopedReadNonce") as string==nonce,"mounted exact owner");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var command=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
        PriceSeriesNeed((long)command.ExecuteScalar()! ==0,"fresh native empty journal");
    }
    private static PriceSeriesPlan? PlanPriceSeries(PriceSeriesFixture f,string tab,DataGrid grid,
        Dictionary<string,DataGridColumn> columns,Func<string,object?> state)
    {
        PriceSeriesNeed(PriceSeriesOwner(f,state)&&grid.IsVisible&&GridViewportOffsets.FindScrollViewer(grid) is not null&&
            state("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal,"current mounted tab");
        var identity=(SqlEstimateIdentityOriginal)state("_scopedEstimateIdentity")!;
        var eligible=f.Roots.ToHashSet();
        bool Candidate(long id)=>eligible.Contains(id)&&identity.Rows.TryGetValue(id,out var row)&&
            row.System==f.System&&row is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&
            !identity.HasChildren(id)&&!SqlEstimateIdentityOriginal.Summary(row)&&row.Manual.Value is null&&
            !EstimateStatistics.IsWorkName(row.Name.Value as string??"");
        // Non-leaf, group header, placeholder and every duplicate break a run.
        var mounted=grid.Items.Cast<object>().Select(PhysicalId).ToArray();
        var counts=mounted.Where(id=>id>0).GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());
        int best=0,bestStart=0,length=0,start=0;
        for(int i=0;i<mounted.Length;i++)
        {
            long id=mounted[i];
            if(Candidate(id)&&counts.GetValueOrDefault(id)==1)
            {if(length++==0)start=i;if(length>best){best=length;bestStart=start;}}
            else length=0;
        }
        bool usable=columns.ContainsKey("price")&&best>=NumericQuota+1;
        Console.WriteLine($"ROW_PRICE_PLAN {tab} scope={f.Filter} native_system={f.System} native_eligible={f.Roots.Length} mounted_rows={mounted.Length} longest_actual_contiguous={best} required={NumericQuota+1} usable={usable}");
        if(!usable)return null;
        // The extra sentinel is observed but never written. It verifies
        // actual Enter navigation after the final committed price too.
        var ids=mounted.Skip(bestStart).Take(NumericQuota+1).ToArray();
        Console.WriteLine($"ROW_PRICE_MOUNTED_ORDER {tab} start={bestStart} ids={string.Join('|',ids)} native_order_equal={ids.SequenceEqual(f.Roots.Skip(Array.IndexOf(f.Roots,ids[0])).Take(ids.Length))}");
        return new(bestStart,ids);
    }
    private static object? PriceSeriesCurrentRow(DataGrid grid,PriceSeriesPlan plan,int index)
    {
        int position=plan.Start+index-1;
        if(index<1||index>plan.Ids.Length||position<0||position>=grid.Items.Count)return null;
        var item=grid.Items[position];
        return item is not null&&PhysicalId(item)==plan.Ids[index-1]&&
            (index==1||PhysicalId(grid.Items[position-1])==plan.Ids[index-2])&&
            (index==plan.Ids.Length||position+1<grid.Items.Count&&PhysicalId(grid.Items[position+1])==plan.Ids[index])?item:null;
    }
    private static bool PositionFirstPrice(string tab,DataGrid grid,DataGridColumn col,PriceSeriesPlan plan)
    {
        var row=PriceSeriesCurrentRow(grid,plan,1);
        if(row is null)return false;
        long start=Stopwatch.GetTimestamp();
        bool preposition=ScopedEnterHarness.VisibleCell(grid,row,col) is null;
        if(preposition){grid.ScrollIntoView(row,col);grid.UpdateLayout();}
        bool visible=ReferenceEquals(row,PriceSeriesCurrentRow(grid,plan,1))&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null;
        Console.WriteLine($"ROW_PRICE_SETUP {tab} first_visible={visible} preposition_once={preposition} setup_ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} excluded_from_gesture_timing=True");
        return visible;
    }
    private static (SqlFinancialGraphOriginal Native,long Journal,long Applied,int Unique,int Clients) ReadPriceSeriesFrame(
        PriceSeriesFixture f,string connection,string nonce,bool opening=false)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
        var native=SqlFinancialGraphOriginal.Capture(conn,tx,f.Document,nonce,estimateCells:true);
        PriceSeriesNeed(cp.Cursor.ProtocolEpoch==f.Epoch&&!cp.Cursor.IsPartial&&native.Identity is
            {Kind:"kp",StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&native.Identity.ContractId==f.Document&&
            native.Identity.ObjectId==f.ObjectId&&native.Identity.CompanyId==f.Company&&native.Identity.ProtocolEpoch==f.Epoch&&
            !native.Graph.HasOtherContract,"exact native owner without foreign document");
        if(opening)
        {
            // The preflight uses the exact native ordinary root witness, outside
            // all measured gestures. It is not a WPF admission bypass.
            var series=SqlFinancialGraphCommand.FinancialRootSeries.CaptureNative(conn,tx,native);
            PriceSeriesNeed(series is not null&&f.Roots.All(id=>series.CanReserve(native,id,"price")&&
                series.Operands.TryGetValue(id,out var operand)&&operand.ProcurementId is null&&operand.Fact.Value is null),
                "all reviewed roots remain independently native literal-sale eligible");
        }
        using var cmd=new SqlCommand("""
            SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id),
                (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc),
                (SELECT COUNT(*) FROM dbo.systems WHERE contract_id=@doc),
                (SELECT COUNT(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc),
                (SELECT COUNT(*) FROM dbo.positions p WHERE p.system_id=@system AND p.parent_id IS NULL AND p.id BETWEEN 15866 AND 15896 AND p.[order]=p.id-15866)
            FROM dbo.gmc_write_operations
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",f.Document);cmd.Parameters.AddWithValue("@system",f.System);
        long journal,applied;int unique,clients;
        using(var reader=cmd.ExecuteReader())
        {
            PriceSeriesNeed(reader.Read(),"journal counts");journal=reader.GetInt64(0);applied=reader.GetInt64(1);unique=reader.GetInt32(2);clients=reader.GetInt32(3);
            PriceSeriesNeed(reader.GetInt32(4)==616&&reader.GetInt32(5)==1&&reader.GetInt32(6)==0&&reader.GetInt32(7)==31,"exact native doc37 physical/order and absent procurement");
        }
        tx.Commit();return(native,journal,applied,unique,clients);
    }
    private static PriceSeriesFrame CapturePriceSeries(PriceSeriesFixture f,PriceSeriesPlan plan,string connection,string nonce,
        Func<string,object?> state,Dictionary<(long Id,string Field),object?> raw,int receipts,IReadOnlyDictionary<long,double> expectedPrices)
    {
        var frame=ReadPriceSeriesFrame(f,connection,nonce,opening:true);
        PriceSeriesNeed(PriceSeriesOwner(f,state)&&frame.Journal==receipts&&frame.Applied==receipts&&frame.Unique==receipts&&frame.Clients==(receipts==0?0:1),"native opening receipt prefix");
        var identity=(SqlEstimateIdentityOriginal)state("_scopedEstimateIdentity")!;
        foreach(long id in plan.Ids)
        {
            PriceSeriesNeed(NativeFields.Append("catalog_item_id").Concat(new[]{"note","cost_note"}).All(field=>raw.ContainsKey((id,field)))&&
                SqlWriteValue.From(1d).MatchesNative(raw[(id,"qty")])&&expectedPrices.TryGetValue(id,out double expectedPrice)&&
                SqlWriteValue.From(expectedPrice).MatchesNative(raw[(id,"price")])&&raw[(id,"purchase_price")] is null&&
                Equals(raw[(id,"formulas")],"")&&Equals(raw[(id,"unit")],"\u0448\u0442.")&&identity.Rows.TryGetValue(id,out var row)&&
                row.Name.MatchesNative(raw[(id,"name")])&&row.Unit.MatchesNative(raw[(id,"unit")])&&row.Quantity.MatchesNative(1d)&&
                row.Formulas.MatchesNative(raw[(id,"formulas")])&&raw[(id,"catalog_item_id")] is {} cat&&
                Convert.ToInt64(cat,CultureInfo.InvariantCulture)==f.Catalogs[Array.IndexOf(f.Roots,id)]&&row.Catalog.MatchesNative(Convert.ToInt64(cat,CultureInfo.InvariantCulture)),
                "exact native literal/root identity");
        }
        var procurement=ClickCommitProcurement(connection,nonce,f.Document,plan.Ids);
        PriceSeriesNeed(procurement.Length==0,"exact absent native procurement set");
        return new(frame.Native,procurement);
    }
    private static bool PriceSeriesTerminal(PriceSeriesFixture f,PriceSeriesPlan plan,string connection,string nonce,Func<string,object?> state,
        PriceSeriesFrame opening,Dictionary<(long Id,string Field),object?> before,Dictionary<(long Id,string Field),object?> after,
        List<Sample> samples,int receipts)
    {
        var current=ReadPriceSeriesFrame(f,connection,nonce);
        var accepted=samples.Where(s=>s.Committed).ToDictionary(s=>s.Slot.Id,s=>SqlWriteValue.From(double.Parse(s.Input,CultureInfo.InvariantCulture)));
        bool SameRaw()=>before.Count==after.Count&&before.All(p=>after.TryGetValue(p.Key,out var value)&&
            (p.Key.Field=="price"&&accepted.TryGetValue(p.Key.Id,out var desired)?desired:SqlWriteValue.From(p.Value)).MatchesNative(value));
        bool sameGraph=current.Native.Graph.OwnerId==opening.Native.Graph.OwnerId&&current.Native.Graph.Cells.Count==opening.Native.Graph.Cells.Count&&opening.Native.Graph.Cells.All(p=>
            current.Native.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field=="price"&&
                accepted.TryGetValue(p.Key.Id,out var desired)?desired:p.Value));
        bool sameRaw=SameRaw(),proc=SameClickProcurement(opening.Procurement,ClickCommitProcurement(connection,nonce,f.Document,plan.Ids));
        bool exact=PriceSeriesOwner(f,state)&&current.Journal==receipts&&current.Applied==receipts&&current.Unique==receipts&&
            current.Clients==(receipts==0?0:1)&&sameGraph&&sameRaw&&proc&&samples.All(s=>!s.Committed||s.FinancialReceipt&&s.Verified);
        Console.WriteLine($"ROW_PRICE_NATIVE journal={current.Journal} applied={current.Applied} unique={current.Unique} clients={current.Clients} full_graph_price_only={sameGraph} selected_raw_price_only={sameRaw} procurement_unchanged={proc} sentinel_unchanged={!accepted.ContainsKey(plan.Ids[^1])} exact={exact}");
        return exact;
    }
    private static bool PriceSeriesResult(string tab,List<Sample> samples,bool settled,bool receipts,bool diagnostic=false)
    {
        double P95(IEnumerable<double> source){var a=source.Where(double.IsFinite).Order().ToArray();return a.Length==0?double.NaN:a[(int)Math.Ceiling(a.Length*.95)-1];}
        double Max(IEnumerable<double> source)=>source.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max();
        var warm=samples.Where(s=>s.Slot.Index>1&&s.CommitAttempted).ToArray();
        var next=samples.Where(s=>s.Slot.Index>1&&s.PreviousEnterIndex==s.Slot.Index-1&&s.Ready).ToArray();
        var near=next.Where(s=>s.InitiallyVisible&&s.ScrollMs==0).ToArray();
        var boundary=next.Where(s=>!s.InitiallyVisible).ToArray();
        var auto=near.Where(s=>s.RowPrice?.AutoAtInput==true&&!s.Clicked).ToArray();
        double Cold()=>samples.FirstOrDefault()?.EnterMs??double.NaN;
        foreach(var s in samples.Where(s=>s.RowPrice is not null))
        {
            var p=s.RowPrice!;
            Console.WriteLine(FormattableString.Invariant($"ROW_PRICE_NAV {tab} index={s.Slot.Index} row={s.Slot.Id} expected_next={p.ExpectedNext} actual_after_enter={p.CurrentAfterEnter} same_col={p.SameColumnAfterEnter} next_visible={p.NextVisibleAfterEnter} next_focused={p.NextFocusedAfterEnter} auto_at_input={p.AutoAtInput} clicked={s.Clicked} initially_visible={s.InitiallyVisible} scroll_ms={s.ScrollMs:F2} before_input_v={p.BeforeInputV:F2} before_input_h={p.BeforeInputH:F2} before_enter_v={p.BeforeEnterV:F2} before_enter_h={p.BeforeEnterH:F2} after_enter_v={p.AfterEnterV:F2} after_enter_h={p.AfterEnterH:F2} after_enter_return_next_ms={p.AfterEnterReturnMs:F2}"));
        }
        if(diagnostic)
        {
            foreach(var s in samples)
            {
                s.RowPricePhases?.Log(tab,s);
                var p=s.RowPrice;
                var previous=s.Slot.Index>1?samples[s.Slot.Index-2].RowPrice:null;
                bool priorAutoScroll=previous is not null&&(Math.Abs(previous.AfterEnterV-previous.BeforeEnterV)>.01||
                    Math.Abs(previous.AfterEnterH-previous.BeforeEnterH)>.01);
                double between=p is null?double.NaN:p.AfterEnterReturnMs-s.QueueMs-s.ScrollMs-s.InputMs;
                Console.WriteLine(FormattableString.Invariant($"ROW_PRICE_DIAGNOSTIC_SPLIT {tab} index={s.Slot.Index} prior_native_auto_scroll={priorAutoScroll} initial_visible={s.InitiallyVisible} queue_ms={s.QueueMs:F2} queue_ui_cpu_ms={s.WaitCpuMs:F2} first_symbol_ms={s.FirstSymbolMs:F2} previous_enter_to_next_ms={s.NextMs:F2} after_return_ms={p?.AfterEnterReturnMs:F2} outside_measured_queue_scroll_input_ms={between:F2} startup_trace_io={StartupTrace.Enabled} budget_credit=False"));
            }
        }
        bool complete=settled&&receipts&&samples.Count==NumericQuota&&samples.All(s=>s.Attempted&&s.Ready&&s.Committed&&s.Immediate&&s.Verified&&s.FinancialReceipt)&&
            next.Length==NumericQuota-1;
        bool warmFast=complete&&warm.Length==NumericQuota-1&&near.Length>0&&Max(warm.Select(s=>s.EnterMs))<=Budget&&Max(near.Select(s=>s.NextMs))<=Budget;
        bool fullFast=complete&&samples.All(s=>s.EnterMs<=Budget)&&Max(next.Select(s=>s.NextMs))<=Budget;
        Console.WriteLine(FormattableString.Invariant($"ROW_PRICE_RESULT {tab} settled={settled} receipts_exact={receipts} planned={NumericQuota} committed={samples.Count(s=>s.Committed)} verified={samples.Count(s=>s.Verified)} next_n={next.Length}/{NumericQuota-1} cold_enter_ms={Cold():F2} warm_enter_p95_ms={P95(warm.Select(s=>s.EnterMs)):F2} warm_enter_max_ms={Max(warm.Select(s=>s.EnterMs)):F2} near_n={near.Length} near_next_p95_ms={P95(near.Select(s=>s.NextMs)):F2} near_next_max_ms={Max(near.Select(s=>s.NextMs)):F2} near_after_return_p95_ms={P95(near.Select(s=>s.RowPrice!.AfterEnterReturnMs)):F2} near_after_return_max_ms={Max(near.Select(s=>s.RowPrice!.AfterEnterReturnMs)):F2} near_auto_n={auto.Length} near_adjacent_click_n={near.Length-auto.Length} boundary_n={boundary.Length} boundary_next_p95_ms={P95(boundary.Select(s=>s.NextMs)):F2} boundary_next_max_ms={Max(boundary.Select(s=>s.NextMs)):F2} boundary_scroll_p95_ms={P95(boundary.Select(s=>s.ScrollMs)):F2} boundary_scroll_max_ms={Max(boundary.Select(s=>s.ScrollMs)):F2} automatic_after_enter={samples.Count(s=>s.RowPrice is {} p&&p.CurrentAfterEnter==p.ExpectedNext&&p.SameColumnAfterEnter)}/{samples.Count} complete={complete} diagnostic={diagnostic} timing_budget_credit={!diagnostic} warm_near_budget_pass={warmFast} full_latency_budget_pass={fullFast}"));
        return diagnostic?complete:warmFast&&fullFast;
    }
}
