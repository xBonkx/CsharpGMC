using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Reviewed optional owned schema32 fixture only. Never borrows the PDF or
// create capability and never overwrites unrelated card requisites.
internal sealed class SqlOwnedAgreementSubjectCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_agreement_subject";
    internal sealed record Original(Guid Epoch, long ObjectId, long AgreementId, long MainId, string MainNumber, string Subject);
    private sealed record Native(string Subject, SqlWriteValue[] Collateral);
    private readonly Original original;
    private readonly string desired;
    public string Kind => FixtureKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }

    internal SqlOwnedAgreementSubjectCommand(string nonce, Original original, string desired, Guid operation, Guid owner)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || original.ObjectId <= 0 ||
            original.AgreementId <= 0 || original.MainId <= 0 || original.Epoch == Guid.Empty || original.MainNumber.Length > 200)
            throw new SqlWriteDependencyException("Не подтверждён юридический договор.");
        if (desired is null || desired.Length > 2000)
            throw new ArgumentException("Предмет договора превышает ограничение 2000 символов.");
        if (StringComparer.Ordinal.Equals(original.Subject, desired))
            throw new ArgumentException("Предмет договора не изменён.");
        FixtureNonce = nonce;
        this.original = original;
        this.desired = desired;
        Intent = new(operation, owner, FixtureKind,
            [new(new(SqlWriteEntity.Agreement, original.AgreementId, "subject"),
                SqlWriteValue.From(original.Subject), SqlWriteValue.From(desired))],
            [new(new(SqlWriteEntity.Agreement, original.AgreementId, "subject_owner"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new { original.ObjectId, original.MainId, original.MainNumber })))],
            protocolEpoch: original.Epoch);
    }

    private void RequireExact(SqlWriteIntent intent)
    {
        if (!StringComparer.Ordinal.Equals(Intent.RequestFingerprint, intent.RequestFingerprint))
            throw new ArgumentException("Ожидалась точная запись предмета договора.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        return new([
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement, original.AgreementId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, original.MainId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(intent.Changes.Single().Target, SqlWriteLockMode.Exclusive)]);
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Subject editing requires terminal proof after journal.");

    // Fixed names of isolated fixture indexes. Leading keys must be native,
    // unfiltered enabled B-trees; no fallback to a broad serializable scan.
    private const string Shape = """
        IF @checkEnabled=1 AND NOT EXISTS(
            SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
              AND kind=@kind AND DATALENGTH(kind)=DATALENGTH(@kind)
              AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind))
        BEGIN
            SELECT 0;
            RETURN;
        END;
        SELECT CASE WHEN EXISTS(
            SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U')
              AND name=N'subject' AND user_type_id=TYPE_ID(N'nvarchar')
              AND system_type_id=user_type_id AND max_length=4000 AND is_nullable=0 AND is_computed=0)
          AND NOT EXISTS(
            SELECT 1 FROM (VALUES
                (N'agreements',N'IX_s1_subject_agreement_owner',N'object_id'),
                (N'contracts',N'IX_s1_subject_member',N'agreement_id'),
                (N'contracts',N'IX_s1_subject_object_docs',N'object_id'),
                (N'contracts',N'IX_s1_subject_base',N'base_contract_id'),
                (N'contracts',N'IX_s1_subject_stage',N'stage_of'),
                (N'acts',N'IX_s1_subject_acts',N'contract_id'),
                (N'agreement_migration_links',N'IX_s1_subject_migration',N'agreement_id'),
                (N'agreement_files',N'IX_s1_agreement_files_history',N'agreement_id'),
                (N'attachments',N'IX_s1_attachments_owner',N'contract_id')
            ) AS needed(tbl,idx,col)
            WHERE NOT EXISTS(
                SELECT 1 FROM sys.indexes i JOIN sys.index_columns k
                   ON i.object_id=k.object_id AND i.index_id=k.index_id AND k.key_ordinal=1
                JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.'+needed.tbl,N'U') AND i.name=needed.idx
                   AND i.type IN (1,2) AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                   AND i.allow_row_locks=1 AND c.name=needed.col
                   AND c.system_type_id=c.user_type_id AND c.system_type_id=TYPE_ID(N'bigint')
                   AND c.is_computed=0))
        THEN 1 ELSE 0 END;
        """;

    private static bool ReviewedShape(SqlConnection conn, SqlTransaction tx, CancellationToken token, bool checkEnabled = false)
    {
        using var cmd = new SqlCommand(Shape, conn, tx);
        cmd.Parameters.Add("@checkEnabled", SqlDbType.Bit).Value = checkEnabled;
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = FixtureKind;
        return SqlInteger.RequireInt32(SqlReadCancellation.Scalar(cmd, token)) == 1;
    }

    internal static Original? CaptureForCard(SqlConnection conn, SqlTransaction tx,
        SqlServerWorkspace.AgreementCardSnapshot card, SqlWriteFeedCursor cursor, CancellationToken token)
    {
        if (cursor.IsPartial || card.LegalCards.Count != 1 || card.Documents.Count != 1 ||
            card.SelectedLegal is not { } legal || card.Documents[0].Document is not { Kind: "main" } doc ||
            doc.Number.Length > 200 ||
            !ReviewedShape(conn, tx, token, checkEnabled: true)) return null;
        var basis = new Original(cursor.ProtocolEpoch, legal.ObjectId, legal.Id, doc.Id, doc.Number, legal.Subject);
        var native = Read(conn, tx, basis, legal.Subject, write: false, token);
        return native is not null && StringComparer.Ordinal.Equals(native.Subject, legal.Subject) ? basis : null;
    }

    // Membership and absence are proved from complete owner-leading key
    // ranges, not from filtered document lists or signed PDF projections.
    private static Native? Read(SqlConnection conn, SqlTransaction tx, Original key, string expectedSubject, bool write,
        CancellationToken token = default, SqlServerWorkspace.WorkspaceAuditEvidence? audit = null)
    {
        var hold = write ? ",HOLDLOCK" : "";
        var row = write ? " WITH(UPDLOCK,HOLDLOCK)" : "";
        // These bounded native fields determine the legal projection. Home
        // notes, estimates and unrelated object defaults are not write inputs.
        // Capture at execution, not on the displayed CAS basis, so a valid
        // earlier peer edit to any unrelated requisite is preserved.
        var collateral = write ? """
          ,CONVERT(varbinary(max),a.number),a.agreement_date,a.company_id,a.works_start,a.works_end,
           CONVERT(varbinary(max),a.customer_address),CONVERT(varbinary(max),a.contractor_full),
           CONVERT(varbinary(max),a.contractor_post),CONVERT(varbinary(max),a.contractor_name),
           CONVERT(varbinary(max),a.customer_full),CONVERT(varbinary(max),a.cust_org),CONVERT(varbinary(max),a.cust_post),
           CONVERT(varbinary(max),a.cust_name),CONVERT(varbinary(max),a.second_role),CONVERT(varbinary(max),a.second_org),
           CONVERT(varbinary(max),a.second_post),CONVERT(varbinary(max),a.second_name),CONVERT(varbinary(max),a.work_title),
           CONVERT(varbinary(max),o.name),CONVERT(varbinary(max),o.customer),CONVERT(varbinary(max),o.address),
           CONVERT(varbinary(max),o.folder),CONVERT(varbinary(max),o.form),
           CONVERT(varbinary(max),o.site_full),o.archived_on,
           CONVERT(varbinary(max),c.name),CONVERT(varbinary(max),c.number),CONVERT(varbinary(max),c.[date]),c.company_id,
           CONVERT(varbinary(max),c.annex_number),CONVERT(varbinary(max),c.form),CONVERT(varbinary(max),c.ks_site_part)
          """ : "";
        var sql = $$"""
            SELECT a.subject{{collateral}}
            FROM dbo.agreements a{{row}}
            JOIN dbo.objects o{{row}} ON o.id=a.object_id AND o.archived=0
            JOIN dbo.contracts c{{row}} ON c.id=@main AND c.object_id=o.id AND c.agreement_id=a.id
            WHERE a.id=@agreement AND a.object_id=@object AND a.archived=0
              AND DATALENGTH(a.subject)=DATALENGTH(@expectedSubject)
              AND CONVERT(varbinary(4000),a.subject)=CONVERT(varbinary(4000),@expectedSubject)
              AND (o.site_full IS NULL OR DATALENGTH(o.site_full)<=4000)
              AND CONVERT(varbinary(32),c.kind)=0x6D00610069006E00 AND DATALENGTH(c.kind)=8
              AND DATALENGTH(c.number)=DATALENGTH(@mainNumber)
              AND CONVERT(varbinary(max),c.number)=CONVERT(varbinary(max),@mainNumber)
              AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_no IS NULL
              AND c.stage_rest=0 AND c.locked=0
              AND NOT EXISTS(SELECT 1 FROM dbo.agreements WITH(FORCESEEK(IX_s1_subject_agreement_owner(object_id)){{hold}})
                  WHERE object_id=@object AND archived=0 AND id<>@agreement)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_member(agreement_id)){{hold}})
                  WHERE agreement_id=@agreement AND id<>@main)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_object_docs(object_id)){{hold}})
                  WHERE object_id=@object AND kind IN (N'main',N'dop') AND id<>@main)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){{hold}}) WHERE base_contract_id=@main)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_stage(stage_of)){{hold}}) WHERE stage_of=@main)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts WITH(FORCESEEK(IX_s1_subject_acts(contract_id)){{hold}}) WHERE contract_id=@main AND signed=1)
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links WITH(FORCESEEK(IX_s1_subject_migration(agreement_id)){{hold}}) WHERE agreement_id=@agreement)
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_files WITH(FORCESEEK(IX_s1_agreement_files_history(agreement_id)){{hold}}) WHERE agreement_id=@agreement)
              AND NOT EXISTS(SELECT 1 FROM dbo.attachments WITH(FORCESEEK(IX_s1_attachments_owner(contract_id)){{hold}}) WHERE contract_id=@main)
              AND NOT EXISTS(SELECT 1 FROM dbo.meta{{row}} WHERE [key] IN (@ks3,@order,@deductions,@initial,@opening));
            """;
        using var cmd = new SqlCommand(sql, conn, tx);
        if (audit is not null)
        {
            cmd.CommandText += """
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
                """;
            cmd.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
            cmd.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = audit.Timestamp;
        }
        Bind(cmd, key);
        cmd.Parameters.Add("@expectedSubject", SqlDbType.NVarChar, 2000).Value = expectedSubject;
        cmd.Parameters.Add("@mainNumber", SqlDbType.NVarChar, 200).Value = key.MainNumber;
        cmd.Parameters.Add("@initial", SqlDbType.NVarChar, 512).Value = SqlServerKsInitialCosts.Key(key.AgreementId);
        cmd.Parameters.Add("@opening", SqlDbType.NVarChar, 512).Value =
            SqlServerKsContractScope.OpeningKey(key.ObjectId, key.MainNumber.Trim());
        cmd.Parameters.Add("@ks3", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.Key(key.AgreementId);
        cmd.Parameters.Add("@order", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.OrderKey(key.AgreementId);
        cmd.Parameters.Add("@deductions", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.OptionalDeductionsKey(key.AgreementId);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(0)) return null;
        var result = new Native(reader.GetString(0), Enumerable.Range(1, reader.FieldCount - 1).Select(i =>
        {
            var value = reader.IsDBNull(i) ? null : reader.GetValue(i);
            return SqlWriteValue.From(value is byte[] bytes ? Convert.ToHexString(bytes) : value);
        }).ToArray());
        if (reader.Read()) throw new DBConcurrencyException("Неоднозначный договор.");
        if (audit is not null)
        {
            if (!reader.NextResult()) throw new DBConcurrencyException("Не подтверждён аудит договора.");
            SqlServerWorkspace.RequireExactWorkspaceAudit(reader, audit);
        }
        else if (reader.NextResult()) throw new DBConcurrencyException("Неоднозначный договор.");
        return result;
    }

    private static void Bind(SqlCommand cmd, Original key)
    {
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = key.AgreementId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = key.ObjectId;
        cmd.Parameters.Add("@main", SqlDbType.BigInt).Value = key.MainId;
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        if (!ReviewedShape(conn, tx, default) || Read(conn, tx, original, original.Subject, write: true) is not { } before ||
            !StringComparer.Ordinal.Equals(before.Subject, original.Subject))
            throw new SqlWriteDependencyException("Предмет, владелец или состав договора изменились.");
        using (var cmd = new SqlCommand("""
            UPDATE dbo.agreements SET subject=@desired
            WHERE id=@agreement AND object_id=@object AND archived=0
              AND DATALENGTH(subject)=DATALENGTH(@original)
              AND CONVERT(varbinary(4000),subject)=CONVERT(varbinary(4000),@original);
            SELECT CONVERT(int,@@ROWCOUNT);
            """, conn, tx))
        {
            Bind(cmd, original);
            cmd.Parameters.Add("@desired", SqlDbType.NVarChar, 2000).Value = desired;
            cmd.Parameters.Add("@original", SqlDbType.NVarChar, 2000).Value = original.Subject;
            if (SqlInteger.RequireInt32(cmd.ExecuteScalar()) != 1)
                throw new DBConcurrencyException("Предмет договора изменился.");
        }
        var audit = SqlServerWorkspace.LogOwnedAgreementSubject(conn, tx, original.ObjectId);
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)]);
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        var terminal = Read(conn, tx, original, desired, write: true, audit: audit);
        if (terminal is null || !StringComparer.Ordinal.Equals(terminal.Subject, desired) ||
            !terminal.Collateral.SequenceEqual(before.Collateral))
            throw new DBConcurrencyException("Запись предмета или состав договора не подтверждены.");
        return receipt;
    }
}
