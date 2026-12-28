using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryPopulatedAreaOriginProbeTests
{
    [Fact]
    public void CorrelatedProbePreservesAllJsonAndOwnerPredicatesAndLegacyGlobalProbe()
    {
        const string suffix=" CROSS APPLY OPENJSON(CASE WHEN ISJSON(d.extra_json)=1 THEN d.extra_json ELSE N'{}' END) j"+
            " JOIN (SELECT id FROM @systems) m ON m.id=TRY_CONVERT(bigint,j.value) WHERE j.[key]=N'm2_sys'";
        const string global="SELECT 1 FROM dbo.positions d LEFT JOIN dbo.systems sy ON sy.id=d.system_id"+suffix;
        Assert.Equal(global+" AND NOT EXISTS(SELECT 1 FROM @positions own WHERE own.id=d.id AND sy.contract_id=@target)",
            SqlKpCopyUndoSql.AreaOriginProbe("SELECT id FROM @systems",allowedOwnSql:"SELECT 1 FROM @positions own WHERE own.id=d.id AND sy.contract_id=@target"));
        AuthenticatedOrdinaryProbe();
        void AuthenticatedOrdinaryProbe()
        {
            var correlated=SqlKpCopyUndoSql.OrdinaryPopulatedAreaOriginProbe();
            Assert.Equal("SELECT 1 FROM dbo.positions d"+suffix+
                " AND NOT EXISTS(SELECT 1 FROM @positions own JOIN dbo.systems sy ON sy.id=d.system_id AND sy.contract_id=@target WHERE own.id=d.id)",correlated);
            Assert.DoesNotContain("LEFT JOIN",correlated);
        }
        // Terminal retired/ordinary callers without allowed-own stay byte-exact.
        Assert.Equal(global,SqlKpCopyUndoSql.AreaOriginProbe("SELECT id FROM @systems"));
        Assert.Contains("sy.contract_id=@doc",SqlKpCopyUndoSql.AreaOriginProbe("SELECT id FROM @systems","@doc",
            "SELECT 1 FROM @expectedPositions own WHERE own.id=d.id AND own.system_id=d.system_id"));
    }

    [Theory]
    [InlineData(true,1L,100L,true,false)]
    [InlineData(true,1L,101L,true,true)]
    [InlineData(true,1L,null,true,true)]
    [InlineData(true,null,null,true,true)]
    [InlineData(true,99L,null,true,true)]
    [InlineData(false,1L,100L,true,true)]
    [InlineData(false,1L,101L,true,true)]
    [InlineData(false,null,null,true,true)]
    [InlineData(true,1L,101L,false,false)]
    [InlineData(false,null,null,false,false)]
    public void AllowedOwnCorrelationRequiresExactUniqueNativeOwner(bool own,long? system,long? owner,bool originMatches,bool rejected)
    {
        const long target=100;
        // Unique native systems.id is already proved by the admitted route.
        // Only system 1 exists; NULL and nonexistent system IDs yield the
        // old left-join NULL owner, never an allowed own position.
        (long Id,long? Owner)[] native=[(1,owner)];
        long? outerOwner=native.Where(s=>system.HasValue&&s.Id==system.Value).Select(s=>s.Owner).SingleOrDefault();
        bool oldAllowed=own&&outerOwner.HasValue&&outerOwner.Value==target;
        bool newAllowed=own&&native.Any(s=>system.HasValue&&s.Id==system.Value&&s.Owner.HasValue&&s.Owner.Value==target);
        Assert.Equal(oldAllowed,newAllowed);
        Assert.Equal(rejected,originMatches&&!oldAllowed);
        Assert.Equal(rejected,originMatches&&!newAllowed);
    }

    [Fact]
    public void OnlyExactOrdinaryCaptureAfterUniqueKeyProofCanUseCorrelation()
    {
        var command=Source("SqlServerWorkspace.EmptyKpTrash.cs");
        var capture=Between(command,"private static (Original Original, Dictionary<string, object?> Dump) Capture(","// A permitted native cascade");
        Ordered(capture,"RequirePopulatedActivationPrerequisites(conn,tx,token)","CapturePopulatedKpPayload(","RequireTreeEdges(conn,tx,document,tree.Systems,tree.Positions,removed:false,token,",
            "ordinaryPopulatedAreaCorrelation:UseOrdinaryPopulatedScopeBatch(populated,procurement,legacyArea,procurementReduction)","EmptyKpPayloadDigest(dump)");
        var activation=Between(command,"internal static void RequirePopulatedActivationPrerequisites(","internal static void RequireRestorableNativeColumns(");
        Assert.Contains("SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,token)",activation);
        var tree=Source("SqlKpCopyCommand.OwnUndo.cs");
        Assert.Contains("\"systems|id\"",tree);
        Assert.Contains("i.is_unique=1 AND NOT EXISTS(SELECT 1 FROM sys.index_columns other",tree);
        Assert.Contains("other.key_ordinal>1",tree);
        var edges=Between(tree,"internal static void RequireTreeEdges(","private const string DeleteMappedPositions");
        Ordered(edges,"if(ordinaryPopulatedAreaCorrelation && (removed || procurement is not null || systems.Length==0 ||",
            "BindTargets(conn,tx,document,systems,positions,DependencySql(removed,preview,procurement is not null))","cmd.ExecuteNonQuery();",
            "RequireSemanticDeletionEdges(conn,tx,document,positions,systems,allowOwnedAreaOrigins:!removed,",
            "ordinaryPopulatedAreaCorrelation:ordinaryPopulatedAreaCorrelation);");
        var semantic=Between(Source("SqlServerSystemCopy.UndoProof.cs"),"internal static void RequireSemanticDeletionEdges(","internal static string SystemDependencySql(");
        Ordered(semantic,"if(ordinaryPopulatedAreaCorrelation && (!allowOwnedAreaOrigins || requireSchema || verifyRetiredPositions || systems.Count==0 ||",
            "var areaProbe=ordinaryPopulatedAreaCorrelation ? OrdinaryPopulatedAreaOriginProbe() :","AreaOriginProbe(\"SELECT id FROM @systems\",allowedOwnSql:allowOwnedAreaOrigins ?",
            "IncomingExtraReferencesQuery(\"SELECT id FROM @positions\")","SqlReadCancellation.ExecuteReader(cmd,token)","SqlActExtraCommand.RequireNoIncomingExtraReferences(");
    }

    private static string Between(string text,string from,string to)
    {
        int start=text.IndexOf(from,StringComparison.Ordinal),end=text.IndexOf(to,start,StringComparison.Ordinal);
        Assert.True(start>=0&&end>start);return text[start..end];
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
    private static string Source(string name)
    {
        var path=Path.Combine("src","GmcSmeta.Core","Db",name);
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,path));
    }
}
