using System.Data;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaPositionTransferChecks
{
    // R40/791: genuine ordinary two-section owner, real component creation (if
    // standard admission offers it), followed by real multi-row promotion. No
    // fabricated parent/child rows or direct calls to the writer.
    // Selector 3 independently tests promotion, not the known standalone insertion Undo refusal.
    private static bool OwnComponentHistoryRequested=>Environment.GetEnvironmentVariable(Flag)=="2";
    private static string PromoteDatabase=>OwnComponentHistoryRequested?"GmcSmetaPilot_Test_Dot_PositionPromote_20261228J":"GmcSmetaPilot_Test_Dot_PositionPromote_20261228K";
    private static string PromoteDeployment=>OwnComponentHistoryRequested?"fb67b4be9d3b4881ab8c2fb176932d54":"42c340d5fd334a86a05558b06dca3602";
    private static Guid PromoteGuid=>Guid.Parse(OwnComponentHistoryRequested?"315c2e6e-13e7-40ef-aaf4-13378b5e2c3f":"bc6fcc1a-916a-4c58-881e-06e02cf579e5");
    private static Guid PromoteEpoch=>Guid.Parse(OwnComponentHistoryRequested?"019333df-229c-497f-aa96-6e71dd4d85dc":"c766b2c2-b37c-4568-8b79-8c70de8d4190");
    private const int PromoteDocument=20069,PromoteOwner=10019,PromoteCompany=2,PromotePositions=22;
    private const long PromoteRootA=58628,PromoteRootB=68654,PromoteSystemA=32767,PromoteSystemB=32768;
    private static string PromoteAttempt=>OwnComponentHistoryRequested?@"D:\GMC-S01-Dot-Cache-20261226\position-promote-db-20261228J\promote-attempt.json":@"D:\GMC-S01-Dot-Cache-20261226\position-promote-db-20261228K\promote-attempt.json";
    private sealed record PromoteNative(CellWriteBaseline Raw,EstimateDocument Dto,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds,long Journal,long[] Counts);
    private static int RunPromote(EstimateView page,string cs,string nonce)
    {
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");object? M(string n)=>F(page,n);
        var session=(Guid)M("_scopedSession")!;var grid=Named<DataGrid>(page,"EstimateGrid");var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
        bool Current()=>main.IsCurrentEstimatePage(PromoteDocument,PromoteOwner,page)&&Equals(M("_scopedSession"),session)&&Equals(M("_scopedReadNonce"),nonce)&&
            Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&M("_materialsPrewarmScheduled") is false&&M("_scopedSystemCreateOriginal") is SqlSectionCreateCommand.Original;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Until(Func<bool> ready,string label)
        {
            try{Program.PumpUntil(()=>Failed()||ready(),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"POSITION_PROMOTE_WAIT {label} idle={Idle()} recovery={page.HasCellRecovery} status=<{Named<TextBlock>(main,"StatusText").Text}>");}
            Need(!Failed()&&ready(),label+" failed");
        }
        void ClickActual(Button button){Need(button.IsEnabled&&button.IsVisible,"actual button unavailable "+button.Name);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
        var operations=new HashSet<Guid>();
        PromoteNative Read((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null)
        {
            SqlRuntimeAdmission.RequireEpoch(PromoteEpoch);using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using(var check=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid) AND
                EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                check.Parameters.AddWithValue("@db",PromoteDatabase);check.Parameters.AddWithValue("@server",Environment.MachineName);check.Parameters.AddWithValue("@guid",PromoteGuid);
                check.Parameters.AddWithValue("@deployment",PromoteDeployment);check.Parameters.AddWithValue("@epoch",PromoteEpoch);Need(check.ExecuteScalar() is true,"wrong exact native promotion fixture");
            }
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
            var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,PromoteDocument,default);
            Need(cursor.ProtocolEpoch==PromoteEpoch&&!cursor.IsPartial&&identity is {ContractId:PromoteDocument,ObjectId:PromoteOwner,CompanyId:PromoteCompany,Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:"",AnnexNumber:""}&&identity.ProtocolEpoch==PromoteEpoch&&
                kinds.Contains(SqlPositionToSectionCommand.FixtureKind)&&kinds.Contains(SqlRootPositionInsertCommand.FixtureKind)&&SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default)&&
                !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_area_by_system"),"wrong ordinary promotion owner/capability");
            if(step is {} applied)
            {
                var intent=applied.Command.Intent;var receipt=applied.Result.Receipt!;
                Need(SqlWriteReceipt.IsConfirmed(session,intent,applied.Result)&&intent.ProtocolEpoch==PromoteEpoch&&operations.Add(intent.OperationId),"missing unique own native receipt");
                using(var query=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op;",conn,tx))
                {
                    query.Parameters.AddWithValue("@op",intent.OperationId);using var r=query.ExecuteReader();Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1&&
                        SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent).Changes.SequenceEqual(receipt.Changes)&&
                        (r.IsDBNull(5)?receipt.GeneratedIdentity is null:receipt.GeneratedIdentity is {} artifact&&artifact.SequenceEqual((byte[])r.GetValue(5)))&&!r.Read(),"own persisted receipt differs");
                }
                IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> terminal=applied.Command.Adapter switch
                {
                    SqlRootPositionInsertCommand position=>position.ReadReceiptValues(conn,tx,default,out _),
                    SqlPositionToSectionCommand promotion=>promotion.ReadReceiptValues(conn,tx,receipt.GeneratedIdentity,default),
                    _=>throw new InvalidOperationException("wrong actual promotion adapter")
                };
                Need(intent.Changes.All(c=>terminal.TryGetValue(c.Target,out var v)&&c.Desired.Equals(v)),"native typed terminal proof differs");
            }
            var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,PromoteDocument,default)??throw new InvalidOperationException("missing native baseline");
            var dto=EstimateReader.LoadSqlAsync(conn,PromoteDocument,default,tx,includeDiscount:true).GetAwaiter().GetResult();
            using var counts=new SqlCommand("""
                SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                (SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id<>@doc),
                (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id<>@doc),
                (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines),(SELECT COUNT_BIG(*) FROM dbo.procurement),
                (SELECT COUNT_BIG(*) FROM dbo.movements),(SELECT COUNT_BIG(*) FROM dbo.shipment_lines),
                (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE stage_of=@doc OR base_contract_id=@doc),
                (SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=@doc);
                """,conn,tx);counts.Parameters.AddWithValue("@doc",PromoteDocument);using var reader=counts.ExecuteReader();Need(reader.Read(),"native independent counts absent");
            var values=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();Need(!reader.Read()&&!reader.NextResult()&&values[^1]==0&&values[^2]==0,"wrong exact native independent owner counts");reader.Close();tx.Commit();return new(raw,dto,cursor,kinds,values[0],values[1..]);
        }
        Until(Idle,"first genuine promotion publication");var baseline=Read();var oldPositions=baseline.Raw.Snapshot.Rows("positions").ToDictionary(Id);var oldSystems=baseline.Raw.Snapshot.Rows("systems").ToDictionary(Id);
        Need(baseline.Journal==0&&oldPositions.Count==PromotePositions&&oldSystems.Count==2&&oldSystems.Keys.ToHashSet().SetEquals([PromoteSystemA,PromoteSystemB])&&
            oldSystems.Values.All(s=>s["parent_id"] is null)&&Equals(oldSystems[PromoteSystemA]["order"],0)&&Equals(oldSystems[PromoteSystemB]["order"],1)&&
            oldPositions.Values.All(p=>p["parent_id"] is null&&p["stage_src"] is null)&&Equals(oldPositions[PromoteRootA]["system_id"],PromoteSystemA)&&Equals(oldPositions[PromoteRootB]["system_id"],PromoteSystemB)&&
            Equals(oldPositions[PromoteRootA]["order"],0)&&Equals(oldPositions[PromoteRootB]["order"],13)&&History().Length==0&&History(false).Length==0,"not the exact unmodified flat two-section source");
        string nameA=(string)oldPositions[PromoteRootA]["name"]!,nameB=(string)oldPositions[PromoteRootB]["name"]!;
        Need(!string.IsNullOrWhiteSpace(nameA)&&!string.IsNullOrWhiteSpace(nameB)&&nameA!=nameB,"selected native root names invalid");
        bool MatchRow(Dictionary<string,object?> before,Dictionary<string,object?> after,Func<string,object?,object?>? mutate=null)=>before.Count==after.Count&&
            before.All(p=>after.TryGetValue(p.Key,out var value)&&SameValue(mutate is null?p.Value:mutate(p.Key,p.Value),value));
        void Publication(PromoteNative actual,int journal)
        {
            Need(actual.Journal==journal&&actual.Kinds.SetEquals(baseline.Kinds)&&actual.Counts.SequenceEqual(baseline.Counts)&&actual.Raw.Context==baseline.Raw.Context&&Current()&&
                M("_scopedCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(actual.Cursor)&&M("_estimate") is EstimateDocument display&&display.Totals==actual.Dto.Totals&&display.Rows.Count==actual.Dto.Rows.Count,"native published owner/checkpoint/totals differ");
            (RowKind Kind,int Id) Key(EstimateRow row)=>(row.Kind,row.IsSystem?row.SystemId:row.Id);
            var shown=((EstimateDocument)M("_estimate")!).Rows.ToDictionary(Key);Need(actual.Dto.Rows.All(row=>shown.TryGetValue(Key(row),out var current)&&current.SystemId==row.SystemId&&current.ParentPositionId==row.ParentPositionId&&current.Name==row.Name&&current.Qty==row.Qty&&current.Price==row.Price&&current.PurchasePrice==row.PurchasePrice&&current.Formulas==row.Formulas&&current.Note==row.Note),"mounted projection differs from native rows");
        }
        void UnchangedOther(CellWriteBaseline original,CellWriteBaseline actual)
        {
            Need(original.ContractId==actual.ContractId&&original.Context==actual.Context&&original.Snapshot.TableNames.ToHashSet().SetEquals(actual.Snapshot.TableNames),"native context/table set changed");
            foreach(var table in original.Snapshot.TableNames.Where(t=>t is not ("positions" or "systems")))
            {
                var before=original.Snapshot.Rows(table);var after=actual.Snapshot.Rows(table);Need(before.Count==after.Count&&before.Zip(after).All(p=>MatchRow(p.First,p.Second)),"native unrelated table changed "+table);
            }
        }
        MenuItem RowMenu(long[] ids,string caption,bool required=true)
        {
            Need(Idle(),"ordinary promotion page no longer idle");var rows=ids.Select(id=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem&&!r.IsSub&&!r.IsVirtual)).ToArray();
            var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible);main.Activate();grid.ScrollIntoView(rows[0],col);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,rows[0],col)??throw new InvalidOperationException("actual selected root not realized");GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,rows[0]),"actual row selection failed");foreach(var row in rows.Skip(1))grid.SelectedItems.Add(row);
            bool Selected()=>grid.SelectedItems.OfType<EditableEstimateRow>().Select(r=>(long)r.Id).SequenceEqual(ids)&&ReferenceEquals(grid.CurrentItem,rows[0]);
            Need(Selected()&&ContextMenuTarget.KeyboardCell(grid).IsValid,"exact actual ordered selection missing");watchGrid=grid;openedMenu=null;openedCount=0;
            try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;cell.RaiseEvent(args);Need(args.Handled,"actual keyboard context route not handled");
                Program.PumpUntil(()=>openedMenu is not null,"actual promotion row context menu");Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual row popup");
                var item=openedMenu!.Items.OfType<MenuItem>().Single(x=>Equals(x.Header,caption));Need((!required||item.IsEnabled)&&Selected(),"actual menu refused "+caption+": "+item.ToolTip);return item;
            }
            finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;cell.Focus();}
        }
        void Routed(MenuItem menu){Need(menu.IsEnabled,"actual menu unavailable");menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menu));}
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Settle(bool atUndo,int undos,int redos,Func<ISqlWriteAdapter,bool> expected)
        {
            bool Ready()=>Idle()&&History().Length==undos&&History(false).Length==redos&&History(atUndo) is {Length:>0} list&&expected(list[^1].Command.Adapter)&&
                !operations.Contains(list[^1].Command.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,list[^1].Command.Intent,list[^1].Result)&&(atUndo?undo.IsEnabled:redo.IsEnabled);
            Until(Ready,"own exact generated history settles");return History(atUndo)[^1];
        }
        Publication(baseline,0);var componentItem=RowMenu([PromoteRootA],"Добавить комплектующее (без цены)",required:false);bool hasComponent=componentItem.IsEnabled;
        if(!hasComponent)Console.WriteLine("POSITION_PROMOTE_COMPONENT_GUARD_REFUSED before gesture: "+componentItem.ToolTip);
        using(var attempt=new FileStream(PromoteAttempt,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(attempt,new{PromoteDatabase,PromoteGuid,PromoteDeployment,PromoteEpoch,PromoteDocument,PromoteRootA,PromoteRootB,StartedUtc=DateTime.UtcNow});
        int journal=0;long child=0;PromoteNative beforePromotion=baseline;
        if(hasComponent)
        {
            long VerifyChild((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool remains,long prior=0)
            {
                var actual=Read(step);Publication(actual,++journal);UnchangedOther(baseline.Raw,actual.Raw);
                var rows=actual.Raw.Snapshot.Rows("positions").ToDictionary(Id);var sections=actual.Raw.Snapshot.Rows("systems").ToDictionary(Id);
                Need(sections.Count==oldSystems.Count&&oldSystems.All(p=>sections.TryGetValue(p.Key,out var row)&&MatchRow(p.Value,row))&&rows.Count==oldPositions.Count+(remains?1:0)&&
                    oldPositions.All(p=>rows.TryGetValue(p.Key,out var row)&&MatchRow(p.Value,row,(field,value)=>remains&&field=="order"&&Equals(p.Value["system_id"],PromoteSystemA)&&Convert.ToInt32(value)>=1?Convert.ToInt32(value)+1:value)),"component insertion shifted unrelated native rows");
                if(!remains){Need(!rows.ContainsKey(prior),"removed own component remains");return prior;}
                long id=rows.Keys.Except(oldPositions.Keys).Single();Need(id!=prior&&step.Result.Receipt!.GeneratedIdentity is {} generated&&SqlWriteGeneratedIds.Decode(generated,step.Command.Intent,nonce,1).SequenceEqual(new[]{id})&&
                    Equals(rows[id]["parent_id"],PromoteRootA)&&Equals(rows[id]["system_id"],PromoteSystemA)&&Equals(rows[id]["name"],"")&&Equals(rows[id]["unit"],"шт")&&Equals(rows[id]["qty"],1d)&&Equals(rows[id]["price"],0d)&&rows[id]["purchase_price"] is null&&Equals(rows[id]["order"],1),"actual component default identity/parent not exact");
                beforePromotion=actual;return id;
            }
            Routed(componentItem);var initialChild=Settle(true,1,0,c=>c is SqlRootPositionInsertCommand {RemovesRoot:false});var initialId=VerifyChild(initialChild,true);
            if(OwnComponentHistoryRequested)
            {
                ClickActual(undo);var childUndo=Settle(false,0,1,c=>c is SqlRootPositionInsertCommand {RemovesRoot:true});VerifyChild(childUndo,false,initialId);
                ClickActual(redo);var childRedo=Settle(true,1,0,c=>c is SqlRootPositionInsertCommand {RemovesRoot:false});child=VerifyChild(childRedo,true,initialId);
            }
            else child=initialId; // Genuine creation only; standalone Undo is a separate open criterion.
            Console.WriteLine($"POSITION_PROMOTE_COMPONENT actual_create=true standalone_own_undo_redo={OwnComponentHistoryRequested} old_child={initialId} current_child={child} journal={journal}");
        }
        var sourceRows=beforePromotion.Raw.Snapshot.Rows("positions").ToDictionary(Id);var sourceSystems=beforePromotion.Raw.Snapshot.Rows("systems").ToDictionary(Id);int priorHistory=hasComponent?1:0;
        void ConfirmPromotion(bool accept)
        {
            var item=RowMenu([PromoteRootA,PromoteRootB],"Превратить в раздел");bool confirmed=false;
            CostTabToolbarChecks.OpenModal<Window>(()=>Routed(item),dialog=>
            {
                var text=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(dialog).Select(t=>t.Text));
                Need(!confirmed&&dialog.GetType()==typeof(Window)&&ReferenceEquals(dialog.Owner,main)&&dialog.Title=="Превратить в разделы"&&text.Contains("Создать отдельный раздел для каждой выбранной позиции (2)?",StringComparison.Ordinal)&&text.Contains("Если есть комплектующие, они станут отдельными строками в новом разделе.",StringComparison.Ordinal),"wrong owned multi-root promotion confirmation");
                var buttons=CostTabToolbarChecks.Walk<Button>(dialog).ToArray();var no=buttons.Single(b=>Equals(b.Content,"Нет"));var yes=buttons.Single(b=>Equals(b.Content,"Да"));Need(no.IsDefault&&!yes.IsDefault,"promotion confirmation default must be No");confirmed=true;ClickActual(accept?yes:no);
            });Need(confirmed,"actual promotion confirmation absent");
        }
        long[]? previousIds=null;
        void Frame(PromoteNative actual,long[]? generated)
        {
            Publication(actual,journal);UnchangedOther(beforePromotion.Raw,actual.Raw);var rows=actual.Raw.Snapshot.Rows("positions").ToDictionary(Id);var sections=actual.Raw.Snapshot.Rows("systems").ToDictionary(Id);
            Need(rows.Count==sourceRows.Count&&sections.Count==sourceSystems.Count+(generated?.Length??0)&&sourceSystems.All(p=>sections.TryGetValue(p.Key,out var row)&&MatchRow(p.Value,row)),"native promotion changed source section or position count");
            if(generated is { } ids)
            {
                Need(ids.Length==2&&ids.Distinct().Count()==2&&sections.Keys.Except(sourceSystems.Keys).ToHashSet().SetEquals(ids),"actual generated section ID map differs");
                for(int i=0;i<2;i++)
                {
                    var section=sections[ids[i]];Need(Equals(section["contract_id"],(long)PromoteDocument)&&Equals(section["name"],i==0?nameA:nameB)&&Equals(section["order"],2+i)&&section["parent_id"] is null&&section["smr_amount"] is null&&Equals(section["heading"],"")&&Equals(section["source_num"],"")&&section["stage_sys_src"] is null,"new native section name/order/shape differs");
                }
            }
            Need(sourceRows.All(p=>rows.TryGetValue(p.Key,out var row)&&MatchRow(p.Value,row,(field,value)=>
            {
                if(generated is null)return value;int index=p.Key==PromoteRootA||p.Key==child&&hasComponent?0:p.Key==PromoteRootB?1:-1;
                return index<0?value:field=="system_id"?generated[index]:field=="parent_id"?null:value;
            })),"native entire position values/scope or original parent not exactly restored");
            if(generated is null&&previousIds is not null)Need(previousIds.All(id=>!sections.ContainsKey(id)),"retired promotion section still present");
            Console.WriteLine($"POSITION_PROMOTE_FRAME journal={journal} promoted={generated is not null} native_positions={rows.Count} sections={sections.Count} direct_component={hasComponent} generated={string.Join(",",generated??[])}");
        }
        ConfirmPromotion(false);Until(Idle,"actual No leaves exact original selection");Frame(Read(),null);
        ConfirmPromotion(true);var promoted=Settle(true,priorHistory+1,0,c=>c is SqlPositionToSectionCommand {IsUndo:false});
        void PromoteReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool changed)
        {
            Need(step.Result.Receipt!.GeneratedIdentity is {Length:>0},"protected generated section ID map absent");var ids=SqlWriteGeneratedIds.Decode(step.Result.Receipt.GeneratedIdentity!,step.Command.Intent,nonce,2);
            if(changed){Need(previousIds is null||!previousIds.Intersect(ids).Any(),"own Redo reused retired generated section IDs");previousIds=ids;}
            else Need(previousIds is not null&&previousIds.SequenceEqual(ids),"own inverse used different section map");journal++;Frame(Read(step),changed?ids:null);
        }
        PromoteReceipt(promoted,true);ClickActual(undo);var promotionUndo=Settle(false,priorHistory,1,c=>c is SqlPositionToSectionCommand {IsUndo:true});PromoteReceipt(promotionUndo,false);
        ClickActual(redo);var promotionRedo=Settle(true,priorHistory+1,0,c=>c is SqlPositionToSectionCommand {IsUndo:false});PromoteReceipt(promotionRedo,true);
        Need(operations.Count==journal&&History().Length==priorHistory+1,"actual distinct owned history missing");
        Console.WriteLine($"POSITION_PROMOTE_RESULT actual_component={hasComponent} actual_multi_root=true different_sources=true actual_cancel=true own_undo_redo=true native_positions_unchanged_except_membership=true own_sections_only=true journal={journal} child={child}");return 0;
    }
}
