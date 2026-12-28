using System.Collections;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A fresh separately restored coordinator-pinned supplied backup only.
// Tag note only; never edit a rule.
internal static class RuntimeFinalQaTagNoteChecks
{

    internal static int Run(string manifestPath)
    {
        // A newly restored full SQL copy with the exact native tag inventoried
        // before the official installation. The previous TagNoteA stays pinned
        // to its original one-use marker; it is not replayed for Redo.
        const string freshRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812e-tag-redo-qa";
        // A separate fresh native copy for new tag creation and cleanup.
        const string lifecycleRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812l-tag-lifecycle-qa";
        var lifecycleManifest=Path.Combine(lifecycleRoot,"approved-target.json");
        bool lifecycle=Path.GetFullPath(manifestPath)==lifecycleManifest;
        var freshManifest=Path.Combine(freshRoot,"approved-target.json");
        bool fresh=lifecycle||Path.GetFullPath(manifestPath)==freshManifest;
        var database=lifecycle?"GmcSmetaPilot_TxMeasure_20261228TagLifecycleJ":fresh?"GmcSmetaPilot_TxMeasure_20261228TagRedoE":"GmcSmetaPilot_Test_Dot_FinalQA_TagNote_20261227A";
        var server=fresh?"WIN-03810OJ4GLM":"WIN-PJILKU9M5U1";
        var deployment=lifecycle?"975406638c6f40dfa48c48b43fb3dfab":fresh?"63f67061bcd54d1eaf60e48ca23d6983":"6e50817c45f045f0ae4069c42ab39750";
        var databaseGuid=Guid.Parse(lifecycle?"8faee593-361c-4f63-95d9-f05cd168e32c":fresh?"dda8dcc0-7f83-43dc-8906-13dc936ef992":"1fdaa993-15a7-4931-99e4-b78790294fe8");
        var epoch=Guid.Parse(lifecycle?"a7ddd5a9-0107-489c-89b2-dd310016c54f":fresh?"d0ee6f3e-572c-430c-9332-4be6efc2a7e6":"b10da81f-8e1a-49f4-9162-64456ea89d8e");
        var evidenceRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225");
        var exactManifest=lifecycle?lifecycleManifest:fresh?freshManifest:Path.Combine(evidenceRoot,"finalQATagNoteA-target.json");
        var exactInstall=lifecycle?lifecycleRoot:fresh?freshRoot:Path.Combine(evidenceRoot,"finalQATagNoteA-install");
        var marker=lifecycle?Path.Combine(lifecycleRoot,"tag-lifecycle-attempt.json"):fresh?Path.Combine(freshRoot,"tag-redo-attempt.json"):Path.Combine(evidenceRoot,"finalQATagNoteA-attempt.json");
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
                Path.GetFullPath(manifestPath)==exactManifest && Environment.MachineName==server &&
                !File.Exists(marker),"exact fresh TagNoteA / isolated desktop / unused receipt attempt required");
            using var manifest=JsonDocument.Parse(File.ReadAllText(exactManifest));
            var targetInfo=manifest.RootElement;
            string Read(JsonElement json,string name)=>json.GetProperty(name).GetString()??"";
            Need(Read(targetInfo,"Database")==database && Read(targetInfo,"Server")==server &&
                Guid.Parse(Read(targetInfo,"DatabaseGuid"))==databaseGuid &&
                Read(targetInfo,"EvidenceDirectory")==exactInstall,"wrong restored test manifest");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(exactInstall,"installation-status.json")));
            var status=installed.RootElement;
            Need(Read(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED" &&
                Read(status,"Database")==database && Read(status,"Server")==server &&
                Guid.Parse(Read(status,"DatabaseGuid"))==databaseGuid &&
                Read(status,"Deployment")==deployment && Guid.Parse(Read(status,"Epoch"))==epoch &&
                status.GetProperty("ContractVersion").GetInt32()==1 &&
                status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),
                "wrong supplied-copy runtime installation evidence");
            var connection=Read(targetInfo,"ConnectionString");
            var target=new SqlRuntimeInstallTarget(connection,server,database,databaseGuid);
            using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                connection,deployment,epoch,timeout.Token));
            Need(lease.Nonce==deployment && lease.Cursor.ProtocolEpoch==epoch && !lease.Cursor.IsPartial,
                "pinned native startup cursor differs");
            return RunCore(lease,marker,1,fresh,lifecycle);
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }

    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_TAG_NOTE: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private sealed record References(SqlWriteFeedCursor Cursor,SqlServerWorkspaceReferenceWrites.TagValues Tag,
        object[][] Documents,object[][] Objects);
    private static Task<References> ReadReferences(string connection,string nonce,
        SqlWriteFeedCursor floor,SqlServerWorkspaceNavigation.TagEntry expected)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            Need(SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlTagUpdateCommand.FixtureKind),
                "existing native tag writer not enabled");
            var tag=SqlServerWorkspaceReferenceWrites.ReadTagForWrite(conn,tx,expected.Id,false,ct);
            Need(tag==SqlServerWorkspaceReferenceWrites.TagValues.FromDisplayed(expected),
                "raw native tag cannot match displayed exact row");
            // Exact native row images of only the references counted by the
            // existing tag directory. Never print data or open any file.
            using var cmd=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.form=@key ORDER BY c.id;
                SELECT o.* FROM dbo.objects o WHERE o.form=@key ORDER BY o.id;
                """,conn,tx);
            cmd.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=expected.Key;
            using var registration=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            object[][] Current()
            {
                var rows=new List<object[]>();
                while(reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    var values=new object[reader.FieldCount];
                    Need(reader.GetValues(values)==values.Length,"native tag reference row incomplete");
                    rows.Add(values);
                }
                return rows.ToArray();
            }
            var docs=Current();Need(reader.NextResult(),"native object references absent");
            var objects=Current();
            Need(!reader.NextResult()&&docs.LongLength==expected.Documents&&objects.LongLength==expected.Objects,
                "linked tag references differ from native directory count");
            return new References(cursor,tag,docs,objects);
        },CancellationToken.None);

    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
        _=>Equals(a,b)
    };
    private static bool SameNativeRows(object[][] a,object[][] b)=>a.Length==b.Length&&
        a.Zip(b).All(pair=>pair.First.Length==pair.Second.Length&&
            pair.First.Zip(pair.Second).All(fields=>SameValue(fields.First,fields.Second)));

    private sealed record Frame(SqlTagUpdateCommand.Snapshot Directory,References References,long Journal);
    private static Frame Native(string cs,string nonce,SqlWriteFeedCursor floor,long tagId)
    {
        var directory=Await(SqlTagUpdateCommand.CaptureOwnedSchema32Async(cs,nonce,displayed:floor));
        var selected=directory.Rows.Single(t=>t.Id==tagId);
        var refs=Await(ReadReferences(cs,nonce,directory.Cursor,selected));
        Need(directory.Cursor.IsCompletedContinuationOf(floor)&&refs.Cursor.IsSameCompletedCheckpoint(directory.Cursor),
            "native tag directory/reference snapshot checkpoint differs");
        return new(directory,refs,RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce));
    }
    private static void Preserve(Frame original,Frame actual,IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry> rows,long journal)
    {
        Need(actual.Journal==journal&&actual.Directory.Rows.SequenceEqual(rows)&&
            actual.References.Tag==SqlServerWorkspaceReferenceWrites.TagValues.FromDisplayed(rows.Single(t=>t.Id==original.References.Tag.Id))&&
            SameNativeRows(original.References.Documents,actual.References.Documents)&&
            SameNativeRows(original.References.Objects,actual.References.Objects),
            "native tag directory/note/rules/linked metadata or journal differs");
    }

    private static SqlWriteReceipt ReadReceipt(string cs,string nonce,SqlWriteIntent intent,bool generated=false)
    {
        // Read immutable committed evidence only. No Lookup/fence/replay.
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations WHERE operation_id=@operation;
            """,conn,tx);
        cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==intent.OperationId&&r.GetGuid(1)==intent.ClientSessionId&&
            ((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6)!=generated,
            "exact own tag durable receipt missing");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),intent);
        if(generated)receipt=new SqlWriteReceipt(intent,receipt.Changes){GeneratedIdentity=(byte[])r.GetValue(6)};
        Need(!r.Read()&&!r.NextResult(),"ambiguous durable tag operation");
        r.Close();tx.Commit();return receipt;
    }

    private static SqlWriteIntent Captured(object attempt,Guid session,Guid epoch,
        SqlServerWorkspaceNavigation.TagEntry original,string before,string after,bool undo)
    {
        var command=P<SqlTagUpdateCommand>(attempt,"Command");
        var intent=command.Intent;
        bool Field(string field,string old,string desired)=>intent.Changes.SingleOrDefault(c=>
            c.Target==new SqlWriteTarget(SqlWriteEntity.Tag,original.Id,field)) is { } change&&
            change.Expected.MatchesNative(old)&&change.Desired.MatchesNative(desired);
        Need(command.IsNoteOnly&&P<bool>(attempt,"UndoNote")==undo&&intent.Kind==SqlTagUpdateCommand.FixtureKind&&
            intent.ClientSessionId==session&&intent.ProtocolEpoch==epoch&&intent.Changes.Count==3&&
            Field("name",original.Name,original.Name)&&Field("rules",original.Rules,original.Rules)&&Field("note",before,after)&&
            intent.Changes.Count(c=>!c.Expected.Equals(c.Desired))==1&&
            intent.Expectations.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Tag,original.Id,"key"),SqlWriteValue.From(original.Key))),
            "actual captured tag note command differs");
        return intent;
    }

    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual tag control inaccessible");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private static void Editor(TagsWindow dialog,SqlServerWorkspaceNavigation.TagEntry tag,string expectedNote)
    {
        var list=F<ListBox>(dialog,"_list");
        var name=F<TextBox>(dialog,"_name");var note=F<TextBox>(dialog,"_note");
        Need(list.SelectedItem is SqlServerWorkspaceNavigation.TagEntry selected&&selected.Id==tag.Id&&
            F<long>(dialog,"_editingId")==tag.Id&&name.Text==tag.Name&&note.Text==expectedNote,
            "actual selected tag fields differ");
        using var json=JsonDocument.Parse(string.IsNullOrWhiteSpace(tag.Rules)?"{}":tag.Rules);
        Need(json.RootElement.ValueKind==JsonValueKind.Object,"exact visible rule shape invalid");
        foreach(var pair in F<Dictionary<string,CheckBox>>(dialog,"_rules"))
            Need((pair.Value.IsChecked==true)==(json.RootElement.TryGetProperty(pair.Key,out var value)&&value.ValueKind==JsonValueKind.True),
                "visible tag rule differs from native JSON");
        Need(!name.IsReadOnly&&!note.IsReadOnly&&F<Button>(dialog,"_saveButton").IsEnabled&&
            F<Button>(dialog,"_refreshButton").IsEnabled&&F<Button>(dialog,"_newButton").IsEnabled&&
            F<Button>(dialog,"_deleteButton").IsEnabled,"current tag directory permissions differ");
    }

    // Only the exact coordinator-pinned, private, unused lease is supplied.
    // Marker before the only actual write attempt; no replay on failure.
    private static int RunCore(SqlWorkspaceStartupAdmission.OwnedStartupLease lease,string marker,long tagId,bool fresh,bool lifecycle)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            var cs=lease.ConnectionString;var nonce=lease.Nonce;var epoch=lease.Cursor.ProtocolEpoch;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var baseline=Native(cs,nonce,lease.Cursor,tagId);
            var original=baseline.Directory.Rows.Single(t=>t.Id==tagId);
            var neighbor=baseline.Directory.Rows.FirstOrDefault(t=>t.Id!=tagId);
            Need(baseline.Journal==0&&tagId==1&&original is {Documents:5,Objects:0,Note.Length:<=16000}&&
                !string.IsNullOrWhiteSpace(original.Key)&&original.Key.Length<=32&&neighbor is not null,
                "exact existing referenced native tag/neighbor absent");
            if(fresh)
                Need(baseline.Directory.Rows.Count==3 &&
                    SqlServerPeopleAccess.OrderStateDigest("tag-redo-qa",
                        original.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),original.Key,
                        original.Name,original.Rules,original.Note)=="3EFE539FBABA4B1C100487D076B4783F354E9BC1F1EFCA496DB338D212CE3773",
                    "exact freshly inventoried native tag signature differs");
            var sentinel="Final QA tag note "+Guid.NewGuid().ToString("N");
            Need(sentinel!=original.Note,"tag note sentinel collision");
            var changed=baseline.Directory.Rows.Select(t=>t.Id==tagId?t with {Note=sentinel}:t).ToArray();
            Console.WriteLine($"FINAL_QA_TAG_NOTE_BASELINE tag={tagId} rows={baseline.Directory.Rows.Count} linked_contracts={original.Documents} linked_objects={original.Objects} journal=0");

            var profile=Path.Combine(fresh?Path.GetDirectoryName(marker)!:Path.GetTempPath(),"gmc-finalqa-tag-note-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var watch=Stopwatch.StartNew();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"fresh tag workspace");
            Need(init.GetAwaiter().GetResult(),"fresh tag workspace failed");
            Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING workspace_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
            var menu=(MenuItem)shell.FindName("MainMenuItem");menu.IsSubmenuOpen=true;
            var entry=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u0422\u0435\u0433\u0438 \u0437\u0430\u043a\u0430\u0437\u0447\u0438\u043a\u043e\u0432 (\u043f\u0440\u0430\u0432\u0438\u043b\u0430)\u2026"));
            Need(shell.IsLoaded&&shell.IsVisible&&menu.IsEnabled&&entry.IsEnabled&&
                ReferenceEquals(shell.FindName("MainMenuItem"),menu)&&
                menu.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),"actual current tag menu unavailable");

            if(lifecycle)return RunLifecycleModal(shell,menu,entry,lease,marker,baseline,guard.ReportPath);
            var phase=0;TagsWindow? owner=null;
            IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry>? beforeRefresh=null;
            SqlWriteIntent? forward=null,inverse=null,redoIntent=null,restoreIntent=null;
            Guid session=Guid.Empty;
            Frame? postForward=null,postUndo=null,postRedo=null,postRestore=null;
            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_TAG_NOTE timeout; inspect consumed fixture, never replay");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                var dialog=Application.Current.Windows.OfType<TagsWindow>().SingleOrDefault(w=>w.Owner==shell);
                if(dialog is null||!dialog.IsLoaded)return;
                try
                {
                    Need(owner is null||ReferenceEquals(owner,dialog),"unexpected replacement tag dialog");
                    owner=dialog;
                    var basis=F<SqlTagUpdateCommand.Snapshot?>(dialog,"_scopedBasis");
                    if(F<ReferenceWindowOperation>(dialog,"_operation").IsBusy||F<bool>(dialog,"_loading")||basis is null)return;
                    var rows=F<IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry>>(dialog,"_tags");
                    var list=F<ListBox>(dialog,"_list");
                    Need(ReferenceEquals(basis.Rows,rows)&&ReferenceEquals(list.ItemsSource,rows)&&
                        basis.Cursor.IsCompletedContinuationOf(baseline.Directory.Cursor)&&
                        list.Items.OfType<SqlServerWorkspaceNavigation.TagEntry>().SequenceEqual(rows)&&
                        F<object?>(dialog,"_pendingTag") is null&&!F<bool>(dialog,"_dirty"),
                        "actual tag directory does not own clean current rows");
                    var note=F<TextBox>(dialog,"_note");var save=F<Button>(dialog,"_saveButton");
                    var undo=F<Button>(dialog,"_undoNoteButton");var redo=F<Button>(dialog,"_redoNoteButton");
                    if(phase==0)
                    {
                        Need(rows.SequenceEqual(baseline.Directory.Rows),"initial modal rows differ");
                        session=F<Guid>(dialog,"_tagSession");Need(session!=Guid.Empty,"native session absent");
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING menu_native_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        watch.Restart();list.SelectedItem=rows.Single(t=>t.Id==neighbor!.Id);phase=1;return;
                    }
                    if(phase==1)
                    {
                        Editor(dialog,neighbor!,neighbor!.Note);
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING neighbor_selection_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        watch.Restart();list.SelectedItem=rows.Single(t=>t.Id==tagId);phase=2;return;
                    }
                    if(phase==2)
                    {
                        Editor(dialog,original,original.Note);
                        Need(undo.Visibility!=Visibility.Visible&&redo.Visibility!=Visibility.Visible&&rows.SequenceEqual(baseline.Directory.Rows),"clean own target state differs");
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING target_selection_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        beforeRefresh=rows;phase=3;watch.Restart();Click(F<Button>(dialog,"_refreshButton"));return;
                    }
                    if(phase==3)
                    {
                        if(ReferenceEquals(rows,beforeRefresh))return;
                        Editor(dialog,original,original.Note);
                        Need(rows.SequenceEqual(baseline.Directory.Rows),"Refresh changed native directory");
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING refresh_native_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=4;watch.Restart();Click(save);return; // exact clean no-op
                    }
                    if(phase==4)
                    {
                        Editor(dialog,original,original.Note);
                        Need(undo.Visibility!=Visibility.Visible&&redo.Visibility!=Visibility.Visible,"clean no-op Save produced own history");
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING clean_noop_settled_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        Preserve(baseline,Native(cs,nonce,basis.Cursor,tagId),baseline.Directory.Rows,0);
                        Console.WriteLine("FINAL_QA_TAG_NOTE_READ_CONTROLS neighbor_selection=true target_selection=true exact_rules=true refresh_preserved_selection=true clean_noop=true journal=0");
                        using(var f=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        {
                            var bytes=Encoding.UTF8.GetBytes($"tag={tagId} session={session:D} epoch={epoch:D}");
                            f.Write(bytes);f.Flush(true);
                        }
                        note.Text=sentinel;
                        Need(F<bool>(dialog,"_dirty")&&save.IsEnabled&&undo.Visibility!=Visibility.Visible,"actual note edit did not admit Save");
                        phase=5;watch.Restart();Click(save);
                        var attempt=F<object?>(dialog,"_pendingTag");
                        Need(attempt is not null,"actual forward pending absent; never replay");
                        forward=Captured(attempt!,session,epoch,original,original.Note,sentinel,false);
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_SUBMITTED phase=forward operation={forward.OperationId:D} session={session:D}");
                        return;
                    }
                    if(phase==5)
                    {
                        Editor(dialog,original,sentinel);
                        Need(undo.IsEnabled&&undo.Visibility==Visibility.Visible&&redo.Visibility!=Visibility.Visible&&rows.SequenceEqual(changed),
                            "confirmed forward display/own Undo absent");
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING save_native_readback_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        var own=F<object?>(dialog,"_tagNoteUndo");Need(own is not null,"own forward receipt absent");
                        Need(ReferenceEquals(P<SqlTagUpdateCommand>(own!,"Command").Intent,forward)&&P<long>(own!,"TagId")==tagId,
                            "own forward intent replaced");
                        var ack=P<SqlWriteExecutionResult>(own!,"Result");
                        var ui=SqlWriteReceipt.RequireConfirmed(session,forward!,ack);
                        postForward=Native(cs,nonce,basis.Cursor,tagId);
                        Preserve(baseline,postForward,changed,1);
                        var durable=ReadReceipt(cs,nonce,forward!);
                        Need(durable.Changes.SequenceEqual(ui.Changes),"durable forward receipt differs");
                        Console.WriteLine("FINAL_QA_TAG_NOTE_FORWARD actual_save=true changed_fields=1 witness_fields=3 own_receipt=true linked_metadata_unchanged=true journal=1");
                        phase=6;watch.Restart();Click(undo);
                        var attempt=F<object?>(dialog,"_pendingTag");
                        Need(attempt is not null,"actual inverse pending absent; never replay");
                        inverse=Captured(attempt!,session,epoch,original,sentinel,original.Note,true);
                        Need(inverse.OperationId!=forward!.OperationId,"inverse reused operation ID");
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_SUBMITTED phase=undo operation={inverse.OperationId:D}");
                        return;
                    }
                    void CheckOwnHistory(string field,SqlWriteIntent intent)
                    {
                        var own=F<object?>(dialog,field);
                        Need(own is not null&&ReferenceEquals(P<SqlTagUpdateCommand>(own!,"Command").Intent,intent)&&
                            P<long>(own!,"TagId")==tagId,"own tag history changed intent");
                        var ack=SqlWriteReceipt.RequireConfirmed(session,intent,P<SqlWriteExecutionResult>(own!,"Result"));
                        Need(ReadReceipt(cs,nonce,intent).Changes.SequenceEqual(ack.Changes),"durable own note receipt differs");
                    }
                    if(phase==6)
                    {
                        Editor(dialog,original,original.Note);
                        Need(undo.Visibility!=Visibility.Visible&&F<object?>(dialog,"_tagNoteUndo") is null&&
                            redo.Visibility==Visibility.Visible&&redo.IsEnabled&&rows.SequenceEqual(baseline.Directory.Rows),
                            "actual own Undo did not restore original tag and expose exact Redo");
                        Console.WriteLine($"FINAL_QA_TAG_NOTE_TIMING undo_native_readback_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        postUndo=Native(cs,nonce,basis.Cursor,tagId);
                        Preserve(baseline,postUndo,baseline.Directory.Rows,2);
                        CheckOwnHistory("_tagNoteRedo",inverse!);
                        phase=7;watch.Restart();Click(redo);
                        var attempt=F<object?>(dialog,"_pendingTag");
                        Need(attempt is not null,"actual redo pending absent; never replay");
                        redoIntent=Captured(attempt!,session,epoch,original,original.Note,sentinel,false);
                        Need(redoIntent.OperationId!=forward!.OperationId&&redoIntent.OperationId!=inverse!.OperationId,"redo reused operation ID");
                        return;
                    }
                    if(phase==7)
                    {
                        Editor(dialog,original,sentinel);
                        Need(undo.Visibility==Visibility.Visible&&undo.IsEnabled&&redo.Visibility!=Visibility.Visible&&
                            F<object?>(dialog,"_tagNoteRedo") is null&&rows.SequenceEqual(changed),
                            "actual own Redo did not restore edited note and own Undo");
                        postRedo=Native(cs,nonce,basis.Cursor,tagId);Preserve(baseline,postRedo,changed,3);
                        CheckOwnHistory("_tagNoteUndo",redoIntent!);
                        phase=8;Click(undo);
                        var attempt=F<object?>(dialog,"_pendingTag");
                        Need(attempt is not null,"actual final restore pending absent; never replay");
                        restoreIntent=Captured(attempt!,session,epoch,original,sentinel,original.Note,true);
                        Need(new[]{forward!.OperationId,inverse!.OperationId,redoIntent!.OperationId,restoreIntent.OperationId}.Distinct().Count()==4,
                            "final restore reused operation ID");
                        return;
                    }
                    Editor(dialog,original,original.Note);
                    Need(phase==8&&undo.Visibility!=Visibility.Visible&&redo.Visibility==Visibility.Visible&&
                        F<object?>(dialog,"_tagNoteUndo") is null&&rows.SequenceEqual(baseline.Directory.Rows),
                        "actual final own Undo did not restore original tag");
                    postRestore=Native(cs,nonce,basis.Cursor,tagId);
                    Preserve(baseline,postRestore,baseline.Directory.Rows,4);
                    CheckOwnHistory("_tagNoteRedo",restoreIntent!);
                    phase=9;timer.Stop();
                    Click(RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog)
                        .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c")));
                }
                catch(Exception ex)
                {
                    // Unknown error or dirty/pending owner cannot be dismissed.
                    // Stop only this isolated test, leave evidence; no replay.
                    timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);
                }
            };
            timer.Start();watch.Restart();
            try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,entry));}
            finally{timer.Stop();menu.IsSubmenuOpen=false;}
            Need(phase==9&&owner is not null&&postForward is not null&&postUndo is not null&&postRedo is not null&&postRestore is not null&&
                !Application.Current.Windows.OfType<TagsWindow>().Any(w=>w.Owner==shell),"actual tag note audit incomplete");
            var final=Native(cs,nonce,postRestore!.Directory.Cursor,tagId);
            Preserve(baseline,final,baseline.Directory.Rows,4);
            Need(!File.Exists(guard.ReportPath),"forbidden global meta.rev access");
            Console.WriteLine($"FINAL_QA_TAG_NOTE_RESULT actual_menu=true selected_tag={tagId} read_controls=true actual_save=true own_undo=true own_redo=true durable_receipts=4 original_note_restored=true name_rules_key_unchanged=true linked_metadata_unchanged=true journal=0->1->2->3->4 clean_close=true no_external_file_open=true meta_rev=0 timing=dispatcher_sample");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }

    private static int RunLifecycleModal(MainWindow shell,MenuItem menu,MenuItem entry,
        SqlWorkspaceStartupAdmission.OwnedStartupLease lease,string marker,Frame baseline,string guardPath)
    {
        var cs=lease.ConnectionString;var nonce=lease.Nonce;var epoch=lease.Cursor.ProtocolEpoch;
        var name="QA tag "+Guid.NewGuid().ToString("N");const string note="QA generated tag";
        var key=GmcSmeta.Core.Domain.WorkspaceReferencePolicy.TagKey(name);
        Need(baseline.Directory.Rows.All(r=>r.Name!=name&&r.Key!=key),"new QA tag key collision");
        // Preserve the full native references of ALL pre-existing tags, not
        // just the selected referenced tag; compare at each same checkpoint.
        var otherRefs=baseline.Directory.Rows.Where(r=>r.Id!=baseline.References.Tag.Id)
            .ToDictionary(r=>r.Id,r=>Await(ReadReferences(cs,nonce,baseline.Directory.Cursor,r)));
        Need(otherRefs.Values.All(r=>r.Cursor.IsSameCompletedCheckpoint(baseline.Directory.Cursor)),"existing tag reference basis differs");
        var phase=0;Guid session=Guid.Empty;long id=0;TagsWindow? owner=null;
        bool dispatchingDelete=false;
        SqlWriteIntent? creation=null,deletion=null;
        SqlServerWorkspaceNavigation.TagEntry? created=null;Frame? final=null;
        using var watchdog=new System.Threading.Timer(_=>{
            Console.Error.WriteLine("FINAL_QA_TAG_LIFECYCLE timeout; never retry consumed fixture");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
        void CheckNative(Frame current,int journal,SqlServerWorkspaceNavigation.TagEntry? expected)
        {
            if(expected is null)
                Preserve(baseline,current,baseline.Directory.Rows,journal);
            else
            {
                Need(current.Directory.Rows.Where(r=>r.Id!=id).SequenceEqual(baseline.Directory.Rows)&&
                    current.Directory.Rows.Count==baseline.Directory.Rows.Count+1&&
                    current.Directory.Rows.Single(r=>r.Id==id)==expected,"unexpected new/old tag row image");
                Preserve(baseline,current,current.Directory.Rows,journal);
                var added=Await(ReadReferences(cs,nonce,current.Directory.Cursor,expected));
                Need(added.Cursor.IsSameCompletedCheckpoint(current.Directory.Cursor)&&
                    added.Tag==SqlServerWorkspaceReferenceWrites.TagValues.FromDisplayed(expected)&&
                    added.Documents.Length==0&&added.Objects.Length==0,"generated tag has unexpected native references");
            }
            foreach(var pair in otherRefs)
            {
                var old=pair.Value;
                var row=current.Directory.Rows.Single(r=>r.Id==pair.Key);
                var actual=Await(ReadReferences(cs,nonce,current.Directory.Cursor,row));
                Need(actual.Cursor.IsSameCompletedCheckpoint(current.Directory.Cursor)&&actual.Tag==old.Tag&&
                    SameNativeRows(old.Documents,actual.Documents)&&SameNativeRows(old.Objects,actual.Objects),
                    "existing neighboring tag references changed");
            }
            Need(!File.Exists(guardPath),"forbidden global meta.rev");
        }
        SqlWriteIntent Capture(TagsWindow dialog,string field,long target)
        {
            var pending=F<object?>(dialog,"_pendingTag");
            Need(pending is not null,"actual pending tag lifecycle command absent; do not replay");
            var command=P<SqlTagUpdateCommand>(pending!,"Command");
            var intent=command.Intent;
            Need(command.FixtureNonce==nonce&&!command.IsNoteOnly&&!P<bool>(pending!,"UndoNote")&&
                intent.ClientSessionId==session&&intent.ProtocolEpoch==epoch&&intent.Kind==SqlTagUpdateCommand.FixtureKind&&
                intent.Changes.Count==1&&intent.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Tag,target,field),
                "wrong typed tag lifecycle intent");
            return intent;
        }
        void ConfirmDeletion(TagsWindow dialog,Button delete,bool yes)
        {
            Exception? error=null;bool handled=false;
            CostTabToolbarChecks.OpenModal<Window>(()=>Click(delete),prompt=>
            {
                try
                {
                    Need(ReferenceEquals(prompt.Owner,dialog)&&prompt.Title=="\u0423\u0434\u0430\u043b\u0435\u043d\u0438\u0435 \u0442\u0435\u0433\u0430"&&
                        CostTabToolbarChecks.Walk<TextBlock>(prompt).Any(t=>t.Text=="\u0423\u0434\u0430\u043b\u0438\u0442\u044c \u0442\u0435\u0433 \u00ab"+name+"\u00bb? \u0423 0 \u043e\u0431\u044a\u0435\u043a\u0442\u043e\u0432 \u0431\u0443\u0434\u0435\u0442 \u0441\u043d\u044f\u0442\u043e \u043d\u0430\u0441\u043b\u0435\u0434\u043e\u0432\u0430\u043d\u0438\u0435 \u0442\u0435\u0433\u0430."),
                        "unexpected tag confirmation; never approve");
                    var buttons=CostTabToolbarChecks.Walk<Button>(prompt).ToArray();
                    var cancel=buttons.Single(b=>Equals(b.Content,"\u041e\u0442\u043c\u0435\u043d\u0430"));
                    var apply=buttons.Single(b=>Equals(b.Content,"\u0423\u0434\u0430\u043b\u0438\u0442\u044c"));
                    Need(cancel.IsDefault&&!apply.IsDefault&&cancel.IsEnabled&&apply.IsEnabled,
                        "actual default-safe unused tag confirmation unavailable");
                    handled=true;Click(yes?apply:cancel);
                }
                catch(Exception ex){error=ex;if(ReferenceEquals(prompt.Owner,dialog))prompt.Close();}
            });
            if(error is not null)throw new InvalidOperationException("tag confirmation failed",error);
            Need(handled,"tag deletion confirmation not handled");
        }
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            var dialog=Application.Current.Windows.OfType<TagsWindow>().SingleOrDefault(w=>w.Owner==shell);
            if(dialog is null||!dialog.IsLoaded||dispatchingDelete)return;
            try
            {
                Need(owner is null||ReferenceEquals(owner,dialog),"unexpected replacement tag dialog");
                owner=dialog;
                var basis=F<SqlTagUpdateCommand.Snapshot?>(dialog,"_scopedBasis");
                if(basis is null||F<ReferenceWindowOperation>(dialog,"_operation").IsBusy||F<bool>(dialog,"_loading"))return;
                Need(basis.Cursor.IsCompletedContinuationOf(baseline.Directory.Cursor)&&F<object?>(dialog,"_pendingTag") is null,
                    "actual lifecycle owner not current");
                var rows=F<IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry>>(dialog,"_tags");
                var list=F<ListBox>(dialog,"_list");
                var nameBox=F<TextBox>(dialog,"_name");var noteBox=F<TextBox>(dialog,"_note");
                var rules=F<Dictionary<string,CheckBox>>(dialog,"_rules");
                var save=F<Button>(dialog,"_saveButton");var add=F<Button>(dialog,"_newButton");
                var delete=F<Button>(dialog,"_deleteButton");
                Need(ReferenceEquals(list.ItemsSource,rows)&&ReferenceEquals(basis.Rows,rows)&&
                    F<object?>(dialog,"_tagNoteUndo") is null&&F<object?>(dialog,"_tagNoteRedo") is null,
                    "unsupported non-note inverse exposed");
                if(phase==0)
                {
                    Need(rows.SequenceEqual(baseline.Directory.Rows)&&!F<bool>(dialog,"_dirty")&&add.IsEnabled,
                        "initial actual tag directory differs");
                    session=F<Guid>(dialog,"_tagSession");Need(session!=Guid.Empty,"missing actual tag session");
                    phase=1;Click(add);return;
                }
                if(phase==1)
                {
                    Need(F<long>(dialog,"_editingId")==0&&list.SelectedItem is null&&!save.IsEnabled&&!delete.IsEnabled&&
                        !nameBox.IsReadOnly&&!noteBox.IsReadOnly&&rules.Values.All(r=>r.IsChecked!=true),
                        "actual empty tag creation draft unavailable");
                    nameBox.Text=name;noteBox.Text=note;rules["round_rows"].IsChecked=true;
                    Need(save.IsEnabled&&F<bool>(dialog,"_dirty")&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,
                        "new tag Save not admitted or premature write");
                    using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        var bytes=Encoding.UTF8.GetBytes($"session={session:D} epoch={epoch:D} generated-tag-only");
                        file.Write(bytes);file.Flush(true);
                    }
                    phase=2;Click(save);creation=Capture(dialog,"create",1);
                    Need(creation.Changes[0].Expected.MatchesNative(null),"creation is not exact generated insert");
                    Console.WriteLine($"FINAL_QA_TAG_LIFECYCLE_SUBMITTED phase=create operation={creation.OperationId:D}");
                    return;
                }
                Need(!F<bool>(dialog,"_dirty"),"confirmed lifecycle failed to settle clean");
                if(phase==2)
                {
                    var receipt=ReadReceipt(cs,nonce,creation!,generated:true);
                    Need(receipt.GeneratedIdentity is not null,"missing v2 generated tag payload");
                    var proof=SqlTagCreationIdentity.Decode(receipt.GeneratedIdentity!,creation!,nonce);
                    Need(proof is not null&&proof.Id>0&&proof.Key==key&&baseline.Directory.Rows.All(r=>r.Id!=proof.Id),
                        "invalid exact generated v2 tag ID/key");
                    id=proof!.Id;
                    var current=Native(cs,nonce,basis.Cursor,baseline.References.Tag.Id);
                    created=current.Directory.Rows.Single(r=>r.Id==id);
                    var expectedRules=GmcSmeta.Core.Domain.WorkspaceReferencePolicy.NormalizeRules("{\"round_rows\":true}");
                    Need(created is {Documents:0,Objects:0}&&created.Name==name&&created.Key==key&&created.Note==note&&
                        created.Rules==expectedRules&&receipt.Changes.Single().After.MatchesNative(
                            SqlActSignatureCommand.Digest(SqlServerWorkspaceReferenceWrites.TagValues.FromDisplayed(created) with {Id=0,Key=""})),
                        "native v2 generated tag or exact receipt differs");
                    CheckNative(current,1,created);
                    Editor(dialog,created,note);
                    Console.WriteLine($"FINAL_QA_TAG_LIFECYCLE_CREATE generated_id={id} exact_v2_key=true receipt=true journal=1");
                    phase=3;ConfirmDeletion(dialog,delete,false);return;
                }
                if(phase==3)
                {
                    CheckNative(Native(cs,nonce,basis.Cursor,baseline.References.Tag.Id),1,created);
                    Editor(dialog,created!,note);
                    phase=4;dispatchingDelete=true;
                    try
                    {
                        ConfirmDeletion(dialog,delete,true);
                        Program.PumpUntil(()=>F<object?>(dialog,"_pendingTag") is not null,"actual pending generated tag removal");
                        deletion=Capture(dialog,"delete",id);
                    }
                    finally{dispatchingDelete=false;}
                    Need(deletion.OperationId!=creation!.OperationId&&deletion.Changes[0].Expected.MatchesNative(
                        SqlActSignatureCommand.Digest(SqlServerWorkspaceReferenceWrites.TagValues.FromDisplayed(created!)))&&
                        deletion.Changes[0].Desired.MatchesNative(null),"wrong exact generated tag deletion receipt intent");
                    return;
                }
                Need(phase==4&&rows.All(r=>r.Id!=id),"unexpected tag lifecycle terminal state");
                _=ReadReceipt(cs,nonce,deletion!);
                final=Native(cs,nonce,basis.Cursor,baseline.References.Tag.Id);CheckNative(final,2,null);
                phase=5;timer.Stop();
                Click(RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog).Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c")));
            }
            catch(Exception ex){timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);}
        };
        timer.Start();
        try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,entry));}
        finally{timer.Stop();menu.IsSubmenuOpen=false;}
        Need(phase==5&&owner is not null&&final is not null&&!Application.Current.Windows.OfType<TagsWindow>().Any(w=>w.Owner==shell),
            "actual tag lifecycle/clean close incomplete");
        CheckNative(Native(cs,nonce,final!.Directory.Cursor,baseline.References.Tag.Id),2,null);
        Console.WriteLine("FINAL_QA_TAG_LIFECYCLE_RESULT create=true generated_v2_id_key=true deletion_cancel=true deletion=true durable_receipts=2 journal=0->1->2 all_original_tags_and_linked_rows_restored=true clean_close=true meta_rev=0 no_external_file_or_message=true no_invented_undo=true");
        return 0;
    }

}
