using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Read-only schema evidence for the S-1 migration review.
/// This report is never write admission. No business rows, DDL, or schema
/// markers are changed. Supports exact owned synthetic LocalDB, a separately
/// selected server-enforced READ_ONLY LocalDB review copy, or an explicitly GUID-pinned
/// local administrator's pre-install review. A report never grants runtime admission.
/// </summary>
internal static class SqlWriteSchemaReview
{
    internal sealed record Header(string ProductVersion, int Compatibility, int SnapshotState,
        bool Tracking, bool MetadataVisible, string Schema, string AgreementManifest, bool ProtocolFootprint)
    {
        // Diagnostic evidence for the actual review connection, not proof of
        // another login's rights. Null means no evidence was collected.
        public bool? RuntimeDatabasePrivilegesRestricted { get; init; }
        // Bounded server-level screen, never a proof of complete runtime admission.
        public bool? RuntimeServerPrivilegeScreenPassed { get; init; }
    }
    internal sealed record Column(string Table, string Name, string Type, int Length, int Precision,
        int Scale, bool Nullable, bool Identity, bool Computed, string? Collation, bool HasDefault);
    internal sealed record ForeignKey(string Table, string Name, string Column, string ReferencedSchema,
        string ReferencedTable, string ReferencedColumn, int Ordinal, string DeleteAction,
        string UpdateAction, bool Disabled, bool Untrusted);
    internal sealed record IndexColumn(string Table, string Index, string Column, int Ordinal,
        bool Primary, bool Unique, bool Disabled, bool Filtered, bool Included)
    {
        public bool IgnoreDuplicateKey { get; init; }
        public bool Hypothetical { get; init; }
        public bool DiskBasedRowstore { get; init; }
    }
    internal sealed record Trigger(string Table, string Name, bool Disabled, bool InsteadOf, bool VisibleDefinition);
    internal sealed record Report(Header Environment, IReadOnlyList<Column> Columns,
        IReadOnlyList<ForeignKey> ForeignKeys, IReadOnlyList<IndexColumn> Indexes,
        IReadOnlyList<Trigger> Triggers, IReadOnlyList<string> Blockers)
    {
        // Serialized by the restored-copy review tool. Candidate access paths
        // are metadata evidence only, not a plan or proof of range locking.
        // Optional evidence only. A leading key can seek a position, but a
        // bounded TOP ordered by id also needs the right key order (no sort of
        // an entire membership range). Neither candidate proves an actual plan.
        public MovementSchemaEvidence MovementShape => AssessMovementShape(this);

        public IReadOnlyList<PhysicalRange> PhysicalRanges => RangeDependencies.Select(edge =>
        {
            var candidates = Indexes.Where(i => i.Table == edge.Table && i.Column == edge.Column &&
                    i.Ordinal == 1 && !i.Included && i.DiskBasedRowstore && !i.Disabled && !i.Filtered && !i.Hypothetical)
                .Select(i => i.Index).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            return new PhysicalRange(edge.Table, edge.Column,
                candidates.Length != 0 ? "CandidateLeadingKeys" :
                    Environment.MetadataVisible ? "MissingOrUnusable" : "MetadataVisibilityUnverified", candidates);
        }).ToArray();
    }

    internal sealed record PhysicalRange(string Table, string Column, string Status, IReadOnlyList<string> CandidateIndexes);

    internal sealed record MovementSchemaEvidence(IReadOnlyList<string> Blockers,
        IReadOnlyList<string> PositionSeekCandidates, IReadOnlyList<string> PositionIdOrderCandidates);

    private static MovementSchemaEvidence AssessMovementShape(Report report)
    {
        if (!report.Environment.MetadataVisible)
            return new(["Movement catalog visibility not established."], [], []);

        var blockers = new List<string>();
        Column? ColumnAt(string table, string name) =>
            report.Columns.SingleOrDefault(c => c.Table == table && c.Name == name);
        var id = ColumnAt("movements", "id");
        var position = ColumnAt("movements", "position_id");
        var positionId = ColumnAt("positions", "id");
        var qty = ColumnAt("movements", "qty");
        if (id is not ({ Type: "bigint", Length: 8 } or { Type: "int", Length: 4 }) ||
            id.Nullable || id.Computed || !id.Identity)
            blockers.Add("Expected generated native movement id (BIGINT or INT).");
        if (position is not { Type: "bigint", Length: 8, Nullable: false, Computed: false } ||
            positionId is not { Type: "bigint", Length: 8, Nullable: false, Computed: false })
            blockers.Add("Expected matching native BIGINT movement and position keys (no conversion on seek).");
        if (qty is not { Type: "float", Length: 8, Precision: 53, Nullable: false, Computed: false })
            blockers.Add("Expected exact native movement qty float(53), 8 bytes.");
        if (!report.ForeignKeys.Where(f => f.Table == "movements").GroupBy(f => f.Name).Any(g =>
            g.Count() == 1 && g.Any(f => f is
            {
                Column: "position_id", Ordinal: 1, ReferencedSchema: "dbo", ReferencedTable: "positions",
                ReferencedColumn: "id", Disabled: false, Untrusted: false
            })))
            blockers.Add("Missing trusted movement position ownership FK.");

        var keys = report.Indexes.Where(i => i.Table == "movements" && !i.Included && i.Ordinal > 0)
            .GroupBy(i => i.Index)
            .Where(g => g.All(i => i.DiskBasedRowstore && !i.Disabled && !i.Filtered && !i.Hypothetical))
            .OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
        if (!keys.Any(g => g.Count() == 1 && g.Any(i =>
            i is { Column: "id", Ordinal: 1, Unique: true, IgnoreDuplicateKey: false })))
            blockers.Add("Missing enforced unfiltered unique movement identity.");
        var seek = keys.Where(g => g.Any(i => i is { Column: "position_id", Ordinal: 1 })).ToArray();
        if (seek.Length == 0)
            blockers.Add("Missing physical movement position_id seek candidate.");
        return new(blockers.AsReadOnly(), seek.Select(g => g.Key).ToArray(),
            seek.Where(g => g.Any(i => i is { Column: "id", Ordinal: 2 })).Select(g => g.Key).ToArray());
    }

