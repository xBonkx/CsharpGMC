using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePaletteParentJoinTests
{
    [Fact]
    public void PairedJsonParentJoinChangesOnlyTheTwoIndependentlyReviewedFragments()
    {
        string baseline=SqlPlainPositionRead.EstimatePaletteSql(SqlPlainPositionRead.EstimatePaletteJsonSource);
        string joined=SqlPlainPositionRead.EstimatePaletteJsonSql(parentKeyProved:true);
        Assert.Equal(baseline,SqlPlainPositionRead.EstimatePaletteJsonSql(parentKeyProved:false));
        const string join="JOIN dbo.positions p ON p.system_id=sy.id AND p.id=requested.position_id";
        const string newJoin="\nLEFT JOIN dbo.positions paletteParent ON paletteParent.id=p.parent_id AND paletteParent.system_id=p.system_id AND paletteParent.parent_id IS NULL AND ISNULL(paletteParent.out_of_kp,0)=0";
        const string replacement="AND (p.parent_id IS NULL OR paletteParent.id IS NOT NULL)";
        const string start="AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions np";
        const string finish="AND np.parent_id IS NULL AND ISNULL(np.out_of_kp,0)=0))";
        int first=baseline.IndexOf(start,StringComparison.Ordinal),last=baseline.IndexOf(finish,StringComparison.Ordinal);
        Assert.True(first>=0&&last>first);
        string original=baseline[first..(last+finish.Length)];
        Assert.Equal("AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions np WHERE np.id=p.parent_id AND np.system_id=p.system_id AND np.parent_id IS NULL AND ISNULL(np.out_of_kp,0)=0))",
            Regex.Replace(original,@"\s+"," "));
        Assert.Equal(2,baseline.Split(join,StringSplitOptions.None).Length);
        Assert.Equal(2,baseline.Split(original,StringSplitOptions.None).Length);
        Assert.Equal(baseline.Replace(join,join+newJoin,StringComparison.Ordinal).Replace(original,replacement,StringComparison.Ordinal),joined);
        Assert.Equal(2,joined.Split(join+newJoin,StringSplitOptions.None).Length);
        Assert.Equal(2,joined.Split(replacement,StringSplitOptions.None).Length);
        Assert.Equal(baseline,joined.Replace(join+newJoin,join,StringComparison.Ordinal).Replace(replacement,original,StringComparison.Ordinal));
        // Baseline remains the exact original for all other scalar/VALUES readers.
        Assert.DoesNotContain("paletteParent",SqlPlainPositionRead.EstimatePaletteSql(SqlPlainPositionRead.EstimatePaletteValuesSource));
        Assert.DoesNotContain("paletteParent",SqlPlainPositionRead.EstimateScalarReceiptSql("cost_color"));
        Assert.DoesNotContain("paletteParent",SqlPlainPositionRead.CompanyMaterialNoteSql(SqlPlainPositionRead.EstimatePaletteJsonSource));
        Assert.Contains("CASE WHEN requested.mask=1 THEN p.note ELSE NULL END",joined);
        Assert.Contains("AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0",joined);
        Assert.Contains("AND (p.stage_src IS NULL OR (c.stage_of IS NOT NULL",joined);
        Assert.Contains("AND c.stage_of IS NULL AND p.stage_src IS NULL",joined);
        Assert.Contains("WHERE al.position_id=p.id AND a.contract_id<>c.id",joined);
        Assert.Contains(SqlWriteProtocolAdmission.Fixture32SchemaPredicate,joined);
        Assert.Contains("ORDER BY requested.ordinal;",joined);
        Assert.DoesNotContain("DISTINCT",joined);
        Assert.DoesNotContain("HOLDLOCK",joined);
    }

    private sealed class Transaction(DbConnection connection,IsolationLevel isolation=IsolationLevel.Snapshot) : DbTransaction
    {
        protected override DbConnection DbConnection=>connection;
        public override IsolationLevel IsolationLevel=>isolation;
        public override void Commit()=>throw new NotSupportedException();
        public override void Rollback()=>throw new NotSupportedException();
    }

    [Fact]
    public void ParentJoinIsOnlyForFullOrdinaryCompanySnapshotWithActualNativeKeyProbe()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);using var next=new Transaction(conn);
        using var other=new SqlConnection();using var weaker=new Transaction(conn,IsolationLevel.ReadCommitted);
        var epoch=Guid.NewGuid();var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var partial=new SqlWriteFeedCursor(epoch,19,4,43,21,20,Guid.NewGuid());
        var owner=new SqlSectionIdentity(27,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var full=Enumerable.Range(1,2698).Select(id=>(ContractId:27L,PositionId:(long)id)).ToArray();
        var proof=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        bool Use(SqlPlainPositionRead.CompanyRootExclusion? evidence,IReadOnlyList<(long,long)>? selection=null)=>
            SqlPlainPositionRead.CanReadEstimatePaletteParentJoin(conn,tx,epoch,selection??full,evidence);
        Assert.True(Use(proof));Assert.True(Use(proof,full[..1024]));Assert.False(Use(proof,full[..1023]));
        Assert.False(Use(null));Assert.False(Use(new(next,owner,cursor)));Assert.False(Use(new(tx,owner,partial)));
        Assert.False(Use(new(tx,owner with {CompanyId=null},cursor)));
        Assert.False(Use(new(tx,owner with {AgreementId=3},cursor)));
        Assert.False(Use(new(tx,owner with {BaseContractId=3},cursor)));
        Assert.False(Use(new(tx,owner with {StageOf=13},cursor)));
        Assert.False(Use(new(tx,owner with {Locked=true},cursor)));
        Assert.False(Use(new(tx,owner with {Schema32Fixture=false},cursor)));
        Assert.False(SqlPlainPositionRead.CanReadEstimatePaletteParentJoin(other,tx,epoch,full,proof));
        Assert.False(SqlPlainPositionRead.CanReadEstimatePaletteParentJoin(conn,weaker,epoch,full,new(weaker,owner,cursor)));
        Assert.False(SqlPlainPositionRead.CanReadEstimatePaletteParentJoin(conn,tx,Guid.NewGuid(),full,proof));
        var invalid=full.ToArray();invalid[^1]=(28,invalid[^1].PositionId);
        Assert.False(Use(proof,invalid));invalid[^1]=full[0];Assert.False(Use(proof,invalid));
        invalid[^1]=(27,0);Assert.False(Use(proof,invalid));

        // This is a separate actual native schema proof, not a consequence of
        // the cheap company witness or an assumed primary key name.
        string key=SqlPlainPositionRead.EstimatePaletteParentKeySql;
        Assert.Contains("OBJECT_ID(N'dbo.positions',N'U')",key);
        Assert.Contains("i.is_primary_key=1 AND i.is_unique=1",key);
        Assert.Contains("i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0",key);
        Assert.Contains("k.key_ordinal=1",key);
        Assert.Contains("k.is_included_column=0",key);
        Assert.Contains("c.name=N'id' AND c.is_nullable=0",key);
        Assert.Contains("extra.key_ordinal>1",key);
        Assert.Equal(SqlPlainPositionRead.EstimatePaletteSql(SqlPlainPositionRead.EstimatePaletteJsonSource),
            SqlPlainPositionRead.EstimatePaletteJsonSql(parentKeyProved:false));
    }

    [Fact]
    public void OptionalParentKeyFallbackRequiresKnownRecoverableErrorsAndLiveTransactionProof()
    {
        bool Recover(IReadOnlyCollection<(int Number,byte Severity)> errors,bool cancelled=false)=>
            SqlPlainPositionRead.RecoverableEstimatePaletteParentKeyErrors(errors,cancelled);
        Assert.True(Recover([(-2,(byte)11)])); // native optional metadata timeout
        Assert.True(Recover([(229,(byte)14)])); // permission denied on optional metadata
        Assert.True(Recover([(-2,(byte)11),(229,(byte)14)]));
        Assert.False(Recover([],false));
        Assert.False(Recover([(-2,(byte)11)],true));
        Assert.False(Recover([(229,(byte)14)],true));
        Assert.False(Recover([(-2,(byte)20)]));
        Assert.False(Recover([(229,(byte)21)]));
        Assert.False(Recover([(1205,(byte)13)])); // deadlock: transaction may be rolled back
        Assert.False(Recover([(207,(byte)16)])); // schema/column error is not optional visibility
        Assert.False(Recover([(233,(byte)20)])); // broken connection
        Assert.False(Recover([(-2,(byte)11),(1205,(byte)13)]));
        Assert.False(Recover([(229,(byte)14),(596,(byte)21)]));
        Assert.Equal("SELECT CONVERT(bit,CASE WHEN XACT_STATE()=1 AND @@TRANCOUNT>0 THEN 1 ELSE 0 END);",
            SqlPlainPositionRead.EstimatePaletteParentKeyTransactionStateSql);

        // Source route: successful metadata uses exactly one SELECT and
        // returns immediately. The guarded catch alone may run the second
        // statement on the same live Snapshot, and only positive native
        // transaction state allows the unchanged JSON fallback.
        string source=ProductionSource();
        int snapshotAt=source.IndexOf("private static bool CurrentEstimatePaletteParentSnapshot",StringComparison.Ordinal);
        int start=source.IndexOf("private static bool ReadEstimatePaletteParentKey",StringComparison.Ordinal);
        int finish=source.IndexOf("// Full-document caller only.",start,StringComparison.Ordinal);
        Assert.True(snapshotAt>=0&&start>snapshotAt&&finish>start);
        string snapshot=source[snapshotAt..start],probe=source[start..finish];
        Assert.Contains("conn.State==ConnectionState.Open",snapshot);
        Assert.Contains("ReferenceEquals(tx.Connection,conn)",snapshot);
        Assert.Contains("tx.IsolationLevel==IsolationLevel.Snapshot",snapshot);
        int handler=probe.IndexOf("catch(SqlException error)",StringComparison.Ordinal);
        Assert.True(handler>0);
        string success=probe[..handler],failure=probe[handler..];
        Assert.Contains("new SqlCommand(EstimatePaletteParentKeySql,conn,tx)",success);
        Assert.Contains("return SqlReadCancellation.Scalar(command,token) is long count && count==1;",success);
        Assert.DoesNotContain("EstimatePaletteParentKeyTransactionStateSql",success);
        Assert.Contains("RecoverableEstimatePaletteParentKeyErrors",failure);
        Assert.Contains("token.IsCancellationRequested",failure);
        Assert.Contains("CurrentEstimatePaletteParentSnapshot(conn,tx)",failure);
        Assert.Contains("new SqlCommand(EstimatePaletteParentKeyTransactionStateSql,conn,tx)",failure);
        Assert.Contains("if(SqlReadCancellation.Scalar(state,token) is not true||!CurrentEstimatePaletteParentSnapshot(conn,tx))",failure);
        Assert.True(failure.IndexOf("throw;",StringComparison.Ordinal)<failure.IndexOf("return false;",StringComparison.Ordinal));
        Assert.True(failure.LastIndexOf("token.ThrowIfCancellationRequested();",StringComparison.Ordinal)<failure.IndexOf("return false;",StringComparison.Ordinal));
        Assert.Single(Regex.Matches(probe,@"\bcatch\s*\(").Cast<Match>());
    }

    private static string ProductionSource([System.Runtime.CompilerServices.CallerFilePath] string test="") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!,"../../src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs")));

    [Fact]
    public void ParentExistenceAndUniqueLeftJoinHaveExactRelationalMembership()
    {
        // Unit-level relational equivalence only: exercise the exact local
        // eligibility/joins from the real SQL with SQLite's IFNULL syntax.
        // Native all/mixed packets, raw NULLs and actual SQL Server key/plan
        // were independently exercised in the read-only runtime differential.
        using var conn=new SqliteConnection("Data Source=:memory:");conn.Open();
        using(var setup=conn.CreateCommand())
        {
            setup.CommandText="""
                ATTACH DATABASE ':memory:' AS dbo;
                CREATE TABLE dbo.contracts(id INTEGER NOT NULL PRIMARY KEY, locked INTEGER NOT NULL,stage_of INTEGER);
                CREATE TABLE dbo.systems(id INTEGER NOT NULL PRIMARY KEY,contract_id INTEGER NOT NULL,stage_sys_src INTEGER);
                CREATE TABLE dbo.positions(id INTEGER NOT NULL PRIMARY KEY,system_id INTEGER NOT NULL,parent_id INTEGER,stage_src INTEGER,out_of_kp INTEGER);
                CREATE TABLE dbo.acts(id INTEGER NOT NULL PRIMARY KEY,contract_id INTEGER NOT NULL);
                CREATE TABLE dbo.act_lines(position_id INTEGER NOT NULL,act_id INTEGER NOT NULL);
                CREATE TABLE requested(contract_id INTEGER NOT NULL,position_id INTEGER NOT NULL,ordinal INTEGER NOT NULL PRIMARY KEY);
                INSERT INTO dbo.contracts VALUES(1,0,NULL),(2,0,NULL),(3,0,1),(4,1,NULL);
                INSERT INTO dbo.systems VALUES(10,1,NULL),(11,1,NULL),(20,2,NULL),(30,3,10),(40,4,NULL);
                INSERT INTO dbo.positions VALUES
                    (1,10,NULL,NULL,0), (2,10,1,NULL,0), (3,11,1,NULL,0), (4,10,999,NULL,0),
                    (5,10,2,NULL,0), (6,10,11,NULL,0), (7,10,1,NULL,1), (8,10,NULL,1,0),
                    (9,20,NULL,NULL,0), (10,10,12,NULL,0), (11,10,NULL,NULL,1), (12,10,NULL,NULL,NULL),
                    (13,10,NULL,NULL,0), (14,10,NULL,NULL,0), (15,30,NULL,1,0), (16,40,NULL,NULL,0);
                INSERT INTO dbo.acts VALUES(1,2),(2,1);
                INSERT INTO dbo.act_lines VALUES(13,1),(14,2);
                INSERT INTO requested VALUES
                    (1,1,0),(1,2,1),(1,3,2),(1,4,3),(1,5,4),(1,6,5),(1,7,6),(1,8,7),
                    (1,9,8),(1,10,9),(1,11,10),(1,12,11),(1,13,12),(1,14,13),
                    (3,15,14),(4,16,15),(1,999,16);
                """;
            setup.ExecuteNonQuery();
        }

        static string LocalSql(string sql)
        {
            const string join="JOIN dbo.positions p ON p.system_id=sy.id AND p.id=requested.position_id";
            const string nextJoin="JOIN dbo.contracts r";
            const string eligibilityBegin="AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0";
            const string stageGuard="AND c.stage_of IS NULL AND p.stage_src IS NULL";
            int j=sql.IndexOf(join,StringComparison.Ordinal),t=sql.IndexOf(nextJoin,StringComparison.Ordinal);
            int b=sql.IndexOf(eligibilityBegin,StringComparison.Ordinal),z=sql.IndexOf(stageGuard,StringComparison.Ordinal);
            Assert.True(j>=0&&t>j&&b>t&&z>b);
            return "SELECT requested.ordinal,p.id FROM requested JOIN dbo.contracts c ON c.id=requested.contract_id JOIN dbo.systems sy ON sy.contract_id=c.id "+
                sql[j..t].Replace("ISNULL(","IFNULL(",StringComparison.Ordinal)+" WHERE c.id=requested.contract_id "+
                sql[b..(z+stageGuard.Length)].Replace("ISNULL(","IFNULL(",StringComparison.Ordinal)+" ORDER BY requested.ordinal;";
        }
        List<(long Ordinal,long Id)> Read(string sql)
        {
            using var command=conn.CreateCommand();command.CommandText=LocalSql(sql);
            using var reader=command.ExecuteReader();var result=new List<(long,long)>();
            while(reader.Read())result.Add((reader.GetInt64(0),reader.GetInt64(1)));
            return result;
        }
        var original=Read(SqlPlainPositionRead.EstimatePaletteSql(SqlPlainPositionRead.EstimatePaletteJsonSource));
        var candidate=Read(SqlPlainPositionRead.EstimatePaletteJsonSql(parentKeyProved:true));
        Assert.Equal(new[]{(0L,1L),(1L,2L),(9L,10L),(11L,12L),(13L,14L)},original);
        Assert.Equal(original,candidate);
        // Includes exact nullable outside=0 parent and a local act; rejects
        // wrong-system/missing/nested/outside parent, outside row, foreign
        // owner/act, stage source/copy, locked doc and missing target.
    }
}
