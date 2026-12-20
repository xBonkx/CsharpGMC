using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// KS prints read the legal-card signer live. Write only this column, and
// only after proving the whole affected legal scope has no signed acts.
internal sealed class SqlKsCustomerSignerCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_ks_customer_signer";
    internal const int MaxNameLength = 255;
    private const int NativeMaxNameLength = 2000;
    internal sealed record Basis(Guid Epoch, long DocumentId, long ObjectId, long AgreementId,
        string? Number, string? AnnexNumber, string LegalVersion, string CustomerName);
    private sealed record Native(Basis Basis, IReadOnlyList<SqlWriteValue> LegalValues);

    internal enum ReadOnlyReason
    {
        None, UnreviewedSqlShape, DocumentIndexNotProved, ActIndexNotProved, AdapterNotEnabled, ContractNotEligible
    }

    private readonly Basis original;
    private Basis? witnessed;
    public string Kind => FixtureKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }

    private SqlKsCustomerSignerCommand(string nonce, Basis basis, string wanted, Guid operation, Guid session)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            basis.Epoch == Guid.Empty || basis.DocumentId <= 0 || basis.ObjectId <= 0 || basis.AgreementId <= 0 ||
            !IsVersion(basis.LegalVersion) || basis.CustomerName is not { Length: <= NativeMaxNameLength })
            throw new SqlWriteDependencyException("Не подтверждён юридический договор для реквизитов КС.");
        FixtureNonce = nonce;
        original = basis;
        var target = new SqlWriteTarget(SqlWriteEntity.Agreement, basis.AgreementId, "cust_name");
        Intent = new(operation, session, FixtureKind,
            [new(target, SqlWriteValue.From(basis.CustomerName), SqlWriteValue.From(wanted))],
            [new(new(SqlWriteEntity.Agreement, basis.AgreementId, "ks_customer_signer_owner"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(basis with { CustomerName = "" })))],
            protocolEpoch: basis.Epoch);
    }

    private static bool IsVersion(string value) =>
        value is { Length: 16 } && value.All(ch => ch is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static SqlKsCustomerSignerCommand? Create(string nonce, Basis basis, string wanted, Guid operation, Guid session)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        if (wanted.Length > MaxNameLength) throw new ArgumentException("ФИО подписанта: не более 255 символов.");
        return basis.CustomerName == wanted ? null : new(nonce, basis, wanted, operation, session);
    }

    // Only the SQL adapter can witness the produced rowversion. A journal
    // acknowledgment alone neither gives that token nor authorizes Undo.
    internal bool MatchesReadback(Guid session, SqlWriteExecutionResult result, Basis? editable) =>
        SqlWriteReceipt.IsConfirmed(session, Intent, result) && WitnessMatches(witnessed, editable);

    internal static bool WitnessMatches(Basis? terminal, Basis? reread) =>
        terminal is not null && terminal == reread;

    internal SqlKsCustomerSignerCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation)
    {
        var change = SqlWriteReceipt.RequireConfirmed(session, Intent, result).Changes.Single();
        if (operation == Intent.OperationId || witnessed is not { } exact || exact.CustomerName != (string?)change.After.Value)
            throw new InvalidOperationException("Нет точного подтверждённого изменения подписанта для отмены.");
        // The inverse must CAS against the rowversion produced by this write,
        // not the old token or a fresh peer-provided baseline. Restore the exact
        // old native value, which can exceed the current UI entry limit.
        return new(FixtureNonce, exact, (string)change.Before.Value!, operation, session);
    }

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Ожидалось изменение одного подтверждённого подписанта.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        return new([
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement, original.AgreementId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, original.DocumentId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(intent.Changes.Single().Target, SqlWriteLockMode.Exclusive)]);
    }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Customer signer editing requires terminal proof after journal.");

    internal static (Basis? Editable, ReadOnlyReason Reason) Capture(SqlConnection conn, SqlTransaction tx,
        Guid epoch, long document, long obj, long agreement, string displayed, CancellationToken token)
    {
        var shape = ReviewShape(conn, tx, token);
        if (shape != ReadOnlyReason.None) return (null, shape);
        try
        {
            var basis = Read(conn, tx, epoch, document, obj, agreement, false, token)?.Basis;
            return basis is not null && basis.CustomerName == displayed
                ? (basis, ReadOnlyReason.None) : (null, ReadOnlyReason.ContractNotEligible);
        }
        catch (SqlException error) when (!token.IsCancellationRequested && error.Errors.Count > 0 &&
            error.Errors.Cast<SqlError>().All(e => SqlKsSitePartCommand.UnsupportedEditProjection(e.Number)))
        {
            // Only optional editing can fall back. The normal owned print read
            // still returned the authoritative, guarded view of the requisites.
            return (null, ReadOnlyReason.UnreviewedSqlShape);
        }
    }

    private static ReadOnlyReason ReviewShape(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        // One result from the same existing catalog check. No extra SQL
        // statement or probing elsewhere to explain an unavailable edit.
        using var cmd = new SqlCommand($"""
            WITH reviewed_leading_keys AS (
                SELECT i.object_id,c.name
                FROM sys.indexes i JOIN sys.index_columns k
                    ON i.object_id=k.object_id AND i.index_id=k.index_id AND k.key_ordinal=1
                  JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.type IN (1,2) AND i.is_disabled=0 AND i.is_hypothetical=0
                  AND i.has_filter=0 AND i.allow_row_locks=1 AND c.is_computed=0
                  AND c.system_type_id=c.user_type_id AND c.system_type_id=TYPE_ID(N'bigint')
            )
            SELECT CASE WHEN NOT EXISTS(
                SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U') AND name=N'cust_name'
                  AND system_type_id=TYPE_ID(N'nvarchar') AND user_type_id=system_type_id
                  AND max_length IN (510,4000) AND is_nullable=0 AND is_computed=0)
              OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U')
                  AND name=N'row_version' AND system_type_id=TYPE_ID(N'timestamp') AND user_type_id=system_type_id
                  AND max_length=8 AND is_nullable=0)
              THEN {(int)ReadOnlyReason.UnreviewedSqlShape}
              WHEN NOT EXISTS (SELECT 1 FROM reviewed_leading_keys
                  WHERE object_id=OBJECT_ID(N'dbo.contracts',N'U') AND name=N'agreement_id')
              THEN {(int)ReadOnlyReason.DocumentIndexNotProved}
              WHEN NOT EXISTS (SELECT 1 FROM reviewed_leading_keys
                  WHERE object_id=OBJECT_ID(N'dbo.acts',N'U') AND name=N'contract_id')
              THEN {(int)ReadOnlyReason.ActIndexNotProved}
              ELSE {(int)ReadOnlyReason.None} END;
            """, conn, tx);
        return (ReadOnlyReason)SqlInteger.RequireInt32(SqlReadCancellation.Scalar(cmd, token));
    }

    private static Native? Read(SqlConnection conn, SqlTransaction tx, Guid epoch, long document, long obj, long agreement,
        bool write, CancellationToken token = default)
    {
        var update = write ? " WITH(UPDLOCK,HOLDLOCK)" : "";
        var shared = write ? " WITH(HOLDLOCK)" : "";
        var range = write ? " WITH(FORCESEEK,HOLDLOCK)" : " WITH(FORCESEEK)";
        var archive = write ? SqlServerWorkspace.KpArchiveExistsForContractSql : SqlServerWorkspace.KpArchiveExistsInSnapshotSql;
        var collateral = write ? "," + SqlEmptyObjectAgreementCreate.NativeColumns : "";
        // The first complete scope is the standalone ordinary MAIN. Refuse
        // siblings rather than assume that a partial/filtered display lists
        // every derived or attached legal record which the signer would affect.
        using var cmd = new SqlCommand($$"""
            SELECT c.number,c.annex_number,CONVERT(varchar(16),a.row_version,2),a.cust_name{{collateral}}
            FROM dbo.agreements a{{update}}
            JOIN dbo.objects o{{shared}} ON o.id=a.object_id AND o.archived=0
            JOIN dbo.contracts c{{shared}} ON c.id=@doc AND c.agreement_id=a.id AND c.object_id=o.id
            WHERE a.id=@agreement AND a.object_id=@object AND a.archived=0 AND c.locked=0
              AND DATALENGTH(c.kind)=8 AND c.kind COLLATE Latin1_General_100_BIN2=N'main'
              AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_rest=0
              AND NOT {{archive}}
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts peer{{range}} WHERE peer.agreement_id=a.id AND peer.id<>c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts act{{range}} WHERE act.contract_id=c.id AND (act.signed IS NULL OR act.signed<>0))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links m{{shared}} WHERE m.document_id=c.id AND m.agreement_id<>a.id);
            """, conn, tx);
        Bind(cmd, document, obj, agreement);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) return null;
        var basis = new Basis(epoch, document, obj, agreement, r.IsDBNull(0) ? null : r.GetString(0),
            r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetString(3));
        var values = write ? SqlEmptyObjectAgreementCreate.ReadNativeValues(r, 4) : [];
        if (r.Read() || r.NextResult()) throw new DBConcurrencyException("Неоднозначный договор для подписанта.");
        return new(basis, values);
    }

    private static void Bind(SqlCommand cmd, long document, long obj, long agreement)
    {
        cmd.Parameters.Add("@doc", SqlDbType.BigInt).Value = document;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = obj;
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreement;
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        witnessed = null;
        Native? Current() => Read(conn, tx, original.Epoch, original.DocumentId, original.ObjectId, original.AgreementId, true);
        if (ReviewShape(conn, tx, default) != ReadOnlyReason.None || Current() is not { } before || before.Basis != original)
            throw new SqlWriteDependencyException("Подписант, договор или статус КС изменились. Откройте окно заново.");
        var change = intent.Changes.Single();
        using var cmd = new SqlCommand("""
            DECLARE @written table(version binary(8) NOT NULL);
            UPDATE dbo.agreements SET cust_name=@desired
            OUTPUT inserted.row_version INTO @written(version)
            WHERE id=@agreement AND object_id=@object AND archived=0 AND row_version=@oldVersion
              AND DATALENGTH(cust_name)=DATALENGTH(@original)
              AND CONVERT(varbinary(4000),cust_name)=CONVERT(varbinary(4000),@original);
            SELECT CONVERT(varchar(16), version, 2) FROM @written;
            """, conn, tx);
        Bind(cmd, original.DocumentId, original.ObjectId, original.AgreementId);
        cmd.Parameters.Add("@oldVersion", SqlDbType.Binary, 8).Value = Convert.FromHexString(original.LegalVersion);
        cmd.Parameters.Add("@original", SqlDbType.NVarChar, NativeMaxNameLength).Value = original.CustomerName;
        cmd.Parameters.Add("@desired", SqlDbType.NVarChar, NativeMaxNameLength).Value = change.Desired.Value!;
        string newVersion;
        using (var written = cmd.ExecuteReader())
        {
            if (!written.Read() || written.GetString(0) is not { } version || !IsVersion(version) ||
                version == original.LegalVersion || written.Read() || written.NextResult())
                throw new DBConcurrencyException("Запись подписанта не подтверждена.");
            newVersion = version;
        }
        var audit = SqlServerWorkspace.LogKsCustomerSigner(conn, tx, original.DocumentId, original.ObjectId);
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, SqlWriteValue.From(before.Basis.CustomerName), change.Desired)]);
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);

        var expected = original with { CustomerName = (string)change.Desired.Value!, LegalVersion = newVersion };
        // Prove all unchanged legal-card fields after journal as well as the
        // same exact owner/absence assumptions. Never derive success from OUTPUT.
        var expectedLegalValues = before.LegalValues.ToArray();
        expectedLegalValues[13] = change.Desired; // cust_name in SqlEmptyObjectAgreementCreate.NativeColumns
        var after = Current();
        if (after is null || after.Basis != expected || !after.LegalValues.SequenceEqual(expectedLegalValues))
            throw new DBConcurrencyException("После сохранения изменились подписант или договор.");
        using var log = new SqlCommand("SELECT id,[user],entity,entity_id,action,details,contract_id,object_id "
            + "FROM dbo.change_log WHERE id=@audit AND ts=@ts", conn, tx);
        log.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
        log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = audit.Timestamp;
        using var reader = log.ExecuteReader();
        SqlServerWorkspace.RequireExactWorkspaceAudit(reader, audit);
        witnessed = after.Basis;
        return receipt;
    }
}

public static partial class SqlServerWorkspace
{
    internal static WorkspaceAuditEvidence LogKsCustomerSigner(SqlConnection conn, SqlTransaction tx, long doc, long obj) =>
        Log(conn, tx, "object", obj, "ks_requisites", "Обновлено ФИО подписанта заказчика для КС-2 / КС-3",
            doc, obj, captureExact: true) ?? throw new DBConcurrencyException("Не получена запись аудита.");
}
