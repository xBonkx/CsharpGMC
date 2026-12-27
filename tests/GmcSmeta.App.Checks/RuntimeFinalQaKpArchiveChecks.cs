using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command=GmcSmeta.Core.Db.SqlServerWorkspace.SqlKpArchiveCommand;

namespace GmcSmeta.App.Checks;

// Nonempty ordinary KP archive/preview/restore (not Trash or toolbar Undo).
// Exact fresh supplied archive copy; no business setup DML or fallback writer.
internal static class RuntimeFinalQaKpArchiveChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_KP_ARCHIVE_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_KpArchive_20261229A",Deployment="44ded98336fb485ba02915fbe120ab54";
    private static readonly Guid DatabaseGuid=Guid.Parse("b56ebd5c-38f6-4b7b-9ff6-fa6d52940d94"),Epoch=Guid.Parse("1112d3fe-a391-4519-84ef-2509d539a48b");
    private const int Document=39,ObjectId=13,Positions=16;
    private static readonly int[] OriginalPositions=[16762,16764,16770,16772,16774,16776,16778,16779,16781,16783,16785,16787,16790,16794,16796,16798];
    private const long Company=2;
    private const string MarkerKey="gmc_kp_archived:39";
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQAKpArchiveA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_KP_ARCHIVE: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&
            guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),
            "exact fresh reviewed nonempty-KP archive fixture required; never replay");
    }
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("missing actual control "+name);
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual button inaccessible "+b.Name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private static void Click(MenuItem item)
    {
        Need(item.IsEnabled,"actual menu item inaccessible");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
    }
    private static T Wait<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static string Body(Window w)=>string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(w).Select(t=>t.Text));
    private static Button Choice(Window w,string text)=>CostTabToolbarChecks.Walk<Button>(w).Single(b=>Equals(b.Content,text));

    // Exact, owned, private WPF modal only. Unknown alerts never answered.
    private static void Confirm(MainWindow main,string phase,DocRow doc,bool archive,bool yes,Action open,Func<bool> done)
    {
        var before=Application.Current.Windows.Cast<Window>().ToHashSet();
        using var watchdog=new System.Threading.Timer(_=>
        {
            Console.Error.WriteLine("FINAL_QA_KP_ARCHIVE timeout "+phase+"; inspect native journal; never replay");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        bool handled=false;
        timer.Tick+=(_,_) =>
        {
            try
            {
                var dialogs=Application.Current.Windows.Cast<Window>().Where(w=>!before.Contains(w)&&w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,main)).ToArray();
                if(dialogs.Length==0)return;
                Need(dialogs.Length==1&&!handled,"unexpected duplicate owned confirmation");
                var w=dialogs[0];var title=archive?"Архивирование КП":"Возврат КП в работу";
                var body=archive?$"Перенести только КП «{doc.NavigationName}» в архив?":$"Вернуть КП «{doc.NavigationName}» в работу в исходной папке?";
                Need(w.GetType()==typeof(Window)&&w.Title==title&&Body(w).Contains(body,StringComparison.Ordinal)&&
                    (!archive||Body(w).Contains("Папка и остальные документы останутся в работе. Все данные КП сохранятся.",StringComparison.Ordinal)),
                    "unknown confirmation: never answer");
                var no=Choice(w,"Нет");var approve=Choice(w,"Да");
                Need(no.IsDefault&&!approve.IsDefault,"confirmation default must be No");
                handled=true;Click(yes?approve:no);
            }
            catch(Exception ex)
            {
                timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);
            }
        };
        Console.WriteLine("FINAL_QA_KP_ARCHIVE_PHASE "+phase);Console.Out.Flush();
        timer.Start();
        try{open();Program.PumpUntil(()=>handled&&done(),phase);}
        finally{timer.Stop();}
        Need(handled&&done(),phase+" failed");
    }

    private sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Receipt);
    private sealed record RawTable(string[] Columns,object?[][] Rows);
    private sealed record Audit(long Id,string Action);
    private sealed record Native(DocRow Metadata,SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,
        EstimateDocument Estimate,Dictionary<string,RawTable> Business,Journal[] Journal,IReadOnlySet<string> Kinds,string? Marker,bool MarkerExists,Audit[] Audit,long GlobalAuditCount);
    // Compare every scalar with its native CLR type, including FLOAT bits and
    // NULL; byte[] rowversions are exactly compared. No displayed rounding.
    private static bool SameValue(object? a,object? b)=>a is byte[] bytes?b is byte[] other&&bytes.SequenceEqual(other):
        b is not byte[]&&SqlWriteValue.From(a).MatchesNative(b);
    private static bool SameTable(RawTable a,RawTable b)=>a.Columns.SequenceEqual(b.Columns)&&a.Rows.Length==b.Rows.Length&&
        a.Rows.Zip(b.Rows).All(pair=>pair.First.Length==pair.Second.Length&&pair.First.Zip(pair.Second).All(v=>SameValue(v.First,v.Second)));

    private static Native Read(string cs,string nonce,SqlWriteFeedCursor displayed)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);SqlRuntimeAdmission.RequireEpoch(Epoch);
        using(var id=new SqlCommand("SELECT DB_NAME(),database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID()",conn,tx))
        using(var r=id.ExecuteReader())
            Need(r.Read()&&r.GetString(0)==Database&&r.GetGuid(1)==DatabaseGuid&&!r.Read()&&!r.NextResult(),"native catalog GUID differs");
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,displayed);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.IsSameCompletedCheckpoint(displayed)&&cursor.ProtocolEpoch==Epoch&&kinds.Contains(Command.FixtureKind),"native archive capability/cursor differs");
        var metadata=Workspace.ReadDocumentMetadata(conn,Document,default,tx)??throw new InvalidOperationException("missing exact native document");
        Need(metadata is {Id:Document,ObjectId:ObjectId,CompanyId:Company,Kind:"kp",StageOf:null,StageNo:0,Locked:false,StageRest:false,
            BaseContractId:null,LegalIdentity.AgreementId:null,LegalIdentity.AnnexNumber:""},"native ordinary KP identity differs");
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
        Need(graph.HasCompleteNativeSnapshot&&!graph.HasOtherContract,"complete independent financial graph required");
        var estimate=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        Need(estimate.ContractId==Document&&estimate.Systems==16&&estimate.Positions==Positions&&
            estimate.Rows.Where(r=>!r.IsSystem).Select(r=>r.Id).Order().SequenceEqual(OriginalPositions),"exact native estimate shape or position identities differ");
        string? marker=null;bool exists;
        using(var cmd=new SqlCommand("SELECT [key],[value] FROM dbo.meta WHERE [key]=@key;",conn,tx))
        {
            cmd.Parameters.AddWithValue("@key",MarkerKey);
            using var r=cmd.ExecuteReader();exists=r.Read();
            if(exists){Need(r.GetString(0)==MarkerKey&&!r.IsDBNull(1),"archive marker alias/physical NULL");marker=r.GetString(1);}
            Need(!r.Read()&&!r.NextResult(),"ambiguous archive marker");
        }
        Need(metadata.IsKpArchived==exists&&metadata.KpArchivedOn==(marker??""),"native archive metadata and marker differ");
        // Whole supplied business rows, not just totals or target counts. These
        // exact ID-ordered domains must be untouched by the marker command.
        string[] tables=["contracts","objects","systems","positions","procurement","acts","act_lines","agreements","attachments"];
        var business=new Dictionary<string,RawTable>(StringComparer.Ordinal);
        using(var cmd=new SqlCommand(string.Join("\n",tables.Select(t=>"SELECT * FROM dbo."+t+" ORDER BY id;")),conn,tx))
        using(var r=cmd.ExecuteReader())
        {
            for(int t=0;t<tables.Length;t++)
            {
                var columns=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
                int key=Array.IndexOf(columns,"id");Need(key>=0,"native table lacks exact ID");
                var rows=new List<object?[]>();long previous=0;
                while(r.Read())
                {
                    var values=Enumerable.Range(0,r.FieldCount).Select(i=>r.IsDBNull(i)?null:r.GetValue(i)).ToArray();
                    long rowId=Convert.ToInt64(values[key]);Need(rowId>previous,"duplicate/unordered native table identity");previous=rowId;
                    rows.Add(values);
                }
                business.Add(tables[t],new(columns,rows.ToArray()));
                Need(r.NextResult()==(t+1<tables.Length),"missing/extra native domain result");
            }
        }
        using(var cmd=new SqlCommand("SELECT [key],[value] FROM dbo.meta WHERE [key]<>@key ORDER BY [key];",conn,tx))
        {
            cmd.Parameters.AddWithValue("@key",MarkerKey);
            using var r=cmd.ExecuteReader();var rows=new List<object?[]>();var keys=new HashSet<string>(StringComparer.Ordinal);
            while(r.Read())
            {
                string key=r.GetString(0);Need(key!=MarkerKey&&keys.Add(key),"duplicate unrelated native meta key");
                rows.Add([key,r.IsDBNull(1)?null:r.GetValue(1)]);
            }
            Need(!r.NextResult(),"extra native meta result");business.Add("meta_other",new(["key","value"],rows.ToArray()));
        }
        var journal=new List<Journal>();
        using(var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx))
        using(var r=cmd.ExecuteReader())
        {
            while(r.Read())
            {
                Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6),
                    "unexpected non-applied/generated journal row");
                journal.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5)));
            }
            Need(!r.NextResult(),"extra native journal results");
        }
        var audit=new List<Audit>();long count;
        using(var cmd=new SqlCommand("""
            SELECT id,action FROM dbo.change_log
            WHERE entity=N'contract' AND entity_id=@doc AND contract_id=@doc AND object_id=@obj
                AND action IN(N'archive_kp',N'unarchive_kp') ORDER BY id;
            SELECT COUNT_BIG(*) FROM dbo.change_log;
            """,conn,tx))
        {
            cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@obj",ObjectId);
            using var r=cmd.ExecuteReader();
            while(r.Read())audit.Add(new(r.GetInt64(0),r.GetString(1)));
            Need(r.NextResult()&&r.Read(),"missing native audit count");count=r.GetInt64(0);
            Need(!r.Read()&&!r.NextResult(),"ambiguous native audit count");
        }
        tx.Commit();return new(metadata,cursor,graph,estimate,business,journal.ToArray(),kinds,marker,exists,audit.ToArray(),count);
    }
    private static object[] Visible(EstimateDocument estimate)=>estimate.Rows.Select(r=>(object)new
    { r.Kind,r.Id,r.SystemId,r.ParentSystemId,r.ParentPositionId,r.Num,r.Name,r.Unit,r.Qty,r.Price,r.Amount,r.IsSub,r.OutOfKp }).ToArray();
    private static object[] Visible(DataGrid grid)=>grid.Items.OfType<EstimateRow>().Select(r=>(object)new
    { r.Kind,r.Id,r.SystemId,r.ParentSystemId,r.ParentPositionId,r.Num,r.Name,r.Unit,r.Qty,r.Price,r.Amount,r.IsSub,r.OutOfKp }).ToArray();

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual shell missing");
        var host=Named<ContentControl>(main,"PageHost");
        var session=(Guid)F(main,"_kpArchiveSession")!;
        SqlWriteFeedCursor Floor()=>F(main,"ScopedShellCursor") as SqlWriteFeedCursor??throw new InvalidOperationException("native displayed cursor absent");
        DocRow CurrentRow()=>((IEnumerable<DocRow>)F(main,"_docs")!).Single(d=>d.Id==Document);
        bool Settled()=>Equals(F(main,"ScopedShellNonce"),nonce)&&Floor().ProtocolEpoch==Epoch&&!Floor().IsPartial&&
            F(main,"_kpArchiveBusy") is false&&F(main,"_kpArchivePending") is null&&Named<FrameworkElement>(main,"RootLayout").IsEnabled;
        bool Opened()=>Settled()&&F(main,"_openDocumentId") is int id&&id==Document&&host.Content is EstimateView editor&&
            editor.IsLoaded&&editor.CanTransferDocument&&F(editor,"_materialsPrewarmScheduled") is false&&
            main.IsCurrentEstimatePage(Document,ObjectId,editor);
        bool Detached()=>Settled()&&host.Content is not EstimateView&&F(main,"_openDocumentId") is null&&
            F(main,"_estimateCache") is Dictionary<int,EstimateView> cache&&!cache.ContainsKey(Document);
        Program.PumpUntil(()=>Opened()&&ReferenceEquals(host.Content,page),"actual original ordinary KP");
        var baseline=Read(cs,nonce,Floor());
        Need(baseline.Journal.Length==0&&!baseline.MarkerExists&&baseline.Business["contracts"].Rows.Length==53&&
            baseline.Business["positions"].Rows.Length==20979&&!baseline.Metadata.IsKpArchived&&
            baseline.Estimate.Totals.Total==113992m,"pristine original nonempty KP dataset required");
        Need(F(page,"_estimate") is EstimateDocument original&&Visible(original).SequenceEqual(Visible(baseline.Estimate))&&
            original.Totals.Total==baseline.Estimate.Totals.Total,"actual original display differs");
        var originalObject=((IEnumerable<ObjectRow>)F(main,"_objects")!).Single(o=>o.Id==ObjectId&&!o.Archived);
        // Do not commit the first marker unless the real return navigation is available.
        Need(Named<RadioButton>(main,"ArchiveMode") is {IsEnabled:true,IsVisible:true}&&
            Named<RadioButton>(main,"KpMode") is {IsEnabled:true,IsVisible:true}&&
            Named<TreeView>(main,"NavigationTree").IsVisible,"actual archive/return navigation controls unavailable before any action");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,ObjectId,StartedUtc=DateTime.UtcNow});

        Native Frame(string label,int journal,string? marker)
        {
            var now=Read(cs,nonce,Floor());Need(now.Journal.Length==journal&&now.Journal.Select(j=>j.Operation).Distinct().Count()==journal&&
                now.Journal.All(j=>j.Session==session)&&now.MarkerExists==(marker is not null)&&now.Marker==marker&&
                now.Metadata==(baseline.Metadata with {KpArchivedOn=marker??""})&&now.Kinds.SetEquals(baseline.Kinds)&&
                SqlLinkedFinancialGraph.Same(baseline.Graph,now.Graph)&&Visible(now.Estimate).SequenceEqual(Visible(baseline.Estimate))&&
                now.Estimate.Totals.Total==baseline.Estimate.Totals.Total&&
                now.GlobalAuditCount==baseline.GlobalAuditCount+journal&&now.Audit.Length==baseline.Audit.Length+journal&&
                now.Audit.Take(baseline.Audit.Length).SequenceEqual(baseline.Audit)&&
                now.Audit.Skip(baseline.Audit.Length).Select(a=>a.Action).SequenceEqual(new[]{"archive_kp","unarchive_kp"}.Take(journal))&&
                baseline.Business.All(p=>now.Business.TryGetValue(p.Key,out var table)&&SameTable(p.Value,table))&&
                ((IEnumerable<ObjectRow>)F(main,"_objects")!).Single(o=>o.Id==ObjectId)==originalObject&&
                CurrentRow().IsKpArchived==(marker is not null),"native or displayed collateral mismatch "+label);
            Console.WriteLine($"FINAL_QA_KP_ARCHIVE_FRAME {label} journal={journal} marker={marker??"absent"} graph_cells={now.Graph.Cells.Count} business_domains={now.Business.Count}");return now;
        }
        Command Capture(bool archive)
        {
            var row=CurrentRow();
            var cmd=Wait(Command.CaptureAsync(cs,nonce,Floor(),row,Guid.NewGuid(),session,stages:[]),"read-only exact archive basis");
            Need(cmd.Archive==archive&&cmd.DocumentId==Document&&cmd.ObjectId==ObjectId&&cmd.DocumentIds.SequenceEqual([Document])&&
                !cmd.IsGroup&&!cmd.RetainsActiveStages&&cmd.FixtureNonce==nonce&&cmd.Intent.Changes is [var change]&&
                change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,Document,"kp_archive_marker")&&
                (archive?change.Expected.MatchesNative(null)&&change.Desired.Value is string:change.Expected.Value is string&&change.Desired.MatchesNative(null))&&
                cmd.Intent.Expectations.Any(x=>x.Target.Field=="kp_archive_key_exists"&&x.Expected.MatchesNative(!archive)),
                "read-only native archive command shape differs");
            return cmd;
        }
        Guid Verify(Command oracle,Native after,IReadOnlySet<Guid> previous)
        {
            var j=after.Journal.Single(x=>!previous.Contains(x.Operation));
            // Reconstruct expectation from the BEFORE snapshot only, rebind
            // actual durable operation ID, do not prepare/submit any oracle.
            var old=oracle.Intent;
            var intent=new SqlWriteIntent(j.Operation,session,old.Kind,old.Changes,old.Expectations,old.AtomicGroupId,old.ProtocolEpoch);
            Need(j.Operation!=Guid.Empty&&j.Session==session&&j.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),
                "actual durable request fingerprint differs");
            var decoded=SqlWriteReceiptCodec.Decode(j.Receipt,intent);
            var outcome=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,decoded.Changes));
            var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,outcome);
            Need(receipt.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,Document,"kp_archive_marker")&&
                change.After.MatchesNative(after.Marker)&&change.Before.Equals(old.Changes.Single().Expected),"exact marker receipt differs");
            Console.WriteLine($"FINAL_QA_KP_ARCHIVE_RECEIPT {j.Operation} archive={oracle.Archive} durable_hash=true marker=true");return j.Operation;
        }
        MenuItem ArchiveItem()
        {
            var actions=Named<Button>((EstimateView)host.Content,"MoreActionsButton");
            var menu=CostTabToolbarChecks.OpenMenu(actions,()=>Click(actions));
            var item=menu.Items.OfType<MenuItem>().Single(x=>Equals(x.Header,"Перенести КП в архив…"));
            Need(item.IsEnabled,"actual ordinary archive item not enabled");return item;
        }
        Confirm(main,"archive default No",CurrentRow(),true,false,()=>Click(ArchiveItem()),()=>Opened()&&ReferenceEquals(host.Content,page));
        Frame("archive-no",0,null);
        var archive=Capture(true);string archiveMarker=(string)archive.Intent.Changes.Single().Desired.Value!;
        Confirm(main,"archive actual Yes",CurrentRow(),true,true,()=>Click(ArchiveItem()),()=>Detached()&&CurrentRow().IsKpArchived);
        Need(Named<TextBlock>(main,"StatusText").Text=="КП перенесено в архив","native archive publication status missing");
        var archived=Frame("archive-yes",1,archiveMarker);Guid archiveOp=Verify(archive,archived,new HashSet<Guid>());

        void SelectDocument(RadioButton mode,NavigationMode expected,bool archivedMode)
        {
            Need(mode.IsEnabled&&mode.IsVisible,"actual navigation mode unavailable");
            mode.IsChecked=true; // real Checked route, no direct private open
            Program.PumpUntil(()=>Settled()&&Equals(F(main,"CurrentMode"),expected)&&
                F(main,"_objectNodes") is Dictionary<int,TreeViewItem> objects&&objects.ContainsKey(ObjectId),"actual navigation mode");
            var objectNode=((Dictionary<int,TreeViewItem>)F(main,"_objectNodes")!)[ObjectId];
            Need(objectNode.Tag is ObjectRow row&&row.Id==ObjectId&&!row.Archived,"actual native object branch differs");
            objectNode.IsExpanded=true;
            Program.PumpUntil(()=>F(main,"_documentNodes") is Dictionary<int,TreeViewItem> nodes&&nodes.ContainsKey(Document),"actual document tree member");
            var node=((Dictionary<int,TreeViewItem>)F(main,"_documentNodes")!)[Document];
            Need(node.Tag is DocRow shown&&shown.Id==Document&&shown.ObjectId==ObjectId&&shown.IsKpArchived==archivedMode,"exact live tree member differs");
            node.BringIntoView();
            var provider=new TreeViewItemAutomationPeer(node).GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
            Need(provider is not null,"actual tree selection unavailable");provider!.Select();
        }
        SelectDocument(Named<RadioButton>(main,"ArchiveMode"),NavigationMode.Archive,true);
        FrameworkElement? preview=null;DataGrid? grid=null;Button? restore=null;
        Program.PumpUntil(()=>
        {
            preview=host.Content as FrameworkElement;
            if(preview is null||preview.GetType().Name!="ArchivedKpPreview"||!Equals(F(main,"_openDocumentId"),Document))return false;
            grid=CostTabToolbarChecks.Walk<DataGrid>(preview).SingleOrDefault();
            restore=CostTabToolbarChecks.Walk<Button>(preview).SingleOrDefault(x=>Equals(x.Content,"Вернуть КП в работу…"));
            return grid?.ItemsSource is not null&&restore is {IsEnabled:true,IsVisible:true};
        },"actual archived read-only preview");
        Need(preview is not null&&grid is {IsReadOnly:true,CanUserAddRows:false,CanUserDeleteRows:false}&&grid.Columns.All(c=>c.IsReadOnly||c is DataGridBoundColumn {Binding:System.Windows.Data.Binding {Mode:System.Windows.Data.BindingMode.OneWay}})&&
            grid.Items.OfType<EstimateRow>().Count(r=>!r.IsSystem)==Positions&&Visible(grid).SequenceEqual(Visible(baseline.Estimate))&&
            CostTabToolbarChecks.Walk<TextBlock>(preview).Any(t=>t.Text=="КП в архиве · только просмотр · итог "+Money.Format(baseline.Estimate.Totals.Total)+" ₽")&&
            restore is not null&&!ReferenceEquals(host.Content,page),"actual read-only archived rows/totals/controls differ");
        Confirm(main,"restore default No",CurrentRow(),false,false,()=>Click(restore!),()=>Settled()&&ReferenceEquals(host.Content,preview)&&CurrentRow().IsKpArchived);
        Frame("restore-no",1,archiveMarker);
        var restoreBasis=Capture(false);
        Confirm(main,"restore actual Yes",CurrentRow(),false,true,()=>Click(restore!),()=>Detached()&&!CurrentRow().IsKpArchived);
        Need(Named<TextBlock>(main,"StatusText").Text=="КП возвращено в работу","native restore publication status missing");
        var restored=Frame("restore-yes",2,null);_ = Verify(restoreBasis,restored,new HashSet<Guid>{archiveOp});
        var oldJournal=archived.Journal.Single();var retained=restored.Journal.Single(j=>j.Operation==archiveOp);
        Need(retained.Session==oldJournal.Session&&retained.Hash.SequenceEqual(oldJournal.Hash)&&retained.Receipt.SequenceEqual(oldJournal.Receipt),"original archive receipt was not retained");
        SelectDocument(Named<RadioButton>(main,"KpMode"),NavigationMode.Kp,false);
        Program.PumpUntil(()=>Opened()&&!ReferenceEquals(host.Content,page),"actual restored ordinary KP");
        Need(F(host.Content,"_estimate") is EstimateDocument reopened&&Visible(reopened).SequenceEqual(Visible(baseline.Estimate))&&
            reopened.Totals.Total==baseline.Estimate.Totals.Total,"restored actual KP differs");
        Frame("reopened",2,null);
        Console.WriteLine("FINAL_QA_KP_ARCHIVE PASS actual default No/Yes, native marker receipt, read-only preview, restore No/Yes, two exact receipts, original business graph/owner restored; no toolbar Undo");return 0;
    }
}
