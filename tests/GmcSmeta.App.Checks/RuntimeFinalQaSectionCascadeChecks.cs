using System.Data;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaPositionTransferChecks
{
    // R40.01-04 genuine creation and non-reversible cascade, limited to a
    // new root/child and their own newly inserted ordinary blank positions.
    private static string CascadeDatabase=>ExistingSubsectionRequested?"GmcSmetaPilot_Test_Dot_SubsectionDelete_20261228P":"GmcSmetaPilot_Test_Dot_SectionCascade_20261228M";
    private static string CascadeDeployment=>ExistingSubsectionRequested?"ec43b57ef2f04983b836c878506f3758":"fa9a8fabc09e4e6bbce5279f3afb18c3";
    private static Guid CascadeGuid=>Guid.Parse(ExistingSubsectionRequested?"6c931d12-86cf-4ffa-a3e2-60d4b342ad22":"04d4abfe-5142-4aca-b0d7-106bd55a729d");
    private static Guid CascadeEpoch=>Guid.Parse(ExistingSubsectionRequested?"e650f62f-c4d6-4d88-9c54-9e0d16f91ccc":"a7fb1826-21fa-4862-a9e6-99345a9bfc21");
    private static int CascadeDocument=>ExistingSubsectionRequested?30072:30073;
    private static int CascadeOwner=>ExistingSubsectionRequested?1:10020;
    private static int? CascadeCompany=>ExistingSubsectionRequested?null:2;
    private static int CascadePositions=>ExistingSubsectionRequested?47:12;
    private const long CascadeOriginalSystem=42968,ExistingParent=42948,ExistingTarget=42949,ExistingSiblingA=42950,ExistingSiblingB=42951;
    private static readonly long[] ExistingRows=[71124,71125,71126,71127];
    private static string CascadeAttempt=>ExistingSubsectionRequested?@"D:\GMC-S01-Dot-Cache-20261226\subsection-delete-db-20261228P\subsection-delete-attempt.json":@"D:\GMC-S01-Dot-Cache-20261226\section-create-delete-db-20261228M\section-cascade-attempt.json";
    private const string CascadeRootName="S01 QA R40 root",CascadeChildName="S01 QA R40 subsection";
    private sealed record CascadeNative(CellWriteBaseline Raw,EstimateDocument Dto,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds,long Journal,long[] Counts);
    private sealed record CascadeReceipt(Guid Operation,byte[] Hash,byte[] Receipt,byte[] Generated);
    private static int RunSectionCascade(EstimateView page,string cs,string nonce)
    {
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");object? M(string n)=>F(page,n);var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
        bool Current()=>main.IsCurrentEstimatePage(CascadeDocument,CascadeOwner,page)&&Equals(M("_scopedSession"),session)&&Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Quiescent()=>Current()&&!Failed()&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        bool Idle()=>Quiescent()&&page.CanTransferDocument;
        EstimateDocument Display()=>(EstimateDocument)M("_estimate")!;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Until(Func<bool> ready,string label)
        {
            try{Program.PumpUntil(()=>Failed()||ready(),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"SECTION_CASCADE_WAIT {label} idle={Idle()} recovery={page.HasCellRecovery} status=<{Named<TextBlock>(main,"StatusText").Text}>");}
            Need(!Failed()&&ready(),label+" failed");
        }
        void ClickActual(Button button){Need(button.IsEnabled&&button.IsVisible,"actual button inaccessible");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
        var seen=new HashSet<Guid>();
        void VerifyIdentity(SqlConnection conn,SqlTransaction tx)
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);SqlRuntimeAdmission.RequireEpoch(CascadeEpoch);
            using var check=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid) AND
                EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx);check.Parameters.AddWithValue("@db",CascadeDatabase);check.Parameters.AddWithValue("@server",Environment.MachineName);check.Parameters.AddWithValue("@guid",CascadeGuid);
            check.Parameters.AddWithValue("@deployment",CascadeDeployment);check.Parameters.AddWithValue("@epoch",CascadeEpoch);Need(check.ExecuteScalar() is true,"wrong exact native section lifecycle fixture");
        }
        CascadeReceipt NextReceipt(int expected)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);VerifyIdentity(conn,tx);
            using var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations;",conn,tx);
            var records=new List<CascadeReceipt>();using(var r=cmd.ExecuteReader())while(r.Read())
            {
                Need(r.GetGuid(1)==session&&r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&!r.IsDBNull(6),"native section operation not a confirmed generated own receipt");
                records.Add(new(r.GetGuid(0),(byte[])r.GetValue(2),(byte[])r.GetValue(5),(byte[])r.GetValue(6)));
            }
            Need(records.Count==expected&&records.Count(x=>!seen.Contains(x.Operation))==1,"not one unique native journal receipt per actual gesture");var next=records.Single(x=>!seen.Contains(x.Operation));Need(seen.Add(next.Operation),"operation replay");tx.Commit();return next;
        }
        SqlWriteReceipt Decode(CascadeReceipt native,SqlWriteIntent intent)
        {
            Need(native.Operation==intent.OperationId&&intent.ClientSessionId==session&&intent.ProtocolEpoch==CascadeEpoch&&native.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"actual submitted typed command fingerprint differs");
            return new SqlWriteReceipt(intent,SqlWriteReceiptCodec.Decode(native.Receipt,intent).Changes){GeneratedIdentity=native.Generated};
        }
        CascadeNative Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);VerifyIdentity(conn,tx);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,CascadeDocument,default);
            Need(cursor.ProtocolEpoch==CascadeEpoch&&!cursor.IsPartial&&identity is {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:"",AnnexNumber:""}&&identity.ContractId==CascadeDocument&&identity.ObjectId==CascadeOwner&&identity.CompanyId==CascadeCompany&&identity.ProtocolEpoch==CascadeEpoch&&
                kinds.Contains(SqlSectionCreateCommand.FixtureKind)&&kinds.Contains(SqlRootPositionInsertCommand.FixtureKind)&&kinds.Contains(SqlSchema32NoteCommand.CommandKind)&&SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default)&&!kinds.Contains("fixture32_kp_copy"),"wrong actual native ordinary section admission");
            var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,CascadeDocument,default)??throw new InvalidOperationException("missing native section baseline");var dto=EstimateReader.LoadSqlAsync(conn,CascadeDocument,default,tx,includeDiscount:true).GetAwaiter().GetResult();
            using var counts=new SqlCommand("""
              SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),(SELECT COUNT_BIG(*) FROM dbo.contracts),
              (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id<>@doc),(SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id<>@doc),
              (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines),(SELECT COUNT_BIG(*) FROM dbo.procurement),
              (SELECT COUNT_BIG(*) FROM dbo.movements),(SELECT COUNT_BIG(*) FROM dbo.shipment_lines),
              (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE stage_of=@doc OR base_contract_id=@doc),(SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=@doc);
              """,conn,tx);counts.Parameters.AddWithValue("@doc",CascadeDocument);using var r=counts.ExecuteReader();Need(r.Read(),"native independent counts absent");var values=Enumerable.Range(0,r.FieldCount).Select(r.GetInt64).ToArray();Need(!r.Read()&&!r.NextResult()&&values[^1]==0&&values[^2]==0,"wrong exact native independent owner counts");r.Close();tx.Commit();return new(raw,dto,cursor,kinds,values[0],values[1..]);
        }
        Until(Idle,"first ordinary section lifecycle publication");var baseline=Read();var oldPositions=baseline.Raw.Snapshot.Rows("positions").ToDictionary(Id);var oldSystems=baseline.Raw.Snapshot.Rows("systems").ToDictionary(Id);
        Need(baseline.Journal==0&&oldPositions.Count==CascadePositions&&!baseline.Raw.Snapshot.Rows("procurement").Any()&&History().Length==0&&History(false).Length==0,"not the exact fresh native section source");
        if(ExistingSubsectionRequested)
        {
            // Naturally occurring source hierarchy; no test-only business DML.
            Need(oldSystems.Count==20&&oldSystems.Keys.ToHashSet().SetEquals(Enumerable.Range(42948,20).Select(id=>(long)id))&&
                oldSystems.All(p=>Equals(p.Value["order"],(int)(p.Key-ExistingParent))&&p.Value["stage_sys_src"] is null&&
                    (p.Key is ExistingTarget or ExistingSiblingA or ExistingSiblingB?Equals(p.Value["parent_id"],ExistingParent):p.Value["parent_id"] is null))&&
                oldPositions.Values.Where(p=>Equals(p["system_id"],ExistingTarget)).Select(Id).ToHashSet().SetEquals(ExistingRows)&&
                ExistingRows.Select((id,index)=>oldPositions.TryGetValue(id,out var p)&&Equals(p["order"],index)&&p["parent_id"] is null&&p["stage_src"] is null&&!SqlFlag.Require(p["out_of_kp"])).All(ok=>ok)&&
                new[]{ExistingSiblingA,ExistingSiblingB}.All(id=>oldPositions.Values.Count(p=>Equals(p["system_id"],id))==4),"wrong natural subsection, parent or sibling membership");
        }
        else Need(oldSystems.Count==1&&oldSystems.ContainsKey(CascadeOriginalSystem)&&Equals(oldSystems[CascadeOriginalSystem]["order"],0)&&oldSystems[CascadeOriginalSystem]["parent_id"] is null&&
            oldPositions.Values.All(p=>Equals(p["system_id"],CascadeOriginalSystem)&&p["parent_id"] is null&&p["stage_src"] is null),"not the exact untouched twelve-row source");
        long rootId=0,subId=0,rowRoot=0,rowSub=0;int journal=0;
        bool SameRow(Dictionary<string,object?> before,Dictionary<string,object?> after)=>before.Count==after.Count&&before.All(p=>after.TryGetValue(p.Key,out var value)&&SameValue(p.Value,value));
        void Frame(bool deleted=false)
        {
            var actual=Read();var positions=actual.Raw.Snapshot.Rows("positions").ToDictionary(Id);var sections=actual.Raw.Snapshot.Rows("systems").ToDictionary(Id);
            var newSections=deleted?Array.Empty<long>():new[]{rootId,subId}.Where(id=>id>0).ToArray();var newRows=deleted?Array.Empty<long>():new[]{rowRoot,rowSub}.Where(id=>id>0).ToArray();
            bool subRemoved=ExistingSubsectionRequested&&deleted;
            var retainedPositions=oldPositions.Where(p=>!subRemoved||!ExistingRows.Contains(p.Key)).ToArray();
            var retainedSystems=oldSystems.Where(p=>!subRemoved||p.Key!=ExistingTarget).ToArray();
            bool SameSection(Dictionary<string,object?> before,Dictionary<string,object?> after)=>
                !subRemoved?SameRow(before,after):before.Count==after.Count&&before.All(p=>after.TryGetValue(p.Key,out var value)&&
                    (p.Key=="order"?SameValue(checked((int)SqlInteger.RequireInt64(p.Value))-(Id(before)>ExistingTarget?1:0),value):SameValue(p.Value,value)));
            Need(actual.Journal==journal&&actual.Kinds.SetEquals(baseline.Kinds)&&actual.Counts.SequenceEqual(baseline.Counts)&&actual.Raw.Context==baseline.Raw.Context&&Current()&&
                M("_scopedCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(actual.Cursor)&&Display().Totals==actual.Dto.Totals&&Display().Rows.Count==actual.Dto.Rows.Count&&
                retainedPositions.All(p=>positions.TryGetValue(p.Key,out var row)&&SameRow(p.Value,row))&&retainedSystems.All(p=>sections.TryGetValue(p.Key,out var row)&&SameSection(p.Value,row))&&
                positions.Count==retainedPositions.Length+newRows.Length&&sections.Count==retainedSystems.Length+newSections.Length&&
                positions.Keys.Except(oldPositions.Keys).ToHashSet().SetEquals(newRows)&&sections.Keys.Except(oldSystems.Keys).ToHashSet().SetEquals(newSections),"native scope/checkpoint or original exact image changed");
            Need(baseline.Raw.Snapshot.TableNames.ToHashSet().SetEquals(actual.Raw.Snapshot.TableNames),"native table shape changed");
            foreach(var table in baseline.Raw.Snapshot.TableNames.Where(t=>t is not ("positions" or "systems")))
            {var before=baseline.Raw.Snapshot.Rows(table);var after=actual.Raw.Snapshot.Rows(table);Need(before.Count==after.Count&&before.Zip(after).All(p=>SameRow(p.First,p.Second)),"native unrelated table changed "+table);}
            foreach(long id in newSections)
            {
                var section=sections[id];Need(Equals(section["contract_id"],(long)CascadeDocument)&&Equals(section["name"],id==rootId?CascadeRootName:CascadeChildName)&&Equals(section["order"],id==rootId?1:2)&&
                    (id==rootId?section["parent_id"] is null:Equals(section["parent_id"],rootId))&&section["smr_amount"] is null&&Equals(section["heading"],"")&&Equals(section["source_num"],"")&&section["stage_sys_src"] is null,"created exact section shape/parent differs");
            }
            foreach(long id in newRows)
            {
                var p=positions[id];Need(Equals(p["system_id"],id==rowRoot?rootId:subId)&&p["parent_id"] is null&&Equals(p["order"],0)&&Equals(p["name"],"")&&Equals(p["unit"],"шт")&&Equals(p["qty"],1d)&&Equals(p["price"],0d)&&p["purchase_price"] is null,"new native blank root values differ");
            }
            (RowKind Kind,int Id) Key(EstimateRow row)=>(row.Kind,row.IsSystem?row.SystemId:row.Id);
            var visible=Display().Rows.ToDictionary(Key);Need(actual.Dto.Rows.All(row=>visible.TryGetValue(Key(row),out var same)&&same.SystemId==row.SystemId&&same.ParentPositionId==row.ParentPositionId&&same.ParentSystemId==row.ParentSystemId&&same.Name==row.Name&&same.Qty==row.Qty&&same.Price==row.Price&&same.PurchasePrice==row.PurchasePrice&&same.Note==row.Note&&same.Formulas==row.Formulas),"native and visible section/position DTO differ");
            Console.WriteLine($"SECTION_CASCADE_FRAME journal={journal} deleted={deleted} sections={sections.Count} positions={positions.Count} original_raw_exact=true");
        }
        MenuItem SectionMenu(long id,string caption)
        {
            Need(Idle(),"section lifecycle owner not idle");var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&!r.IsVirtual&&r.Source.SystemId==id);
            var col=grid.Columns.Single(c=>c.SortMemberPath=="number"&&c.Visibility==Visibility.Visible&&c.IsReadOnly);main.Activate();grid.ScrollIntoView(row,col);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("actual heading cell not realized");GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&grid.SelectedItems.Count==1&&ReferenceEquals(grid.SelectedItem,row)&&ContextMenuTarget.KeyboardCell(grid) is {IsValid:true} target&&ReferenceEquals(target.Item,row),"actual selected heading focus/identity differs");
            watchGrid=grid;openedMenu=null;openedCount=0;try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;cell.RaiseEvent(args);Need(args.Handled,"actual section context route not handled");Program.PumpUntil(()=>openedMenu is not null,"actual section popup");
                Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual selected section popup");var item=openedMenu!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,caption));Need(item.IsEnabled&&ReferenceEquals(grid.SelectedItem,row),"actual section command refused: "+caption+" "+item.ToolTip);return item;
            }
            finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;cell.Focus();}
        }
        void Routed(MenuItem menu){Need(menu.IsEnabled,"actual context item inaccessible");menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menu));}
        void CreatePrompt(long anchor,bool subsection,string name,bool accept)
        {
            var menu=SectionMenu(anchor,subsection?"Добавить подраздел в систему":"Добавить систему");bool confirmed=false;
            CostTabToolbarChecks.OpenModal<PromptDialog>(()=>Routed(menu),dialog=>
            {
                Need(!confirmed&&ReferenceEquals(dialog.Owner,main)&&dialog.Title==(subsection?"Новый подраздел":"Новая система")&&dialog.RawValue=="","wrong exact owned creation prompt");
                var box=CostTabToolbarChecks.Walk<TextBox>(dialog).Single();Need(AutomationProperties.GetName(box)==(subsection?"Наименование подраздела":"Наименование системы"),"wrong actual heading field");
                box.Text=name;var buttons=CostTabToolbarChecks.Walk<Button>(dialog).ToArray();Need(buttons.Single(b=>Equals(b.Content,"Отмена")).IsCancel,"create must support Cancel");confirmed=true;ClickActual(buttons.Single(b=>Equals(b.Content,accept?"Сохранить":"Отмена")));
            });Need(confirmed,"actual owned creation prompt absent");
        }
        Frame();using(var attempt=new FileStream(CascadeAttempt,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(attempt,new{CascadeDatabase,CascadeGuid,CascadeDeployment,CascadeEpoch,CascadeDocument,CascadeOwner,StartedUtc=DateTime.UtcNow});
        if(ExistingSubsectionRequested)
        {
            string name=(string)oldSystems[ExistingTarget]["name"]!;
            DeletePrompt(ExistingTarget,name,false);Until(Idle,"actual existing subsection cancel");Frame();
            DeletePrompt(ExistingTarget,name,true);Until(()=>Idle()&&!Display().Rows.Any(r=>r.SystemId==ExistingTarget),"actual permanent subsection deletion settled");
            VerifyDeletedReceipt(NextReceipt(++journal),ExistingTarget,[ExistingTarget],ExistingRows);
            Frame(deleted:true);Need(History().Length==0&&History(false).Length==0&&!undo.IsEnabled&&!redo.IsEnabled&&seen.Count==1&&
                Display().Rows.Any(r=>r.IsSystem&&r.SystemId==ExistingParent)&&new[]{ExistingSiblingA,ExistingSiblingB}.All(id=>
                    Display().Rows.Any(r=>r.IsSystem&&r.SystemId==id&&r.ParentSystemId==ExistingParent)),"subsection deletion changed surviving parent/siblings or invented Undo");
            Console.WriteLine($"SUBSECTION_DELETE_RESULT actual_cancel=true actual_subsection=true parent={ExistingParent} siblings={ExistingSiblingA},{ExistingSiblingB} preserved=true retained_native_raw_exact=true irreversible_no_undo=true journal={journal} removed_subsection={ExistingTarget} removed_rows={string.Join(",",ExistingRows)}");return 0;
        }
        long CreateSection(long anchor,bool subsection,string name)
        {
            var original=M("_scopedSystemCreateOriginal") as SqlSectionCreateCommand.Original??throw new InvalidOperationException("missing published exact create basis");
            CreatePrompt(anchor,subsection,name,false);Until(Idle,"actual section creation cancel");Frame();
            CreatePrompt(anchor,subsection,name,true);Until(()=>Idle()&&Display().Rows.Any(r=>r.IsSystem&&r.Name==name),"confirmed actual created section present");
            var native=NextReceipt(++journal);var command=new SqlSectionCreateCommand(nonce,original,native.Operation,session,name,anchor,subsection);var receipt=Decode(native,command.Intent);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);VerifyIdentity(conn,tx);var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,CascadeDocument,default);
            var id=command.ReadConfirmedSystem(conn,tx,identity,receipt,default);tx.Commit();Need(History().Length==0&&History(false).Length==0&&!undo.IsEnabled&&!redo.IsEnabled&&SqlWriteGeneratedIds.Decode(native.Generated,command.Intent,nonce,1).Single()==id,"creation unexpectedly acquired unsupported history or generated ID changed");return id;
        }
        rootId=CreateSection(CascadeOriginalSystem,false,CascadeRootName);Frame();subId=CreateSection(rootId,true,CascadeChildName);Frame();
        long AddBlank(long system,int ownCount)
        {
            var item=SectionMenu(system,"Добавить строку");Routed(item);Until(()=>Quiescent()&&History().Length==ownCount,"actual protected blank position in new system");
            var step=History()[^1];var native=NextReceipt(++journal);Need(step.Command.Adapter is SqlRootPositionInsertCommand root&&!root.RemovesRoot&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result),"actual blank setup receipt missing");
            var receipt=Decode(native,step.Command.Intent);Need(receipt.Changes.SequenceEqual(step.Result.Receipt!.Changes)&&step.Result.Receipt.GeneratedIdentity is {} artifact&&artifact.SequenceEqual(native.Generated),"actual blank setup receipt differs from journal");
            long id;using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {VerifyIdentity(conn,tx);var terminal=((SqlRootPositionInsertCommand)step.Command.Adapter).ReadReceiptValues(conn,tx,default,out id);Need(step.Command.Intent.Changes.All(c=>terminal.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired))&&SqlWriteGeneratedIds.Decode(native.Generated,step.Command.Intent,nonce,1).Single()==id,"exact blank setup terminal generated ID differs");tx.Commit();}
            // Do not create a new edit: close only the pristine generated-name
            // editor posted by the real insertion readback, as in blank-insert QA.
            var barrier=grid.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{}));Program.PumpUntil(()=>Failed()||barrier.Status is DispatcherOperationStatus.Completed or DispatcherOperationStatus.Aborted,"generated-name dispatch");Need(!Failed()&&barrier.Status==DispatcherOperationStatus.Completed,"generated-name dispatch changed");Until(Quiescent,"generated name editor settled");
            if(GridEditInteraction.EditingCellContent(grid) is {} editing)
            {
                Need(grid.CurrentCell.Item is EditableEstimateRow row&&row.Id==id&&!row.IsVirtual&&row.Source.Name==""&&grid.CurrentCell.Column?.SortMemberPath=="name"&&GridEditInteraction.FindTextEditor(editing) is {Text:""}&&ReferenceEquals(editing.DataContext,row),"non-pristine generated editor; do not cancel");Need(grid.CancelEdit(DataGridEditingUnit.Cell)&&GridEditInteraction.FinishIdleRowEdit(grid),"pristine name cancel failed");
            }
            else if(GridEditInteraction.HasPendingEdit(grid))Need(grid.CurrentCell.Item is EditableEstimateRow pending&&pending.Id==id&&pending.Source.Name==""&&GridEditInteraction.FinishIdleRowEdit(grid),"stray non-pristine row edit");
            Until(Idle,"ordinary owner idle after pristine name");return id;
        }
        rowRoot=AddBlank(rootId,1);Frame();rowSub=AddBlank(subId,2);Frame();
        void DeletePrompt(long target,string name,bool accept)
        {
            var item=SectionMenu(target,"Удалить");bool confirmed=false;
            CostTabToolbarChecks.OpenModal<DeletePositionsDialog>(()=>Routed(item),dialog=>
            {
                string text=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(dialog).Select(t=>t.Text));var cancel=Named<Button>(dialog,"CancelButton");var delete=Named<Button>(dialog,"DeleteButton");
                Need(!confirmed&&ReferenceEquals(dialog.Owner,main)&&dialog.Title=="Удаление раздела"&&text.Contains($"Удалить раздел «{name}»?",StringComparison.Ordinal)&&text.Contains("и подразделы",StringComparison.Ordinal)&&text.Contains("Это действие нельзя отменить.",StringComparison.Ordinal)&&cancel.IsDefault&&cancel.IsCancel&&!delete.IsDefault,"wrong actual permanent section cascade prompt/default");confirmed=true;ClickActual(accept?delete:cancel);
            });Need(confirmed,"actual cascade confirmation absent");
        }
        void VerifyDeletedReceipt(CascadeReceipt deletedReceipt,long target,long[] systems,long[] positions)
        {
            var request=new SqlWriteGeneratedIds.RequestIdentity(deletedReceipt.Operation,session,CascadeEpoch,Convert.ToHexString(deletedReceipt.Hash));
            var removed=SqlWriteGeneratedIds.Decode(deletedReceipt.Generated,request,nonce,systems.Length+positions.Length,firstNamespaceCount:systems.Length);
            Need(removed.Take(systems.Length).SequenceEqual(systems)&&removed.Skip(systems.Length).SequenceEqual(positions.Order()),"native receipt retired different section/position closure");
            // The irreversible action has no local history step. Verify actual
            // durable header/target and exact deleted outcome rather than inventing
            // a new intent or an inverse for it.
            using var stream=new MemoryStream(deletedReceipt.Receipt,false);using var reader=new BinaryReader(stream);
            Need(SqlWriteBinaryCodec.MatchesJournalIdentity(reader,SqlWriteReceiptCodec.Version,deletedReceipt.Operation,session,null,request.RequestFingerprint)&&
                SqlWriteBinaryCodec.ReadJournalCount(reader,SqlWriteBinaryCodec.MinTargetSize+2,1)==1&&SqlWriteBinaryCodec.Target(reader)==new SqlWriteTarget(SqlWriteEntity.System,target,"section_deletion"),"wrong durable irreversible section receipt target");
            var digest=SqlWriteBinaryCodec.Scalar(reader).Value as string;Need(digest is {Length:64}&&digest.All(Uri.IsHexDigit)&&SqlWriteBinaryCodec.Scalar(reader).MatchesNative("deleted")&&stream.Position==stream.Length,"wrong irreversible section receipt digest/outcome");
        }
        DeletePrompt(rootId,CascadeRootName,false);Until(Idle,"actual permanent delete cancel");Frame();
        DeletePrompt(rootId,CascadeRootName,true);Until(()=>Idle()&&!Display().Rows.Any(r=>r.SystemId==rootId||r.SystemId==subId),"actual irreversible native root cascade settled");
        VerifyDeletedReceipt(NextReceipt(++journal),rootId,[rootId,subId],[rowRoot,rowSub]);
        Frame(deleted:true);Need(History().Length==0&&History(false).Length==0&&!undo.IsEnabled&&!redo.IsEnabled&&seen.Count==5,"irreversible section cascade acquired unsupported inverse or missing receipts");
        Console.WriteLine($"SECTION_CASCADE_RESULT actual_create_root=true actual_create_subsection=true actual_create_cancel=true actual_blank_setup=true actual_delete_cancel=true actual_root_cascade=true exact_native_original_restored=true irreversible_no_undo=true journal={journal} root={rootId} subsection={subId} rows={rowRoot},{rowSub}");return 0;
    }
}
