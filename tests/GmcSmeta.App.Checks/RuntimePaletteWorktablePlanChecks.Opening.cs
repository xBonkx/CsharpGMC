using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native opening comparison only. An already restored J60/CT60 copy is
// selected independently of the spent write and earlier query-plan selectors.
internal static partial class RuntimePaletteWorktablePlanChecks
{
    internal const string OpeningFlag="GMC_INPUT_PALETTE_OPENING_READONLY";
    internal const string OpeningManifestFlag="GMC_INPUT_PALETTE_OPENING_MANIFEST";
    internal static bool OpeningRequested=>Env(OpeningFlag)=="1";
    private static readonly (int Doc,string MarkerSha,string LogSha)[] PriorParentJoins=
    [
        (13,"DA69AF4AE3E59B97F9C863CCA9ECA054356D6F0DAADE38F1E0DF9FF411AB1A98","F12B07CC72FB21DDBCD95ED5C5D01F23E1D26FCE6AD910A6B602A67C7CCBEE02"),
        (27,"28D30A250A22982892DBE99540CC0BC6B498989539356DBD5096EA94B94E96ED","8C2B89F0E31F2B936B8426F4478CD29028836207C1DF2C341073EBC0EF8EA006")
    ];
    private sealed record OpeningIdentity(string Phase,string Round,string Sha,string Marker,string Trace);
    private static void ON(bool condition,string cause){if(!condition)throw new InvalidOperationException("PALETTE_OPENING_READONLY "+cause);}
    private static void OpeningPriorProof()
    {
        ON(File.Exists(PriorMarker)&&Hash(File.ReadAllBytes(PriorMarker))==PriorMarkerSha256,"consumed write marker changed");
        RequirePriorPlans();
        foreach(var prior in PriorParentJoins)
        {
            string marker=ParentJoinMarker(prior.Doc);
            string log=Path.Combine(DirectoryPath,$"linkedQty30C-palette-parent-join-doc{prior.Doc}-runtime.log");
            ON(File.Exists(marker)&&File.Exists(log)&&Hash(File.ReadAllBytes(marker))==prior.MarkerSha&&
                Hash(File.ReadAllBytes(log))==prior.LogSha,"previous independent parent-join evidence changed");
        }
    }
    internal static void ValidateOpeningSelector()
    {
        if(Environment.GetEnvironmentVariable(OpeningFlag) is not null||Environment.GetEnvironmentVariable(OpeningManifestFlag) is not null)
        {
            var id=RequireOpening(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT"),CultureInfo.InvariantCulture));
            ON(!File.Exists(id.Trace)&&(!Directory.Exists(id.Trace)||!Directory.EnumerateFileSystemEntries(id.Trace).Any()),
                "new independent trace directory required");
        }
    }
    private static OpeningIdentity RequireOpening(string connection,int document)
    {
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){OpeningFlag,OpeningManifestFlag,"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID"};
        var cs=new SqlConnectionStringBuilder(connection);
        ON(OpeningRequested&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&cs.DataSource=="localhost"&&cs.InitialCatalog==Database&&
            cs.IntegratedSecurity&&!cs.TrustServerCertificate&&document is 13 or 27&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==GuidPin&&Env("GMC_COST_DEPLOYMENT")==Deployment&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==Epoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!=""),"exclusive exact read-only opening selector");
        var path=Path.GetFullPath(Env(OpeningManifestFlag));
        ON(new[]{"baseline","candidate"}.SelectMany(side=>new[]{"first","repeat"}.Select(r=>
                Path.Combine(DirectoryPath,$"linkedQty30C-palette-opening-{side}-{r}-readonly-manifest.json"))).
            Any(p=>string.Equals(p,path,StringComparison.OrdinalIgnoreCase)),"fixed independent manifest path");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));var m=manifest.RootElement;
        string M(string field)=>m.GetProperty(field).GetString()??"";
        var phase=M("Phase");var round=M("Round");var sha=M("SourceSha");
        ON(phase is "baseline" or "candidate"&&round is "first" or "repeat"&&Regex.IsMatch(sha,"^[0-9a-f]{40}$")&&
            sha==Env("GMC_SMETA_TEST_DIAGNOSTICS_SHA")&&
            string.Equals(path,Path.Combine(DirectoryPath,$"linkedQty30C-palette-opening-{phase}-{round}-readonly-manifest.json"),StringComparison.OrdinalIgnoreCase)&&
            M("Mode")=="palette-opening-readonly"&&M("Database")==Database&&M("DataSource")=="localhost"&&
            Guid.Parse(M("DatabaseGuid"))==GuidPin&&Guid.Parse(M("Epoch"))==Epoch&&M("Deployment")==Deployment&&
            Guid.Parse(M("PriorWriteSession"))==PriorSession&&m.GetProperty("PriorJournal").GetInt32()==60&&
            m.GetProperty("PriorTracking").GetInt64()==60&&M("PriorWriteMarkerSha256")==PriorMarkerSha256&&
            m.GetProperty("Documents").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual([13,27]),"exact reviewed opening phase manifest");
        var marker=Path.Combine(DirectoryPath,GuidPin.ToString("N")+$".palette-opening-{phase}-{round}-doc{document}.readonly.consumed");
        var trace=Path.Combine(DirectoryPath,$"linkedQty30C-palette-opening-{phase}-{round}-doc{document}-trace");
        ON(!File.Exists(marker)&&StartupTrace.Enabled&&string.Equals(Env("GMC_SMETA_STARTUP_TRACE_DIR"),trace,StringComparison.OrdinalIgnoreCase),
            "fresh independent opening marker and trace; no replay");
        OpeningPriorProof();
        return new(phase,round,sha,marker,trace);
    }

    private sealed record OpeningNative(SqlFinancialGraphOriginal Financial,SqlEstimateIdentityOriginal Identity,
        EstimateDocument Document,DocRow Metadata,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds,Journal Journal,string RawPalette);
    // Separate real Snapshot (before/after the timed WPF route). Do not use
    // the palette query being optimized as its own raw-value oracle.
    private static OpeningNative ReadOpeningNative(string connection,string nonce,int document)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND @@SERVERNAME=@server AND EXISTS(
              SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
              AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@database",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",GuidPin);verify.Parameters.AddWithValue("@deployment",Deployment);verify.Parameters.AddWithValue("@epoch",Epoch);
            ON(verify.ExecuteScalar() is true,"native database/epoch/deployment identity");
        }
        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,sealLinkedRead:true);
        var journal=ReadJournal(conn,tx,default);
        var financial=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true,sealLinkedRead:true);
        var owner=financial.Identity;
        var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,owner,default,estimateCells:true);
        var (dto,metadata)=EstimateReader.ReadSqlDocumentAsync(conn,document,default,tx,includeDiscount:true,captureNativeSectionOrders:true,withMetadata:true).GetAwaiter().GetResult();
        var expected=document==13?2698:2323;
        ON(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==Epoch&&cp.Cursor.Version==60&&journal.Tracking==60&&
            owner is {ObjectId:2,Kind:"kp",CompanyId:2,Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&
            owner.ContractId==document&&owner.ProtocolEpoch==Epoch&&financial.Graph.HasCompleteNativeSnapshot&&
            (document!=13||financial.Graph.HasOtherContract&&financial.Graph.Cells.Count==79255)&&
            identity.Owner==owner&&identity.Rows.Count>0&&metadata is {ObjectId:2,Kind:"kp",CompanyId:2,StageOf:null,StageRest:false,Locked:false,IsKpArchived:false}&&
            metadata.Id==document&&dto.ContractId==document&&dto.Positions==expected&&dto.NativePositionOrders?.Count==expected&&
            !dto.Locked&&dto.MoneyFromStages==(document==13),"exact native restored owner/checkpoint/full graph");
        using var raw=new SqlCommand("""
            SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.note,p.cost_color
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@doc ORDER BY p.id;
            """,conn,tx);
        raw.Parameters.AddWithValue("@doc",document);
        string digest;var count=0;
        using(var r=raw.ExecuteReader())
        {
            digest=SqlWriteFingerprint.ComputeEvidence(w=>
            {
                while(r.Read()){w.Write(true);for(int i=0;i<r.FieldCount;i++)SqlNativeValueWitness.WriteEvidence(w,r,i);count++;}
                w.Write(false);
            });
            ON(count==expected&&!r.NextResult(),"native raw palette row coverage");
        }
        tx.Commit();return new(financial,identity,dto,metadata!,cp.Cursor,cp.EnabledKinds,journal,digest);
    }
    private static bool SameOpeningIdentity(SqlEstimateIdentityOriginal a,SqlEstimateIdentityOriginal b)=>
        a.Owner==b.Owner&&a.Rows.Count==b.Rows.Count&&a.Rows.All(p=>b.Rows.TryGetValue(p.Key,out var value)&&value==p.Value);
    private static object OpeningRow(EstimateRow r)=>new
    {
        r.Kind,r.Level,r.SortKey,r.Id,r.IsSub,r.Num,r.Name,r.Unit,r.Qty,r.Price,r.Amount,r.PurchasePrice,r.OutOfKp,r.Note,
        r.SystemId,r.ParentSystemId,r.ParentPositionId,r.WorkPrice,r.Formulas,r.AreaManual,r.IsAreaSummary,r.Basis,r.CostColor
    };
    private static bool SameOpeningDocument(EstimateDocument a,EstimateDocument b)=>
        a.ContractId==b.ContractId&&a.Title==b.Title&&a.Company==b.Company&&a.ObjectName==b.ObjectName&&
        a.Form==b.Form&&a.Locked==b.Locked&&a.MoneyFromStages==b.MoneyFromStages&&a.Positions==b.Positions&&a.Systems==b.Systems&&
        a.Totals==b.Totals&&a.Statistics==b.Statistics&&a.Rows.Select(OpeningRow).SequenceEqual(b.Rows.Select(OpeningRow))&&
        a.PositionsInOrder.Select(OpeningRow).SequenceEqual(b.PositionsInOrder.Select(OpeningRow));

    internal static int RunOpeningReadOnly(MainWindow window,string connection,string nonce,int document)
    {
        var id=RequireOpening(connection,document);
        ON(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"actual owned workspace nonce");
        var before=ReadOpeningNative(connection,nonce,document);
        Console.WriteLine($"PALETTE_OPENING_PREFLIGHT phase={id.Phase} round={id.Round} doc={document} owner=2 company=2 positions={before.Document.Positions} graph={before.Financial.Graph.Cells.Count} identity={before.Identity.Rows.Count} raw_palette_sha={before.RawPalette} journal=60 ct=60 journal_sha={before.Journal.Digest}");
        using(var mark=new FileStream(id.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
        {JsonSerializer.Serialize(mark,new{mode="palette-opening-readonly",id.Phase,id.Round,id.Sha,document,guid=GuidPin,epoch=Epoch,journal=60,ct=60,StartedUtc=DateTime.UtcNow});mark.Flush(true);}
        var host=(ContentControl)window.FindName("PageHost");
        ON(host.Content is not EstimateView,"fresh process must not retain an already opened estimate");
        object? State(EstimateView p,string key)=>typeof(EstimateView).GetField(key,BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(p);
        bool Unsafe(EstimateView p)=>p.HasUnsettledCacheWrites||p.HasCellRecovery||State(p,"_scopedUnresolved") is not null||
            State(p,"_saveError") is not null||State(p,"_serverConflict") is true||State(p,"_scopedCellBurst") is not null;
        var requestUtc=DateTime.UtcNow;var requested=Stopwatch.GetTimestamp();
        window.RetentionOpen(document); // exact production OpenEstimate route
        Program.PumpUntil(()=>host.Content is EstimateView p&&(Unsafe(p)||p.IsLoaded&&!p.CacheReadOrWriteInProgress&&
            p.CacheRowWeight>=before.Document.Positions&&!string.IsNullOrEmpty(p.ServerRevision)&&State(p,"_initialEstimateOpening") is null),
            "actual native palette KP opening");
        long ready=Stopwatch.GetTimestamp();var readyUtc=DateTime.UtcNow;
        var page=(EstimateView)host.Content;
        ON(!Unsafe(page)&&page.MatchesDocumentIdentity(before.Metadata)&&page.MatchesDocumentMetadata(before.Metadata)&&
            State(page,"_estimate") is EstimateDocument shown&&SameOpeningDocument(shown,before.Document)&&
            State(page,"_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor)&&
            State(page,"_scopedEstimateIdentity") is SqlEstimateIdentityOriginal tree&&SameOpeningIdentity(tree,before.Identity),
            "mounted native owner/cursor/complete DTO/identity mismatch");
        var basis=State(page,"_scopedEstimateFinancial");
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Member(object? v,string key)=>v?.GetType().GetField(key,members)?.GetValue(v)??v?.GetType().GetProperty(key,members)?.GetValue(v);
        ON(Member(basis,"Original") is SqlFinancialGraphOriginal mountedFinancial&&mountedFinancial.Identity==before.Financial.Identity&&
            SqlLinkedFinancialGraph.Same(mountedFinancial.Graph,before.Financial.Graph)&&
            Member(basis,"Cursor") is SqlWriteFeedCursor mountedFloor&&mountedFloor.IsSameCompletedCheckpoint(before.Cursor),
            "mounted native full financial graph/basis differs");
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var native=before.Document.Rows.Where(r=>!r.IsSystem&&r.Id>0).ToDictionary(r=>r.Id);
        var visible=GridViewportOffsets.VisibleItems(grid).OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual&&r.Id>0).ToArray();
        ON(grid.IsVisible&&grid.ItemsSource is not null&&visible.Length>0&&
            visible.All(r=>native.TryGetValue(r.Id,out var n)&&Equals(OpeningRow(r.Source),OpeningRow(n))&&
                r.RowColor==RowColorPalette.Normalize(n.CostColor)&&r.Note==n.Note)&&
            GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid)&&
            State(page,"_scopedUndo") is System.Collections.ICollection {Count:0}&&State(page,"_scopedRedo") is System.Collections.ICollection {Count:0},
            "actual realized rows/palette or unsubmitted editor/history");
        Console.WriteLine($"PALETTE_OPENING_QPC phase={id.Phase} round={id.Round} sha={id.Sha} doc={document} pid={Environment.ProcessId} frequency={Stopwatch.Frequency} request_tick={requested} ready_tick={ready} request_utc={requestUtc:O} ready_utc={readyUtc:O} ready_ms={Stopwatch.GetElapsedTime(requested,ready).TotalMilliseconds:F3} visible={visible.Length} mounted={grid.Items.Count} physical={before.Document.Positions} client=fresh_process core_jit=preflight_touched server_cache=preflight_warmed");
        // Natural follow-up work is not included in the KP ready interval.
        Program.PumpUntil(()=>Unsafe(page)||!page.CacheReadOrWriteInProgress&&!page.NestedCacheAsyncInProgress,"read-only KP opening settlement");
        ON(!Unsafe(page)&&ReferenceEquals(host.Content,page)&&page.ScopedCursor is {} terminal&&terminal.IsSameCompletedCheckpoint(before.Cursor),
            "actual native owner changed during settlement");
        var after=ReadOpeningNative(connection,nonce,document);
        ON(before.Journal==after.Journal&&before.Cursor.IsSameCompletedCheckpoint(after.Cursor)&&before.Kinds.SetEquals(after.Kinds)&&
            before.RawPalette==after.RawPalette&&before.Metadata==after.Metadata&&before.Financial.Identity==after.Financial.Identity&&
            SqlLinkedFinancialGraph.Same(before.Financial.Graph,after.Financial.Graph)&&SameOpeningIdentity(before.Identity,after.Identity)&&
            SameOpeningDocument(before.Document,after.Document),"independent postflight graph/raw palette/owner/journal/CT changed");
        OpeningPriorProof();
        Console.WriteLine($"PASS PALETTE_OPENING_READONLY phase={id.Phase} round={id.Round} doc={document} graph_raw_unchanged=True raw_palette_sha={after.RawPalette} journal=60 ct=60 journal_sha={after.Journal.Digest} native_owner=True no_editor=True no_dml=True independent_snapshot=True");
        return 0;
    }
}
