using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Run only inside RuntimeInputBurstChecks, after its disposable DB GUID,
// deployment, lease and real workspace checks. No substituted executor or row.
internal static class RuntimeAddressedCostPurchaseChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const int Count=30;
    private const double BudgetMs=50;
    private sealed record Paint(string Price,string Cost,string Margin,string Sale);
    private sealed record Candidate(long Id,object Row,string Input,SqlWriteChange Change,Paint Expected,
        CostSummaryRow? SummaryPost=null,CostSummaryRow? SummaryBefore=null);
    private sealed record GroupPaint(string MaterialCost,string MaterialSell,string MaterialMargin,string TotalCost,string TotalSell);
    private sealed record GroupExpectation(IReadOnlyDictionary<long,GroupPaint> Systems,GroupPaint Total,CostSummaryAmounts Amounts);
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static GroupPaint GroupValues(decimal mc,decimal ms,decimal wc,decimal ws,decimal otherCost=0m,decimal otherSell=0m)=>
        new(Sum(mc),Sum(ms),SummaryMoneyDisplay.Margin(mc,ms).Text,Sum(mc+wc+otherCost),Sum(ms+ws+otherSell));
    private static GroupPaint ReadGroup(EstimateView.SummaryRow row)
    {
        var shown=row.ShownMoney.Value;
        return new(shown.MCostText,shown.MSellText,shown.MatMarginText,shown.TotalCostText,shown.TotalSellText);
    }
    private static Paint ReadPrice(object row)=>row switch
    {
        EstimateView.MaterialsRow m=>new(m.PendingCostText,m.PendingPurchaseAmount,m.PendingMarginText,m.PendingSaleText),
        EstimateView.SummaryRow s=>new(s.PreviewCostText,s.ShownMoney.Value.MCostText,s.ShownMoney.Value.MatMarginText,s.ShownMoney.Value.MSellText),
        _=>throw new InvalidOperationException("Unexpected row")
    };
    private static object? Get(object o,string key)=>o.GetType().GetField(key,Members)?.GetValue(o) ??
        o.GetType().GetProperty(key,Members)?.GetValue(o);

    private static (string Evidence,bool BeforePrepare) GroupDraftEvidence(EstimateView page,object burst,Candidate c,Guid session)
    {
        // WPF can reenter Prepare before routed Enter returns. A promoted
        // draft retains the *same* original-row witness. The generic worker
        // path never registers this witness; a failed early paint removes its
        // slot before promotion. Require the exact retained live dictionary key.
        if(Get(page,"_summaryMoneyDrafts") is not System.Collections.IDictionary drafts ||
            Get(page,"_addressedSummaryBefore") is not {} beforeTable || c.SummaryBefore is null || c.SummaryPost is null ||
            Get(burst,"Accepted") is not System.Collections.IEnumerable accepted)return ("missing",false);
        var own=accepted.Cast<object>().Where(a=>Equals(Get(a,"Id"),c.Id)).Take(2).ToArray();
        var beforePrepare=own.Length==0;
        var lookup=beforeTable.GetType().GetMethod("TryGetValue",Members);
        if(lookup is null)return ("missing",beforePrepare);
        string? evidence=null;
        foreach(System.Collections.DictionaryEntry slot in drafts)
        {
            var draft=slot.Value;
            if(draft is null || slot.Key is not Guid key || key==Guid.Empty ||
                Get(draft,"Rows") is not IReadOnlyDictionary<long,CostSummaryRow> images || images.Count!=1 ||
                !images.TryGetValue(c.Id,out var post) || post!=c.SummaryPost ||
                Get(draft,"Complete") is not true || Get(draft,"FixedDocument") is not true ||
                Get(draft,"Inputs") is not IReadOnlyList<SqlWriteChange> changes)continue;
            object?[] args=[draft,null];
            if(lookup.Invoke(beforeTable,args) is not true || !ReferenceEquals(args[1],c.SummaryBefore))continue;
            string? found=null;
            if(beforePrepare && changes is [var input] && input==c.Change)found="provisional";
            if(own is [var entry] && Get(entry,"Field") as string=="purchase_price" &&
                Get(entry,"Command") is SqlWritePreparedCommand cmd && cmd.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:true} &&
                cmd.Intent.ClientSessionId==session && cmd.Intent.OperationId==key && ReferenceEquals(changes,cmd.Intent.Changes) &&
                changes.Count==2 && changes.Contains(c.Change) && changes.Any(change=>
                    change.Target==new SqlWriteTarget(SqlWriteEntity.Position,c.Id,"formulas") && change.Expected.Equals(change.Desired)))
                found="promoted";
            if(found is null)continue;
            if(evidence is not null)return ("ambiguous",beforePrepare);
            evidence=found;
        }
        return (evidence??"missing",beforePrepare);
    }

    internal static int Run(EstimateView page,string connection,string nonce)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")!="13")
            throw new InvalidOperationException("Addressed cost diagnostic requires the authorized disposable real KP 13");
        object? Field(string key)=>Get(page,key);
        var session=(Guid)Field("_scopedSession")!;
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>Field("_serverConflict") is true || Field("_saveError") is not null || Field("_scopedUnresolved") is not null;
        string State()=> $"idle={Idle()} conflict={Failed()} mode={Field("_visibleEstimateMode")} " +
            $"pending={Field("_pendingWrites")} readback={Field("_saveAwaitingReadback")} " +
            $"reader={Field("_reloadCancellation") is not null} burst={Field("_scopedCellBurst") is not null}";
        SqlFinancialGraphOriginal ReadNative()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var original=SqlFinancialGraphOriginal.Capture(conn,tx,13,nonce,estimateCells:true);
            tx.Commit();
            return original;
        }

        HashSet<Guid> SessionOperations()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var cmd=new Microsoft.Data.SqlClient.SqlCommand(
                "SELECT operation_id FROM dbo.gmc_write_operations WHERE client_session_id=@session",conn);
            cmd.Parameters.AddWithValue("@session",session);
            using var reader=cmd.ExecuteReader();
            var ids=new HashSet<Guid>();
            while(reader.Read())if(!ids.Add(reader.GetGuid(0)))throw new InvalidOperationException("Duplicate session operation");
            return ids;
        }
        bool ExactFirstAck(object? burst,Candidate a)
        {
            if(burst is null || Get(burst,"CompanyRows") is not HashSet<long> ids || !ids.SetEquals([a.Id]) ||
                Get(burst,"Accepted") is not System.Collections.IEnumerable accepted ||
                accepted.Cast<object>().Take(2).ToArray() is not [var entry] || !Equals(Get(entry,"Id"),a.Id) ||
                Get(entry,"Command") is not SqlWritePreparedCommand cmd || cmd.Adapter is not SqlFinancialGraphCommand {IsAddressedPurchase:true} ||
                !cmd.Intent.Changes.Contains(a.Change) || Get(entry,"ConfirmedReceipt") is not SqlWriteReceipt receipt ||
                Get(entry,"Completion") is not Task<ContractCellSaveQueue.Receipt> {IsCompletedSuccessfully:true} task ||
                task.Result.ScopedResult is not {} result) return false;
            return SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result) && ReferenceEquals(receipt,result.Receipt);
        }

        bool groupOnly=Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_SUMMARY_GROUP_ONLY")=="1";
        bool ownRead=Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_COST_OWN_READBACK")=="1";
        bool ownEsc=Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_COST_OWN_ESC")=="1";
        bool ownLease=ownRead||ownEsc;
        if(ownRead&&ownEsc || ownLease&&groupOnly)throw new InvalidOperationException("Run the continuation, canceled draft and group scenarios independently");
        int quota=ownLease?(ownEsc?1:2):groupOnly && Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_COUNT") is {} count
            ? int.Parse(count,CultureInfo.InvariantCulture):Count;
        if(quota is <1 or >Count)throw new InvalidOperationException("Group measurement count must be 1..30");
        int candidateQuota=ownLease?2:quota;
        bool failed=false;
        foreach(var tab in groupOnly?new[]{"Summary"}:new[]{"Materials","Summary"})
        {
            Program.PumpUntil(Idle,tab+" preceding idle");
            if(Failed()) throw new InvalidOperationException("Unresolved preceding edit; never replay: "+State());
            bool material=tab=="Materials";
            ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
            var tabFinancial=material?"_scopedMaterialsFinancial":"_scopedSummaryFinancial";
            var dataKey=material?"_materialsData":"_costSummaryData";
            Program.PumpUntil(()=>Idle() && Field(tabFinancial) is not null && Field(dataKey) is not null,tab+" authoritative snapshot");
            var grid=(DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
            if(Environment.GetEnvironmentVariable("GMC_INPUT_GRID_CACHE_TEST")=="1")RuntimeViewportCacheOption.Apply(grid);
            page.UpdateLayout();
            if(Environment.GetEnvironmentVariable("GMC_INPUT_GRID_CACHE_TEST")=="1")RuntimeViewportCacheOption.Report(grid,"before_series");
            string EditorKey()=> material?"_addressedMaterialsPurchase":"_addressedSummaryPurchase";
            var col=grid.Columns.SingleOrDefault(c=>!c.IsReadOnly && c.Visibility==Visibility.Visible &&
                (material ? c.Header?.ToString()=="Закуп за ед." : c.SortMemberPath=="m_ucost"));
            if(col is null) {Console.WriteLine($"FAIL {tab}: purchase column hidden/read-only");failed=true;continue;}
            if((SqlFinancialGraphOriginal?)Get(Field("_scopedEstimateFinancial")??throw new InvalidOperationException("parent absent"),"Original") is not {} parent ||
                parent.Identity.ContractId!=13 || parent.Identity.CompanyId is not >0 || parent.Identity.Locked ||
                !parent.Graph.HasOtherContract || parent.AddressedPurchases is not {} proofs)
                throw new InvalidOperationException("Expected linked real company KP 13 with captured addressed proofs");
            var before=ReadNative(); // outside the measured UI path
            var skips=new Dictionary<string,int>();
            void Skip(string reason)=>skips[reason]=skips.GetValueOrDefault(reason)+1;
            var candidates=new List<Candidate>();
            var seen=new HashSet<long>();
            var summaryData=Field("_costSummaryData") as CostSummaryData;
            Dictionary<long,EstimateView.SummaryRow>? headers=null;
            EstimateView.SummaryRow? total=null;
            if(groupOnly)
            {
                if(Field("_summaryMode") as string!="kp" || Field("_summarySort") as string!="kp" ||
                    Field("ScopedSummaryUnfiltered") is not true || Field("_summaryPublishedAmounts") is not CostSummaryAmounts.Snapshot {Exact:true} ||
                    summaryData is null || Field("_summaryPublishedKpGroups") is null)
                {
                    Console.WriteLine("GROUP_UNAVAILABLE requires authoritative unfiltered KP document order, cached groups and exact decimal certificate");
                    return 1;
                }
                headers=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsSystemHeader).ToDictionary(r=>r.SystemId);
                total=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
            }
            foreach(var row in grid.Items.Cast<object>())
            {
                long id=0; CostMaterialsPosition? mp=null; CostSummaryRow? sp=null;
                if(material && row is EstimateView.MaterialsRow {IsGroup:false,IsSub:false,IsWork:false,IsSystemHeader:false,HasChildren:false,
                    HasFact:false,Source:{ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:null,Supplier.Length:0} source} m)
                {id=m.PositionId;mp=source;}
                else if(!material && row is EstimateView.SummaryRow {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                    SupplierMixed:false,SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var pos]} s && pos==s.PositionId)
                {
                    if(summaryData is null || !CostRowPreview.TryGetUniqueById(summaryData.Rows,pos,SqlServerCostSummary.PreviewRowId,out sp) ||
                        sp is not {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false,Supplier.Length:0})
                    {Skip("summary-data-not-ordinary-leaf");continue;}
                    id=pos;
                }
                else {Skip("group/component/work/fact/supplier/transport");continue;}
                if(id<=0 || !seen.Add(id)) {Skip("nonpositive-or-duplicate-id");continue;}
                if(!proofs.TryGetValue(id,out var proof)) {Skip("no-addressed-native-proof");continue;}
                var key=new SqlWriteTarget(SqlWriteEntity.Position,id,"purchase_price");
                if(!parent.Graph.Cells.TryGetValue(key,out var native) || !before.Graph.Cells.TryGetValue(key,out var db) || !native.Equals(db))
                {Skip("stale-native-plan");continue;}
                var input=(native.Value is double old?old+1.25:17.25).ToString("R",CultureInfo.InvariantCulture);
                if(!proof.TryLiteral(parent,input,out var price) || price?.Desired.Value is not double desired)
                {Skip("literal-declined-by-native-proof");continue;}
                var plan=Money.FromDouble(desired);
                Paint paint;CostSummaryRow? summaryPost=null;
                if(mp is not null)
                {
                    var p=mp with {Plan=plan};
                    // Standard authoritative rendering, not the pending projection helper.
                    var render=(EstimateView.MaterialsRow)typeof(EstimateView).GetMethod("MaterialsPositionRow",BindingFlags.Static|BindingFlags.NonPublic)!
                        .Invoke(null,[p,"",null,null])!;
                    paint=new(render.CostText,render.CostSumText,render.MarginText,render.PriceText);
                }
                else
                {
                    var nativeSummary=sp!;
                    var p=SqlServerCostSummary.FinalizeRow(nativeSummary with {Plan=plan,UCost=plan,MCost=nativeSummary.ComponentCost},
                        roundClientRows:summaryData!.RoundClientRows);
                    summaryPost=p;
                    if(groupOnly && (native.Value is not double || nativeSummary.Plan is null ||
                        !headers!.TryGetValue(nativeSummary.SystemId,out var header) || header.CostUnitRaw.Length!=0 ||
                        !header.MemberIds.Contains(id) || CostMissingPriceIndex.FlagsOf(nativeSummary)!=CostMissingPriceIndex.FlagsOf(p) ||
                        !ExactDecimalSum.Fits(nativeSummary.MCost) || !ExactDecimalSum.Fits(p.MCost)))
                    {Skip("not-exact-group-literal-or-uniform-header-or-missing-change");continue;}
                    paint=new(SummaryMoneyDisplay.Unit(p.UCost,false,false,forceMissing:p.NoCost).Text,
                        Sum(p.MCost),SummaryMoneyDisplay.Margin(p.MCost,p.MSell).Text,Sum(p.MSell));
                }
                candidates.Add(new(id,row,input,price!,paint,summaryPost,sp));
                if(candidates.Count==candidateQuota)break;
            }
            Console.WriteLine($"CANDIDATES {tab} selected={candidates.Count}/{candidateQuota} parent_proofs={proofs.Count} skipped_before_quota="+
                string.Join(",",skips.Select(p=>$"{p.Key}:{p.Value}")));
            if(candidates.Count!=candidateQuota)
            {
                failed=true;
                if(ownLease){Console.WriteLine($"OWN_READBACK {tab} blocker=requires_two_distinct_real_roots");continue;}
            }
            var oldOperations=ownLease?SessionOperations():null;
            Candidate? escrowCandidate=ownEsc?candidates[1]:null;
            Paint? escrowBefore=escrowCandidate is null?null:ReadPrice(escrowCandidate.Row);
            // Prepare independent authoritative expectations before the timing
            // loop, by calculating the full real document for each exact prefix.
            // The product's fast delta/preview method is never the oracle.
            var groupExpected=new Dictionary<long,GroupExpectation>();
            if(groupOnly)
            {
                var original=summaryData!;
                var rows=original.Rows.ToArray();
                var slots=rows.Select((r,i)=>(r.Id,i)).ToDictionary(x=>x.Id,x=>x.i);
                var touched=new HashSet<long>();
                foreach(var c in candidates)
                {
                    var post=c.SummaryPost!;rows[slots[c.Id]]=post;touched.Add(post.SystemId);
                    var amounts=CostSummaryAmounts.Calculate(original with {Rows=rows});
                    var sums=rows.Where(r=>touched.Contains(r.SystemId)).GroupBy(r=>r.SystemId).ToDictionary(g=>g.Key,g=>
                        GroupValues(g.Sum(r=>r.MCost),g.Sum(r=>r.MSell),g.Sum(r=>r.WCost),g.Sum(r=>r.WSell)));
                    groupExpected.Add(c.Id,new(sums,GroupValues(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,
                        amounts.WorkSell,amounts.OtherCost,amounts.OtherSell),amounts));
                }
                Console.WriteLine($"GROUP_PREFIX_ORACLE real_rows={rows.Length} exact_prefixes={groupExpected.Count}/{quota} systems={touched.Count}");
            }
            var actual=new List<Candidate>();
            var bursts=new HashSet<object>(ReferenceEqualityComparer.Instance);
            var timings=new List<(double Enter,double Next,string Target,bool Transition)>();
            var phases=new List<(string Name,double Ms)>();
            var messages=new List<string>();
            Stopwatch? previousEnter=null;
            object? heldLease=null, heldBurst=null;
            CancellationTokenSource? heldRead=null;
            bool sameGuard=false,resumed=false,escrowCanceled=false;
            bool LeaseStillCurrent()=>heldLease is not null && ReferenceEquals(Field("_inputReadback"),heldLease) &&
                ReferenceEquals(Field("_scopedCellBurst"),heldBurst) && heldRead is {IsCancellationRequested:false};
            foreach(var c in candidates)
            {
                bool resuming=ownLease&&actual.Count==1;
                if(resuming && !LeaseStillCurrent())
                {messages.Add($"OWN_READBACK {tab} blocker=lease_retired_before_distinct_begin {State()}");failed=true;break;}
                string targetVisibility="unknown";
                bool transition=previousEnter is not null;
                var begin=Stopwatch.StartNew();
                // One physical WPF BeginEdit attempt, no waiting/retry after rejection.
                // Reuse the same measured path as КП: no forced scroll for an actual
                // visible target, and native scroll/layout retained for all other targets.
                var editor=ScopedEnterHarness.Begin(grid,c.Row,col,(name,ms)=>
                {
                    phases.Add((name,ms));
                    if(name is "target_visible" or "target_scroll")targetVisibility=name;
                });
                double beginMs=begin.Elapsed.TotalMilliseconds;
                double next=previousEnter?.Elapsed.TotalMilliseconds??beginMs;
                if(targetVisibility=="unknown")failed=true;
                if(editor is null || Field(EditorKey()) is not {} edit || !Equals(Get(edit,"Id"),c.Id))
                {
                    messages.Add($"BLOCKED {tab} row={c.Id} first_attempt=true target={targetVisibility} ms={next:F1} begin_ms={beginMs:F1} addressed_editor={Field(EditorKey()) is not null} {State()}");
                    if(editor is not null || GridEditInteraction.EditingCellContent(grid) is not null)
                    {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                    failed=true;previousEnter=null;
                    if(groupOnly||ownLease)break; // an exact prefix, never replay a blocked input
                    continue;
                }
                if(resuming)
                {
                    var active=Field("_scopedCellBurst");
                    resumed=c.Id!=actual[0].Id && active is not null && ReferenceEquals(active,heldBurst) &&
                        ReferenceEquals(Get(active,"SupersededOwnRead"),heldLease) && Field("_inputReadback") is null &&
                        heldRead is {IsCancellationRequested:true} && ExactFirstAck(active,actual[0]) &&
                        ReadPrice(actual[0].Row)==actual[0].Expected;
                    messages.Add($"OWN_READBACK {tab} distinct_row={c.Id} first_attempt=true consumed_same_lease={resumed} begin_ms={beginMs:F1} target={targetVisibility}");
                    if(!resumed)
                    {
                        grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
                        failed=true;break;
                    }
                    if(ownEsc)
                    {
                        int cellCancels=0,rowCancels=0;
                        void CellCanceled(object? _,DataGridCellEditEndingEventArgs e)
                        {if(ReferenceEquals(e.Row.Item,c.Row) && ReferenceEquals(e.Column,col) && e.EditAction==DataGridEditAction.Cancel && !e.Cancel)cellCancels++;}
                        void RowCanceled(object? _,DataGridRowEditEndingEventArgs e)
                        {if(ReferenceEquals(e.Row.Item,c.Row) && e.EditAction==DataGridEditAction.Cancel && !e.Cancel)rowCancels++;}
                        grid.CellEditEnding+=CellCanceled;grid.RowEditEnding+=RowCanceled;
                        bool cellOk,rowOk,rowWasPending;
                        try
                        {
                            editor.Text=c.Input; // discard a changed real draft, not an untouched editor
                            cellOk=grid.CancelEdit(DataGridEditingUnit.Cell);
                            rowWasPending=GridEditInteraction.HasPendingEdit(grid);
                            rowOk=grid.CancelEdit(DataGridEditingUnit.Row);
                        }
                        finally {grid.CellEditEnding-=CellCanceled;grid.RowEditEnding-=RowCanceled;}
                        escrowCanceled=cellOk && (!rowWasPending||rowOk) && cellCancels==1 && !GridEditInteraction.HasPendingEdit(grid) &&
                            GridEditInteraction.EditingCellContent(grid) is null && Field(EditorKey()) is null &&
                            ExactFirstAck(heldBurst,actual[0]) && ReadPrice(actual[0].Row)==actual[0].Expected &&
                            ReadPrice(c.Row)==escrowBefore;
                        messages.Add($"OWN_ESC {tab} row={c.Id} cell_cancel_events={cellCancels} row_cancel_events={rowCancels} row_was_pending={rowWasPending} "+
                            $"draft_discarded_no_reservation={escrowCanceled} no_enter=true mandatory_readback_pending={Field("_saveAwaitingReadback") is true}");
                        if(!escrowCanceled)failed=true;
                        break; // independent single-write ESC scenario; never submit B
                    }
                }
                editor.Text=c.Input;
                var enter=Stopwatch.StartNew();previousEnter=enter;
                ScopedEnterHarness.Enter(grid);
                double enterMs=enter.Elapsed.TotalMilliseconds;
                var burst=Field("_scopedCellBurst");
                var admitted=burst is not null && Get(burst,"AddressedPurchaseLane") is true &&
                    Get(burst,"CompanyRows") is HashSet<long> ids && ids.Contains(c.Id) &&
                    (!resuming || ReferenceEquals(burst,heldBurst) && ids.SetEquals(actual.Select(a=>a.Id).Append(c.Id)));
                if(!admitted)
                {
                    if(GridEditInteraction.EditingCellContent(grid) is not null)
                    {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                    messages.Add($"FAIL_ENTER {tab} row={c.Id} addressed reservation absent; never fall back/replay {State()}");
                    failed=true;break;
                }
                bursts.Add(burst!);actual.Add(c);
                Paint show=ReadPrice(c.Row);
                // No dispatcher pump between Enter and this check: pending amount and margin
                // must already have been painted by the real WPF commit handler.
                bool exact=show==c.Expected;
                if(groupOnly)
                {
                    var expectedPrefix=groupExpected[c.Id];
                    bool groupsExact=expectedPrefix.Systems.All(p=>ReadGroup(headers![p.Key])==p.Value);
                    bool totalExact=ReadGroup(total!)==expectedPrefix.Total;
                    var amounts=expectedPrefix.Amounts;
                    string Tile(string n)=>(Field(n) as TextBlock)?.Text??"<absent>";
                    bool tilesExact=Tile("SummaryTileCostValue")==Money.Format(amounts.TotalCost) &&
                        Tile("SummaryTileSellValue")==Money.Format(amounts.DocumentSell) &&
                        Tile("SummaryTileMatMarginValue")==Money.Format(amounts.MaterialMargin) &&
                        Tile("SummaryTileWorkMarginValue")==Money.Format(amounts.WorkMargin) &&
                        Tile("SummaryTileMatValue")==Money.Format(amounts.DocumentMaterialSell) &&
                        Tile("SummaryTileWorkValue")==Money.Format(amounts.WorkSell);
                    var (evidence,beforePrepare)=GroupDraftEvidence(page,burst!,c,session);
                    bool earlyDraft=evidence is "provisional" or "promoted";
                    bool noAggregateWorker=Field("_summaryMoneyRequest") is GridSearchRequestSlot {IsPending:false};
                    bool marker=earlyDraft && noAggregateWorker;
                    messages.Add($"GROUP_IMMEDIATE row={c.Id} groups={expectedPrefix.Systems.Count} group_exact={groupsExact} "+
                        $"total_exact={totalExact} tiles_exact={tilesExact} early_draft={earlyDraft} draft_evidence={evidence} before_prepare={beforePrepare} no_worker={noAggregateWorker}");
                    if(!groupsExact || !totalExact || !tilesExact || !marker)failed=true;
                }
                timings.Add((enterMs,next,targetVisibility,transition));
                messages.Add($"ENTER {tab} row={c.Id} first_attempt=true target={targetVisibility} enter_ms={enterMs:F1} next_ms={next:F1} begin_ms={beginMs:F1} immediate={exact} "+
                    $"shown={show} expected={c.Expected}");
                if(!exact || enterMs>BudgetMs || actual.Count>1 && next>BudgetMs)failed=true;
                if(resuming)
                {
                    bool prefix=ReadPrice(actual[0].Row)==actual[0].Expected && exact;
                    messages.Add($"OWN_READBACK {tab} both_immediate={prefix} distinct_row={c.Id}");
                    if(!prefix)failed=true;
                }
                if(ownLease && actual.Count==1)
                {
                    var wait=Stopwatch.StartNew();
                    Program.PumpUntil(()=>Field("_inputReadback") is not null || Idle(),tab+" actual own ACK readback lease");
                    heldLease=Field("_inputReadback");heldBurst=burst;heldRead=heldLease is null?null:Get(heldLease,"Read") as CancellationTokenSource;
                    bool armed=heldLease is not null && ReferenceEquals(Get(heldLease,"Burst"),burst) &&
                        Equals(Get(heldLease,"Mode"),tab.ToLowerInvariant()) && Equals(Get(heldLease,"Count"),1) &&
                        LeaseStillCurrent() && ExactFirstAck(burst,c) && ReadPrice(c.Row)==c.Expected;
                    messages.Add($"OWN_READBACK {tab} actual_lease={armed} row={c.Id} wait_ms={wait.Elapsed.TotalMilliseconds:F1} excluded_from_latency=true");
                    previousEnter=null; // deliberate ACK/readback wait is not input latency
                    if(!armed){failed=true;break;}

                    // Observe the actual BeginningEdit event after the production
                    // handler, not a reflected admission method or artificial gate.
                    int attempts=0;bool denied=false;
                    void ObserveSame(object? _,DataGridBeginningEditEventArgs e)
                    {
                        if(ReferenceEquals(e.Row.Item,c.Row) && ReferenceEquals(e.Column,col))
                        {attempts++;denied=e.Cancel;}
                    }
                    grid.BeginningEdit+=ObserveSame;
                    TextBox? sameEditor;
                    try{sameEditor=ScopedEnterHarness.Begin(grid,c.Row,col,(_,_)=>{});}
                    finally{grid.BeginningEdit-=ObserveSame;}
                    sameGuard=attempts==1 && denied && sameEditor is null && Field(EditorKey()) is null &&
                        LeaseStillCurrent() && Get(burst!,"SupersededOwnRead") is null && ExactFirstAck(burst,c);
                    messages.Add($"OWN_READBACK {tab} same_row={c.Id} beginning_edit_events={attempts} denied={denied} intact_lease={sameGuard}");
                    if(!sameGuard)
                    {
                        if(sameEditor is not null || GridEditInteraction.EditingCellContent(grid) is not null)
                        {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                        failed=true;break;
                    }
                }
            }
            foreach(var message in messages)Console.WriteLine(message);
            foreach(var group in phases.GroupBy(x=>x.Name))
            {
                var times=group.Select(x=>x.Ms).Order().ToArray();
                Console.WriteLine($"BEGIN_PHASE {tab} {group.Key} n={times.Length} p95_ms={times[(int)Math.Ceiling(times.Length*.95)-1]:F1} max_ms={times[^1]:F1}");
            }
            // Report both classes, even when a real candidate sequence has
            // none in one of them. Exclude first/restarted attempts from the
            // transition distribution; the original all-edit result is retained.
            foreach(var target in new[]{"target_visible","target_scroll"})
            {
                var group=timings.Where(t=>t.Transition && t.Target==target).ToArray();
                var next=group.Select(t=>t.Next).Order().ToArray();
                double p95=next.Length==0?double.NaN:next[(int)Math.Ceiling(next.Length*.95)-1];
                Console.WriteLine($"TARGET {tab} {target} n={next.Length} next_p95_ms={p95:F1} next_max_ms={(next.Length==0?double.NaN:next[^1]):F1} enter_max_ms={(group.Length==0?double.NaN:group.Max(t=>t.Enter)):F1}");
            }
            if(Environment.GetEnvironmentVariable("GMC_INPUT_GRID_CACHE_TEST")=="1")RuntimeViewportCacheOption.Report(grid,"after_series");
            var settle=Stopwatch.StartNew();
            Program.PumpUntil(Idle,tab+" SQL/readback settle");
            Console.WriteLine($"SETTLED {tab} submitted={actual.Count}/{quota} ms={settle.Elapsed.TotalMilliseconds:F1} {State()}");
            if(Failed())failed=true;
            bool settledOwnRead=!ownLease || heldBurst is not null && Get(heldBurst,"Cursor") is SqlWriteFeedCursor floor &&
                Field("_scopedCursor") is SqlWriteFeedCursor current && current.IsCompletedContinuationOf(floor) &&
                current.Version>floor.Version && Field("_inputReadback") is null && Field("_saveAwaitingReadback") is not true && Idle();
            if(ownLease)
            {
                Console.WriteLine($"OWN_READBACK {tab} completed_new_checkpoint={settledOwnRead} mode={(ownEsc?"esc":"continue")}");
                if(!sameGuard || !resumed || ownEsc&&!escrowCanceled || actual.Count!=quota || !settledOwnRead)failed=true;
            }
            var nativeAfter=ReadNative();
            var effects=SqlLinkedFinancialGraph.Changes(before.Graph,nativeAfter.Graph).ToDictionary(c=>c.Target);
            var expected=actual.ToDictionary(c=>c.Change.Target,c=>c.Change);
            bool graphMatch=effects.Count==expected.Count && effects.All(p=>expected.TryGetValue(p.Key,out var change)&&p.Value==change);
            Console.WriteLine($"NATIVE_GRAPH {tab} exact={graphMatch} actual_changes={effects.Count} expected_purchase_only={expected.Count}");
            if(!graphMatch)failed=true;
            var finalRows=grid.Items.Cast<object>().Select(r=>(Id:r switch
            {
                EstimateView.MaterialsRow {IsGroup:false,IsSystemHeader:false} m=>m.PositionId,
                EstimateView.SummaryRow {Kind:"pos",MemberIds.Length:1} s=>s.PositionId,
                _=>0
            },Row:r)).Where(r=>r.Id>0).ToLookup(r=>r.Id,r=>r.Row);
            foreach(var c in actual)
            {
                var plan=Money.FromDouble((double)c.Change.Desired.Value!);
                var published=finalRows[c.Id].Take(2).ToArray() is [var one]?one:null;
                bool final=published switch
                {
                    EstimateView.MaterialsRow m=>m.Source?.Plan==plan && m.Plan==plan &&
                        new Paint(m.PendingCostText,m.PendingPurchaseAmount,m.PendingMarginText,m.PendingSaleText)==c.Expected,
                    EstimateView.SummaryRow s when Field("_costSummaryData") is CostSummaryData data=>
                        CostRowPreview.TryGetUniqueById(data.Rows,c.Id,SqlServerCostSummary.PreviewRowId,out var row) && row?.Plan==plan &&
                        new Paint(s.PreviewCostText,s.ShownMoney.Value.MCostText,s.ShownMoney.Value.MatMarginText,s.ShownMoney.Value.MSellText)==c.Expected,
                    _=>false
                };
                Console.WriteLine($"PUBLISHED {tab} row={c.Id} native_plan_and_visible_amounts={final}");
                if(!final)failed=true;
            }

            if(ownEsc && escrowCandidate is {} draft)
            {
                var published=finalRows[draft.Id].Take(2).ToArray() is [var one]?one:null;
                bool unchanged=published is not null && ReadPrice(published)==escrowBefore &&
                    nativeAfter.Graph.Cells.TryGetValue(draft.Change.Target,out var value) && value.Equals(draft.Change.Expected);
                Console.WriteLine($"OWN_ESC {tab} discarded_row={draft.Id} native_and_published_unchanged={unchanged} mandatory_a_readback_settled={settledOwnRead}");
                if(!unchanged)failed=true;
            }

            // Read the real retained operation records after settling; then compare them
            // against the committed SQL journal, not just against the shown price.
            var accepted=bursts.SelectMany(b=>((System.Collections.IEnumerable)(Get(b,"Accepted")??throw new Exception("Lost FIFO record")))
                .Cast<object>()).ToArray();
            if(accepted.Length!=actual.Count) {Console.WriteLine($"FAIL_RECEIPTS {tab} accepted={accepted.Length} expected={actual.Count}");failed=true;}
            var acceptedIds=new HashSet<long>();
            int confirmed=0;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
                foreach(var entry in accepted)
                {
                    var cmd=(SqlWritePreparedCommand)Get(entry,"Command")!;
                    var receipt=(SqlWriteReceipt?)Get(entry,"ConfirmedReceipt");
                    var task=(Task<ContractCellSaveQueue.Receipt>)Get(entry,"Completion")!;
                    long id=(long)Get(entry,"Id")!;
                    var expectedChange=expected.GetValueOrDefault(new(SqlWriteEntity.Position,id,"purchase_price"));
                    bool exact=acceptedIds.Add(id) && cmd.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:true} &&
                        expectedChange is not null && cmd.Intent.Changes.Count==2 && cmd.Intent.Changes.Contains(expectedChange) &&
                        cmd.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas")&&c.Expected.Equals(c.Desired)) &&
                        receipt is not null && task.IsCompletedSuccessfully &&
                        SqlWriteReceipt.IsConfirmed(session,cmd.Intent,task.Result.ScopedResult);
                    using var journal=new Microsoft.Data.SqlClient.SqlCommand(
                        "SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@id",conn);
                    journal.Parameters.AddWithValue("@id",cmd.Intent.OperationId);
                    using var reader=journal.ExecuteReader();
                    bool committed=false;
                    if(reader.Read() && reader.GetGuid(0)==session &&
                        ((byte[])reader.GetValue(1)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint)) &&
                        reader.GetInt32(2)==SqlWriteReceiptCodec.Version && reader.GetByte(3)==1 && !reader.IsDBNull(4))
                    {
                        var persisted=SqlWriteReceiptCodec.Decode((byte[])reader.GetValue(4),cmd.Intent);
                        committed=receipt is not null && persisted.Changes.SequenceEqual(receipt.Changes) && !reader.Read();
                    }
                    Console.WriteLine($"RECEIPT {tab} row={id} exact_ack={exact} exact_journal={committed}");
                    if(exact && committed)confirmed++;else failed=true;
                }
            if(!acceptedIds.SetEquals(actual.Select(c=>c.Id)))failed=true;
            if(ownLease)
            {
                var now=SessionOperations();
                var expectedOps=accepted.Select(a=>((SqlWritePreparedCommand)Get(a,"Command")!).Intent.OperationId).ToHashSet();
                var added=now.Except(oldOperations!).ToHashSet();
                bool exactOperations=oldOperations!.IsSubsetOf(now) && added.SetEquals(expectedOps) &&
                    added.Count==quota && confirmed==quota;
                Console.WriteLine($"OWN_READBACK {tab} mode={(ownEsc?"esc":"continue")} actual_new_journal={added.Count}/{quota} exact_new_operations={exactOperations}");
                if(!exactOperations)failed=true;
            }
            if(timings.Count>0)
            {
                var next=timings.Skip(1).Select(t=>t.Next).Order().ToArray();
                var p95=next.Length==0?double.NaN:next[(int)Math.Ceiling(next.Length*.95)-1];
                Console.WriteLine($"RESULT {tab} confirmed={confirmed}/{quota} native_exact={graphMatch} p95_next_ms={p95:F1} "+
                    $"max_next_ms={(next.Length==0?double.NaN:next[^1]):F1} max_enter_ms={timings.Max(t=>t.Enter):F1} budget_ms={BudgetMs}");
            }
            if(Failed())break; // Unknown/refused input is never automatically repeated.
        }
        return failed?1:0;
    }
}