    private static readonly (string Table, string Column)[] RangeDependencies =
    [
        ("positions", "parent_id"), ("positions", "stage_src"),
        ("act_lines", "position_id"), ("shipment_lines", "position_id"),
        ("systems", "parent_id"), ("systems", "stage_sys_src"),
        // Catalog use-count and merge/history predicates need separate incoming access paths.
        ("positions", "catalog_item_id"), ("price_history", "item_id"),
        // Copy enumerates the source sections; its inverse must exclude revisions added to the copy.
        // A trusted owner FK alone does not provide either child-side access path.
        ("systems", "contract_id"), ("spec_revisions", "contract_id")
    ];

    // Read-only preflight for accidental old-client bypasses. SQL DML guards
    // are not authorization: ALTER allows trigger suppression/TRUNCATE and
    // ownership-like permissions can change the protocol itself. Inspect
    // effective rights, including role inheritance and column UPDATE grants.
    // Database-local evidence only. Server principal evidence is separate;
    // external modules still require a separately reviewed runtime role.
    internal const string RuntimeDatabasePrivilegesPredicate =
        SqlWriteProtocolAdmission.MetadataVisiblePredicate + " AND " + """
        IS_ROLEMEMBER(N'db_owner')=0
        AND IS_ROLEMEMBER(N'db_ddladmin')=0
        AND IS_ROLEMEMBER(N'db_securityadmin')=0
        AND IS_ROLEMEMBER(N'db_datawriter')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'CONTROL')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'ALTER')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'ALTER ANY SCHEMA')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'ALTER ANY USER')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'ALTER ANY ROLE')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'ALTER ANY APPLICATION ROLE')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'ALTER ANY DATABASE DDL TRIGGER')=0
        -- Broad DML permissions would also cover future protocol tables.
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'INSERT')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'UPDATE')=0
        AND HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'DELETE')=0
        AND HAS_PERMS_BY_NAME(N'dbo',N'USER',N'IMPERSONATE')=0
        AND HAS_PERMS_BY_NAME(N'dbo',N'SCHEMA',N'ALTER')=0
        AND HAS_PERMS_BY_NAME(N'dbo',N'SCHEMA',N'CONTROL')=0
        AND HAS_PERMS_BY_NAME(N'dbo',N'SCHEMA',N'TAKE OWNERSHIP')=0
        AND HAS_PERMS_BY_NAME(N'dbo',N'SCHEMA',N'INSERT')=0
        AND HAS_PERMS_BY_NAME(N'dbo',N'SCHEMA',N'UPDATE')=0
        AND HAS_PERMS_BY_NAME(N'dbo',N'SCHEMA',N'DELETE')=0
        AND NOT EXISTS(
            SELECT 1 FROM sys.tables t
            CROSS APPLY(SELECT QUOTENAME(SCHEMA_NAME(t.schema_id))+N'.'+QUOTENAME(t.name) AS qualified) q
            WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo'
              AND (ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'ALTER'),1)<>0
                OR ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'CONTROL'),1)<>0
                OR ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'TAKE OWNERSHIP'),1)<>0
                OR (t.name IN(N'gmc_write_protocol',N'gmc_write_adapters',N'gmc_write_guard_manifest',N'__pilot_provenance')
                    AND ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'INSERT'),1)<>0)
                OR (t.name IN(N'gmc_write_protocol',N'gmc_write_adapters',N'gmc_write_guard_manifest',N'gmc_write_operations',N'__pilot_provenance')
                    AND (ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'UPDATE'),1)<>0
                      OR ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'DELETE'),1)<>0
                      OR EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=t.object_id
                           AND ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'UPDATE',c.name,N'COLUMN'),1)<>0)))))
        """;

    // Screen the actual login, not a restricted EXECUTE AS context of an
    // administrator. Use the existing login token (including group/role
    // membership), effective server permissions and visible principal grants.
    // Unknown permission results fail closed; absence of visible grants alone
    // never establishes complete permissions or admission.
    internal const string RuntimeServerPrivilegeScreenPredicate = """
        DATALENGTH(SUSER_SNAME())=DATALENGTH(ORIGINAL_LOGIN())
        AND CONVERT(varbinary(256),SUSER_SNAME())=CONVERT(varbinary(256),ORIGINAL_LOGIN())
        AND EXISTS(SELECT 1 FROM sys.login_token tok
            WHERE tok.sid=SUSER_SID() AND tok.type IN(N'SQL LOGIN',N'WINDOWS LOGIN')
              AND tok.usage=N'GRANT OR DENY')
        AND NOT EXISTS(SELECT 1 FROM sys.login_token tok
            WHERE tok.type=N'SERVER ROLE' AND tok.usage=N'GRANT OR DENY'
              AND tok.name IN(N'sysadmin',N'securityadmin',N'serveradmin',N'dbcreator',
                  N'bulkadmin',N'setupadmin',N'diskadmin',N'processadmin'))
        AND NOT EXISTS(SELECT 1 FROM (VALUES
            (N'CONTROL SERVER'),(N'ALTER ANY LOGIN'),(N'ALTER ANY SERVER ROLE'),
            (N'IMPERSONATE ANY LOGIN'),(N'ALTER ANY DATABASE'),(N'CREATE ANY DATABASE'),
            (N'ALTER SETTINGS'),(N'ALTER ANY LINKED SERVER'),(N'ADMINISTER BULK OPERATIONS')
            ) AS elevated(permission_name)
            WHERE ISNULL(HAS_PERMS_BY_NAME(NULL,NULL,elevated.permission_name),1)<>0)
        AND NOT EXISTS(SELECT 1 FROM sys.server_permissions p JOIN sys.login_token tok
            ON tok.principal_id=p.grantee_principal_id
            WHERE tok.usage=N'GRANT OR DENY' AND p.class=101 AND p.state IN(N'G',N'W')
              AND p.permission_name IN(N'IMPERSONATE',N'CONTROL',N'ALTER'))
        """;

