using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Separately authorized installation in an existing schema32 database.
/// No fixture provenance, schema-version migration, business DML, retry or implicit repair.</summary>
internal static class SqlRuntimeInstaller
{
    internal const string LegalIndexDdl = """
        IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.agreements') AND name=N'IX_s1_subject_agreement_owner')
            CREATE INDEX IX_s1_subject_agreement_owner ON dbo.agreements(object_id,archived,id);
        IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts') AND name=N'IX_s1_subject_member')
            CREATE INDEX IX_s1_subject_member ON dbo.contracts(agreement_id,id);
        IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts') AND name=N'IX_s1_subject_object_docs')
            CREATE INDEX IX_s1_subject_object_docs ON dbo.contracts(object_id,kind,id);
        IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts') AND name=N'IX_s1_subject_base')
            CREATE INDEX IX_s1_subject_base ON dbo.contracts(base_contract_id,id);
        IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts') AND name=N'IX_s1_subject_stage')
            CREATE INDEX IX_s1_subject_stage ON dbo.contracts(stage_of,id);
        IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.acts') AND name=N'IX_s1_subject_acts')
            CREATE INDEX IX_s1_subject_acts ON dbo.acts(contract_id,signed,id);
        IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.agreement_migration_links') AND name=N'IX_s1_subject_migration')
            CREATE INDEX IX_s1_subject_migration ON dbo.agreement_migration_links(agreement_id,document_id);
        """;

    internal sealed record Result(string Deployment, Guid Epoch, int Guards, int Adapters,int ContractVersion);
    internal static readonly string[] AddedTables = ["gmc_write_protocol", "gmc_write_guard_manifest",
        "gmc_write_adapters", "gmc_write_operations", "gmc_write_runtime"];

    internal static void RequirePristine(SqlConnection conn, SqlTransaction? tx = null)
    {
        using var command = new SqlCommand("""
            SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo')
                AND (name LIKE N'gmc[_]write[_]%' OR name LIKE N'gmc[_]v2[_]guard[_]%'))
              AND NOT EXISTS(SELECT 1 FROM sys.change_tracking_tables)
              AND NOT EXISTS(SELECT 1 FROM sys.tables WHERE is_ms_shipped=0 AND schema_id<>SCHEMA_ID(N'dbo'))
              AND NOT EXISTS(SELECT 1 FROM sys.triggers WHERE is_ms_shipped=0 AND is_disabled=0)
              THEN 1 ELSE 0 END;
            """, conn, tx);
        if (!Equals(command.ExecuteScalar(), 1))
            throw new InvalidOperationException("Existing protocol/CT/trigger footprint; no implicit repair or retry.");
    }

    internal static void RequireIdle(SqlConnection conn, SqlTransaction? tx = null)
    {
        using var command = new SqlCommand("""
            IF EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE is_user_process=1 AND session_id<>@@SPID
              AND database_id=DB_ID()) THROW 51006,'Close other clients of the selected database first',1;
            """, conn, tx);
        command.ExecuteNonQuery();
    }

    // Called after verified backup, before the atomic protocol transaction.
    // ALTER DATABASE options have their own SQL transaction boundaries.
    internal static void PrepareOptions(SqlConnection conn, SqlRuntimeInstallTarget target)
    {
        target.RequireIdentity(conn); RequirePristine(conn); RequireIdle(conn);
        using var command = new SqlCommand("IF NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() " +
            "AND snapshot_isolation_state=1) ALTER DATABASE " + Id(target.Database) + " SET ALLOW_SNAPSHOT_ISOLATION ON; " +
            "IF NOT EXISTS(SELECT 1 FROM sys.change_tracking_databases WHERE database_id=DB_ID()) ALTER DATABASE " +
            Id(target.Database) + " SET CHANGE_TRACKING=ON(CHANGE_RETENTION=7 DAYS,AUTO_CLEANUP=ON);", conn)
            { CommandTimeout = 30 };
        command.ExecuteNonQuery();
    }

