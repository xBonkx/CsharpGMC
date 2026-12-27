using System.Data;
using System.Globalization;
using System.IO;
using System.Text.Json;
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

// Real Summary toolbar transfer in exact existing systems-mode unsigned KP.
// Ordinary one-child and company 154-root shapes share the same button,
// receipt, native digest, canonical totals and own history checks.
internal static class RuntimeSummarySystemTransferChecks
{
    internal const string FinalQaFlag="GMC_INPUT_FINALQA_SMR_SYSTEM_TRANSFER";
    internal static bool FinalQaRequested=>Environment.GetEnvironmentVariable(FinalQaFlag)=="1";
    internal static bool Enabled=>FinalQaRequested||Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_SYSTEM_TRANSFER")=="1";
    private static bool Company=>FinalQaRequested||Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_SYSTEM_TRANSFER")=="1";
    private const string FinalQaDatabase="GmcSmetaPilot_Test_Dot_FinalQA_SmrTransfer_20261227C",FinalQaDeployment="0de8ac9ac06d4dfd939a724c8fd4056c";
    private static readonly Guid FinalQaGuid=Guid.Parse("cefa5e39-3dd0-4ab4-a6bd-5a9a64c79564"),FinalQaEpoch=Guid.Parse("1f1b70db-aaaa-4eb5-b74a-2e515581b646");
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQASmrTransferC-attempt.json");
    internal static void RequireFinalQaTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(FinalQaRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            catalog==FinalQaDatabase&&guid==FinalQaGuid&&deployment==FinalQaDeployment&&epoch==FinalQaEpoch&&document==27&&!File.Exists(AttemptPath),
            "exact fresh supplied-backup company transfer target required; never replay");
    }
    private static bool Reuse=>Company||Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_SYSTEM_TRANSFER_READBACK_REUSE")=="1";
    private static string Database=>FinalQaRequested?FinalQaDatabase:Company?"GmcSmetaPilot_Test_Dot_WorkSummaryCompanySystemsB_20261226":Reuse?"GmcSmetaPilot_Test_Dot_WorkSummarySystemsB_20261226":"GmcSmetaPilot_Test_Dot_WorkSummarySystems_20261226";
    private static Guid DatabaseGuid=>FinalQaRequested?FinalQaGuid:Guid.Parse(Company?"69c59f0e-df6e-4351-beb6-8152be766816":Reuse?"812066f9-7ffe-4e2d-a045-0e98cb1e1964":"8504aaaf-5633-43df-ad4a-422060758313");
    private static Guid Epoch=>FinalQaRequested?FinalQaEpoch:Guid.Parse(Company?"8a7e7fb1-fa6e-4027-83ce-91864810366e":Reuse?"c5265611-3e7e-4128-9c38-4986488f6d51":"3926ea11-2f31-40b5-b2fe-1298fcfbaf72");
    private static string Deployment=>FinalQaRequested?FinalQaDeployment:Company?"6745f80daa6f49b2bc5986cbfb918a7d":Reuse?"79ca37e4ba7c46dc8e0774071c855cd5":"791df611bf1e485db504c90bc969d452";
    private static int Document=>Company?27:30072;
    private static int Systems=>Company?154:20;
    private static int Positions=>Company?2323:47;
    private static int FirstSystem=>Company?1194:42948;
    private static int NoteSystem=>Company?1198:ParentSystem;
    private const int System=42951,ParentSystem=42948;
    private static decimal Transferred=>Company?17753829.05m:4247443.20m;
    private static decimal OriginalSmr=>Company?17650539.05m:0m;
    // Independently measured from SQL-native FLOAT inputs in the exact
    // pre-runtime clone, with legacy Python rounding. All other 145 are exact no-ops.
    private static readonly Dictionary<long,(long Before,long After)> CompanyChanges=new()
    {
        [1198]=(0x40D87BE28F5C28F6,0x40E09F3147AE147B),[1212]=(0x40E09683D70A3D71,0x40E4F7C3D70A3D71),
        [1213]=(0x40D0608000000000,0x40D9230000000000),[1214]=(0x40D6426333333333,0x40DF04E333333333),
        [1215]=(0x40E2D0351EB851EC,0x40E731751EB851EC),[1225]=(0x40E49076B851EB85,0x40E8F1B6B851EB85),
        [1323]=(0x40D47BF0A3D70A3D,0x40DD3E70A3D70A3D),[1339]=(0x410654471EB851EC,0x4108CD171EB851EC),
        [1341]=(0x411CE1E20A3D70A4,0x411E1E4A0A3D70A4)
    };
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
        Need(transfer.Identity.LegalOwner is {Kind:"kp",AgreementId:null,BaseContractId:null,StageOf:null} owner&&
            owner.CompanyId==(Company?2L:(long?)null)&&!transfer.Identity.LegalHasActs&&!transfer.Identity.StageGroup&&
            transfer.Identity.Locked.MatchesNative(false)&&transfer.Identity.SmrMode.MatchesNative("systems")&&
            transfer.Entries.Count==(Company?Systems:1)&&transfer.Total==Transferred&&transfer.SourceProof is not null&&
            (Company?transfer.CompanySystemsAggregate:transfer.OrdinarySystemsAggregate),"exact native system transfer source changed");
        if(!Company)Need(transfer.Entries.Single().Id==System,"exact ordinary transfer child changed");
        using var sql=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0 AND ((@company IS NULL AND c.company_id IS NULL) OR c.company_id=@company)
                AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL
                AND c.smr_mode=N'systems' AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        sql.Parameters.AddWithValue("@doc",Document);
        sql.Parameters.Add("@company",SqlDbType.BigInt).Value=Company?(object)2L:DBNull.Value;
        using var r=sql.ExecuteReader();
        var header=Digest(r,null,null,out int owners);Need(owners==1&&r.NextResult(),"exact unsigned independent owner missing");
        var systems=new Dictionary<long,SystemValue>();
        int id=r.GetOrdinal("id"),parent=r.GetOrdinal("parent_id"),amount=r.GetOrdinal("smr_amount");
        var systemMetadata=Digest(r,"smr_amount",row=>systems.Add(row.GetInt64(id),
            new(row.IsDBNull(parent)?null:row.GetInt64(parent),SqlWriteValue.From(row.IsDBNull(amount)?null:row.GetValue(amount)))),out int systemCount);
        Need(systemCount==Systems&&systems.Keys.Order().SequenceEqual(Enumerable.Range(FirstSystem,Systems).Select(v=>(long)v))&&
            (Company?systems.Values.All(v=>v.Parent is null):systems[System].Parent==ParentSystem)&&r.NextResult(),"native system membership drifted");
        var positions=Digest(r,null,null,out int positionCount);Need(positionCount==Positions&&r.NextResult()&&r.Read(),"native position membership or journal absent");
        long journal=r.GetInt64(0);Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");
        r.Close();tx.Commit();return new(cursor,transfer,systems,header,systemMetadata,positions,journal);
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        if(FinalQaRequested)RequireFinalQaTarget(new SqlConnectionStringBuilder(connection).InitialCatalog,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        Need(Enabled&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            (FinalQaRequested||Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1")&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database&&document==Document&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==DatabaseGuid&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact untouched systems fixture");
        object? S(string name)=>State(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_scopedUnresolved") is not null||S("_saveError") is not null||S("_serverConflict") is true||FinalQaRequested&&page.HasCellRecovery;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            S(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        Need(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"fresh UI history required");
        var before=Read(connection,nonce);
        Need(before.Journal==0,"fixture was already used; no replay");
        if(FinalQaRequested)
        {
            using var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,StartedUtc=DateTime.UtcNow});
        }
        var calculated=before.Transfer.Entries.ToDictionary(e=>e.Id,e=>SqlWriteValue.From((double)e.Amount));
        var changed=calculated.Where(p=>!p.Value.Equals(before.Systems[p.Key].Amount)).Select(p=>p.Key).Order().ToArray();
        if(Company)
        {
            Need(changed.SequenceEqual(CompanyChanges.Keys.Order())&&before.Systems.Values.All(v=>v.Amount.Value is double)&&
                CompanyChanges.All(p=>before.Systems[p.Key].Amount.Value is double old&&calculated[p.Key].Value is double next&&
                    BitConverter.DoubleToInt64Bits(old)==p.Value.Before&&BitConverter.DoubleToInt64Bits(next)==p.Value.After),"exact nine native company change bits differ");
            Need(Money.Round2(before.Systems.Values.Sum(v=>Money.FromDouble((double)v.Amount.Value!)))==OriginalSmr,"exact initial company SMR changed");
        }
        else Need(changed.SequenceEqual(new[]{(long)System})&&before.Systems.Values.All(v=>v.Amount.Value is null),"ordinary baseline changed");
        var opening=(EstimateDocument)S("_estimate")!;
        Need(opening.ContractId==Document&&opening.SmrMode=="systems"&&opening.Totals.Smr==OriginalSmr&&opening.Totals.Materials>0m&&
            !opening.Locked&&!opening.MoneyFromStages&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor),
            "exact canonical parent opening required");
        var session=(Guid)S("_scopedSession")!;
        bool SummaryCurrent()=>Idle()&&Equals(S("_visibleEstimateMode"),"summary")&&S("_costSummaryData") is CostSummaryData&&
            S("_scopedCursor") is SqlWriteFeedCursor current&&S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&
            (FinalQaRequested?S("SummarySnapshotReady") is true&&ReferenceEquals(S("_scopedSummaryOwner"),current)&&
                summary.IsCompletedContinuationOf(current):current.IsSameCompletedCheckpoint(summary));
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
            mounted.Entries.All(e=>before.Systems[e.Id].Amount.Equals(e.Original)),"toolbar did not retain the native transfer witness");
        decimal Sum(bool applied)=>applied?Transferred:OriginalSmr;
        ContractTotals ExpectedTotals(bool applied)=>Totals.WithClientArticles(opening.Totals with {Smr=Sum(applied)},opening.VatTop,
            opening.Totals.Transport,opening.Totals.Pnr);
        SqlWriteValue ExpectedAmount(long id,bool applied)=>applied&&calculated.TryGetValue(id,out var amount)?amount:before.Systems[id].Amount;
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
            Need(sections.Length==Systems&&sections.All(r=>before.Systems.ContainsKey(r.SystemId)&&r.Note==Note(r.SystemId,applied)),"system or parent group note differs");
        }
        void CheckSummary(bool applied)
        {
            CheckParent(applied);
            Need(SummaryCurrent()&&S("_costSummaryData") is CostSummaryData data&&data.DocumentTotals==ExpectedTotals(applied)&&
                data.SmrContract==Sum(applied),"Summary client system amounts not published");
            var exactData=(CostSummaryData)S("_costSummaryData")!;
            var expected=CostSummaryAmounts.Calculate(exactData);
            if(FinalQaRequested&&S("_summarySelectedSystems") is HashSet<long> filter&&filter.Count==1)
            {
                // The filter intentionally shows only matched positions on all
                // six tiles; the detail still shows the full contract SMR. The
                // transfer itself must use full native source, not these sums.
                Need(S("_summaryMode") is "kp"&&S("_summaryMissingOn") is false&&
                    pane.FindName("SummarySearch") is TextBox search&&string.IsNullOrWhiteSpace(search.Text),"exact pure system filter required");
                var rows=exactData.Rows.Where(r=>filter.Contains(r.SystemId)).ToArray();
                var filteredGrid=(DataGrid)pane.FindName("SummaryGrid");
                var visible=filteredGrid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").SelectMany(r=>r.MemberIds).Order().ToArray();
                Need(rows.Length>0&&rows.Length<exactData.Rows.Count&&rows.Select(r=>r.Id).Order().SequenceEqual(visible),
                    "actual filtered leaf membership differs from canonical source");
                decimal mc=rows.Sum(r=>r.MCost),ms=rows.Sum(r=>r.MSell),wc=rows.Sum(r=>r.WCost),ws=rows.Sum(r=>r.WSell);
                (string Name,decimal Amount)[] tiles=[("SummaryTileMatValue",ms),("SummaryTileWorkValue",ws),
                    ("SummaryTileCostValue",mc+wc),("SummaryTileSellValue",ms+ws),
                    ("SummaryTileMatMarginValue",ms-mc),("SummaryTileWorkMarginValue",ws-wc)];
                foreach(var (name,amount) in tiles)
                {
                    var tile=(TextBlock)pane.FindName(name);
                    Need(tile.IsVisible&&tile.Text==Money.Format(amount),$"filtered tile {name}: actual <{tile.Text}> expected <{Money.Format(amount)}>");
                }
                var expectedDetail=$"Закупка: {Money.Format(wc)}\nСМР по смете: {Money.Format(Sum(applied))}\nРазница: {Money.Format(Sum(applied)-ws)}";
                var filteredDetail=(TextBlock)pane.FindName("SummaryTileWorkDetail");
                Need(filteredDetail.Text==expectedDetail,"filtered full-SMR detail differs");
                Console.WriteLine($"FINAL_QA_SMR_TILES applied={applied} filtered_rows={rows.Length} exact_six=true filtered_smr={ws} filtered_sell={ms+ws} full_smr={Sum(applied)}");
            }
            else Need(pane.FindName("SummaryTileWorkValue") is TextBlock work&&work.IsVisible&&work.Text==Money.Format(expected.WorkSell)&&
                pane.FindName("SummaryTileSellValue") is TextBlock sell&&sell.IsVisible&&sell.Text==Money.Format(expected.DocumentSell)&&
                pane.FindName("SummaryTileWorkDetail") is TextBlock detail&&detail.Text.Contains("СМР по смете: "+Money.Format(Sum(applied)),StringComparison.Ordinal),
                "real unfiltered Summary work/total labels differ");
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
        var fullTransferWitness=S("_scopedSummaryTransfer");
        void RequireTransferReady(string phase)
        {
            var actual=(EstimateDocument)S("_estimate")!;
            var ready=typeof(EstimateView).GetMethod("ScopedSummaryTransferReady",Members)!.Invoke(page,[actual]) is true;
            var sameSource=ReferenceEquals(fullTransferWitness,S("_scopedSummaryTransfer"));
            Console.WriteLine($"FINAL_QA_SMR_GATE phase={phase} current={SummaryCurrent()} exact_predicate={ready} button={button.IsEnabled} source_same={sameSource} tooltip=<{button.ToolTip}>");
            Need(ready&&button.IsEnabled&&button.IsVisible&&sameSource,"current exact full-source transfer guard/button unavailable: "+phase);
        }
        if(FinalQaRequested)RequireTransferReady("unfiltered");
        // Actual system-picker filter + actual mounted cell click. The transfer
        // is documented to cover the full source, not the current selection/view.
        var summaryGrid=(DataGrid)pane.FindName("SummaryGrid");
        long filterSystem=0;long[] selectedMembers=[];int fullLeafCount=0,filteredLeafCount=0;
        EstimateView.SummaryRow[] Leaves()=>summaryGrid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").ToArray();
        IEnumerable<T> Popup<T>() where T:DependencyObject=>PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Visuals<T>(s.RootVisual));
        void FilterCheck(bool requireSelection)
        {
            Need(SummaryCurrent()&&S("_summarySelectedSystems") is HashSet<long> filter&&filter.SetEquals([filterSystem])&&
                Leaves().Length==filteredLeafCount&&Leaves().All(r=>r.SystemId==filterSystem)&&
                changed.Count(id=>id!=filterSystem)>=8,"exact filtered visible membership changed or hidden-system witness absent");
            if(requireSelection)Need(summaryGrid.CurrentCell.Item is EstimateView.SummaryRow r&&r.Kind=="pos"&&r.SystemId==filterSystem&&
                r.MemberIds.Order().SequenceEqual(selectedMembers)&&summaryGrid.SelectedCells.Any(c=>ReferenceEquals(c.Item,r)),
                "Cancel lost the actual selected cell");
        }
        if(FinalQaRequested)
        {
            var filter=(Button)pane.FindName("SummarySystemFilter");
            fullLeafCount=Leaves().Length;
            var leafSystems=Leaves().Select(r=>r.SystemId).ToHashSet();
            var options=(List<(long Id,string Label)>)S("_summarySystemOptions")!;
            var choice=options.Where(o=>leafSystems.Contains(o.Id)&&!string.IsNullOrWhiteSpace(o.Label)&&
                options.Count(x=>x.Label==o.Label)==1).OrderBy(o=>o.Id).First();
            filterSystem=choice.Id;
            Click(filter);
            Program.PumpUntil(()=>Popup<TextBox>().Any(t=>Equals(global::System.Windows.Automation.AutomationProperties.GetName(t),"Найти систему")),"actual Summary system picker");
            var search=Popup<TextBox>().Single(t=>Equals(global::System.Windows.Automation.AutomationProperties.GetName(t),"Найти систему"));
            search.Text=choice.Label;
            var box=Popup<CheckBox>().Single(b=>Equals(b.ToolTip,choice.Label));
            box.BringIntoView();box.IsChecked=true;CostTabToolbarChecks.Click(box);
            Click(Popup<Button>().Single(b=>Equals(b.Content,"Готово")));
            Program.PumpUntil(()=>Unsafe()||SummaryCurrent()&&S("_summarySelectedSystems") is HashSet<long> f&&f.SetEquals([filterSystem])&&
                Leaves().Length>0&&Leaves().Length<fullLeafCount&&Leaves().All(r=>r.SystemId==filterSystem),"actual filtered Summary projection");
            Need(!Unsafe(),"system filter failed");filteredLeafCount=Leaves().Length;
            var leaf=Leaves().First(r=>r.MemberIds.Length>0);
            var name=summaryGrid.Columns.First(c=>c.Visibility==Visibility.Visible&&c.SortMemberPath=="name");
            summaryGrid.ScrollIntoView(leaf,name);summaryGrid.UpdateLayout();
            var selectedCell=ScopedEnterHarness.VisibleCell(summaryGrid,leaf,name);Need(selectedCell is not null,"actual selected Summary cell is not mounted");
            GridEditingChecks.Click(selectedCell!,1);selectedMembers=leaf.MemberIds.Order().ToArray();
            FilterCheck(true);CheckSummary(false);CheckNative(false,0);
            RequireTransferReady("filtered");
            Console.WriteLine($"FINAL_QA_SMR_FILTER system={filterSystem} full_leaves={fullLeafCount} visible_leaves={filteredLeafCount} selected_members={selectedMembers.Length} hidden_changes={changed.Count(id=>id!=filterSystem)} full_transfer={Transferred} button_enabled={button.IsEnabled}");
        }
        Need(!Reuse||StartupTrace.Enabled,"exact system readback reuse requires actual opt-in trace");
        string reuseMark=Company?"estimate_scoped_company_system_smr_source_aggregate_reused":"estimate_scoped_system_smr_source_aggregate_reused";
        int Marks()=>Reuse?ShipmentLiveSupport.ShipmentMarks(reuseMark).GetValueOrDefault(reuseMark):0;
        const string sparseMark="system_smr_terminal_sparse_projection",graphMark="estimate_scoped_system_smr_graph_retained";
        int ProjectionMarks(string mark)=>Company?ShipmentLiveSupport.ShipmentMarks(mark).GetValueOrDefault(mark):0;
        int initialMarks=Marks(),sparseStarts=ProjectionMarks(sparseMark),graphStarts=ProjectionMarks(graphMark);
        SqlFinancialGraphOriginal? CurrentGraph()
        {
            var basis=S("_scopedEstimateFinancial");
            Need(basis is not null && ReferenceEquals(basis.GetType().GetProperty("Cursor",Members)?.GetValue(basis),S("_scopedCursor")),
                "current native financial graph required");
            return basis!.GetType().GetProperty("Original",Members)?.GetValue(basis) as SqlFinancialGraphOriginal;
        }
        var originalGraph=Company?CurrentGraph()?.Graph:null;
        if(Company)Need(originalGraph is {Cells.Count:>0},"actual opening graph missing");
        bool traceExact=true;
        void CheckReuse(int journal)
        {
            if(!Reuse)return;
            int marks=Marks()-initialMarks;
            traceExact &= marks==journal;
            if(Company)
            {
                var currentGraph=CurrentGraph()?.Graph;
                int sparse=ProjectionMarks(sparseMark)-sparseStarts,graphs=ProjectionMarks(graphMark)-graphStarts;
                traceExact &= sparse==journal && graphs==journal && currentGraph is not null &&
                    !currentGraph.HasCompleteNativeSnapshot && currentGraph.Cells.Count==originalGraph!.Cells.Count;
                Console.WriteLine($"SUMMARY_SYSTEM_TRANSFER_SPARSE phase={journal} sparse_projection={sparse} native_graph_retained={graphs} changed={changed.Length} graph_cells={originalGraph!.Cells.Count}");
            }
            Console.WriteLine($"SUMMARY_SYSTEM_TRANSFER_READBACK phase={journal} native_aggregate_reuse={marks} expected={journal}");
        }
        bool confirmed=false,cancelRequested=false,dialogSeen=false;Exception? dialogError=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.Current.Windows.OfType<SummaryTransferConfirmDialog>().SingleOrDefault(w=>w.IsVisible&&ReferenceEquals(w.Owner,Window.GetWindow(page)));
            if(dialog is null)return;
            try
            {
                Need(Visuals<TextBlock>(dialog).Any(t=>t.Text.Contains(Money.Format(Transferred),StringComparison.Ordinal)),"confirmation lacks exact native transfer total");
                Need(!FinalQaRequested||Visuals<TextBlock>(dialog).Any(t=>t.Text.Contains("включая скрытые фильтром",StringComparison.Ordinal)),
                    "confirmation does not explain hidden systems");
                var proceed=Visuals<Button>(dialog).Single(b=>b.IsCancel==cancelRequested);
                dialogSeen=true;confirmed=!cancelRequested;timer.Stop();Click(proceed);
            }
            catch(Exception e){dialogError=e;timer.Stop();if(dialog.IsVisible)dialog.DialogResult=false;}
        };
        void TransferDialog(bool cancel)
        {
            cancelRequested=cancel;confirmed=false;dialogSeen=false;dialogError=null;
            timer.Start();try{Click(button);}finally{timer.Stop();}
            if(dialogError is not null)throw new InvalidOperationException("Owned transfer confirmation failed",dialogError);
            Need(dialogSeen&&confirmed!=cancel,"real owned transfer confirmation did not open or choose the requested action");
        }
        if(FinalQaRequested)
        {
            TransferDialog(true);
            Program.PumpUntil(()=>Unsafe()||SummaryCurrent(),"actual cancelled transfer");
            Need(!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&button.IsEnabled,
                "Cancel changed history or left the transfer unavailable");
            FilterCheck(true);CheckNative(false,0);CheckSummary(false);RequireTransferReady("cancelled");
            Console.WriteLine("FINAL_QA_SMR_CANCEL journal=0 exact_native=true selection_retained=true history_empty=true");
        }
        TransferDialog(false);
        var opIds=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool applied)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            var mode=new SqlWriteTarget(SqlWriteEntity.Contract,Document,"smr_mode");
            Need(cmd.Adapter is SqlSystemSmrTransferCommand {DirectSystemId:null}&&cmd.Intent.AtomicGroupId is not null&&
                opIds.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null&&receipt.Changes.Count==calculated.Count+1&&
                receipt.Changes.Any(c=>c.Target==mode&&c.Before.MatchesNative("systems")&&c.After.MatchesNative("systems")),"expected exact system-only receipt and unchanged mode");
            var native=receipt!.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.System).ToDictionary(c=>c.Target.Id);
            Need(native.Count==calculated.Count&&calculated.Keys.All(id=>native.TryGetValue(id,out var change)&&change.Target.Field=="smr_amount"&&
                change.Before.Equals(ExpectedAmount(id,!applied))&&change.After.Equals(ExpectedAmount(id,applied)))&&
                native.Values.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target.Id).Order().SequenceEqual(changed),"exact changed and unchanged system targets differ");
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
        if(FinalQaRequested)
        {
            FilterCheck(false);
            Console.WriteLine($"FINAL_QA_SMR_CONFIRM journal=1 hidden_changes={changed.Count(id=>id!=filterSystem)} filter_retained=true "+
                $"selected_cell_retained={summaryGrid.CurrentCell.Item is EstimateView.SummaryRow selected&&selected.MemberIds.Order().SequenceEqual(selectedMembers)}");
        }
        // Observe the parent group note through its actual mounted KP cell,
        // not only the retained model, then return to Summary for own history.
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(S("_visibleEstimateMode"),"estimate"),"actual KP after system transfer");
        Need(!Unsafe(),"return to KP failed");CheckParent(true);
        var grid=(DataGrid)page.FindName("EstimateGrid");var group=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==NoteSystem);
        var col=grid.Columns.Single(c=>c.SortMemberPath=="note");grid.ScrollIntoView(group,col);grid.UpdateLayout();
        Need(group.DisplayNote==Note(NoteSystem,true)&&ScopedEnterHarness.VisibleCell(grid,group,col) is {} cell&&
            Visuals<TextBlock>(cell).Any(t=>t.IsVisible&&t.Text==Note(NoteSystem,true)),"actual KP parent group note not rendered");
        OpenSummary();CheckSummary(true);
        if(FinalQaRequested)FilterCheck(false);
        void OwnHistory(bool undo,int journal)
        {
            var from=undo?"_scopedUndo":"_scopedRedo";var to=undo?"_scopedRedo":"_scopedUndo";
            int n=History(from).Length,m=History(to).Length;Need(n==1&&m==0,"exact own transfer step unavailable");
            Click((Button)page.FindName(undo?"UndoButton":"RedoButton"));
            Program.PumpUntil(()=>Unsafe()||SummaryCurrent()&&History(from).Length==n-1,"actual transfer own history");
            Need(!Unsafe()&&History(from).Length==0&&History(to).Length==1,"own transfer history did not move exactly once");
            VerifyReceipt(History(to)[^1],!undo);CheckNative(!undo,journal);CheckSummary(!undo);CheckReuse(journal);
            if(FinalQaRequested)FilterCheck(false);
        }
        OwnHistory(true,2);OwnHistory(false,3);OwnHistory(true,4);
        Need(opIds.Count==4&&button.IsEnabled,"expected complete four independent journal operations and restored button");
        if(FinalQaRequested)
        {
            Click((Button)pane.FindName("SummarySystemFilter"));
            Program.PumpUntil(()=>Popup<Button>().Any(b=>Equals(b.Content,"Все системы")),"reopen genuine system picker");
            Click(Popup<Button>().Single(b=>Equals(b.Content,"Все системы")));
            Click(Popup<Button>().Single(b=>Equals(b.Content,"Готово")));
            Program.PumpUntil(()=>Unsafe()||SummaryCurrent()&&S("_summarySelectedSystems") is HashSet<long> f&&f.Count==0&&Leaves().Length==fullLeafCount,
                "all systems restored after actual history");
            Need(!Unsafe()&&button.IsEnabled,"restored full Summary unavailable");CheckNative(false,4);CheckSummary(false);
            Console.WriteLine($"FINAL_QA_SMR_FILTER_RESULT cancel=true full_source=true hidden_changes={changed.Count(id=>id!=filterSystem)} "+
                $"confirmed_own_receipts=4 full_leaves={fullLeafCount} full_restoration=true");
        }
        if(Reuse)
        {
            // Same packed owner/amount/source command; one native position
            // aggregation is removed on each confirmed structural readback.
            Need(traceExact&&Marks()-initialMarks==4,"actual four source-verified system aggregate reuses required after complete native restoration");
            Console.WriteLine("SUMMARY_SYSTEM_TRANSFER_READBACK_RESULT confirmed_reuse=4 position_queries_per_cut_before=2 position_queries_per_cut_after=1 aggregate_folds_removed=4 rpc_per_cut_before=1 rpc_per_cut_after=1 exact_source_digest=true");
            if(Company)Console.WriteLine($"SUMMARY_SYSTEM_TRANSFER_SPARSE_RESULT sparse_projection=4 full_graph_clones_removed=4 actline_scans_removed=4 graph_cells={originalGraph!.Cells.Count} copied_cells_removed={(long)originalGraph.Cells.Count*4} sql_unchanged=true");
        }
        Console.WriteLine($"SUMMARY_SYSTEM_TRANSFER_RESULT mode=systems company={Company} eligible_systems={calculated.Count} changed_systems={changed.Length} untouched_systems={Systems-changed.Length} unchanged_positions={Positions} original_smr={OriginalSmr} transferred={Transferred} journal=4 actual_button=true actual_confirmation=true system_note=true exact_parent_totals=true exact_native_restore=true own_undo_redo=true pass=True");
        return 0;
    }
}
