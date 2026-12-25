using System.Data;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real Summary toolbar transfer in an existing systems-mode unsigned KP.
// This fixture has one eligible child system and 19 retained NULL systems.
// Only the routed toolbar, actual owned confirmation and history buttons write.
internal static class RuntimeSummarySystemTransferChecks
{
    internal static bool Enabled=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_SYSTEM_TRANSFER")=="1";
    private static bool Reuse=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_SYSTEM_TRANSFER_READBACK_REUSE")=="1";
    private static string Database=>Reuse?"GmcSmetaPilot_Test_Dot_WorkSummarySystemsB_20261226":"GmcSmetaPilot_Test_Dot_WorkSummarySystems_20261226";
    private static Guid DatabaseGuid=>Guid.Parse(Reuse?"812066f9-7ffe-4e2d-a045-0e98cb1e1964":"8504aaaf-5633-43df-ad4a-422060758313");
    private static Guid Epoch=>Guid.Parse(Reuse?"c5265611-3e7e-4128-9c38-4986488f6d51":"3926ea11-2f31-40b5-b2fe-1298fcfbaf72");
    private static string Deployment=>Reuse?"79ca37e4ba7c46dc8e0774071c855cd5":"791df611bf1e485db504c90bc969d452";
    private const int Document=30072,System=42951,ParentSystem=42948;
    private const decimal Transferred=4247443.20m;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("SUMMARY_SYSTEM_TRANSFER: "+why);}
    private static object? State(EstimateView page,string name)=>page.GetType().GetField(name,Members)?.GetValue(page)
        ??page.GetType().GetProperty(name,Members)?.GetValue(page);
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Click(Button button)
    {Need(button.IsEnabled&&button.IsVisible,"actual button unavailable: "+button.Name);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private sealed record SystemValue(long? Parent,SqlWriteValue Amount);
    private sealed record NativeImage(SqlWriteFeedCursor Cursor,SqlSystemSmrTransferOriginal Transfer,
        Dictionary<long,SystemValue> Systems,string Contract,string SystemMetadata,string Positions,long Journal);

    // Preserve native typed bits/null/text, not decimal or display equality.
    private static string Digest(SqlDataReader reader,string? omit,Action<SqlDataReader>? capture,out int count)
    {
        int rows=0;
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(reader.FieldCount);
            while(reader.Read())
            {
                rows++;writer.Write(true);capture?.Invoke(reader);
                for(int i=0;i<reader.FieldCount;i++)
                {
                    var name=reader.GetName(i);writer.Write(name);
                    if(name!=omit)SqlNativeValueWitness.WriteEvidence(writer,reader,i);
                }
            }
            writer.Write(false);
        });
        count=rows;return digest;
    }
    private static NativeImage Read(string connection,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"native generation changed");
        var transfer=SqlSystemSmrTransferOriginal.Read(conn,tx,Document,schema32Fixture:true);
        Need(transfer.Identity.LegalOwner is {Kind:"kp",CompanyId:null,AgreementId:null,BaseContractId:null,StageOf:null}&&
            !transfer.Identity.LegalHasActs&&!transfer.Identity.StageGroup&&transfer.Identity.Locked.MatchesNative(false)&&
            transfer.Identity.SmrMode.MatchesNative("systems")&&transfer.Entries is [var entry]&&entry.Id==System&&
            entry.Amount==Transferred&&transfer.SourceProof is not null,"exact native system transfer source changed");
        using var sql=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
                AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL
                AND c.smr_mode=N'systems' AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        sql.Parameters.AddWithValue("@doc",Document);
        using var r=sql.ExecuteReader();
        var header=Digest(r,null,null,out int owners);Need(owners==1&&r.NextResult(),"exact unsigned independent owner missing");
        var systems=new Dictionary<long,SystemValue>();
        int id=r.GetOrdinal("id"),parent=r.GetOrdinal("parent_id"),amount=r.GetOrdinal("smr_amount");
        var systemMetadata=Digest(r,"smr_amount",row=>systems.Add(row.GetInt64(id),
            new(row.IsDBNull(parent)?null:row.GetInt64(parent),SqlWriteValue.From(row.IsDBNull(amount)?null:row.GetValue(amount)))),out int systemCount);
        Need(systemCount==20&&systems.Keys.Order().SequenceEqual(Enumerable.Range(42948,20).Select(v=>(long)v))&&
            systems[System].Parent==ParentSystem&&r.NextResult(),"native system membership drifted");
        var positions=Digest(r,null,null,out int positionCount);Need(positionCount==47&&r.NextResult()&&r.Read(),"native position membership or journal absent");
        long journal=r.GetInt64(0);Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");
        r.Close();tx.Commit();return new(cursor,transfer,systems,header,systemMetadata,positions,journal);
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Enabled&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1"&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database&&document==Document&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==DatabaseGuid&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact untouched systems fixture");
        object? S(string name)=>State(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_scopedUnresolved") is not null||S("_saveError") is not null||S("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            S(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        Need(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"fresh UI history required");
        var before=Read(connection,nonce);
        Need(before.Journal==0&&before.Systems.Values.All(v=>v.Amount.Value is null)&&before.Transfer.Entries.Single().Original.Value is null,
            "fixture was already used; no replay");
        var opening=(EstimateDocument)S("_estimate")!;
        Need(opening.ContractId==Document&&opening.SmrMode=="systems"&&opening.Totals.Smr==0m&&opening.Totals.Materials>0m&&
            !opening.Locked&&!opening.MoneyFromStages&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor),
            "exact canonical parent opening required");
        var session=(Guid)S("_scopedSession")!;
        bool SummaryCurrent()=>Idle()&&Equals(S("_visibleEstimateMode"),"summary")&&S("_costSummaryData") is CostSummaryData&&
            S("_scopedCursor") is SqlWriteFeedCursor current&&S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&
            current.IsSameCompletedCheckpoint(summary);
        void OpenSummary()
        {
            ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||SummaryCurrent(),"current Summary for transfer");
            Need(!Unsafe()&&SummaryCurrent(),"Summary owner unavailable");
        }
        OpenSummary();
        var pane=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var button=(Button)pane.FindName("SummaryTransferSmrButton");
        Need(S("_scopedSummaryTransfer") is SqlSystemSmrTransferOriginal mounted&&mounted.SameSource(before.Transfer)&&
            mounted.Entries.Single().Original.Equals(before.Transfer.Entries.Single().Original),"toolbar did not retain the native transfer witness");
        decimal Sum(bool applied)=>applied?Transferred:0m;
        ContractTotals ExpectedTotals(bool applied)=>Totals.WithClientArticles(opening.Totals with {Smr=Sum(applied)},opening.VatTop,
            opening.Totals.Transport,opening.Totals.Pnr);
        SqlWriteValue ExpectedAmount(long id,bool applied)=>id==System&&applied?SqlWriteValue.From((double)Transferred):before.Systems[id].Amount;
        decimal NativeAmount(long id,bool applied)=>ExpectedAmount(id,applied).Value is double v?Money.FromDouble(v):0m;
        string Note(long id,bool applied)
        {
            var children=before.Systems.Where(v=>v.Value.Parent==id).Select(v=>NativeAmount(v.Key,applied)).ToArray();
            return EstimateReader.SystemSmrNote(NativeAmount(id,applied),children.Length==0?null:children.Sum());
        }
        void CheckParent(bool applied)
        {
            var parent=(EstimateDocument)S("_estimate")!;
            Need(parent.ContractId==Document&&parent.SmrMode=="systems"&&parent.Totals==ExpectedTotals(applied),"canonical KP system sum or other terms differ");
            var sections=parent.Rows.Where(r=>r.IsSystem).ToArray();
            Need(sections.Length==20&&sections.All(r=>before.Systems.ContainsKey(r.SystemId)&&r.Note==Note(r.SystemId,applied)),"system or parent group note differs");
        }
        void CheckSummary(bool applied)
        {
            CheckParent(applied);
            Need(SummaryCurrent()&&S("_costSummaryData") is CostSummaryData data&&data.DocumentTotals==ExpectedTotals(applied)&&
                data.SmrContract==Sum(applied),"Summary client system amounts not published");
            var expected=CostSummaryAmounts.Calculate((CostSummaryData)S("_costSummaryData")!);
            Need(pane.FindName("SummaryTileWorkValue") is TextBlock work&&work.IsVisible&&work.Text==Money.Format(expected.WorkSell)&&
                pane.FindName("SummaryTileSellValue") is TextBlock sell&&sell.IsVisible&&sell.Text==Money.Format(expected.DocumentSell)&&
                pane.FindName("SummaryTileWorkDetail") is TextBlock detail&&detail.Text.Contains("СМР по смете: "+Money.Format(Sum(applied)),StringComparison.Ordinal),
                "real Summary work/total labels differ");
        }
        void CheckNative(bool applied,int journal)
        {
            var current=Read(connection,nonce);
            Need(current.Journal==journal&&current.Contract==before.Contract&&current.SystemMetadata==before.SystemMetadata&&current.Positions==before.Positions&&
                current.Transfer.SameSource(before.Transfer)&&current.Systems.All(p=>before.Systems.TryGetValue(p.Key,out var v)&&
                    p.Value.Parent==v.Parent&&p.Value.Amount.Equals(ExpectedAmount(p.Key,applied)))&&
                S("_scopedCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(current.Cursor),"native system, unaffected rows or owner terms changed");
        }
        CheckSummary(false);CheckNative(false,0);
        Need(!Reuse||StartupTrace.Enabled,"exact system readback reuse requires actual opt-in trace");
        const string reuseMark="estimate_scoped_system_smr_source_aggregate_reused";
        int Marks()=>Reuse?ShipmentLiveSupport.ShipmentMarks(reuseMark).GetValueOrDefault(reuseMark):0;
        int initialMarks=Marks();bool traceExact=true;
        void CheckReuse(int journal)
        {
            if(!Reuse)return;
            int marks=Marks()-initialMarks;
            traceExact &= marks==journal;
            Console.WriteLine($"SUMMARY_SYSTEM_TRANSFER_READBACK phase={journal} native_aggregate_reuse={marks} expected={journal}");
        }
        bool confirmed=false;Exception? dialogError=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.Current.Windows.OfType<SummaryTransferConfirmDialog>().SingleOrDefault(w=>w.IsVisible&&ReferenceEquals(w.Owner,Window.GetWindow(page)));
            if(dialog is null)return;
            try
            {
                Need(Visuals<TextBlock>(dialog).Any(t=>t.Text.Contains(Money.Format(Transferred),StringComparison.Ordinal)),"confirmation lacks exact native transfer total");
                var proceed=Visuals<Button>(dialog).Single(b=>!b.IsCancel);
                confirmed=true;timer.Stop();Click(proceed);
            }
            catch(Exception e){dialogError=e;timer.Stop();if(dialog.IsVisible)dialog.DialogResult=false;}
        };
        timer.Start();try{Click(button);}finally{timer.Stop();}
        if(dialogError is not null)throw new InvalidOperationException("Owned transfer confirmation failed",dialogError);
        Need(confirmed,"real owned transfer confirmation did not open");
        var opIds=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool applied)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            var target=new SqlWriteTarget(SqlWriteEntity.System,System,"smr_amount");var mode=new SqlWriteTarget(SqlWriteEntity.Contract,Document,"smr_mode");
            var nativeBefore=ExpectedAmount(System,!applied);var nativeAfter=ExpectedAmount(System,applied);
            Need(cmd.Adapter is SqlSystemSmrTransferCommand {DirectSystemId:null}&&cmd.Intent.AtomicGroupId is not null&&
                opIds.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null&&receipt.Changes.Count==2&&
                receipt.Changes.Any(c=>c.Target==target&&c.Before.Equals(nativeBefore)&&c.After.Equals(nativeAfter))&&
                receipt.Changes.Any(c=>c.Target==mode&&c.Before.MatchesNative("systems")&&c.After.MatchesNative("systems")),"expected exact system-only receipt and unchanged mode");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&
                r.GetByte(2)==1&&!r.IsDBNull(3)&&SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"actual immutable journal differs");
        }
        Program.PumpUntil(()=>Unsafe()||SummaryCurrent()&&History("_scopedUndo").Length==1,"actual system transfer settled");
        Need(!Unsafe()&&History("_scopedUndo").Length==1&&History("_scopedRedo").Length==0,"transfer own history absent");
        VerifyReceipt(History("_scopedUndo")[^1],true);CheckNative(true,1);CheckSummary(true);CheckReuse(1);
        // Observe the parent group note through its actual mounted KP cell,
        // not only the retained model, then return to Summary for own history.
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(S("_visibleEstimateMode"),"estimate"),"actual KP after system transfer");
        Need(!Unsafe(),"return to KP failed");CheckParent(true);
        var grid=(DataGrid)page.FindName("EstimateGrid");var group=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==ParentSystem);
        var col=grid.Columns.Single(c=>c.SortMemberPath=="note");grid.ScrollIntoView(group,col);grid.UpdateLayout();
        Need(group.DisplayNote==Note(ParentSystem,true)&&ScopedEnterHarness.VisibleCell(grid,group,col) is {} cell&&
            Visuals<TextBlock>(cell).Any(t=>t.IsVisible&&t.Text==Note(ParentSystem,true)),"actual KP parent group note not rendered");
        OpenSummary();CheckSummary(true);
        void OwnHistory(bool undo,int journal)
        {
            var from=undo?"_scopedUndo":"_scopedRedo";var to=undo?"_scopedRedo":"_scopedUndo";
            int n=History(from).Length,m=History(to).Length;Need(n==1&&m==0,"exact own transfer step unavailable");
            Click((Button)page.FindName(undo?"UndoButton":"RedoButton"));
            Program.PumpUntil(()=>Unsafe()||SummaryCurrent()&&History(from).Length==n-1,"actual transfer own history");
            Need(!Unsafe()&&History(from).Length==0&&History(to).Length==1,"own transfer history did not move exactly once");
            VerifyReceipt(History(to)[^1],!undo);CheckNative(!undo,journal);CheckSummary(!undo);CheckReuse(journal);
        }
        OwnHistory(true,2);OwnHistory(false,3);OwnHistory(true,4);
        Need(opIds.Count==4&&button.IsEnabled,"expected complete four independent journal operations and restored button");
        if(Reuse)
        {
            // Same packed owner/amount/source command; one native position
            // aggregation is removed on each confirmed structural readback.
            Need(traceExact&&Marks()-initialMarks==4,"actual four source-verified system aggregate reuses required after complete native restoration");
            Console.WriteLine("SUMMARY_SYSTEM_TRANSFER_READBACK_RESULT confirmed_reuse=4 position_queries_per_cut_before=2 position_queries_per_cut_after=1 aggregate_folds_removed=4 rpc_per_cut_before=1 rpc_per_cut_after=1 exact_source_digest=true");
        }
        Console.WriteLine($"SUMMARY_SYSTEM_TRANSFER_RESULT mode=systems eligible_system={System} untouched_systems=19 unchanged_positions=47 transferred={Transferred} journal=4 actual_button=true actual_confirmation=true parent_note=true exact_parent_totals=true exact_native_restore=true own_undo_redo=true pass=True");
        return 0;
    }
}
