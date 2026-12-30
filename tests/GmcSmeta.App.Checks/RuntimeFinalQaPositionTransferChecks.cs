using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Actual ordinary KP keyboard row menu -> SectionPickerDialog -> existing
// typed cross-system transfer -> own toolbar Undo, on exact private source.
internal static partial class RuntimeFinalQaPositionTransferChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_POSITION_TRANSFER_ONLY",ManifestFlag="GMC_INPUT_POSITION_MOVE_MANIFEST";
    private static bool PromoteRequested=>Environment.GetEnvironmentVariable(Flag) is "2" or "3";
    private static bool ExistingSubsectionRequested=>Environment.GetEnvironmentVariable(Flag)=="7";
    private static bool SectionCascadeRequested=>Environment.GetEnvironmentVariable(Flag) is "4" or "7";
    private static bool MultiSourceRequested=>Environment.GetEnvironmentVariable(Flag)=="5";
    private static bool SectionRenameRequested=>Environment.GetEnvironmentVariable(Flag)=="6";
    private static bool AfterSiblingRequested=>Environment.GetEnvironmentVariable(Flag)=="13";
    private static bool SubsectionReparentRequested=>Environment.GetEnvironmentVariable(Flag) is "8" or "9" or "10" or "11" or "12" or "13";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1"||PromoteRequested||SectionCascadeRequested||MultiSourceRequested||SectionRenameRequested||SubsectionReparentRequested;
    private sealed record MoveFixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch);
    private static readonly MoveFixture LegacyMove=new("GmcSmetaPilot_Test_Dot_FinalQA_PositionTransfer_20261227A",
        Guid.Parse("d86bbb52-6add-49eb-b822-22eaa984dec2"),"c5b32495ea4549099b48839bee556fd9",Guid.Parse("8abcad90-9a76-46b3-92b5-b44142443ec2"));
    private static MoveFixture? moveFixture;
    private static MoveFixture MoveTarget=>moveFixture??LegacyMove;
    private static string Database=>MoveTarget.Database;
    private static Guid DatabaseGuid=>MoveTarget.DatabaseGuid;
    private static string Deployment=>MoveTarget.Deployment;
    private static Guid Epoch=>MoveTarget.Epoch;
    private const int Document=30072,ObjectId=1,Positions=47,Systems=20;
    private static long Destination=>MultiSourceRequested?42952:42959;
    private static long[] Selected=>MultiSourceRequested?[71146,71160]:[71138,71140];
    private static IReadOnlyDictionary<long,long[]> SourceRoots=>MultiSourceRequested
        ?new Dictionary<long,long[]>{{42959,[71146,71147,71148,71149,71150]},{42966,[71160,71161,71162,71163,71164]}}
        :new Dictionary<long,long[]>{{42953,[71138,71139,71140]}};
    private static long[] DestinationRoots=>MultiSourceRequested?[71136,71137]:[71146,71147,71148,71149,71150];
    private static long DestinationLast=>DestinationRoots[^1];
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",MultiSourceRequested?$"position-move-{DatabaseGuid:N}-attempt.json":"finalQAPositionTransferA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static DataGrid? watchGrid;
    private static ContextMenu? openedMenu;
    private static int openedCount;
    static RuntimeFinalQaPositionTransferChecks()=>EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
        new RoutedEventHandler((sender,_)=>{if(watchGrid is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watchGrid))
            {openedMenu=menu;openedCount++;}}),true);
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_POSITION_TRANSFER: "+why+"; no replay");}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        var path=Environment.GetEnvironmentVariable(ManifestFlag)??"";
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES","exact disposable position transfer selector required");
        if(AfterSiblingRequested)
        {
            RequireAfterSiblingTarget(path,catalog,guid,deployment,epoch,document);return;
        }
        if(SubsectionReparentRequested)
        {
            Need(path.Length==0&&catalog==ReparentDatabase&&guid==ReparentGuid&&deployment==ReparentDeployment&&epoch==ReparentEpoch&&
                document==ReparentDocument&&!File.Exists(ReparentAttempt),"exact fresh ordinary subsection reparent fixture");return;
        }
        if(SectionRenameRequested)
        {
            Need(path.Length==0&&catalog==RenameDatabase&&guid==RenameGuid&&deployment==RenameDeployment&&epoch==RenameEpoch&&
                document==RenameDocument&&!File.Exists(RenameAttempt),"exact fresh ordinary renamed section fixture");return;
        }
        if(SectionCascadeRequested)
        {
            Need(path.Length==0&&catalog==CascadeDatabase&&guid==CascadeGuid&&deployment==CascadeDeployment&&epoch==CascadeEpoch&&
                document==CascadeDocument&&!File.Exists(CascadeAttempt),"exact fresh ordinary cascade fixture");return;
        }
        if(PromoteRequested)
        {
            Need(path.Length==0&&catalog==PromoteDatabase&&guid==PromoteGuid&&deployment==PromoteDeployment&&epoch==PromoteEpoch&&
                document==PromoteDocument&&!File.Exists(PromoteAttempt),"exact fresh ordinary promotion fixture");return;
        }
        var target=LegacyMove;
        if(MultiSourceRequested)
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Path.IsPathFullyQualified(path)&&
                !path.StartsWith("\\\\",StringComparison.Ordinal)&&System.Text.RegularExpressions.Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_PositionMove_[0-9a-f]{12}\z"),
                "explicit local isolated natural multi-source manifest required");
            target=JsonSerializer.Deserialize<MoveFixture>(File.ReadAllText(path))??throw new InvalidDataException("Invalid multi-source move manifest");
            Need(target.DatabaseGuid!=Guid.Empty&&target.Epoch!=Guid.Empty&&Guid.TryParseExact(target.Deployment,"N",out var nonce)&&
                nonce!=Guid.Empty&&nonce.ToString("N")==target.Deployment,"exact native manifest identity required");
        }
        else Need(path.Length==0,"legacy transfer cannot use a multi-source manifest");
        Need(catalog==target.Database&&guid==target.DatabaseGuid&&deployment==target.Deployment&&epoch==target.Epoch&&
            document==Document&&(moveFixture is null||moveFixture==target),"exact reviewed ordinary position transfer fixture");
        moveFixture=target;Need(!File.Exists(AttemptPath),"position transfer fixture consumed");
    }
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual control "+name);
    private static long Id(Dictionary<string,object?> row)=>SqlInteger.RequireInt64(row["id"]);
    private static bool SameValue(object? a,object? b)=>a switch
    {
        double d=>b is double e&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(e),
        float f=>b is float g&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(g),
        byte[] raw=>b is byte[] other&&raw.SequenceEqual(other),
        _=>Equals(a,b)
    };
    private sealed record Image(SqlPositionTransferOriginal Native,CellWriteBaseline Raw,EstimateDocument Dto,
        SqlWriteFeedCursor Cursor,long Journal,IReadOnlySet<string> Kinds);

    private static Image Read(string cs,string nonce)
    {
        SqlRuntimeAdmission.RequireEpoch(Epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
              EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
              AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
            THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);verify.Parameters.AddWithValue("@deployment",Deployment);
            verify.Parameters.AddWithValue("@epoch",Epoch);
            Need(verify.ExecuteScalar() is true,"wrong native database/deployment");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial&&kinds.Contains(SqlPositionTransferCommand.FixtureKind)&&
            !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_kp_rate_transfer")&&
            !kinds.Contains("fixture32_area_by_system")&&!kinds.Contains("fixture32_empty_kp_to_trash"),"wrong standard native capability");
        var native=SqlPositionTransferOriginal.Read(conn,tx,Document);
        Need(native.Identity is {ContractId:Document,ObjectId:ObjectId,CompanyId:null,Kind:"kp",Schema32Fixture:true,
             Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,AnnexNumber:""}&&native.Identity.ProtocolEpoch==Epoch&&
             native.Rows.Count==Positions&&native.Sections.Count==Systems&&native.Sections.All(s=>s.StageSource is null)&&
             native.Rows.All(r=>r.StageSource is null),"wrong exact ordinary native owner/tree");
        var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,Document,default)??
            throw new InvalidOperationException("exact native raw owner absent");
        var dto=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        using var check=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
              (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE stage_of=@doc OR base_contract_id=@doc),
              (SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=@doc),
              (SELECT COUNT_BIG(*) FROM dbo.positions q WHERE q.parent_id IN(@first,@second)),
              (SELECT COUNT_BIG(*) FROM dbo.positions q WHERE q.stage_src IN(@first,@second)),
              (SELECT COUNT_BIG(*) FROM dbo.procurement q WHERE q.position_id IN(@first,@second)),
              (SELECT COUNT_BIG(*) FROM dbo.act_lines q WHERE q.position_id IN(@first,@second)),
              (SELECT COUNT_BIG(*) FROM dbo.movements q WHERE q.position_id IN(@first,@second)),
              (SELECT COUNT_BIG(*) FROM dbo.shipment_lines q WHERE q.position_id IN(@first,@second));
            """,conn,tx);
        check.Parameters.AddWithValue("@doc",Document);check.Parameters.AddWithValue("@first",Selected[0]);check.Parameters.AddWithValue("@second",Selected[1]);
        using var r=check.ExecuteReader();
        Need(r.Read(),"missing exact independent selected links");
        var journal=r.GetInt64(0);
        Need(Enumerable.Range(1,8).All(i=>r.GetInt64(i)==0)&&!r.Read()&&!r.NextResult(),"selected cross-system move has protected native dependency");
        r.Close();tx.Commit();
        return new(native,raw,dto,cursor,journal,kinds);
    }

    private static bool RawMatches(CellWriteBaseline before,CellWriteBaseline actual,
        IReadOnlyDictionary<long,EstimateDragPlan.PositionAssignment> expected)
    {
        if(before.ContractId!=actual.ContractId||before.Context!=actual.Context||
            !before.Snapshot.TableNames.ToHashSet().SetEquals(actual.Snapshot.TableNames))return false;
        foreach(var table in before.Snapshot.TableNames)
        {
            var a=before.Snapshot.Rows(table);var b=actual.Snapshot.Rows(table);
            if(a.Count!=b.Count)return false;
            for(int i=0;i<a.Count;i++)
            {
                var old=a[i];var now=b[i];
                if(old.Count!=now.Count)return false;
                foreach(var field in old)
                {
                    if(!now.TryGetValue(field.Key,out var value))return false;
                    object? requested=field.Value;
                    if(table=="positions"&&expected.TryGetValue(Id(old),out var assignment))
                    {
                        if(field.Key=="system_id")requested=assignment.SystemId;
                        else if(field.Key=="order")requested=assignment.Order;
                    }
                    if(!SameValue(requested,value))return false;
                }
            }
        }
        return true;
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        if(SubsectionReparentRequested)
        {
            try{return RunSubsectionReparent(page,cs,nonce);}
            catch(Exception ex) when(File.Exists(ReparentAttempt))
            {Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);return 1;}
        }
        if(SectionRenameRequested)
        {
            try{return RunChangedSectionRename(page,cs,nonce);}
            catch(Exception ex) when(File.Exists(RenameAttempt))
            {Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);return 1;}
        }
        if(SectionCascadeRequested)
        {
            try{return RunSectionCascade(page,cs,nonce);}
            catch(Exception ex) when(File.Exists(CascadeAttempt))
            {Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);return 1;}
        }
        if(PromoteRequested)
        {
            try{return RunPromote(page,cs,nonce);}
            catch(Exception ex) when(File.Exists(PromoteAttempt))
            {Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);return 1;}
        }
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        object? M(string n)=>F(page,n);
        var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var undo=Named<Button>(page,"UndoButton");
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            !page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Until(Func<bool> done,string reason)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Failed()||done()||clock.Elapsed>TimeSpan.FromSeconds(15),reason);
            Need(!Failed()&&done(),reason+" current="+Current()+" idle="+Idle()+" nested="+page.HasNestedCacheActivity+
                " status="+Named<TextBlock>(main,"StatusText").Text);
        }
        Until(Idle,"clean actual owner");
        var baseline=Read(cs,nonce);
        var initial=baseline.Native.Rows.ToDictionary(r=>r.Id,r=>new EstimateDragPlan.PositionAssignment(r.Id,r.SystemId,r.Order));
        long[] Roots(SqlPositionTransferOriginal n,long system)=>n.Rows.Where(r=>r.SystemId==system&&r.ParentId is null)
            .OrderBy(r=>r.Order).ThenBy(r=>r.Id).Select(r=>r.Id).ToArray();
        var sourceRoots=SourceRoots;
        Need(baseline.Journal==0&&History().Length==0&&History(false).Length==0&&
            sourceRoots.All(s=>Roots(baseline.Native,s.Key).SequenceEqual(s.Value))&&Roots(baseline.Native,Destination).SequenceEqual(DestinationRoots)&&
            Selected.All(id=>baseline.Native.Rows.Single(r=>r.Id==id) is {ParentId:null,Outside:not true})&&
            baseline.Raw.Snapshot.Rows("contract").Single()["m2_mode"] is "", "exact selected/retained source and destination basis");
        // Two different source sections, in actual document order, not click order.
        if(MultiSourceRequested)Need(Selected.Select(id=>initial[id].SystemId).SequenceEqual(sourceRoots.Keys)&&
            baseline.Native.Sections.Where(s=>sourceRoots.ContainsKey(s.Id)).OrderBy(s=>s.Order).Select(s=>s.Id).SequenceEqual(sourceRoots.Keys),
            "exact distinct source section order differs");
        var plan=baseline.Native.Plan(Selected,Destination,DestinationLast);
        var moved=plan.Assignments.ToDictionary(r=>r.Id);
        Need(plan.Changed&&plan.MovedRoots.SequenceEqual(Selected)&&moved.Count==Positions&&
            initial.All(pair=>sourceRoots.ContainsKey(pair.Value.SystemId)||pair.Value.SystemId==Destination||moved[pair.Key]==pair.Value)&&
            Selected.All(id=>moved[id].SystemId==Destination)&&sourceRoots.All(s=>s.Value.Where(id=>!Selected.Contains(id)).All(id=>moved[id].SystemId==s.Key)),
            "exact only touched section assignments");
        // Independent root placement, not a row label or receipt inferred order.
        var expectedSources=sourceRoots.ToDictionary(s=>s.Key,s=>s.Value.Where(id=>!Selected.Contains(id)).ToArray());
        var expectedDestination=DestinationRoots.Concat(Selected).ToArray();
        Need(expectedSources.All(s=>s.Value.Select((id,i)=>moved[id].Order==i).All(x=>x))&&
            expectedDestination.Select((id,i)=>moved[id].Order==i).All(x=>x),"exact append/root compaction differs");

        long[] ShownRoots(long system)=>grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsSub&&r.Source.SystemId==system)
            .Select(r=>(long)r.Id).ToArray();
        Image Frame(int journal,bool changed)
        {
            var expected=changed?moved:initial;var actual=Read(cs,nonce);
            Need(actual.Journal==journal&&actual.Kinds.SetEquals(baseline.Kinds)&&baseline.Native.MatchesReadbackScope(actual.Native)&&
                actual.Native.Rows.All(r=>expected[r.Id].SystemId==r.SystemId&&expected[r.Id].Order==r.Order)&&RawMatches(baseline.Raw,actual.Raw,expected)&&
                M("_scopedCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(actual.Cursor)&&M("_estimate") is EstimateDocument shown&&
                shown.Totals==actual.Dto.Totals&&actual.Dto.Totals==baseline.Dto.Totals&&shown.ContractId==Document&&shown.Rows.Count==actual.Dto.Rows.Count&&
                shown.NativePositionOrders?.Count==Positions&&shown.NativePositionOrders.All(p=>expected[p.Key].SystemId==p.Value.SystemId&&expected[p.Key].Order==p.Value.Order),
                "exact native assigned order/membership/raw collateral/visible owner readback differs");
            Need(sourceRoots.All(s=>ShownRoots(s.Key).SequenceEqual(changed?expectedSources[s.Key]:s.Value))&&
                ShownRoots(Destination).SequenceEqual(changed?expectedDestination:DestinationRoots),"actual grid touched section root sequences differ");
            Console.WriteLine($"FINAL_QA_POSITION_TRANSFER_FRAME journal={journal} moved={changed} physical={actual.Native.Rows.Count} "+
                $"source_roots={string.Join(",",sourceRoots.Keys.Select(s=>ShownRoots(s).Length))} destination_roots={ShownRoots(Destination).Length} totals_exact=true");
            return actual;
        }
        Frame(0,false);
        EditableEstimateRow[] Rows()=>Selected.Select(id=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem&&!r.IsSub&&!r.IsAreaSummary)).ToArray();
        bool SelectedExact()=>grid.SelectedItems.OfType<EditableEstimateRow>().Select(r=>(long)r.Id).ToHashSet().SetEquals(Selected)&&grid.SelectedItems.Count==Selected.Length;
        MenuItem OpenMenu()
        {
            var rows=Rows();var column=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible);
            main.Activate();grid.ScrollIntoView(rows[0],column);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,rows[0],column)??throw new InvalidOperationException("actual selected root not realized");
            GridEditingChecks.Click(cell,1);Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,rows[0]),"actual row selection failed");
            grid.SelectedItems.Add(rows[1]);
            Need(SelectedExact()&&ReferenceEquals(grid.CurrentItem,rows[0])&&ContextMenuTarget.KeyboardCell(grid).IsValid,"exact current keyboard selection missing");
            watchGrid=grid;openedMenu=null;openedCount=0;
            try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
                cell.RaiseEvent(args);Need(args.Handled,"actual keyboard context route not handled");
                Until(()=>openedMenu is not null,"actual position row context menu");
                Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual row popup");
                var move=openedMenu!.Items.OfType<MenuItem>().Single(i=>i.InputGestureText=="Ctrl+M");
                Need(move.IsEnabled&&SelectedExact(),"actual move to another system unavailable");
                return move;
            }
            finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;cell.Focus();}
        }
        Directory.CreateDirectory(Path.GetDirectoryName(AttemptPath)!);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,Selected,Sources=sourceRoots.Keys,Destination,DestinationLast,Session=session,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
        void Choose(bool accept)
        {
            var menu=OpenMenu();Need(SelectedExact(),"closing popup changed selected roots");
            SectionPickerDialog? seen=null;Exception? error=null;var sw=Stopwatch.StartNew();
            CostTabToolbarChecks.OpenModal<SectionPickerDialog>(()=>menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),dialog=>
            {
                try
                {
                    Need(ReferenceEquals(dialog.Owner,main),"foreign position destination dialog");
                    seen=dialog;
                    var box=CostTabToolbarChecks.Walk<ComboBox>(dialog).Single(b=>b.IsVisible);
                    var ids=box.Items.Cast<object>().Select(o=>(long)F(o,"Id")!).ToArray();
                    var buttons=CostTabToolbarChecks.Walk<Button>(dialog).Where(b=>b.IsVisible).ToArray();
                    var cancel=buttons.Single(b=>b.IsCancel);var go=buttons.Single(b=>!b.IsCancel);
                    var expectedChoices=baseline.Native.Sections.Where(s=>MultiSourceRequested||!sourceRoots.ContainsKey(s.Id)).Select(s=>s.Id).ToArray();
                    Need(dialog.SelectedSectionId is null&&!go.IsEnabled&&cancel.IsEnabled&&ids.Length==expectedChoices.Length&&
                        ids.ToHashSet().SetEquals(expectedChoices),
                        "native picker choice/source exclusion/default differs");
                    if(accept)
                    {
                        box.SelectedItem=box.Items.Cast<object>().Single(o=>(long)F(o,"Id")! == Destination);
                        Need(dialog.SelectedSectionId==Destination&&go.IsEnabled,"actual selected destination differs");
                    }
                    var button=accept?go:cancel;
                    ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
                }
                catch(Exception ex){error=ex;if(ReferenceEquals(dialog.Owner,main)&&dialog.IsVisible)dialog.Close();}
            });
            if(error is not null)throw error;
            Need(seen is not null,"actual destination picker did not appear");
            Until(()=>!seen!.IsVisible&&Idle()&&(!accept||History().Length==1),"actual picker decision/confirmed settlement");
            Console.WriteLine($"FINAL_QA_POSITION_TRANSFER_PICKER accept={accept} settled_ms={sw.Elapsed.TotalMilliseconds:F2}");
        }
        Choose(false);var canceled=Frame(0,false);
        Need(canceled.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&History().Length==0&&History(false).Length==0,"Cancel changed native checkpoint/history");
        var ops=new HashSet<Guid>();
        void Confirm((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,
            IReadOnlyDictionary<long,EstimateDragPlan.PositionAssignment> old,IReadOnlyDictionary<long,EstimateDragPlan.PositionAssignment> next)
        {
            var cmd=step.Command;var intent=cmd.Intent;var receipt=step.Result.Receipt;
            Need(cmd.Adapter is SqlPositionTransferCommand transfer&&transfer.FixtureNonce==nonce&&intent.AtomicGroupId is not null&&
                SqlWriteReceipt.IsConfirmed(session,intent,step.Result)&&receipt is not null&&receipt.GeneratedIdentity is null&&
                ops.Add(intent.OperationId)&&receipt.Changes.Count==Positions*2&&
                receipt.Changes.Select(c=>c.Target).Distinct().Count()==Positions*2&&receipt.Changes.All(c=>
                    old.TryGetValue(c.Target.Id,out var prior)&&next.TryGetValue(c.Target.Id,out var after)&&
                    c.Target.Entity==SqlWriteEntity.Position&&(c.Target.Field switch{
                        "system_id"=>c.Before.MatchesNative(prior.SystemId)&&c.After.MatchesNative(after.SystemId),
                        "order"=>c.Before.MatchesNative(prior.Order)&&c.After.MatchesNative(after.Order),_=>false})),
                "wrong exact own complete position transfer receipt");
            var durable=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,intent);
            Need(SqlWriteReceipt.IsConfirmed(session,intent,durable)&&durable.Receipt!.Changes.SequenceEqual(receipt!.Changes),"durable transfer receipt differs");
            Console.WriteLine($"FINAL_QA_POSITION_TRANSFER_RECEIPT op={intent.OperationId:D} fields={receipt!.Changes.Count} exact=true");
        }
        Choose(true);Confirm(History().Single(),initial,moved);Frame(1,true);
        var redo=Named<Button>(page,"RedoButton");
        double Inverse(bool ownUndo,int journal)
        {
            var button=ownUndo?undo:redo;
            Until(()=>Idle()&&button.IsEnabled&&History(ownUndo).Length==1,"actual own transfer history available");
            var clock=Stopwatch.StartNew();CostTabToolbarChecks.Click(button);
            Until(()=>Idle()&&History(ownUndo).Length==0&&History(!ownUndo).Length==1,"actual own transfer history confirmed");
            Confirm(History(!ownUndo).Single(),ownUndo?moved:initial,ownUndo?initial:moved);Frame(journal,!ownUndo);
            return clock.Elapsed.TotalMilliseconds;
        }
        var undoMs=Inverse(true,2);
        if(MultiSourceRequested){Inverse(false,3);Inverse(true,4);}
        int expectedOps=MultiSourceRequested?4:2;
        Need(ops.Count==expectedOps,"distinct own receipts absent");
        Console.WriteLine($"FINAL_QA_POSITION_TRANSFER_RESULT actual_cancel=true actual_context_menu=true actual_move=true actual_undo=true "+
            $"multi_source={MultiSourceRequested} actual_redo={MultiSourceRequested} doc={Document} sources={string.Join(",",sourceRoots.Keys)} destination={Destination} selected={string.Join(",",Selected)} "+
            $"all_raw_restored=true positions={Positions} systems={Systems} journal={expectedOps} distinct={ops.Count} undo_ms={undoMs:F2}");
        return 0;
    }
}
