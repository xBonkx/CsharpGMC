using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The everyday search + note editor in the actual large supplied KP.
// No writer/guard substitutes. Search owner, first key, Esc, native
// note, latest query, actual own toolbar Undo and raw graph are independent.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaSearchNoteFlag="GMC_INPUT_FINALQA_SEARCH_NOTE";
    private const string SearchDatabase="GmcSmetaPilot_Test_Dot_FinalQA_ContextSearch_20261227A";
    private static readonly Guid SearchGuid=new("0bc54e50-b8c6-4c64-bdb9-4db47e9087e5");
    private static readonly Guid SearchEpoch=new("6186cfac-800c-4bed-9b2e-b838148915d5");
    private const string SearchDeployment="1935ea1e2daa44c089a06c68d7d8e441";
    private const string SearchEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-context-search-note-A";

    private static int RunFinalQaSearchNote(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaSearchNoteFlag};
        void Need(bool condition,string why)
        {
            if(!condition)throw new InvalidOperationException("FINALQA_SEARCH_NOTE "+why);
        }
        Need(Env(FinalQaSearchNoteFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==13&&Env("GMC_COST_DOCUMENT")=="13"&&Env("GMC_COST_DEPLOYMENT")==SearchDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==SearchGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==SearchEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==SearchDatabase&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact_fresh_fixture");
        object? State(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(stack)!).ToArray();
        FinalQaLinkedNative Read((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? own=null)=>
            ReadFinalQaLinkedNative(connection,nonce,own,expectedEpoch:SearchEpoch);
        bool Exact(FinalQaLinkedNative actual,SqlLinkedFinancialGraph.Snapshot expected,int journal)=>
            actual.Journal==journal&&actual.Applied==journal&&actual.Unique==journal&&SqlLinkedFinancialGraph.Same(actual.Original.Graph,expected);
        void WaitFor(Func<bool> done,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||done()||clock.Elapsed>=TimeSpan.FromSeconds(25),name);
            Need(!Unsafe()&&done(),name+" timeout/guard");
        }
        WaitFor(Idle,"authoritative_opening");
        var doc=State("_estimate") as EstimateDocument;
        var basis=State("_scopedEstimateFinancial");
        var original=Member(basis!,"Original") as SqlFinancialGraphOriginal;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        var cells=State("_scopedCells");
        var notes=Member(cells!,"Notes") as IReadOnlyDictionary<long,SqlNoteWriteBaseline>;
        var opening=Read();
        Need(doc is {ContractId:13,Locked:false,MoneyFromStages:true}&&doc.Rows.Count>=2500&&
            original is not null&&identity is not null&&notes is not null&&floor is not null&&session!=Guid.Empty&&
            floor.IsSameCompletedCheckpoint(opening.Cursor)&&identity.Owner==original.Identity&&original.Identity==opening.Original.Identity&&
            identity.Nonce==nonce&&ReferenceEquals(floor,State("_scopedIdentityCursor"))&&
            Exact(opening,original.Graph,0)&&History().Length==0&&Equals(State("_visibleEstimateMode"),"estimate"),"mounted_owner");
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var search=(TextBox)page.FindName("EstimateSearch");
        var col=grid.Columns.Single(c=>c.SortMemberPath=="note"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var ready=typeof(EstimateView).GetMethod("CanEditScopedCell",BindingFlags.Instance|BindingFlags.NonPublic)!;
        long[] LeafIds()=>grid.Items.OfType<EditableEstimateRow>().Where(r=>PhysicalId(r)>0).Select(PhysicalId).ToArray();
        var initial=LeafIds();
        Need(search.Text.Length==0&&search.IsLoaded&&search.IsVisible&&search.IsEnabled&&initial.Length>1,"real_plain_search_mount");
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==id);
        var choices=new List<(long Id,string Query)>();
        foreach(var row in grid.Items.OfType<EditableEstimateRow>().Where(r=>PhysicalId(r)>0))
        {
            if(choices.Count>=2)break;
            if(identity!.HasChildren(row.Id)||!notes!.TryGetValue(row.Id,out var note)||note.OriginalNote.Value is not (null or string)||
                (note.OriginalNote.Value as string??"")!=row.Note||ready.Invoke(page,[row,"note"]) is not true||
                string.IsNullOrWhiteSpace(row.Name)||row.Name.Length>300)continue;
            var terms=GridSearchQuery.Words(row.Name);
            // Independent conjunction, no production search index/structure as
            // the oracle: a unique leaf name (no matching ancestor/descendant).
            if(doc!.Rows.Count(r=>terms.All(w=>r.Name.Contains(w,StringComparison.OrdinalIgnoreCase)))!=1)continue;
            choices.Add((row.Id,row.Name));
        }
        Need(choices.Count==2,"two_actual_distinct_unique_note_candidates");
        var a=choices[0];var b=choices[1];
        var before=ReadNative(connection,nonce,document,[a.Id,b.Id],includeNotes:true,includeCatalog:true);
        Need(notes![a.Id].OriginalNote.MatchesNative(before[(a.Id,"note")])&&
            notes[b.Id].OriginalNote.MatchesNative(before[(b.Id,"note")]),"actual_native_text_preimage");
        Console.WriteLine($"FINALQA_SEARCH_CANDIDATES a={a.Id} b={b.Id} rows={doc!.Rows.Count} initial_leaves={initial.Length}");
        bool SearchSettled()=>State("_searchPending") is false;
        bool Only(long id)=>SearchSettled()&&LeafIds().SequenceEqual(new[]{id});
        void TypeQuery(string q)
        {
            Need(search.IsLoaded&&search.IsVisible&&search.IsEnabled&&search.Focus(),"search_actual_focus");
            search.SelectAll();
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,search,q));
            Need(search.Text==q,"search_actual_text_composition");
        }
        IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);yield return child;
                foreach(var nested in Descendants(child))yield return nested;
            }
        }
        void ClearQuery()
        {
            page.UpdateLayout();
            var clear=Descendants(search).OfType<Button>().Single(c=>ReferenceEquals(GridSearchChrome.GetClearTarget(c),search)&&c.IsEnabled&&c.IsVisible);
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Need(search.Text.Length==0&&search.IsKeyboardFocusWithin,"actual_clear_chrome");
        }
        var absent="QA-missing-"+Guid.NewGuid().ToString("N");
        var timer=Stopwatch.StartNew();TypeQuery(absent);
        WaitFor(()=>SearchSettled()&&LeafIds().Length==0,"actual_no_match");
        Console.WriteLine($"FINALQA_SEARCH_EMPTY ms={timer.Elapsed.TotalMilliseconds:F2}");
        timer.Restart();TypeQuery(a.Query);TypeQuery(absent);TypeQuery(b.Query);
        WaitFor(()=>Only(b.Id),"latest_query_B_not_stale_A");
        Console.WriteLine($"FINALQA_SEARCH_LATEST ms={timer.Elapsed.TotalMilliseconds:F2} leaf={b.Id}");
        timer.Restart();ClearQuery();
        WaitFor(()=>SearchSettled()&&LeafIds().SequenceEqual(initial),"clear_original_order");
        Console.WriteLine($"FINALQA_SEARCH_CLEAR ms={timer.Elapsed.TotalMilliseconds:F2}");
        TypeQuery(a.Query);
        WaitFor(()=>Only(a.Id),"filter_A");
        timer.Restart();((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        WaitFor(()=>Equals(State("_visibleEstimateMode"),"materials")&&((FrameworkElement)page.FindName("MaterialsPanel")).IsVisible,"actual_materials_tab");
        var firstTab=timer.Elapsed.TotalMilliseconds;
        timer.Restart();((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        WaitFor(()=>Equals(State("_visibleEstimateMode"),"estimate")&&Idle()&&Only(a.Id),"return_same_query_owner");
        Console.WriteLine($"FINALQA_SEARCH_RETURN materials_visible_ms={firstTab:F2} parent_ready_ms={timer.Elapsed.TotalMilliseconds:F2} same_query={search.Text==a.Query}");
        Need(search.Text==a.Query&&Exact(Read(),opening.Original.Graph,0)&&History().Length==0,"search_and_tab_zero_DML");
        // Even a defective Escape could accidentally commit; consume the
        // fixture BEFORE this first edit gesture, not only before real Enter.
        Directory.CreateDirectory(SearchEvidence);
        using(var consumed=new FileStream(Path.Combine(SearchEvidence,SearchGuid.ToString("N")+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D}");writer.Flush();consumed.Flush(true);}
        var shown=Row(a.Id);
        grid.ScrollIntoView(shown,col);grid.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(grid,shown,col);
        Need(cell is not null,"filtered_actual_cell");
        int draftCommits=0;
        void ObserveDraft(object? _,DataGridCellEditEndingEventArgs e)
        {if(ReferenceEquals(e.Row.Item,shown)&&e.EditAction==DataGridEditAction.Commit)draftCommits++;}
        grid.CellEditEnding+=ObserveDraft;
        bool draftReady=false;
        try
        {
            timer.Restart();GridEditingChecks.Click(cell!,1);
            var first=GridEditingChecks.TypeAtCell(cell!,"Q");
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            draftReady=first.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text=="Q";
            Need(draftReady,"filtered_note_first_key");
            var firstKeyMs=timer.Elapsed.TotalMilliseconds;
            var pres=PresentationSource.FromVisual(editor!)??throw new InvalidOperationException("No mounted editor source");
            var esc=new KeyEventArgs(Keyboard.PrimaryDevice,pres,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            editor!.RaiseEvent(esc);
            if(!esc.Handled){esc.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(esc);}
            // The cell must actually end with Escape, and the next normal
            // search click (not a test-only row commit) may retire WPF's idle
            // row transaction. Verify no CellEditEnding.Commit throughout.
            Need(GridEditInteraction.EditingCellContent(grid) is null,"escape_never_discard_other_editor");
            bool pendingAfterEscape=GridEditInteraction.HasPendingEdit(grid);
            TypeQuery(b.Query);
            WaitFor(()=>Only(b.Id)&&!GridEditInteraction.HasPendingEdit(grid)&&Idle(),"native_escape_draft_then_real_search");
            Console.WriteLine($"FINALQA_SEARCH_DRAFT first_key_ms={firstKeyMs:F2} escape_commits={draftCommits} pending_after_escape={pendingAfterEscape} pending_after_real_search={GridEditInteraction.HasPendingEdit(grid)} row_restored={shown.Note==(before[(a.Id,"note")] as string??"")}");
        }
        finally{grid.CellEditEnding-=ObserveDraft;}
        var afterDraft=ReadNative(connection,nonce,document,[a.Id,b.Id],includeNotes:true,includeCatalog:true);
        Need(draftReady&&draftCommits==0&&shown.Note==(before[(a.Id,"note")] as string??"")&&History().Length==0&&
            Exact(Read(),opening.Original.Graph,0)&&before.Count==afterDraft.Count&&
            before.All(p=>afterDraft.TryGetValue(p.Key,out var value)&&Equals(p.Value,value)),
            "escape_zero_native_write");
        // Re-select the still-authentic A from the current real search view.
        TypeQuery(a.Query);WaitFor(()=>Only(a.Id),"filter_A_after_discard");
        var currentNotes=Member(State("_scopedCells")!,"Notes") as IReadOnlyDictionary<long,SqlNoteWriteBaseline>;
        if(currentNotes is null||!currentNotes.TryGetValue(a.Id,out var noteNative)||!noteNative.OriginalNote.MatchesNative(before[(a.Id,"note")]))
            throw new InvalidOperationException("FINALQA_SEARCH_NOTE same_native_note_after_tab_search");
        string input="QA search note "+Guid.NewGuid().ToString("N");
        var sample=new Sample(new Slot(1,"note",a.Id,false)){Input=input};
        bool committed=Gesture(grid,Row(a.Id),col,sample,enterStarting:()=>{});
        bool pendingBeforeQuery=page.HasUnsettledCacheWrites||State("_saveAwaitingReadback") is true||State("_scopedCellBurst") is not null;
        Console.WriteLine($"FINALQA_SEARCH_NOTE_EDIT committed={committed} ready={sample.Ready} enter_ms={sample.EnterMs:F2} pending_before_query={pendingBeforeQuery} reason={sample.Reason}");
        if(committed)
        {
            // Natural real user next query; no artificial native lock/ACK.
            timer.Restart();TypeQuery(b.Query);
            WaitFor(()=>Only(b.Id),"latest_search_after_actual_note");
            Console.WriteLine($"FINALQA_SEARCH_LATEST_AFTER_NOTE query_ms={timer.Elapsed.TotalMilliseconds:F2} pending_at_latest={page.HasUnsettledCacheWrites} active_editor={GridEditInteraction.EditingCellContent(grid) is not null} row_pending={GridEditInteraction.HasPendingEdit(grid)} visible={b.Id}");
        }
        else Console.WriteLine($"FINALQA_SEARCH_EDITOR_REFUSED active_editor={GridEditInteraction.EditingCellContent(grid) is not null} row_pending={GridEditInteraction.HasPendingEdit(grid)} readback={State("_saveAwaitingReadback")} reader={State("_reloadCancellation") is not null}");
        WaitFor(()=>Idle(),"native_note_terminal");
        var history=History();
        if(!committed||history.Length!=1)
        {
            Console.WriteLine($"FINALQA_SEARCH_BLOCKED committed={committed} ready={sample.Ready} reason={sample.Reason} history={history.Length} journal={Read().Journal}");
            return 1;
        }
        var step=history[0];
        var expected=new SqlWriteChange(new(SqlWriteEntity.Position,a.Id,"note"),noteNative.OriginalNote,noteNative.DesiredFromInput(input));
        var after=ReadNative(connection,nonce,document,[a.Id,b.Id],includeNotes:true,includeCatalog:true);
        var durable=Read(step);
        bool forward=step.Command.Intent.Changes.SequenceEqual(new[]{expected})&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&
            durable.Durable&&Exact(durable,opening.Original.Graph,1)&&expected.Desired.MatchesNative(after[(a.Id,"note")])&&
            before.All(p=>p.Key==(a.Id,"note")||after.TryGetValue(p.Key,out var value)&&Equals(p.Value,value));
        TypeQuery(a.Query);WaitFor(()=>Only(a.Id),"saved_note_search_A");
        bool painted=Row(a.Id).Note==input;
        Console.WriteLine($"FINALQA_SEARCH_NATIVE forward={forward} painted={painted} pending_before_query={pendingBeforeQuery} journal={durable.Journal}");
        if(!forward||!painted)return 1;
        if(page.FindName("UndoButton") is not Button {IsEnabled:true} undo)return 1;
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(()=>Idle()&&History().Length==0&&History("_scopedRedo").Length==1,"actual_note_toolbar_undo");
        var inverse=History("_scopedRedo")[0];
        var final=Read(inverse);
        var restored=ReadNative(connection,nonce,document,[a.Id,b.Id],includeNotes:true,includeCatalog:true);
        bool restoredExact=SqlWriteReceipt.IsConfirmed(session,inverse.Command.Intent,inverse.Result)&&final.Durable&&Exact(final,opening.Original.Graph,2)&&
            before.Count==restored.Count&&before.All(p=>restored.TryGetValue(p.Key,out var value)&&Equals(p.Value,value))&&
            Row(a.Id).Note==(before[(a.Id,"note")] as string??"");
        ClearQuery();WaitFor(()=>SearchSettled()&&LeafIds().SequenceEqual(initial),"final_clear_original_order");
        Console.WriteLine($"FINALQA_SEARCH_TERMINAL undo={restoredExact} journal={final.Journal} full_graph_restored={restoredExact} pending_before_query={pendingBeforeQuery}");
        return restoredExact?0:1;
    }
}
