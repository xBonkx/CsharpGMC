using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native composed text, including comma and grouping space, on three distinct
// ordinary retained roots. No forced ACK, SQL hold, replay or admission hook.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TwinLocaleFlag="GMC_INPUT_TWIN_LOCALE";
    private const int LocaleDocument=20066;
    private const long LocaleQty=57957,LocaleSale=57973,LocalePurchase=58123,LocaleControl=81191;
    private sealed record LocaleTarget(string Tab,string Db,Guid Guid,string Deployment,Guid Epoch)
    {
        internal string Mode=>Tab.ToLowerInvariant();
        internal string Marker=>Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Locale-"+Guid.ToString("N")+".once");
    }
    private static LocaleTarget? LocaleFixture()=>Environment.GetEnvironmentVariable(TwinLocaleFlag) switch
    {
        "1"=>new("Estimate","GmcSmetaPilot_TxMeasure_20261228Locale1",new("fdc5600c-3c67-44a8-92cc-e459dfd14e1d"),"23534d5a6e7d44079166d521b1fa5a59",new("c3ba3117-b571-430e-9e26-b272330400ca")),
        "2"=>new("Materials","GmcSmetaPilot_TxMeasure_20261228Locale2",new("4a38f251-542c-4624-afb3-0406b3bdd12d"),"1e195916d46e450ebb6b658da50666dc",new("36489858-cb23-4b81-b0f9-7c9204c601d6")),
        "3"=>new("Summary","GmcSmetaPilot_TxMeasure_20261228Locale3",new("adb5bfdf-240c-4277-b341-5a43af293018"),"0232d89a0b1e4ba88c8fb1a1e0d0ca82",new("1e011dc6-3f43-4b37-8121-c10dfa8a0223")),
        _=>null
    };
    internal static bool TwinLocaleRequested=>LocaleFixture() is not null;

    internal static void RequireTwinLocaleTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinLocaleFlag,"GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        if(LocaleFixture() is not {} fixture||Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
            target.InitialCatalog!=fixture.Db||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            guid!=fixture.Guid||deployment!=fixture.Deployment||epoch!=fixture.Epoch||document!=LocaleDocument||File.Exists(fixture.Marker)||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&!string.IsNullOrEmpty(Env(k))))
            throw new InvalidOperationException("TWIN_LOCALE refused: exact fresh isolated Locale1/2/3 for selected tab required; never replay.");
    }

    internal static int RunTwinLocale(EstimateView page,string cs,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        RequireTwinLocaleTarget(new SqlConnectionStringBuilder(cs),Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),document);
        var fixture=LocaleFixture()!;
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_LOCALE "+fixture.Tab+" "+why+" no_replay=true");}
        Need(SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned runtime admission missing");
        _=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,fixture.Db,fixture.Guid,fixture.Epoch,document:LocaleDocument,objectId:10016,positions:1248);
        object? S(string key)=>Member(page,key);
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||S("_scopedQueue") is ContractCellSaveQueue q&&q.Blocked;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Pending()=>page.HasUnsettledCacheWrites||S("_scopedWritePending") is true||S("_saveAwaitingReadback") is true||S("_inputReadback") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        string State()=> $"unsafe={Unsafe()} pending={Pending()} idle={Idle()} reader={S("_inputReadback") is not null} undo={History().Length} recovery={page.HasCellRecovery}";
        void Wait(string phase,Func<bool> until){Program.PumpUntil(()=>Unsafe()||until(),phase);Need(!Unsafe()&&until(),phase+" "+State());}
        Wait("opening native owner idle",Idle);
        var session=(Guid)S("_scopedSession")!;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        Need(session!=Guid.Empty&&!page.HasCellRecovery&&History().Length==0&&History(false).Length==0&&Equals(S("_visibleEstimateMode"),"estimate")&&identity is not null,"fresh mounted owner missing");
        long[] ids=[LocaleQty,LocaleSale,LocalePurchase,LocaleControl];
        (SqlFinancialGraphOriginal Graph,SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients) Read(bool fresh=false)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==fixture.Epoch&&!checkpoint.Cursor.IsPartial&&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                graph.Identity.ProtocolEpoch==fixture.Epoch&&!graph.Graph.HasOtherContract,"exact native Twin owner missing");
            using var count=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx);
            using var r=count.ExecuteReader();Need(r.Read(),"native journal absent");
            long journal=r.GetInt64(0),applied=r.GetInt64(1);int unique=r.GetInt32(2),clients=r.GetInt32(3);r.Close();
            if(fresh)
            {
                using var exact=new SqlCommand(RuntimeTwinTwoWpfClientsChecks.FreshSql,conn,tx);
                Need(Convert.ToInt32(exact.ExecuteScalar(),CultureInfo.InvariantCulture)==1,"exact independent first two physical root preimages missing");
            }
            using var check=new SqlCommand("""
                SELECT p.id,pr.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.procurement pr ON pr.position_id=p.id
                WHERE sy.contract_id=@doc AND p.id IN(@qty,@sale,@purchase,@control) AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                AND pr.cost_price IS NULL AND pr.supplier_id>0
                AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines ch WHERE ch.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines ch WHERE ch.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.movements ch WHERE ch.position_id=p.id)
                ORDER BY p.id;
                """,conn,tx);
            check.Parameters.AddWithValue("@doc",document);check.Parameters.AddWithValue("@qty",LocaleQty);check.Parameters.AddWithValue("@sale",LocaleSale);
            check.Parameters.AddWithValue("@purchase",LocalePurchase);check.Parameters.AddWithValue("@control",LocaleControl);
            var found=new Dictionary<long,long>();using(var cr=check.ExecuteReader())while(cr.Read())found.Add(SqlInteger.ReadInt64(cr,0),SqlInteger.ReadInt64(cr,1));
            Need(found.Count==ids.Length&&found[LocalePurchase]==4231&&found[LocaleControl]==4618,"exact retained procurement and actual NULL facts missing");
            tx.Commit();return(graph,checkpoint.Cursor,journal,applied,unique,clients);
        }
        var opening=Read(fresh:true);var graph=opening.Graph.Graph;var raw=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
        var procurement=ClickCommitProcurement(cs,nonce,document,ids);
        Need(opening.Journal==0&&opening.Applied==0&&opening.Unique==0&&opening.Clients==0&&identity!.Rows.Count==1248&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            ids.All(id=>identity.Rows[id] is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&Equals(raw[(id,"formulas")],"{}")&&raw[(id,"qty")] is double&&raw[(id,"price")] is double)&&
            SqlWriteValue.From(raw[(LocalePurchase,"price")]).MatchesNative(6690d)&&SqlWriteValue.From(raw[(LocaleControl,"price")]).MatchesNative(18180d)&&procurement.Length==ids.Length,
            "exact pristine ordinary root preimages missing");
        DataGrid grid;
        bool TabReady()=>Idle()&&Equals(S("_visibleEstimateMode"),fixture.Mode)&&S("_scopedCursor") is SqlWriteFeedCursor parent&&
            parent.IsSameCompletedCheckpoint(opening.Cursor)&&(fixture.Tab switch
            {
                "Materials"=>S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(parent)&&
                    Equals(S("_materialsMode"),"kp")&&S("_materialsData") is CostMaterialsData,
                "Summary"=>S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&summary.IsCompletedContinuationOf(parent)&&
                    Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true&&S("_costSummaryData") is CostSummaryData,
                _=>true
            });
        if(fixture.Tab=="Estimate")
        {
            grid=(DataGrid)page.FindName("EstimateGrid");
            Need(page.FindName("PurchaseToggle") is CheckBox {IsEnabled:true,IsVisible:true},"ordinary purchase toggle unavailable");
            var toggle=(CheckBox)page.FindName("PurchaseToggle");
            if(toggle.IsChecked!=true)
                ((IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            Wait("actual purchase column enabled",()=>TabReady()&&toggle.IsChecked==true);
        }
        else
        {
            Need(page.FindName(fixture.Tab+"ModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual target tab unavailable");
            ((RadioButton)page.FindName(fixture.Tab+"ModeTab")).IsChecked=true;
            Wait("actual target tab mounted",TabReady);
            grid=(DataGrid)((FrameworkElement)((Border)page.FindName(fixture.Tab+"Panel")).Child).FindName(fixture.Tab+"Grid");
        }
        Need(grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled,"actual grid unavailable");
        DataGridColumn Column(string field)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField(fixture.Tab,c.SortMemberPath)==field||RuntimeInputBurstChecks.NativeField(fixture.Tab,c.Header?.ToString()??"")==field));
        object Row(long id)=>grid.Items.Cast<object>().Single(r=>PhysicalId(r)==id);
        // Desired values are pinned independently of both product parser and display formatting.
        var plans=new (long Id,string Field,string Input,decimal Desired)[]
            { (LocaleQty,"qty","12,34",12.34m),(LocaleSale,"price","56.78",56.78m),(LocalePurchase,"purchase_price","1 234,56",1234.56m) };
        Need(plans.All(p=>NumberText.Parse(p.Input)==p.Desired&&NumberText.FormulaText(p.Input) is null&&
            raw[(p.Id,p.Field)] is double old&&double.IsFinite(old)&&old!=(double)p.Desired),"pinned ordinary literal inputs/old amounts missing");

        var columns=plans.Select(p=>Column(p.Field)).ToArray();
        var values=raw.ToDictionary(p=>new SqlWriteTarget(SqlWriteEntity.Position,p.Key.Id,p.Key.Field),p=>SqlWriteValue.From(p.Value));
        var originalValues=values.ToDictionary(p=>p.Key,p=>p.Value);
        SqlWriteTarget Target(int i)=>new(SqlWriteEntity.Position,plans[i].Id,plans[i].Field);
        SqlWriteValue Desired(int i)=>SqlWriteValue.From((double)plans[i].Desired);
        var selectedTargets=Enumerable.Range(0,plans.Length).Select(Target).ToHashSet();
        var ops=new HashSet<Guid>();
        // Prepare the canonical tab money expectations once, before timed
        // physical gestures; do not measure a second calculator or full scan.
        var moneyBefore=new Dictionary<long,string[]>();var moneyAfter=new Dictionary<long,string[]>();
        string[] MaterialFrame(EstimateView.MaterialsRow row)=>MaterialPaint(row).Append(row.PendingAmountText).ToArray();
        string[] SummaryFrame(CostSummaryRow row)=>[SumText(row.MCost),SumText(row.MSell),
            SumText(row.MCost+row.WCost),SumText(row.MSell+row.WSell),SummaryMoneyDisplay.Margin(row.MCost,row.MSell).Text];
        if(fixture.Tab=="Materials")
        {
            var data=(CostMaterialsData)S("_materialsData")!;
            foreach(var id in ids)
            {
                var native=data.Positions.Single(p=>p.Id==id);
                Need(native is {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0}&&Row(id) is EstimateView.MaterialsRow {Source:{}} view&&
                    view.Source==native&&native.Qty==Money.FromDouble((double)raw[(id,"qty")]!)&&native.Price==Money.FromDouble((double)raw[(id,"price")]!),"actual material root/quantity/sale basis differs");
                moneyBefore[id]=MaterialFrame(MaterialOracle(native));
                int i=Array.FindIndex(plans,p=>p.Id==id);
                if(i<0)continue;
                var p=plans[i];
                var post=p.Field switch {"qty"=>native with{Qty=p.Desired},"price"=>native with{Price=p.Desired},_=>native with{Plan=p.Desired}};
                moneyAfter[id]=MaterialFrame(MaterialOracle(post));
            }
        }
        else if(fixture.Tab=="Summary")
        {
            var data=(CostSummaryData)S("_costSummaryData")!;
            foreach(var id in ids)
            {
                var native=data.Rows.Single(p=>p.Id==id);
                Need(native is {Kids:false,Work:false,Fact:false,FactPrice:null,NativeProcurementId:>0}&&
                    native.Qty==Money.FromDouble((double)raw[(id,"qty")]!)&&native.UPrice==Money.FromDouble((double)raw[(id,"price")]!),"actual summary root/quantity/sale basis differs");
                moneyBefore[id]=SummaryFrame(native);
                int i=Array.FindIndex(plans,p=>p.Id==id);
                if(i<0)continue;
                var change=new SqlWriteChange(Target(i),originalValues[Target(i)],Desired(i));
                var post=SqlServerCostSummary.PreparedMoneyRows(data with{Rows=[native]},[id],[change]).GetValueOrDefault(id);
                Need(post is not null,"canonical summary row money projection refused");
                moneyAfter[id]=SummaryFrame(post!);
            }
        }

        void NativeImage(long journal)
        {
            var now=Read();var actual=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
            Need(now.Journal==journal&&now.Applied==journal&&now.Unique==journal&&now.Clients==(journal==0?0:1)&&
                now.Graph.Graph.OwnerId==graph.OwnerId&&now.Graph.Graph.Cells.Count==graph.Cells.Count&&
                graph.Cells.All(p=>now.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(selectedTargets.Contains(p.Key)?values[p.Key]:p.Value))&&
                raw.Count==actual.Count&&raw.All(p=>actual.TryGetValue(p.Key,out var observed)&&values[new(SqlWriteEntity.Position,p.Key.Id,p.Key.Field)].MatchesNative(observed))&&
                SameClickProcurement(procurement,ClickCommitProcurement(cs,nonce,document,ids))&&S("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(now.Cursor),
                "native graph/formula/receipt counter or procurement/control changed");
            Console.WriteLine($"TWIN_LOCALE_NATIVE tab={fixture.Tab} journal={journal} decimal_exact=true graph_exact={graph.Cells.Count} procurement_exact=true cursor={now.Cursor.Version}");
        }
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool forward)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;var target=Target(index);var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,target.Id,"formulas");
            var desired=forward?Desired(index):originalValues[target];var map=values[mapTarget];
            var logicalTarget=new SqlWriteTarget(SqlWriteEntity.Position,target.Id,"formula_"+target.Field);
            Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&!step.Result.AlreadyRecorded&&receipt is not null&&ops.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.Count(c=>c.Target==target)==1&&cmd.Intent.Changes.Single(c=>c.Target==target) is {} scalar&&
                scalar.Expected.Equals(values[target])&&scalar.Desired.Equals(desired)&&
                cmd.Intent.Changes.All(c=>c.Target==target||c.Target==mapTarget&&c.Expected.Equals(map)&&c.Desired.Equals(map)||
                    c.Target==logicalTarget&&c.Expected.Equals(SqlFormulaKeyEvidence.Read(map,target.Field))&&c.Desired.Equals(c.Expected))&&
                cmd.Intent.Changes.Count(c=>c.Target==mapTarget||c.Target==logicalTarget)<=1&&
                receipt.Changes.SequenceEqual(cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))),"exact owned localized scalar and formula witness missing");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,cmd.Intent,step.Result);
            values[target]=desired;
        }
        bool Paint(IReadOnlySet<int> changed)
        {
            decimal Number(long id,string field)
            {
                int i=Array.FindIndex(plans,p=>p.Id==id&&p.Field==field);
                return i>=0&&changed.Contains(i)?plans[i].Desired:Money.FromDouble((double)raw[(id,field)]!);
            }
            foreach(var id in ids)
            {
                var row=Row(id);
                decimal qty=Number(id,"qty"),price=Number(id,"price");
                if(!MatchesText("qty",Displayed(row,"qty"),qty.ToString(CultureInfo.InvariantCulture))||
                    !MatchesText("price",Displayed(row,"price"),price.ToString(CultureInfo.InvariantCulture)))return false;
                if(id==LocalePurchase&&!MatchesText("purchase_price",Displayed(row,"purchase_price"),Number(id,"purchase_price").ToString(CultureInfo.InvariantCulture)))return false;
                if(row is EditableEstimateRow estimate)
                {
                    if(estimate.DisplayAmountText!=EstimateVisualPolicy.AmountText(Money.Amount(qty,price)))return false;
                }
                else
                {
                    int i=Array.FindIndex(plans,p=>p.Id==id);
                    var expected=i>=0&&changed.Contains(i)?moneyAfter[id]:moneyBefore[id];
                    var actual=row switch {EstimateView.MaterialsRow material=>MaterialFrame(material),EstimateView.SummaryRow summary=>SummaryPaint(summary),_=>Array.Empty<string>()};
                    if(!actual.SequenceEqual(expected))
                    {
                        Console.WriteLine($"TWIN_LOCALE_MONEY tab={fixture.Tab} row={id} actual={string.Join("|",actual)} expected={string.Join("|",expected)}");
                        return false;
                    }
                }
            }
            return true;
        }
        Need(Paint(new HashSet<int>()),"initial actual displayed root/control values differ");
        using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write))
            System.Text.Json.JsonSerializer.Serialize(marker,new{Fixture=fixture,LocaleDocument,ids,StartedUtc=DateTime.UtcNow});
        Window.GetWindow(page)!.Activate();
        var gestureAccepted=new HashSet<int>();var observed=new List<(int Index,bool Gesture,bool Immediate,bool PendingOffer,bool PendingEditor,bool BeforeAck)>();
        for(int i=0;i<plans.Length;i++)
        {
            if(Unsafe()||page.HasCellRecovery||GridEditInteraction.EditingCellContent(grid) is not null)break;
            var p=plans[i];var sample=new Sample(new(i+1,p.Field,p.Id,true)){Input=p.Input};
            bool pendingOffer=Pending(),pendingEditor=false,beforeAck=false;var clock=Stopwatch.StartNew();
            bool moved=Gesture(grid,Row(p.Id),columns[i],sample,()=>
            {
                pendingEditor=Pending();beforeAck=History().Length==0;
                Console.WriteLine($"TWIN_LOCALE_EDITOR tab={fixture.Tab} row={p.Id} field={p.Field} pending_at_offer={pendingOffer} pending_at_editor={pendingEditor} no_prior_ack={beforeAck} next_ms={clock.Elapsed.TotalMilliseconds:F2} {State()}");
            },enterStarting:()=>{},normalizedExpected:p.Desired.ToString(CultureInfo.InvariantCulture));
            if(moved)gestureAccepted.Add(i);
            bool immediate=Paint(gestureAccepted);
            observed.Add((i,moved,immediate,pendingOffer,pendingEditor,beforeAck));
            Console.WriteLine($"TWIN_LOCALE_GESTURE tab={fixture.Tab} row={p.Id} field={p.Field} raw={p.Input} expected={p.Desired.ToString(CultureInfo.InvariantCulture)} admitted={moved} ready={sample.Ready} commits={sample.CommitEvents} reason={sample.Reason} immediate_pair={immediate} enter_ms={sample.EnterMs:F2} {State()}");
            // No SQL reader, extra dispatcher pump, ACK wait or retry between gestures.
        }
        Wait("settled actual localized series",Idle);
        var confirmed=History();Need(confirmed.Length<=plans.Length&&History(false).Length==0,"unexpected own receipt count");
        var order=new List<int>();var active=new HashSet<int>();
        foreach(var step in confirmed)
        {
            int index=Array.FindIndex(plans,p=>step.Command.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,p.Id,p.Field)));
            Need(index>=0&&active.Add(index),"unexpected/duplicate own localized operation");
            Receipt(step,index,true);order.Add(index);
        }
        NativeImage(confirmed.Length);bool forwardPaint=Paint(active);
        Console.WriteLine($"TWIN_LOCALE_FORWARD tab={fixture.Tab} attempted={observed.Count} admitted={confirmed.Length} terminal_visible={forwardPaint} recovery={page.HasCellRecovery}");
        if(page.HasCellRecovery)return 1;
        int journal=confirmed.Length;bool restored=true;
        for(int i=order.Count-1;i>=0;i--)
        {
            int index=order[i];CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
            Wait("actual own localized Undo",()=>Idle()&&History().Length==i&&History(false).Length==order.Count-i);
            Receipt(History(false)[^1],index,false);active.Remove(index);
            NativeImage(++journal);restored&=Paint(active);
        }
        bool exact=confirmed.Length==plans.Length&&order.SequenceEqual(Enumerable.Range(0,plans.Length));
        bool immediateAll=observed.Count==plans.Length&&observed.All(o=>o.Gesture&&o.Immediate);
        bool pendingNext=observed.Count==plans.Length&&observed.Skip(1).All(o=>o.PendingOffer&&o.PendingEditor&&o.BeforeAck);
        Console.WriteLine($"TWIN_LOCALE_TERMINAL tab={fixture.Tab} confirmed={confirmed.Length} own_receipts={ops.Count} exact={exact} immediate={immediateAll} next_pending_before_ack={pendingNext} terminal_visible={forwardPaint} native_restore=true ui_restore={restored} no_replay=true");
        return exact&&immediateAll&&pendingNext&&forwardPaint&&restored&&ops.Count==plans.Length*2?0:1;
    }
}
