using System.Diagnostics;
using System.IO;
using System.Text.Json;
using GmcSmeta.Core.Db;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Explicit disposable Pilot only. The shared launcher also verifies the native
// database GUID, runtime deployment, epoch and ordinary KP before opening WPF.
internal static class RuntimeSectionStepsChecks
{
    internal static void RequireTarget()
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var db=new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION")).InitialCatalog;
        var guid=Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"));
        if (Env("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase) &&
                k is not ("GMC_INPUT_DISPOSABLE_COPY" or "GMC_INPUT_DATABASE_GUID") && Env(k)!="") ||
            (db,Env("GMC_COST_DOCUMENT")) switch
            {
                ("GmcSmetaPilot_Test_Dot_DocOps_20261230Y","30073")=>guid!=Guid.Parse("32c03b9a-5592-42a9-9a00-1eaf90c4e60f"),
                ("GmcSmetaPilot_Test_Dot_LargeInput13_20261226","30072")=>guid!=Guid.Parse("d84ae60a-356f-43c1-83e8-ee31fcde9bd1"),
                _=>true
            }) throw new InvalidOperationException("Exact disposable section test target required.");
    }

    internal static int RunOwned(string path)
    {
        path=Path.GetFullPath(path);
        var target=OwnedEstimateOpeningGrantChecks.ReadManifest(path,sectionHistory:true);
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));
        int count=manifest.RootElement.GetProperty("FixtureProfile").GetString()=="SECTION_HISTORY_300"?300:10000;
        var directory=Path.GetDirectoryName(path)!;
        using var marker=new FileStream(Path.Combine(directory,"section-history.consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var output=Directory.CreateDirectory(Path.Combine(directory,"history-wpf")).FullName;
        void Set(string key,string value)=>Environment.SetEnvironmentVariable(key,value);
        Set("GMC_SMETA_SQL_CONNECTION",target.Connection);Set("GMC_S01_TAB_NONCE",target.Nonce);
        Set("GMC_S01_TAB_EPOCH",target.Epoch.ToString("N"));Set("GMC_S01_TAB_OUTPUT",output);
        Set("GMC_S01_TAB_ONLY","Estimate");Set("GMC_S01_TAB_DOCUMENT_INDEX","0");
        Set("GMC_S01_STRICT_META_REV","1");Set("GMC_SMETA_NO_UPDATE","1");Set("GMC_SMETA_AUTO_RESTART","0");
        Set("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
        if (OwnedEstimateOpeningGrantChecks.ReadProof(target).JournalRows!=0) throw new Exception("Fresh J0 required");
        EstimateUiSettings.CheckProfileDirectory=output;
        return OwnedS01TabChecks.Run(page=>
        {
            var doc=(EstimateDocument)typeof(EstimateView).GetField("_estimate",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(page)!;
            if(doc.Positions!=count || doc.Locked || doc.Systems!=1) throw new Exception("Wrong initial section fixture");
            if(Run(page,target.Connection,doc.ContractId,"stay",history:true)!=0) throw new Exception("Section history write failed");
        },sectionRows:count);
    }

    private static string Native(SqlConnection conn,int document)
    {
        using var query=new SqlCommand("""
            SELECT (SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                   (SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@doc ORDER BY p.id FOR JSON PATH,INCLUDE_NULL_VALUES)
            """,conn);
        query.Parameters.AddWithValue("@doc",document);
        using var reader=query.ExecuteReader();
        if(!reader.Read())throw new Exception("Missing native frame");
        return reader.GetString(0)+reader.GetString(1);
    }

    internal static int Run(EstimateView page,string cs,int document,string scenario,bool history=false)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        var w=Window.GetWindow(page);
        w.Activate();
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var add=(Button)page.FindName("AddRowButton");
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Field(string name)=>typeof(EstimateView).GetField(name,flags)!.GetValue(page);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.HasNestedCacheActivity;
        Program.PumpUntil(()=>Idle() && (!history || Field("_materialsPrewarmScheduled") is false &&
            Field("_initialEstimateOpening") is null && page.CanTransferDocument),"idle");
        if(history) w.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        EstimateDocument Document()=>(EstimateDocument)Field("_estimate")!;
        var before=Document();
        var first=grid.Items.OfType<EditableEstimateRow>().First(r=>r.IsSystem);
        void Select(EditableEstimateRow row)
        {
            grid.SelectedItem=row;
            grid.CurrentCell=new DataGridCellInfo(row,(DataGridColumn)page.FindName("NameColumn"));
            grid.Focus();
        }
        Select(first);
        var tag="QA068-"+Guid.NewGuid().ToString("N")[..8];
        void State(string msg)=>Console.WriteLine($"{msg} active={w.IsActive} selected={(grid.SelectedItem as EditableEstimateRow)?.Source.SystemId} current={ReferenceEquals(grid.SelectedItem,grid.CurrentItem)} drafts={grid.Items.OfType<EditableEstimateRow>().Count(r=>r.IsPendingInsert)} recovery={page.HasCellRecovery}");
        State("initial");
        var timer=new Stopwatch();
        SqlTransaction? held=null;
        void Prompt(bool child,bool cancel=false,bool sibling=false)
        {
            CostTabToolbarChecks.OpenModal<PromptDialog>(()=>typeof(EstimateView).GetMethod("AddSectionAsync",flags)!.Invoke(page,[child]), dialog=>{
                CostTabToolbarChecks.Walk<TextBox>(dialog).Single().Text=tag+(sibling?"-second":child?"-child":"");
                var button=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,cancel?"Отмена":"Сохранить"));
                if(child && !cancel && scenario=="modal")
                {
                    held!.Rollback();
                    Program.PumpUntil(()=>grid.Items.OfType<EditableEstimateRow>().Any(r=>!r.IsVirtual && r.Name==tag),"parent published under prompt");
                }
                timer.Restart();button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            });
            State("prompt "+timer.Elapsed.TotalMilliseconds);
        }
        void Add()
        {
            if(!add.IsEnabled)throw new Exception("add disabled");
            timer.Restart();add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,add));State("add "+timer.Elapsed.TotalMilliseconds);
        }
        int resets=0;
        bool countingHistory=true;
        ((System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged+=(_,e)=>{
            if(countingHistory && e.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset)resets++;
        };
        Prompt(false,true);
        if(!Idle() || !ReferenceEquals(first,grid.SelectedItem))throw new Exception("cancel");
        if(history)
        {
            Program.PumpUntil(()=>Idle() && Field("_materialsPrewarmScheduled") is false && page.CanTransferDocument,"settle cancel");
            Select(first);
        }
        using var conn=new SqlConnection(cs);conn.Open();
        var nativeBefore=history?Native(conn,document):null;
        using var tx=conn.BeginTransaction();held=tx;
        using var gate=new SqlCommand("select top 1 id from dbo.systems with(tablockx,holdlock)",conn,tx);gate.ExecuteScalar();
        Prompt(false);
        if (page.HasCellRecovery) throw new Exception($"context invalidated idle={Idle()} nested={page.HasNestedCacheActivity} snapshot={ReferenceEquals(Document(),before)} anchor={ReferenceEquals(first,grid.SelectedItem)}");
        Program.PumpUntil(()=>grid.Items.OfType<EditableEstimateRow>().Any(r=>r.IsPendingInsert),"draft");
        State("before SQL");
        bool ExportReady()=> (bool)typeof(EstimateView).GetMethod("CanOpenKpExportMenu",flags)!.Invoke(page,null)!;
        void RequireCloseBarrier(bool blocked)
        {
            var args=new System.ComponentModel.CancelEventArgs();
            typeof(EstimateView).GetMethod("SaveHost_Closing",flags)!.Invoke(page,[w,args]);
            if(args.Cancel!=blocked || ExportReady()==blocked) throw new Exception("Close or export gate");
        }
        if(history)
        {
            var heading=grid.SelectedItem;
            var filter=typeof(EstimateView).GetMethod("ApplyFilter",flags)!;
            if(!(bool)filter.Invoke(page,filter.GetParameters().Select(p=>p.DefaultValue).ToArray())! ||
                heading is not EditableEstimateRow {IsPendingInsert:true} || !grid.Items.Contains(heading) ||
                !ReferenceEquals(grid.SelectedItem,heading))throw new Exception("Single draft lost on ApplyFilter");
            grid.UpdateLayout();
            if(grid.ItemContainerGenerator.ContainerFromItem(heading) is not DataGridRow {IsVisible:true})
                throw new Exception("Draft outside viewport");
            RequireCloseBarrier(true);
            Console.WriteLine("FILTER SCROLL BARRIERS");
        }
        if (scenario!="modal") Add();
        Prompt(true,true);
        if (grid.Items.OfType<EditableEstimateRow>().Any(r=>r.Name==tag+"-child")) throw new Exception("cancel child");
        Prompt(true);Add();Add();
        if (scenario=="stay") Prompt(true,sibling:true);
        var drafts=grid.Items.OfType<EditableEstimateRow>().Where(r=>r.IsPendingInsert).ToArray();
        if (drafts.Length!=(scenario=="modal"?3:scenario=="stay"?6:5) ||
            drafts.Any(r=>r.Id>=0) || drafts.Select(r=>r.Id).Distinct().Count()!=drafts.Length ||
            !ReferenceEquals(grid.SelectedItem,drafts.Last(r=>r.IsSystem)) || !ReferenceEquals(grid.CurrentCell.Item,grid.SelectedItem) ||
            !page.HasUnsettledCacheWrites || page.CanTransferDocument || scenario!="modal" && !ReferenceEquals(Document(),before))
            throw new Exception("Pending selection, temporary IDs or transfer guard");

        void History(bool undo,int expected=-1)
        {
            var button=(Button)page.FindName(undo?"UndoButton":"RedoButton");
            if(!button.IsEnabled)throw new Exception($"Disabled history undo={undo} step={expected} idle={Idle()} enabled={page.IsEnabled} status={((TextBlock)w.FindName("StatusText")).Text}");
            timer.Restart();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            Console.WriteLine($"history undo={undo} step={expected} handler_ms={timer.Elapsed.TotalMilliseconds:F3}");
            if(expected<0)return;
            int Depth()=>((System.Collections.ICollection)Field("_scopedUndo")!).Count;
            try { Program.PumpUntil(()=>timer.Elapsed.TotalSeconds>12 || page.HasCellRecovery || Field("_saveError")!=null || Idle() && Depth()==expected,"section history"); }
            finally { Console.WriteLine($"depth={Depth()} settle_ms={timer.Elapsed.TotalMilliseconds:F3} resets={resets} error={Field("_saveError")} status={((TextBlock)w.FindName("StatusText")).Text}"); }
            if(Depth()!=expected || !Idle() || page.HasCellRecovery || Field("_saveError")!=null ||
                Document().Totals.Total!=before.Totals.Total || Document().Totals.Vat!=before.Totals.Vat)
                throw new Exception("Unsettled section history, totals or VAT mismatch");
        }
        if(history)
        {
            History(true);
            if(grid.Items.Contains(drafts[^1])) throw new Exception("Unsent undo kept sibling");
            History(false);
            if(!ReferenceEquals(grid.SelectedItem,drafts[^1])) throw new Exception("Local redo lost draft");
        }
        if(scenario=="move") Select(first);
        timer.Restart();if(scenario!="modal")tx.Rollback();
        Program.PumpUntil(()=>Field("_blankBurst")==null,"drain");State("drained "+timer.Elapsed.TotalMilliseconds);
        Console.WriteLine($"resets={resets} error={Field("_saveError")}");
        if(page.HasCellRecovery||Field("_saveError")!=null)return 2;
        using var query=new SqlCommand("select s.id,s.parent_id,count(p.id) from dbo.systems s left join dbo.positions p on p.system_id=s.id where s.contract_id=@doc and s.name like @tag group by s.id,s.parent_id order by s.id",conn);
        query.Parameters.AddWithValue("@doc",document);query.Parameters.AddWithValue("@tag",tag+"%");
        using var reader=query.ExecuteReader();
        if(!reader.Read()||!reader.IsDBNull(1)||reader.GetInt32(2)!=(scenario=="modal"?0:1))throw new Exception("root");
        var root=Convert.ToInt64(reader[0]);
        if(!reader.Read()||Convert.ToInt64(reader[1])!=root||reader.GetInt32(2)!=2)throw new Exception("child");
        if(scenario=="stay" && (!reader.Read()||Convert.ToInt64(reader[1])!=root||reader.GetInt32(2)!=0))throw new Exception("sibling");
        if(reader.Read() || Document().Totals.Total!=before.Totals.Total || Document().Totals.Vat!=before.Totals.Vat ||
            Document().Positions!=before.Positions+(scenario=="modal"?2:3)) throw new Exception("duplicates, counts or totals");
        var names=Document().Rows.Where(r=>r.IsSystem && r.Name.StartsWith(tag,StringComparison.Ordinal)).Select(r=>r.Name);
        if (!names.SequenceEqual(scenario=="stay" ? [tag,tag+"-child",tag+"-second"] : new[]{tag,tag+"-child"}))
            throw new Exception("section order");
        if(grid.SelectedItem is not EditableEstimateRow selected || !ReferenceEquals(grid.CurrentCell.Item,selected) ||
            (scenario=="move" ? selected.Source.SystemId!=first.Source.SystemId : selected.Name!=tag+(scenario=="stay"?"-second":"-child")))
            throw new Exception("focus");
        reader.Close();
        if(history)
        {
            var created=Document();
            var session=(Guid)Field("_scopedSession")!;
            void Journal(int count)
            {
                using var q=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(DISTINCT operation_id),COUNT_BIG(CASE WHEN client_session_id=@s AND outcome=1 AND receipt IS NOT NULL THEN 1 END) FROM dbo.gmc_write_operations",conn);
                q.Parameters.AddWithValue("@s",session);
                using var r=q.ExecuteReader();
                if(!r.Read() || r.GetInt64(0)!=count || r.GetInt64(1)!=count || r.GetInt64(2)!=count)throw new Exception("Unexpected journal");
            }
            void LoseNextAck()
            {
                var field=typeof(EstimateView).GetField("_scopedQueue",flags)!;
                if(field.GetValue(page) is ContractCellSaveQueue previous)
                    previous.SealScopedAndDrainAsync().GetAwaiter().GetResult();
                var epoch=((SqlWriteFeedCursor)Field("_scopedCursor")!).ProtocolEpoch;
                int count=0;
                field.SetValue(page,new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,cmd=>
                {
                    if(Interlocked.Increment(ref count)!=1) throw new Exception("Repeated lost-ACK dispatch");
                    var result=SqlWriteExecutor.ExecutePrepared(cs,cmd);
                    if(result.State!=SqlWriteExecutionState.ConfirmedApplied)return Task.FromResult(result);
                    Console.WriteLine("LOST_ACK confirmed "+cmd.Intent.Kind);
                    return Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed,errorType:"LostAckInjection"));
                })));
            }
            Journal(6);
            LoseNextAck();
            Select(grid.Items.OfType<EditableEstimateRow>().First(r=>r.IsSystem));
            for(int i=5;i>=0;i--)History(true,i);
            Journal(12);
            if(Native(conn,document)!=nativeBefore)throw new Exception("Native restoration mismatch");
            Console.WriteLine("EXACT_UNDO J12");
            LoseNextAck();
            for(int i=1;i<=6;i++)History(false,i);
            Journal(18);
            string[] Layout(EstimateDocument d)=>d.Rows.Select(r=>r with {Id=0,SystemId=0,ParentSystemId=r.ParentSystemId.HasValue?1:null})
                .Select(r=>r.ToString()).ToArray();
            if(!Layout(created).SequenceEqual(Layout(Document())))throw new Exception("Redo layout");
            var tree=Document().Rows.Where(r=>r.IsSystem && r.Name.StartsWith(tag,StringComparison.Ordinal)).ToArray();
            if(tree.Length!=3 || tree[0].SystemId==root || tree.Skip(1).Any(r=>r.ParentSystemId!=tree[0].SystemId) ||
                tree.Select(s=>Document().PositionsInOrder.Count(r=>r.SystemId==s.SystemId)).SequenceEqual(new[]{1,2,0})==false)
                throw new Exception("Replayed generated IDs or native tree");
            Console.WriteLine("REDO J18");
            if (!ReferenceEquals(grid.CurrentCell.Item,grid.SelectedItem) ||
                grid.SelectedItem is not EditableEstimateRow focus || focus.Source.SystemId!=first.Source.SystemId)
                throw new Exception("History stole the current cell");
            var replayed=Native(conn,document);
            var expectedNames=tree.Select(s=>s.Name).ToArray();
            tag+="-pending";
            using var hold=conn.BeginTransaction();
            using var block=new SqlCommand("SELECT TOP 1 id FROM dbo.systems WITH(TABLOCKX,HOLDLOCK)",conn,hold);
            block.ExecuteScalar();
            Prompt(false);
            if(grid.SelectedItem is not EditableEstimateRow {IsPendingInsert:true} draft)throw new Exception("Pending heading missing");
            History(true);
            if(grid.Items.Contains(draft))throw new Exception("Undo before ACK kept heading");
            History(false);
            if(!ReferenceEquals(draft,grid.SelectedItem) || !grid.Items.Contains(draft))
                throw new Exception("Active redo before ACK lost draft");
            History(true);
            if(grid.Items.Contains(draft))throw new Exception("Second pending undo kept heading");
            hold.Rollback();
            Program.PumpUntil(()=>Idle() && Field("_blankBurst")==null &&
                ((System.Collections.ICollection)Field("_scopedRedo")!).Count==1,"compensating undo");
            Journal(20);
            if(Native(conn,document)!=replayed)throw new Exception("Compensating undo changed unrelated data");
            History(false,7);
            Journal(21);
            History(true,6);
            Journal(22);
            if(Native(conn,document)!=replayed)throw new Exception("Pending replay did not restore native rows");
            Console.WriteLine("PENDING EXACT J22");
            RequireCloseBarrier(false);
            if(resets!=0) throw new Exception("Reset during history");
            // A user search intentionally changes the displayed row set.
            countingHistory=false;
            var search=(TextBox)page.FindName("EstimateSearch");
            search.Text=expectedNames[1];
            Program.PumpUntil(()=>Field("_searchPending") is false &&
                grid.Items.Count<Document().Rows.Count,"search child");
            if(!grid.Items.OfType<EditableEstimateRow>().Any(r=>r.Name==expectedNames[1]) ||
                grid.Items.OfType<EditableEstimateRow>().Any(r=>r.Name==expectedNames[2]))
                throw new Exception("Wrong filtered projection");
            search.Clear();
            Program.PumpUntil(()=>Field("_searchPending") is false && Idle() && ExportReady() &&
                grid.Items.Count==Document().Rows.Count,"clear search");
            Console.WriteLine("SEARCH CLEAR PASS");
            var doc=(DocRow)Field("_doc")!;
            var nonce=(string)Field("_scopedReadNonce")!;
            var cursor=(SqlWriteFeedCursor)Field("_scopedCursor")!;
            var snapshot=Document();
            var export=Task.Run(()=>
            {
                var loader=typeof(MainWindow).GetMethods(BindingFlags.Static|BindingFlags.NonPublic)
                    .Single(m=>m.Name=="LoadKpPrintData" && m.GetParameters().Length==5);
                var print=loader.Invoke(null,[cs,doc,null,nonce,cursor])!;
                T Read<T>(string property)=>(T)print.GetType().GetProperty(property)!.GetValue(print)!;
                var data=Read<EstimateDocument>("Estimate");
                // The print reader deliberately omits native ordering maps.
                if(!snapshot.Rows.SequenceEqual(data.Rows) || !snapshot.PositionsInOrder.SequenceEqual(data.PositionsInOrder) ||
                    data.Totals.Total!=snapshot.Totals.Total || data.Totals.Vat!=snapshot.Totals.Vat)
                    throw new Exception("Export differs from WPF");
                using var book=KpExcelForms.Create(data,Read<DocRow>("Header"),positional:data.SmrMode=="pos",
                    smrBySystem:Read<IReadOnlyDictionary<int,decimal>>("SystemSmr"),vatLine:true,
                    requisites:Read<SqlServerKpRequisites.Values>("Requisites"),smrPercent:Read<decimal>("SmrPercent"),
                    manualNumbering:Read<bool>("ManualNumbering"));
                var path=Path.Combine(Environment.GetEnvironmentVariable("GMC_S01_TAB_OUTPUT")!,"history.xlsx");
                book.SaveAs(path);
                using var check=new ClosedXML.Excel.XLWorkbook(path);
                if(!check.Worksheets.First().Column(2).CellsUsed().Select(c=>c.GetString())
                    .Where(n=>expectedNames.Contains(n)).SequenceEqual(expectedNames))throw new Exception("XLSX order");
            });
            Program.PumpUntil(()=>export.IsCompleted,"XLSX");
            var exportError=export.Exception?.GetBaseException();
            if(exportError is not null) Console.WriteLine($"XLSX failure {exportError.GetType().Name} {exportError.Message}");
            if(Native(conn,document)!=replayed)throw new Exception("SQL changed during export");
            Journal(22);
            if(exportError is null)Console.WriteLine($"XLSX PASS total={snapshot.Totals.Total} vat={snapshot.Totals.Vat}");
            // Prepare from the displayed WPF revision, then race an independent
            // client between preparation and the actual locked inverse.
            var top=((List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Field("_scopedUndo")!)[^1];
            var sibling=(long)tree[2].SystemId;
            var originals=(IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>)Field("_scopedPositionInsertOriginals")!;
            var inverse=SqlEstimateIdentityCommand.PrepareOwnSectionUndoAsync(cs,(string)Field("_scopedReadNonce")!,
                (SqlEstimateIdentityOriginal?)Field("_scopedEstimateIdentity"),
                (SqlSectionCreateCommand.Original)Field("_scopedSystemCreateOriginal")!,sibling,originals[sibling],Document(),
                (SqlWriteFeedCursor)Field("_scopedCursor")!,session,(SqlSectionCreateCommand)top.Command.Adapter,
                top.Result).GetAwaiter().GetResult();
            var peer=SqlRootPositionInsertCommand.CreateOwnedSchema32((string)Field("_scopedReadNonce")!,
                originals[sibling],Guid.NewGuid(),Guid.NewGuid(),null);
            var committed=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(peer.Intent,peer));
            if(committed.State!=SqlWriteExecutionState.ConfirmedApplied)throw new Exception("Peer failed");
            var withPeer=Native(conn,document);
            var refused=SqlWriteExecutor.ExecutePrepared(cs,inverse);
            using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            if(refused.State!=SqlWriteExecutionState.Rejected || replayed==withPeer ||
                Native(conn,document)!=withPeer || (long)count.ExecuteScalar()! !=23)
                throw new Exception($"Unsafe peer conflict {refused.State}");
            Console.WriteLine("PEER RETAINED SQL REJECTED J23");
            if(exportError is not null)throw new Exception("Export failed",exportError);
        }
        if (resets!=0) throw new Exception("Full WPF reset during confirmed insert");
        return 0;
    }
}
