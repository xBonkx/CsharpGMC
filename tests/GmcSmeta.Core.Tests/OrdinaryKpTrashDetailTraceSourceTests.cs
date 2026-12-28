namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryKpTrashDetailTraceSourceTests
{
    [Fact]
    public void DetailsAreOptInOnlyForOrdinaryCaptureAndEachExistingWriteCapture()
    {
        var trace=Source("StartupTrace.KpTrash.cs");
        Assert.Contains("ordinary && LiveInputEnabled ? new OrdinaryKpTrashDetailScope(forWrite) : null",trace);
        Assert.Contains("[ThreadStatic] private static byte _ordinaryKpTrashDetail;",trace);
        Assert.Contains("_ordinaryKpTrashDetail == 0 ? null : LiveMeasure(",trace);
        Assert.Contains("previous = _ordinaryKpTrashDetail",trace);
        Assert.Contains("if (disposed) return;",trace);
        Assert.Contains("_ordinaryKpTrashDetail = previous;",trace);
        Assert.DoesNotContain("SqlCommand",trace);
        Assert.DoesNotContain("await ",trace);
        var command=Source("Db/SqlServerWorkspace.EmptyKpTrash.cs");
        var offered=Between(command,"internal static Task<Original> CaptureOfferedAsync","private static (Original Original");
        Ordered(offered,"CaptureOwnedProjectionCheckpoint(","if (!enabled.Contains(legacyArea ?",
            "TraceOrdinaryKpTrashDetails(populated && !procurement && !legacyArea,forWrite:false)",
            "return Capture(conn,tx,checkpoint.Cursor,document,owner,forWrite:false,ct,populated,procurement,legacyArea).Original;");
        var write=Between(command,"internal SqlWriteReceipt ApplyAndRecord(","private void RequireMoved(");
        Ordered(write,"RequireRestoreAdapter(conn, tx);","original.IsPopulated && !original.HasProcurement && !original.HasLegacyArea",
            "using var beforeDetails=StartupTrace.TraceOrdinaryKpTrashDetails(ordinaryDetail,forWrite:true);",
            "var before = Capture(","beforeDetails?.Dispose();","RequireUnchanged(before.Original)","KeepCapturedKpPayload(",
            "using var recaptureDetails=StartupTrace.TraceOrdinaryKpTrashDetails(ordinaryDetail,forWrite:true);",
            "RequireUnchanged(Capture(","recaptureDetails?.Dispose();","RemoveOwnedProcurement(","var reduced=Capture(",
            "RemoveOwnedTree(","SqlWriteReceiptStore.Record(","RequireMoved(","RecheckEmptyKpRestoreDependencies(","RequireRestoreAdapter(conn, tx);");
        // No trace scope in protected reduced recapture or other workflows.
        Assert.Equal(2,write.Split("TraceOrdinaryKpTrashDetails(",StringSplitOptions.None).Length-1);
        Assert.Equal(3,command.Split("TraceOrdinaryKpTrashDetails(",StringSplitOptions.None).Length-1);
    }

    [Fact]
    public void TimingsWrapExistingOrderedProofsWithoutAnotherReadOrWriter()
    {
        var trash=Source("Db/SqlServerTrash.cs");
        var payload=Between(trash,"private static Dictionary<string, object?> BuildContractDump(","public static DateTime ExpiresAt");
        Ordered(payload,"MeasureOrdinaryKpTrashDetail(\"payload_deletion_scope\")","RequireDeletionScope(",
            "MeasureOrdinaryKpTrashDetail(\"payload_dump_tables\")","DumpContracts(conn, tx, new List<long> { contractId })",
            "MeasureOrdinaryKpTrashDetail(\"payload_validate_snapshot\")","JsonSerializer.SerializeToElement(dump, JsonOptions)",
            "TrashRestoreSafety.ValidatePopulatedKpCapture(","validationTiming?.Dispose();",
            "MeasureOrdinaryKpTrashDetail(\"payload_remap_metadata\")","RequireRestorableKpPositionMetadata(snapshot)",
            "MeasureOrdinaryKpTrashDetail(\"payload_source_links\")","ValidateCurrentKpSourceLinks(conn, tx, snapshot, restoring: false)",
            "MeasureOrdinaryKpTrashDetail(\"payload_external_dependencies\")","RequireNoExternalDependencies(conn, tx, snapshot)");
        EachOnce(payload,"RequireDeletionScope(","DumpContracts(","RequireRestorableKpPositionMetadata(","ValidateCurrentKpSourceLinks(","RequireNoExternalDependencies(");
        var dump=Between(trash,"private static Dictionary<string, object?> DumpContracts(","private static (long Id, string Payload) Store(");
        Ordered(dump,"MeasureOrdinaryKpTrashDetail(\"payload_dump_tree\")","DumpRows(conn, tx, \"contracts\", contractIds, \"id\")",
            "DumpRows(conn, tx, \"systems\", contractIds, \"contract_id\")","DumpRows(conn, tx, \"positions\", systemIds, \"system_id\")",
            "treeTiming?.Dispose();","MeasureOrdinaryKpTrashDetail(\"payload_dump_dependents\")","DumpRows(conn, tx, \"procurement\"",
            "DumpRows(conn, tx, \"movements\"","DumpRows(conn, tx, \"acts\"","DumpRows(conn, tx, \"act_lines\"","DumpRows(conn, tx, \"shipment_lines\"",
            "DumpRows(conn, tx, \"smr_costs\"","DumpRows(conn, tx, \"attachments\"","DumpRows(conn, tx, \"spec_revisions\"",
            "DumpRows(conn, tx, \"contracts\", contractIds, \"base_contract_id\")","CaptureKpSourceLinks(conn, tx, contractIds, dump)","DumpRows(conn, tx, \"price_history\"");
        Assert.Equal(13,dump.Split("DumpRows(",StringSplitOptions.None).Length-1);
        var pop=Between(Source("Db/SqlServerTrash.EmptyKp.cs"),"internal static Dictionary<string, object?> CapturePopulatedKpPayload(","internal static RetiredTrashRows RequirePopulatedKpPayload(");
        Ordered(pop,"BuildContractDump(","MeasureOrdinaryKpTrashDetail(\"payload_retired_shape\")","RequirePopulatedKpPayload(","shapeTiming?.Dispose();",
            "MeasureOrdinaryKpTrashDetail(\"payload_schema_columns\")","RequireOrdinaryForgetColumns(");
        EachOnce(pop,"BuildContractDump(","RequirePopulatedKpPayload(","RequireOrdinaryForgetColumns(");
        var edges=Between(Source("Db/SqlKpCopyCommand.OwnUndo.cs"),"internal static void RequireTreeEdges(","private const string DeleteMappedPositions");
        Ordered(edges,"BindTargets(conn,tx,document,systems,positions,DependencySql(removed,preview,procurement is not null))",
            "SqlReadCancellation.Register(cmd,token)","MeasureOrdinaryKpTrashDetail(\"tree_physical_edges\")","cmd.ExecuteNonQuery();","catch (SqlException ex) when (procurement is not null && ex.Number==51007)",
            "physicalTiming?.Dispose();","MeasureOrdinaryKpTrashDetail(\"tree_semantic_edges\")","RequireSemanticDeletionEdges(conn,tx,document,positions,systems,allowOwnedAreaOrigins:!removed,",
            "requireSchema:false,token:token,snapshotPreview:preview,ordinaryPopulatedAreaCorrelation:ordinaryPopulatedAreaCorrelation);");
        EachOnce(edges,"BindTargets(","cmd.ExecuteNonQuery();","RequireSemanticDeletionEdges(");
    }

    private static void EachOnce(string text,params string[] fragments)
    {
        foreach(var fragment in fragments)Assert.Single(text.Split(fragment,StringSplitOptions.None).Skip(1));
    }
    private static void Ordered(string text,params string[] fragments)
    {
        int previous=-1;
        foreach(var fragment in fragments)
        {
            int current=text.IndexOf(fragment,previous+1,StringComparison.Ordinal);
            Assert.True(current>previous,fragment);previous=current;
        }
    }
    private static string Between(string text,string from,string to)
    {
        int start=text.IndexOf(from,StringComparison.Ordinal),end=text.IndexOf(to,start,StringComparison.Ordinal);
        Assert.True(start>=0&&end>start);return text[start..end];
    }
    private static string Source(string name)
    {
        var path=Path.Combine("src","GmcSmeta.Core",name);
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,path));
    }
}
