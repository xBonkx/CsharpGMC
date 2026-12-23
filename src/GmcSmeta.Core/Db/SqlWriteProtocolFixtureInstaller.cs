using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Additive installation rehearsal for nonce-owned schema28 / synthetic schema32 fixtures.
/// The existing probe runner owns database options and creation of the tracked
/// journal. No migration of business tables, production admission or rollback.
/// Leaves every business adapter disabled. There is no enable API.
/// </summary>
internal static class SqlWriteProtocolFixtureInstaller
{
    internal static Guid InstallOwnedFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: false);

    internal static Guid InstallOwnedSchema32Fixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true);

    internal static Guid InstallOwnedSchema32ContractHeaderFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeContractHeader: true);

    internal static Guid InstallOwnedSchema32SystemCreateFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeContractHeader: true, includeSystemCreate: true);

    // Installs a disabled reviewed kind only in an explicitly selected owned fixture.
    internal static Guid InstallOwnedSchema32MaterialComponentUnitFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeContractHeader: true, includeSystemCreate: true, includeMaterialUnit: true);

    internal static Guid InstallOwnedSchema32MaterialSupplierCreateFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeContractHeader: true,
            includeSystemCreate: true, includeSupplierCreate: true);

    internal static Guid InstallOwnedSchema32ExcelCreateFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeContractHeader: true,
            includeSystemCreate: true, includeSupplierCreate: true, includeExcelCreate: true);

    internal static Guid InstallOwnedSchema32KpArchiveFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeKpArchive: true);

    internal static Guid InstallOwnedSchema32ObjectArchiveFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeObjectArchive: true);

    internal static Guid InstallOwnedSchema32FirstReceiptFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeFirstReceipt: true);

    internal static Guid InstallOwnedSchema32OrderIssueFixture(string connectionString, string nonce) =>
        InstallCore(connectionString, nonce, schema32: true, includeOrderIssue: true);

    private static Guid InstallCore(string connectionString, string nonce, bool schema32,
        bool includeContractHeader = false, bool includeSystemCreate = false, bool includeSupplierCreate = false, bool includeExcelCreate = false,
        bool includeKpArchive = false, bool includeObjectArchive = false, bool includeMaterialUnit = false,
        bool includeFirstReceipt = false, bool includeOrderIssue = false)
    {
        if (SqlRuntimeAdmission.Active)
            throw new InvalidOperationException("Fixture installation is unavailable in the runtime process.");
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
        using var conn = schema32 ? SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, nonce) :
            SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        SqlWriteScopeLocks.Acquire(conn, tx,
            new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), 0);
        using (var preflight = new SqlCommand("""
            SELECT CASE WHEN
            """ + " " + SqlWriteClientAdmission.OwnedFixturePredicate + " AND " +
            SqlWriteProtocolAdmission.MetadataVisiblePredicate + " " + """
              AND EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=@schema)
              AND
            """ + " " + SqlWriteProtocolSchema.RuntimeEnvironmentPredicate + " " + """
              AND EXISTS(SELECT 1 FROM sys.change_tracking_tables
                  WHERE object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U'))
              AND NOT EXISTS(SELECT 1 FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
                  WHERE s.name=N'dbo' AND (o.name IN (N'gmc_write_protocol',N'gmc_write_adapters',N'gmc_write_guard_manifest')
                    OR o.name LIKE N'gmc[_]v2[_]guard[_]%'))
              AND NOT EXISTS(SELECT 1 FROM sys.triggers tr JOIN sys.tables t ON t.object_id=tr.parent_id
                  WHERE tr.is_ms_shipped=0 AND tr.is_disabled=0 AND
            """ + " " + SqlWriteProtocolSchema.ProtectedTablePredicate + " " + """
              ) THEN 1 ELSE 0 END;
            """, conn, tx) { CommandTimeout = 5 })
        {
            preflight.Parameters.Add("@nonce", SqlDbType.NVarChar, 40).Value = nonce;
            preflight.Parameters.Add("@schema", SqlDbType.NVarChar, 2).Value = schema32 ? "32" : "28";
            if (!Equals(preflight.ExecuteScalar(), 1))
                throw new InvalidOperationException("Fixture is not in the exact pre-install state; no repair or retry.");
        }

        if (schema32)
        {
            var review = SqlWriteSchemaReview.Capture(conn, tx, nonce);
            // Preflight already established the exact journal-only footprint.
            // Reuse structural validation without interpreting report messages.
            SqlWriteSchemaReview.RequireSyntheticInstallShape(review);
        }

        // Capture finite table membership before creating any DDL. SQL names
        // come from the owned catalog, not from user-provided identifiers.
        var tables = new List<(int Id, string Name)>();
        using (var query = new SqlCommand("SELECT TOP(513) t.object_id,t.name FROM sys.tables t WHERE " +
            SqlWriteProtocolSchema.ProtectedTablePredicate + " ORDER BY t.object_id;", conn, tx))
        using (var reader = query.ExecuteReader())
            while (reader.Read()) tables.Add((reader.GetInt32(0), reader.GetString(1)));
        if (tables.Count is < 2 or > 512 || !tables.Any(t => t.Name == "gmc_write_operations"))
            throw new InvalidOperationException("Unexpected bounded protected table membership.");

        if ((includeSystemCreate || includeFirstReceipt) && !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default))
        {
            using var identity = new SqlCommand(SqlWriteGeneratedIds.FixtureColumnDdl, conn, tx);
            identity.ExecuteNonQuery();
        }
        var epoch = Guid.NewGuid();
        using (var ddl = new SqlCommand(SqlWriteProtocolSchema.MetadataDdl, conn, tx)) ddl.ExecuteNonQuery();
        var kinds = schema32
            ? (includeContractHeader ? SqlWriteProtocolAdmission.Fixture32Kinds.Append(
                SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind) : SqlWriteProtocolAdmission.Fixture32Kinds).ToArray()
            : new[] { "note_probe", "purchase_probe" };
        if (includeSystemCreate) kinds = kinds.Append(SqlSectionCreateCommand.FixtureKind).ToArray();
        if (includeMaterialUnit) kinds = kinds.Append(SqlMaterialComponentUnitCommand.FixtureKind).ToArray();
        if (includeSupplierCreate) kinds = kinds.Append(SqlMaterialSupplierCreateCommand.FixtureKind).ToArray();
        if (includeExcelCreate) kinds = kinds.Append(SqlExcelCreateCommand.FixtureKind).ToArray();
        if (includeKpArchive) kinds = kinds.Append(SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind).ToArray();
        if (includeObjectArchive) kinds = kinds.Append(SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind).ToArray();
        if (includeFirstReceipt) kinds = kinds.Append(SqlServerProcurement.OwnedFirstReceipt.FixtureKind).ToArray();
        if (includeOrderIssue) kinds = kinds.Append(SqlOrderIssueCommand.FixtureKind).ToArray();
        using (var marker = new SqlCommand("""
            INSERT dbo.gmc_write_protocol SELECT 1,2,@epoch,object_id,begin_version
                FROM sys.change_tracking_tables WHERE object_id=OBJECT_ID(N'dbo.gmc_write_operations');
            IF @@ROWCOUNT<>1 THROW 51006,'Missing exact journal generation',1;
            INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES
            """ + string.Join(",", kinds.Select((_, index) => $"(@kind{index},2,0)")) +
            "; IF @@ROWCOUNT<>@kindCount THROW 51006,'Missing exact adapter installation',1;", conn, tx))
        {
            marker.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            marker.Parameters.Add("@kindCount", SqlDbType.Int).Value = kinds.Length;
            for (var index = 0; index < kinds.Length; index++)
                marker.Parameters.Add($"@kind{index}", SqlDbType.NVarChar, 64).Value = kinds[index];
            marker.ExecuteNonQuery();
        }
        foreach (var table in tables)
        {
            using (var trigger = new SqlCommand(table.Name == "gmc_write_operations"
                ? SqlWriteProtocolSchema.JournalGuardDdl(table.Id)
                : SqlWriteProtocolSchema.GuardDdl(table.Name, table.Id), conn, tx))
                trigger.ExecuteNonQuery();
            using var manifest = new SqlCommand("""
                INSERT dbo.gmc_write_guard_manifest
                    SELECT @table,OBJECT_ID(@trigger),HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(OBJECT_ID(@trigger))));
                IF @@ROWCOUNT<>1 THROW 51006,'Missing guard manifest evidence',1;
                """, conn, tx);
            manifest.Parameters.Add("@table", SqlDbType.Int).Value = table.Id;
            manifest.Parameters.Add("@trigger", SqlDbType.NVarChar, 128).Value = "dbo." + SqlWriteProtocolSchema.TriggerName(table.Id);
            manifest.ExecuteNonQuery();
        }
        // Verify the exact installed guard set and journal generation before
        // enabling even the two fixture-only probe adapters.
        using (var verify = new SqlCommand { Connection = conn, Transaction = tx })
        {
            verify.CommandText = "SELECT CASE WHEN " + SqlWriteProtocolSchema.ActiveTrackingPredicate +
                " AND " + SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate +
                " AND (SELECT COUNT(*) FROM dbo.gmc_write_guard_manifest)=@count " +
                " AND " + SqlWriteProtocolAdmission.BindAdapterManifest(verify, kinds, requireDisabled: true) +
                " THEN 1 ELSE 0 END;";
            verify.Parameters.Add("@count", SqlDbType.Int).Value = tables.Count;
            if (!Equals(verify.ExecuteScalar(), 1))
                throw new InvalidOperationException("Installed guard coverage did not match the preflight.");
        }
        // Commit failure is an unknown installation outcome. Caller must
        // retain the fixture and inspect; no automatic retry or rollback DDL.
        tx.Commit();
        return epoch;
    }
}