    internal const int MaximumMetadataRows = 16384;
    // Keep an explicit review surface; the report also inventories every visible
    // dbo table, so new dependencies cannot be silently ignored in review.
    internal static readonly (string Table, string Column, string Type)[] Required32 =
    [
        ("meta","key","nvarchar"), ("meta","value","nvarchar"),
        ("objects","id","bigint"), ("objects","archived","bit"), ("objects","archived_on","date"),
        ("contracts","id","bigint"), ("contracts","object_id","bigint"),
        ("contracts","agreement_id","bigint"), ("contracts","annex_number","nvarchar"),
        ("contracts","discount_percent","float"), ("contracts","company_id","bigint"),
        ("contracts","base_contract_id","bigint"), ("contracts","stage_of","bigint"),
        ("contracts","locked","bit"), ("contracts","stage_rest","bit"),
        ("contracts","locked_by","nvarchar"), ("contracts","locked_at","datetime2"),
        ("contracts","name","nvarchar"), ("contracts","date","nvarchar"), ("contracts","ks_site_part","nvarchar"),
        ("contracts","note","nvarchar"), ("contracts","transport_note","nvarchar"),
        ("contracts","kp_phase","nvarchar"), ("contracts","m2_mode","nvarchar"),
        ("contracts","declared_material","float"), ("contracts","declared_total","float"),
        ("companies","id","bigint"), ("companies","name","nvarchar"),
        ("systems","source_num","nvarchar"), ("systems","heading","nvarchar"),
        ("positions","catalog_item_id","bigint"), ("positions","source_row","bigint"),
        ("positions","num","nvarchar"), ("positions","basis","nvarchar"), ("positions","area_manual","float"),
        ("positions","extra_json","nvarchar"),
        ("contracts","smr_mode","nvarchar"), ("contracts","vat_rate","float"),
        ("contracts","stage_sum","float"), ("contracts","pnr_cost","float"),
        ("contracts","transport_cost","float"), ("contracts","consumables_cost","float"),
        ("contracts","other_cost","float"), ("contracts","reserve_cost","float"),
        ("contracts","pnr_amount","float"), ("contracts","transport_amount","float"),
        ("contracts","smr_amount","float"), ("contracts","smr_percent","float"),
        ("systems","id","bigint"), ("systems","contract_id","bigint"),
        ("systems","parent_id","bigint"), ("systems","order","int"), ("systems","name","nvarchar"),
        ("systems","stage_sys_src","bigint"), ("systems","smr_amount","float"),
        ("positions","id","bigint"), ("positions","system_id","bigint"),
        ("positions","parent_id","bigint"), ("positions","stage_src","bigint"),
        ("positions","out_of_kp","bit"),
        ("positions","note","nvarchar"), ("positions","formulas","nvarchar"),
        ("positions","cost_color","nvarchar"), ("positions","cost_note","nvarchar"),
        ("positions","name","nvarchar"), ("positions","unit","nvarchar"), ("positions","order","int"),
        ("positions","qty","float"), ("positions","price","float"),
        ("positions","purchase_price","float"), ("positions","work_price","float"),
        ("positions","work_cost","float"), ("positions","work_sell","float"),
        ("acts","discount_percent","float"), ("acts","section_amounts_json","nvarchar"),
        ("acts","discount_override","bit"), ("acts","manual_total_cents","bigint"),
        ("agreements","id","bigint"), ("agreements","object_id","bigint"),
        ("agreements","company_id","bigint"), ("agreements","archived","bit"),
        ("agreements","row_version","timestamp"), ("agreement_files","agreement_id","bigint"),
        ("agreement_migration_links","document_id","bigint"),
        ("agreement_migration_links","agreement_id","bigint"),
        ("act_lines","position_id","bigint"), ("shipment_lines","position_id","bigint"),
        ("movements","position_id","bigint"), ("procurement","position_id","bigint"),
        // Fix proves both stored quantities as native doubles without coercion.
        ("shipment_lines","qty","float"), ("movements","qty","float"),
        ("procurement","id","bigint"), ("procurement","supplier_id","bigint"),
        ("procurement","cost_price","float"), ("procurement","note","nvarchar"),
        ("procurement","order_ref","nvarchar"), ("procurement","invoice_ref","nvarchar"),
        ("procurement","due_date","date"), ("procurement","paid_date","date"), ("procurement","stage","nvarchar"),
        ("procurement","source","nvarchar"), ("procurement","updated_at","datetime2"),
        ("procurement","updated_by","nvarchar"), ("suppliers","id","bigint"), ("suppliers","name","nvarchar"),
        ("smr_costs","contract_id","bigint"), ("smr_costs","amount","float"),
        ("tags","key","nvarchar"), ("tags","rules","nvarchar"),
        ("acts","id","bigint"), ("acts","contract_id","bigint"), ("acts","signed","bit"), ("act_lines","act_id","bigint"),
        ("acts","number","nvarchar"), ("acts","date","date"), ("acts","period_from","date"), ("acts","period_to","date"),
        ("acts","pnr_amount","float"), ("acts","transport_amount","float"), ("acts","smr_amount","float"),
        ("acts","smr_by_system","bit"), ("acts","gross_adjustment_cents","bigint"), ("acts","rows_exact","bit"),
        ("contracts","number","nvarchar"), ("contracts","kind","nvarchar"), ("contracts","form","nvarchar"),
        ("act_lines","id","bigint"), ("act_lines","qty","float"), ("act_lines","price","float"),
        ("act_lines","work_price","float"), ("act_lines","qty_formula","nvarchar"),
        // Existing structural/service adapters depend on native identity,
        // full text evidence and exact stored file metadata.
        ("objects","name","nvarchar"), ("objects","customer","nvarchar"),
        ("objects","address","nvarchar"), ("objects","folder","nvarchar"),
        ("objects","note","nvarchar"), ("objects","form","nvarchar"),
        ("tags","id","bigint"), ("tags","name","nvarchar"), ("tags","note","nvarchar"),
        ("trash","id","bigint"), ("trash","kind","nvarchar"), ("trash","title","nvarchar"),
        ("trash","object_name","nvarchar"), ("trash","rows","bigint"),
        ("trash","deleted_at","datetime2"), ("trash","deleted_by","nvarchar"), ("trash","data","nvarchar"),
        ("attachments","id","bigint"), ("attachments","contract_id","bigint"),
        ("attachments","name","nvarchar"), ("attachments","path","nvarchar"), ("attachments","size","bigint"),
        ("attachments","role","nvarchar"), ("attachments","is_primary","bit"), ("attachments","note","nvarchar"),
        ("attachments","added_by","nvarchar"), ("attachments","added_at","datetime2"),
        ("agreement_files","id","bigint"), ("agreement_files","role","nvarchar"),
        ("agreement_files","original_name","nvarchar"), ("agreement_files","file_address","nvarchar"),
        ("agreement_files","sha256","binary"), ("agreement_files","signed","bit"),
        ("agreement_files","created_utc","datetime2"),
        ("change_log","id","bigint"), ("change_log","ts","datetime2"), ("change_log","user","nvarchar"),
        ("change_log","entity","nvarchar"), ("change_log","entity_id","bigint"),
        ("change_log","action","nvarchar"), ("change_log","details","nvarchar"),
        ("change_log","contract_id","bigint"), ("change_log","object_id","bigint")
    ];

