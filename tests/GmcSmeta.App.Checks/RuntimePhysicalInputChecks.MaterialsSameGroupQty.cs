using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native mounted diagnostic only. Both orders exercise the same existing FIFO;
// use separate fresh GUIDs, hold real row locks (no mock or extra product writer),
// and never retry a refused input or a COMMIT of unknown outcome.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string MaterialsSameGroupQtyFlag="GMC_INPUT_MATERIALS_SAME_GROUP_QTY";
    private const string MaterialsSameGroupQtyManifest="GMC_MATERIALS_SAME_GROUP_QTY_MANIFEST";
    private const string MaterialsSameGroupQtyDb="GmcSmetaPilot_Test_Dot_MaterialsGroupQty_20261229";
    private const int MaterialsSameGroupQtyDoc=20066;
    private static readonly long[] MaterialsSameGroupIds=[57951,57952];
    private const long MaterialsSameQtyId=57966;
    private sealed record MaterialsSameGroupQtyFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch,bool GroupFirst)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","materials-group-qty-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record MaterialsGroupQtyStep(bool Group,long[] Ids,string Field,double Old,double Next,EstimateView.MaterialsRow Row,DataGridColumn Column);
    private static void GroupQtyNeed(bool ok,string why)
    {
        if(!ok)throw new InvalidOperationException("MATERIALS_GROUP_QTY "+why+"; no replay");
    }
    private static MaterialsSameGroupQtyFixture MaterialsGroupQtyTarget(string connection,int document)
    {
        string Env(string n)=>Environment.GetEnvironmentVariable(n)??"";
        var parts=Env(MaterialsSameGroupQtyManifest).Split('|');var mode=Env(MaterialsSameGroupQtyFlag);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",
            "GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES",MaterialsSameGroupQtyFlag};
        GroupQtyNeed(parts.Length==5&&mode is ("group-first" or "qty-first")&&document==MaterialsSameGroupQtyDoc&&
            Env("GMC_COST_DOCUMENT")=="20066"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            Env("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(n=>n.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(n)&&Env(n)!=""),"requires clean, explicit native diagnostic selector");
        if(!Guid.TryParse(parts[2],out var guid)||guid==Guid.Empty||!Guid.TryParse(parts[4],out var epoch)||epoch==Guid.Empty)
            throw new InvalidOperationException("MATERIALS_GROUP_QTY invalid manifest GUID/epoch");
        var f=new MaterialsSameGroupQtyFixture(parts[0],parts[1],guid,parts[3],epoch,mode=="group-first");
        var cs=new SqlConnectionStringBuilder(connection);
        GroupQtyNeed((f.GroupFirst?f.Database==MaterialsSameGroupQtyDb+"A"||f.Database==MaterialsSameGroupQtyDb+"C":
            f.Database==MaterialsSameGroupQtyDb+"B"||f.Database==MaterialsSameGroupQtyDb+"D")&&
            f.Database==cs.InitialCatalog&&f.DataSource==cs.DataSource&&f.DataSource.Length>0&&
            f.Deployment.Length==32&&f.Deployment.All(Uri.IsHexDigit)&&Env("GMC_COST_DEPLOYMENT")==f.Deployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==f.DatabaseGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==f.Epoch&&
            !File.Exists(f.Marker),"exact dedicated unused manifest required");
        return f;
    }
    // RuntimeInputBurstChecks calls this before mounting or native connection.
    internal static void RequireMaterialsSameGroupQtyTarget(string connection,int document)=>_ = MaterialsGroupQtyTarget(connection,document);

    private static int RunMaterialsSameGroupQty(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=MaterialsGroupQtyTarget(connection,document);
        GroupQtyNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,"exact startup lease");
        // C/D are the post-fix acceptance copies. Require the product's
        // privacy-safe async phase trace, not just the generic Wait error.
        if(fixture.Database.EndsWith("C",StringComparison.Ordinal)||fixture.Database.EndsWith("D",StringComparison.Ordinal))
            GroupQtyNeed(StartupTrace.LiveInputEnabled,"exact isolated build SHA/async readback trace required");
        object? M(object? o,string n)=>o is null?null:Member(o,n);
        object? S(string n)=>M(page,n);
        bool Failed()=>S("_scopedUnresolved") is not null||S("_saveError") is not null||S("_serverConflict") is true||page.HasCellRecovery;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            S(stack) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> history?history.ToArray():[];
        SqlLinkedFinancialGraph.Snapshot Native(out long journal)
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            var g=SqlLinkedFinancialGraph.Read(c,tx,document);
            using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",c,tx);
            journal=(long)q.ExecuteScalar()!;tx.Commit();return g;
        }
        DataGrid? actualGrid=null;
        string ReadbackState()
        {
            var burst=S("_scopedCellBurst");
            var lane=M(burst,"GroupLane");
            return $"unsafe={Failed()} conflict={S("_serverConflict")} save_error={S("_saveError") is not null} unresolved={S("_scopedUnresolved") is not null} "+
                $"recovery={page.HasCellRecovery} recovery_count={M(S("_cellRecovery"),"Count")} queue_blocked={M(S("_scopedQueue"),"Blocked")} "+
                $"await_readback={S("_saveAwaitingReadback")} pending_write={S("_scopedWritePending")} writes={S("_pendingWrites")} "+
                $"confirmed_readback={S("_scopedConfirmedReadback") is not null} receipt_count={M(S("_scopedCellReadbacks"),"Count")} "+
                $"running={M(burst,"Running")} accepted={M(M(burst,"Accepted"),"Count")} next={M(burst,"Next")} pending={M(M(burst,"Pending"),"Count")} "+
                $"group_slots={M(M(lane,"Reservations"),"Count")} readback_failure={M(burst,"ReadbackFailure") is not null} "+
                $"input_readback={S("_inputReadback") is not null} refreshing={S("_refreshing")} loading={S("_materialsLoading")} busy={S("_materialsBusy")} "+
                $"editor_content={actualGrid is not null&&GridEditInteraction.EditingCellContent(actualGrid) is not null} "+
                $"row_edit={actualGrid is not null&&GridEditInteraction.HasPendingEdit(actualGrid)} undo={History().Length}";
        }
        void Wait(Func<bool> done,string operation)
        {
            var watch=Stopwatch.StartNew();
            Program.PumpUntil(()=>Failed()||done()||watch.ElapsedMilliseconds>25000,operation);
            bool unsafeState=Failed(),completed=done();
            if(unsafeState||!completed)
            {
                Console.WriteLine($"MATERIALS_GROUP_QTY_READBACK_FAILURE phase={operation.Replace(' ','_')} unsafe={unsafeState} deadline={!unsafeState&&!completed} elapsed_ms={watch.Elapsed.TotalMilliseconds:F2} {ReadbackState()}");
            }
            GroupQtyNeed(!unsafeState&&completed,operation+" owner refused or timed out");
        }
        Wait(Idle,"original native owner");
        SqlFinancialGraphOriginal opening;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            using var check=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,c,tx);
            check.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=fixture.Database;
            check.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=fixture.DatabaseGuid;
            check.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=fixture.Deployment;
            check.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=fixture.Epoch;
            GroupQtyNeed(check.ExecuteScalar() is true,"actual SQL identity differs");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            GroupQtyNeed(cp.Cursor is {IsPartial:false,Version:0}&&cp.Cursor.ProtocolEpoch==fixture.Epoch&&!cp.HistoryLost&&
                opening.Identity is {ContractId:MaterialsSameGroupQtyDoc,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(cp.Cursor),"fresh TVINS identity/cursor differs");
            tx.Commit();
        }
        var original=Native(out var j0);
        GroupQtyNeed(j0==0&&SqlLinkedFinancialGraph.Same(original,opening.Graph)&&History().Length==0&&History("_scopedRedo").Length==0,
            "fresh complete native opening");
        var session=(Guid)S("_scopedSession")!;
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Wait(()=>Idle()&&S("_materialsData") is CostMaterialsData,"open Materials");
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");actualGrid=grid;
        var button=(Button)panel.FindName("MaterialsGroupingButton");
        GroupQtyNeed(button.IsEnabled&&button.IsLoaded&&button.IsVisible&&Equals(S("_materialsMode"),"kp")&&
            Equals(S("_materialsSort"),"kp")&&((TextBox)panel.FindName("MaterialsSearch")).Text=="","actual enabled default Materials toolbar");
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T target)yield return target;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu=PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Walk<ContextMenu>(s.RootVisual))
            .Single(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,button));
        try{menu.Items.OfType<MenuItem>().Single(i=>i.IsEnabled&&i.IsCheckable&&Equals(i.Header,"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
        finally{menu.IsOpen=false;}
        Wait(()=>Idle()&&Equals(S("_materialsMode"),"same")&&grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.IsGroup),
            "actual Same projection");
        var data=(CostMaterialsData)S("_materialsData")!;
        var f=M(S("_scopedMaterialsFinancial"),"Original") as SqlFinancialGraphOriginal;
        var roots=M(S("_scopedMaterialsFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        GroupQtyNeed(f is not null&&f.Identity==opening.Identity&&!f.EstimateCells&&roots is not null&&roots.CanReserve(f,MaterialsSameQtyId,"qty")&&
            S("_scopedMaterialsCursor") is SqlWriteFeedCursor cursor&&S("_scopedCursor") is SqlWriteFeedCursor parent&&
            cursor.IsSameCompletedCheckpoint(parent)&&cursor.ProtocolEpoch==fixture.Epoch&&ReferenceEquals(parent,S("_scopedIdentityCursor")),
            "current actual ordinary company numeric role");
        var physical=data.Positions.ToDictionary(p=>p.Id);
        long[] allIds=[..MaterialsSameGroupIds,MaterialsSameQtyId];long[] procurement=[4268,4269,4270];
        var complete=data.Positions.Where(p=>p.ParentId is null).ToLookup(p=>MaterialsMerge.IdentityKey(p.Name,p.Unit));
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        GroupQtyNeed(allIds.Select((id,i)=>physical.TryGetValue(id,out var p)&&
            p is {ParentId:null,Work:false,IsAreaSummary:false,Fact:null}&&p.NativeProcurementId==procurement[i]&&
            !data.Positions.Any(child=>child.ParentId==id)&&original.Cells[Target(id,"formulas")].Value is "{}").All(x=>x)&&
            complete[MaterialsMerge.IdentityKey(physical[MaterialsSameGroupIds[0]].Name,physical[MaterialsSameGroupIds[0]].Unit)]
                .Select(p=>p.Id).Order().SequenceEqual(MaterialsSameGroupIds)&&
            complete[MaterialsMerge.IdentityKey(physical[MaterialsSameQtyId].Name,physical[MaterialsSameQtyId].Unit)].Single().Id==MaterialsSameQtyId&&
            MaterialsSameGroupIds.All(id=>original.Cells[Target(id,"price")].MatchesNative(29946d)&&
                original.Cells[Target(id,"purchase_price")].MatchesNative(17967.6d))&&
            original.Cells[Target(MaterialsSameQtyId,"qty")].MatchesNative(3d)&&original.Cells[Target(MaterialsSameQtyId,"price")].MatchesNative(1120d),
            "exact independent complete group and singleton native fixture");
        var group=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.IsGroup&&r.Parent is null&&r.MemberIds.Order().SequenceEqual(MaterialsSameGroupIds));
        var singleton=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r is {Parent:null,IsGroup:false,IsSystemHeader:false,IsSub:false,HasChildren:false}&&
            r.PositionId==MaterialsSameQtyId&&ReferenceEquals(r.Source,physical[MaterialsSameQtyId]));
        var priceCol=grid.Columns.Single(c=>Equals(c.Header,"\u0426\u0435\u043d\u0430 \u043a\u043b\u0438\u0435\u043d\u0442\u0443"));
        var qtyCol=grid.Columns.Single(c=>Equals(c.Header,"\u041a\u043e\u043b-\u0432\u043e"));
        var price=new MaterialsGroupQtyStep(true,MaterialsSameGroupIds,"price",29946,29947,group,priceCol);
        var qty=new MaterialsGroupQtyStep(false,[MaterialsSameQtyId],"qty",3,4,singleton,qtyCol);
        MaterialsGroupQtyStep[] steps=fixture.GroupFirst?[price,qty]:[qty,price];
        GroupQtyNeed(SqlLinkedFinancialGraph.Same(original,Native(out var groupingJournal))&&groupingJournal==0&&History().Length==0,
            "grouping must not mutate native owner");
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.Marker)!);
        using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            System.Text.Json.JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,fixture.GroupFirst,
                Document=document,Session=session,Positions=allIds,StartedUtc=DateTime.UtcNow});marker.Flush(true);
        }

        // State reads only: no private admission calls and no bypass of routed
        // editors. A later unknown reservation can never be guessed from text.
        (long[] Ids,string Field)[] Reservations()
        {
            var burst=S("_scopedCellBurst");
            if(M(burst,"GroupLane") is {} lane&&M(lane,"Reservations") is System.Collections.IEnumerable slots)
                return slots.Cast<object>().Select(r=>((long[])M(r,"MemberIds")!, (string)M(r,"Field")!)).ToArray();
            if(M(burst,"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> scalars)
                return scalars.Select(r=>(new[]{r.Position},r.Field)).ToArray();
            return [];
        }
        bool MatchesReservations(int n)
        {
            var reserved=Reservations();
            return reserved.Length==n&&reserved.Select((r,i)=>r.Field==steps[i].Field&&r.Ids.SequenceEqual(steps[i].Ids)).All(x=>x);
        }
        var samples=steps.Select((step,i)=>new Sample(new(i+1,step.Field,step.Ids[0],true))
            {Input=step.Next.ToString("R",CultureInfo.InvariantCulture)}).ToArray();
        long firstGestureStarted=0,firstEnter=0,firstReturned=0,firstReady=0,secondStarted=0,secondReady=0,releaseStarted=0;bool firstCommitted=false,secondCommitted=false,blocked=false;int count=0;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE p.id=@id AND sy.contract_id=@doc AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0;
                    """,c,tx){CommandTimeout=3};
                hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);
                foreach(var id in steps[0].Ids){idParam.Value=id;GroupQtyNeed(Convert.ToInt64(hold.ExecuteScalar())==id,"real complete first row/group native lock");}
                firstGestureStarted=Stopwatch.GetTimestamp();
                firstCommitted=Gesture(grid,steps[0].Row,steps[0].Column,samples[0],()=>firstReady=Stopwatch.GetTimestamp(),
                    enterStarting:()=>firstEnter=Stopwatch.GetTimestamp());firstReturned=Stopwatch.GetTimestamp();
                GroupQtyNeed(firstCommitted&&MatchesReservations(1),"first real routed change/preview not admitted");
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                var fence=Stopwatch.StartNew();
                Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>3000,
                    "actual first native writer waits for the selected lock");
                GroupQtyNeed(blocked&&!Failed()&&MatchesReservations(1)&&History().Length==0,"first native ticket must be present and SQL genuinely waiting");
                secondStarted=Stopwatch.GetTimestamp();
                secondCommitted=Gesture(grid,steps[1].Row,steps[1].Column,samples[1],()=>secondReady=Stopwatch.GetTimestamp(),
                    enterStarting:()=>{});
                count=Reservations().Length;
                GroupQtyNeed(count is 1 or 2&&MatchesReservations(count)&&History().Length==0&&
                    Convert.ToInt32(inspect.ExecuteScalar())>0&&SqlLinkedFinancialGraph.Same(original,Native(out var preAckJournal))&&preAckJournal==0,
                    "actual ordered disjoint group+singleton prefix/SQL fence differs");
            }
            finally{releaseStarted=Stopwatch.GetTimestamp();tx.Rollback();}
        }
        // The wait above intentionally allows A's preparation to finish. Its
        // wall time is NOT native editor latency; report separately, alongside
        // actual B click/first symbol/scroll and real Enter.
        double Duration(long a,long b)=>a>0&&b>=a?Stopwatch.GetElapsedTime(a,b).TotalMilliseconds:double.NaN;
        foreach(var sample in samples)
        {
            var scroll=sample.ScrollPhase;
            Console.WriteLine($"MATERIALS_GROUP_QTY_PHASE index={sample.Slot.Index} field={sample.Slot.Field} group={steps[sample.Slot.Index-1].Group} reason={sample.Reason} "+
                $"editor_ready={sample.Ready} committed={sample.Committed} initial_visible={sample.InitiallyVisible} scroll_native_ms={scroll?.NativeMs??0:F2} "+
                $"scroll_layout_ms={scroll?.LayoutMs??0:F2} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2} "+
                $"preview_key_ms={sample.PreviewKeyMs:F2} bubble_key_ms={sample.BubbleKeyMs:F2} enter_cpu_ms={sample.EnterCpuMs:F2} "+
                $"enter_cell_ending_offset_ms={sample.CellEndingOffsetMs:F2} enter_layout_updates={sample.EnterLayoutUpdates}");
        }
        Console.WriteLine($"MATERIALS_GROUP_QTY_PREACK actual_sql_wait=true accepted={count} journal=0 fence_wait_ms={Duration(firstReturned,secondStarted):F2} "+
            $"editor_A_gesture_ms={Duration(firstGestureStarted,firstReady):F2} editor_B_gesture_ms={Duration(secondStarted,secondReady):F2} enter_A_to_editor_B_with_explicit_fence_ms={Duration(firstEnter,secondReady):F2}");
        Console.WriteLine("MATERIALS_GROUP_QTY_READBACK_START "+ReadbackState());
        Wait(()=>Idle()&&History().Length==count,"own admitted exact SQL receipts");
        Console.WriteLine("MATERIALS_GROUP_QTY_READBACK_READY "+ReadbackState());
        var settled=Stopwatch.GetTimestamp();
        var seen=new HashSet<Guid>();
        SqlLinkedFinancialGraph.Snapshot Expected(int n)
        {
            var graph=original;
            foreach(var step in steps.Take(n))
                foreach(var id in step.Ids)
                    graph=graph.ProjectCell(new(Target(id,step.Field),SqlWriteValue.From(step.Old),SqlWriteValue.From(step.Next)));
            return graph;
        }
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var step=steps[i];var intent=h.Command.Intent;var receipt=h.Result.Receipt;
            var expected=step.Ids.SelectMany(id=>
            {
                var map=original.Cells[Target(id,"formulas")];
                var formula=step.Group?SqlFormulaKeyEvidence.Read(map,step.Field):map;
                return new[]{new SqlWriteAppliedChange(Target(id,step.Group?"formula_"+step.Field:"formulas"),formula,formula),
                    new SqlWriteAppliedChange(Target(id,step.Field),SqlWriteValue.From(inverse?step.Next:step.Old),SqlWriteValue.From(inverse?step.Old:step.Next))};
            }).ToArray();
            GroupQtyNeed(seen.Add(intent.OperationId)&&(intent.AtomicGroupId is not null)==step.Group&&
                (step.Group?h.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(step.Ids):
                h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&
                SqlWriteReceipt.IsConfirmed(session,intent,h.Result)&&receipt is not null&&receipt.Changes.SequenceEqual(expected),
                "exact native typed own receipt, including formula evidence");
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var q=new SqlCommand("SELECT receipt FROM dbo.gmc_write_operations WHERE client_session_id=@s AND operation_id=@o AND outcome=1 AND receipt_version=@v AND request_hash=@h",c);
            q.Parameters.AddWithValue("@s",session);q.Parameters.AddWithValue("@o",intent.OperationId);
            q.Parameters.AddWithValue("@v",SqlWriteReceiptCodec.Version);q.Parameters.AddWithValue("@h",Convert.FromHexString(intent.RequestFingerprint));
            GroupQtyNeed(q.ExecuteScalar() is byte[] bytes&&SqlWriteReceiptCodec.Decode(bytes,intent).Changes.SequenceEqual(receipt!.Changes),"durable exact journal receipt");
        }
        var applied=History();GroupQtyNeed(SqlLinkedFinancialGraph.Same(Expected(count),Native(out var j))&&j==count,"full expected native postimage");
        for(int i=0;i<count;i++)Verify(applied[i],i,false);
        for(int i=count-1;i>=0;i--)
        {
            GroupQtyNeed(GridEditInteraction.EditingCellContent(grid) is null&&!Failed(),"no stranded or ambiguous draft before own inverse");
            var undo=(Button)page.FindName("UndoButton");GroupQtyNeed(undo.IsEnabled,"actual own Undo unavailable");undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int left=i;Wait(()=>Idle()&&History().Length==left,"own toolbar inverse");
            GroupQtyNeed(History("_scopedRedo").Length==count-i&&SqlLinkedFinancialGraph.Same(Expected(i),Native(out var ji))&&ji==2*count-i,
                "exact partial own inverse/native journal");
            Verify(History("_scopedRedo")[^1],i,true);
        }
        string classification=count==2&&secondCommitted?"PASS":count==1&&!samples[1].Ready&&samples[1].Reason=="native_begin_canceled"?
            "RED_NATIVE_ADMISSION":"RED_OR_NOT_EXERCISED";
        Console.WriteLine($"{classification} MATERIALS_GROUP_QTY order={(fixture.GroupFirst?"group-first":"qty-first")} "+
            $"accepted={count} durable_receipts={2*count} own_undo={count} restored=true native_settle_ms_after_release={Duration(releaseStarted,settled):F2} "+
            $"second_reason={samples[1].Reason}");
        return classification=="PASS"?0:1;
    }
}
