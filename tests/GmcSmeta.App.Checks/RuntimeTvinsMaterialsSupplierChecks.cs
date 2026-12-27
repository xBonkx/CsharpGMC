using System.Collections;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real supplier regrouping/ungrouped multi-selection of existing procurement in the supplied TVINS KP.
// A different existing directory ID, not a new supplier or a whole-header action.
internal static class RuntimeTvinsMaterialsSupplierChecks
{
    internal const string Flag="GMC_INPUT_TVINS_MATERIALS_SUPPLIER_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag) is "1" or "multi";
    private static bool Multi=>Environment.GetEnvironmentVariable(Flag)=="multi";
    private static string Database=>Multi?"GmcSmetaPilot_TxMeasure_20261228MultiSupplier2":"GmcSmetaPilot_Test_Dot_FinalQA_ContextTvinsSupplier_20261227B";
    private static string Deployment=>Multi?"809d93afdacf4d9c8e46f43c846d6a78":"d0bf9912ff8a40bd83bedba398f5e8e0";
    private static Guid DatabaseGuid=>Multi?Guid.Parse("e82247fa-f928-4726-8b5e-4b0c3518a161"):Guid.Parse("3639fb34-af5d-4698-ad7f-edc76d4ab19c");
    private static Guid Epoch=>Multi?Guid.Parse("3f651f0f-7c64-4f57-958c-1064c6785abe"):Guid.Parse("eda6c7b5-5e2c-4537-8a88-ce2b0d44ef5e");
    private const int Document=20066,ObjectId=10016,Positions=1248;
    private static int System=>Multi?32562:32559;
    private static long A=>Multi?58126:58123;
    private static long B=>Multi?81193:81191;
    private static long ProcA=>Multi?4234:4231;
    private static long ProcB=>Multi?4620:4618;
    private const long Old=43,Desired=30,Ambiguous=3;
    private static long[] Targets=>Multi?[A,B]:[A];
    private static string AttemptPath=>Multi?Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-MultiSupplier-"+DatabaseGuid.ToString("N")+".once"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225","finalQAContextTvinsSupplierB-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TVINS_MATERIALS_SUPPLIER: "+why);}
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&guid==DatabaseGuid&&
            deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath)&&
            (!Multi||DatabaseGuid!=Guid.Empty&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"),"exact pristine supplied archive supplier fixture required; never replay");
    }
    private sealed record Procurement(long Id,long Supplier,SqlWriteValue Fact,SqlWriteValue Source,object? TouchAt,object? TouchBy);
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Header,string PositionDigest,string ProcurementDigest,int ProcurementCount,
        Procurement A,Procurement B,string DirectoryDigest,Dictionary<long,string> Directory);
    private static Native Read(string cs,string nonce)
    {
        var baseline=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,document:Document,objectId:ObjectId,positions:Positions);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var floor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(floor.IsSameCompletedCheckpoint(baseline.Cursor),"graph/procurement same exact checkpoint required");
        using var cmd=new SqlCommand("""
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.position_id,pr.id;
            SELECT v.* FROM dbo.suppliers v ORDER BY v.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);cmd.Parameters.AddWithValue("@doc",Document);using var r=cmd.ExecuteReader();int physical=0;
        var positionDigest=SqlWriteFingerprint.ComputeEvidence(w=>{w.Write(r.FieldCount);while(r.Read()){physical++;w.Write(true);for(int i=0;i<r.FieldCount;i++){w.Write(r.GetName(i));SqlNativeValueWitness.WriteEvidence(w,r,i);}}w.Write(false);});
        Need(physical==Positions&&r.NextResult(),"exact physical positions missing");
        var selected=new Dictionary<long,Procurement>();int procurementCount=0;
        int id=r.GetOrdinal("id"),position=r.GetOrdinal("position_id"),supplier=r.GetOrdinal("supplier_id"),fact=r.GetOrdinal("cost_price"),source=r.GetOrdinal("source"),
            updatedAt=r.GetOrdinal("updated_at"),updatedBy=r.GetOrdinal("updated_by");
        object? Raw(int i)=>r.IsDBNull(i)?null:r.GetValue(i);
        var procurementDigest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(r.FieldCount);while(r.Read())
            {
                procurementCount++;long row=SqlInteger.ReadInt64(r,position);w.Write(true);
                if(row==A||row==B)selected.Add(row,new(SqlInteger.ReadInt64(r,id),SqlInteger.ReadInt64(r,supplier),SqlWriteValue.From(Raw(fact)),SqlWriteValue.From(Raw(source)),Raw(updatedAt),Raw(updatedBy)));
                for(int i=0;i<r.FieldCount;i++)
                {
                    w.Write(r.GetName(i));
                    // Only the selected existing supplier_id and writer-owned
                    // touch metadata may change. Every peer field is exact.
                    if((row==A||Multi&&row==B)&&(i==supplier||i==updatedAt||i==updatedBy))continue;
                    SqlNativeValueWitness.WriteEvidence(w,r,i);
                }
            }w.Write(false);
        });
        Need(selected.Count==2&&selected[A].Id==ProcA&&selected[A].Fact.Value is null&&selected[B].Id==ProcB&&selected[B].Fact.Value is null&&(Multi||selected[B].Supplier==Desired)&&r.NextResult(),"exact selected existing procurement/NULL fact missing");
        var directory=new Dictionary<long,string>();int directoryId=r.GetOrdinal("id"),directoryName=r.GetOrdinal("name");
        var directoryDigest=SqlWriteFingerprint.ComputeEvidence(w=>{w.Write(r.FieldCount);while(r.Read()){directory.Add(SqlInteger.ReadInt64(r,directoryId),r.GetString(directoryName));w.Write(true);for(int i=0;i<r.FieldCount;i++){w.Write(r.GetName(i));SqlNativeValueWitness.WriteEvidence(w,r,i);}}w.Write(false);});
        Need(directory.Count==58&&directory.TryGetValue(Old,out var oldName)&&directory.TryGetValue(Desired,out var desiredName)&&!string.IsNullOrWhiteSpace(oldName)&&!string.IsNullOrWhiteSpace(desiredName)&&
            oldName!=desiredName&&r.NextResult()&&r.Read()&&r.GetInt64(0)==baseline.Journal&&!r.Read()&&!r.NextResult(),"existing named supplier directory or journal differs");
        r.Close();tx.Commit();return new(baseline,positionDigest,procurementDigest,procurementCount,selected[A],selected[B],directoryDigest,directory);
    }
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var transport=new SqlConnectionStringBuilder(cs);
        Need(!Multi||transport.DataSource=="localhost"&&transport.IntegratedSecurity&&!transport.TrustServerCertificate&&SqlRuntimeAdmission.Active&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"exact isolated Twin bulk transport required");
        var before=Read(cs,nonce);var graph=before.Header.Graph;var oldName=before.Directory[Old];var newName=before.Directory[Desired];
        var targets=Targets;
        SqlWriteValue Original(long id,string field)=>graph.Cells[new(SqlWriteEntity.Position,id,field)];
        Need(before.Header.Journal==0&&before.A.Supplier==Old&&graph.Cells.Count==16599&&
            (Multi? before.B.Supplier==Old&&Original(A,"qty").MatchesNative(1d)&&Original(B,"qty").MatchesNative(1d)&&
                Original(A,"price").MatchesNative(6690d)&&Original(B,"price").MatchesNative(1850d)&&
                Original(A,"purchase_price").MatchesNative(3990d)&&Original(B,"purchase_price").MatchesNative(800d):
                Original(A,"qty").MatchesNative(2d)&&Original(B,"qty").MatchesNative(1d)&&
                Original(A,"work_cost").MatchesNative(1300d)&&Original(B,"work_cost").MatchesNative(3600d)&&
                new[]{A,B}.All(id=>Original(id,"work_price").Value is null&&Original(id,"work_sell").Value is null))&&
            new[]{A,B}.All(id=>Original(id,"formulas").MatchesNative("{}"))&&new[]{A,B}.All(id=>
            graph.Cells[new(SqlWriteEntity.Position,id,"system_id")].MatchesNative((long)System)&&
            graph.Cells[new(SqlWriteEntity.Position,id,"parent_id")].Value is null&&graph.Cells[new(SqlWriteEntity.Position,id,"stage_src")].Value is null&&
            graph.Cells[new(SqlWriteEntity.Position,id,"out_of_kp")].MatchesNative(false)&&
            !graph.Cells.Any(p=>p.Key.Entity==SqlWriteEntity.Position&&(p.Key.Field is "parent_id" or "stage_src")&&p.Value.MatchesNative(id))),
            "exact independent existing TVINS roots/owner required");
        if(Multi)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var witness=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@doc AND p.id IN(@a,@b) AND p.parent_id IS NULL AND p.stage_src IS NULL AND
                p.area_manual IS NULL AND p.out_of_kp=0
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s WHERE s.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id);
                """,conn,tx);
            witness.Parameters.AddWithValue("@doc",Document);witness.Parameters.AddWithValue("@a",A);witness.Parameters.AddWithValue("@b",B);
            Need(Convert.ToInt64(witness.ExecuteScalar())==2&&SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default).IsSameCompletedCheckpoint(before.Header.Cursor),
                "exact ordinary no-area/act/shipment/movement roots required; no action");
            tx.Commit();
        }
        object? S(string name)=>M(page,name);
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
            Equals(S("_visibleEstimateMode"),"materials")&&S("ScopedMaterialsRequestReady") is true&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(floor);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        string State()=> $"failed={Failed()} ready={Ready()} pending={S("_scopedWritePending")} awaiting={S("_saveAwaitingReadback")} undo={History().Length}";
        void Wait(string phase,Func<bool> current){Program.PumpUntil(()=>Failed()||current(),phase);Need(!Failed()&&current(),phase+" "+State()+" no replay");}
        var session=(Guid)S("_scopedSession")!;Need(session!=Guid.Empty&&!Failed()&&History().Length==0&&History(false).Length==0,"fresh mounted history expected");
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;Wait("open current actual Materials",Ready);
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;var grid=(DataGrid)panel.FindName("MaterialsGrid");
        var grouping=(Button)panel.FindName("MaterialsGroupingButton");var filter=(ComboBox)panel.FindName("MaterialsSystemFilter");
        var initial=(CostMaterialsData)S("_materialsData")!;
        Need(initial.Positions.Count(p=>p.ParentId is null)==431&&(Multi||initial.Positions.Count(p=>p.ParentId is null&&p.SystemId==System)==8)&&
            initial.Positions.Single(p=>p.Id==A) is {ParentId:null,Work:false,IsAreaSummary:false,NativeProcurementId:>0,Fact:null} a&&a.NativeProcurementId==ProcA&&a.Supplier==oldName&&
            initial.Positions.Single(p=>p.Id==B) is {ParentId:null,Work:false,IsAreaSummary:false,NativeProcurementId:>0,Fact:null} b&&b.NativeProcurementId==ProcB&&b.Supplier==(Multi?oldName:newName),
            "exact mounted native supplier leaves differ");
        var expected=MaterialsProjection.PreviewRows(initial,targets.ToHashSet(),p=>p with {Supplier=newName});
        if(Multi)
            Need(Ready()&&Equals(S("_materialsMode"),"kp")&&Equals(S("_materialsSort"),"kp"),"actual ungrouped Materials required; no action");
        else
        {
            var menu=CostTabToolbarChecks.OpenMenu(grouping,()=>((IInvokeProvider)new ButtonAutomationPeer(grouping).GetPattern(PatternInterface.Invoke)!).Invoke());
            var supplierGroup=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041f\u043e \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0443"));
            Need(menu.IsOpen&&supplierGroup.IsEnabled,"real supplier grouping option unavailable");
            ((IInvokeProvider)new MenuItemAutomationPeer(supplierGroup).GetPattern(PatternInterface.Invoke)!).Invoke();
            Wait("actual supplier grouping",()=>Ready()&&Equals(S("_materialsMode"),"sup")&&Equals(S("_materialsSort"),"kp"));
        }
        filter.SelectedItem=filter.Items.Cast<object>().Single(o=>Equals(M(o,"Id"),(long)System));
        Wait("actual system-filtered supplier grouping",Ready);
        Need(Equals(M(filter.SelectedItem,"Id"),(long)System)&&((TextBox)panel.FindName("MaterialsSearch")).Text.Length==0&&
            ((ToggleButton)panel.FindName("MaterialsNoCostToggle")).IsChecked!=true&&((ToggleButton)panel.FindName("MaterialsNoPriceToggle")).IsChecked!=true,"unexpected filter state");
        EstimateView.MaterialsRow[] Rows()=>grid.Items.OfType<EstimateView.MaterialsRow>().ToArray();
        EstimateView.MaterialsRow Row(long id)=>Rows().Single(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub&&r.Source?.ParentId is null);
        string?[] Tiles()=>new[]{"MatTileRevValue","MatTileCostValue","MatTileMarginValue"}.Select(k=>((TextBlock)panel.FindName(k)).Text).ToArray();
        var tiles=Tiles();var col=grid.Columns.Single(c=>Equals(c.Header,"\u041d\u0430\u0438\u043c\u0435\u043d\u043e\u0432\u0430\u043d\u0438\u0435"));
        string Branch(string? name)=>name==oldName?"old":name==newName?"new":"other";
        bool Groups(EstimateView.MaterialsRow[] rows,CostMaterialsData data,bool filtered)
        {
            var groups=MaterialsProjection.SupplierGroups(data.Positions.Where(p=>p.ParentId is null)).ToDictionary(g=>g.Supplier,StringComparer.Ordinal);
            var shown=rows.Where(r=>r.IsSystemHeader&&r.IsGroup).ToArray();
            var expectedGroups=groups.Values.Where(g=>!filtered||g.Members.Any(p=>p.SystemId==System)).ToArray();
            return shown.Length==expectedGroups.Length&&shown.Select(h=>h.SupplierBranch).Distinct(StringComparer.Ordinal).Count()==shown.Length&&shown.All(h=>
                h.SupplierBranch is {} key&&groups.TryGetValue(key,out var g)&&h.MemberIds.Order().SequenceEqual(g.Members.Select(p=>p.Id).Order())&&
                h.CostSumText==(g.Cost!=0m?Money.Format(Money.Round2(g.Cost)):""));
        }
        bool Frame(bool applied)
        {
            var data=applied?expected:initial;var actual=Rows();var rootA=actual.SingleOrDefault(r=>r.PositionId==A&&!r.IsGroup&&!r.IsSystemHeader);
            var rootB=actual.SingleOrDefault(r=>r.PositionId==B&&!r.IsGroup&&!r.IsSystemHeader);
            var ids=data.Positions.Where(p=>p.ParentId is null&&p.SystemId==System).Select(p=>p.Id).Order().ToArray();
            bool groups=Multi?actual.All(r=>!r.IsGroup||r.IsSystemHeader&&r.SupplierBranch is null):
                Groups(actual,data,true)&&Groups(((IEnumerable)S("_materialsBuilt")!).Cast<EstimateView.MaterialsRow>().ToArray(),data,false);
            bool members=actual.Where(r=>r.PositionId>0&&!r.IsGroup&&!r.IsSystemHeader).Select(r=>r.PositionId).Order().SequenceEqual(ids);
            var current=(CostMaterialsData)S("_materialsData")!;var currentA=current.Positions.Single(p=>p.Id==A);var currentB=current.Positions.Single(p=>p.Id==B);
            string want=applied?newName:oldName;
            string wantB=Multi?want:newName;
            bool leaf=rootA is not null&&rootB is not null&&rootA.Supplier==want&&rootA.PendingSupplier==want&&
                rootB.Supplier==wantB&&rootB.PendingSupplier==wantB&&
                (Multi||rootA.Parent?.SupplierBranch==want&&rootB.Parent?.SupplierBranch==wantB)&&
                ReferenceEquals(rootA.Source,currentA)&&ReferenceEquals(rootB.Source,currentB)&&currentA.Supplier==want&&currentB.Supplier==wantB&&
                currentA.NativeProcurementId==ProcA&&currentB.NativeProcurementId==ProcB;
            bool money=Tiles().SequenceEqual(tiles),filterExact=Equals(M(filter.SelectedItem,"Id"),(long)System)&&Equals(S("_materialsMode"),Multi?"kp":"sup")&&Equals(S("_materialsSort"),"kp");
            Console.WriteLine($"TVINS_SUPPLIER_FRAME applied={applied} full_and_visible_groups={groups} exact_visible_leaves={members} a_branch={Branch(rootA?.Parent?.SupplierBranch)} leaf_exact={leaf} money_tiles={money} filter={filterExact} visible_roots={ids.Length}");
            return groups&&members&&leaf&&money&&filterExact;
        }
        Need(Frame(false),"initial supplier grouping or disclosure differs; no action");
        var owner=Window.GetWindow(page)!;ContextMenu? opened=null;bool watching=false;
        EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>
        {if(watching&&sender is ContextMenu m&&ReferenceEquals(m.PlacementTarget,grid))opened=m;}));
        void SelectTargets()
        {
            var selected=targets.Select(Row).ToArray();var row=selected[0];
            owner.Activate();grid.ScrollIntoView(row,col);grid.UpdateLayout();var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("actual leaf not realized");
            if(Multi)grid.UnselectAllCells();GridEditingChecks.Click(cell,1);
            // Real mounted DataGrid multi-cell selection, not an injected writer
            // selection. The same context-menu command sees this actual selection.
            foreach(var other in selected.Skip(1))
            {
                var info=new DataGridCellInfo(other,col);
                if(!grid.SelectedCells.Contains(info))grid.SelectedCells.Add(info);
            }
            var actual=GridSelectionScope.Rows(grid);
            Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&actual.Length==selected.Length&&selected.All(r=>actual.Any(a=>ReferenceEquals(a,r)))&&
                ContextMenuTarget.KeyboardCell(grid).IsValid,"exact physical leaf selection unavailable");
            var gate=typeof(EstimateView).GetMethod("ScopedMaterialsSupplierActionSelection",Members)!.Invoke(page,[targets]) as EstimateView.MaterialsRow[];
            bool gateReady=gate is not null&&gate.Length==selected.Length&&selected.All(r=>gate.Any(a=>ReferenceEquals(a,r)));
            // In the reported multi-select regression still open the real menu
            // when the read-only admission observation refuses: prove absence,
            // not merely the private predicate.
            if(!Multi)Need(gateReady,"actual supplier assignment guard unavailable");
            Console.WriteLine($"TVINS_SUPPLIER_SELECTION multi={Multi} exact_selected={actual.Length} ids={string.Join(",",targets)} keyboard_context=true guard={gateReady}");
            var basis=S("_scopedMaterialsSupplier");var choices=(IReadOnlyList<SqlSupplierChoice>?)M(basis,"Directory");
            Need(choices is not null&&choices.Count==before.Directory.Count&&choices.All(c=>
                c.ProtocolEpoch==Epoch&&before.Directory.TryGetValue(c.Id,out var name)&&c.MatchesNative(c.Id,name)),
                "mounted supplier directory differs from exact native snapshot");
            long[] Matches(string name)=>choices!.Where(c=>string.Equals(c.Name.Trim(),name.Trim(),StringComparison.OrdinalIgnoreCase)).Select(c=>c.Id).Order().ToArray();
            var oldMatches=Matches(oldName);var desiredMatches=Matches(newName);var ambiguousName=before.Directory[Ambiguous];var ambiguousMatches=Matches(ambiguousName);
            bool refused=!SqlSupplierChoice.TryResolveDirectoryName(choices,ambiguousName,out var ambiguous)&&ambiguous is null;
            Console.WriteLine($"TVINS_SUPPLIER_DIRECTORY count={choices!.Count} old_matches={string.Join(",",oldMatches)} desired_matches={string.Join(",",desiredMatches)} ambiguous_matches={string.Join(",",ambiguousMatches)} ambiguous_refused={refused}");
            Need(oldMatches.SequenceEqual([Old])&&desiredMatches.SequenceEqual([Desired])&&ambiguousMatches.SequenceEqual([Ambiguous,51L])&&refused&&
                SqlSupplierChoice.TryResolveDirectoryName(choices,newName,out var desired)&&desired?.Id==Desired&&
                SqlSupplierChoice.TryResolveDirectoryName(choices,oldName,out var old)&&old?.Id==Old,"exact unique existing choices and duplicate-name refusal not admitted");
        }
        void Choose(bool apply)
        {
            SelectTargets();opened=null;watching=true;Exception? dialogError=null;
            try
            {
                var cell=ScopedEnterHarness.VisibleCell(grid,Row(A),col)!;
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
                cell.RaiseEvent(args);Need(args.Handled,"actual keyboard context route not handled");
                if(Multi)
                {
                    var clock=global::System.Diagnostics.Stopwatch.StartNew();
                    Program.PumpUntil(()=>opened is {IsOpen:true}||clock.ElapsedMilliseconds>=2000,"actual multi material context menu");
                }
                else Program.PumpUntil(()=>opened is {IsOpen:true},"actual material context menu");
                var choice=opened?.Items.OfType<MenuItem>().SingleOrDefault(i=>i.Header?.ToString()?.StartsWith("\u041d\u0430\u0437\u043d\u0430\u0447\u0438\u0442\u044c \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0430",StringComparison.Ordinal)==true);
                var actual=GridSelectionScope.Rows(grid);
                bool selectedExactly=actual.Length==targets.Length&&targets.All(id=>actual.Any(r=>ReferenceEquals(r,Row(id))));
                Console.WriteLine($"TVINS_SUPPLIER_MENU multi={Multi} open={opened is {IsOpen:true}} item_present={choice is not null} item_enabled={choice?.IsEnabled==true} exact_selected={selectedExactly} keyboard_context=true");
                if(Multi&&(choice?.IsEnabled!=true||!selectedExactly))
                {
                    Need(History().Length==0&&History(false).Length==0,"refused menu unexpectedly made history");
                    NativeImage(Old,0);
                    throw new InvalidOperationException("actual multi-select context menu assignment refused; J0 exact, never replay");
                }
                Need(choice?.IsEnabled==true,"actual scoped supplier choice disabled");
                CostTabToolbarChecks.OpenModal<PromptDialog>(()=>((IInvokeProvider)new MenuItemAutomationPeer(choice!).GetPattern(PatternInterface.Invoke)!).Invoke(),dialog=>
                {
                    dialog.UpdateLayout();var cancel=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel);
                    try
                    {
                        Need(ReferenceEquals(dialog.Owner,owner)&&dialog.Value==oldName,"actual supplier prompt owner/current value differs");
                        if(apply)
                        {
                            var box=(TextBox)M(dialog,"Box")!;
                            ((IValueProvider)new TextBoxAutomationPeer(box).GetPattern(PatternInterface.Value)!).SetValue(newName);
                            Need(dialog.Value==newName,"exact existing supplier name not selected");
                            var save=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,"\u0421\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c"));
                            Need(save.IsEnabled&&save.IsVisible&&!save.IsCancel&&save.IsDefault==!Multi,"actual explicit supplier Save action or bulk Enter policy differs");
                            ((IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)!).Invoke();
                        }
                        else ((IInvokeProvider)new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke)!).Invoke();
                    }
                    catch(Exception failure){dialogError=failure;if(dialog.IsVisible)((IInvokeProvider)new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke)!).Invoke();}
                });
                if(dialogError is not null)throw new InvalidOperationException("actual supplier prompt action failed; no retry",dialogError);
            }
            finally{watching=false;if(opened is {IsOpen:true})opened.IsOpen=false;}
        }
        void NativeImage(long supplier,long journal)
        {
            var now=Read(cs,nonce);
            Need(now.Header.Journal==journal&&SqlLinkedFinancialGraph.Same(now.Header.Graph,graph)&&now.PositionDigest==before.PositionDigest&&
                now.ProcurementCount==before.ProcurementCount&&now.ProcurementDigest==before.ProcurementDigest&&now.DirectoryDigest==before.DirectoryDigest&&
                now.A.Supplier==supplier&&now.A.Id==ProcA&&now.A.Source.Equals(before.A.Source)&&now.A.Fact.Equals(before.A.Fact)&&
                (Multi? now.B.Supplier==supplier&&now.B.Id==ProcB&&now.B.Source.Equals(before.B.Source)&&now.B.Fact.Equals(before.B.Fact)&&
                    (journal!=0||now.A==before.A&&now.B==before.B):now.B==before.B)&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(now.Header.Cursor),"exact native supplier or other fields/checkpoint differs");
            Console.WriteLine($"TVINS_SUPPLIER_NATIVE supplier_id={supplier} journal={journal} all_positions_exact={Positions} procurement_peers_exact={now.ProcurementCount-targets.Length} graph_cells={graph.Cells.Count} directory_unchanged=true selected_touch_at_changed={!Equals(now.A.TouchAt,before.A.TouchAt)} selected_touch_by_changed={!Equals(now.A.TouchBy,before.A.TouchBy)}");
        }
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,A,B,ProcA,ProcB,Old,Desired,Ambiguous,StartedUtc=DateTime.UtcNow});
        Choose(false);Wait("real supplier Cancel",Ready);Need(History().Length==0&&History(false).Length==0&&Frame(false),"Cancel changed supplier view/history");NativeImage(Old,0);
        var observed=new List<string>();var descriptor=DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(DataGrid));
        EventHandler publication=(_,_)=>
        {
            if(observed.Count>=16)return;var row=Rows().SingleOrDefault(r=>r.PositionId==A&&!r.IsGroup&&!r.IsSystemHeader);
            observed.Add($"TVINS_SUPPLIER_PUBLICATION branch={Branch(row?.Parent?.SupplierBranch)} displayed={Branch(row?.PendingSupplier)} pending={S("_scopedWritePending")} awaiting={S("_saveAwaitingReadback")} history={History().Length} visible={row is not null}");
        };
        descriptor.AddValueChanged(grid,publication);
        try{Choose(true);Wait("actual supplier regroup native confirmation",()=>Ready()&&History().Length==1&&History(false).Length==0);}
        finally{descriptor.RemoveValueChanged(grid,publication);foreach(var note in observed)Console.WriteLine(note);}
        var ops=new HashSet<Guid>();var procTargets=Multi?new[]{before.A,before.B}:new[]{before.A};
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool applied)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;var old=SqlWriteValue.From(applied?Old:Desired);var next=SqlWriteValue.From(applied?Desired:Old);
            Need(cmd.Adapter is SqlProcurementFieldCommand {IsMaterialSupplier:true,Field:SqlProcurementField.Supplier,MaterialSupplierTransition:not null} writer&&
                writer.PositionIds.Order().SequenceEqual(targets.Order())&&cmd.Intent.Changes.Count==2*procTargets.Length&&
                procTargets.All(proc=>cmd.Intent.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,proc.Id,"supplier_id")) is {} main&&
                    main.Expected.Equals(old)&&main.Desired.Equals(next)&&
                    cmd.Intent.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,proc.Id,"source")) is {} source&&
                    source.Expected.Equals(proc.Source)&&source.Desired.Equals(proc.Source))&&
                SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&!step.Result.AlreadyRecorded&&receipt is not null&&receipt.Changes.Count==2*procTargets.Length&&ops.Add(cmd.Intent.OperationId)&&
                receipt.Changes.All(c=>cmd.Intent.Changes.Any(d=>c.Target==d.Target&&c.Before.Equals(d.Expected)&&c.After.Equals(d.Desired))),"exact owned supplier transition receipt missing");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var q=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            q.Parameters.AddWithValue("@op",cmd.Intent.OperationId);q.Parameters.AddWithValue("@session",session);using var r=q.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"durable own supplier receipt differs");
            Console.WriteLine($"TVINS_SUPPLIER_RECEIPT multi={Multi} applied={applied} selected_roots={targets.Length} changes={receipt!.Changes.Count} exact_own=true");
        }
        Receipt(History().Single(),true);NativeImage(Desired,1);bool after=Frame(true);
        // Always restore the fully proved own operation, even if its visual regroup was red.
        CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));Wait("actual own supplier Undo",()=>Ready()&&History().Length==0&&History(false).Length==1);
        Receipt(History(false).Single(),false);NativeImage(Old,2);Need(Frame(false)&&ops.Count==2&&after,"actual supplier regroup display differs; own native Undo restored");
        Console.WriteLine($"TVINS_MATERIALS_SUPPLIER_RESULT real_context_menu=true keyboard_context=true multi={Multi} selected_roots={targets.Length} ungrouped={Multi} cancel_no_write=true existing_supplier=true ambiguous_directory_refused=true exact_full_and_filtered_grouping={!Multi} native_restore=true own_receipts=2 no_new_supplier=true pass=True");return 0;
    }
}