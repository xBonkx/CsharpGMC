using System.Collections;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    private sealed record LargeOrdinaryFixture(string Database,Guid Guid,string Deployment,Guid Epoch);
    private static readonly LargeOrdinaryFixture LargeDiagnostic=new("GmcSmetaPilot_Test_Dot_LargeInput12_20261226",
        Guid.Parse("b64cc707-6ee2-4c5a-816c-1424ca76d180"),"462647f4ff44446eaf0bc2de03792045",Guid.Parse("e2b7e0a3-e319-4553-9d57-6317c8cc75e9"));
    private static readonly LargeOrdinaryFixture LargeClean=new("GmcSmetaPilot_Test_Dot_LargeInput13_20261226",
        Guid.Parse("d84ae60a-356f-43c1-83e8-ee31fcde9bd1"),"80611734b70040ac9955dd801870d384",Guid.Parse("b56e985c-1602-42b3-8cac-171d2af05a30"));
    private const int LargeOrdinaryDocument=30072,LargeOrdinaryRoots=2547;
    private static bool LargeDiagnosticRun=>Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1" ||
        Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_DISPATCHER_PHASES")=="1";

    internal static void RequireLargeOrdinaryFixture(string cs,int document,string deployment,Guid epoch)
    {
        var fixture=LargeDiagnosticRun?LargeDiagnostic:LargeClean;
        LargeNeed(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_LARGE_ORDINARY_BURST")=="1" &&
            new SqlConnectionStringBuilder(cs).InitialCatalog==fixture.Database &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==fixture.Guid &&
            document==LargeOrdinaryDocument && deployment==fixture.Deployment && epoch==fixture.Epoch,
            "Exact new large ordinary input fixture/mode required; never replay a used fixture.");
    }

    private sealed record LargeMoneyFrame(string Row,Dictionary<int,string> Sections,string Materials,string Total,string Compact,
        bool CardsVisible,bool CompactVisible);

    private readonly record struct LabelDelta(int Caption,int Compact,int SourceCheck)
    {
        internal bool Single=>Caption<=1&&Compact<=1&&SourceCheck<=1;
        internal LabelDelta Since(LabelDelta prior)=>new(Caption-prior.Caption,Compact-prior.Compact,SourceCheck-prior.SourceCheck);
    }
    private sealed class LargeLabelObservation:IDisposable
    {
        private readonly TextBlock caption,compact;
        private readonly UIElement sourceCheck;
        private readonly DependencyPropertyDescriptor textDescriptor,visibilityDescriptor;
        private int captionCount,compactCount,sourceCount;
        internal LargeLabelObservation(TextBlock caption,TextBlock compact,UIElement sourceCheck)
        {
            this.caption=caption;this.compact=compact;this.sourceCheck=sourceCheck;
            textDescriptor=DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))!;
            visibilityDescriptor=DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty,sourceCheck.GetType())!;
            textDescriptor.AddValueChanged(caption,CaptionChanged);textDescriptor.AddValueChanged(compact,CompactChanged);
            visibilityDescriptor.AddValueChanged(sourceCheck,SourceChanged);
        }
        private void CaptionChanged(object? _,EventArgs __)=>captionCount++;
        private void CompactChanged(object? _,EventArgs __)=>compactCount++;
        private void SourceChanged(object? _,EventArgs __)=>sourceCount++;
        internal LabelDelta Counts()=>new(captionCount,compactCount,sourceCount);
        public void Dispose()
        {
            textDescriptor.RemoveValueChanged(caption,CaptionChanged);textDescriptor.RemoveValueChanged(compact,CompactChanged);
            visibilityDescriptor.RemoveValueChanged(sourceCheck,SourceChanged);
        }
    }

    // Fresh ordinary KP with 2547 roots. Reuse actual routed click/composition/
    // Enter, existing prepared scalar FIFO and native journal; hold one SQL
    // row while all 30 distinct literal qty/price inputs are admitted.
    internal static int RunLargeOrdinary(EstimateView page,string connection,string nonce,int document)
    {
        RequireLargeOrdinaryFixture(connection,document,Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!));
        bool diagnostic=LargeDiagnosticRun;var fixture=diagnostic?LargeDiagnostic:LargeClean;
        object? State(string n)=>Member(page,n);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        int Fail(string reason){Console.WriteLine("LARGE_ORDINARY_BLOCKED "+reason);return 1;}
        var owner=State("_estimate") as EstimateDocument;var cursor=State("_scopedCursor") as SqlWriteFeedCursor;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        if(!Idle()||Unsafe()||owner is not {Locked:false,MoneyFromStages:false}||owner.ContractId!=document||
            cursor is not {IsPartial:false}||cursor.ProtocolEpoch!=fixture.Epoch ||
            identity?.Owner is not {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,CompanyId:null} ||
            identity.Owner.ContractId!=document||identity.Nonce!=nonce||State("_scopedSession") is not Guid session||
            History("_scopedUndo").Length!=0||History("_scopedRedo").Length!=0||Journal().Count!=0)return Fail("fresh exact owner/history");
        var roots=owner.Rows.Where(r=>!r.IsSystem&&!r.IsSub&&!r.OutOfKp&&r.Id>0).ToArray();
        if(roots.Length!=LargeOrdinaryRoots||roots.Select(r=>r.Id).Distinct().Count()!=LargeOrdinaryRoots||
            State("_scopedCells") is not {} cells||Member(cells,"Numbers") is not IReadOnlyDictionary<(long,string),SqlScopedNumericCell> numbers)
            return Fail("exact 2547 native display roots");
        Window.GetWindow(page)?.Activate(); // only its own off-screen WPF window
        var grid=(DataGrid)page.FindName("EstimateGrid");var source=grid.ItemsSource;
        if(!grid.IsVisible||!Equals(State("_visibleEstimateMode"),"estimate"))return Fail("actual opening KP grid");
        DataGridColumn Column(string f)=>grid.Columns.Single(c=>!c.IsReadOnly&&c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)==f||RuntimeInputBurstChecks.NativeField("Estimate",c.Header?.ToString()??"")==f));
        var columns=new Dictionary<string,DataGridColumn>{{"qty",Column("qty")},{"price",Column("price")}};
        var sections=grid.Items.OfType<EditableEstimateRow>().Where(r=>r.IsSystem).ToDictionary(r=>r.Source.SystemId);
        var sourceRows=roots.ToDictionary(r=>r.Id);
        bool Candidate(EditableEstimateRow r)=>!r.IsSystem&&!r.IsSub&&!r.IsGroup&&!r.IsVirtual&&!r.OutOfKp&&!r.IsAreaSummary&&
            sourceRows.TryGetValue(r.Id,out var original)&&ReferenceEquals(r.Source,original)&&
            identity.Rows.TryGetValue(r.Id,out var native)&&native is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true}&&
            !identity.HasChildren(r.Id)&&!EstimateStatistics.IsWorkName(r.Source.Name)&&sections.ContainsKey(r.Source.SystemId)&&
            numbers.TryGetValue((r.Id,"qty"),out var qty)&&qty.Value.Value is double q&&q>0&&qty.FormulaEvidence.Value is null&&
            numbers.TryGetValue((r.Id,"price"),out var price)&&price.Value.Value is double p&&p>0&&price.FormulaEvidence.Value is null;
        var selectable=grid.Items.OfType<EditableEstimateRow>().Where(Candidate).ToArray();
        int start=Array.FindIndex(selectable,row=>ScopedEnterHarness.VisibleCell(grid,row,columns["qty"]) is not null);
        if(start<0||selectable.Length-start<NumericQuota+1)return Fail("30 distinct actual literal roots from first visible cell");
        var rows=selectable.Skip(start).Take(NumericQuota+1).ToArray();var ids=rows.Select(r=>(long)r.Id).ToArray();
        var before=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
        if(ids.Distinct().Count()!=NumericQuota+1||ClickCommitProcurement(connection,nonce,document,ids).Length!=0||
            ids.Any(id=>new[]{"qty","price"}.Any(f=>!before.TryGetValue((id,f),out var raw)||!numbers[(id,f)].Value.MatchesNative(raw)||
                SqlFormulaKeyEvidence.Read(SqlWriteValue.From(before[(id,"formulas")]),f).Value is not null)))return Fail("exact native numeric/formula/absence preimages");
        var samples=rows.Take(NumericQuota).Select((row,i)=>
        {
            var slot=new Slot(i+1,i%2==0?"qty":"price",row.Id,true);
            return new Sample(slot){Input=InputFor(slot,before[(slot.Id,slot.Field)],"large"),NativeBefore=before[(slot.Id,slot.Field)]};
        }).ToList();
        var immediate=new List<LargeMoneyFrame>();var beforeNext=new List<LargeMoneyFrame>();
        var labelDeltas=new List<LabelDelta>();int exactSparse=0,exactNativePrefix=0,exactBeforeProof=0,exactOpeningScope=0;
        int firstScopeRequests=0,firstDuplicateScopeEntries=-1,suffixScopeEntries=-1,expectedSuffixScopeEntries=-1;
        bool exactNativePrefixAll=false;
        var admitted=new List<SqlWritePreparedCommand>();object? burst=null,queue=null;long previousEnter=0;
        bool lane=true,heldMoney=false;int exactRows=0,exactImmediateGroups=0,exactNextGroups=0;
        double localMoneyMs=double.NaN;
        var total=(TextBlock)page.FindName("TotalText");var materials=(TextBlock)page.FindName("MaterialsText");
        var compact=(TextBlock)page.FindName("TotalsSummary");var cards=(UIElement)page.FindName("TotalsCards");
        LargeMoneyFrame Capture(EditableEstimateRow row)
        {
            var section=sections[row.Source.SystemId];var result=new Dictionary<int,string>{{row.Source.SystemId,section.DisplayAmountText}};
            if(section.Source.ParentSystemId is int parent&&sections.TryGetValue(parent,out var parentRow))result.Add(parent,parentRow.DisplayAmountText);
            return new(row.DisplayAmountText,result,materials.Text,total.Text,compact.Text,total.IsVisible,compact.IsVisible&&cards.Visibility==Visibility.Collapsed);
        }
        static string Ru(decimal value)=>value.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
        static bool Amount(string shown,decimal value)=>MatchesText("price",shown,value.ToString(CultureInfo.InvariantCulture));
        bool MoneyFrame(LargeMoneyFrame frame,EstimateDocument expected,bool rowOnly=false,EditableEstimateRow? target=null)
        {
            if(target is not null && !Amount(frame.Row,expected.Rows.Single(r=>!r.IsSystem&&r.Id==target.Id).Amount))return false;
            if(rowOnly)return true;
            if(!frame.Sections.All(p=>expected.Rows.SingleOrDefault(r=>r.IsSystem&&r.SystemId==p.Key) is {} expectedSection&&Amount(p.Value,expectedSection.Amount)))return false;
            if(frame.CardsVisible)return Amount(frame.Materials,expected.VatTop?expected.Totals.Materials:expected.Statistics.Materials)&&Amount(frame.Total,expected.Totals.Total);
            return frame.CompactVisible&&frame.Compact.Contains("ИТОГО с НДС "+Ru(expected.Totals.Total)+" ₽",StringComparison.Ordinal)&&
                (expected.VatTop||frame.Compact.Contains("Материалы "+Ru(expected.Statistics.Materials),StringComparison.Ordinal));
        }
        SqlWritePreparedCommand? Pending(int count,Sample sample)
        {
            burst??=State("_scopedCellBurst");queue??=State("_scopedQueue");
            if(burst is null||queue is not ContractCellSaveQueue {Blocked:false}||!ReferenceEquals(burst,State("_scopedCellBurst"))||
                !ReferenceEquals(queue,State("_scopedQueue"))||!ReferenceEquals(owner,State("_estimate"))||!ReferenceEquals(cursor,State("_scopedCursor"))||
                !ReferenceEquals(owner,Member(burst,"Document"))||!ReferenceEquals(cursor,Member(burst,"Cursor"))||
                History("_scopedUndo").Length!=0||Unsafe()||Member(burst,"Accepted") is not IList entries||entries.Count!=count||
                entries.Cast<object>().Any(e=>Member(e,"Completion") is not Task {IsCompleted:false})||
                Member(entries[count-1]!,"Command") is not SqlWritePreparedCommand command||!ExactCommand(command,sample))return null;
            return command;
        }
        bool ExactCommand(SqlWritePreparedCommand command,Sample sample)
        {
            var numeric=new SqlWriteTarget(SqlWriteEntity.Position,sample.Slot.Id,sample.Slot.Field);
            var formula=new SqlWriteTarget(SqlWriteEntity.Position,sample.Slot.Id,"formula_"+sample.Slot.Field);
            return command.Adapter is SqlPurchasePriceKeyCommand&&command.Intent.ClientSessionId==session&&command.Intent.ProtocolEpoch==cursor.ProtocolEpoch&&
                command.Intent.Changes.Count==2&&command.Intent.Changes.Any(c=>c.Target==numeric&&c.Expected.MatchesNative(sample.NativeBefore)&&
                    c.Desired.MatchesNative(double.Parse(sample.Input,CultureInfo.InvariantCulture)))&&
                command.Intent.Changes.Any(c=>c.Target==formula&&c.Expected.Value is null&&c.Desired.Value is null);
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx){CommandTimeout=5};
            hold.Parameters.Add("@id",SqlDbType.BigInt).Value=ids[0];hold.Parameters.Add("@doc",SqlDbType.Int).Value=document;
            if(Convert.ToInt64(hold.ExecuteScalar())!=ids[0])return Fail("held first native row");
            try
            {
                // No forced warm calculation, no retry and no per-gesture console I/O.
                using var phases=diagnostic?new DispatcherWaitPhases(grid.Dispatcher,Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"):null;
                using var labelObserver=diagnostic?new LargeLabelObservation((TextBlock)page.FindName("TotalCaption"),compact,(UIElement)page.FindName("SourceCheckChip")):null;
                for(int i=0;i<samples.Count;i++)
                {
                    var sample=samples[i];var row=rows[i];phases?.Prepare(sample);long requested=Stopwatch.GetTimestamp();LabelDelta priorLabels=default;
                    phases?.Begin(sample,requested);
                    grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
                    {
                        sample.QueueMs=Stopwatch.GetElapsedTime(requested).TotalMilliseconds;phases?.End();
                        if(Unsafe()||!ReferenceEquals(source,grid.ItemsSource)){sample.Reason="owner_or_unknown_prior";return;}
                        long input=Stopwatch.GetTimestamp();sample.Clicked=sample.Attempted=true;sample.AttemptUtc=DateTime.UtcNow;
                        bool committed=Gesture(grid,row,columns[sample.Slot.Field],sample,editorReady:()=>
                        {
                            sample.ClickClean=sample.VisibleAtInput=true;sample.InputMs=Stopwatch.GetElapsedTime(input).TotalMilliseconds;
                            sample.NextMs=previousEnter==0?double.NaN:Stopwatch.GetElapsedTime(previousEnter).TotalMilliseconds;
                            if(i>0)beforeNext.Add(Capture(rows[i-1]));
                        },enterStarting:()=>{sample.CommitAttempted=true;sample.CommitUtc=DateTime.UtcNow;previousEnter=Stopwatch.GetTimestamp();
                            if(labelObserver is not null)priorLabels=labelObserver.Counts();});
                        if(committed)
                        {
                            sample.Immediate=true;immediate.Add(Capture(row));
                            if(labelObserver is not null)labelDeltas.Add(labelObserver.Counts().Since(priorLabels));
                        }
                    }));
                    if(!sample.Committed||Pending(i+1,sample) is not {} command){lane=false;break;}
                    admitted.Add(command);
                    // Diagnostic only, after the exact held admission. Never
                    // call a private gate or calculate an aggregate to prove it.
                    if(diagnostic && State("_ordinaryRootSaleBasis") is {} basis &&
                        Member(basis,"Projection") is EstimateDeletePreview.RootSaleProjection opening && opening.Applied==0 && ReferenceEquals(opening.Source,owner) &&
                        ReferenceEquals(Member(basis,"Cursor"),cursor)&&ReferenceEquals(Member(basis,"Cells"),cells)&&ReferenceEquals(Member(basis,"Identity"),identity)&&
                        State("_rootSaleMoney") is EstimateDeletePreview.RootSaleProjection projection && ReferenceEquals(projection.Source,owner)&&projection.Applied==i+1&&
                        Equals(State("_rootSalePublished"),i+1)&&ReferenceEquals(State("_rootSaleBurst"),burst)&&State("_rootSaleMode") is true&&State("_cellMoneyWorkerRunning") is false)
                        exactSparse++;
                    if(diagnostic && Member(burst!,"PendingRootProof") is {} nativeProof &&
                        ReferenceEquals(Member(nativeProof,"Source"),identity) && Equals(Member(nativeProof,"Mode"),"estimate") &&
                        ReferenceEquals(Member(nativeProof,"Parent"),cells) && ReferenceEquals(Member(nativeProof,"Local"),cells) &&
                        Member(nativeProof,"Prefix") is SqlEstimateIdentityCommand.IndependentRootInput.Prefix prefix &&
                        prefix.Inputs.Count==i+1 && prefix.Inputs[^1].MatchesPendingLiteral(identity!,command,sample.Slot.Id,numbers[(sample.Slot.Id,sample.Slot.Field)]))
                    {
                        exactNativePrefix++;
                        if(ReferenceEquals(prefix.OpeningScope,admitted[0].DomainScope))exactOpeningScope++;
                        if(i==0){firstScopeRequests=command.DomainScope.Requests.Count;firstDuplicateScopeEntries=prefix.AdditionalScopeCount;}
                    }
                    if(diagnostic && State("_cellMoneyEdits") is IReadOnlyList<EstimateEditPreview.Edit> moneyEdits && moneyEdits.Count==i+1 &&
                        moneyEdits[^1] is {PreparedNumber:{} native} acceptedEdit && acceptedEdit.HasCurrentPreparedBefore(owner,row.Source) &&
                        command.Intent.Changes.Any(c=>ReferenceEquals(c,native.Change)) && command.Intent.Changes.Any(c=>ReferenceEquals(c,native.Formula)))
                        exactBeforeProof++;
                }
                phases?.Dispose();
                // Complete ordered native proof and capture counts, outside the
                // timed gestures, not a private admission call or a shadow plan.
                if(diagnostic && burst is not null && Member(burst,"PendingRootProof") is {} finalProof &&
                    Member(finalProof,"Prefix") is SqlEstimateIdentityCommand.IndependentRootInput.Prefix finalPrefix &&
                    finalPrefix.Inputs.Count==admitted.Count && admitted.Count==samples.Count)
                {
                    exactNativePrefixAll=finalPrefix.Inputs.Zip(samples).Select((pair,i)=>pair.First.MatchesPendingLiteral(identity!,admitted[i],
                        pair.Second.Slot.Id,numbers[(pair.Second.Slot.Id,pair.Second.Slot.Field)])).All(v=>v);
                    // Diagnostic oracle only after timed gestures: count actual
                    // independent suffix resources excluding the exact retained opening
                    // scope and common membership fence, never a production shadow fold.
                    var firstKeys=admitted[0].DomainScope.Requests.Select(r=>r.Key).ToHashSet();
                    var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,identity!.Owner.ContractId,SqlWriteScopeRole.Membership);
                    suffixScopeEntries=finalPrefix.AdditionalScopeCount;
                    expectedSuffixScopeEntries=admitted.Skip(1).SelectMany(c=>c.DomainScope.Requests).Select(r=>r.Key)
                        .Where(key=>key!=membership&&!firstKeys.Contains(key)).Distinct().Count();
                }
                // Oracle calculation is intentionally AFTER the last timed
                // gesture, before releasing the real native lock. It cannot
                // artificially warm the production first-submit calculation.
                if(lane&&admitted.Count==NumericQuota&&queue is ContractCellSaveQueue {PendingCount:>0})
                {
                    var edits=samples.Select(s=>new EstimateEditPreview.Edit(checked((int)s.Slot.Id),s.Slot.Field,s.Input)).ToArray();
                    var expected=Enumerable.Range(1,edits.Length).Select(i=>EstimateEditPreview.TryCreate(owner,edits.Take(i).ToArray())).ToArray();
                    if(expected.All(d=>d is not null))
                    {
                        for(int i=0;i<immediate.Count;i++)
                        {
                            if(MoneyFrame(immediate[i],expected[i]!,rowOnly:true,target:rows[i]))exactRows++;
                            if(MoneyFrame(immediate[i],expected[i]!,target:rows[i]))exactImmediateGroups++;
                            if(i<beforeNext.Count&&MoneyFrame(beforeNext[i],expected[i]!,target:rows[i]))exactNextGroups++;
                        }
                        var local=Stopwatch.StartNew();
                        bool FinalFrame()=>!Unsafe()&&Pending(NumericQuota,samples[^1]) is not null&&MoneyFrame(Capture(rows[NumericQuota-1]),expected[^1]!,target:rows[NumericQuota-1]);
                        try{Program.PumpUntil(()=>Unsafe()||FinalFrame(),"held ordinary local group/total final frame");}catch(TimeoutException){}
                        heldMoney=FinalFrame();localMoneyMs=local.Elapsed.TotalMilliseconds;
                    }
                }
            }
            finally {tx.Rollback();}
        }
        foreach(var sample in samples)Log("Estimate",sample);
        int NativeCaptures(Sample sample)=>sample.EditorPhases?.GetValueOrDefault("independent_root_capture").Count??0;
        int captures=diagnostic?samples.Sum(NativeCaptures):0;
        int NativePatches(Sample sample)=>sample.EditorPhases?.GetValueOrDefault("independent_root_formula_patch").Count??0;
        int patches=diagnostic?samples.Sum(NativePatches):0;
        int BeforeCaptures(Sample sample)=>sample.EditorPhases?.GetValueOrDefault("estimate_native_before_capture").Count??0;
        int BeforeMatches(Sample sample)=>sample.EditorPhases?.GetValueOrDefault("ordinary_root_before_match").Count??0;
        int beforeCaptures=diagnostic?samples.Sum(BeforeCaptures):0,beforeMatches=diagnostic?samples.Sum(BeforeMatches):0;
        if(diagnostic)
        {
            foreach(var sample in samples)DispatcherWaitPhases.Log("Estimate",sample);
            Console.WriteLine($"LARGE_ORDINARY_DIAGNOSTIC sparse_exact_same_owner_prefix={exactSparse}/{samples.Count} caption_changes={labelDeltas.Sum(x=>x.Caption)} compact_changes={labelDeltas.Sum(x=>x.Compact)} source_changes={labelDeltas.Sum(x=>x.SourceCheck)} max_caption={labelDeltas.Select(x=>x.Caption).DefaultIfEmpty().Max()} max_compact={labelDeltas.Select(x=>x.Compact).DefaultIfEmpty().Max()} max_source={labelDeltas.Select(x=>x.SourceCheck).DefaultIfEmpty().Max()} single_final_label_frames={labelDeltas.Count(x=>x.Single)}/{samples.Count} native_exact_prefix={exactNativePrefix}/{samples.Count} native_exact_ordered_prefix={exactNativePrefixAll} native_captures={captures} native_single_capture_frames={samples.Count(x=>NativeCaptures(x)==1)}/{samples.Count} native_before_exact_proof={exactBeforeProof}/{samples.Count} native_before_capture={beforeCaptures} native_before_sparse_match={beforeMatches} native_single_formula_patch={patches} native_single_patch_frames={samples.Count(x=>NativePatches(x)==1)}/{samples.Count} opening_scope_exact_ref={exactOpeningScope}/{samples.Count} opening_scope_requests={firstScopeRequests} opening_scope_duplicate_entries={firstDuplicateScopeEntries} suffix_scope_entries={suffixScopeEntries} suffix_scope_expected={expectedSuffixScopeEntries} first_scope_fold_ms={samples[0].EditorPhases?.GetValueOrDefault("independent_root_first_scope_fold").Ms:F2} second_scope_fold_ms={samples[1].EditorPhases?.GetValueOrDefault("independent_root_suffix_scope_fold").Ms:F2}");
        }
        if(!lane||admitted.Count!=NumericQuota)return Fail($"only {admitted.Count}/{NumericQuota} exact pre-ACK FIFO, no replay");
        Program.PumpUntil(()=>Idle()||Unsafe(),"large ordinary terminal readback");
        var history=History("_scopedUndo");var journal=Journal();
        bool own=history.Length==NumericQuota&&journal.Count==NumericQuota&&history.Zip(samples).All(p=>
            ExactCommand(p.First.Command,p.Second)&&SqlWriteReceipt.IsConfirmed(session,p.First.Command.Intent,p.First.Result)&&
            journal.TryGetValue(p.First.Command.Intent.OperationId,out var operation)&&operation==(session,(byte)1));
        bool Native(int prefix)
        {
            var after=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
            var changed=samples.Take(prefix).ToDictionary(s=>(s.Slot.Id,s.Slot.Field),s=>double.Parse(s.Input,CultureInfo.InvariantCulture));
            return after.Count==before.Count&&before.All(p=>after.TryGetValue(p.Key,out var value)&&
                SqlWriteValue.From(changed.TryGetValue(p.Key,out var number)?number:p.Value).MatchesNative(value))&&
                ClickCommitProcurement(connection,nonce,document,ids).Length==0;
        }
        if(Unsafe()||!own||!Native(NumericQuota))return Fail("terminal native/receipt ownership; no retry or unknown inverse");
        bool restored=true;
        for(int i=NumericQuota-1;i>=0;i--)
        {
            if(Unsafe()||page.FindName("UndoButton") is not Button {IsEnabled:true} button){restored=false;break;}
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Idle()||Unsafe(),"large ordinary own Undo");
            if(Unsafe()||History("_scopedUndo").Length!=i||History("_scopedRedo").Length!=NumericQuota-i){restored=false;break;}
        }
        var inverseJournal=Journal();restored &= !Unsafe()&&Native(0)&&inverseJournal.Count==NumericQuota*2&&
            inverseJournal.All(p=>p.Value==(session,(byte)1))&&journal.Keys.All(inverseJournal.ContainsKey);
        var enters=samples.Select(s=>s.EnterMs).Order().ToArray();
        var next=samples.Skip(1).Select(s=>s.NextMs).Order().ToArray();
        var visible=samples.Skip(1).Where(s=>s.InitiallyVisible).Select(s=>s.NextMs).Order().ToArray();
        static double P95(double[] a)=>a.Length==0?double.NaN:a[(int)Math.Ceiling(a.Length*.95)-1];
        bool strict=samples.All(s=>s.Fast)&&visible.Length>0;
        Console.WriteLine($"LARGE_ORDINARY_RESULT diagnostic={diagnostic} roots={LargeOrdinaryRoots} input={samples.Count} held_native=True exact_fifo={admitted.Count} own_receipts={own} row_amount_immediate={exactRows} group_total_immediate={exactImmediateGroups} group_total_before_next={exactNextGroups} final_group_total_pre_ack={heldMoney} local_money_after_timed_ms={localMoneyMs:F1} undo_restored={restored} journal={inverseJournal.Count} first_visible={samples[0].InitiallyVisible} first_enter_ms={samples[0].EnterMs:F1} second_enter_ms={samples[1].EnterMs:F1} first_next_ms={samples[1].NextMs:F1} enter_max_ms={enters[^1]:F1} enter_p95_ms={P95(enters):F1} all_next_max_ms={next[^1]:F1} all_next_p95_ms={P95(next):F1} visible_next_count={visible.Length} visible_next_max_ms={(visible.Length==0?double.NaN:visible[^1]):F1} visible_next_p95_ms={P95(visible):F1} scroll_count={samples.Count(s=>s.ScrollMs>0)} strict={strict} budget_ms={Budget}");
        return strict&&exactRows==NumericQuota&&heldMoney&&restored&&samples[0].InitiallyVisible&&
            (!diagnostic||exactSparse==NumericQuota&&labelDeltas.Count==NumericQuota&&labelDeltas.All(x=>x.Single)&&
                exactNativePrefix==NumericQuota&&exactNativePrefixAll&&captures==NumericQuota&&samples.All(x=>NativeCaptures(x)==1)&&
                exactBeforeProof==NumericQuota&&beforeCaptures==NumericQuota&&beforeMatches==NumericQuota&&
                samples.All(x=>BeforeCaptures(x)==1&&BeforeMatches(x)==1)&&patches==NumericQuota&&samples.All(x=>NativePatches(x)==1)&&
                exactOpeningScope==NumericQuota&&firstScopeRequests>0&&firstDuplicateScopeEntries==0&&suffixScopeEntries>=0&&suffixScopeEntries==expectedSuffixScopeEntries)?0:1;

        Dictionary<Guid,(Guid Session,byte Outcome)> Journal()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var cmd=new SqlCommand("SELECT operation_id,client_session_id,outcome FROM dbo.gmc_write_operations",conn);
            using var reader=cmd.ExecuteReader();var result=new Dictionary<Guid,(Guid,byte)>();
            while(reader.Read())result.Add(reader.GetGuid(0),(reader.GetGuid(1),reader.GetByte(2)));return result;
        }
    }

    private static void LargeNeed(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
