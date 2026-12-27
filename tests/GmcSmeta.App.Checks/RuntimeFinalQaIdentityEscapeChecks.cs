using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native exact read-only A: type the already displayed value, Escape
// (never Enter), immediately attempt the next actual cell. Fixed mode also
// verifies unsent changed drafts after the same-value controls. Observe the
// same dispatcher turn before a scheduled read can hide admission.
internal static class RuntimeFinalQaIdentityEscapeChecks
{
    private const int Document=39,Owner=13;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),
        Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_IDENTITY_ESCAPE: "+why);
    }

    private static object? F(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)??
        target.GetType().GetProperty(name,Members)?.GetValue(target);

    private static void Escape(DataGrid grid,TextBox editor)
    {
        var source=PresentationSource.FromVisual(editor)??throw new InvalidOperationException("No mounted editor source");
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
        editor.RaiseEvent(key);
        if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(key);}
        Need(GridEditInteraction.EditingCellContent(grid) is null,"actual Escape did not close the editor");
    }

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? main=null;
        DataGrid? grid=null;
        var phase="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_IDENTITY_ESCAPE_EXPECT");
            Need(expectation is "old-invalidates" or "fixed-preserves","explicit old/fixed expectation required");
            var old=expectation=="old-invalidates";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(
                connection,nonce,Database,DatabaseGuid,Epoch,includeNumberAdmission:true,
                document:Document,objectId:Owner,positions:16);
            Need(lease.Documents.Single(d=>d.Id==Document) is {ObjectId:Owner,Positions:16,Locked:false},
                "exact supplied opening card differs");
            var before=Native();
            Need(before.Journal==0&&before.IncomingBase==0,"exact pristine standalone native basis required");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-identity-escape-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();
            main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual native shell");
            Need(init.GetAwaiter().GetResult(),"actual native shell failed");
            main.RetentionOpen(Document);
            var host=(ContentControl)main.FindName("PageHost");
            Program.PumpUntil(()=>F(main,"_openDocumentId") is int id&&id==Document&&host.Content is EstimateView p&&
                p.IsLoaded&&p.IsVisible&&p.CanTransferDocument&&!p.HasCellRecovery&&!p.HasUnsettledCacheWrites,
                "actual current settled document");
            var page=(EstimateView)host.Content;
            grid=(DataGrid)page.FindName("EstimateGrid");
            var scheduler=(EstimateRefreshScheduler)F(page,"_reloadTimer")!;
            bool Ready()=>F(main,"_openDocumentId") is int id&&id==Document&&ReferenceEquals(host.Content,page)&&
                page.IsLoaded&&page.IsVisible&&page.CanTransferDocument&&!page.HasCellRecovery&&!page.HasUnsettledCacheWrites&&
                F(page,"_materialsPrewarmScheduled") is false&&F(page,"_scopedCellBurst") is null&&
                F(page,"_publishedEstimateRevision") is string published&&published.Length>0&&
                Equals(published,F(page,"_serverRevision"))&&!scheduler.IsEnabled&&
                GridEditInteraction.EditingCellContent(grid) is null;
            Program.PumpUntil(Ready,"exact current clean estimate and scheduler");

            int commits=0,cancels=0;
            void Ending(object? sender,DataGridCellEditEndingEventArgs e)
            {
                if(e.EditAction==DataGridEditAction.Commit)commits++;
                if(e.EditAction==DataGridEditAction.Cancel)cancels++;
            }
            grid.CellEditEnding+=Ending;
            try
            {
                IEnumerable<EditableEstimateRow> Rows()=>grid.Items.OfType<EditableEstimateRow>().Where(r=>
                    !r.IsSystem&&!r.IsSub&&!r.IsVirtual&&!r.IsAreaSummary&&!r.OutOfKp);
                DataGridColumn Column(string field)=>grid.Columns.Single(c=>c.SortMemberPath==field&&c.Visibility==Visibility.Visible);
                DataGridCell Cell(EditableEstimateRow row,DataGridColumn col)
                {
                    var existing=ScopedEnterHarness.VisibleCell(grid,row,col);
                    if(existing is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();existing=ScopedEnterHarness.VisibleCell(grid,row,col);}
                    return existing??throw new InvalidOperationException("Actual cell not realized");
                }
                string Value(EditableEstimateRow row,string field)=>field switch
                {
                    "name"=>row.Name,
                    "unit"=>row.Unit,
                    "qty"=>row.QtyText,
                    _=>throw new InvalidOperationException("Unexpected reviewed field")
                };

                var cases=new List<(string Field,bool ChangedDraft)>{("qty",false),("name",false),("unit",false)};
                if(!old)
                {
                    cases.Add(("name",true));
                    cases.Add(("unit",true));
                }
                foreach(var (field,changedDraft) in cases)
                {
                    phase=field+(changedDraft?"_changed":"_same");
                    Program.PumpUntil(Ready,"ready before "+field);
                    var rows=Rows().ToArray();
                    var row=rows.First(r=>!string.IsNullOrWhiteSpace(Value(r,field)));
                    var next=rows.First(r=>!ReferenceEquals(r,row)&&!string.IsNullOrWhiteSpace(r.QtyText));
                    var settle=rows.First(r=>!ReferenceEquals(r,row)&&!ReferenceEquals(r,next));
                    var col=Column(field);
                    var nextCol=Column("qty");
                    var firstCell=Cell(row,col);
                    var nextCell=Cell(next,nextCol);
                    var settleCell=Cell(settle,nextCol);
                    Need(ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,row,col),firstCell)&&
                        ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,next,nextCol),nextCell),
                        "real next input cells must both already be mounted");
                    var originalValue=Value(row,field);
                    var input=changedDraft?(originalValue=="Q"?"Z":"Q"):originalValue;
                    var nextInput=Value(next,"qty");
                    if(field=="name")Need(originalValue==row.Source.Name,"name draft must start from exact original");
                    if(field=="unit")Need(originalValue==row.Source.Unit,"unit draft must start from exact original");
                    Need(!changedDraft||input!=originalValue,"changed draft must really differ");

                    var revision=(string)F(page,"_publishedEstimateRevision")!;
                    var cursor=F(page,"_scopedCursor");
                    var source=grid.ItemsSource;
                    var beforeCancels=cancels;
                    GridEditingChecks.Click(firstCell,1);
                    Need(!firstCell.IsEditing,"single click opened editor");
                    var first=GridEditingChecks.TypeAtCell(firstCell,input);
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    Need(first.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==input&&
                        ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),
                        "actual exact-value first composition was refused");
                    var bindingRestoredBeforeRollback=false;
                    void ObserveRestoredBinding(object? _,DataGridCellEditEndingEventArgs e)
                    {
                        if(e.EditAction==DataGridEditAction.Cancel&&ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col))
                            bindingRestoredBeforeRollback=ReferenceEquals(GridEditInteraction.FindTextEditor(e.EditingElement),editor)&&
                                editor!.Text==originalValue&&Value(row,field)==originalValue;
                    }
                    grid.CellEditEnding+=ObserveRestoredBinding;
                    try{Escape(grid,editor!);}
                    finally{grid.CellEditEnding-=ObserveRestoredBinding;}
                    Need(cancels==beforeCancels+1&&commits==0,"exact Escape raised unexpected commit or no cancel");
                    if(changedDraft)Need(bindingRestoredBeforeRollback,
                        "changed draft actual text binding/field not restored before WPF rollback");
                    var revisionAfter=(string)F(page,"_publishedEstimateRevision")!;
                    var schedulerAfter=scheduler.IsEnabled;
                    var pendingAfter=GridEditInteraction.HasPendingEdit(grid);
                    var sameOwner=ReferenceEquals(cursor,F(page,"_scopedCursor"))&&ReferenceEquals(source,grid.ItemsSource);
                    var preserved=revisionAfter==revision&&sameOwner&&!schedulerAfter;
                    var shouldInvalidate=old&&field!="qty";
                    Need(shouldInvalidate?revisionAfter.Length==0&&schedulerAfter:sameOwner&&preserved,
                        "actual clean Escape revision/scheduler differs from requested expectation");

                    // No dispatcher pump, layout pass, extra SQL, or direct
                    // admission probe between Escape and the real next input.
                    int nextBegin=0;bool nextCanceled=false;
                    void Beginning(object? _,DataGridBeginningEditEventArgs e)
                    {
                        if(ReferenceEquals(e.Row.Item,next)&&ReferenceEquals(e.Column,nextCol))
                        {nextBegin++;nextCanceled=e.Cancel;}
                    }
                    grid.BeginningEdit+=Beginning;
                    bool nextReady;
                    try
                    {
                        Need(ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,next,nextCol),nextCell),
                            "next exact cell lost its mounted owner");
                        GridEditingChecks.Click(nextCell,1);
                        var second=GridEditingChecks.TypeAtCell(nextCell,nextInput);
                        var nextEditor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                        nextReady=second.Handled&&nextEditor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&
                            ReferenceEquals(grid.CurrentCell.Item,next)&&ReferenceEquals(grid.CurrentCell.Column,nextCol)&&
                            nextEditor.Text==nextInput;
                        if(nextEditor is not null)
                        {
                            Need(ReferenceEquals(grid.CurrentCell.Item,next)&&ReferenceEquals(grid.CurrentCell.Column,nextCol),
                                "actual next input captured another editor");
                            Escape(grid,nextEditor);
                        }
                    }
                    finally{grid.BeginningEdit-=Beginning;}
                    Need(commits==0&&Value(row,field)==originalValue&&Value(next,"qty")==nextInput&&
                        (field!="name"||row.Source.Name==originalValue)&&(field!="unit"||row.Source.Unit==originalValue),
                        "exact Escape or next input changed original row/commit");
                    if(!shouldInvalidate)Need(nextReady,"clean Escape did not admit immediate next first input");
                    Console.WriteLine($"FINAL_QA_IDENTITY_ESCAPE_SAMPLE field={field} exact_value={!changedDraft} changed_draft={changedDraft} cancel_binding_restored={bindingRestoredBeforeRollback} revision_preserved={preserved} revision_empty={revisionAfter.Length==0} scheduler_requested={schedulerAfter} pending_row_after_escape={pendingAfter} same_owner={sameOwner} next_begin={nextBegin} next_begin_cancel={nextCanceled} next_editor={nextReady} commit_events={commits}");

                    // Normal selection can end WPF's now-idle row transaction.
                    // Never manually commit a row/cell or force a refresh.
                    if(ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,settle,nextCol),settleCell))
                        GridEditingChecks.Click(settleCell,1);
                    Program.PumpUntil(Ready,"natural post-Escape settle "+field);
                    var interim=Native();
                    Need(interim.Journal==0&&interim.Metadata==before.Metadata&&
                        interim.Basis.Identity.SameNative(before.Basis.Identity)&&interim.Basis.Controls==before.Basis.Controls&&
                        interim.Basis.Row==before.Basis.Row&&SqlLinkedFinancialGraph.Same(before.Graph,interim.Graph),
                        "clean Escape changed native data");
                }
            }
            finally{grid.CellEditEnding-=Ending;}

            var after=Native();
            Need(commits==0&&cancels>=(old?3:10)&&after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&
                after.Metadata==before.Metadata&&after.Basis.Identity.SameNative(before.Basis.Identity)&&
                after.Basis.Controls==before.Basis.Controls&&after.Basis.Row==before.Basis.Row&&
                SqlLinkedFinancialGraph.Same(before.Graph,after.Graph)&&!File.Exists(guard.ReportPath),
                "read-only Escape/cancel changed native original or journal");
            Console.WriteLine($"FINAL_QA_IDENTITY_ESCAPE_RESULT controls=qty,name,unit changed_drafts={(old?0:2)} exact_same_value_only={old} cancel_events={cancels} commit_events=0 native_originals_exact=true meta_rev=0 journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_IDENTITY_ESCAPE FAIL phase="+phase+" "+ex);return 1;}
        finally
        {
            if(grid is not null&&GridEditInteraction.EditingCellContent(grid) is not null)
                grid.CancelEdit(DataGridEditingUnit.Cell);
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
