using System.Data;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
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

internal static partial class RuntimeFinalQaPositionTransferChecks
{
    // Real cross-parent placement of a naturally occurring subsection, without
    // rewriting any position's own system or replacing the receipt-backed route.
    private static bool ReparentFreshR=>Environment.GetEnvironmentVariable(Flag)=="9";
    private static bool ReparentFreshS=>Environment.GetEnvironmentVariable(Flag)=="10";
    private static bool WholeSystemOrder=>Environment.GetEnvironmentVariable(Flag)=="11";
    private static bool ProtectedReparent=>Environment.GetEnvironmentVariable(Flag)=="12";
    private static string ReparentDatabase=>ProtectedReparent?"GmcSmetaPilot_Test_Dot_ProtectedSubsectionReparent_20261228V":WholeSystemOrder?"GmcSmetaPilot_Test_Dot_WholeSystemOrder_20261228T":ReparentFreshS?"GmcSmetaPilot_Test_Dot_SubsectionReparent_20261228S":ReparentFreshR?"GmcSmetaPilot_Test_Dot_SubsectionReparent_20261228R":"GmcSmetaPilot_Test_Dot_SubsectionReparent_20261228Q";
    private static string ReparentDeployment=>ProtectedReparent?"b40fdba0081741a08dbcb6880e03af99":WholeSystemOrder?"982c9edcff44459a8eb8a3d0dca23a0b":ReparentFreshS?"3e588cf2dae04300b3e19c3fbe81bdd0":ReparentFreshR?"52699c9b0de240f482c97d349de368e3":"9d3178e6880048d2a719f61ed8d05968";
    private static Guid ReparentGuid=>Guid.Parse(ProtectedReparent?"ccc07f48-6a05-4b2f-b941-36ccbf32dae5":WholeSystemOrder?"2bb7f578-8fe8-41e6-a980-46d634dd85c9":ReparentFreshS?"9b3ce98c-a02e-4f6a-a125-ec8293906bcf":ReparentFreshR?"170fe216-8230-4b40-b0e0-2723a012721e":"41258aa9-405a-4634-a9a3-336d3a2da64a");
    private static Guid ReparentEpoch=>Guid.Parse(ProtectedReparent?"cd03d69e-272c-43bc-b0b3-b32ba2663e93":WholeSystemOrder?"dd6ea2c4-bdbf-46bd-bec9-5918e8db6aba":ReparentFreshS?"52aa5920-9ad8-496f-a7e1-e9c94cecb99f":ReparentFreshR?"0d34aa1b-3b1c-44d5-937f-2e6d38c328a6":"9bdf94ab-7557-4876-9bdd-f21bd5e7b3be");
    private static string ReparentAttempt=>ProtectedReparent?@"D:\GMC-S01-Dot-Cache-20261226\protected-subsection-reparent-db-20261228V\protected-reparent-attempt.json":WholeSystemOrder?@"D:\GMC-S01-Dot-Cache-20261226\whole-system-order-db-20261228T\system-order-attempt.json":ReparentFreshS?@"D:\GMC-S01-Dot-Cache-20261226\subsection-reparent-db-20261228S\subsection-reparent-attempt.json":ReparentFreshR?@"D:\GMC-S01-Dot-Cache-20261226\subsection-reparent-db-20261228R\subsection-reparent-attempt.json":@"D:\GMC-S01-Dot-Cache-20261226\subsection-reparent-db-20261228Q\subsection-reparent-attempt.json";
    private static int ReparentDocument=>ProtectedReparent?24:30072;
    private const int ReparentOwner=1,ReparentPositions=47,ReparentSystems=20;
    private static int? ReparentCompany=>ProtectedReparent?2:null;
    private static long ReparentSource=>ProtectedReparent?1150:42949;
    private static long ReparentOldParent=>ProtectedReparent?1149:42948;
    private static long ReparentNewParent=>ProtectedReparent?1153:42952;
    private static long SelectedSystem=>WholeSystemOrder?ReparentOldParent:ReparentSource;
    private static int OrderFieldCount=>ReparentSystems+(WholeSystemOrder?0:1);
    private static long[] ReparentMembers=>ProtectedReparent?[11410,11411,11412,11413]:[71124,71125,71126,71127];
    private sealed record ReparentNative(CellWriteBaseline Raw,EstimateDocument Dto,SqlWriteFeedCursor Cursor,SqlSectionOrderOriginal? Tree,IReadOnlySet<string> Kinds,long Journal,long[] Counts,CellWriteBaseline? Linked);

