using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Exact reviewed, independently unchanged DerivedAreaA TVINS fixture, read-only.
// Latest main legitimately edits idle derived-root prices in both cost tabs.
// Only the protected Materials name is a refusal; never Enter or mutate native data.
internal static class RuntimeFinalQaDerivedCostRefusalChecks
{
    private const int Document=20066,Owner=10016,PhysicalPositions=1248;
    private const long OrdinaryRoot=57339;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_DerivedArea_20261227A",Deployment="c0f32bdcbd344661afbfdc39b17569dd",
        ManifestFile="finalQADerivedAreaA-target.json",InstallFolder="finalQADerivedAreaA-install",Server="WIN-PJILKU9M5U1";
    private static readonly Guid DatabaseGuid=Guid.Parse("ff7c9092-ed53-49b1-90dc-2f15e2a43f3c"),Epoch=Guid.Parse("1bcd33ce-af0b-4ead-a7a2-e942078fb109");
    private static readonly (long Id,int Children)[] Families=[(58137,3),(58141,33),(58140,341)];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string cause)
    { if(!condition)throw new InvalidOperationException("DERIVED_COST_REFUSAL: "+cause); }
    private static object? F(object target,string key)=>target.GetType().GetField(key,Members)?.GetValue(target)??
        target.GetType().GetProperty(key,Members)?.GetValue(target);
    private static void Idle()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    private static long Id(Dictionary<string,object?> row,string field)=>Convert.ToInt64(row[field],CultureInfo.InvariantCulture);
    private sealed record Native(SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,
        Dictionary<long,Dictionary<string,object?>> Positions,Dictionary<long,Dictionary<string,object?>> Purchases,
        Dictionary<long,Dictionary<string,object?>> Systems,Dictionary<long,Dictionary<string,object?>> Header,long Journal);
    private static bool RawEqual(object? a,object? b)=>a switch
    {
        double d=>b is double e&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(e),
        float f=>b is float g&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(g),
        byte[] bytes=>b is byte[] other&&bytes.AsSpan().SequenceEqual(other), _=>Equals(a,b)
    };
    private static bool RowsEqual(Dictionary<long,Dictionary<string,object?>> a,Dictionary<long,Dictionary<string,object?>> b)=>
        a.Count==b.Count&&a.All(pair=>b.TryGetValue(pair.Key,out var row)&&row.Count==pair.Value.Count&&
            pair.Value.All(cell=>row.TryGetValue(cell.Key,out var value)&&RawEqual(cell.Value,value)));
    private static SqlWorkspaceStartupAdmission.OwnedStartupLease OpenLease(string path,out SqlRuntimeInstallTarget target)
    {
        Need(DatabaseGuid!=Guid.Empty&&Epoch!=Guid.Empty&&Owner>0&&PhysicalPositions>0,"exact reviewed target is not pinned");
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.MachineName==Server,
            "isolated disposable target required");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var exact=Path.Combine(root,ManifestFile);
        Need(Path.GetFullPath(path)==exact,"wrong exact manifest path");
        using var manifest=JsonDocument.Parse(File.ReadAllText(exact));
        var m=manifest.RootElement;
        string Read(JsonElement e,string key)=>e.GetProperty(key).GetString()??"";
        Need(Read(m,"Database")==Database&&Read(m,"Server")==Server&&Guid.Parse(Read(m,"DatabaseGuid"))==DatabaseGuid,
            "wrong reviewed restore manifest");
        var evidence=Read(m,"EvidenceDirectory");
        Need(evidence==Path.Combine(root,InstallFolder),"wrong exact install evidence folder");
        using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence,"installation-status.json")));
        var status=installed.RootElement;
        Need(Read(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Read(status,"Database")==Database&&Read(status,"Server")==Server&&
            Guid.Parse(Read(status,"DatabaseGuid"))==DatabaseGuid&&Read(status,"Deployment")==Deployment&&Guid.Parse(Read(status,"Epoch"))==Epoch&&
            status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),
            "wrong restore installation evidence");
        target=new SqlRuntimeInstallTarget(Read(m,"ConnectionString"),Server,Database,DatabaseGuid);
        using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
        var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(target.ConnectionString,Deployment,Epoch,default).GetAwaiter().GetResult();
        try
        {
            Need(lease.Nonce==Deployment&&!lease.Cursor.IsPartial&&lease.Cursor.ProtocolEpoch==Epoch&&
                lease.Documents.Single(d=>d.Id==Document) is {Kind:"kp",CompanyId:2,Locked:false,IsStage:false,StageRest:false,
                    IsKpArchived:false,BaseContractId:null,LegalIdentity.AgreementId:null} card&&card.ObjectId==Owner&&card.Positions==PhysicalPositions,
                "exact native owner/position count differs");
            return lease;
        }
        catch{lease.Dispose();throw;}
    }
    private static Native ReadNative(SqlRuntimeInstallTarget target,string nonce)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(target.ConnectionString,nonce,(conn,tx,ct)=>
        {
            target.RequireIdentity(conn,tx);
            var floor=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
            Need(!floor.Cursor.IsPartial&&!floor.HistoryLost&&floor.Cursor.ProtocolEpoch==Epoch,"complete exact checkpoint required");
            var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,Document,ct,renameAndOrder:true);
            Need(owner is {ContractId:Document,Kind:"kp",CompanyId:2,Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null,AnnexNumber:""}&&owner.ObjectId==Owner&&owner.ProtocolEpoch==Epoch,"exact owner identity differs");
            var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
            Need(graph.HasCompleteNativeSnapshot&&!graph.HasOtherContract&&graph.OwnerId==Document,"native exact independent document required");
            using var cmd=new SqlCommand("""
                SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT q.* FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY q.id;
                SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
                """,conn,tx);
            cmd.Parameters.AddWithValue("@doc",Document);
            using var r=cmd.ExecuteReader();
            Dictionary<long,Dictionary<string,object?>> Rows()
            {
                var result=new Dictionary<long,Dictionary<string,object?>>();
                while(r.Read())
                {
                    var row=new Dictionary<string,object?>(StringComparer.Ordinal);
                    for(int i=0;i<r.FieldCount;i++)row.Add(r.GetName(i),r.IsDBNull(i)?null:r.GetValue(i));
                    result.Add(Id(row,"id"),row);
                }
                return result;
            }
            var positions=Rows();Need(r.NextResult(),"missing procurement image");var purchases=Rows();
            Need(r.NextResult(),"missing system image");var systems=Rows();Need(r.NextResult(),"missing header image");var header=Rows();
            Need(r.NextResult()&&r.Read(),"missing journal image");long journal=r.GetInt64(0);
            Need(!r.Read()&&!r.NextResult()&&positions.Count==PhysicalPositions&&systems.Count==90&&
                positions.Values.Count(p=>p["parent_id"] is null)==431&&header.Count==1&&header.ContainsKey(Document),"native count differs");
            Need(positions.TryGetValue(OrdinaryRoot,out var ordinary)&&ordinary["parent_id"] is null&&ordinary["stage_src"] is null&&
                !Area.IsSummary(ordinary["extra_json"] as string)&&Id(ordinary,"system_id")==32564&&
                !positions.Values.Any(p=>p["parent_id"] is not null&&Id(p,"parent_id")==OrdinaryRoot)&&
                purchases.TryGetValue(4290,out var ordinaryPurchase)&&Id(ordinaryPurchase,"position_id")==OrdinaryRoot&&ordinaryPurchase["cost_price"] is null,
                "exact reviewed independent ordinary control differs");
            foreach(var (id,count) in Families)
            {
                Need(positions.TryGetValue(id,out var parent)&&parent["parent_id"] is null&&parent["stage_src"] is null&&
                    Area.IsSummary(parent["extra_json"] as string)&&parent["area_manual"] is null&&Id(parent,"system_id")==32647,
                    "exact native derived root differs: "+id);
                var kids=positions.Values.Where(p=>p["parent_id"] is not null&&Id(p,"parent_id")==id).ToArray();
                Need(kids.Length==count&&kids.All(p=>Id(p,"system_id")==Id(parent!,"system_id")&&!Area.IsSummary(p["extra_json"] as string)),
                    "exact physical family membership differs: "+id);
            }
            return new Native(floor.Cursor,graph,positions,purchases,systems,header,journal);
        },default).GetAwaiter().GetResult();
    private static string? Field(string tab,DataGridColumn c)=>RuntimeInputBurstChecks.NativeField(tab,
        string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath)??RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"");
    private static long RowId(object row)=>row switch{EditableEstimateRow x=>x.Id,EstimateView.MaterialsRow m=>m.PositionId,EstimateView.SummaryRow s=>s.PositionId,_=>0};
    private static DataGrid GridFor(EstimateView page,string tab)=>tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):
        (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
    private static DataGridCell Cell(DataGrid grid,object row,DataGridColumn column)
    {
        var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
        if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
        return cell??throw new InvalidOperationException("exact cell was not realized");
    }
    private static void Escape(DataGrid grid,TextBox editor)
    {
        var source=PresentationSource.FromVisual(editor)??throw new InvalidOperationException("editor source missing");
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
        editor.RaiseEvent(key);if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(key);}
        Need(GridEditInteraction.EditingCellContent(grid) is null,"real Escape did not close the editor");
    }
    private static TextBlock[] Hints(EstimateView page,string tab)
    {
        var hints=new List<TextBlock>();
        // Future product may generalize the existing title/status surface; pin this name before fixed run.
        if(page.FindName("EstimateCellRefusalNotice") is TextBlock shared)hints.Add(shared);
        if(page.FindName("EstimateOperationNotice") is TextBlock notice)hints.Add(notice);
        if(tab=="Summary"&&(page.FindName("SummaryPanel") as Border)?.Child is EstimateSummaryPanel view&&
            view.FindName("SummaryQuantityRefusal") is TextBlock summary)hints.Add(summary);
        return hints.ToArray();
    }
    private static bool Visible(TextBlock h)=>h.IsVisible&&h.Visibility==Visibility.Visible&&h.ActualWidth>0&&h.ActualHeight>0&&
        PresentationSource.FromVisual(h) is not null&&h.Text.Length>0;
    private static bool FullyRendered(TextBlock h)
    {
        if(!Visible(h))return false;
        var typeface=new Typeface(h.FontFamily,h.FontStyle,h.FontWeight,h.FontStretch);
        double dpi=VisualTreeHelper.GetDpi(h).PixelsPerDip;
        var mode=TextOptions.GetTextFormattingMode(h);
        var culture=h.Language.GetSpecificCulture();
        var numberSubstitution=new NumberSubstitution(NumberSubstitution.GetCultureSource(h),
            NumberSubstitution.GetCultureOverride(h),NumberSubstitution.GetSubstitution(h));
        // Compare the prior Ideal diagnostic with the exact native TextBlock
        // formatting mode (the existing PhaseBadgeText uses this overload too).
        var ideal=new FormattedText(h.Text,CultureInfo.CurrentUICulture,h.FlowDirection,typeface,h.FontSize,h.Foreground,dpi);
        var text=new FormattedText(h.Text,culture,h.FlowDirection,typeface,h.FontSize,h.Foreground,numberSubstitution,mode,dpi);
        if(h.TextWrapping!=TextWrapping.NoWrap){ideal.MaxTextWidth=h.ActualWidth;text.MaxTextWidth=h.ActualWidth;}
        var measurement=new TextBlock {Text=h.Text,Language=h.Language,FlowDirection=h.FlowDirection,FontFamily=h.FontFamily,
            FontStyle=h.FontStyle,FontWeight=h.FontWeight,FontStretch=h.FontStretch,FontSize=h.FontSize,Foreground=h.Foreground,
            TextWrapping=h.TextWrapping,TextTrimming=TextTrimming.None,Padding=h.Padding,LineHeight=h.LineHeight,
            LineStackingStrategy=h.LineStackingStrategy,UseLayoutRounding=h.UseLayoutRounding};
        TextOptions.SetTextFormattingMode(measurement,mode);
        NumberSubstitution.SetCultureSource(measurement,NumberSubstitution.GetCultureSource(h));
        NumberSubstitution.SetCultureOverride(measurement,NumberSubstitution.GetCultureOverride(h));
        NumberSubstitution.SetSubstitution(measurement,NumberSubstitution.GetSubstitution(h));
        measurement.Measure(new Size(h.TextWrapping==TextWrapping.NoWrap?double.PositiveInfinity:h.ActualWidth,double.PositiveInfinity));
        Console.WriteLine($"DERIVED_COST_HINT_FIT allocated_width={h.ActualWidth:F2} allocated_height={h.ActualHeight:F2} ideal_width={ideal.WidthIncludingTrailingWhitespace:F2} ideal_height={ideal.Height:F2} actual_required_width={text.WidthIncludingTrailingWhitespace:F2} actual_required_height={text.Height:F2} independent_block_width={measurement.DesiredSize.Width:F2} independent_block_height={measurement.DesiredSize.Height:F2} independent_dpi={VisualTreeHelper.GetDpi(measurement).PixelsPerDip:F2} font_size={h.FontSize:F2} culture={culture.Name} formatting={mode} dpi={dpi:F2}");
        // Same strict tolerance, now against the mode/language/number shaping
        // of the actual rendered notice; the independent block is diagnostic only.
        return text.WidthIncludingTrailingWhitespace<=h.ActualWidth+0.5&&text.Height<=h.ActualHeight+1.0;
    }
    private sealed record Probe(bool Refused,bool Opened,int Commit,int Cancel,bool ExactOwner,string Hint,bool HintVisible,bool Fits,bool GeometryStable);
    internal static int Run(string manifestPath)
    {
        Application? app=null;MainWindow? main=null;DataGrid? activeGrid=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;string phase="preflight";
        try
        {
            string expected=Environment.GetEnvironmentVariable("GMC_FINALQA_DERIVED_COST_REFUSAL_EXPECT")??"";
            Need(expected is "old-silent" or "fixed-visible","explicit old/fixed mode required");bool fixedHint=expected=="fixed-visible";
            using var lease=OpenLease(manifestPath,out var target);using var guard=SqlStrictMetaRevGuard.BeginOwned(target.ConnectionString,lease.Nonce);
            var before=ReadNative(target,lease.Nonce);Need(before.Journal==0,"fresh read-only exact native fixture required");
            var profile=Path.Combine(Path.GetTempPath(),"gmc-derived-cost-refusal-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,
                Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native workspace");Need(init.GetAwaiter().GetResult(),"workspace failed");
            main.RetentionOpen(Document);var host=(ContentControl)main.FindName("PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument,"actual native document");
            var page=(EstimateView)host.Content;
            bool Safe()=>F(page,"_scopedUnresolved") is null&&F(page,"_saveError") is null&&F(page,"_serverConflict") is false&&!page.HasCellRecovery;
            bool Ready()=>Safe()&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
                F(page,"_scopedCellBurst") is null&&F(page,"_reloadTimer") is EstimateRefreshScheduler {IsEnabled:false}&&
                F(page,"_publishedEstimateRevision") is string published&&published.Length>0&&Equals(published,F(page,"_serverRevision"))&&
                ReferenceEquals(host.Content,page)&&F(main,"_openDocumentId") is int doc&&doc==Document&&page.IsLoaded&&page.IsVisible;
            Program.PumpUntil(Ready,"settled parent");
            var floor=F(page,"_scopedCursor") as SqlWriteFeedCursor;var identity=F(page,"_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
            Need(floor is {IsPartial:false}&&before.Cursor.IsSameCompletedCheckpoint(floor)&&identity is not null&&
                identity.Owner.ContractId==Document&&identity.Owner.ObjectId==Owner&&identity.Owner.ProtocolEpoch==Epoch&&
                identity.Nonce==lease.Nonce&&ReferenceEquals(F(page,"_scopedIdentityCursor"),floor)&&
                Families.All(x=>identity.Rows.TryGetValue(x.Id,out var native)&&SqlEstimateIdentityOriginal.Summary(native)),"parent exact native m2 identity differs");
            DataGrid SelectTab(string tab)
            {
                var title=(RadioButton)page.FindName(tab+"ModeTab");
                Need(title.IsVisible&&title.IsEnabled,"real tab unavailable: "+tab);
                if(title.IsChecked!=true)((ISelectionItemProvider)new RadioButtonAutomationPeer(title).GetPattern(PatternInterface.SelectionItem)!).Select();
                Program.PumpUntil(()=>Ready()&&F(page,"_visibleEstimateMode")?.ToString()==tab.ToLowerInvariant()&&
                    (tab=="Estimate"||F(page,tab=="Materials"?"_materialsData":"_costSummaryData") is not null),"actual settled tab: "+tab);
                page.UpdateLayout();activeGrid=GridFor(page,tab);return activeGrid;
            }
            (object row,object? source) Mounted(string tab,DataGrid grid,long id,bool derived)
            {
                var row=grid.Items.Cast<object>().Single(r=>RowId(r)==id);var n=before.Positions[id];
                var name=n["name"] as string??"";var unit=n["unit"] as string??"";long system=Id(n,"system_id");object? source;
                if(row is EstimateView.MaterialsRow m&&F(page,"_materialsData") is CostMaterialsData md)
                {
                    source=m.Source;Need(m is {IsSub:false,IsGroup:false,IsSystemHeader:false}&&m.Source is {} s&&s.Id==id&&s.IsAreaSummary==derived&&
                        s.SystemId==system&&s.Name==name&&s.Unit==unit&&ReferenceEquals(s,md.Positions.Single(p=>p.Id==id))&&m.Name==name&&m.Unit==unit,"exact Materials row differs");
                }
                else if(row is EstimateView.SummaryRow s&&F(page,"_costSummaryData") is CostSummaryData sd)
                {
                    var native=sd.Rows.Single(p=>p.Id==id);source=native;
                    Need(s is {Kind:"pos",IsTransport:false,SupplierGroupKey:null,MemberIds:[var member]}&&member==id&&native.SystemId==system&&
                        native.Name==name&&native.Unit==unit&&s.Name==name&&s.Unit==unit&&(!derived||native.NativeComponents is {Complete:true} children&&children.Count==Families.Single(p=>p.Id==id).Children),"exact Summary row/family differs");
                }
                else if(row is EditableEstimateRow e)
                {
                    source=e.Source;Need(!e.IsSystem&&!e.IsSub&&!e.IsVirtual&&!e.IsGroup&&e.IsAreaSummary==derived&&e.Name==name&&e.Unit==unit&&e.Source.SystemId==system,"exact estimate row differs");
                }
                else throw new InvalidOperationException("actual row type unavailable");
                return (row,source);
            }
            Probe TryEditor(string tab,DataGrid grid,long id,string field,bool derived,bool targetExpectedRefusal)
            {
                Program.PumpUntil(Ready,"settled exact editor owner: "+tab);
                var (row,source)=Mounted(tab,grid,id,derived);var col=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&Field(tab,c)==field);
                var cell=Cell(grid,row,col);GridEditingChecks.Click(cell,1);
                Need(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col)&&cell.IsKeyboardFocusWithin&&!cell.IsEditing&&
                    GridEditInteraction.EditingCellContent(grid) is null,"single click must only select the actual target");
                Idle();Need(!Hints(page,tab).Any(Visible),"a stale unrelated notice already occupies the hint");
                var collection=grid.ItemsSource;var cursor=tab=="Estimate"?F(page,"_scopedCursor"):F(page,"_scoped"+tab+"Cursor");
                var owner=F(page,"_scopedCursor");var data=F(page,tab=="Estimate"?"_estimate":tab=="Materials"?"_materialsData":"_costSummaryData");
                Need(owner is SqlWriteFeedCursor currentParent&&currentParent.IsSameCompletedCheckpoint(before.Cursor)&&
                    ReferenceEquals(F(page,"_scopedIdentityCursor"),currentParent)&&F(page,"_scopedEstimateIdentity") is SqlEstimateIdentityOriginal currentIdentity&&
                    currentIdentity.Nonce==lease.Nonce&&currentIdentity.Owner.ContractId==Document&&currentIdentity.Owner.ObjectId==Owner&&
                    currentIdentity.Owner.ProtocolEpoch==Epoch&&currentIdentity.Rows.TryGetValue(id,out var currentRow)&&
                    SqlEstimateIdentityOriginal.Summary(currentRow)==derived&&
                    cursor is SqlWriteFeedCursor displayed&&!displayed.IsPartial&&displayed.IsSameCompletedCheckpoint(currentParent),
                    "exact current parent and tab native identity differ");
                if(tab!="Estimate")
                {
                    var tabPrefix=tab=="Materials"?"_materials":"_summary";
                    Need(F(page,tabPrefix+"FeedObserved") is SqlWriteFeedCursor observed&&observed.IsSameCompletedCheckpoint((SqlWriteFeedCursor)cursor!)&&
                        ReferenceEquals(F(page,tabPrefix+"FeedBasis"),cursor)&&Equals(F(page,tabPrefix+"Revision"),F(page,"_serverRevision")),
                        "actual cost projection is not the same complete native publication");
                }
                double height=grid.ActualHeight;DataGridBeginningEditEventArgs? begun=null;int commits=0,cancels=0;
                void Beginning(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col))begun=e;}
                void Ending(object? _,DataGridCellEditEndingEventArgs e){if(e.EditAction==DataGridEditAction.Commit)commits++;else if(e.EditAction==DataGridEditAction.Cancel)cancels++;}
                grid.BeginningEdit+=Beginning;grid.CellEditEnding+=Ending;
                try
                {
                    // Real first symbol only. If any alternate/protected cell unexpectedly
                    // opens, immediately Escape before any navigation; no commit/Enter path.
                    var first=GridEditingChecks.TypeAtCell(cell,field=="name"?"A":"4");
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    Idle();editor??=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    var shown=Hints(page,tab).Where(Visible).ToArray();
                    bool sameCollection=ReferenceEquals(grid.ItemsSource,collection),sameParent=ReferenceEquals(F(page,"_scopedCursor"),owner),
                        sameCursor=ReferenceEquals(F(page,tab=="Estimate"?"_scopedCursor":"_scoped"+tab+"Cursor"),cursor),
                        sameData=ReferenceEquals(F(page,tab=="Estimate"?"_estimate":tab=="Materials"?"_materialsData":"_costSummaryData"),data),
                        sameItem=ReferenceEquals(grid.CurrentCell.Item,row),sameColumn=ReferenceEquals(grid.CurrentCell.Column,col);
                    object? sourceAfter=row switch
                    {
                        EditableEstimateRow er=>er.Source,EstimateView.MaterialsRow mr=>mr.Source,
                        EstimateView.SummaryRow when F(page,"_costSummaryData") is CostSummaryData live=>live.Rows.SingleOrDefault(p=>p.Id==id),
                        _=>null
                    };
                    bool sameSource=ReferenceEquals(sourceAfter,source),exact=sameCollection&&sameParent&&sameCursor&&sameData&&sameItem&&sameColumn&&sameSource;
                    bool refused=begun is {Cancel:true}&&editor is null&&!cell.IsEditing;
                    bool opened=begun is {Cancel:false}&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&first.Handled;
                    var hint=shown.Length==1?shown[0].Text:"";bool fits=shown.Length==1&&FullyRendered(shown[0]);
                    bool stable=Math.Abs(grid.ActualHeight-height)<0.1;
                    var shellStatus=main.FindName("StatusText") as TextBlock;
                    Console.WriteLine($"DERIVED_COST_EDITOR_STATE tab={tab} row={id} field={field} begin={begun is not null} begin_cancel={begun?.Cancel} first_handled={first.Handled} editor_exists={editor is not null} editor_focus={editor?.IsKeyboardFocusWithin} editor_readonly={editor?.IsReadOnly} cell_editing={cell.IsEditing} same_collection={sameCollection} same_parent={sameParent} same_cursor={sameCursor} same_data={sameData} same_source={sameSource} same_item={sameItem} same_column={sameColumn} commits_before_escape={commits} cancels_before_escape={cancels} status_visible={shellStatus?.IsVisible==true} hint_visible={shown.Length==1} hint={JsonSerializer.Serialize(hint)}");
                    if(editor is not null)Escape(grid,editor);
                    Console.WriteLine($"DERIVED_COST_PROBE tab={tab} row={id} field={field} denied={refused} editor={opened} own={exact} commits={commits} cancels={cancels} editor_closed={GridEditInteraction.EditingCellContent(grid) is null} status_visible={shellStatus?.IsVisible==true} hint_visible={shown.Length==1} hint_fits={fits} geometry_stable={stable} hint={JsonSerializer.Serialize(hint)}");
                    Need(exact&&commits==0&&(refused||opened)&&(!targetExpectedRefusal||refused)&&(opened?cancels==1:cancels==0),"actual owner/denial/Cancel differs");
                    if(opened&&GridEditInteraction.HasPendingEdit(grid))
                    {
                        // Real selection only after Escape, never a forced row commit.
                        var neutral=grid.Items.Cast<object>().First(r=>RowId(r)>0&&!ReferenceEquals(r,row));
                        GridEditingChecks.Click(Cell(grid,neutral,col),1);Idle();
                        Need(!GridEditInteraction.HasPendingEdit(grid)&&GridEditInteraction.EditingCellContent(grid) is null&&commits==0,
                            "normal selection after Escape left an unfinished row transaction");
                    }
                    return new(refused,opened,commits,cancels,exact,hint,shown.Length==1,fits,stable);
                }
                finally{grid.BeginningEdit-=Beginning;grid.CellEditEnding-=Ending;}
            }
            void CheckHint(Probe probe,string expectedText)
            {
                Need(probe.Refused&&probe.ExactOwner&&probe.Commit==0&&probe.Cancel==0,"precise refusal required");
                if(!fixedHint)Need(!probe.HintVisible&&probe.Hint.Length==0,"old baseline already has a visible explanation");
                else Need(probe.HintVisible&&probe.Fits&&probe.GeometryStable&&probe.Hint==expectedText,"fixed hint must be exact visible and fully rendered");
            }
            void ClearByScroll(string tab,DataGrid grid)
            {
                var viewport=GridViewportOffsets.FindScrollViewer(grid)??throw new InvalidOperationException("actual viewport missing");
                var offset=viewport.VerticalOffset;double next=offset+64<=viewport.ScrollableHeight?offset+64:Math.Max(0,offset-64);
                Need(Math.Abs(next-offset)>0.1,"scroll displacement unavailable");viewport.ScrollToVerticalOffset(next);Idle();
                Need(Math.Abs(viewport.VerticalOffset-offset)>0.1&&!Hints(page,tab).Any(Visible),"hint did not clear by actual scroll");
            }
            void ClearBySelection(string tab,DataGrid grid)
            {
                var row=grid.CurrentCell.Item;var current=grid.CurrentCell.Column;
                var other=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&!ReferenceEquals(c,current))
                    .Select(c=>ScopedEnterHarness.VisibleCell(grid,row,c)).FirstOrDefault(c=>c is not null)
                    ??throw new InvalidOperationException("no other realized cell for selection-only displacement");
                var viewport=GridViewportOffsets.FindScrollViewer(grid)??throw new InvalidOperationException("actual viewport missing");
                double x=viewport.HorizontalOffset,y=viewport.VerticalOffset;
                GridEditingChecks.Click(other,1);Idle();
                Need(ReferenceEquals(grid.CurrentCell.Item,row)&&!ReferenceEquals(grid.CurrentCell.Column,current)&&
                    Math.Abs(viewport.HorizontalOffset-x)<0.1&&Math.Abs(viewport.VerticalOffset-y)<0.1&&
                    !Hints(page,tab).Any(Visible),"hint did not clear by actual selection alone");
            }
            long Ordinary(DataGrid grid)
            {
                Need(grid.Items.Cast<object>().Any(row=>RowId(row)==OrdinaryRoot),"exact ordinary control not mounted");
                return OrdinaryRoot;
            }
            // Only the name is protected; exact current main already supports
            // the derived-root price when idle. Do not label its price read-only.
            const string NameHint="Название м² — в смете";
            phase="materials_name_refusal";var materials=SelectTab("Materials");
            CheckHint(TryEditor("Materials",materials,58137,"name",true,true),NameHint);ClearByScroll("Materials",materials);
            CheckHint(TryEditor("Materials",materials,58137,"name",true,true),NameHint);ClearBySelection("Materials",materials);
            phase="materials_idle_price";
            var materialPrice=TryEditor("Materials",materials,58141,"price",true,false);
            Need(materialPrice.Opened&&!materialPrice.HintVisible&&materialPrice.Commit==0&&materialPrice.Cancel==1,
                "latest native derived-root Materials price must remain genuinely editable at idle without a refusal hint");
            var ordinaryMaterial=TryEditor("Materials",materials,Ordinary(materials),"name",false,false);
            Need(ordinaryMaterial.Opened&&!ordinaryMaterial.HintVisible&&ordinaryMaterial.Commit==0,"ordinary Materials neighbor must stay editable without hint");
            // Re-attempt the protected name solely to test actual tab displacement
            // of its eventual notice, never a replay of a native write.
            phase="materials_tab_displacement";
            CheckHint(TryEditor("Materials",materials,58137,"name",true,true),NameHint);
            phase="summary_idle";var summary=SelectTab("Summary");
            Need(!Hints(page,"Materials").Any(Visible),"actual tab displacement did not retire the material notice");
            var summaryIdle=TryEditor("Summary",summary,58140,"price",true,false);
            Need(summaryIdle.Opened&&!summaryIdle.HintVisible&&summaryIdle.Commit==0&&summaryIdle.Cancel==1,
                "proved ordinary Summary idle price must remain genuinely editable without a refusal hint");
            Console.WriteLine($"DERIVED_COST_SUMMARY_IDLE refused={summaryIdle.Refused} opened={summaryIdle.Opened} hint={summaryIdle.HintVisible} commits={summaryIdle.Commit} cancels={summaryIdle.Cancel}");
            phase="tab_displacement";var estimate=SelectTab("Estimate");
            Need(!Hints(page,"Summary").Any(Visible)&&!Hints(page,"Estimate").Any(Visible),"hint leaked across tabs");
            phase="estimate_alternatives";
            var nameAlternative=TryEditor("Estimate",estimate,58137,"name",true,false);
            var priceMaterialAlternative=TryEditor("Estimate",estimate,58141,"price",true,false);
            var priceSummaryAlternative=TryEditor("Estimate",estimate,58140,"price",true,false);
            Console.WriteLine($"DERIVED_COST_ALTERNATIVE estimate_name={nameAlternative.Opened} estimate_material_price={priceMaterialAlternative.Opened} estimate_summary_price={priceSummaryAlternative.Opened}");
            Need(new[]{nameAlternative,priceMaterialAlternative,priceSummaryAlternative}.All(probe=>probe.Opened&&!probe.HintVisible&&probe.Commit==0&&probe.Cancel==1),
                "actual advised Estimate editors must remain genuinely available");
            phase="restore_ordinary";summary=SelectTab("Summary");
            var ordinarySummary=TryEditor("Summary",summary,Ordinary(summary),"price",false,false);
            Need(ordinarySummary.Opened&&!ordinarySummary.HintVisible&&ordinarySummary.Commit==0,"ordinary Summary neighbor must stay editable without hint");
            phase="native_terminal";Program.PumpUntil(Ready,"settled read-only test");var after=ReadNative(target,lease.Nonce);
            Need(after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&SqlLinkedFinancialGraph.Same(before.Graph,after.Graph)&&
                RowsEqual(before.Positions,after.Positions)&&RowsEqual(before.Purchases,after.Purchases)&&RowsEqual(before.Systems,after.Systems)&&
                RowsEqual(before.Header,after.Header)&&!File.Exists(guard.ReportPath),"native original/receipt/meta revision changed");
            Console.WriteLine($"DERIVED_COST_RESULT materials_name_denied=true name_lifecycle_attempts=3 materials_idle_price_opened={materialPrice.Opened} summary_idle_price_opened={summaryIdle.Opened} fixed_hint={fixedHint} ordinary_editors=2 scroll_selection_tab_clear=true positions={before.Positions.Count} graph_cells={before.Graph.Cells.Count} native_exact=true journal=0->0 writes=0");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("DERIVED_COST_FAIL phase="+phase+" "+ex);return 1;}
        finally
        {
            if(activeGrid is not null&&GridEditInteraction.EditingCellContent(activeGrid) is {} e&&GridEditInteraction.FindTextEditor(e) is {} editor)Escape(activeGrid,editor);
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
