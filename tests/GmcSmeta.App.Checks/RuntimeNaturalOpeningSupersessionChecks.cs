using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// PERF-046/058.02: natural pending initial opening superseded by actual tree
// selection, twice. No held-read seam, forced delay, writer or fake prewarm.
internal static class RuntimeNaturalOpeningSupersessionChecks
{
    internal const string Flag="GMC_INPUT_NATURAL_OPENING_SUPERSESSION";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_NaturalOpeningSupersession_20261227A",
        Deployment="dbb701a0b696468bac98f5e00fb65e88";
    private static readonly Guid DatabaseGuid=Guid.Parse("5388995a-4d53-4da3-bd1a-36517ed4eedf"),
        Epoch=Guid.Parse("16f729e2-bc8e-4d11-860d-eb5af28492ff");
    private static readonly (int Id,int ObjectId,int Positions)[] Documents=[(27,2,2323),(38,12,280),(24,1,47)];
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","naturalOpeningSupersessionA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? F(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("NATURAL_OPENING_SUPERSESSION: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            DatabaseGuid!=Guid.Empty&&Epoch!=Guid.Empty&&Deployment.Length!=0&&catalog==Database&&guid==DatabaseGuid&&
            deployment==Deployment&&epoch==Epoch&&document==Documents[0].Id&&!File.Exists(AttemptPath),
            "exact fresh reviewed read-only target required; never replay");
    }
    private sealed record Native(DocRow[] Metadata,EstimateDocument Destination,SqlWriteFeedCursor Cursor,long Journal);