    // Transaction and COMMIT belong to the admin CLI, so it can compare original
    // business values before allowing installation to become visible.
    internal static Result Install(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, bool prepareLegacyStorage = false,int contractVersion=SqlRuntimeSecurity.LegacyContractVersion)
    {
        if (!SqlRuntimeSecurity.SupportedContractVersion(contractVersion) || tx.IsolationLevel != IsolationLevel.ReadCommitted || !ReferenceEquals(tx.Connection, conn) ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty)
            throw new InvalidOperationException("Exact deployment and epoch required.");
        target.RequireIdentity(conn, tx); RequireIdle(conn, tx); RequirePristine(conn, tx);
        SqlWriteScopeLocks.Acquire(conn, tx,
            new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), 0);
        var tables = new List<(int Id, string Name)>();
        using (var command = new SqlCommand("SELECT TOP(513) object_id,name FROM sys.tables " +
            "WHERE is_ms_shipped=0 AND schema_id=SCHEMA_ID(N'dbo') ORDER BY object_id;", conn, tx))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) tables.Add((reader.GetInt32(0), reader.GetString(1)));
        if (tables.Count is < 2 or > 512) throw new InvalidOperationException("Unexpected protected table set.");
        // Quiesce even old clients that do not participate in the protocol lock.
        foreach (var table in tables)
            Execute("SELECT TOP(1) 1 FROM dbo." + Id(table.Name) + " WITH(TABLOCKX,HOLDLOCK);", conn, tx);
        var review = SqlWriteSchemaReview.CaptureRuntimeInstallation(conn, tx, target);
        if (prepareLegacyStorage)
        {
            SqlRuntimeSchemaPreparation.Apply(conn,tx,review);
            review = SqlWriteSchemaReview.CaptureRuntimeInstallation(conn,tx,target);
        }
        SqlWriteSchemaReview.RequireRuntimeInstallShape(review, runtimeOptionsReady: true);
        SqlCatalogPurchaseIndexes.Ensure(conn, tx);
        SqlGeneratedSystemRanges.Ensure(conn,tx);
        SqlDocumentLifecycleRanges.Ensure(conn,tx);
        var catalogRenameReady=SqlCatalogRenameCommand.EnsureRequiredRanges(conn,tx);
        var catalogMergeReady=catalogRenameReady && SqlCatalogUnusedMergeCommand.ReviewedMasterShape(conn,tx);
        var catalogHistoryMergeReady=catalogMergeReady && SqlCatalogUnusedMergeCommand.ReviewedHistoryShape(conn,tx);
        var companyContactReady=SqlCompanyContactCommand.ReviewedShape(conn,tx);
        var companyCreateReady=companyContactReady && SqlCompanyCreateCommand.EnsureRequiredRanges(conn,tx,contactShapeProven:true);
        var companyDeleteReady=companyContactReady && SqlCompanyDeleteCommand.EnsureRequiredRanges(conn,tx,contactShapeProven:true);
        // Same exact owner indexes already prepared by deletion in this transaction.
        var companyMetadataReady=companyDeleteReady && SqlCompanyCreateCommand.ReviewedColumns(conn,tx,contactShapeProven:true);
        SqlEmptyKpFolderIndex.Ensure(conn, tx);
        if(contractVersion==SqlRuntimeSecurity.GuidContractVersion)
            SqlLetterOwnerRanges.Ensure(conn,tx,requireNativeOwnerShape:true);
        else SqlLetterOwnerRanges.Ensure(conn,tx,requireNativeOwnerShape:false);
        Execute(LegalIndexDdl, conn, tx);
        var catalogLeafMergeReady=catalogMergeReady && SqlCatalogLeafMergeCommand.ReviewedActRange(conn,tx);

        Execute(SqlWriteProtocolSchema.JournalDdl + SqlWriteGeneratedIds.FixtureColumnDdl +
            "ALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING WITH(TRACK_COLUMNS_UPDATED=OFF);", conn, tx);
        Execute(SqlWriteProtocolSchema.MetadataDdl, conn, tx);
        using (var command = new SqlCommand("""
            INSERT dbo.gmc_write_protocol SELECT 1,2,@epoch,object_id,begin_version
              FROM sys.change_tracking_tables WHERE object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U');
            IF @@ROWCOUNT<>1 THROW 51006,'Missing exact journal generation',1;
            """, conn, tx))
        {
            command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            command.ExecuteNonQuery();
        }
        var kinds = (contractVersion==SqlRuntimeSecurity.GuidContractVersion?
            SqlWriteProtocolAdmission.RuntimeInstallKinds.Append(SqlServerLetters.DraftCommand.FixtureKind):
            SqlWriteProtocolAdmission.RuntimeInstallKinds)
            .Where(kind=>kind!=SqlCatalogRenameCommand.FixtureKind || catalogRenameReady)
            .Where(kind=>kind!=SqlCatalogUnusedMergeCommand.FixtureKind || catalogMergeReady)
            .Where(kind=>kind!=SqlCatalogUnusedMergeCommand.HistoryKind || catalogHistoryMergeReady)
            .Where(kind=>kind!=SqlCatalogLeafMergeCommand.FixtureKind || catalogLeafMergeReady)
            .Where(kind=>kind!=SqlCatalogDeleteCommand.FixtureKind || catalogHistoryMergeReady)
            .Where(kind=>kind!=SqlCompanyContactCommand.FixtureKind || companyContactReady)
            .Where(kind=>kind!=SqlCompanyCreateCommand.FixtureKind || companyCreateReady)
            .Where(kind=>kind!=SqlCompanyDeleteCommand.FixtureKind || companyDeleteReady)
            .Where(kind=>kind!=SqlCompanyMetadataCommand.FixtureKind || companyMetadataReady).ToArray();
        foreach (var kind in kinds)
        {
            using var command = new SqlCommand("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,1);", conn, tx);
            command.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = kind;
            command.ExecuteNonQuery();
        }
        using (var command = new SqlCommand("SELECT OBJECT_ID(N'dbo.gmc_write_operations',N'U');", conn, tx))
            tables.Add(((int)command.ExecuteScalar()!, "gmc_write_operations"));
        foreach (var table in tables)
        {
            Execute(table.Name == "gmc_write_operations" ? SqlWriteProtocolSchema.JournalGuardDdl(table.Id) :
                SqlWriteProtocolSchema.GuardDdl(table.Name, table.Id), conn, tx);
            using var command = new SqlCommand("""
                INSERT dbo.gmc_write_guard_manifest SELECT @table,OBJECT_ID(@trigger),
                  HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(OBJECT_ID(@trigger))));
                """, conn, tx);
            command.Parameters.Add("@table", SqlDbType.Int).Value = table.Id;
            command.Parameters.Add("@trigger", SqlDbType.NVarChar, 128).Value = "dbo." + SqlWriteProtocolSchema.TriggerName(table.Id);
            command.ExecuteNonQuery();
        }
        using (var command = new SqlCommand(SqlRuntimeSecurity.DeploymentSqlFor(contractVersion), conn, tx))
        {
            command.Parameters.Add("@deployment", SqlDbType.NVarChar, 32).Value = deployment;
            command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            command.ExecuteNonQuery();
        }
        using (var command = new SqlCommand { Connection = conn, Transaction = tx })
        {
            command.CommandText = "SELECT CASE WHEN " + SqlWriteProtocolSchema.ActiveTrackingPredicate + " AND (" +
                SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate + ") AND (" +
                SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command,contractVersion==SqlRuntimeSecurity.GuidContractVersion) + ") AND ("+
                SqlRuntimeSecurity.IdentityPredicateFor(contractVersion)+") AND ("+SqlRuntimeSecurity.ActiveDeploymentPredicate+") "+
                "AND (SELECT COUNT(*) FROM dbo.gmc_write_guard_manifest)=@count THEN 1 ELSE 0 END;";
            command.Parameters.Add("@nonce",SqlDbType.NVarChar,32).Value=deployment;
            command.Parameters.Add("@count", SqlDbType.Int).Value = tables.Count;
            if (!Equals(command.ExecuteScalar(), 1)) throw new InvalidOperationException("Installed protection/manifest verification failed.");
        }
        return new(deployment, epoch, tables.Count, kinds.Length,contractVersion);
    }

    private static string Id(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    private static void Execute(string sql, SqlConnection conn, SqlTransaction tx)
    {
        using var command = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
        command.ExecuteNonQuery();
    }
}