    private static int RunSubsectionReparent(EstimateView page,string cs,string nonce)
    {
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");object? M(string n)=>F(page,n);var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
        var col=grid.Columns.Single(c=>c.SortMemberPath=="number"&&c.Visibility==Visibility.Visible&&c.IsReadOnly);
        bool Current()=>main.IsCurrentEstimatePage(ReparentDocument,ReparentOwner,page)&&Equals(M("_scopedSession"),session)&&Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        EstimateDocument Display()=>(EstimateDocument)M("_estimate")!;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Until(Func<bool> ready,string label)
        {
            var sw=Stopwatch.StartNew();try{Program.PumpUntil(()=>Failed()||ready()||sw.Elapsed>TimeSpan.FromSeconds(20),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"SUBSECTION_REPARENT_WAIT {label} idle={Idle()} pending={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} status=<{Named<TextBlock>(main,"StatusText").Text}>");}
            Need(!Failed()&&ready(),label+" failed");
        }
        void ClickActual(Button button){Need(button.IsEnabled&&button.IsVisible,"actual button inaccessible");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
        var seen=new HashSet<Guid>();
        ReparentNative Read((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null)
        {
            SqlRuntimeAdmission.RequireEpoch(ReparentEpoch);using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using(var verify=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid) AND
                EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                verify.Parameters.AddWithValue("@db",ReparentDatabase);verify.Parameters.AddWithValue("@server",Environment.MachineName);verify.Parameters.AddWithValue("@guid",ReparentGuid);
                verify.Parameters.AddWithValue("@deployment",ReparentDeployment);verify.Parameters.AddWithValue("@epoch",ReparentEpoch);Need(verify.ExecuteScalar() is true,"wrong exact native subsection fixture");
            }
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
            // V is explicitly outside the mutating structural identity scope.
            // Use only read-only raw evidence, never that excluded authority.
            var tree=ProtectedReparent?null:SqlSectionOrderOriginal.Read(conn,tx,ReparentDocument,default);
            Need(cursor.ProtocolEpoch==ReparentEpoch&&!cursor.IsPartial&&kinds.Contains(SqlSectionOrderCommand.FixtureKind)&&(ProtectedReparent?tree is null:
                tree is not null&&tree.Identity is {ObjectId:ReparentOwner,Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:"",AnnexNumber:""}&&tree.Identity.ContractId==ReparentDocument&&tree.Identity.CompanyId==ReparentCompany&&tree.ProtocolEpoch==ReparentEpoch),"wrong exact ordinary reparent owner/capability");
            if(step is {} applied)
            {
                var intent=applied.Command.Intent;Need(applied.Command.Adapter is SqlSectionOrderCommand adapter&&adapter.IsSiblingOrder==WholeSystemOrder&&adapter.FixtureNonce==nonce&&tree is not null&&adapter.MatchesReadbackScope(tree)&&intent.AtomicGroupId is not null&&intent.ProtocolEpoch==ReparentEpoch&&
                    SqlWriteReceipt.IsConfirmed(session,intent,applied.Result)&&!applied.Result.AlreadyRecorded&&seen.Add(intent.OperationId)&&intent.Changes.Count==OrderFieldCount&&applied.Result.Receipt!.GeneratedIdentity is null,"exact own typed reparent receipt missing");
                using var durable=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op;",conn,tx);
                durable.Parameters.AddWithValue("@op",intent.OperationId);using var r=durable.ExecuteReader();Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1&&
                    SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent).Changes.SequenceEqual(applied.Result.Receipt!.Changes)&&r.IsDBNull(5)&&!r.Read(),"durable own reparent receipt differs");
            }
            var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,ReparentDocument,default)??throw new InvalidOperationException("missing native original");var dto=EstimateReader.LoadSqlAsync(conn,ReparentDocument,default,tx,includeDiscount:true).GetAwaiter().GetResult();
            // V is a genuine existing procurement-linked subsection and the
            // source of DOP1. Never create an artificial relationship or update
            // a protected peer to make this negative test pass.
            CellWriteBaseline? linked=null;
            if(ProtectedReparent)
            {
                linked=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,1,default)??throw new InvalidOperationException("missing native linked DOP original");
                var h=linked.Snapshot.Rows("contract").Single();var q=raw.Snapshot.Rows("procurement").Single();var source=raw.Snapshot.Rows("contract").Single();
                Need(Id(source)==24&&source["kind"] is "kp"&&Equals(source["object_id"],1L)&&Equals(source["company_id"],2L)&&source["base_contract_id"] is null&&source["agreement_id"] is null&&!SqlFlag.Require(source["locked"])&&
                    Id(h)==1&&h["kind"] is "dop"&&Equals(h["base_contract_id"],24L)&&Equals(h["agreement_id"],1L)&&
                    Id(q)==3287&&Equals(q["position_id"],11410L)&&q["supplier_id"] is null,"wrong genuine protected purchase/legal peer");
            }
            using var counts=new SqlCommand("""
                SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),(SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id<>@doc),
                (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id<>@doc),(SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines),
                (SELECT COUNT_BIG(*) FROM dbo.procurement),(SELECT COUNT_BIG(*) FROM dbo.movements),(SELECT COUNT_BIG(*) FROM dbo.shipment_lines),
                (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE stage_of=@doc OR base_contract_id=@doc),(SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=@doc),
                (SELECT COUNT_BIG(*) FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id WHERE p.system_id=@sub),
                (SELECT COUNT_BIG(*) FROM dbo.movements q JOIN dbo.positions p ON p.id=q.position_id WHERE p.system_id=@sub),
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines q JOIN dbo.positions p ON p.id=q.position_id WHERE p.system_id=@sub),
                (SELECT COUNT_BIG(*) FROM dbo.act_lines q JOIN dbo.positions p ON p.id=q.position_id WHERE p.system_id=@sub),
                (SELECT COUNT_BIG(*) FROM dbo.positions q JOIN dbo.positions p ON p.id=q.stage_src WHERE p.system_id=@sub),
                (SELECT COUNT_BIG(*) FROM dbo.systems WHERE stage_sys_src=@sub);
                """,conn,tx);counts.Parameters.AddWithValue("@doc",ReparentDocument);counts.Parameters.AddWithValue("@sub",ReparentSource);using var reader=counts.ExecuteReader();Need(reader.Read(),"missing native independent counts");var values=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();Need(values.Skip(9).Select((x,index)=>x==(ProtectedReparent&&(index is 0 or 2)?1:0)).All(ok=>ok)&&!reader.Read()&&!reader.NextResult(),"wrong exact protected/native link counts");reader.Close();tx.Commit();return new(raw,dto,cursor,tree,kinds,values[0],values[1..],linked);
        }
        Until(Idle,"first actual ordinary reparent owner");var baseline=Read();var old=baseline.Raw.Snapshot.Rows("systems").ToDictionary(Id);var nativeRows=baseline.Raw.Snapshot.Rows("positions");
        long[] original=Enumerable.Range(checked((int)ReparentOldParent),ReparentSystems).Select(n=>(long)n).ToArray();
        long[] moved=WholeSystemOrder?[ReparentNewParent,ReparentOldParent,ReparentSource,ReparentSource+1,ReparentSource+2,..original.Skip(5)]:[ReparentOldParent,ReparentSource+1,ReparentSource+2,ReparentNewParent,ReparentSource,..original.Skip(5)];
        long? Parent(long id,bool changed)=>id==ReparentSource?(changed&&!WholeSystemOrder?ReparentNewParent:ReparentOldParent):id==ReparentSource+1||id==ReparentSource+2?ReparentOldParent:null;
        int Order(long id,bool changed)=>Array.IndexOf(changed?moved:original,id);
        Need(baseline.Journal==0&&nativeRows.Count==ReparentPositions&&old.Count==ReparentSystems&&old.Keys.ToHashSet().SetEquals(original)&&
            old.All(p=>SameValue(Order(p.Key,false),p.Value["order"])&&SameValue(Parent(p.Key,false),p.Value["parent_id"])&&p.Value["stage_sys_src"] is null)&&
            (ProtectedReparent?baseline.Tree is null:baseline.Tree is {} native&&native.Entries.All(e=>e.Order==Order(e.Id,false)&&e.ParentId==Parent(e.Id,false)&&e.StageSource is null))&&
            nativeRows.Where(p=>Equals(p["system_id"],ReparentSource)).Select(Id).ToHashSet().SetEquals(ReparentMembers)&&
            nativeRows.Where(p=>ReparentMembers.Contains(Id(p))).All(p=>p["parent_id"] is null&&p["stage_src"] is null&&!SqlFlag.Require(p["out_of_kp"]))&&History().Length==0&&History(false).Length==0,"wrong exact natural subsection owner/member shape");
        if(WholeSystemOrder)Need(nativeRows.Where(p=>new long[]{42949,42950,42951}.Contains(SqlInteger.RequireInt64(p["system_id"]))).Count()==12&&
            !nativeRows.Any(p=>Equals(p["system_id"],ReparentOldParent))&&nativeRows.Count(p=>Equals(p["system_id"],ReparentNewParent))==2,"wrong exact whole root/three child member block");
        void Frame(int journal,bool changed,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null)
        {
            var after=Read(step);Need(after.Journal==journal&&after.Kinds.SetEquals(baseline.Kinds)&&after.Counts.SequenceEqual(baseline.Counts)&&after.Raw.Context==baseline.Raw.Context&&after.Raw.ContractId==baseline.Raw.ContractId&&
                M("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(after.Cursor)&&
                (ProtectedReparent?after.Tree is null&&baseline.Tree is null:after.Tree is {} native&&baseline.Tree is {} originalTree&&native.Identity==originalTree.Identity&&native.Entries.All(e=>e.Order==Order(e.Id,changed)&&e.ParentId==Parent(e.Id,changed)&&e.StageSource is null))&&
                Display().Totals==after.Dto.Totals&&after.Dto.Totals==baseline.Dto.Totals&&Display().Rows.Count==after.Dto.Rows.Count&&baseline.Raw.Snapshot.TableNames.ToHashSet().SetEquals(after.Raw.Snapshot.TableNames),"native reparent owner/scope/current financial result differs");
            foreach(var table in baseline.Raw.Snapshot.TableNames)
            {
                var a=baseline.Raw.Snapshot.Rows(table);var b=after.Raw.Snapshot.Rows(table);Need(a.Count==b.Count&&a.Zip(b).All(p=>p.First.Count==p.Second.Count&&p.First.All(f=>p.Second.TryGetValue(f.Key,out var value)&&SameValue(
                    table=="systems"?f.Key switch{"order"=>(object)Order(Id(p.First),changed),"parent_id"=>Parent(Id(p.First),changed),_=>f.Value}:f.Value,value))),"native field outside section parent/order changed: "+table);
            }
            if(ProtectedReparent)
            {
                var before=baseline.Linked!;var linked=after.Linked!;
                Need(before.ContractId==linked.ContractId&&before.Context==linked.Context&&before.Snapshot.TableNames.ToHashSet().SetEquals(linked.Snapshot.TableNames),"protected linked DOP owner changed");
                foreach(var table in before.Snapshot.TableNames)
                {
                    var a=before.Snapshot.Rows(table);var b=linked.Snapshot.Rows(table);
                    Need(a.Count==b.Count&&a.Zip(b).All(p=>p.First.Count==p.Second.Count&&p.First.All(f=>p.Second.TryGetValue(f.Key,out var value)&&SameValue(f.Value,value))),"linked DOP native raw field changed: "+table);
                }
            }
            Need(Display().Rows.Zip(after.Dto.Rows).All(p=>p.First.Id==p.Second.Id&&p.First.Kind==p.Second.Kind&&p.First.SystemId==p.Second.SystemId&&p.First.ParentSystemId==p.Second.ParentSystemId&&p.First.ParentPositionId==p.Second.ParentPositionId&&p.First.SortKey==p.Second.SortKey&&p.First.Name==p.Second.Name&&p.First.Qty==p.Second.Qty&&p.First.Price==p.Second.Price&&p.First.Amount==p.Second.Amount&&p.First.Formulas==p.Second.Formulas&&p.First.PurchasePrice==p.Second.PurchasePrice)&&
                Display().Rows.Where(r=>r.IsSystem).Select(r=>(long)r.SystemId).SequenceEqual(changed?moved:original),"actual mounted tree or recalculated visible sums differ");
            if(step is {} applied)
            {
                var changes=applied.Result.Receipt!.Changes;Need(changes.Count==OrderFieldCount&&changes.Select(c=>c.Target).Distinct().Count()==OrderFieldCount&&changes.All(c=>c.Target.Entity==SqlWriteEntity.System&&old.ContainsKey(c.Target.Id)&&
                    (c.Target.Field switch{"order"=>c.Before.MatchesNative(Order(c.Target.Id,!changed))&&c.After.MatchesNative(Order(c.Target.Id,changed)),
                    "parent_id"=>!WholeSystemOrder&&c.Target.Id==ReparentSource&&c.Before.MatchesNative(Parent(c.Target.Id,!changed))&&c.After.MatchesNative(Parent(c.Target.Id,changed)),_=>false}))&&changes.Count(c=>c.Target.Field=="parent_id")== (WholeSystemOrder?0:1),"wrong exact native complete ranks/parent receipt");
            }
            Console.WriteLine($"SUBSECTION_REPARENT_FRAME journal={journal} moved={changed} rows={nativeRows.Count} systems={old.Count} raw_parent_order_only=true totals_exact=true");
        }
        MenuItem? MoveMenu(bool mustEnable=true)
        {
            Need(Idle(),"subsection owner not idle");var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&!r.IsVirtual&&r.Source.SystemId==SelectedSystem);main.Activate();grid.ScrollIntoView(row,col);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("actual subsection cell missing");GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&grid.SelectedItems.Count==1&&ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentCell.Item,row)&&ContextMenuTarget.KeyboardCell(grid) is {IsValid:true} target&&ReferenceEquals(target.Item,row),"wrong exact selected subsection");
            watchGrid=grid;openedMenu=null;openedCount=0;try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;cell.RaiseEvent(args);Need(args.Handled,"actual subsection context not handled");Program.PumpUntil(()=>openedMenu is not null,"actual subsection context menu");
                Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual subsection popup");
                var menu=openedMenu!.Items.OfType<MenuItem>().SingleOrDefault(i=>Equals(i.Header,"Переместить раздел…"));
                if(mustEnable)Need(menu is {IsEnabled:true},"actual section placement refused "+menu?.ToolTip);
                else Need(menu is null||!menu.IsEnabled,"protected source wrongly offers section placement");return menu;
            }
            finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;cell.Focus();}
        }
        void Choose(bool accept)
        {
            var menu=MoveMenu()!;SectionPickerDialog? observed=null;Exception? error=null;
            CostTabToolbarChecks.OpenModal<SectionPickerDialog>(()=>menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menu)),dialog=>
            {
                try
                {
                    Need(observed is null&&ReferenceEquals(dialog.Owner,main)&&dialog.Title=="Переместить раздел…","wrong actual subsection picker");observed=dialog;
                    var box=CostTabToolbarChecks.Walk<ComboBox>(dialog).Single(b=>b.IsVisible);var choices=box.Items.Cast<object>().Select(o=>(long)F(o,"Id")!).ToArray();
                    var buttons=CostTabToolbarChecks.Walk<Button>(dialog).Where(b=>b.IsVisible).ToArray();var cancel=buttons.Single(b=>b.IsCancel);var go=buttons.Single(b=>!b.IsCancel);
                    long[] wanted=WholeSystemOrder?original.Skip(4).ToArray():[ReparentSource+1,ReparentSource+2,..original.Skip(4)];Need(choices.SequenceEqual(wanted)&&dialog.SelectedSectionId is null&&!go.IsEnabled&&cancel.IsEnabled,"wrong actual native cross-parent picker exact choices/default");
                    if(accept){box.SelectedItem=box.Items.Cast<object>().Single(o=>(long)F(o,"Id")! == ReparentNewParent);Need(dialog.SelectedSectionId==ReparentNewParent&&go.IsEnabled,"wrong exact chosen new parent");}
                    Console.WriteLine($"SUBSECTION_REPARENT_PICKER accept={accept} exact_choices={choices.Length} selected={dialog.SelectedSectionId}");
                    // The picker Cancel has IsCancel, not a Click handler. Reuse
                    // the real automation-peer invocation from position transfer.
                    ((IInvokeProvider)new ButtonAutomationPeer(accept?go:cancel).GetPattern(PatternInterface.Invoke)!).Invoke();
                }
                catch(Exception ex){error=ex;if(ReferenceEquals(dialog.Owner,main)&&dialog.IsVisible)dialog.Close();}
            });
            if(error is not null)throw error;
            Need(observed is not null&&!observed.IsVisible,"actual subsection picker did not close");
        }
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Settle(bool atUndo)
        {
            bool Done()=>Idle()&&History(atUndo) is [var step]&&History(!atUndo).Length==0&&step.Command.Adapter is SqlSectionOrderCommand adapter&&adapter.IsSiblingOrder==WholeSystemOrder&&!seen.Contains(step.Command.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&(atUndo?undo.IsEnabled:redo.IsEnabled);
            Until(Done,"actual own subsection history settled");return History(atUndo).Single();
        }
        Frame(0,false);using(var attempt=new FileStream(ReparentAttempt,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(attempt,new{ReparentDatabase,ReparentGuid,ReparentDeployment,ReparentEpoch,ReparentDocument,ReparentSource,ReparentOldParent,ReparentNewParent,SelectedSystem,WholeSystemOrder,StartedUtc=DateTime.UtcNow});
        if(ProtectedReparent)
        {
            // The existing legacy DOP-to-KP relationship excludes structural
            // authority before any writer is offered. Test the actual menu only.
            Need(M("_scopedStructureIdentity") is null,"protected source unexpectedly has structural authority");
            var unavailable=MoveMenu(mustEnable:false);Until(Idle,"actual protected subsection menu unavailable");
            Frame(0,false);Need(History().Length==0&&History(false).Length==0&&!undo.IsEnabled&&!redo.IsEnabled&&M("_scopedUnresolved") is null,"protected unavailable command created history/recovery");
            Console.WriteLine($"PROTECTED_SUBSECTION_MENU_REFUSAL_RESULT actual_context=true menu_present={unavailable is not null} menu_enabled=false structural_authority_absent=true writer_not_invoked=true linked_dop_raw_unchanged=true source_raw_unchanged=true journal=0");return 0;
        }
        Choose(false);Until(Idle,"actual subsection picker cancel");Frame(0,false);Need(History().Length==0&&History(false).Length==0,"Cancel created local history");
        Choose(true);Frame(1,true,Settle(true));ClickActual(undo);Frame(2,false,Settle(false));ClickActual(redo);Frame(3,true,Settle(true));ClickActual(undo);Frame(4,false,Settle(false));
        Need(seen.Count==4,"distinct exact own structural receipts missing");
        Console.WriteLine(WholeSystemOrder?"WHOLE_SYSTEM_ORDER_RESULT actual_cancel=true actual_root_and_three_subsections=true own_undo_redo=true native_parent_ids_untouched=true native_positions_untouched=true exact_original_restored=true journal=4":
            "SUBSECTION_REPARENT_RESULT actual_cancel=true actual_cross_parent=true own_undo_redo=true native_positions_untouched=true exact_original_restored=true journal=4");return 0;
    }
}
