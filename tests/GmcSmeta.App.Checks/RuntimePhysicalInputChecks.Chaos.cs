using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A reproducible, opt-in ordering of the existing physical mixed gestures.
// This campaign observes native inputs; it never replaces the writer or retries.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string ChaosSeedFlag="GMC_INPUT_PHYSICAL_CHAOS_SEED";
    internal static int? ReadChaosSeed()
    {
        string? value=Environment.GetEnvironmentVariable(ChaosSeedFlag);
        if(value is null)return null;
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",
            "GMC_INPUT_PHYSICAL_MIXED",ChaosSeedFlag,"GMC_INPUT_PHYSICAL_NATIVE_PHASES","GMC_INPUT_PHYSICAL_DISPATCHER_PHASES"};
        if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int seed)||seed<=0||
            Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_MIXED")!="1"||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(name)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
            throw new InvalidOperationException("Chaos requires a positive seed, clean physical mixed fixture and no conflicting selectors.");
        return seed;
    }
    // Exact fresh, separate native window diagnostic: no forced scroll and no
    // credit toward the existing broad 30-numeric/whole-tab acceptance.
    private const int ChaosVisibleSeed=28122027,ChaosVisiblePhasesSeed=28122028;
    private static void RequireVisibleChaosFixture(string connection,string nonce,int document,Func<string,object?> state)
    {
        bool phases=Environment.GetEnvironmentVariable(ChaosSeedFlag)==ChaosVisiblePhasesSeed.ToString(CultureInfo.InvariantCulture);
        string db=phases?"GmcSmetaPilot_TxMeasure_20261228NightFinalTwinVisible2":"GmcSmetaPilot_TxMeasure_20261228NightFinalTwinVisible1",
            deployment=phases?"94fb0756cccd4b0aaacfd3a052d56ccf":"646396f5f53a488ba4772c7487becdec";
        var guid=phases?new Guid("b8879e1c-26fc-4b57-8102-c9b62a6e9c2b"):new Guid("f6e853c8-d8d0-4980-9f21-8db4795b2530");
        var epoch=phases?new Guid("95e8b8a7-6d3d-4812-83a8-d7406ef50a34"):new Guid("3a4d08f4-1df7-438f-9b7b-9d80feeb2f31");
        string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        var target=new SqlConnectionStringBuilder(connection);
        if(document!=20066||target.InitialCatalog!=db||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||Env("GMC_COST_DEPLOYMENT")!=deployment||
            phases&&Env("GMC_INPUT_PHYSICAL_NATIVE_PHASES")!="1"||
            !Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var suppliedGuid)||suppliedGuid!=guid||
            !Guid.TryParse(Env("GMC_COST_EPOCH"),out var suppliedEpoch)||suppliedEpoch!=epoch||
            nonce!=deployment||!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||!SqlRuntimeAdmission.Active)
            throw new InvalidOperationException("Exact fresh isolated visible campaign manifest required");
        var native=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(connection,nonce,db,guid,epoch,document:20066,objectId:10016,positions:1248);
        if(native.Journal!=0||state("_scopedCursor") is not SqlWriteFeedCursor floor||!floor.IsSameCompletedCheckpoint(native.Cursor))
            throw new InvalidOperationException("Visible campaign native J0/current checkpoint required; no replay");
    }

    private static List<Slot> VisibleChaosPlan(string tab,DataGrid grid,Dictionary<string,DataGridColumn> columns,
        (long Id,object Row)[] roots,HashSet<long> nullFactRoots,Func<string,object?> state)
    {
        if(state("_scopedEstimateIdentity") is not SqlEstimateIdentityOriginal identity||
            identity.Owner is not {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}||
            identity.Rows.Count!=1248)throw new InvalidOperationException("Visible campaign native owner is not exact");
        var visible=GridViewportOffsets.VisibleItems(grid).ToHashSet(ReferenceEqualityComparer.Instance);
        var eligible=roots.Where(r=>visible.Contains(r.Row)&&nullFactRoots.Contains(r.Id)&&
            identity.Rows.TryGetValue(r.Id,out var own)&&own is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&
            !identity.HasChildren(r.Id)&&!SqlEstimateIdentityOriginal.Summary(own)&&own.Manual.Value is null&&
            !EstimateStatistics.IsWorkName(own.Name.Value as string??"")&&(r.Row switch
            {
                EstimateView.MaterialsRow {HasChildren:false,HasFact:false,Source:{Fact:null,IsAreaSummary:false,Work:false,NativeProcurementId:>0}}=>true,
                EstimateView.SummaryRow {HasKids:false,IsFact:false,IsWork:false}=>true,
                EditableEstimateRow=>true,
                _=>false
            })).OrderBy(r=>grid.Items.IndexOf(r.Row)).ToArray();
        var fields=(tab=="Estimate"?new[]{"price","name","qty","unit","purchase_price","note"}:
            tab=="Materials"?new[]{"price","name","qty","unit","purchase_price","cost_note"}:
            new[]{"price","name","qty","unit","purchase_price"}).Where(columns.ContainsKey).ToArray();
        var result=new List<Slot>();int next=0;
        foreach(var item in eligible)
        {
            for(int offset=0;offset<fields.Length;offset++)
            {
                int index=(next+offset)%fields.Length;string field=fields[index];
                if(ScopedEnterHarness.VisibleCell(grid,item.Row,columns[field]) is not {IsReadOnly:false,IsEnabled:true})continue;
                result.Add(new(result.Count+1,field,item.Id,false));next=(index+1)%fields.Length;break;
            }
        }
        Console.WriteLine($"VISIBLE_ONLY_PLAN {tab} viewport_rows={visible.Count} eligible_independent_null_fact={eligible.Length} planned={result.Count} fields={string.Join("|",result.Select(s=>s.Field).Distinct())} targets={string.Join("|",result.Select(s=>$"{s.Id}:{s.Field}"))} no_forced_scroll=True");
        return result;
    }

    private static bool VisibleChaosResult(string tab,List<Slot> slots,List<Sample> samples,bool settled,bool exactNative)
    {
        var complete=samples.Where(s=>s.Attempted&&s.Ready&&s.Committed&&s.Immediate&&s.Verified&&s.FinancialReceipt).ToArray();
        var input=samples.Where(s=>s.Ready&&s.InitiallyVisible&&double.IsFinite(s.InputMs)).Select(s=>s.InputMs).Order().ToArray();
        var first=samples.Where(s=>s.Ready&&s.InitiallyVisible&&double.IsFinite(s.FirstSymbolMs)).Select(s=>s.FirstSymbolMs).Order().ToArray();
        var enter=samples.Where(s=>s.CommitAttempted&&double.IsFinite(s.EnterMs)).Select(s=>s.EnterMs).Order().ToArray();
        var next=samples.Where(s=>s.Ready&&s.InitiallyVisible&&s.Slot.Index>1&&s.PreviousEnterIndex==s.Slot.Index-1&&double.IsFinite(s.NextMs)).Select(s=>s.NextMs).Order().ToArray();
        double P95(double[] a)=>a.Length==0?double.NaN:a[(int)Math.Ceiling(a.Length*.95)-1];
        double Max(double[] a)=>a.Length==0?double.NaN:a[^1];
        bool noScroll=samples.All(s=>s.ScrollMs==0);
        bool pass=settled&&exactNative&&slots.Count>=2&&samples.Count==slots.Count&&complete.Length==slots.Count&&
            noScroll&&samples.All(s=>s.InitiallyVisible&&s.VisibleAtInput)&&enter.Length==slots.Count&&next.Length==slots.Count-1&&Max(enter)<=Budget&&Max(next)<=Budget;
        Console.WriteLine(FormattableString.Invariant($"VISIBLE_ONLY_RESULT {tab} pass={pass} settled={settled} exact_native={exactNative} planned={slots.Count} committed={complete.Length} refused_or_missing={slots.Count-complete.Length} initially_visible={samples.Count(s=>s.InitiallyVisible)} no_forced_scroll={noScroll} no_scroll_attempts={samples.Count(s=>s.InitiallyVisible&&s.Attempted&&s.ScrollMs==0)} click_first_n={input.Length} click_first_p95_ms={P95(input):F1} first_symbol_p95_ms={P95(first):F1} enter_n={enter.Length} enter_p95_ms={P95(enter):F1} enter_max_ms={Max(enter):F1} next_n={next.Length}/{Math.Max(0,slots.Count-1)} next_p95_ms={P95(next):F1} next_max_ms={Max(next):F1} budget_ms={Budget:F0} broad_acceptance_credit=False"));
        return pass;
    }

    // One deterministic stratification of the existing mixed chaos campaign.
    // These are actual independent native leaf coordinates from the pristine TVINS copy.
    private const int ChaosAnchorSeed=29122026;
    private const long ChaosAnchorA=57339,ChaosAnchorB=68663;

    private static bool ChaosAnchorOriginal(Dictionary<(long Id,string Field),object?> before,
        Dictionary<(long Id,string Field),object?>? previous,object?[][] procurement,Func<string,object?> state)
    {
        if(procurement.Length!=1||Convert.ToInt64(procurement[0][0],CultureInfo.InvariantCulture)!=ChaosAnchorA||
            state("_scopedEstimateIdentity") is not SqlEstimateIdentityOriginal identity||
            !ReferenceEquals(state("_scopedIdentityCursor"),state("_scopedCursor"))||
            identity.Nonce!=state("_scopedReadNonce") as string||
            identity.Owner is not {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,AgreementId:null,BaseContractId:null}||
            identity.Rows.Count!=1248)return false;
        foreach(long id in new[]{ChaosAnchorA,ChaosAnchorB})
        {
            if(NativeFields.Append("catalog_item_id").Any(field=>!before.ContainsKey((id,field)))||
                !identity.Rows.TryGetValue(id,out var row)||row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false}||
                identity.HasChildren(id)||SqlEstimateIdentityOriginal.Summary(row)||row.Manual.Value is not null||
                EstimateStatistics.IsWorkName(row.Name.Value as string??"")||
                row.System!=(id==ChaosAnchorA?32564:32647)||!row.Name.MatchesNative(before[(id,"name")])||
                !row.Unit.MatchesNative(before[(id,"unit")])||!row.Quantity.MatchesNative(before[(id,"qty")])||
                !row.Formulas.MatchesNative(before[(id,"formulas")])||before[(id,"catalog_item_id")] is not {} cat||
                !row.Catalog.MatchesNative(Convert.ToInt64(cat,CultureInfo.InvariantCulture)))return false;
        }
        // Every later tab re-reads current native coordinates and catalog, then
        // compares them with the previous exact terminal, not the pristine label.
        if(previous is not null)return new[]{ChaosAnchorA,ChaosAnchorB}.All(id=>NativeFields.Append("catalog_item_id")
            .All(field=>previous.TryGetValue((id,field),out var value)&&SqlWriteValue.From(value).MatchesNative(before[(id,field)])));
        return SqlWriteValue.From(2d).MatchesNative(before[(ChaosAnchorA,"qty")])&&
            SqlWriteValue.From(152d).MatchesNative(before[(ChaosAnchorA,"price")])&&
            SqlWriteValue.From(52d).MatchesNative(before[(ChaosAnchorA,"purchase_price")])&&
            Convert.ToInt64(before[(ChaosAnchorA,"catalog_item_id")],CultureInfo.InvariantCulture)==226&&
            Equals(before[(ChaosAnchorA,"unit")],"\u0448\u0442")&&
            SqlWriteValue.From(1d).MatchesNative(before[(ChaosAnchorB,"qty")])&&
            SqlWriteValue.From(0d).MatchesNative(before[(ChaosAnchorB,"price")])&&
            SqlWriteValue.From(1000000d).MatchesNative(before[(ChaosAnchorB,"purchase_price")])&&
            Convert.ToInt64(before[(ChaosAnchorB,"catalog_item_id")],CultureInfo.InvariantCulture)==161&&
            Equals(before[(ChaosAnchorB,"unit")],"\u0448\u0442")&&
            Equals(before[(ChaosAnchorB,"name")],"\u0420\u0430\u0441\u0445\u043e\u0434\u043d\u044b\u0435 \u043c\u0430\u0442\u0435\u0440\u0438\u0430\u043b\u044b")&&
            Equals(before[(ChaosAnchorA,"formulas")],"{}")&&Equals(before[(ChaosAnchorB,"formulas")],"{}");
    }

    private static void ObserveChaosAnchorPending(Sample sample,object? burst,EstimateView page,Func<string,object?> state)
    {
        if(burst is null||!ReferenceEquals(burst,state("_scopedCellBurst")))return;
        var accepted=(Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>()
            .SingleOrDefault(e=>Equals(Member(e,"Id"),ChaosAnchorA)&&Equals(Member(e,"Field"),"price"));
        bool reserved=Member(burst,"CompanyRows") is HashSet<long> rows&&rows.Contains(ChaosAnchorA);
        sample.ChaosAnchorPending=(accepted is not null||reserved)&&
            (page.HasUnsettledCacheWrites||state("_scopedWritePending") is true||state("_inputReadback") is not null);
        // Mere pending UI or a different command cannot prove that A is still pre-ACK.
        sample.ChaosAnchorBeforeAck=sample.ChaosAnchorPending&&accepted is not null&&
            Member(accepted,"Completion") is Task {IsCompleted:false}&&Member(accepted,"ConfirmedReceipt") is null;
    }

    private static bool ChaosAnchorTerminal(string connection,string nonce,Sample a,Sample b,
        Dictionary<(long Id,string Field),object?> before,Dictionary<(long Id,string Field),object?> after)
    {
        foreach(var sample in new[]{a,b})
            foreach(string field in NativeFields.Append("catalog_item_id"))
            {
                var key=(sample.Slot.Id,field);
                if(!before.TryGetValue(key,out var old)||!after.TryGetValue(key,out var current))return false;
                if(sample.Committed&&field==sample.Slot.Field)
                {
                    object desired=sample.Slot.Numeric?(object)double.Parse(sample.Input,CultureInfo.InvariantCulture):sample.Input;
                    if(!SqlWriteValue.From(desired).MatchesNative(current))return false;
                }
                else if(sample.Committed&&sample.Slot.Id==ChaosAnchorB&&field=="catalog_item_id")
                {if(!sample.ChaosAnchorCatalogExact)return false;}
                else if(!SqlWriteValue.From(old).MatchesNative(current))return false;
            }
        if(after[(ChaosAnchorB,"catalog_item_id")] is not {} cat||after[(ChaosAnchorB,"name")] is not string name||
            after[(ChaosAnchorB,"unit")] is not string unit)return false;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var cmd=new SqlCommand("SELECT [key] FROM dbo.catalog_items WHERE id=@cat",conn);
        cmd.Parameters.AddWithValue("@cat",Convert.ToInt64(cat,CultureInfo.InvariantCulture));
        return cmd.ExecuteScalar() is string keyValue&&keyValue==Catalog.Key(name,unit);
    }

    private static void Shuffle<T>(IList<T> list,Random rng)
    {
        for(int i=list.Count-1;i>0;i--){int j=rng.Next(i+1);(list[i],list[j])=(list[j],list[i]);}
    }
    private static void ClaimChaos(int document,int seed)
    {
        // Called only after the existing runtime target, lease and mounted owner checks.
        // One campaign per restored target; a failed/unknown write is not replayed.
        var db=Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!);
        var epoch=Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!);
        var dir=Path.Combine(Path.GetTempPath(),"GmcSmeta-physical-chaos-consumed");
        Directory.CreateDirectory(dir);
        using var stream=new FileStream(Path.Combine(dir,$"{db:N}-{epoch:N}-{document}.consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new StreamWriter(stream);writer.Write(seed.ToString(CultureInfo.InvariantCulture));
    }
    private static HashSet<Guid> ChaosJournal(string connection,string nonce,Guid session)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var cmd=new SqlCommand("SELECT operation_id FROM dbo.gmc_write_operations WHERE client_session_id=@session",conn);
        cmd.Parameters.AddWithValue("@session",session);
        using var read=cmd.ExecuteReader();var ids=new HashSet<Guid>();
        while(read.Read())if(!ids.Add(read.GetGuid(0)))throw new InvalidOperationException("Duplicate owned journal identity");
        return ids;
    }
    // The visual HasKids flag only describes a cost subtotal. The SQL reader's
    // immutable complete native component count includes unpriced/outside rows.
    private sealed record ChaosQuantityShape(bool DisplayHasKids,bool IsWork,bool IsFact,int Members,bool SupplierGroup,
        bool NativeComplete,int NativeCount,bool NativeDerivedArea,bool ExactRow,bool SameOwner,bool ProjectionPending,double TitleFrameHeight,double GridHeight);
    private static void ObserveChaosQuantityShape(EstimateView page,EstimateView.SummaryRow row,Sample sample,
        Func<string,object?> state,int document)
    {
        var owner=state("_scopedCursor") as SqlWriteFeedCursor;
        var cursor=state("_scopedSummaryCursor") as SqlWriteFeedCursor;
        var data=state("_costSummaryData") as CostSummaryData;
        var matches=data?.Rows.Where(r=>r.Id==sample.Slot.Id).Take(2).ToArray()??[];
        var native=matches.Length==1?matches[0]:null;
        var components=native?.NativeComponents;
        bool exact=native is not null&&data?.Origin?.ContractId==document&&row.Kind=="pos"&&!row.IsTransport&&
            row.PositionId==sample.Slot.Id&&row.MemberIds is [var member]&&member==sample.Slot.Id&&row.SupplierGroupKey is null&&
            native.SystemId==row.SystemId&&native.Name==row.Name&&native.Unit==row.Unit&&NumberText.QtyText(native.Qty)==row.QtyRaw&&
            native.Kids==row.HasKids&&native.Work==row.IsWork&&native.Fact==row.IsFact;
        bool current=owner is {IsPartial:false}&&cursor is {IsPartial:false}&&ReferenceEquals(state("_scopedSummaryOwner"),owner)&&
            cursor.IsCompletedContinuationOf(owner)&&Equals(state("_summaryRevision"),page.ServerRevision)&&
            state("_detached") is false&&state("_summaryLoading") is false&&state("_summaryBusy") is false&&
            state("_summarySearchDirty") is false&&state("_serverConflict") is false&&Equals(state("_visibleEstimateMode"),"summary")&&Equals(state("_summaryMode"),"kp");
        bool pending=state("_summaryDeferredRows") is not null||
            state("_summaryProjection") is {} projection&&Member(projection,"IsPending") is true||
            state("_summarySearchProjection") is {} search&&Member(search,"IsPending") is true;
        bool derived=owner is {IsPartial:false}&&ReferenceEquals(state("_scopedIdentityCursor"),owner)&&
            state("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal identity&&identity.Nonce==state("_scopedReadNonce") as string&&
            identity.Owner.ContractId==document&&identity.Owner.ProtocolEpoch==owner.ProtocolEpoch&&
            identity.Rows.TryGetValue(sample.Slot.Id,out var identityRow)&&SqlEstimateIdentityOriginal.Summary(identityRow);
        var view=SummaryHeaderView(page);
        var title=view?.FindName("SummaryTitle") as TextBlock;
        sample.ChaosSummaryQuantityShape=new(row.HasKids,row.IsWork,row.IsFact,row.MemberIds.Length,row.SupplierGroupKey is not null,
            components?.Complete==true,components?.Count??-1,derived,exact,current,pending,
            (title?.Parent as Grid)?.ActualHeight??double.NaN,view?.SummaryGrid.ActualHeight??double.NaN);
        if(!exact||!current||pending||components is not {Complete:true}||row.IsWork||row.IsFact)return;
        sample.ChaosComposedQuantity=components.Value.Count>0;
        sample.ChaosSimpleQuantity=components.Value.Count==0&&!derived;
    }

    // Observe the actual existing WPF surfaces immediately after the physical
    // first symbol. No BeginEdit, artificial status, extra dispatcher pass, or retry.
    private sealed class ChaosRefusal
    {
        internal string Status="",Hint="";
        internal bool StatusVisible,HintShown,HintTargetCurrent,HintVisible,HintClosed,GeometryStable;
        internal double HintWidth,HintHeight,TitleFrameHeight,GridHeight;
    }
    private static EstimateSummaryPanel? SummaryHeaderView(EstimateView page)=>
        (page.FindName("SummaryPanel") as Border)?.Child as EstimateSummaryPanel;
    private static bool SummaryQuantityHintDisplayed(EstimateView page)=>
        SummaryHeaderView(page)?.FindName("SummaryQuantityRefusal") is TextBlock {Visibility:Visibility.Visible};
    private static bool SummaryQuantityTitleRestored(EstimateView page)=>SummaryHeaderView(page) is {} view&&
        view.FindName("SummaryTitle") is TextBlock {Visibility:Visibility.Visible}&&
        view.FindName("SummaryQuantityRefusal") is TextBlock {Visibility:Visibility.Collapsed,Text:""};
    private static ChaosRefusal ObserveChaosRefusal(EstimateView page,DataGridCell cell,Sample sample)
    {
        var status=Window.GetWindow(page)?.FindName("StatusText") as TextBlock;
        var observed=new ChaosRefusal{Status=status?.Text??"",StatusVisible=status?.IsVisible==true};
        if(SummaryHeaderView(page) is not {} view || view.FindName("SummaryQuantityRefusal") is not TextBlock hint ||
            view.FindName("SummaryTitle") is not TextBlock title || hint.Visibility!=Visibility.Visible)return observed;
        observed.Hint=hint.Text;
        observed.HintShown=title.Visibility==Visibility.Hidden;
        observed.HintTargetCurrent=ReferenceEquals(view.SummaryGrid.CurrentCell.Item,cell.DataContext)&&
            ReferenceEquals(view.SummaryGrid.CurrentCell.Column,cell.Column);
        void ActualVisible()
        {
            if(!observed.HintTargetCurrent||!hint.IsVisible||hint.ActualWidth<=0||hint.ActualHeight<=0||
                title.Visibility!=Visibility.Hidden||PresentationSource.FromVisual(hint) is null)return;
            observed.HintVisible=true;
            observed.HintWidth=hint.ActualWidth;observed.HintHeight=hint.ActualHeight;
            observed.TitleFrameHeight=(title.Parent as Grid)?.ActualHeight??double.NaN;
            observed.GridHeight=view.SummaryGrid.ActualHeight;
            if(sample.ChaosSummaryQuantityShape is {} prior)
                observed.GeometryStable=observed.HintHeight<=34.01&&Math.Abs(observed.TitleFrameHeight-prior.TitleFrameHeight)<0.01&&
                    Math.Abs(observed.GridHeight-prior.GridHeight)<0.01;
        }
        void Layout(object? sender,EventArgs e){ActualVisible();if(observed.HintVisible)hint.LayoutUpdated-=Layout;}
        void Changed(object sender,DependencyPropertyChangedEventArgs e)
        {
            if(hint.Visibility!=Visibility.Collapsed)return;
            observed.HintClosed=title.Visibility==Visibility.Visible;
            hint.IsVisibleChanged-=Changed;hint.LayoutUpdated-=Layout;
        }
        ActualVisible();
        if(!observed.HintVisible)hint.LayoutUpdated+=Layout;
        hint.IsVisibleChanged+=Changed;
        return observed;
    }
    private const string ComposedQuantityReason="Количество составной позиции в Сводной пока нельзя изменить: требуется проверка дочерних строк.";
    private const string DerivedAreaQuantityReason="Площадь м² рассчитывается автоматически. В Смете раскройте строку стрелкой и измените количество или м² за ед. вложенных позиций.";
    // Only read the same WPF objects and the existing owned draft state.
    // UNKNOWN is not a denied native guard and never earns acceptance credit.
    private static bool? ChaosWaitingDraft(DataGrid grid)
    {
        try
        {
            var slot=typeof(EstimateView).GetField("WaitingTextProperty",
                System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)?.GetValue(null) as DependencyProperty;
            return slot is null?null:grid.GetValue(slot) is not null;
        }
        catch(Exception){return null;}
    }
    private static string EvidenceFlag(bool? value)=>value is null?"UNKNOWN":value.Value?"true":"false";
    private static string CaptureChaosEditorEvidence(string tab,EstimateView page,DataGrid grid,DataGridCell cell,DataGridColumn column,
        Sample sample,int beginningCount,bool? canceled,bool handled,bool current,bool sameSource,TextBox? editor,bool firstMatches,
        Func<string,object?> state)
    {
        try
        {
            var burst=state("_scopedCellBurst");var queue=state("_scopedQueue") as ContractCellSaveQueue;
            bool? FieldBool(string name)=>state(name) as bool?;
            bool? BurstFlag(string name)=>burst is null?null:Member(burst,name) as bool?;
            Func<bool?,string> f=EvidenceFlag;
            return FormattableString.Invariant($"PHYSICAL_EDITOR_EVIDENCE {tab} index={sample.Slot.Index} row={sample.Slot.Id} field={sample.Slot.Field} pre_clean_click={f(sample.ClickClean)} first_handled={f(handled)} beginning_count={beginningCount} beginning_canceled={f(canceled)} same_current={f(current)} same_source={f(sameSource)} grid_focus={f(grid.IsKeyboardFocusWithin)} cell_focus={f(cell.IsKeyboardFocusWithin)} cell_editing={f(cell.IsEditing)} grid_enabled={f(grid.IsEnabled)} grid_readonly={f(grid.IsReadOnly)} cell_enabled={f(cell.IsEnabled)} cell_readonly={f(cell.IsReadOnly)} column_readonly={f(column.IsReadOnly)} editor_present={f(editor is not null)} editor_visible={f(editor?.IsVisible)} editor_enabled={f(editor?.IsEnabled)} editor_focus={f(editor?.IsKeyboardFocusWithin)} editor_readonly={f(editor?.IsReadOnly)} editor_first_matches={f(editor is null?null:firstMatches)} waiting_draft={f(ChaosWaitingDraft(grid))} scoped_pending={f(FieldBool("_scopedWritePending"))} awaiting_readback={f(FieldBool("_saveAwaitingReadback"))} refreshing={f(FieldBool("_refreshing"))} input_readback={f(state("_inputReadback") is not null)} burst_present={f(burst is not null)} addressed_lane={f(BurstFlag("AddressedPurchaseLane"))} financial_root_basis={f(burst is null?null:Member(burst,"FinancialRootBasis") is not null)} queue_pending={queue?.PendingCount.ToString(CultureInfo.InvariantCulture)??"UNKNOWN"} queue_blocked={f(queue?.Blocked)} queue_failed={f(queue is null?null:queue.FirstFailure is not null)} recovery={f(page.HasCellRecovery)} materials_editor={f(state("_scopedMaterialsEditor") is not null)} summary_editor={f(state("_scopedSummaryInlineEdit") is not null)} addressed_materials={f(state("_addressedMaterialsPurchase") is not null)} addressed_summary={f(state("_addressedSummaryPurchase") is not null)}");
        }
        catch(Exception error){return $"PHYSICAL_EDITOR_EVIDENCE {tab} index={sample.Slot.Index} observation_error={error.GetType().Name}";}
    }

    internal static void ChaosShutdownEvidence(EstimateView page,Application? app,string phase)
    {
        try
        {
            var queue=Member(page,"_scopedQueue") as ContractCellSaveQueue;
            var windows=app?.Windows.Cast<Window>().ToArray();
            Func<bool?,string> f=EvidenceFlag;
            Console.WriteLine(FormattableString.Invariant($"FORGE_PHYSICAL_SHUTDOWN phase={phase} recovery={f(page.HasCellRecovery)} close_barrier={f(Member(page,"HasScopedCloseBarrier") as bool?)} scoped_pending={f(Member(page,"_scopedWritePending") as bool?)} awaiting_readback={f(Member(page,"_saveAwaitingReadback") as bool?)} queue_pending={queue?.PendingCount.ToString(CultureInfo.InvariantCulture)??"UNKNOWN"} queue_blocked={f(queue?.Blocked)} unresolved={f(Member(page,"_scopedUnresolved") is not null)} save_error={f(Member(page,"_saveError") is not null)} conflict={f(Member(page,"_serverConflict") as bool?)} windows={windows?.Length.ToString(CultureInfo.InvariantCulture)??"UNKNOWN"} visible_windows={windows?.Count(w=>w.IsVisible).ToString(CultureInfo.InvariantCulture)??"UNKNOWN"} active_windows={windows?.Count(w=>w.IsActive).ToString(CultureInfo.InvariantCulture)??"UNKNOWN"} window_types={(windows is null?"UNKNOWN":string.Join(",",windows.Select(w=>w.GetType().Name)))}"));
        }
        catch(Exception error){Console.WriteLine($"FORGE_PHYSICAL_SHUTDOWN phase={phase} observation_error={error.GetType().Name}");}
    }
    internal static void RequestChaosTraceDrain()
    {
        // After the logical diagnostic campaign ends, stop the opt-in writer.
        // Never block the UI/close path on I/O; task completion alone is not
        // a proof that a CSV is complete, independently validate its contents.
        try
        {
            if(StartupTrace.LiveInputDirectory is null)
            {Console.WriteLine("FORGE_PHYSICAL_TRACE_DRAIN requested=false reason=no_live_writer");return;}
            Console.WriteLine($"FORGE_PHYSICAL_TRACE_DRAIN requested=true writer_failed_before={EvidenceFlag(StartupTrace.LiveInputFailed)}");
            var started=Stopwatch.GetTimestamp();
            var drain=StartupTrace.DisableLiveInput();
            _=drain.ContinueWith(t=>
            {
                try{Console.WriteLine(FormattableString.Invariant($"FORGE_PHYSICAL_TRACE_DRAIN completed_task={t.Status} elapsed_ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F3} trace_validity=UNKNOWN"));}
                catch(Exception){}
            },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
        }
        catch(Exception error){Console.WriteLine("FORGE_PHYSICAL_TRACE_DRAIN observation_error="+error.GetType().Name);}
    }

    private static bool ChaosDenialEvidence(string tab,int document,int seed,List<Sample> samples,
        Dictionary<(long Id,string Field),object?> before,Dictionary<(long Id,string Field),object?> after)
    {
        foreach(var sample in samples.Where(s=>s.ChaosSummaryQuantityShape is not null))
        {
            var shape=sample.ChaosSummaryQuantityShape!;
            Console.WriteLine($"CHAOS_QTY_NATIVE_SHAPE {tab} index={sample.Slot.Index} row={sample.Slot.Id} display_has_kids={shape.DisplayHasKids} is_work={shape.IsWork} is_fact={shape.IsFact} members={shape.Members} supplier_group={shape.SupplierGroup} native_complete={shape.NativeComplete} native_count={shape.NativeCount} native_derived_area={shape.NativeDerivedArea} exact_row={shape.ExactRow} same_owner={shape.SameOwner} projection_pending={shape.ProjectionPending}");
        }
        foreach(var sample in samples.Where(s=>s.ChaosEditorRefusal is not null))
        {
            var refusal=sample.ChaosEditorRefusal!;
            Console.WriteLine($"CHAOS_EDITOR_REFUSAL {tab} index={sample.Slot.Index} row={sample.Slot.Id} field={sample.Slot.Field} composed={sample.ChaosComposedQuantity} status_visible={refusal.StatusVisible} status_text={System.Text.Json.JsonSerializer.Serialize(refusal.Status)} hint_surface=summary_title hint_shown={refusal.HintShown} hint_target_current={refusal.HintTargetCurrent} hint_visible={refusal.HintVisible} hint_closed={refusal.HintClosed} geometry_stable={refusal.GeometryStable} hint_width={refusal.HintWidth:F1} hint_height={refusal.HintHeight:F1} title_height={refusal.TitleFrameHeight:F1} grid_height={refusal.GridHeight:F1} hint_text={System.Text.Json.JsonSerializer.Serialize(refusal.Hint)}");
        }
        if(tab!="Summary"||document!=20066||seed!=27122026)return true;
        bool pass=true;int checkedRows=0;
        foreach(var sample in samples.Where(s=>s.Slot.Field=="qty"&&s.Slot.Id is 58137 or 58142))
        {
            bool eligible=sample.ChaosComposedQuantity&&sample.Attempted&&sample.ClickClean&&sample.VisibleAtInput;
            if(!eligible)
            {Console.WriteLine($"CHAOS_FAMILY_REFUSAL row={sample.Slot.Id} checked=False reason=actual_composed_or_clean_gesture_not_proved");continue;}
            checkedRows++;
            bool native=NativeFields.All(field=>before.TryGetValue((sample.Slot.Id,field),out var a)&&
                after.TryGetValue((sample.Slot.Id,field),out var b)&&SameNative(a,b));
            bool derived=sample.ChaosSummaryQuantityShape?.NativeDerivedArea==true;
            string expectedReason=derived?DerivedAreaQuantityReason:ComposedQuantityReason;
            bool explained=sample.ChaosEditorRefusal is {} refusal&&refusal.Status==expectedReason&&
                refusal.Hint==expectedReason&&refusal.HintShown&&refusal.HintTargetCurrent&&refusal.HintVisible&&refusal.GeometryStable;
            // Deliberately remains a denied edit, not an accepted entry. The
            // final one may still own focus until the next real tab navigation.
            bool denied=!sample.Ready&&!sample.CommitAttempted&&sample.CommitEvents==0&&!sample.Committed;
            bool displaced=samples.Any(s=>s.Slot.Index>sample.Slot.Index&&s.ClickClean);
            bool closed=!displaced||sample.ChaosEditorRefusal?.HintClosed==true;
            bool verified=denied&&native&&sample.ChaosDeniedNoOwnReceipt&&explained&&closed;
            Console.WriteLine($"CHAOS_FAMILY_REFUSAL row={sample.Slot.Id} checked=True derived_area={derived} denied={denied} native_all_fields_unchanged={native} no_own_receipt={sample.ChaosDeniedNoOwnReceipt} explained_visible={explained} subsequent_displacement={displaced} hint_closed_on_displacement={closed} pass={verified}");
            pass&=verified;
        }
        var simple=samples.Where(s=>s.ChaosSimpleQuantity).ToArray();
        bool ordinary=simple.Length>0&&simple.All(s=>s.Ready&&s.Committed&&s.Verified&&s.FinancialReceipt&&!s.ChaosSimpleQuantityHasHint&&s.ChaosEditorRefusal is null);
        Console.WriteLine($"CHAOS_FAMILY_REFUSAL_SUMMARY checked={checkedRows} ordinary_qty={simple.Length} ordinary_accepted={simple.Count(s=>s.Committed)} ordinary_exact={ordinary} pass={pass&&ordinary}");
        return pass&&ordinary;
        static bool SameNative(object? a,object? b)=>a is double d?b is double e&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(e):Equals(a,b);
    }

    private static bool ChaosReceipts(string tab,List<Sample> samples,string connection,string nonce,
        Guid session,HashSet<Guid> journalBefore,HashSet<object> bursts,Func<string,object?> state,
        Dictionary<(long Id,string Field),object?>? anchorBefore=null,Dictionary<(long Id,string Field),object?>? anchorAfter=null)
    {
        var after=ChaosJournal(connection,nonce,session);after.ExceptWith(journalBefore);
        var own=new Dictionary<Guid,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>();
        var used=new HashSet<Guid>();bool exact=true;
        int historyCount=0;
        if(state("_scopedUndo") is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> history)
            foreach(var step in history.Where(x=>after.Contains(x.Command.Intent.OperationId)))
            {
                historyCount++;
                exact&=own.TryAdd(step.Command.Intent.OperationId,step);
            }
        // Undo is intentionally bounded to a contiguous suffix (30 ordinary
        // steps). Do not reconstruct evicted intents from journal values. Retain
        // the actual accepted FIFO and require its exact terminal own receipt.
        foreach(var burst in bursts)
        {
            var accepted=(System.Collections.IEnumerable)(Member(burst,"Accepted")??
                throw new InvalidOperationException("Lost chaos FIFO entries"));
            foreach(var entry in accepted.Cast<object>())
            {
                if(Member(entry,"Command") is not SqlWritePreparedCommand command){exact=false;continue;}
                var id=command.Intent.OperationId;
                if(!after.Contains(id))continue;
                if(Member(entry,"ConfirmedReceipt") is not SqlWriteReceipt confirmed||
                    Member(entry,"Completion") is not Task<ContractCellSaveQueue.Receipt> {IsCompletedSuccessfully:true} task||
                    task.Result.ScopedResult is not {} result||!SqlWriteReceipt.IsConfirmed(session,command.Intent,result)||
                    !ReferenceEquals(confirmed,result.Receipt))
                {exact=false;continue;}
                if(own.TryGetValue(id,out var existing))
                    exact&=ReferenceEquals(existing.Command,command)&&ReferenceEquals(existing.Result.Receipt,confirmed);
                else own.Add(id,(command,result));
            }
        }
        Console.WriteLine($"CHAOS_RECEIPT_EVIDENCE {tab} undo_suffix={historyCount} retained_fifo={own.Count-historyCount}");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        foreach(var sample in samples.Where(s=>s.Committed))
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,sample.Slot.Id,sample.Slot.Field);
            object desired=sample.Slot.Numeric?(object)double.Parse(sample.Input,CultureInfo.InvariantCulture):sample.Input;
            var matches=own.Values.Where(x=>x.Command.Intent.Changes.Any(c=>c.Target==target&&c.Expected.MatchesNative(sample.NativeBefore)&&
                c.Desired.MatchesNative(desired))).Take(2).ToArray();
            bool acknowledged=matches.Length==1;
            if(acknowledged)
            {
                var step=matches[0];var intent=step.Command.Intent;
                acknowledged=used.Add(intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,intent,step.Result)&&
                    step.Result.Receipt!.Changes.Count(c=>c.Target==target&&c.Before.MatchesNative(sample.NativeBefore)&&
                        c.After.MatchesNative(desired))==1;
                if(acknowledged)
                {
                    RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,intent,step.Result);
                    // The generated catalog/identity artifact belongs to this same
                    // exact receipt. Do not equate an omitted payload to empty bytes.
                    using var artifact=new SqlCommand("SELECT generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id AND client_session_id=@session",conn);
                    artifact.Parameters.AddWithValue("@id",intent.OperationId);
                    artifact.Parameters.AddWithValue("@session",session);
                    var stored=artifact.ExecuteScalar();var payload=step.Result.Receipt!.GeneratedIdentity;
                    acknowledged=payload is null?stored is DBNull:stored is byte[] bytes&&bytes.SequenceEqual(payload);
                    // The native identity adapter's authenticated generated proof
                    // describes catalog links, not arbitrary fields of catalog rows.
                    var catalogDelta=acknowledged&&sample.Slot.Field is ("name" or "unit")&&
                        step.Command.Adapter is SqlEstimateIdentityCommand text&&payload is not null
                        ?text.DecodeProof(payload,new SqlWriteGeneratedIds.RequestIdentity(intent)):null;
                    if(anchorBefore is not null&&anchorAfter is not null&&sample.Slot.Id==ChaosAnchorB)
                    {
                        if(catalogDelta is {} delta)
                        {
                            sample.ChaosAnchorCatalogExact=delta.Keys.SequenceEqual([ChaosAnchorB])&&
                                delta[ChaosAnchorB].Before==Convert.ToInt64(anchorBefore[(ChaosAnchorB,"catalog_item_id")],CultureInfo.InvariantCulture)&&
                                delta[ChaosAnchorB].After is >0&&
                                delta[ChaosAnchorB].After==Convert.ToInt64(anchorAfter[(ChaosAnchorB,"catalog_item_id")],CultureInfo.InvariantCulture);
                        }
                        acknowledged&=sample.ChaosAnchorCatalogExact;
                    }
                    if(acknowledged)
                    {
                        // This detached evidence binds the actual accepted slot to
                        // its already verified native journal row. No SQL or scalar
                        // text is printed; the independent postflight can compare
                        // the immutable receipt and generated artifact by digest.
                        var receipt=step.Result.Receipt!;
                        var receiptSha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(SqlWriteReceiptCodec.Encode(receipt)));
                        var generatedSha=payload is null?"NULL":Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
                        // A decoded catalog link is not permission to change an
                        // existing catalog row or a whole formula JSON document.
                        var targets=string.Join(",",receipt.Changes.Select(c=>FormattableString.Invariant($"{c.Target.Entity}:{c.Target.Id}:{c.Target.Field}")));
                        string CatalogId(long? id)=>id?.ToString(CultureInfo.InvariantCulture)??"NULL";
                        var catalogs=catalogDelta is null?"UNKNOWN":string.Join(",",catalogDelta.OrderBy(p=>p.Key).Select(p=>
                            FormattableString.Invariant($"{p.Key}:{CatalogId(p.Value.Before)}:{CatalogId(p.Value.After)}")));
                        Console.WriteLine(FormattableString.Invariant($"CHAOS_RECEIPT_BINDING {tab} index={sample.Slot.Index} row={sample.Slot.Id} field={sample.Slot.Field} operation={intent.OperationId:N} session={session:N} request_sha256={intent.RequestFingerprint} receipt_sha256={receiptSha} generated_sha256={generatedSha} targets={targets} catalog_delta={catalogs}"));
                    }
                }
            }
            sample.FinancialReceipt=acknowledged;
            exact&=acknowledged;
            Console.WriteLine($"CHAOS_RECEIPT {tab} index={sample.Slot.Index} row={sample.Slot.Id} field={sample.Slot.Field} exact={acknowledged}");
        }
        foreach(var denied in samples.Where(s=>!s.Committed&&s.ChaosComposedQuantity))
            denied.ChaosDeniedNoOwnReceipt=!own.Values.Any(x=>x.Command.Intent.Changes.Any(c=>
                c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==denied.Slot.Id));
        exact&=used.SetEquals(after)&&own.Count==after.Count&&after.Count==samples.Count(s=>s.Committed);
        Console.WriteLine($"CHAOS_RECEIPTS {tab} committed={samples.Count(s=>s.Committed)} journal_delta={after.Count} matched={used.Count} exact={exact}");
        return exact;
    }
    private static bool ChaosVisitTotals(EstimateView page,string connection,string nonce,Guid session,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState,out bool safe)
    {
        safe=false;
        if(unsafeState())return false;
        var journal=ChaosJournal(connection,nonce,session);
        var floor=state("_scopedCursor") as SqlWriteFeedCursor;var revision=page.ServerRevision;
        var sw=Stopwatch.StartNew();
        if(page.FindName("TotalsModeTab") is not RadioButton {IsEnabled:true,IsVisible:true} tab)
        {Console.WriteLine("CHAOS_TOTALS ready=False reason=actual_tab_unavailable");safe=idle()&&!unsafeState();return false;}
        tab.IsChecked=true;
        try{Program.PumpUntil(()=>unsafeState()||idle()&&state("_totalsLoading") is false&&
            state("_costTotalsData") is CostTotalsData&&Equals(state("_totalsRevision"),revision),"chaos actual Totals");}
        catch(TimeoutException){Console.WriteLine($"CHAOS_TOTALS ready=False timeout=True ms={sw.Elapsed.TotalMilliseconds:F1}");return false;}
        page.UpdateLayout();
        var view=(EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
        var lines=view.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Where(r=>r.Kind=="line").ToArray();
        var actual=state("_costTotalsData") as CostTotalsData;
        var read=state("_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
        bool rendered=view.TotalsGrid.IsVisible&&actual is not null&&lines.Length==actual.Lines.Count&&lines.Length>0&&
            lines.Zip(actual.Lines).All(x=>x.First.Key==x.Second.Key&&x.First.CostText==TotalsDisplayPolicy.MoneyText(x.Second.Cost)&&
                x.First.SellText==TotalsDisplayPolicy.SellText(x.Second.Sell));
        bool same=floor is {IsPartial:false}&&read is not null&&read.Cursor.IsSameCompletedCheckpoint(floor)&&page.ServerRevision==revision;
        bool noWrite=journal.SetEquals(ChaosJournal(connection,nonce,session));
        Console.WriteLine($"CHAOS_TOTALS ready={idle()} ms={sw.Elapsed.TotalMilliseconds:F1} lines={lines.Length} display_exact={rendered} same_checkpoint={same} no_own_write={noWrite} read_only_visit=True");
        safe=same&&noWrite&&idle()&&!unsafeState();
        return rendered&&safe;
    }
}
