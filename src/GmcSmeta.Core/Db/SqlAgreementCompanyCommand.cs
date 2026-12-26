using System.Data;
using Microsoft.Data.SqlClient;
using Header = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.Core.Db;

// The legal contractor is independent of the estimate company and its VAT.
internal sealed class SqlAgreementCompanyCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_agreement_company";
    public string Kind => FixtureKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    internal sealed record Contractor(long? Id, string? Full, string? Post, string? Name)
    {
        internal static Contractor From(SqlServerAgreements.Company c) =>
            new(c.Id, string.IsNullOrWhiteSpace(c.FullName) ? c.Name : c.FullName, c.Position, c.Signer);
    }
    internal sealed record Basis(Guid Epoch, long ObjectId, long AgreementId, string Version, string Family, Contractor Value);
    private readonly Basis original;
    private readonly Contractor desired;
    private readonly SqlServerAgreements.Company? selection;
    private Basis? witnessed;

    internal SqlAgreementCompanyCommand(string nonce, Basis basis, SqlServerAgreements.Company company, Guid session)
        : this(nonce, basis, Contractor.From(company), company, session) { }

    private SqlAgreementCompanyCommand(string nonce, Basis basis, Contractor next, SqlServerAgreements.Company? company, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || basis.Value.Id == next.Id || next.Id is <= 0 ||
            next.Full?.Length > 2000 || next.Post?.Length > 2000 || next.Name?.Length > 2000)
            throw new SqlWriteDependencyException("Недопустимые реквизиты подрядчика.");
        FixtureNonce = nonce;
        original = basis;
        desired = next;
        selection = company;
        SqlWriteTarget Target(string field) => new(SqlWriteEntity.Agreement, basis.AgreementId, field);
        var changes = new List<SqlWriteChange>();
        void Add(string field, object? before, object? after)
        {
            if (!Equals(before, after)) changes.Add(new(Target(field), SqlWriteValue.From(before), SqlWriteValue.From(after)));
        }
        Add("company_id", basis.Value.Id, next.Id);
        Add("contractor_full", basis.Value.Full, next.Full);
        Add("contractor_post", basis.Value.Post, next.Post);
        Add("contractor_name", basis.Value.Name, next.Name);
        var operation = Guid.NewGuid();
        Intent = new(operation, session, Kind, changes,
            [new(Target("contractor_owner"), SqlWriteValue.From(SqlActSignatureCommand.Digest(new { basis, company })))],
            atomicGroupId: operation, protocolEpoch: basis.Epoch);
    }

    internal bool CanUndo(Guid session, SqlWriteExecutionResult result, Basis? current) =>
        witnessed is not null && witnessed == current && SqlWriteReceipt.IsConfirmed(session, Intent, result);

    internal SqlAgreementCompanyCommand Inverse(Guid session, SqlWriteExecutionResult result, Basis? current) =>
        CanUndo(session, result, current) ? new(FixtureNonce, witnessed!, original.Value, null, session)
            : throw new SqlWriteDependencyException("Карточка изменилась после смены подрядчика.");

    internal static Basis? Capture(SqlConnection conn, SqlTransaction tx, SqlServerWorkspace.AgreementCardSnapshot card,
        SqlWriteFeedCursor cursor, CancellationToken token)
    {
        if (cursor.IsPartial || card.SelectedLegal is not { } legal || card.RequiresLegalSelection) return null;
        using var cmd = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
              AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements')
                  AND name=N'row_version' AND system_type_id=TYPE_ID(N'timestamp') AND is_nullable=0)
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements')
                  AND name IN (N'contractor_full',N'contractor_post',N'contractor_name')
                  AND system_type_id=TYPE_ID(N'nvarchar') AND is_computed=0) = 3
              AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)
            """, conn, tx);
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = FixtureKind;
        using var registration = SqlReadCancellation.Register(cmd, token);
        if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd, token)) != 1 ||
            !Header.NumberIndexesPresent(conn, tx, token, linked:true)) return null;
        var basis = Read(conn, tx, cursor.ProtocolEpoch, legal.ObjectId, legal.Id, false, token);
        return basis is not null && basis.Value.Id == legal.CompanyId &&
            basis.Value.Full?.Length is not > 2000 && basis.Value.Post?.Length is not > 2000 && basis.Value.Name?.Length is not > 2000 &&
            (basis.Value.Full ?? "") == legal.ContractorFull && (basis.Value.Post ?? "") == legal.ContractorPosition &&
            (basis.Value.Name ?? "") == legal.ContractorName ? basis : null;
    }

    private static Basis? Read(SqlConnection conn, SqlTransaction tx, Guid epoch, long objectId, long legalId,
        bool write, CancellationToken token)
    {
        var family = Header.ReadFamily(conn, tx, objectId, legalId, null, write, token);
        if (family is null) return null;
        var hold = write ? " WITH(HOLDLOCK)" : "";
        var own = write ? " WITH(UPDLOCK,HOLDLOCK)" : "";
        using var cmd = new SqlCommand($$"""
            SELECT {{SqlSectionOrderOriginal.AgreementVersionHexSqlForA}},a.company_id,a.contractor_full,a.contractor_post,a.contractor_name
            FROM dbo.agreements a{{own}} JOIN dbo.objects o{{hold}} ON o.id=a.object_id AND o.archived=0
            WHERE a.id=@id AND a.object_id=@object AND a.archived=0
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = legalId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read() || r.IsDBNull(0) || r.GetString(0).Length != 16) return null;
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        var result = new Basis(epoch, objectId, legalId, r.GetString(0), family,
            new(r.IsDBNull(1) ? null : SqlInteger.ReadInt64(r, 1), Text(2), Text(3), Text(4)));
        return r.Read() ? null : result;
    }

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint) throw new ArgumentException("Изменился запрос смены подрядчика.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        return new([
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement, original.AgreementId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            .. intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))]);
    }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Смена подрядчика требует сверки после журнала.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        Basis? Current() => Read(conn, tx, original.Epoch, original.ObjectId, original.AgreementId, true, default);
        void CheckCompany()
        {
            if (desired.Id is not long id) return;
            var row = SqlServerAgreements.Companies(conn, tx, lockCompany:id).SingleOrDefault();
            if (row is null || selection is not null && selection != row)
                throw new SqlWriteDependencyException("Подрядчик изменился в справочнике.");
        }
        if (Current() != original) throw new SqlWriteDependencyException("Изменились реквизиты или состав договора.");
        CheckCompany();
        using var cmd = new SqlCommand("""
            DECLARE @out TABLE(v binary(8) NOT NULL);
            UPDATE dbo.agreements SET company_id=@company,contractor_full=@full,contractor_post=@post,contractor_name=@name
            OUTPUT inserted.row_version INTO @out(v)
            WHERE id=@id AND object_id=@object AND archived=0 AND row_version=CONVERT(binary(8),@version,2);
            SELECT CASE WHEN COUNT(*)=1 THEN MAX(CONVERT(varchar(16),v,2)) END FROM @out;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.AgreementId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
        cmd.Parameters.Add("@version", SqlDbType.VarChar,16).Value = original.Version;
        cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = (object?)desired.Id ?? DBNull.Value;
        void Text(string key, string? value) => cmd.Parameters.Add(key, SqlDbType.NVarChar, 2000).Value = (object?)value ?? DBNull.Value;
        Text("@full", desired.Full);
        Text("@post", desired.Post);
        Text("@name", desired.Name);
        if (cmd.ExecuteScalar() is not string version || version.Length != 16 || version == original.Version)
            throw new DBConcurrencyException("Версия договора изменилась.");
        SqlServerWorkspace.LogOwnedAgreementSubject(conn, tx, original.ObjectId);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        var expected = original with { Version = version, Value = desired };
        CheckCompany();
        if (Current() != expected) throw new DBConcurrencyException("Данные подрядчика после записи не совпали.");
        witnessed = expected;
        return receipt;
    }
}
