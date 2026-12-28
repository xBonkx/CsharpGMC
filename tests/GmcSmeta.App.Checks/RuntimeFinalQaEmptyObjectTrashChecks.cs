using System.Data;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using FolderCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyObjectTrashCommand;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaEmptyTrashChecks
{
    // One natural empty folder in the restored, reviewed AL test copy. No seed,
    // direct DML, manual capability/epoch substitution or repeat on failure.
    private const string FolderRoot=@"D:\GMC-S01-Dot-Cache-20261226\empty-object-trash-fixture-2812an";
    private const string FolderDb="GmcSmetaPilot_Test_Dot_EmptyObjectTrash_20261229AN",FolderKind="fixture32_empty_object_to_trash";
    private const string FolderStaleRoot=@"D:\GMC-S01-Dot-Cache-20261226\empty-object-trash-fixture-2812am",FolderStaleDb="GmcSmetaPilot_Test_Dot_EmptyObjectTrash_20261229AM";
    private static readonly Guid FolderStaleGuid=Guid.Parse("eedbb019-8dd8-493c-8701-7162a021da6e");
    private const int FolderOld=10017,FolderPeer=10018;
    private static readonly Guid FolderGuid=Guid.Parse("958417bb-d7b8-4408-925b-c53c7725d3f8");
    private sealed record FolderFrame(Dictionary<long,Dictionary<string,DopNativeCell>> Objects,
        List<Dictionary<string,DopNativeCell>> Retained,Dictionary<long,Dictionary<string,DopNativeCell>> Trash,
        Journal[] Operations,long[] References,SqlServerTrash.SavedFolderMode Mode);
    private static FolderFrame FolderNative(string cs,string nonce,Guid epoch,long restored=0,bool peerMode=false)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial&&kinds.Contains(FolderKind)&&kinds.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind),"exact empty-folder move/restore activation absent");
        var oldMode=SqlServerTrash.SavedFolderMode.Read(conn,tx,FolderOld);
        var mode=restored==0?oldMode:SqlServerTrash.SavedFolderMode.Read(conn,tx,restored);
        long OpeningCount(long id)
        {
            // One fully bound non-rev positive prefix per query. Do not mix
            // metadata predicates with OR or change the strict SQL guard.
            using var opening=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.meta WHERE [key] LIKE @prefix",conn,tx);
            opening.Parameters.Add("@prefix",SqlDbType.NVarChar,64).Value=FormattableString.Invariant($"ks3[_]opening:{id}:%");
            return (long)opening.ExecuteScalar()!;
        }
        long openingCount=OpeningCount(FolderOld)+(restored==0||restored==FolderOld?0:OpeningCount(restored));
        var shown=new Dictionary<long,Dictionary<string,DopNativeCell>>();var retained=new List<Dictionary<string,DopNativeCell>>();var trash=new Dictionary<long,Dictionary<string,DopNativeCell>>();var ops=new List<Journal>();
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects ORDER BY id;
            SELECT * FROM dbo.contracts ORDER BY id; SELECT * FROM dbo.agreements ORDER BY id;
            SELECT * FROM dbo.companies ORDER BY id; SELECT * FROM dbo.tags ORDER BY [key];
            SELECT id,kind,title,object_name,[rows],deleted_at,deleted_by,DATALENGTH(data) AS bytes,HASHBYTES('SHA2_256',CONVERT(varbinary(max),data)) AS raw_digest FROM dbo.trash ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations ORDER BY operation_id;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE object_id IN(@old,@new)),(SELECT COUNT_BIG(*) FROM dbo.agreements WHERE object_id IN(@old,@new)),(SELECT COUNT_BIG(*) FROM dbo.access_lists WHERE object_id IN(@old,@new)),
              (SELECT COUNT_BIG(*) FROM dbo.shipments WHERE object_id IN(@old,@new)),(SELECT COUNT_BIG(*) FROM dbo.metal_entries WHERE object_id IN(@old,@new)),(SELECT COUNT_BIG(*) FROM dbo.gmc_metal_movements WHERE object_id IN(@old,@new)),
              @opening,@oldMode,(SELECT COUNT_BIG(*) FROM dbo.positions),(SELECT COUNT_BIG(*) FROM dbo.systems),(SELECT COUNT_BIG(*) FROM dbo.acts);
            """,conn,tx);cmd.Parameters.AddWithValue("@old",(long)FolderOld);cmd.Parameters.AddWithValue("@new",restored==0?FolderOld:restored);cmd.Parameters.Add("@opening",SqlDbType.BigInt).Value=openingCount;cmd.Parameters.Add("@oldMode",SqlDbType.BigInt).Value=oldMode.Exists?1L:0L;
        using var r=cmd.ExecuteReader();Dictionary<string,DopNativeCell> Row(bool includeId=true){var row=new Dictionary<string,DopNativeCell>(StringComparer.Ordinal);for(int i=0;i<r.FieldCount;i++)if(includeId||r.GetName(i)!="id")row.Add(r.GetName(i),DopNativeCell.Read(r,i));return row;}
        while(r.Read())shown.Add(Convert.ToInt64(r["id"]),Row(false));for(int i=0;i<4;i++){Need(r.NextResult(),"missing folder collateral table");while(r.Read())retained.Add(Row());}
        Need(r.NextResult(),"missing trash");while(r.Read())trash.Add(Convert.ToInt64(r["id"]),Row());Need(r.NextResult(),"missing receipts");while(r.Read()){Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&(peerMode?r.IsDBNull(6):!r.IsDBNull(6)),"invalid confirmed journal artifacts");ops.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r[2],(byte[])r[5],r.IsDBNull(6)?[]:(byte[])r[6]));}
        Need(r.NextResult()&&r.Read(),"missing reference counts");var refs=Enumerable.Range(0,r.FieldCount).Select(r.GetInt64).ToArray();Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");r.Close();tx.Commit();return new(shown,retained,trash,ops.ToArray(),refs,mode);
    }
    private static void FolderCompare(FolderFrame initial,FolderFrame current,int journal,long? target,long? trash)
    {
        Need(current.Operations.Length==journal&&current.Operations.Select(x=>x.Operation).Distinct().Count()==journal&&current.References.SequenceEqual(initial.References)&&current.Mode==initial.Mode,"wrong journal count/mode or incoming SQL references");
        Need(initial.Retained.Count==current.Retained.Count&&initial.Retained.Zip(current.Retained).All(p=>SameDopRow(p.First,p.Second)),"collateral contract/legal/directory changed");
        Need(current.Objects.Count==initial.Objects.Count+(target==null?-1:0)&&initial.Objects.Where(p=>p.Key!=FolderOld).All(p=>current.Objects.TryGetValue(p.Key,out var row)&&SameDopRow(row,p.Value))&&
            (target==FolderOld||!current.Objects.ContainsKey(FolderOld))&&(target==null||current.Objects.TryGetValue(target.Value,out var obj)&&SameDopRow(obj,initial.Objects[FolderOld])),"raw restored owner or peer mismatch");
        Need(current.Trash.Count==initial.Trash.Count+(trash.HasValue?1:0)&&initial.Trash.All(p=>current.Trash.TryGetValue(p.Key,out var row)&&SameDopRow(row,p.Value))&&
            (!trash.HasValue||!initial.Trash.ContainsKey(trash.Value)&&current.Trash.ContainsKey(trash.Value)),"foreign trash or stored snapshot changed");
    }
    internal static int RunFreshEmptyObject(string path,bool stale=false)
    {
        string runRoot=stale?FolderStaleRoot:FolderRoot,runDb=stale?FolderStaleDb:FolderDb;Guid runGuid=stale?FolderStaleGuid:FolderGuid;
        Application? app=null;MainWindow? main=null;string phase="preflight";var old=EstimateUiSettings.CheckProfileDirectory;var marker=Path.Combine(runRoot,"wpf-attempt.json");
        using var watch=new System.Threading.Timer(_=>{Console.Error.WriteLine("EMPTY_FOLDER_TIMEOUT "+phase+"; inspect SQL, never replay");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==FreshServer&&Path.GetFullPath(path)==Path.Combine(runRoot,"approved-target.json")&&!File.Exists(marker),"exact fresh AL required");
            using var manifest=JsonDocument.Parse(File.ReadAllText(path));var m=manifest.RootElement;string S(JsonElement e,string k)=>e.GetProperty(k).GetString()??"";
            Need(S(m,"Server")==FreshServer&&S(m,"Database")==runDb&&Guid.Parse(S(m,"DatabaseGuid"))==runGuid&&S(m,"EvidenceDirectory")==Path.Combine(runRoot,"runtime-evidence"),"unapproved folder target");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(runRoot,"installation-status.json")));var st=installed.RootElement;
            Need(S(st,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&S(st,"Server")==FreshServer&&S(st,"Database")==runDb&&Guid.Parse(S(st,"DatabaseGuid"))==runGuid&&st.GetProperty("ContractVersion").GetInt32()==1&&st.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"invalid AL install evidence");
            var cs=S(m,"ConnectionString");string nonce=S(st,"Deployment");Guid epoch=Guid.Parse(S(st,"Epoch"));var target=new SqlRuntimeInstallTarget(cs,FreshServer,runDb,runGuid);using(var c=new SqlConnection(target.ConnectionString)){c.Open();target.RequireIdentity(c);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,nonce,epoch,default).GetAwaiter().GetResult();using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var original=FolderNative(cs,nonce,epoch);var source=lease.Objects.Single(x=>x.Id==FolderOld);var peer=lease.Objects.Single(x=>x.Id==FolderPeer);
            Need(original.Objects.Count==24&&original.Trash.Count==39&&original.Operations.Length==0&&original.References.Take(8).All(x=>x==0)&&original.References[8]==20979&&!original.Mode.Exists&&original.Mode.Value is null&&source.Name=="Анна - жилой дом"&&peer.Name=="Анна - парковка"&&!source.Archived&&source.EmptyModeOriginalKnown&&original.Objects[FolderOld]["archived_on"].MatchesNative(null)&&original.Objects[FolderOld]["form"].MatchesNative("")&&!lease.Documents.Any(d=>d.ObjectId==FolderOld),"not the exact untagged/active natural folder and retained neighbour");
            string profile=Path.Combine(runRoot,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            TreeViewItem? watched=null;ContextMenu? menu=null;EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>{if(watched is not null&&sender is ContextMenu cm&&ReferenceEquals(cm.PlacementTarget,watched))menu=cm;}),true);
            main.InitializeWorkspaceNavigation();main.Show();Need(Wait(main.InitializeWorkspaceAsync(offerRetry:false),"AL workspace"),"startup failed");main.Activate();var tree=Named<TreeView>(main,"NavigationTree");
            Named<RadioButton>(main,source.EmptyMode==NavigationMode.Kp?"KpMode":"ContractsMode").IsChecked=true;
            TreeViewItem? Node(long id)=>((Dictionary<int,TreeViewItem>)F(main,"_objectNodes")!).GetValueOrDefault(checked((int)id));
            bool Idle()=>F(main,"_shellTrashBusy") is false&&F(main,"_shellTrashPending") is null&&F(main,"_objectCardTransitionPending") is false&&F(main,"_emptyKpTrashBusy") is false&&F(main,"_emptyKpTrashPending") is null;
            TreeViewItem Select(long id){Program.PumpUntil(()=>Idle()&&Node(id)!=null,"AL visible owner " + id);var n=Node(id)!;n.IsSelected=true;n.BringIntoView();tree.UpdateLayout();n.Focus();Program.PumpUntil(()=>Idle()&&ReferenceEquals(n,Node(id))&&n.IsVisible&&n.IsSelected,"AL selected owner "+id);return n;}
            MenuItem OpenMove(){watched=Select(FolderOld);menu=null;Need(watched.Tag is ObjectRow obj&&obj.Id==FolderOld&&obj.Name==source.Name&&!obj.Archived&&ReferenceEquals(ContextMenuTarget.KeyboardTreeNode(tree),watched),"wrong folder menu anchor");var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[watched,true,-1d,-1d],null)!;watched.RaiseEvent(args);Need(args.Handled,"unhandled context route");Program.PumpUntil(()=>menu is {IsOpen:true},"AL context menu");var item=menu!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Перенести пустую папку в корзину…"));Program.PumpUntil(()=>item.IsEnabled,"actual empty-folder deletion enabled");return item;}
            void First(Window w,bool yes){Need(w is WorkspaceDeletionDialog&&w.Title=="Удаление папки"&&ReferenceEquals(w.Owner,main)&&Body(w).Contains(source.Name,StringComparison.Ordinal),"wrong first confirmation");var no=Choice(w,"Отмена");var go=Choice(w,"Продолжить");Need(no.IsDefault&&!go.IsDefault,"unsafe first default");Click(yes?go:no);}
            phase="cancel";var cancel=OpenMove();using(var f=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(f,new{runDb,runGuid,epoch,nonce,FolderOld,FolderPeer,Stale=stale,StartedUtc=DateTime.UtcNow});f.Flush(true);}bool declined=false;
            Drive(main,"AL cancelled natural folder",()=>Click(cancel),()=>declined&&Idle(),w=>{Need(!declined,"duplicate cancel");declined=true;First(w,false);});FolderCompare(original,FolderNative(cs,nonce,epoch),0,FolderOld,null);
            phase="move";var move=OpenMove();var floor=(SqlWriteFeedCursor)F(main,"ScopedShellCursor")!;var basis=Wait(FolderCommand.CaptureAsync(cs,nonce,floor,FolderOld),"AL exact independent move basis");Need(basis.Id==FolderOld&&basis.Name==source.Name&&basis.Mode==original.Mode,"native move basis differs");long displayedId=0;Guid peerOp=Guid.Empty,peerSession=Guid.Empty;bool once=false,twice=false,notice=false;Drive(main,"AL double-approved folder",()=>Click(move),()=>Idle()&&(stale?twice&&peerOp!=Guid.Empty:notice&&Node(FolderOld)==null),w=>{
                if(!once){once=true;First(w,true);return;}
                if(twice){Need(!stale&&!notice&&w.GetType()==typeof(Window)&&ReferenceEquals(w.Owner,main)&&w.Title=="Папка в корзине"&&Body(w).Contains(source.Name,StringComparison.Ordinal),"wrong folder post-commit notice");var match=Regex.Match(Body(w),@"Запись №(\d+) в корзине:");Need(match.Success&&long.TryParse(match.Groups[1].Value,out displayedId)&&displayedId>0,"notice has no generated trash ID");notice=true;Click(Choice(w,"ОК"));return;}
                Need(!twice&&w is ConfirmDeleteDialog&&ReferenceEquals(w.Owner,main)&&Body(w).Contains(source.Name,StringComparison.Ordinal),"unexpected second confirmation");var q=Named<TextBlock>(w,"QuestionText").Text;var ns=Regex.Matches(q,"[0-9]+").Select(x=>int.Parse(x.Value)).ToArray();int answer=ns.Length switch {1=>ns[0],2 when q.Contains('+')=>ns.Sum(),2 when q.Contains("или",StringComparison.Ordinal)=>ns.Max(),_=>throw new InvalidOperationException("unrecognized confirmation")};var b=Named<Button>(w,"DeleteButton");Need(!b.IsEnabled&&!b.IsDefault,"destructive shortcut enabled");if(stale){
                    Need(once&&peerOp==Guid.Empty&&source.EmptyMode==NavigationMode.Kp&&source.EmptyModeOriginal is null,"unexpected natural source mode");peerSession=Guid.NewGuid();var peerCmd=SqlServerWorkspace.SqlObjectHeaderCommand.CreateEmptyMode(nonce,floor,source,NavigationMode.Contracts,Guid.NewGuid(),peerSession);
                    Need(peerSession!=(Guid)F(main,"_emptyKpTrashSession")!&&peerSession!=(Guid)F(main,"_shellTrashSession")!&&peerCmd.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Object,FolderOld,"empty_object_mode")&&change.Expected.MatchesNative(null)&&change.Desired.MatchesNative("contracts"),"peer intent not exact disjoint mode write");
                    var prepared=SqlWriteExecutor.Prepare(peerCmd.Intent,peerCmd);var peerResult=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,prepared)).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();var receipt=SqlWriteReceipt.RequireConfirmed(peerSession,peerCmd.Intent,peerResult);
                    Need(peerCmd.IsConfirmedCurrentAsync(cs,floor,peerSession,peerResult).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult(),"peer result not current");
                    var peerFrame=FolderNative(cs,nonce,epoch,peerMode:true);var j=peerFrame.Operations.Single();Need(j.Operation==peerCmd.Intent.OperationId&&j.Session==peerSession&&j.Hash.SequenceEqual(Convert.FromHexString(peerCmd.Intent.RequestFingerprint))&&j.Generated.Length==0&&SqlWriteReceiptCodec.Decode(j.Receipt,peerCmd.Intent).Changes.SequenceEqual(receipt.Changes),"different durable peer command");
                    long[] refs=(long[])original.References.Clone();refs[7]=1;FolderCompare(original with {References=refs,Mode=new(true,"contracts")},peerFrame,1,FolderOld,null);Need(w.IsVisible&&w.IsLoaded,"original confirmation disappeared after peer");peerOp=j.Operation;
                }
                Input(Named<TextBox>(w,"AnswerBox"),answer.ToString());twice=true;Click(b);
            });
            if(stale){
                phase="stale_result";var status=Named<TextBlock>(main,"StatusText").Text;Need(!notice&&once&&twice&&peerOp!=Guid.Empty&&(status.Contains("измен",StringComparison.OrdinalIgnoreCase)||status.Contains("отклон",StringComparison.OrdinalIgnoreCase)),"no visible stale refusal: "+status);
                long[] refs=(long[])original.References.Clone();refs[7]=1;var expected=original with {References=refs,Mode=new(true,"contracts")};var now=FolderNative(cs,nonce,epoch,peerMode:true);FolderCompare(expected,now,1,FolderOld,null);Need(now.Operations.Single().Operation==peerOp&&now.Operations.Single().Session==peerSession,"unexpected stale receipt");main.Close();Need(!main.IsVisible&&!File.Exists(meta.ReportPath),"unclean stale close or strict meta guard");main=null;
                Console.WriteLine($"EMPTY_FOLDER_STALE_PASS owner={FolderOld} peer_op={peerOp:D} second_confirmation_submitted=true J1 peer_only=true original_owner_exact=true own_trash_absent=true mode=contracts status=<{status}>");return 0;
            }
            var moved=FolderNative(cs,nonce,epoch);var j1=moved.Operations.Single();Need(j1.Session==(Guid)F(main,"_emptyKpTrashSession")!,"wrong forward session");var forward=new FolderCommand(nonce,basis,j1.Operation,j1.Session);var result=Confirmed(j1,forward.Intent,epoch);long trashId=SqlWriteGeneratedIds.Decode(j1.Generated,forward.Intent,nonce,1).Single();Need(trashId==displayedId,"alert ID not bound to journal");FolderCompare(original,moved,1,null,trashId);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot)){
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var checkpoint=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);Need(forward.ReadConfirmedEntry(conn,tx,j1.Session,result,checkpoint,default)==trashId,"native confirmed readback differs");using var sql=new SqlCommand("SELECT data FROM dbo.trash WHERE id=@id AND kind='object';",conn,tx);sql.Parameters.AddWithValue("@id",trashId);using var json=JsonDocument.Parse((string)sql.ExecuteScalar()!);var raw=json.RootElement;Need(raw.TryGetProperty("s1_empty_object_v1",out _)&&raw.GetProperty("objects").EnumerateArray().Single().GetProperty("id").GetInt64()==FolderOld&&SqlServerTrash.SavedFolderMode.Decode(raw)==original.Mode,"missing exact source marker/header/mode");tx.Commit();}
            Console.WriteLine($"EMPTY_FOLDER_MOVED old={FolderOld} trash={trashId} op={j1.Operation} confirmed=1 double=true");
            phase="restore";var top=Named<MenuItem>(main,"MainMenuItem");top.IsSubmenuOpen=true;var open=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Корзина (удалённые карточки и документы)…"));TrashWindow? dialog=null;bool clicked=false,yes=false;
            Drive(main,"AL actual restore",()=>Click(open),()=>yes&&dialog is {IsVisible:false}&&Idle(),w=>{
                if(w is TrashWindow tr){Need(ReferenceEquals(tr.Owner,main)&&(dialog is null||ReferenceEquals(dialog,tr)),"wrong trash owner");dialog=tr;if(clicked)return;var grid=Named<DataGrid>(tr,"TrashGrid");if(F(tr,"_loadCancellation") is not null||!grid.IsEnabled)return;var row=grid.Items.Cast<object>().Single(x=>F(x,"Id") is long id&&id==trashId);Need(F(row,"Entry") is SqlServerTrash.TrashEntry entry&&entry.Id==trashId&&entry.Kind=="object"&&entry.Rows==0&&entry.Title==source.Name,"wrong selected folder snapshot");grid.SelectedItem=row;var restore=Named<Button>(tr,"RestoreButton");Need(restore.IsEnabled,"restore disabled");clicked=true;tr.Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>Click(restore)));return;}
                Need(clicked&&!yes&&dialog!=null,"unexpected restore confirmation");yes=true;Question(w,dialog!,"Восстановление из корзины",source.Name,source.Name,true);
            });
            var selection=dialog?.ScopedStandaloneSelection??throw new InvalidOperationException("missing standalone original");Need(selection.ObjectId==FolderOld&&selection.RootId==FolderOld&&selection.EmptyFolder!=null&&selection.FolderMode==original.Mode&&selection.RequiresProtectedIdentity&&selection.Entry.Id==trashId,"restore source not bound to exact empty folder");
            var terminal=FolderNative(cs,nonce,epoch);var j2=terminal.Operations.Single(x=>x.Operation!=j1.Operation);Need(terminal.Operations.Length==2&&j2.Session==(Guid)F(main,"_shellTrashSession")!,"wrong own restore receipt");var restoreCommand=SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce,selection,j2.Operation,j2.Session);long newId=Wait(restoreCommand.ReadConfirmedRestoredIdAsync(cs,j2.Session,Confirmed(j2,restoreCommand.Intent,epoch)),"exact new folder ID");Need(newId!=FolderOld&&newId!=FolderPeer&&newId>0,"old or related id reused");
            FolderCompare(original,FolderNative(cs,nonce,epoch,newId),2,newId,null);phase="reopen";Select(FolderPeer);var recovered=Select(newId);Need(recovered.Tag is ObjectRow restoredObj&&restoredObj.Name==source.Name&&restoredObj.Id==newId,"reopened object identity mismatch");FolderCompare(original,FolderNative(cs,nonce,epoch,newId),2,newId,null);main.Close();Need(!main.IsVisible&&!File.Exists(meta.ReportPath),"unclean AL close or strict meta guard");main=null;
            Console.WriteLine($"EMPTY_FOLDER_PASS old={FolderOld} new={newId} trash={trashId} J2 header_columns={original.Objects[FolderOld].Count} source_mode_missing=true old_and_new_incoming=0 exact_peer=true reopened=true one_shot=true");return 0;
        }catch(Exception e){Console.Error.WriteLine($"EMPTY_FOLDER_RED phase={phase}: {e}");Console.Error.Flush();if(File.Exists(marker))Environment.Exit(1);return 1;}finally{main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=old;}
    }
}
