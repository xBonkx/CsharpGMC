using System.Data;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaPositionTransferChecks
{
    // Real changed section names, unlike the read-only Cancel/no-op probe.
    // Two distinct ordinary native headings, one F2 and one context action.
    private const string RenameDatabase="GmcSmetaPilot_Test_Dot_SectionRename_20261228N",RenameDeployment="28e4ba1b24aa42368f959d0b66bd4cbe";
    private static readonly Guid RenameGuid=Guid.Parse("6e7747b4-7804-4b4d-be3b-822bc7a42e92"),RenameEpoch=Guid.Parse("8e199d9a-3012-436b-9156-898eceba2d34");
    private const int RenameDocument=20069,RenameOwner=10019,RenameCompany=2,RenamePositions=22;
    private const long RenameA=32767,RenameB=32768;
    private const string RenameAttempt=@"D:\GMC-S01-Dot-Cache-20261226\section-rename-db-20261228N\rename-attempt.json";
    private const string RenameNewA="S01 QA changed section A",RenameNewB="S01 QA changed section B";
    private sealed record RenamedNative(CellWriteBaseline Raw,EstimateDocument Dto,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds,long Journal,long[] Counts);
    private static int RunChangedSectionRename(EstimateView page,string cs,string nonce)
    {
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");object? M(string n)=>F(page,n);var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");var col=grid.Columns.Single(c=>c.SortMemberPath=="name"&&c.Visibility==Visibility.Visible);
        bool Current()=>main.IsCurrentEstimatePage(RenameDocument,RenameOwner,page)&&Equals(M("_scopedSession"),session)&&Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Until(Func<bool> ready,string label)
        {
            try{Program.PumpUntil(()=>Failed()||ready(),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"CHANGED_SECTION_RENAME_WAIT {label} idle={Idle()} recovery={page.HasCellRecovery} status=<{Named<TextBlock>(main,"StatusText").Text}>");}
            Need(!Failed()&&ready(),label+" failed");
        }
        void ClickActual(Button button){Need(button.IsEnabled&&button.IsVisible,"actual button inaccessible");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
        var seen=new HashSet<Guid>();
        RenamedNative Read((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null)
        {
            SqlRuntimeAdmission.RequireEpoch(RenameEpoch);using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using(var verify=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid) AND
                EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                verify.Parameters.AddWithValue("@db",RenameDatabase);verify.Parameters.AddWithValue("@server",Environment.MachineName);verify.Parameters.AddWithValue("@guid",RenameGuid);
                verify.Parameters.AddWithValue("@deployment",RenameDeployment);verify.Parameters.AddWithValue("@epoch",RenameEpoch);Need(verify.ExecuteScalar() is true,"wrong exact native rename fixture");
            }
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,RenameDocument,default);
            Need(cursor.ProtocolEpoch==RenameEpoch&&!cursor.IsPartial&&identity is {ContractId:RenameDocument,ObjectId:RenameOwner,CompanyId:RenameCompany,Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:"",AnnexNumber:""}&&identity.ProtocolEpoch==RenameEpoch&&kinds.Contains(SqlSectionRenameCommand.FixtureKind),"wrong native ordinary rename owner/capability");
            if(step is {} applied)
            {
                var intent=applied.Command.Intent;Need(applied.Command.Adapter is SqlSectionRenameCommand&&intent.ProtocolEpoch==RenameEpoch&&SqlWriteReceipt.IsConfirmed(session,intent,applied.Result)&&seen.Add(intent.OperationId)&&intent.Changes.Count==1,"exact own typed rename receipt missing");
                var change=intent.Changes.Single();Need(change.Target.Entity==SqlWriteEntity.System&&change.Target.Id is RenameA or RenameB&&change.Target.Field=="name"&&applied.Result.Receipt!.GeneratedIdentity is null,"rename must write only exact native heading and not generate IDs");
                using(var cmd=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op;",conn,tx))
                {
                    cmd.Parameters.AddWithValue("@op",intent.OperationId);using var r=cmd.ExecuteReader();Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1&&
                        SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent).Changes.SequenceEqual(applied.Result.Receipt!.Changes)&&r.IsDBNull(5)&&!r.Read(),"durable own heading receipt differs");
                }
                var native=SqlSectionRenameOriginal.Read(conn,tx,RenameDocument,change.Target.Id,default,schema32Fixture:true);Need(((SqlSectionRenameCommand)applied.Command.Adapter).MatchesReadbackScope(native)&&change.Desired.MatchesNative(native.Name),"native rename readback owner/parent/order/name differs");
            }
            var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,RenameDocument,default)??throw new InvalidOperationException("missing native original");var dto=EstimateReader.LoadSqlAsync(conn,RenameDocument,default,tx,includeDiscount:true).GetAwaiter().GetResult();
            using var counts=new SqlCommand("""
                SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),(SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id<>@doc),
                (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id<>@doc),(SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines),
                (SELECT COUNT_BIG(*) FROM dbo.procurement),(SELECT COUNT_BIG(*) FROM dbo.movements),(SELECT COUNT_BIG(*) FROM dbo.shipment_lines),
                (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE stage_of=@doc OR base_contract_id=@doc),(SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=@doc);
                """,conn,tx);counts.Parameters.AddWithValue("@doc",RenameDocument);using var reader=counts.ExecuteReader();Need(reader.Read(),"missing native independent counts");var values=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();Need(values[^1]==0&&values[^2]==0&&!reader.Read()&&!reader.NextResult(),"wrong exact native independent owner counts");reader.Close();tx.Commit();return new(raw,dto,cursor,kinds,values[0],values[1..]);
        }
        Until(Idle,"first actual two-section ordinary owner");var before=Read();var old=before.Raw.Snapshot.Rows("systems").ToDictionary(Id);var positions=before.Raw.Snapshot.Rows("positions");
        Need(before.Journal==0&&old.Count==2&&old.Keys.ToHashSet().SetEquals([RenameA,RenameB])&&old.Values.All(s=>s["parent_id"] is null&&s["stage_sys_src"] is null)&&Equals(old[RenameA]["order"],0)&&Equals(old[RenameB]["order"],1)&&positions.Count==RenamePositions&&History().Length==0&&History(false).Length==0,"wrong exact unchanged native rename source");
        string nameA=(string)old[RenameA]["name"]!,nameB=(string)old[RenameB]["name"]!;Need(nameA!=nameB&&nameA!=RenameNewA&&nameB!=RenameNewB,"native original heading names differ");
        EstimateRow Shown(long id)=>((EstimateDocument)M("_estimate")!).Rows.Single(r=>r.IsSystem&&r.SystemId==id);
        void Frame(int journal,string wantedA,string wantedB,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null)
        {
            var after=Read(step);Need(after.Journal==journal&&after.Kinds.SetEquals(before.Kinds)&&after.Counts.SequenceEqual(before.Counts)&&before.Raw.ContractId==after.Raw.ContractId&&before.Raw.Context==after.Raw.Context&&before.Raw.Snapshot.TableNames.ToHashSet().SetEquals(after.Raw.Snapshot.TableNames)&&
                M("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(after.Cursor)&&M("_estimate") is EstimateDocument display&&display.Totals==after.Dto.Totals&&after.Dto.Totals==before.Dto.Totals&&display.Rows.Count==after.Dto.Rows.Count&&Shown(RenameA).Name==wantedA&&Shown(RenameB).Name==wantedB,"actual current native rename publication/totals differ");
            foreach(var table in before.Raw.Snapshot.TableNames)
            {
                var original=before.Raw.Snapshot.Rows(table);var actual=after.Raw.Snapshot.Rows(table);Need(original.Count==actual.Count&&original.Zip(actual).All(p=>p.First.Count==p.Second.Count&&p.First.All(f=>p.Second.TryGetValue(f.Key,out var value)&&SameValue(table=="systems"&&f.Key=="name"?(Id(p.First)==RenameA?wantedA:wantedB):f.Value,value))),"native field outside selected exact heading names changed: "+table);
            }
            Need(grid.Items.OfType<EditableEstimateRow>().Any(r=>r.IsSystem&&r.Source.SystemId==RenameA&&r.Name==wantedA)&&grid.Items.OfType<EditableEstimateRow>().Any(r=>r.IsSystem&&r.Source.SystemId==RenameB&&r.Name==wantedB),"actual mounted heading names differ");
            Console.WriteLine($"CHANGED_SECTION_RENAME_FRAME journal={journal} native_name_only=true A_changed={wantedA!=nameA} B_changed={wantedB!=nameB}");
        }
        DataGridCell SelectHeading(long id)
        {
            Need(Idle(),"native heading owner not idle");var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&!r.IsVirtual&&r.Source.SystemId==id);main.Activate();grid.ScrollIntoView(row,col);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("actual heading name cell missing");GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&grid.SelectedItems.Count==1&&ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentCell.Item,row)&&ContextMenuTarget.KeyboardCell(grid) is {IsValid:true} target&&ReferenceEquals(target.Item,row)&&ReferenceEquals(target.Column,col),"actual selected heading not exact");return cell;
        }
        void Gesture(DataGridCell cell,bool keyboard)
        {
            if(keyboard)
            {
                var source=PresentationSource.FromVisual(cell)??throw new InvalidOperationException("actual heading keyboard surface absent");var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.F2){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                cell.RaiseEvent(key);if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;cell.RaiseEvent(key);}Need(key.Handled,"actual F2 not handled");return;
            }
            watchGrid=grid;openedMenu=null;openedCount=0;MenuItem menu;try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;cell.RaiseEvent(args);Need(args.Handled,"actual heading context not handled");Program.PumpUntil(()=>openedMenu is not null,"actual heading popup");
                Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual heading popup");menu=openedMenu!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Переименовать систему")&&i.InputGestureText=="F2");Need(menu.IsEnabled,"actual context Rename refused");
            }
            finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;cell.Focus();}
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menu));
        }
        void Prompt(long id,string original,string desired,bool keyboard,bool accept)
        {
            var cell=SelectHeading(id);bool asked=false;CostTabToolbarChecks.OpenModal<PromptDialog>(()=>Gesture(cell,keyboard),dialog=>
            {
                Need(!asked&&ReferenceEquals(dialog.Owner,main)&&dialog.Title=="Переименовать раздел"&&dialog.RawValue==original,"wrong exact original native heading prompt");var box=CostTabToolbarChecks.Walk<TextBox>(dialog).Single();Need(AutomationProperties.GetName(box)=="Наименование раздела","wrong actual heading field");var buttons=CostTabToolbarChecks.Walk<Button>(dialog).ToArray();Need(buttons.Single(b=>Equals(b.Content,"Отмена")).IsCancel,"actual cancel missing");box.Text=desired;asked=true;ClickActual(buttons.Single(b=>Equals(b.Content,accept?"Сохранить":"Отмена")));
            });Need(asked,"actual heading prompt absent");
        }
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Settle(bool atUndo,int undos,int redos,long id,string expectedOld,string expectedNew)
        {
            bool Done()=>Idle()&&History().Length==undos&&History(false).Length==redos&&History(atUndo) is {Length:>0} list&&list[^1].Command.Adapter is SqlSectionRenameCommand&&
                !seen.Contains(list[^1].Command.Intent.OperationId)&&list[^1].Command.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.System,id,"name")&&change.Expected.MatchesNative(expectedOld)&&change.Desired.MatchesNative(expectedNew)&&
                SqlWriteReceipt.IsConfirmed(session,list[^1].Command.Intent,list[^1].Result)&&(atUndo?undo.IsEnabled:redo.IsEnabled);
            Until(Done,"actual own heading history settled");return History(atUndo)[^1];
        }
        Frame(0,nameA,nameB);using(var attempt=new FileStream(RenameAttempt,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(attempt,new{RenameDatabase,RenameGuid,RenameDeployment,RenameEpoch,RenameDocument,RenameA,RenameB,StartedUtc=DateTime.UtcNow});
        Prompt(RenameA,nameA,RenameNewA,true,false);Until(Idle,"actual F2 cancel");Frame(0,nameA,nameB);
        Prompt(RenameA,nameA,RenameNewA,true,true);Frame(1,RenameNewA,nameB,Settle(true,1,0,RenameA,nameA,RenameNewA));
        Prompt(RenameB,nameB,RenameNewB,false,true);Frame(2,RenameNewA,RenameNewB,Settle(true,2,0,RenameB,nameB,RenameNewB));
        ClickActual(undo);Frame(3,RenameNewA,nameB,Settle(false,1,1,RenameB,RenameNewB,nameB));
        ClickActual(undo);Frame(4,nameA,nameB,Settle(false,0,2,RenameA,RenameNewA,nameA));
        ClickActual(redo);Frame(5,RenameNewA,nameB,Settle(true,1,1,RenameA,nameA,RenameNewA));
        ClickActual(redo);Frame(6,RenameNewA,RenameNewB,Settle(true,2,0,RenameB,nameB,RenameNewB));
        Need(seen.Count==6,"distinct own heading receipts missing");Console.WriteLine("CHANGED_SECTION_RENAME_RESULT actual_F2=true actual_context=true canceled_without_write=true two_owners_sections=true own_undo_redo=true native_name_only=true journal=6");return 0;
    }
}
