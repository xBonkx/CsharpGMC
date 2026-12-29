using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class TrashListMarkerProjectionTests
{
    [Fact]
    public void OneNativeKeyScanPreservesFourExistenceTestsAndOriginalLengthRules()
    {
        var sql=SqlServerTrash.ScopedTrashMarkerFlagsSql;
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(sql,@"OPENJSON\(checked_data\.payload\)").Cast<System.Text.RegularExpressions.Match>());
        Assert.Contains("FROM OPENJSON(checked_data.payload) marker",sql);
        Assert.DoesNotContain("JSON_VALUE",sql); // scalar extraction loses duplicate/null/structured marker presence
        Assert.DoesNotContain("marker.value",sql);
        foreach(var (marker,alias) in new[]{
            ("empty_legal_dop","paired_dop"),
            (TrashRestoreSafety.ProcurementKpMarker,"procurement_kp"),
            (TrashRestoreSafety.LegacyAreaKpMarker,"legacy_area_kp")})
        {
            Assert.Contains($"MAX(CASE WHEN marker.[key] COLLATE Latin1_General_100_CI_AS=N'{marker}'",sql);
            Assert.Contains($"AND DATALENGTH(marker.[key])=DATALENGTH(N'{marker}') THEN 1 ELSE 0 END) AS {alias}",sql);
        }
        Assert.Contains($"MAX(CASE WHEN marker.[key] COLLATE Latin1_General_100_CI_AS=N'{SqlServerTrash.EmptyObjectMarker}' THEN 1 ELSE 0 END) AS protected_object",sql);
        Assert.DoesNotContain($"DATALENGTH(N'{SqlServerTrash.EmptyObjectMarker}')",sql);
    }

    [Fact]
    public void ScopedListKeepsKindGuardsOrdinalsAndAllRestoreCapabilityChecks()
    {
        string? path=null;
        for(var dir=new DirectoryInfo(AppContext.BaseDirectory);dir is not null;dir=dir.Parent)
        {
            var candidate=Path.Combine(dir.FullName,"src","GmcSmeta.Core","Db","SqlServerTrashRestore.cs");
            if(File.Exists(candidate)){path=candidate;break;}
        }
        Assert.NotNull(path);
        var source=File.ReadAllText(path!);
        var list=source.Split("private static IReadOnlyList<TrashEntry> List(",2)[1]
            .Split("public static RestoredItem Restore(",2)[0];
        Assert.Contains("kind=N'contract' AND marker_flags.paired_dop=1",list);
        Assert.Contains("kind=N'contract' AND marker_flags.procurement_kp=1",list);
        Assert.Contains("kind=N'contract' AND marker_flags.legacy_area_kp=1",list);
        Assert.Contains("kind=N'object' AND marker_flags.protected_object=1",list);
        Assert.Contains("CASE WHEN ISJSON(data)=1 THEN data ELSE N'{}' END",list);
        Assert.Contains("ScopedTrashMarkerFlagsSql",list);
        Assert.Contains("stage.parent_id>0 AND (@full=0 OR stage.parent_id=@full)",list);
        Assert.Contains("JSON_VALUE(checked_data.payload,'$.contracts[0].smr_mode')=N'sum'",list);
        Assert.Contains("JSON_VALUE(checked_data.payload,'$.",list);
        Assert.Contains("ORDER BY deleted_at DESC, id DESC",list);
        Assert.Contains("IsPairedEmptyDop = scoped && SqlFlag.Read(r, 8)",list);
        Assert.Contains("StageForgetCandidate = scoped && SqlFlag.Read(r, 9)",list);
        Assert.Contains("IsEmptyRestSnapshot = scoped && SqlFlag.Read(r, 10)",list);
        Assert.Contains("IsProcurementKpSnapshot = scoped && SqlFlag.Read(r, 11)",list);
        Assert.Contains("IsLegacyAreaKpSnapshot = scoped && SqlFlag.Read(r, 12)",list);
        Assert.Contains("IsProtectedEmptyFolder = scoped && SqlFlag.Read(r, 13)",list);
        Assert.Contains("RequireLifecyclePair(conn,tx,false",list);
        Assert.Contains("SqlEmptyDopTrashCommand.RequirePairAvailable",list);
        Assert.Contains("RequireLegacyAreaPairAvailable",list);
        Assert.Contains("RequireProcurementPairAvailable",list);
    }
}