    private static Native Read(string cs,string nonce)
    {
        SqlRuntimeAdmission.RequireEpoch(Epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);
            Need(verify.ExecuteScalar() is true,"wrong native identity");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"wrong native checkpoint");
        var metadata=new List<DocRow>(Documents.Length);
        foreach(var d in Documents)
        {
            using var proof=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                    WHERE c.id=@doc AND c.object_id=@owner AND c.company_id=2 AND c.kind=N'kp' AND c.locked=0
                    AND c.stage_of IS NULL AND c.stage_rest=0 AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                    AND o.archived=0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@doc) AND [value] IS NOT NULL)
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@doc)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@doc)
                    AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc)=@positions
                    THEN 1 ELSE 0 END);
                """,conn,tx);
            proof.Parameters.AddWithValue("@doc",d.Id);proof.Parameters.AddWithValue("@owner",d.ObjectId);
            proof.Parameters.AddWithValue("@positions",d.Positions);
            Need(proof.ExecuteScalar() is true,"wrong exact ordinary document "+d.Id);
            var row=Workspace.ReadDocumentMetadata(conn,d.Id,default,tx);
            Need(row is {Kind:"kp",StageOf:null,StageRest:false,Locked:false,IsKpArchived:false,CompanyId:2}&&
                row.Id==d.Id&&row.ObjectId==d.ObjectId,"native metadata "+d.Id+" differs");
            metadata.Add(row!);
        }
        var dest=EstimateReader.LoadSqlAsync(conn,Documents[^1].Id,default,tx,includeDiscount:true,captureNativeSectionOrders:true)
            .GetAwaiter().GetResult();
        Need(dest.ContractId==Documents[^1].Id&&dest.Positions==Documents[^1].Positions&&dest.Totals.Id==dest.ContractId,
            "destination independent native DTO differs");
        using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        long journal=(long)count.ExecuteScalar()!;
        tx.Commit();return new(metadata.ToArray(),dest,cursor,journal);
    }
    private static bool SameDestination(EstimateDocument a,EstimateDocument b)
    {
        static object Row(EstimateRow r)=>new
        {
            r.Kind,r.Level,r.SortKey,r.Id,r.IsSub,r.Num,r.Name,r.Unit,r.Qty,r.Price,r.Amount,r.PurchasePrice,r.OutOfKp,r.Note,
            r.SystemId,r.ParentSystemId,r.ParentPositionId,r.WorkPrice,r.Formulas,r.AreaManual,r.IsAreaSummary,r.Basis,r.CostColor
        };
        return a.ContractId==b.ContractId&&a.Title==b.Title&&a.KindTitle==b.KindTitle&&a.Company==b.Company&&
            a.ObjectName==b.ObjectName&&a.Form==b.Form&&a.Locked==b.Locked&&a.Totals==b.Totals&&a.Statistics==b.Statistics&&
            a.Positions==b.Positions&&a.Systems==b.Systems&&a.Rows.Select(Row).SequenceEqual(b.Rows.Select(Row))&&
            a.PositionsInOrder.Select(Row).SequenceEqual(b.PositionsInOrder.Select(Row));
    }
    internal static int Run(MainWindow window,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var native=Read(cs,nonce);
        Need(native.Journal==0,"fixture no longer fresh");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document=document,StartedUtc=DateTime.UtcNow});
        var (tree,host,nodes)=RuntimeOpeningOverlapChecks.ResolveRealTreeTargets(window,native.Metadata);
        var status=(TextBlock)window.FindName("StatusText");
        bool Mounted(EstimateView v,int index)=>ReferenceEquals(host.Content,v)&&ReferenceEquals(tree.SelectedItem,nodes[index])&&
            v.MatchesDocumentIdentity(native.Metadata[index])&&v.IsLoaded&&window.IsCurrentEstimatePage(Documents[index].Id,Documents[index].ObjectId,v);
        bool Opening(EstimateView v,int index)=>Mounted(v,index)&&v.CacheReadOrWriteInProgress&&v.CanLeaveCleanOpening&&
            !v.HasUnsettledCacheWrites&&!v.HasCellRecovery&&string.IsNullOrEmpty(v.ServerRevision)&&F(v,"_estimate") is null&&
            F(v,"_reloadCancellation") is CancellationTokenSource;
        bool Published(EstimateView v,int index)=>Mounted(v,index)&&!v.CacheReadOrWriteInProgress&&!v.HasUnsettledCacheWrites&&
            !string.IsNullOrEmpty(v.ServerRevision)&&F(v,"_estimate") is EstimateDocument;
        bool Unsafe(EstimateView v)=>v.HasUnsettledCacheWrites||v.HasCellRecovery||F(v,"_serverConflict") is true||F(v,"_saveError") is not null;
        void FinalNative()
        {
            var final=Read(cs,nonce);
            Need(final.Journal==0&&final.Cursor.IsSameCompletedCheckpoint(native.Cursor)&&
                final.Metadata.SequenceEqual(native.Metadata)&&SameDestination(final.Destination,native.Destination),
                "read-only navigation changed authoritative owner/metadata/checkpoint/journal");
        }
        var superseded=new List<(EstimateView View,CancellationToken Token,int Index)>();
        for(int i=0;i<2;i++)
        {
            int index=i;
            var watch=Stopwatch.StartNew();
            nodes[index].IsSelected=true; // existing actual left-panel navigation
            Program.PumpUntil(()=>host.Content is EstimateView v&&
                (Unsafe(v)||Opening(v,index)||Published(v,index)),"natural initial opening "+Documents[index].Id);
            var view=(EstimateView)host.Content;
            Need(!Unsafe(view)&&Mounted(view,index),"tree did not mount exact requested document");
            if(!Opening(view,index))
            {
                Console.WriteLine($"NATURAL_OPENING_NOT_EXERCISED doc={Documents[index].Id} "+
                    $"prior_pending={superseded.Count} reason=initial_opening_completed_before_switch");
                FinalNative();return 2;
            }
            var grid=(DataGrid)view.FindName("EstimateGrid");
            int mounted=grid.Items.OfType<EditableEstimateRow>().Count();
            int visible=GridViewportOffsets.VisibleItems(grid).OfType<EditableEstimateRow>().Count();
            Need(mounted==0||grid.IsReadOnly,"incomplete mounted rows must be read-only");
            var token=((CancellationTokenSource)F(view,"_reloadCancellation")!).Token;
            Need(!token.IsCancellationRequested,"opening already cancelled");
            superseded.Add((view,token,index));
            Console.WriteLine($"NATURAL_OPENING_PENDING doc={Documents[index].Id} opening_inflight=true "+
                $"mounted_rows={mounted} visible_rows={visible} readonly={grid.IsReadOnly} elapsed_ms={watch.Elapsed.TotalMilliseconds:F3}");
        }
        nodes[2].IsSelected=true; // immediate C after naturally observed pending B
        Program.PumpUntil(()=>host.Content is EstimateView v&&
            (Unsafe(v)||Published(v,2)&&v.CanTransferDocument),"final C authoritative owner");
        var c=(EstimateView)host.Content;
        var floor=c.ScopedCursor;
        Need(!Unsafe(c)&&Published(c,2)&&c.ScopedNonce==nonce&&floor is not null&&
            floor.IsSameCompletedCheckpoint(native.Cursor)&&c.MatchesDocumentMetadata(native.Metadata[2])&&
            F(c,"_estimate") is EstimateDocument dto&&SameDestination(dto,native.Destination),
            "final C native owner/header/row DTO differs");
        var current=(EstimateDocument)F(c,"_estimate")!;
        var labels=EstimateView.FormatEstimateMoneyLabels(native.Destination,false);
        string Title()=>((TextBlock)c.FindName("TitleText")).Text;
        string Total()=>((TextBlock)c.FindName("TotalText")).Text;
        string Materials()=>((TextBlock)c.FindName("MaterialsText")).Text;
        string Vat()=>((TextBlock)c.FindName("VatText")).Text;
        Need(Title()==EstimateVisualPolicy.HeaderText(current.Title,current.AnnexDisplayTitle,current.ObjectName,current.KindTitle,current.Company).Title&&
            Total()==labels.Total&&Materials()==labels.Materials&&Vat()==labels.Vat&&c.CacheRowWeight>=Documents[2].Positions,
            "final C displayed header/totals/rows differ");
        var source=((DataGrid)c.FindName("EstimateGrid")).ItemsSource;
        var rows=((DataGrid)c.FindName("EstimateGrid")).Items.OfType<EditableEstimateRow>().ToArray();
        var revision=c.ServerRevision;
        Need(source is not null&&rows.Length>0,"final C lacks actual bound rows");
        Program.PumpUntil(()=>superseded.All(x=>x.View.CanReleaseCachedView),"both superseded initial openings naturally settle");
        foreach(var entry in superseded)
        {
            Need(entry.Token.IsCancellationRequested&&!entry.View.IsLoaded&&!Unsafe(entry.View)&&
                string.IsNullOrEmpty(entry.View.ServerRevision)&&F(entry.View,"_estimate") is null&&
                F(entry.View,"_initialEstimateOpening") is null,
                "superseded initial opening published or not cancelled: "+Documents[entry.Index].Id);
            Console.WriteLine($"NATURAL_OPENING_CANCELLED doc={Documents[entry.Index].Id} token_cancelled=true detached=true published_revision_empty=true");
        }
        Need(Mounted(c,2)&&c.CanTransferDocument&&!Unsafe(c)&&ReferenceEquals(F(c,"_estimate"),current)&&
            c.ServerRevision==revision&&ReferenceEquals(c.ScopedCursor,floor)&&ReferenceEquals(((DataGrid)c.FindName("EstimateGrid")).ItemsSource,source)&&
            ((DataGrid)c.FindName("EstimateGrid")).Items.OfType<EditableEstimateRow>().SequenceEqual(rows,ReferenceEqualityComparer.Instance)&&
            Total()==labels.Total&&Materials()==labels.Materials&&Vat()==labels.Vat,
            "late superseded opening replaced final C source/header/totals/selection");
        FinalNative();
        Console.WriteLine($"NATURAL_OPENING_SUPERSESSION PASS: real tree A27->B38->C24; two naturally in-flight initial reads cancelled/unpublished, exact final native rows/header/totals/cursor, journal0; status=<{status.Text}>. Not held-SQL, physical latency or retention-byte evidence.");
        return 0;
    }
}