    internal static Report CaptureOwned(string connectionString, string nonce, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // Unsupported schema markers are precisely what this diagnostic must
        // describe. Use the same nonpooled, no-retry owned transport.
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(
            connectionString, nonce, "GMC S1 schema review");
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        var result = Capture(conn, tx, nonce, token);
        tx.Commit();
        return result;
    }

    // Only the owned entry or the already-owned fixture runner may call this.
    // ReadCommitted metadata report is diagnostic, not a coherent cutover
    // certificate. Quiesce DDL independently before comparing two reports.
    internal static Report Capture(SqlConnection conn, SqlTransaction tx, string nonce, CancellationToken token = default)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token);
        return CaptureCore(conn, tx, token);
    }

    // Separately selected restored copy, never the existing synthetic fixture
    // or an ordinary test/working catalog. No write permission follows from
    // the file name or ApplicationIntent; actual database READ_ONLY is required.
    internal static void RequireRestoredReviewTarget(string connectionString, string nonce)
    {
        SqlWriteClientAdmission.RequireScopedPilot(connectionString);
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (!Guid.TryParseExact(nonce, "N", out _) ||
            !System.Text.RegularExpressions.Regex.IsMatch(builder.DataSource,
                @"\A\(localdb\)\\GmcSqlConcur_[0-9a-f]{8}\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
            !string.Equals(builder.InitialCatalog, "GmcSmetaPilot_S1Review_" + nonce[..12], StringComparison.Ordinal) ||
            !builder.IntegratedSecurity)
            throw new InvalidOperationException("Explicit isolated restored schema review copy required.");
    }

    internal static Report CaptureRestoredReviewCopy(string connectionString, string nonce,
        CancellationToken token = default)
    {
        RequireRestoredReviewTarget(connectionString, nonce);
        token.ThrowIfCancellationRequested();
        using var conn = new SqlConnection(new SqlConnectionStringBuilder(connectionString)
        {
            ConnectTimeout = 5, Pooling = false, ApplicationName = "GMC S1 read-only copy review"
        }.ConnectionString);
        conn.Open();
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        using (var identity = new SqlCommand("""
            SELECT CASE WHEN CONVERT(int,SERVERPROPERTY('IsLocalDB'))=1
                AND CONVERT(nvarchar(32),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))=N'READ_ONLY'
                THEN 1 ELSE 0 END;
            """, conn, tx) { CommandTimeout = 5 })
        {
            using var cancel = SqlReadCancellation.Register(identity, token);
            if (!Equals(identity.ExecuteScalar(), 1))
                throw new InvalidOperationException("The selected copy must be actual LocalDB READ_ONLY.");
        }
        var result = CaptureCore(conn, tx, token);
        tx.Commit();
        return result;
    }

    internal static Report CaptureRuntimeInstallation(SqlConnection conn, SqlTransaction tx,
        SqlRuntimeInstallTarget target)
    {
        target.RequireIdentity(conn, tx);
        return CaptureCore(conn, tx, default);
    }

    private static Report CaptureCore(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var command = new SqlCommand("""
            SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ProductVersion')),CONVERT(int,d.compatibility_level),
                CONVERT(int,d.snapshot_isolation_state),
                CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM sys.change_tracking_databases ct WHERE ct.database_id=d.database_id) THEN 1 ELSE 0 END),
                CONVERT(bit,CASE WHEN
            """ + " " + SqlWriteProtocolAdmission.MetadataVisiblePredicate + " " + """
                THEN 1 ELSE 0 END),
                ISNULL((SELECT CONVERT(nvarchar(32),[value]) FROM dbo.meta WHERE [key]=N'schema_version'),N''),
                ISNULL((SELECT CONVERT(nvarchar(64),[value]) FROM dbo.meta WHERE [key]=N'agr10_schema_manifest'),N''),
                CONVERT(bit,CASE WHEN
            """ + " " + RuntimeDatabasePrivilegesPredicate + " " + """
                THEN 1 ELSE 0 END),
                CONVERT(bit,CASE WHEN
            """ + " " + RuntimeServerPrivilegeScreenPredicate + " " + """
                THEN 1 ELSE 0 END)
            FROM sys.databases d WHERE d.database_id=DB_ID();
            """ + " " + SqlWriteClientAdmission.ProtocolFootprintSql + " " + """
            SELECT TOP(16385) t.name,c.name,TYPE_NAME(c.system_type_id),CONVERT(int,c.max_length),
                CONVERT(int,c.precision),CONVERT(int,c.scale),c.is_nullable,c.is_identity,c.is_computed,
                c.collation_name,CONVERT(bit,CASE WHEN c.default_object_id=0 THEN 0 ELSE 1 END)
            FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
            WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo' ORDER BY t.name,c.column_id;
            SELECT TOP(16385) t.name,f.name,c.name,SCHEMA_NAME(rt.schema_id),rt.name,rc.name,
                fc.constraint_column_id,f.delete_referential_action_desc,f.update_referential_action_desc,
                f.is_disabled,f.is_not_trusted
            FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id
            JOIN sys.tables t ON t.object_id=f.parent_object_id JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=fc.parent_column_id
            JOIN sys.tables rt ON rt.object_id=f.referenced_object_id JOIN sys.columns rc ON rc.object_id=rt.object_id AND rc.column_id=fc.referenced_column_id
            WHERE SCHEMA_NAME(t.schema_id)=N'dbo' ORDER BY t.name,f.name,fc.constraint_column_id;
            SELECT TOP(16385) t.name,i.name,c.name,CONVERT(int,ic.key_ordinal),i.is_primary_key,i.is_unique,
                i.is_disabled,i.has_filter,ic.is_included_column,i.ignore_dup_key,i.is_hypothetical,
                CONVERT(bit,CASE WHEN i.type IN (1,2) AND i.data_space_id>0 THEN 1 ELSE 0 END)
            FROM sys.tables t JOIN sys.indexes i ON i.object_id=t.object_id
            JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
            JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=ic.column_id
            WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo' AND i.name IS NOT NULL
            ORDER BY t.name,i.name,ic.index_column_id;
            -- Database-scoped DDL triggers can affect fixture installation.
            -- Unlike table DML triggers they have no parent row in sys.tables.
            SELECT TOP(16385) CASE WHEN tr.parent_class=0 THEN N'(database)' ELSE t.name END,
                tr.name,tr.is_disabled,tr.is_instead_of_trigger,
                CONVERT(bit,CASE WHEN OBJECT_DEFINITION(tr.object_id) IS NULL THEN 0 ELSE 1 END)
            FROM sys.triggers tr LEFT JOIN sys.tables t ON tr.parent_class=1 AND t.object_id=tr.parent_id
            WHERE tr.is_ms_shipped=0
              AND (tr.parent_class=0 OR (tr.parent_class=1 AND SCHEMA_NAME(t.schema_id)=N'dbo'))
            ORDER BY tr.parent_class,t.name,tr.name;
            """, conn, tx) { CommandTimeout = 30 };
        using var cancel = SqlReadCancellation.Register(command, token);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException("Missing SQL schema review header.");
        var version = reader.GetString(0); var compatibility = reader.GetInt32(1);
        var snapshot = reader.GetInt32(2); var tracking = reader.GetBoolean(3);
        var visible = reader.GetBoolean(4); var schema = reader.GetString(5); var manifest = reader.GetString(6);
        var restrictedRuntimePrivileges = reader.GetBoolean(7);
        var runtimeServerPrivilegeScreenPassed = reader.GetBoolean(8);
        if (reader.Read() || !reader.NextResult() || !reader.Read())
            throw new InvalidDataException("Missing protocol footprint review.");
        var footprint = reader.GetInt32(0) != 0;
        if (reader.Read()) throw new InvalidDataException("Ambiguous protocol footprint.");
        var header = new Header(version, compatibility, snapshot, tracking, visible, schema, manifest, footprint)
            { RuntimeDatabasePrivilegesRestricted = restrictedRuntimePrivileges,
                RuntimeServerPrivilegeScreenPassed = runtimeServerPrivilegeScreenPassed };
        List<T> Read<T>(Func<SqlDataReader,T> project)
        {
            if (!reader.NextResult()) throw new InvalidDataException("Missing schema metadata set.");
            var rows = new List<T>();
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (rows.Count == MaximumMetadataRows) throw new InvalidDataException("Schema review metadata budget exceeded.");
                rows.Add(project(reader));
            }
            return rows;
        }
        var columns = Read(r => new Column(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),
            r.GetInt32(4),r.GetInt32(5),r.GetBoolean(6),r.GetBoolean(7),r.GetBoolean(8),
            r.IsDBNull(9) ? null : r.GetString(9),r.GetBoolean(10)));
        var foreignKeys = Read(r => new ForeignKey(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),
            r.GetString(4),r.GetString(5),r.GetInt32(6),r.GetString(7),r.GetString(8),r.GetBoolean(9),r.GetBoolean(10)));
        var indexes = Read(r => new IndexColumn(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),
            r.GetBoolean(4),r.GetBoolean(5),r.GetBoolean(6),r.GetBoolean(7),r.GetBoolean(8))
            { IgnoreDuplicateKey = r.GetBoolean(9), Hypothetical = r.GetBoolean(10), DiskBasedRowstore = r.GetBoolean(11) });
        var triggers = Read(r => new Trigger(r.GetString(0),r.GetString(1),r.GetBoolean(2),r.GetBoolean(3),r.GetBoolean(4)));
        if (reader.NextResult()) throw new InvalidDataException("Unexpected schema metadata set.");
        token.ThrowIfCancellationRequested();
        return new(header, columns.AsReadOnly(), foreignKeys.AsReadOnly(), indexes.AsReadOnly(),
            triggers.AsReadOnly(), Assess(header, columns, foreignKeys, indexes, triggers));
    }

    internal static IReadOnlyList<string> Assess(Header header, IReadOnlyList<Column> columns,
        IReadOnlyList<ForeignKey> foreignKeys, IReadOnlyList<IndexColumn> indexes, IReadOnlyList<Trigger> triggers)
    {
        var blockers = AssessStructuralShape(header, columns, foreignKeys, indexes, triggers);
        if (header.ProtocolFootprint) blockers.Add("Existing protocol footprint requires separate admission review.");
        if (header.RuntimeDatabasePrivilegesRestricted != true)
            blockers.Add("Restricted runtime database privileges not established for the review principal; " +
                "ALTER/CONTROL or protocol metadata mutation can bypass old-client guards.");
        if (header.RuntimeServerPrivilegeScreenPassed != true)
            blockers.Add("Restricted runtime server privileges not established for the review principal; " +
                "original login context or elevated server permissions were not ruled out.");
        // Deliberate fixed non-admission result even if the shape looks right.
        blockers.Add("Schema report is not writer admission; full dependency/permission and two-client proof required.");
        return blockers.AsReadOnly();
    }

    // Only the exact nonce-owned installer uses this separate structural
    // check after its stricter preflight has proved the journal-only footprint.
    // Never filter human-readable diagnostic messages to grant admission.
    internal static void RequireSyntheticInstallShape(Report report)
    {
        if (AssessStructuralShape(report.Environment, report.Columns, report.ForeignKeys,
            report.Indexes, report.Triggers).Count != 0)
            throw new InvalidOperationException("Schema32 fixture review has unresolved structural blockers.");
    }

    internal static void RequireRuntimeInstallShape(Report report, bool runtimeOptionsReady)
    {
        var blockers = AssessStructuralShape(report.Environment, report.Columns, report.ForeignKeys,
            report.Indexes, report.Triggers, runtimeOptionsReady);
        if (blockers.Count != 0)
            throw new InvalidOperationException("Runtime installation shape: " + string.Join("; ", blockers));
    }

    private static List<string> AssessStructuralShape(Header header, IReadOnlyList<Column> columns,
        IReadOnlyList<ForeignKey> foreignKeys, IReadOnlyList<IndexColumn> indexes, IReadOnlyList<Trigger> triggers,
        bool requireRuntimeOptions = true)
    {
        var blockers = new List<string>();
        if (!Version.TryParse(header.ProductVersion, out var version) || version.Major < 13)
            blockers.Add("SQL Server 2016 or later required for SESSION_CONTEXT and protocol guard SQL.");
        if (header.Compatibility < 130) blockers.Add("Compatibility level below reviewed 130 minimum.");
        if (!header.MetadataVisible) blockers.Add("Full database metadata visibility not established.");
        if (requireRuntimeOptions && header.SnapshotState != 1) blockers.Add("Snapshot isolation not enabled.");
        if (requireRuntimeOptions && !header.Tracking) blockers.Add("Database change tracking not enabled.");
        if (header.Schema != "32" || header.AgreementManifest != "AGR10-expand-1")
            blockers.Add("Exact schema32 and AGR10 manifest required for schema32 review.");
        var byName = columns.ToDictionary(c => (c.Table,c.Name));
        foreach (var required in Required32)
            if (!byName.TryGetValue((required.Table,required.Column), out var column) || column.Type != required.Type || column.Computed)
                blockers.Add("Missing or incompatible column: " + required.Table + "." + required.Column);
        // Additional exact shape from the reviewed v31/v32 DDL. SQL Server
        // nvarchar max_length is bytes, not characters. Do not silently admit
        // truncated notes or a different agreement membership shape.
        foreach (var required in new (string Table, string Column, int Length, bool Nullable)[]
        {
            ("meta","value",-1,false), ("objects","archived",1,false),
            ("contracts","object_id",8,false), ("contracts","company_id",8,true),
            ("contracts","base_contract_id",8,true), ("contracts","stage_of",8,true),
            ("contracts","stage_rest",1,false), ("systems","contract_id",8,false),
            ("positions","system_id",8,false), ("positions","parent_id",8,true),
            ("positions","stage_src",8,true), ("positions","catalog_item_id",8,true),
            ("positions","out_of_kp",1,false), ("agreements","object_id",8,false),
            ("agreements","company_id",8,true), ("agreements","archived",1,false),
            ("companies","id",8,false), ("companies","name",510,false),
            ("agreement_migration_links","document_id",8,false), ("agreement_migration_links","agreement_id",8,false),
            ("contracts","agreement_id",8,true), ("contracts","annex_number",400,false),
            ("contracts","locked",1,false), ("contracts","locked_by",128,false), ("contracts","locked_at",8,true),
            ("contracts","discount_percent",8,false), ("acts","discount_percent",8,false),
            ("acts","section_amounts_json",-1,false), ("acts","discount_override",1,false),
            ("acts","manual_total_cents",8,false), ("agreements","row_version",8,false),
            ("procurement","id",8,false), ("procurement","position_id",8,false), ("procurement","supplier_id",8,true),
            ("procurement","note",-1,false), ("procurement","order_ref",256,false), ("procurement","invoice_ref",256,false),
            ("procurement","due_date",3,true), ("procurement","paid_date",3,true), ("procurement","stage",32,false), ("procurement","source",16,false),
            ("procurement","updated_by",128,false), ("procurement","updated_at",8,false),
            ("suppliers","name",510,false), ("contracts","smr_mode",16,false),
            ("systems","name",510,false), ("systems","order",4,false), ("systems","stage_sys_src",8,true),
            ("systems","parent_id",8,true), ("positions","order",4,false),
            // These native columns are explicitly inserted as NULL for a new
            // position/system; the same shapes are needed by exact readback.
            ("systems","smr_amount",8,true), ("positions","source_row",8,true),
            ("positions","area_manual",8,true), ("positions","purchase_price",8,true),
            ("positions","work_price",8,true), ("positions","work_sell",8,true), ("positions","work_cost",8,true),
            ("positions","qty",8,false), ("positions","price",8,false),
            ("shipment_lines","position_id",8,false), ("movements","position_id",8,false),
            ("acts","id",8,false), ("acts","contract_id",8,false), ("acts","signed",1,false),
            ("acts","number",64,false), ("acts","date",3,true), ("acts","period_from",3,true), ("acts","period_to",3,true),
            ("acts","pnr_amount",8,false), ("acts","transport_amount",8,false), ("acts","smr_amount",8,false),
            ("acts","smr_by_system",1,false), ("acts","gross_adjustment_cents",8,false), ("acts","rows_exact",1,false),
            ("contracts","number",128,false), ("contracts","kind",32,false), ("contracts","form",64,false),
            ("act_lines","id",8,false), ("act_lines","act_id",8,false), ("act_lines","position_id",8,false),
            ("act_lines","qty",8,false), ("act_lines","price",8,false), ("act_lines","work_price",8,false),
            ("act_lines","qty_formula",-1,false),
            ("shipment_lines","qty",8,false), ("movements","qty",8,false),
            ("objects","name",510,false), ("objects","customer",510,false),
            ("objects","address",510,false), ("objects","folder",1000,false),
            ("objects","note",-1,false), ("objects","form",64,false), ("objects","archived_on",3,true),
            ("tags","id",8,false), ("tags","key",64,false), ("tags","name",240,false),
            ("tags","rules",-1,false), ("tags","note",-1,false),
            ("trash","id",8,false), ("trash","kind",32,false), ("trash","title",-1,false),
            ("trash","object_name",-1,false), ("trash","rows",8,false), ("trash","data",-1,false),
            ("trash","deleted_by",128,false), ("trash","deleted_at",8,false),
            ("attachments","id",8,false), ("attachments","contract_id",8,false),
            ("attachments","name",510,false), ("attachments","path",-1,false),
            ("attachments","size",8,false), ("attachments","role",64,false),
            ("attachments","is_primary",1,false), ("attachments","note",-1,false),
            ("attachments","added_by",128,false), ("attachments","added_at",8,false),
            ("agreement_files","id",8,false), ("agreement_files","agreement_id",8,false),
            ("agreement_files","role",64,false), ("agreement_files","original_name",510,false),
            ("agreement_files","file_address",4000,false), ("agreement_files","sha256",32,false),
            ("agreement_files","signed",1,false), ("agreement_files","created_utc",8,false),
            ("change_log","id",8,false), ("change_log","ts",8,false), ("change_log","user",128,false),
            ("change_log","entity",64,false), ("change_log","action",64,false),
            ("change_log","details",-1,false), ("change_log","entity_id",8,true),
            ("change_log","contract_id",8,true), ("change_log","object_id",8,true)
        })
            if (byName.TryGetValue((required.Table,required.Column), out var column) &&
                (column.Length != required.Length || column.Nullable != required.Nullable))
                blockers.Add("Unreviewed length/nullability: " + required.Table + "." + required.Column);
        // Owned metadata writes address a bounded nvarchar(64) key. A wider
        // indexed key is safe for those inputs; nullable/truncated/MAX is not.
        if (byName.TryGetValue(("meta","key"), out var metaKey) &&
            (metaKey.Length < 128 || metaKey.Nullable))
            blockers.Add("Unreviewed length/nullability: meta.key");
        // Preserve the reviewed fractional scale even for datetime2(5/6),
        // which occupies the same width as the declared datetime2(7).
        foreach (var key in new[] { ("contracts","locked_at"), ("agreement_files","created_utc"),
            ("attachments","added_at"), ("trash","deleted_at"), ("change_log","ts"), ("procurement","updated_at") })
            if (byName.TryGetValue(key, out var time) && time.Scale != 7)
                blockers.Add("Unreviewed datetime2 precision: " + key.Item1 + "." + key.Item2);
        // Native structural/header readers preserve historical NULL text.
        // Check its reviewed byte capacity without normalizing nullability.
        foreach (var key in new (string Table, string Column, int Length)[]
        {
            ("positions","note",-1), ("positions","formulas",-1),
            ("positions","name",-1), ("positions","extra_json",-1), ("positions","cost_note",-1),
            ("positions","num",64), ("positions","basis",128), ("positions","unit",64), ("positions","cost_color",32),
            ("systems","heading",510), ("systems","source_num",64),
            ("contracts","name",510), ("contracts","date",64), ("contracts","ks_site_part",510),
            ("contracts","kp_phase",48), ("contracts","m2_mode",16),
            ("contracts","note",-1), ("contracts","transport_note",-1)
        })
            if (byName.TryGetValue((key.Table,key.Column), out var column) && column.Length != key.Length)
                blockers.Add("Unreviewed text capacity: " + key.Table + "." + key.Column);
        // The logical numeric reader and CAS require SQL float(53), not
        // four-byte/low-precision values. No coercion of financial originals.
        var numericFields = new[] { "qty", "price", "purchase_price", "work_price", "work_cost", "work_sell" }
            .Select(field => (Table: "positions", Field: field))
            .Concat(SqlTotalsArticlePolicy.Articles.Select(a => (Table: "contracts", Field: SqlTotalsArticlePolicy.Column(a))))
            .Append((Table: "procurement", Field: "cost_price"))
            .Append((Table: "systems", Field: "smr_amount"))
            .Append((Table: "contracts", Field: "vat_rate"))
            .Append((Table: "contracts", Field: "declared_material"))
            .Append((Table: "contracts", Field: "declared_total"))
            .Append((Table: "positions", Field: "area_manual"))
            .Append((Table: "contracts", Field: "stage_sum"))
            .Append((Table: "contracts", Field: "discount_percent"))
            .Append((Table: "smr_costs", Field: "amount"))
            .Append((Table: "shipment_lines", Field: "qty"))
            .Append((Table: "movements", Field: "qty"))
            .Concat(new[] { "pnr_amount","transport_amount","smr_amount","discount_percent" }.Select(field => (Table:"acts",Field:field)))
            .Concat(new[] { "qty","price","work_price" }.Select(field => (Table:"act_lines",Field:field)));
        foreach (var key in numericFields)
            if (byName.TryGetValue((key.Table,key.Field), out var numeric) &&
                (numeric.Length != 8 || numeric.Precision != 53))
                blockers.Add("Unreviewed numeric storage: " + key.Table + "." + key.Field);
        // Composite membership must remain a trusted enabled FK. Separate
        // single-column foreign keys do not establish same-object ownership.
        var composite = foreignKeys.Where(f => f.Table == "contracts" && f.ReferencedSchema == "dbo" &&
            f.ReferencedTable == "agreements" && !f.Disabled && !f.Untrusted &&
            f.DeleteAction == "NO_ACTION" && f.UpdateAction == "NO_ACTION").GroupBy(f => f.Name);
        if (!composite.Any(g => g.Count() == 2 &&
            g.Any(f => f.Ordinal == 1 && f.Column == "agreement_id" && f.ReferencedColumn == "id") &&
            g.Any(f => f.Ordinal == 2 && f.Column == "object_id" && f.ReferencedColumn == "object_id")))
            blockers.Add("Missing trusted composite contract/agreement object FK.");
        // File metadata must not become detached from its owning document.
        // The restored-copy report retains delete/update actions for separate
        // lifecycle review (synthetic and proposed DDL need not use the same cascade).
        foreach (var link in new[] { (Table:"attachments", Column:"contract_id", Owner:"contracts"),
            (Table:"agreement_files", Column:"agreement_id", Owner:"agreements") })
        {
            var keys = foreignKeys.Where(f => f.Table == link.Table && f.ReferencedSchema == "dbo" &&
                f.ReferencedTable == link.Owner && !f.Disabled && !f.Untrusted).GroupBy(f => f.Name);
            if (!keys.Any(g => g.Count() == 1 && g.Any(f => f.Ordinal == 1 &&
                f.Column == link.Column && f.ReferencedColumn == "id")))
                blockers.Add("Missing trusted file ownership FK: " + link.Table + "." + link.Column);
        }
        // The existing lock-hint readers/writers need disk-based, enforced
        // single-column keys, not a filtered/composite/hypothetical promise.
        bool HasUniqueIdentity(string table, string column, bool primary = false) => indexes
            .Where(i => i.Table == table && (!primary || i.Primary) && i.Unique && i.DiskBasedRowstore &&
                !i.Disabled && !i.Filtered && !i.Hypothetical && !i.Included && i.Ordinal > 0)
            .GroupBy(i => i.Index)
            .Any(g => g.Select(i => (i.Column,i.Ordinal)).SequenceEqual(new[] { (column,1) }));
        foreach (var table in new[] { "objects", "contracts", "systems", "positions", "agreements", "companies", "procurement", "suppliers",
            "acts", "act_lines", "tags", "trash", "attachments", "agreement_files", "change_log" })
        {
            if (!HasUniqueIdentity(table,"id",primary:true))
                blockers.Add("Unreviewed primary identity: " + table);
            // A unique PK alone cannot generate the physical ID used by
            // INSERT/OUTPUT and the exact native ownership receipt.
            if (!byName.TryGetValue((table,"id"), out var identity) ||
                !identity.Identity || identity.Length != 8 || identity.Nullable)
                blockers.Add("Unreviewed generated identity: " + table + ".id");
        }
        // Migration links are supplied by the existing document/agreement
        // IDs, not generated by the link table.
        foreach (var columnName in new[] { "document_id", "agreement_id" })
            if (byName.TryGetValue(("agreement_migration_links",columnName), out var linkColumn) && linkColumn.Identity)
                blockers.Add("Unreviewed generated migration link: agreement_migration_links." + columnName);
        if (!HasUniqueIdentity("meta","key"))
            blockers.Add("Missing unfiltered unique metadata key identity.");
        if (!HasUniqueIdentity("agreement_migration_links","document_id"))
            blockers.Add("Missing unfiltered unique agreement migration document identity.");
        if (!HasUniqueIdentity("procurement","position_id"))
            blockers.Add("Missing unfiltered unique procurement position identity.");
        if (!HasUniqueIdentity("suppliers","name"))
            blockers.Add("Missing unfiltered unique supplier name identity.");
        if (!HasUniqueIdentity("tags","key"))
            blockers.Add("Missing unfiltered unique tag key identity.");
        // A second enabled unique index can silently skip a conflicting inserted row
        // even when the expected PK/unique identity exists with IGNORE_DUP_KEY OFF.
        var reviewedTables = Required32.Select(c => c.Table).ToHashSet(StringComparer.Ordinal);
        foreach (var index in indexes.Where(i => reviewedTables.Contains(i.Table) &&
            i.Unique && !i.Disabled && !i.Hypothetical && i.IgnoreDuplicateKey)
            .Select(i => (i.Table,i.Index)).Distinct())
            blockers.Add("Unreviewed IGNORE_DUP_KEY: " + index.Table + "." + index.Index);
        foreach (var trigger in triggers.Where(t => !t.Disabled))
            blockers.Add("Enabled trigger requires individual review: " + trigger.Table + "." + trigger.Name);
        return blockers;
    }
}
