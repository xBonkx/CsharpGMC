using System.Collections;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Exact coordinator-pinned fresh restored copy and inventoried native item.
// Neither merge, delete nor price edit.
internal static class RuntimeFinalQaCatalogRenameChecks
{

    internal static int Run(string manifestPath)
    {
        var evidenceRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225");
        var fixedManifest=Path.Combine(evidenceRoot,"finalQACatalogRenameB-target.json");
        // Fresh, separately restored test copy on the present coordinator laptop.
        // The installer proved 40 original tables and the enabled rename ranges.
        const string freshRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812b-catalog-rename-qa";
        var freshManifest=Path.Combine(freshRoot,"approved-target.json");
        bool freshTarget=Path.GetFullPath(manifestPath)==freshManifest;
        bool fixedTarget=Path.GetFullPath(manifestPath)==fixedManifest || freshTarget;
        var server=freshTarget?"WIN-03810OJ4GLM":"WIN-PJILKU9M5U1";
        var database=freshTarget?"GmcSmetaPilot_TxMeasure_20261228CatalogRenameC":fixedTarget?"GmcSmetaPilot_Test_Dot_FinalQA_CatalogRename_20261227B":"GmcSmetaPilot_Test_Dot_FinalQA_CatalogRename_20261227A";
        var deployment=freshTarget?"98e178fe55e44a43b54712701800bf21":fixedTarget?"f4325d6599274cfb85418adab6dcbc97":"61d80f3c7640400fa06e4de610b1429c";
        var databaseGuid=Guid.Parse(freshTarget?"a5d9d31d-6e6e-4e2c-933b-758652a6f67b":fixedTarget?"8ece8e1e-b50c-4f04-a532-a3943771aa84":"09fb7e01-45af-48d1-a32a-c7fed044ac58");
        var epoch=Guid.Parse(freshTarget?"26d795fe-1464-4c74-a49b-f04a3420257d":fixedTarget?"4b2082d9-cc0a-46c5-ada1-b3aa0230d02c":"95dffb78-7b01-496c-b583-7afdc61ab1aa");
        var exactManifest=freshTarget?freshManifest:fixedTarget?fixedManifest:Path.Combine(evidenceRoot,"finalQACatalogRenameA-target.json");
        var exactInstall=freshTarget?freshRoot:Path.Combine(evidenceRoot,fixedTarget?"finalQACatalogRenameB-install":"finalQACatalogRenameA-install");
        var marker=freshTarget?Path.Combine(freshRoot,"catalog-rename-attempt.json"):Path.Combine(evidenceRoot,fixedTarget?"finalQACatalogRenameB-attempt.json":"finalQACatalogRenameA-attempt.json");
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
                Path.GetFullPath(manifestPath)==exactManifest && Environment.MachineName==server &&
                !File.Exists(marker),"exact fresh CatalogRename test copy / isolated desktop / unused receipt attempt required");
            using var manifest=System.Text.Json.JsonDocument.Parse(File.ReadAllText(exactManifest));
            var targetInfo=manifest.RootElement;
            string Read(System.Text.Json.JsonElement json,string name)=>json.GetProperty(name).GetString()??"";
            Need(Read(targetInfo,"Database")==database && Read(targetInfo,"Server")==server &&
                Guid.Parse(Read(targetInfo,"DatabaseGuid"))==databaseGuid &&
                Read(targetInfo,"EvidenceDirectory")==exactInstall,"wrong restored test manifest");
            using var installed=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(exactInstall,"installation-status.json")));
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
            return RunCore(lease,marker,2515,requireRetained:fixedTarget);
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }

    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_CATALOG_RENAME: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private sealed record NativeLinks(SqlWriteFeedCursor Cursor,SqlCatalogRenameCommand.NativeCard Card,
        object[][] Positions,object[][] History,long CollisionCount);

    private static Task<NativeLinks> ReadLinks(string cs,string nonce,SqlWriteFeedCursor floor,long id,string? proposedKey=null)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            Need(SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlCatalogRenameCommand.FixtureKind),
                "existing native catalog rename not enabled");
            var card=SqlCatalogRenameCommand.ReadNative(conn,tx,id,false,ct);
            Need(card is not null&&SqlCatalogRenameCommand.Reversible(card.Item)&&card.Item.Uses is >0 and <=256&&
                card.History.Count<100,"exact bounded native used catalog item absent");
            // Compare all raw fields, in addition to the production exact
            // owner/link witness. No row value or business file is printed.
            using var cmd=new SqlCommand("""
                SELECT p.* FROM dbo.positions p WHERE p.catalog_item_id=@id ORDER BY p.id;
                SELECT h.* FROM dbo.price_history h WHERE h.item_id=@id ORDER BY h.id;
                SELECT COUNT_BIG(*) FROM dbo.catalog_items WHERE [key]=@proposed;
                """,conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            cmd.Parameters.Add("@proposed",SqlDbType.NVarChar,600).Value=(object?)proposedKey??DBNull.Value;
            using var reg=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            object[][] Current()
            {
                var rows=new List<object[]>();
                while(reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    var values=new object[reader.FieldCount];
                    Need(reader.GetValues(values)==values.Length,"native linked row incomplete");
                    rows.Add(values);
                }
                return rows.ToArray();
            }
            var positions=Current();Need(reader.NextResult(),"native catalog price history missing");
            var history=Current();
            Need(reader.NextResult()&&reader.Read(),"proposed key count missing");
            var collisions=reader.GetInt64(0);
            Need(!reader.Read()&&!reader.NextResult()&&positions.LongLength==card!.Item.Uses&&
                history.Length==card.History.Count,"native catalog link count differs");
            return new NativeLinks(cursor,card!,positions,history,collisions);
        },CancellationToken.None);

    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
        _=>Equals(a,b)
    };
    private static bool SameRows(object[][] a,object[][] b)=>a.Length==b.Length&&
        a.Zip(b).All(pair=>pair.First.Length==pair.Second.Length&&
            pair.First.Zip(pair.Second).All(fields=>SameValue(fields.First,fields.Second)));
    private static void Preserve(NativeLinks original,NativeLinks actual,SqlCatalogRenameCommand.Row item)=>
        Need(actual.Card.Item==item&&SameRows(original.Positions,actual.Positions)&&SameRows(original.History,actual.History)&&
            actual.Cursor.IsCompletedContinuationOf(original.Cursor),"catalog metadata/linked positions/history postimage differs");

    private static SqlWriteReceipt ReadReceipt(string cs,string nonce,SqlWriteIntent intent)
    {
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
            r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6),
            "exact own catalog durable rename receipt absent");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),intent);
        Need(!r.Read()&&!r.NextResult(),"ambiguous durable catalog operation");
        r.Close();tx.Commit();return receipt;
    }
    private static SqlWriteIntent Captured(object attempt,Guid session,Guid epoch,SqlCatalogRenameCommand.Row before,
        SqlCatalogRenameCommand.Row desired,bool undo)
    {
        var command=P<SqlCatalogRenameCommand?>(attempt,"Command");
        var intent=P<SqlWriteIntent>(attempt,"Intent");
        bool Field(string field,string old,string after)=>intent.Changes.SingleOrDefault(c=>
            c.Target==new SqlWriteTarget(SqlWriteEntity.CatalogItem,before.Id,field)) is { } change&&
            change.Expected.MatchesNative(old)&&change.Desired.MatchesNative(after);
        Need(command is not null&&ReferenceEquals(command.Intent,intent)&&P<bool>(attempt,"IsUndo")==undo&&
            P<SqlCatalogUnusedMergeCommand?>(attempt,"Merge") is null&&P<SqlCatalogLeafMergeCommand?>(attempt,"Leaf") is null&&
            P<SqlCatalogDeleteCommand?>(attempt,"Delete") is null&&command.Original.Item==before&&command.Desired==desired&&
            intent.Kind==SqlCatalogRenameCommand.FixtureKind&&intent.ClientSessionId==session&&intent.ProtocolEpoch==epoch&&
            intent.Changes.Count==3&&Field("key",before.Key,desired.Key)&&Field("name",before.Name,desired.Name)&&Field("unit",before.Unit,desired.Unit)&&
            intent.Changes.Count(c=>!c.Expected.Equals(c.Desired))==2&&
            intent.Expectations.Contains(new SqlWriteExpectation(new(SqlWriteEntity.CatalogItem,before.Id,"linked_rows"),SqlWriteValue.From(before.Links))),
            "actual captured catalog command is not exact rename");
        return intent;
    }
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual catalog control unavailable");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private static SqlServerWorkspaceNavigation.CatalogEntry CurrentRow(DataGrid grid,long id)=>
        grid.Items.OfType<SqlServerWorkspaceNavigation.CatalogEntry>().Single(r=>r.Id==id);

    private static int RunCore(SqlWorkspaceStartupAdmission.OwnedStartupLease lease,string marker,long id,bool requireRetained)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            var cs=lease.ConnectionString;var nonce=lease.Nonce;var epoch=lease.Cursor.ProtocolEpoch;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var baseline=Await(ReadLinks(cs,nonce,lease.Cursor,id));
            var original=baseline.Card.Item;
            Need(id==2515&&original.Uses==1&&baseline.History.Length==1&&original.Key.Length==36&&
                original.Name.Length==33&&original.Unit.Length==2,"exact inventoried native catalog signature differs");
            var newName=original.Name.Trim()+" QA-"+Guid.NewGuid().ToString("N")[..12];
            var desired=original with{Name=newName,Key=Catalog.Key(newName,original.Unit)};
            Need(desired.Key!=original.Key&&desired.Key.Length<=600&&newName.Length<=2000&&
                RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,"exact fresh rename candidate absent");
            var keyProof=Await(ReadLinks(cs,nonce,baseline.Cursor,id,desired.Key));
            Preserve(baseline,keyProof,original);Need(keyProof.CollisionCount==0,"unique rename key already exists");
            Console.WriteLine($"FINAL_QA_CATALOG_BASELINE id={id} linked_positions={original.Uses} native_history={baseline.History.Length} journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-catalog-rename-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"fresh catalog workspace");
            Need(init.GetAwaiter().GetResult(),"fresh catalog startup failed");
            var menu=(MenuItem)shell.FindName("MainMenuItem");menu.IsSubmenuOpen=true;
            var entry=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u0421\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a \u043d\u043e\u043c\u0435\u043d\u043a\u043b\u0430\u0442\u0443\u0440\u044b\u2026"));
            Need(shell.IsLoaded&&shell.IsVisible&&menu.IsEnabled&&entry.IsEnabled&&
                ReferenceEquals(shell.FindName("MainMenuItem"),menu)&&
                menu.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),"actual current catalog menu unavailable");

            var phase=0;var promptPhase=0;
            CatalogWindow? dialog=null;PromptDialog? handled=null;
            SqlServerWorkspaceNavigation.CatalogPageBasis? beforeRefresh=null,beforeRename=null,beforeUndo=null,beforeHistory=null;
            SqlWriteIntent? forward=null,inverse=null;
            var historyOperations=new HashSet<Guid>();
            Guid session=Guid.Empty;
            bool retainedRename=false,retainedUndo=false,retainedRefresh=false;
            SqlWriteFeedCursor? finalCursor=null;
            var watch=Stopwatch.StartNew();
            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_CATALOG_RENAME timeout; inspect consumed fixture, never replay");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(150),Timeout.InfiniteTimeSpan);
            void Fail(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);}

            // A separate timer handles only the exact WPF PromptDialog in
            // our catalog. No OS message boxes, external windows or keyboard.
            var prompts=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(15)};
            prompts.Tick+=(_,_) =>
            {
                if(dialog is null)return;
                var prompt=Application.Current.Windows.OfType<PromptDialog>().SingleOrDefault(w=>w.Owner==dialog&&w.IsLoaded&&w.IsVisible);
                if(prompt is null||ReferenceEquals(prompt,handled))return;
                try
                {
                    handled=prompt;
                    var box=F<TextBox>(prompt,"Box");
                    var buttons=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(prompt).ToArray();
                    var nameTitle="\u041f\u0435\u0440\u0435\u0438\u043c\u0435\u043d\u043e\u0432\u0430\u0442\u044c";
                    var unitTitle="\u0415\u0434\u0438\u043d\u0438\u0446\u0430 \u0438\u0437\u043c\u0435\u0440\u0435\u043d\u0438\u044f";
                    if(promptPhase==1)
                    {
                        Need(prompt.Title==nameTitle&&box.Text==original.Name,"unexpected Cancel rename prompt");
                        promptPhase=2;Click(buttons.Single(b=>b.IsCancel));return;
                    }
                    if(promptPhase==3)
                    {
                        Need(prompt.Title==nameTitle&&box.Text==original.Name,"unexpected name prompt");
                        box.Text=newName;promptPhase=4;Click(buttons.Single(b=>b.IsDefault));return;
                    }
                    Need(promptPhase==4&&prompt.Title==unitTitle&&box.Text==original.Unit,"unexpected unit prompt");
                    // No other field changes, no merge. One-shot marker before
                    // approval of the ordinary rename and its own inverse.
                    using(var f=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        var bytes=Encoding.UTF8.GetBytes($"catalog={id} session={session:D} epoch={epoch:D}");
                        f.Write(bytes);f.Flush(true);
                    }
                    promptPhase=5;watch.Restart();Click(buttons.Single(b=>b.IsDefault));
                }
                catch(Exception ex){prompts.Stop();Fail(ex);}
            };

            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                var window=Application.Current.Windows.OfType<CatalogWindow>().SingleOrDefault(w=>w.Owner==shell&&w.IsLoaded);
                if(window is null)return;
                try
                {
                    Need(dialog is null||ReferenceEquals(dialog,window),"unexpected replacement catalog dialog");
                    dialog=window;
                    var pending=F<object?>(window,"_pendingRename");
                    if(phase==6&&forward is null&&pending is not null)
                        forward=Captured(pending,session,epoch,original,desired,false);
                    if(phase==8&&inverse is null&&pending is not null)
                        inverse=Captured(pending,session,epoch,desired,original,true);
                    if(F<bool>(window,"_writing")||F<bool>(window,"_previewing")||pending is not null)return;
                    var page=F<SqlServerWorkspaceNavigation.CatalogPageBasis?>(window,"_catalogPage");
                    var cursor=F<SqlWriteFeedCursor?>(window,"_catalogObservedCursor");
                    if(page is null||cursor is null)return;
                    var grid=F<DataGrid>(window,"_items");
                    if(grid.ItemsSource is null)return;
                    Need(grid.Items.OfType<SqlServerWorkspaceNavigation.CatalogEntry>().SequenceEqual(page.Rows.Take(200))&&
                        cursor.IsCompletedContinuationOf(baseline.Cursor),"current catalog page differs");
                    var rename=F<Button>(window,"_renameButton");var undo=F<Button>(window,"_undoRenameButton");
                    var historyGrid=F<DataGrid>(window,"_history");
                    var basis=F<SqlCatalogRenameCommand.Basis?>(window,"_renameBasis");
                    if(phase==0)
                    {
                        Need(grid.Items.OfType<SqlServerWorkspaceNavigation.CatalogEntry>().ElementAtOrDefault(2)?.Id==id,
                            "pinned item not at exact first-page rank3");
                        session=F<Guid>(window,"_renameSession");Need(session!=Guid.Empty,"catalog native session absent");
                        Console.WriteLine($"FINAL_QA_CATALOG_TIMING menu_page_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        // Merely locate the pinned item in the page which will
                        // continue to contain its old-name words after rename.
                        phase=1;watch.Restart();F<TextBox>(window,"_filter").Text=original.Name.Trim();return;
                    }
                    if(phase==1)
                    {
                        if(page.Query!=original.Name.Trim())return;
                        Need(page.Rows.Count==1&&page.Rows[0].Id==id,"exact inventoried filter no longer single matching item");
                        var row=CurrentRow(grid,id);
                        Console.WriteLine($"FINAL_QA_CATALOG_TIMING exact_filtered_page_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=2;watch.Restart();grid.SelectedItem=row;return;
                    }
                    if(phase==3)
                    {
                        if(ReferenceEquals(page,beforeRefresh))return;
                        var row=CurrentRow(grid,id);
                        retainedRefresh=ReferenceEquals(grid.SelectedItem,row);
                        Console.WriteLine($"FINAL_QA_CATALOG_READ_REFRESH item_remains=true selection_retained={retainedRefresh} page_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        Need(!requireRetained||retainedRefresh,"fixed actual Refresh lost current selection before any write");
                        phase=4;watch.Restart();if(!retainedRefresh)grid.SelectedItem=row;return;
                    }
                    if(phase==6)
                    {
                        if(ReferenceEquals(page,beforeRename))return;
                        var row=CurrentRow(grid,id);
                        Need(row.Name==desired.Name&&row.Unit==original.Unit,"confirmed renamed row not present on current page");
                        var own=F<object?>(window,"_renameHistory");Need(own is not null,"own rename receipt absent");
                        forward??=Captured(own!,session,epoch,original,desired,false);
                        Need(ReferenceEquals(P<SqlCatalogRenameCommand>(own!,"Command").Intent,forward),"own rename command replaced");
                        retainedRename=ReferenceEquals(grid.SelectedItem,row);
                        Console.WriteLine($"FINAL_QA_CATALOG_RENAME_PAGE item_remains=true selection_retained={retainedRename} submit_to_page_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        if(requireRetained&&!retainedRename)Console.Error.WriteLine("FIXED_ACCEPTANCE_FAILED: manual row reselect only to restore known own receipt");
                        phase=7;watch.Restart();if(!retainedRename)grid.SelectedItem=row;return;
                    }
                    if(phase==8)
                    {
                        if(ReferenceEquals(page,beforeUndo))return;
                        var row=CurrentRow(grid,id);
                        Need(row.Name==original.Name&&row.Unit==original.Unit&&F<object?>(window,"_renameHistory") is { } reversed&&P<bool>(reversed,"IsUndo"),
                            "confirmed Undo did not restore original card and keep its own inverse receipt");
                        inverse??=Captured(F<object>(window,"_renameHistory"),session,epoch,desired,original,true);
                        retainedUndo=ReferenceEquals(grid.SelectedItem,row);
                        Console.WriteLine($"FINAL_QA_CATALOG_UNDO_PAGE item_remains=true selection_retained={retainedUndo} submit_to_page_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=9;watch.Restart();if(!retainedUndo)grid.SelectedItem=row;return;
                    }

                    if(phase is 10 or 11 && ReferenceEquals(page,beforeHistory))return;
                    var selected=CurrentRow(grid,id);
                    if(phase is 10 or 11 && !ReferenceEquals(grid.SelectedItem,selected))
                    {
                        if(requireRetained)throw new InvalidOperationException("history changed selection");
                        grid.SelectedItem=selected;return;
                    }
                    if(!ReferenceEquals(grid.SelectedItem,selected)||basis is null||basis.Item.Id!=id||
                        !ReferenceEquals(basis.Cursor,cursor)||!rename.IsEnabled||!rename.IsVisible)return;
                    Need(basis.Item==(phase is 7 or 10?desired:original),"exact selected catalog owner differs");
                    var actualHistory=Await(SqlServerWorkspaceNavigation.CatalogOwnedHistoryAsync(cs,nonce,selected,page,cursor,cursor,
                        CancellationToken.None,inspectRename:true));
                    Need(actualHistory.Cursor.IsSameCompletedCheckpoint(cursor)&&actualHistory.Rename?.Item==basis.Item&&
                        historyGrid.Items.OfType<SqlServerWorkspaceNavigation.PriceHistoryEntry>().SequenceEqual(actualHistory.Rows),
                        "actual price-history list differs from native selected owner");
                    if(phase==2)
                    {
                        Need(undo.Visibility!=Visibility.Visible,"unexpected own Undo on fresh card");
                        Console.WriteLine($"FINAL_QA_CATALOG_TIMING selection_history_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        beforeRefresh=page;phase=3;watch.Restart();
                        Click(RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(window)
                            .Single(b=>Equals(b.Content,"\u041e\u0431\u043d\u043e\u0432\u0438\u0442\u044c")));return;
                    }
                    if(phase==4)
                    {
                        Need(undo.Visibility!=Visibility.Visible,"unexpected own Undo after pure refresh");
                        Console.WriteLine($"FINAL_QA_CATALOG_TIMING refresh_history_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        promptPhase=1;phase=5;watch.Restart();Click(rename);return;
                    }
                    if(phase==5)
                    {
                        Need(promptPhase==2&&F<object?>(window,"_renameHistory") is null&&
                            RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,"actual Cancel unexpectedly wrote");
                        Preserve(baseline,Await(ReadLinks(cs,nonce,cursor,id)),original);
                        Console.WriteLine($"FINAL_QA_CATALOG_CANCEL actual_cancel=true journal=0 elapsed_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        beforeRename=page;phase=6;promptPhase=3;Click(rename);
                        pending=F<object?>(window,"_pendingRename");
                        if(pending is not null)forward=Captured(pending,session,epoch,original,desired,false);
                        return;
                    }
                    if(phase==7)
                    {
                        Need(forward is not null&&undo.IsVisible&&undo.IsEnabled,"actual own Rename Undo unavailable");
                        Console.WriteLine($"FINAL_QA_CATALOG_TIMING postrename_selected_history_undo_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        var own=F<object?>(window,"_renameHistory");Need(own is not null,"own confirmed rename absent");
                        var ack=P<SqlWriteExecutionResult?>(own!,"Ack");
                        var ui=SqlWriteReceipt.RequireConfirmed(session,forward!,ack!);
                        Preserve(baseline,Await(ReadLinks(cs,nonce,cursor,id)),desired);
                        Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==1&&
                            ReadReceipt(cs,nonce,forward!).Changes.SequenceEqual(ui.Changes),"durable forward receipt differs");
                        Console.WriteLine("FINAL_QA_CATALOG_FORWARD actual_rename=true name_key_changed=true unit_unchanged=true linked_native_unchanged=true journal=1");
                        beforeUndo=page;phase=8;watch.Restart();Click(undo);
                        pending=F<object?>(window,"_pendingRename");
                        if(pending is not null)inverse=Captured(pending,session,epoch,desired,original,true);
                        return;
                    }
                    Need(phase is 9 or 10 or 11&&forward is not null&&inverse is not null,
                        "unexpected catalog history phase");
                    // Drive the same real button for inverse, redo and final restore.
                    var restored=phase!=10;
                    var expected=restored?original:desired;
                    Need(undo.IsVisible&&undo.IsEnabled&&Equals(undo.Content,restored?"Повторить переименование":"Отменить переименование"),
                        "the selected item offers the wrong history action");
                    var history=F<object>(window,"_renameHistory");
                    var intent=Captured(history,session,epoch,restored?desired:original,expected,restored);
                    var receipt=ReadReceipt(cs,nonce,intent);
                    var confirmed=SqlWriteReceipt.RequireConfirmed(session,intent,P<SqlWriteExecutionResult>(history,"Ack"));
                    Need((phase!=9||ReferenceEquals(intent,inverse))&&intent.OperationId!=forward!.OperationId&&
                        historyOperations.Add(intent.OperationId)&&receipt.Changes.SequenceEqual(confirmed.Changes)&&
                        receipt.Changes.Count==3&&receipt.Changes.Count(c=>!c.Before.Equals(c.After))==2&&
                        RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==phase-7,"missing or repeated native history receipt");
                    Preserve(baseline,Await(ReadLinks(cs,nonce,cursor,id)),expected);
                    if(phase<11){beforeHistory=page;phase++;Click(undo);return;}
                    finalCursor=cursor;phase=12;timer.Stop();prompts.Stop();
                    Click(RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(window)
                        .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c")));
                }
                catch(Exception ex){timer.Stop();prompts.Stop();Fail(ex);}
            };

            prompts.Start();timer.Start();watch.Restart();
            try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,entry));}
            finally{timer.Stop();prompts.Stop();menu.IsSubmenuOpen=false;}
            Need(phase==12&&finalCursor is not null&&!Application.Current.Windows.OfType<CatalogWindow>().Any(w=>w.Owner==shell),
                "actual catalog audit incomplete");
            Preserve(baseline,Await(ReadLinks(cs,nonce,finalCursor!,id)),original);
            Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==4&&!File.Exists(guard.ReportPath),
                "unexpected final journal or forbidden meta.rev");
            Console.WriteLine($"FINAL_QA_CATALOG_RENAME_RESULT actual_menu=true history=true refresh_selection_retained={retainedRefresh} cancel=true actual_rename=true rename_selection_retained={retainedRename} own_undo=true undo_selection_retained={retainedUndo} own_redo=true final_undo=true durable_receipts=4 original_restored=true linked_raw_unchanged=true journal=0->1->2->3->4 clean_close=true meta_rev=0 external_file_open=false timing=dispatcher_sample");
            // Even a reproduced UI selection defect restores original native
            // values via its real own Undo before failing fixed acceptance.
            return !requireRetained||(retainedRefresh&&retainedRename&&retainedUndo)?0:1;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
