using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// KS prints read the legal-card signer live. Write only the selected
// printed field after proving the whole affected legal scope has no signed acts.
internal sealed class SqlKsCustomerSignerCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_ks_customer_signer";
    internal const int MaxNameLength = 255;
    private const int NativeMaxNameLength = 2000;
    internal enum Field { Name, Position, Organization }
    internal sealed record TextField(string Value, int MaxLength);
    internal sealed record Basis(Guid Epoch, long DocumentId, long ObjectId, long AgreementId,
        string? Number, string? AnnexNumber, string LegalVersion, string CustomerName,
        TextField? Position = null, TextField? Organization = null)
    {
        internal TextField? Get(Field field) => field switch
        {
            Field.Name => new(CustomerName, MaxNameLength),
            Field.Position => Position,
            Field.Organization => Organization,
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        internal Basis With(Field field, string value) => field switch
        {
            Field.Name => this with { CustomerName = value },
            Field.Position => this with { Position = Position! with { Value = value } },
            Field.Organization => this with { Organization = Organization! with { Value = value } },
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }

    private sealed record Native(Basis Basis, IReadOnlyList<SqlWriteValue> LegalValues);
    private sealed record Shape(ReadOnlyReason Reason, int? PositionWidth, int? OrganizationWidth);

    // All identifiers used in dynamic SQL come from this closed map, never from a control or caller-supplied SQL.
    private static (string Column, int NativeOrdinal, string Label) Address(Field field) => field switch
    {
        Field.Name => ("cust_name", 13, "ФИО подписанта заказчика"),
        Field.Position => ("cust_post", 12, "должность подписанта заказчика"),
        Field.Organization => ("cust_org", 11, "организация подписанта заказчика"),
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal enum ReadOnlyReason
    {
        None, UnreviewedSqlShape, DocumentIndexNotProved, ActIndexNotProved, AdapterNotEnabled, ContractNotEligible
    }

    private readonly Basis original;
    private readonly Field field;
    internal Field SelectedField => this.field;
    internal string FieldLabel => Address(this.field).Label;
    private Basis? witnessed;
    private readonly SqlOwnedAgreementSubjectCommand.Original? card;
    public string Kind => FixtureKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }

    private SqlKsCustomerSignerCommand(string nonce, Basis basis, Field field, string wanted, Guid operation, Guid session,
        SqlOwnedAgreementSubjectCommand.Original? card = null)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            basis.Epoch == Guid.Empty || basis.DocumentId <= 0 || basis.ObjectId <= 0 || basis.AgreementId <= 0 ||
            !IsVersion(basis.LegalVersion) || basis.Get(field)?.Value is not { Length: <= NativeMaxNameLength } originalText)
            throw new SqlWriteDependencyException("Не подтверждён юридический договор для реквизитов КС.");
        FixtureNonce = nonce;
        original = basis;
        this.field = field;
        this.card = card;
        if (card is not null && !MatchesCard(basis,card))
            throw new SqlWriteDependencyException("Не подтверждён общий владелец подписанта и юридической карточки.");
        var target = new SqlWriteTarget(SqlWriteEntity.Agreement, basis.AgreementId, Address(field).Column);
        // Keep the existing owner evidence shape for deployed journal/admission entries.
        var owner = new { basis.Epoch, basis.DocumentId, basis.ObjectId, basis.AgreementId,
            basis.Number, basis.AnnexNumber, basis.LegalVersion, CustomerName = "" };
        var authority = new SqlWriteExpectation(new(SqlWriteEntity.Agreement, basis.AgreementId, "ks_customer_signer_owner"),
            SqlWriteValue.From(SqlActSignatureCommand.Digest(owner)));
        Intent = new(operation, session, FixtureKind,
            [new(target, SqlWriteValue.From(originalText), SqlWriteValue.From(wanted))],
            card is null ? [authority] : [authority,new(new(SqlWriteEntity.Agreement,card.AgreementId,"customer_address"),SqlWriteValue.From(card.Subject))],
            protocolEpoch: basis.Epoch);
    }

    private static bool IsVersion(string value) =>
        value is { Length: 16 } && value.All(ch => ch is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static SqlKsCustomerSignerCommand? Create(string nonce, Basis basis, string wanted, Guid operation, Guid session,
        Field field = Field.Name)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var value = basis.Get(field) ?? throw new SqlWriteDependencyException("Не подтверждено поле подписанта КС.");
        if (wanted.Length > value.MaxLength)
            throw new ArgumentException($"Поле «{Address(field).Label}»: не более {value.MaxLength} символов.");
        return value.Value == wanted ? null : new(nonce, basis, field, wanted, operation, session);
    }

    internal static bool MatchesCard(Basis? basis,SqlOwnedAgreementSubjectCommand.Original? card) =>
        basis is {AnnexNumber:""} && card is {Address:true,RowVersion:not null} &&
        basis.Epoch==card.Epoch && basis.AgreementId==card.AgreementId && basis.ObjectId==card.ObjectId &&
        basis.DocumentId==card.MainId && basis.Number==card.MainNumber && basis.LegalVersion==card.RowVersion;

    internal static SqlKsCustomerSignerCommand CreateCardSigner(string nonce,Basis basis,
        SqlOwnedAgreementSubjectCommand.Original card,Field field,string wanted,Guid operation,Guid session)
    {
        if (!MatchesCard(basis,card) || basis.Get(field) is not { } native || wanted is null ||
            wanted.Length>native.MaxLength || wanted==native.Value)
            throw new SqlWriteDependencyException("Нет допустимого изменения поля подписанта.");
        return new(nonce,basis,field,wanted,operation,session,card);
    }

    internal bool MatchesCardReadback(Guid session,SqlWriteExecutionResult result,Basis? current,
        SqlOwnedAgreementSubjectCommand.Original? displayed) =>
        card is not null && MatchesReadback(session,result,current) && MatchesCard(current,displayed) &&
        displayed==(card with {RowVersion=current!.LegalVersion});

    // Only the SQL adapter can witness the produced rowversion. A journal
    // acknowledgment alone neither gives that token nor authorizes Undo.
    internal bool MatchesReadback(Guid session, SqlWriteExecutionResult result, Basis? editable) =>
        SqlWriteReceipt.IsConfirmed(session, Intent, result) && WitnessMatches(witnessed, editable);

    internal static bool WitnessMatches(Basis? terminal, Basis? reread) =>
        terminal is not null && terminal == reread;

    internal SqlKsCustomerSignerCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation)
    {
        var change = SqlWriteReceipt.RequireConfirmed(session, Intent, result).Changes.Single();
        if (operation == Intent.OperationId || witnessed is not { } exact || exact.Get(field)?.Value != (string?)change.After.Value)
            throw new InvalidOperationException("Нет точного подтверждённого изменения подписанта для отмены.");
        // The inverse must CAS against the rowversion produced by this write,
        // not the old token or a fresh peer-provided baseline. Restore the exact
        // old native value, which can exceed the current UI entry limit.
        return new(FixtureNonce, exact, field, (string)change.Before.Value!, operation, session,
            card is null ? null : card with {RowVersion=exact.LegalVersion});
    }

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Ожидалось изменение одного подтверждённого подписанта.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        var locks=new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement, original.AgreementId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, original.DocumentId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(intent.Changes.Single().Target, SqlWriteLockMode.Exclusive)
        };
        if (card is not null)
        {
            locks.Add(new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared));
            locks.Add(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Agreement,card.AgreementId,"customer_address"),SqlWriteLockMode.Shared));
        }
        return new(locks);
    }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Customer signer editing requires terminal proof after journal.");

    internal static (Basis? Editable, ReadOnlyReason Reason) Capture(SqlConnection conn, SqlTransaction tx,
        Guid epoch, long document, long obj, long agreement, SqlServerKsRequisites.Values displayed, CancellationToken token)
    {
        var shape = ReviewShape(conn, tx, token);
        if (shape.Reason != ReadOnlyReason.None) return (null, shape.Reason);
        try
        {
            var basis = Read(conn, tx, epoch, document, obj, agreement, shape, false, token)?.Basis;
            return basis is not null && basis.CustomerName == displayed.CustomerName &&
                (basis.Position is null || basis.Position.Value == displayed.CustomerPosition) &&
                (basis.Organization is null || basis.Organization.Value == displayed.CustomerOrganization)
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

    private static Shape ReviewShape(SqlConnection conn, SqlTransaction tx, CancellationToken token)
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
            ), reviewed_signer_fields AS (
                SELECT name, CONVERT(int,max_length)/2 AS width FROM sys.columns
                WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U') AND name IN (N'cust_name',N'cust_post',N'cust_org')
                  AND system_type_id=TYPE_ID(N'nvarchar') AND user_type_id=system_type_id
                  AND max_length IN (510,4000) AND is_nullable=0 AND is_computed=0
            )
            SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM reviewed_signer_fields WHERE name=N'cust_name')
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
              ELSE {(int)ReadOnlyReason.None} END,
              (SELECT width FROM reviewed_signer_fields WHERE name=N'cust_post'),
              (SELECT width FROM reviewed_signer_fields WHERE name=N'cust_org');
            """, conn, tx);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) return new(ReadOnlyReason.UnreviewedSqlShape, null, null);
        var shape = new Shape((ReadOnlyReason)r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1),
            r.IsDBNull(2) ? null : r.GetInt32(2));
        if (r.Read() || r.NextResult()) throw new DBConcurrencyException("Неоднозначная структура полей подписанта.");
        return shape;
    }

    private static Native? Read(SqlConnection conn, SqlTransaction tx, Guid epoch, long document, long obj, long agreement,
        Shape shape, bool write, CancellationToken token = default)
    {
        var update = write ? " WITH(UPDLOCK,HOLDLOCK)" : "";
        var shared = write ? " WITH(HOLDLOCK)" : "";
        var range = write ? " WITH(FORCESEEK,HOLDLOCK)" : " WITH(FORCESEEK)";
        var archive = write ? SqlServerWorkspace.KpArchiveExistsForContractSql : SqlServerWorkspace.KpArchiveExistsInSnapshotSql;
        var collateral = write ? "," + SqlEmptyObjectAgreementCreate.NativeColumns : "";
        var position = shape.PositionWidth is null ? "NULL" : "a.cust_post";
        var organization = shape.OrganizationWidth is null ? "NULL" : "a.cust_org";
        // The first complete scope is the standalone ordinary MAIN. Refuse
        // siblings rather than assume that a partial/filtered display lists
        // every derived or attached legal record which the signer would affect.
        using var cmd = new SqlCommand($$"""
            SELECT c.number,c.annex_number,{{SqlSectionOrderOriginal.AgreementVersionHexSqlForA}},a.cust_name,{{position}},{{organization}}{{collateral}}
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
            r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetString(3),
            shape.PositionWidth is { } p ? new(r.GetString(4), p) : null,
            shape.OrganizationWidth is { } o ? new(r.GetString(5), o) : null);
        var values = write ? SqlEmptyObjectAgreementCreate.ReadNativeValues(r, 6) : [];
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
        if (card is not null) SqlOwnedAgreementSubjectCommand.RequireSignerCard(conn,tx,card,original.LegalVersion);
        var shape = ReviewShape(conn, tx, default);
        Native? Current() => Read(conn, tx, original.Epoch, original.DocumentId, original.ObjectId, original.AgreementId, shape, true);
        if (shape.Reason != ReadOnlyReason.None || Current() is not { } before || before.Basis != original)
            throw new SqlWriteDependencyException("Подписант, договор или статус КС изменились. Откройте окно заново.");
        var change = intent.Changes.Single();
        var (column, nativeOrdinal, label) = Address(field);
        using var cmd = new SqlCommand($"""
            DECLARE @written table(version binary(8) NOT NULL);
            UPDATE dbo.agreements SET {column}=@desired
            OUTPUT inserted.row_version INTO @written(version)
            WHERE id=@agreement AND object_id=@object AND archived=0 AND row_version=@oldVersion
              AND DATALENGTH({column})=DATALENGTH(@original)
              AND CONVERT(varbinary(4000),{column})=CONVERT(varbinary(4000),@original);
            SELECT CONVERT(varchar(16), version, 2) FROM @written;
            """, conn, tx);
        Bind(cmd, original.DocumentId, original.ObjectId, original.AgreementId);
        cmd.Parameters.Add("@oldVersion", SqlDbType.Binary, 8).Value = Convert.FromHexString(original.LegalVersion);
        cmd.Parameters.Add("@original", SqlDbType.NVarChar, NativeMaxNameLength).Value = original.Get(field)!.Value;
        cmd.Parameters.Add("@desired", SqlDbType.NVarChar, NativeMaxNameLength).Value = change.Desired.Value!;
        string newVersion;
        using (var written = cmd.ExecuteReader())
        {
            if (!written.Read() || written.GetString(0) is not { } version || !IsVersion(version) ||
                version == original.LegalVersion || written.Read() || written.NextResult())
                throw new DBConcurrencyException("Запись подписанта не подтверждена.");
            newVersion = version;
        }
        var audit = SqlServerWorkspace.LogKsCustomerSigner(conn, tx, original.DocumentId, original.ObjectId, label);
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, SqlWriteValue.From(before.Basis.Get(field)!.Value), change.Desired)]);
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);

        var expected = original.With(field, (string)change.Desired.Value!) with { LegalVersion = newVersion };
        // Prove all unchanged legal-card fields after journal as well as the
        // same exact owner/absence assumptions. Never derive success from OUTPUT.
        var expectedLegalValues = before.LegalValues.ToArray();
        expectedLegalValues[nativeOrdinal] = change.Desired; // Address uses SqlEmptyObjectAgreementCreate.NativeColumns order.
        if (card is not null) SqlOwnedAgreementSubjectCommand.RequireSignerCard(conn,tx,card,newVersion);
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
    internal static WorkspaceAuditEvidence LogKsCustomerSigner(SqlConnection conn, SqlTransaction tx, long doc, long obj, string field) =>
        Log(conn, tx, "object", obj, "ks_requisites", "Обновлено поле «" + field + "» для КС-2 / КС-3",
            doc, obj, captureExact: true) ?? throw new DBConcurrencyException("Не получена запись аудита.");
}
