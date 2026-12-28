using System.Data;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using DopMove = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashCommand;
using DopRestore = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashRestoreCommand;
using ObjectHeader = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaEmptyTrashChecks
{
    // #766/R42: the exact synthetic existing first empty unsigned DS on the
    // reviewed isolated copy, special folder form r4 but original DS form blank.
    // Never edit the DB from this runner, change capability metadata, or replay.
    private const string DopTrashRoot= @"D:\GMC-S01-Dot-Cache-20261226\empty-dop-trash-fixture-2812af";
    private const string DopTrashDb="GmcSmetaPilot_Test_Dot_EmptyDopTrash_20261229AF";
    private static readonly Guid DopTrashGuid=Guid.Parse("5bf61d7e-53ad-43b4-88a2-dbefE6ad851d");
    private const int DopTrashOwner=30021,DopTrashParent=40075,DopTrashSource=40076;
    private const long DopTrashLegal=10013,DopTrashCompany=1;
    private const string StaleDopRoot=@"D:\GMC-S01-Dot-Cache-20261226\empty-dop-trash-fixture-2812ag";
    private const string StaleDopDb="GmcSmetaPilot_Test_Dot_EmptyDopTrash_20261229AG";
    private static readonly Guid StaleDopGuid=Guid.Parse("3f273dfd-bebc-445c-b039-5dc6e250b99e");
    private const string DopTrashFolderName="DOT QA DS Trash AF";

    private sealed record DopNativeFrame(Dictionary<string,DopNativeCell>[] Retained,
        Dictionary<long,Dictionary<string,DopNativeCell>> Dops,long Journal,long[] Counts);


    // Preserve the exact native SQL type as well as native scalar value. Raw
    // timestamp/varbinary arrays are not supported mutable receipt scalars;
    // immutable hex is a lossless byte-for-byte representation (including
    // length), never text coercion or ignored binary fields.
    private sealed record DopNativeCell(string SqlType,SqlWriteValue Value)
    {
        internal bool MatchesNative(object? value)=>Value.MatchesNative(value);
        internal static DopNativeCell Read(SqlDataReader reader,int ordinal)
        {
            var raw=reader.IsDBNull(ordinal)?null:reader.GetValue(ordinal);
            return new(reader.GetDataTypeName(ordinal),SqlWriteValue.From(raw is byte[] bytes?Convert.ToHexString(bytes):raw));
        }
    }
    private static bool SameDopRow(Dictionary<string,DopNativeCell> a,Dictionary<string,DopNativeCell> b)=>
        a.Count==b.Count&&a.All(field=>b.TryGetValue(field.Key,out var value)&&field.Value==value);

    private static DopNativeFrame ReadDopNative(string cs,string nonce,Guid epoch)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        DopMove.RequirePairAvailable(conn,tx,false,default);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"wrong DS native checkpoint");
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects WHERE id=@owner;
            SELECT * FROM dbo.agreements WHERE id=@legal;
            SELECT * FROM dbo.companies WHERE id=@company;
            SELECT * FROM dbo.tags WHERE [key]=N'r4';
            SELECT * FROM dbo.contracts WHERE id=@parent;
            SELECT * FROM dbo.systems WHERE contract_id=@parent ORDER BY id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@parent ORDER BY p.id;
            SELECT * FROM dbo.contracts WHERE object_id=@owner AND id<>@parent ORDER BY id;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
              (SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.trash),
              (SELECT COUNT_BIG(*) FROM dbo.objects),(SELECT COUNT_BIG(*) FROM dbo.agreements),
              (SELECT COUNT_BIG(*) FROM dbo.systems),(SELECT COUNT_BIG(*) FROM dbo.positions),
              (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.attachments),
              (SELECT COUNT_BIG(*) FROM dbo.smr_costs),(SELECT COUNT_BIG(*) FROM dbo.spec_revisions),
              (SELECT COUNT_BIG(*) FROM dbo.price_history),(SELECT COUNT_BIG(*) FROM dbo.agreement_migration_links);
            """,conn,tx);
        cmd.Parameters.AddWithValue("@owner",(long)DopTrashOwner);cmd.Parameters.AddWithValue("@parent",(long)DopTrashParent);
        cmd.Parameters.AddWithValue("@legal",DopTrashLegal);cmd.Parameters.AddWithValue("@company",DopTrashCompany);
        using var reader=cmd.ExecuteReader();
        Dictionary<string,DopNativeCell> Row(bool includeId)
        {
            var row=new Dictionary<string,DopNativeCell>(StringComparer.Ordinal);
            for(int i=0;i<reader.FieldCount;i++)if(includeId||reader.GetName(i)!="id")
                row.Add(reader.GetName(i),DopNativeCell.Read(reader,i));
            return row;
        }
        var retained=new List<Dictionary<string,DopNativeCell>>();
        for(int i=0;i<7;i++)
        {
            Need(reader.Read(),"missing exact retained DS family row "+i);retained.Add(Row(true));
            Need(!reader.Read()&&reader.NextResult(),"extra/missing retained DS family row "+i);
        }
        var dops=new Dictionary<long,Dictionary<string,DopNativeCell>>();
        while(reader.Read())dops.Add(Convert.ToInt64(reader["id"]),Row(false));
        Need(reader.NextResult()&&reader.Read(),"missing native DS lifecycle counts");
        long journal=reader.GetInt64(0);var counts=Enumerable.Range(1,reader.FieldCount-1).Select(reader.GetInt64).ToArray();
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous DS native counts");reader.Close();tx.Commit();
        return new(retained.ToArray(),dops,journal,counts);
    }

    private static void CheckDopFrame(DopNativeFrame original,DopNativeFrame current,long journal,long? currentId)
    {
        long[] counts=(long[])original.Counts.Clone();if(currentId is null){counts[0]--;counts[1]++;}
        Need(current.Journal==journal&&current.Counts.SequenceEqual(counts)&&current.Retained.Length==original.Retained.Length&&
            original.Retained.Zip(current.Retained).All(pair=>SameDopRow(pair.First,pair.Second))&&
            (currentId is null ? current.Dops.Count==0 : current.Dops.Count==1&&
                current.Dops.TryGetValue(currentId.Value,out var actual)&&SameDopRow(original.Dops[DopTrashSource],actual)),
            "DS native graph, retained family, header, journal or membership differs");
    }

    internal static int RunFreshDopTrash(string manifestPath,bool stale=false)
    {
        var runRoot=stale?StaleDopRoot:DopTrashRoot;var runDb=stale?StaleDopDb:DopTrashDb;var runGuid=stale?StaleDopGuid:DopTrashGuid;
        var folderName=stale?"DOT QA DS Trash AG":DopTrashFolderName;var markerPath=Path.Combine(runRoot,"wpf-attempt.json");
        Application? app=null;MainWindow? main=null;string phase="preflight";
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        void Diagnostic(object? _,FirstChanceExceptionEventArgs args)
        {
            var error=args.Exception;var stack=error.StackTrace??"";
            if(!stack.Contains("SqlEmptyDopTrash",StringComparison.Ordinal)&&!stack.Contains("SqlWriteGeneratedIds",StringComparison.Ordinal))return;
            if(error is SqlException or InvalidDataException or SqlWriteDependencyException or InvalidOperationException)
            {Console.Error.WriteLine($"DS_TRASH_DIAGNOSTIC phase={phase} {error.GetType().Name}: {error.Message}\n{stack}");Console.Error.Flush();}
        }
        AppDomain.CurrentDomain.FirstChanceException+=Diagnostic;
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine($"DS_TRASH_TIMEOUT phase={phase}; never replay");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
                Environment.MachineName==FreshServer&&Path.GetFullPath(manifestPath)==Path.Combine(runRoot,"approved-target.json")&&!File.Exists(markerPath),"exact pristine isolated AF required");
            string Text(JsonElement j,string field)=>j.GetProperty(field).GetString()??"";
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var targetInfo=manifest.RootElement;
            Need(Text(targetInfo,"Server")==FreshServer&&Text(targetInfo,"Database")==runDb&&Guid.Parse(Text(targetInfo,"DatabaseGuid"))==runGuid&&
                Text(targetInfo,"EvidenceDirectory")==Path.Combine(runRoot,"runtime-evidence"),"wrong AF approved manifest");
            using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(runRoot,"installation-status.json")));var status=install.RootElement;
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==FreshServer&&Text(status,"Database")==runDb&&
                Guid.Parse(Text(status,"DatabaseGuid"))==runGuid&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong AF runtime install");
            string nonce=Text(status,"Deployment");Guid epoch=Guid.Parse(Text(status,"Epoch"));
            using var activation=JsonDocument.Parse(File.ReadAllText(Path.Combine(runRoot,"activation-validation.json")));var act=activation.RootElement;
            Need(Text(act,"Database")==runDb&&Text(act,"Operation")=="--enable-empty-dop-trash"&&Text(act,"Status")=="ADAPTER_PAIR_ENABLED"&&
                act.GetProperty("BothLifecycleAdaptersVerifiedBeforeCommit").GetBoolean()&&act.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean()&&
                act.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&act.GetProperty("SafeIncomingSchemaVerifiedBeforeCommit").GetBoolean(),"wrong AF paired activation");
            var cs=Text(targetInfo,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,FreshServer,runDb,runGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,nonce,epoch,default).GetAwaiter().GetResult();
            using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(lease.Nonce==nonce&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial,"AF startup binding differs");
            var doc=lease.Documents.Single(d=>d.Id==DopTrashSource);var parent=lease.Documents.Single(d=>d.Id==DopTrashParent);
            Need(doc.Kind=="dop"&&doc.Positions==0&&doc.BaseContractId==DopTrashParent&&doc.ObjectId==DopTrashOwner&&doc.CompanyId==DopTrashCompany&&
                doc.LegalIdentity?.AgreementId==DopTrashLegal&&doc.LegalIdentity.ActiveCard&&!doc.Locked&&SqlEmptyDopCreateCommand.SupportsRetainedParent(parent)&&parent.Positions==1,
                "wrong original active first empty DS/retained parent");
            var original=ReadDopNative(cs,nonce,epoch);
            var ownHeader=original.Dops.GetValueOrDefault(DopTrashSource);
            Need(original.Journal==0&&original.Dops.Count==1&&ownHeader is not null&&
                ownHeader["form"].MatchesNative("")&&ownHeader["note"].MatchesNative("keep original DS note ")&&
                original.Retained[0]["form"].MatchesNative("r4")&&original.Retained[5]["id"].MatchesNative(52991L)&&original.Retained[6]["id"].MatchesNative(81362L),
                "AF exact native header or retained row differs");
            Console.WriteLine($"DS_TRASH_BASELINE folder={DopTrashOwner} form=r4 legal={DopTrashLegal} main={DopTrashParent} ds={DopTrashSource} own_form=blank J0");Console.Out.Flush();
            var profile=Path.Combine(runRoot,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();Need(Wait(main.InitializeWorkspaceAsync(offerRetry:false),"AF actual workspace"),"startup failed");
            main.RetentionOpen(DopTrashSource);var host=Named<ContentControl>(main,"PageHost");
            SqlWriteFeedCursor Floor()=>F(main,"ScopedShellCursor") as SqlWriteFeedCursor??throw new InvalidOperationException("DS native cursor absent");
            IEnumerable<DocRow> Documents()=>F(main,"_docs") as IEnumerable<DocRow>??throw new InvalidOperationException("DS actual navigation absent");
            bool Idle()=>F(main,"_emptyKpTrashBusy") is false&&F(main,"_emptyKpTrashPending") is null&&F(main,"_shellTrashBusy") is false&&F(main,"_shellTrashPending") is null;
            bool Settled(long id)=>Equals(F(main,"ScopedShellNonce"),nonce)&&Equals(F(main,"CurrentMode"),NavigationMode.Contracts)&&Floor().ProtocolEpoch==epoch&&!Floor().IsPartial&&
                Equals(F(main,"_openDocumentId"),checked((int)id))&&host.Content is EstimateView editor&&editor.IsLoaded&&editor.CanTransferDocument&&
                F(editor,"_estimate") is EstimateDocument d&&d.ContractId==id&&main.IsCurrentEstimatePage(checked((int)id),DopTrashOwner,editor);
            Program.PumpUntil(()=>Settled(DopTrashSource)&&Idle(),"AF actual DS estimate");
            Guid moveSession=(Guid)F(main,"_emptyKpTrashSession")!,restoreSession=(Guid)F(main,"_shellTrashSession")!;
            Need(moveSession!=Guid.Empty&&restoreSession!=Guid.Empty&&moveSession!=restoreSession,"wrong DS UI session identities");
            (MenuItem Item,DopMove Command,DopMove.Basis Basis) OpenMove()
            {
                var more=Named<Button>((EstimateView)host.Content,"MoreActionsButton");
                var menu=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
                var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Удалить документ…"));
                Program.PumpUntil(()=>menu.IsOpen&&item.Tag is not CancellationTokenSource,"AF actual DS menu native probe");
                try{Program.PumpUntil(()=>menu.IsOpen&&item.IsEnabled&&F(F(item.Tag,"Command"),"Adapter") is DopMove,"AF exact pre-probed DS route");}
                finally{Console.WriteLine($"DS_TRASH_MENU enabled={item.IsEnabled} tooltip=<{item.ToolTip}> status=<{Named<TextBlock>(main,"StatusText").Text}>");Console.Out.Flush();}
                var actual=(DopMove)F(F(item.Tag,"Command"),"Adapter")!;
                var basis=(DopMove.Basis)F(actual,"original")!;
                var independently=Wait(DopMove.CaptureAsync(cs,nonce,Floor(),Documents().Single(d=>d.Id==DopTrashSource),actual.Intent.OperationId,moveSession),"AF independent native preimage");
                Need(ReferenceEquals(menu.PlacementTarget,more)&&basis.Evidence.OldId==DopTrashSource&&basis.Evidence.ObjectId==DopTrashOwner&&basis.Evidence.ParentMainId==DopTrashParent&&
                    basis.Evidence.AgreementId==DopTrashLegal&&basis.Evidence.CompanyId==DopTrashCompany&&basis.ObjectName==folderName&&basis.Digest==independently.Digest&&basis.Family==independently.Family&&
                    actual.Intent.RequestFingerprint==new DopMove(nonce,independently).Intent.RequestFingerprint,"actual DS menu did not capture exact native source");
                return (item,actual,basis);
            }
            var cancel=OpenMove();
            using(var marker=new FileStream(markerPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(marker,new{Database=runDb,DatabaseGuid=runGuid,Deployment=nonce,Epoch=epoch,Source=DopTrashSource,Parent=DopTrashParent,Stale=stale,moveSession,restoreSession,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            void MovePrompt(Window w,DopMove.Basis basis,bool approve)
            {
                Need(w is WorkspaceDeletionDialog&&ReferenceEquals(w.Owner,main)&&w.Title=="Перенос ДС в корзину"&&Body(w).Contains(basis.Title,StringComparison.Ordinal)&&
                    Body(w).Contains(basis.ObjectName,StringComparison.Ordinal)&&Body(w).Contains($"ID {DopTrashParent}",StringComparison.Ordinal),"wrong owned DS move prompt");
                var no=Choice(w,"Отмена");var yes=Choice(w,"Продолжить");Need(no.IsDefault&&!yes.IsDefault,"unsafe DS default");Click(approve?yes:no);
            }
            if(stale)
            {
                // The exact old confirmation owns a native r4 folder basis.
                // A genuinely independent existing typed peer form write is
                // committed exactly once while that actual modal is alive.
                var peerBasis=Wait(ObjectHeader.CaptureDialogAsync(cs,nonce,DopTrashOwner,displayed:Floor(),requireUnambiguousLegalCard:true),"AG exact peer form basis");
                Need(peerBasis.Display.Name==folderName&&peerBasis.Display.Form=="r4"&&peerBasis.Tags.Count(t=>t.Key=="dns")==1&&peerBasis.Tags.Count(t=>t.Key=="r4")==1,
                    "AG exact stale form/alternative tag absent");
                Guid peerSession=Guid.NewGuid();var peer=ObjectHeader.Create(nonce,peerBasis.SelectForm("dns"),peerBasis.Display with {Form="dns"},Guid.NewGuid(),peerSession,preserveUnchangedDisplay:true);
                var changed=peer.Intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
                Need(peerSession!=moveSession&&peerSession!=restoreSession&&changed is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Object,DopTrashOwner,"form")&&
                    change.Expected.MatchesNative("r4")&&change.Desired.MatchesNative("dns"),"peer command changes more than the exact selected folder form");
                var prepared=SqlWriteExecutor.Prepare(peer.Intent,peer);
                var expectedRetained=original.Retained.Select(row=>new Dictionary<string,DopNativeCell>(row,StringComparer.Ordinal)).ToArray();
                var oldForm=expectedRetained[0]["form"];
                expectedRetained[0]["form"]=new(oldForm.SqlType,SqlWriteValue.From("dns"));
                var peerExpected=original with {Retained=expectedRetained};
                bool peerStarted=false,clicked=false;phase="held_form_peer";
                Drive(main,"AG actual held DS move with independent typed form peer",()=>Click(cancel.Item),()=>clicked&&Idle(),w=>
                {
                    Need(!peerStarted&&w is WorkspaceDeletionDialog&&ReferenceEquals(w.Owner,main)&&w.Title=="Перенос ДС в корзину"&&
                        Body(w).Contains(cancel.Basis.Title,StringComparison.Ordinal)&&Body(w).Contains(folderName,StringComparison.Ordinal)&&
                        Body(w).Contains($"ID {DopTrashParent}",StringComparison.Ordinal),"wrong actual held DS confirmation; never answer");
                    peerStarted=true;
                    // The distinct SQL peer runs off the dispatcher, not a
                    // second UI flag or raw DML. No replay if COMMIT unknown.
                    var result=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,prepared)).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                    var receipt=SqlWriteReceipt.RequireConfirmed(peerSession,peer.Intent,result);
                    Need(peer.IsConfirmedCurrentAsync(cs,peerBasis.Cursor,peerSession,result).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult(),"peer native form not confirmed/current");
                    using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                    {
                        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                        using var query=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations;",conn,tx);
                        using var rd=query.ExecuteReader();Need(rd.Read()&&rd.GetGuid(0)==peer.Intent.OperationId&&rd.GetGuid(1)==peerSession&&
                            ((byte[])rd.GetValue(2)).SequenceEqual(Convert.FromHexString(peer.Intent.RequestFingerprint))&&rd.GetInt32(3)==SqlWriteReceiptCodec.Version&&rd.GetByte(4)==1&&rd.IsDBNull(6),"wrong sole durable peer receipt");
                        var native=SqlWriteReceiptCodec.Decode((byte[])rd.GetValue(5),peer.Intent);Need(native.Changes.SequenceEqual(receipt.Changes)&&!rd.Read()&&!rd.NextResult(),"peer durable receipt or additional operation differs");rd.Close();tx.Commit();
                    }
                    CheckDopFrame(peerExpected,ReadDopNative(cs,nonce,epoch),1,DopTrashSource);
                    Need(w.IsVisible&&w.IsLoaded,"original confirmation no longer held after peer write");
                    Console.WriteLine($"DS_TRASH_STALE_PEER confirmed={peer.Intent.OperationId:D} r4->dns J1 original_ds_untouched=true");Console.Out.Flush();
                    phase="stale_yes";clicked=true;MovePrompt(w,cancel.Basis,true);
                });
                var refusal=Named<TextBlock>(main,"StatusText").Text;
                Console.WriteLine($"DS_TRASH_STALE_RESULT_STATUS <{refusal}>");Console.Out.Flush();
                CheckDopFrame(peerExpected,ReadDopNative(cs,nonce,epoch),1,DopTrashSource);
                Need(peerStarted&&clicked&&Idle()&&Documents().Any(d=>d.Id==DopTrashSource)&&
                    (refusal.Contains("измен",StringComparison.OrdinalIgnoreCase)||refusal.Contains("отклон",StringComparison.OrdinalIgnoreCase)),
                    "stale DS confirmation did not refuse visibly; inspect J1 only, no replay");
                main.RetentionOpen(DopTrashParent);Program.PumpUntil(()=>Settled(DopTrashParent),"AG retained original parent opens");
                main.RetentionOpen(DopTrashSource);Program.PumpUntil(()=>Settled(DopTrashSource),"AG original DS reopens after stale refusal");
                CheckDopFrame(peerExpected,ReadDopNative(cs,nonce,epoch),1,DopTrashSource);
                main.Close();Need(!main.IsVisible&&!File.Exists(meta.ReportPath),"clean AG close or strict meta guard failed");main=null;
                Console.WriteLine($"DS_TRASH_STALE_PASS peer={peer.Intent.OperationId:D} stale_move={cancel.Command.Intent.OperationId:D} J1 peer_only=true old_form=r4 new_form=dns original_ds_form=blank original_parent={DopTrashParent} original_ds={DopTrashSource} native_retained=true reopen=true meta_rev=0 one_shot=true");return 0;
            }
            bool declined=false;phase="move_no";Drive(main,"AF actual DS cancel",()=>Click(cancel.Item),()=>declined&&Idle(),w=>{Need(!declined,"duplicate DS cancel");declined=true;MovePrompt(w,cancel.Basis,false);});
            CheckDopFrame(original,ReadDopNative(cs,nonce,epoch),0,DopTrashSource);Need(Settled(DopTrashSource),"cancel changed DS editor");
            var move=OpenMove();Need(move.Command.Intent.OperationId!=cancel.Command.Intent.OperationId,"canceled command reused");
            bool approved=false,notice=false;long trashId=0;phase="move_yes";
            Drive(main,"AF actual DS move",()=>Click(move.Item),()=>approved&&Idle(),w=>
            {
                if(!approved){approved=true;MovePrompt(w,move.Basis,true);return;}
                Need(!notice&&w.GetType()==typeof(Window)&&ReferenceEquals(w.Owner,main)&&w.Title=="ДС в корзине","unexpected DS confirmation/readback window");
                var journal=ReadJournal(cs,nonce,moveSession);var result=Confirmed(journal,move.Command.Intent,epoch);
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,move.Basis.Cursor);
                    trashId=move.Command.ReadConfirmedEntry(conn,tx,moveSession,result,cursor,default);tx.Commit();
                }
                Need(trashId>0&&Body(w).Contains($"Запись №{trashId}",StringComparison.Ordinal)&&Body(w).Contains(move.Basis.Title,StringComparison.Ordinal)&&
                    Body(w).Contains(move.Basis.ObjectName,StringComparison.Ordinal),"wrong DS move notice receipt");notice=true;Click(Choice(w,"ОК"));
            });
            var moved=ReadDopNative(cs,nonce,epoch);Console.WriteLine($"DS_TRASH_POST_MOVE J{moved.Journal} notice={notice} status=<{Named<TextBlock>(main,"StatusText").Text}>");Console.Out.Flush();
            Need(notice&&trashId>0&&!Documents().Any(d=>d.Id==DopTrashSource),"DS move not displayed as confirmed; stop, never replay");CheckDopFrame(original,moved,1,null);
            var list=Wait(SqlServerTrash.ReadOwnedStageListAsync(cs,nonce,0,epoch,default,includeStandalone:true,displayed:Floor()),"AF exact paired trash list");
            var entry=list.Entries.Single(e=>e.Id==trashId);Need(entry.IsPairedEmptyDop&&entry.PairedEmptyDopRestoreAvailable&&entry.Rows==0&&entry.StageOf is null,"paired DS trash restore unavailable");
            Console.WriteLine($"DS_TRASH_MOVED own={move.Command.Intent.OperationId:D} trash={trashId} J1 exact retained parent/collateral preserved");Console.Out.Flush();
            var top=Named<MenuItem>(main,"MainMenuItem");top.IsSubmenuOpen=true;
            var trashItem=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Корзина (удалённые карточки и документы)…"));
            TrashWindow? trashWindow=null;bool restoreClicked=false,restoreApproved=false;phase="restore_yes";
            Drive(main,"AF actual paired DS restore",()=>Click(trashItem),()=>restoreApproved&&trashWindow is {IsVisible:false}&&Idle(),w=>
            {
                if(w is TrashWindow dialog)
                {
                    Need(ReferenceEquals(dialog.Owner,main)&&(trashWindow is null||ReferenceEquals(dialog,trashWindow)),"wrong DS trash window");trashWindow=dialog;
                    if(restoreClicked)return;var grid=Named<DataGrid>(dialog,"TrashGrid");if(F(dialog,"_loadCancellation") is not null||!grid.IsEnabled)return;
                    var row=grid.Items.Cast<object>().Single(r=>F(r,"Id") is long id&&id==trashId);
                    Need(F(row,"Entry") is SqlServerTrash.TrashEntry actual&&actual==entry,"wrong exact paired DS entry");grid.SelectedItem=row;
                    var restore=Named<Button>(dialog,"RestoreButton");Need(restore.IsEnabled,"actual paired DS restore disabled");restoreClicked=true;
                    dialog.Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>Click(restore)));return;
                }
                Need(restoreClicked&&!restoreApproved&&trashWindow is not null&&Body(w).Contains($"Запись №{trashId}",StringComparison.Ordinal)&&
                    Body(w).Contains("в исходный договор",StringComparison.Ordinal),"wrong paired DS restore prompt");restoreApproved=true;
                Question(w,trashWindow!,"Восстановление допсоглашения",move.Basis.Title,move.Basis.ObjectName,true);
            });
            var selected=trashWindow?.ScopedEmptyDopSelection??throw new InvalidOperationException("paired DS selection absent");
            Need(SqlServerTrash.SameTrashMetadata(selected.Entry,entry)&&selected.Evidence==move.Basis.Evidence&&selected.Family==move.Basis.Family&&selected.PayloadDigest==move.Basis.Digest,
                "actual paired restore source differs from exact move");
            var restoreJournal=ReadJournal(cs,nonce,restoreSession);var restoreOracle=new DopRestore(nonce,selected,restoreJournal.Operation,restoreSession);
            long restored=Wait(restoreOracle.ReadConfirmedRestoredIdAsync(cs,restoreSession,Confirmed(restoreJournal,restoreOracle.Intent,epoch)),"AF exact generated DS restored ID");
            Need(restored!=DopTrashSource&&restored!=DopTrashParent&&restoreJournal.Operation!=move.Command.Intent.OperationId,"wrong new DS identity");
            phase="restored_owner";Program.PumpUntil(()=>Settled(restored)&&Idle(),"AF actual restored DS opens");
            CheckDopFrame(original,ReadDopNative(cs,nonce,epoch),2,restored);
            Need(Documents().Single(d=>d.Id==restored) is {Kind:"dop",Positions:0,Locked:false} restoredDoc&&restoredDoc.ObjectId==DopTrashOwner&&
                restoredDoc.BaseContractId==DopTrashParent&&restoredDoc.LegalIdentity?.AgreementId==DopTrashLegal&&restoredDoc.CompanyId==DopTrashCompany&&
                !Documents().Any(d=>d.Id==DopTrashSource),"actual original parent/legal navigation differs");
            main.RetentionOpen(DopTrashParent);Program.PumpUntil(()=>Settled(DopTrashParent),"AF original parent still opens");
            main.RetentionOpen(checked((int)restored));Program.PumpUntil(()=>Settled(restored),"AF restored DS reopen");
            CheckDopFrame(original,ReadDopNative(cs,nonce,epoch),2,restored);main.Close();Need(!main.IsVisible&&!File.Exists(meta.ReportPath),"clean AF close or strict meta guard failed");main=null;
            Console.WriteLine($"DS_TRASH_PASS moved={DopTrashSource} trash={trashId} restored={restored} move={move.Command.Intent.OperationId:D} restore={restoreJournal.Operation:D} J2 original_parent={DopTrashParent} original_legal={DopTrashLegal} folder_form=r4 ds_form=blank raw_header={ownHeader!.Count} peer=true reopen=true meta_rev=0 one_shot=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine($"DS_TRASH_RED phase={phase}: {ex}");Console.Error.Flush();if(File.Exists(markerPath))Environment.Exit(1);return 1;}
        finally{AppDomain.CurrentDomain.FirstChanceException-=Diagnostic;main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}