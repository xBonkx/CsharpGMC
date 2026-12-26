using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// This header command owns only the text on ONE document, not the shared
// signatories on the agreement, nor the description of the entire object.
internal sealed class SqlKsSitePartCommand : ISqlWriteAdapter
{
    internal const string HeaderKind = SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind;
    internal sealed record Basis(Guid Epoch, long DocumentId, long ObjectId, long AgreementId, string Kind,
        long? BaseId, string? Number, string? AnnexNumber, string LegalVersion, string? SitePart);
    private sealed record Native(Basis Basis, SqlWriteValue[] Controls);
    private readonly Basis original;
    public string Kind => HeaderKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }

    private SqlKsSitePartCommand(string nonce, Basis basis, SqlWriteIntent intent)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || basis.Epoch == Guid.Empty ||
            basis.DocumentId <= 0 || basis.ObjectId <= 0 || basis.AgreementId <= 0 ||
            basis.Kind switch { "main" => basis.BaseId.HasValue, "dop" => basis.BaseId is null or <= 0, _ => true } ||
            basis.LegalVersion is not { Length:16 } || basis.LegalVersion.Any(ch => !Uri.IsHexDigit(ch)) ||
            basis.SitePart is { Length: > 255 })
            throw new SqlWriteDependencyException("Не подтверждён заголовок приложения.");
        FixtureNonce = nonce;
        original = basis;
        Intent = intent;
    }

    internal static SqlKsSitePartCommand? Create(string nonce, Basis basis, string wanted, Guid operation, Guid session)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        if (wanted.Length > 255) throw new ArgumentException("Часть объекта не может быть длиннее 255 символов.");
        if ((basis.SitePart ?? "") == wanted) return null; // displayed empty is not permission to normalize SQL NULL
        var owner = basis with { SitePart = null };
        return new(nonce, basis, new SqlWriteIntent(operation,session,HeaderKind,
            [new(new(SqlWriteEntity.Contract,basis.DocumentId,"ks_site_part"),SqlWriteValue.From(basis.SitePart),SqlWriteValue.From(wanted))],
            [new(new(SqlWriteEntity.Contract,basis.DocumentId,"ks_site_owner"),SqlWriteValue.From(SqlActSignatureCommand.Digest(owner)))],
            protocolEpoch:basis.Epoch));
    }

    internal bool MatchesReadback(Guid session, SqlWriteExecutionResult result, Basis? editable) =>
        SqlWriteReceipt.IsConfirmed(session, Intent, result) && editable is not null &&
        editable == (original with { SitePart = (string?)Intent.Changes[0].Desired.Value });

    internal SqlKsSitePartCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation) =>
        new(FixtureNonce, original, SqlWriteUndoStep.FromConfirmed(session,Intent,result).CreateInverse(operation,HeaderKind));

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Ожидалось изменение части объекта выбранного приложения.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        return new([
            new(new(SqlWriteEntity.Object,original.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,original.DocumentId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,original.DocumentId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(intent.Changes[0].Target,SqlWriteLockMode.Exclusive)]);
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => RequireExact(intent);
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        throw new InvalidOperationException("Site part requires terminal evidence after journal.");

    internal static Basis? Capture(SqlConnection conn, SqlTransaction tx, Guid epoch, long documentId, long objectId,
        long agreementId, CancellationToken ct)
    {
        if (!ReviewedShape(conn,tx,ct)) return null;
        try
        {
            return Read(conn,tx,epoch,documentId,objectId,agreementId,false,ct)?.Basis;
        }
        catch (SqlException error) when (!ct.IsCancellationRequested && error.Errors.Count > 0 &&
            error.Errors.Cast<SqlError>().All(e => UnsupportedEditProjection(e.Number)))
        {
            // The owned read-only projection is already valid. This deployment cannot
            // execute the additional edit query. Never mask permissions, connectivity,
            // concurrency, cancellation or errors in the actual mutation.
            return null;
        }
    }

    internal static bool UnsupportedEditProjection(int sqlError) => sqlError is 207 or 208 or 8622;

    // FORCESEEK below must be possible without converting either membership key or
    // reading all contracts/acts. A deployment lacking native leading keys stays read-only.
    private static bool ReviewedShape(SqlConnection conn,SqlTransaction tx,CancellationToken ct)
    {
        using var cmd=new SqlCommand("""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.contracts',N'U')
              AND name=N'ks_site_part' AND user_type_id=TYPE_ID(N'nvarchar') AND system_type_id=user_type_id
              AND max_length=510 AND is_computed=0)
              AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U')
                AND name=N'row_version' AND system_type_id=TYPE_ID(N'timestamp') AND user_type_id=system_type_id
                AND max_length=8 AND is_nullable=0)
              AND NOT EXISTS (
              SELECT 1 FROM (VALUES (N'contracts',N'agreement_id'),(N'acts',N'contract_id')) AS required(tbl,col)
              WHERE NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k
                ON i.object_id=k.object_id AND i.index_id=k.index_id AND k.key_ordinal=1
                JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.'+required.tbl,N'U') AND i.type IN (1,2)
                AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.allow_row_locks=1
                AND c.name=required.col AND c.is_computed=0 AND c.system_type_id=c.user_type_id AND c.system_type_id=TYPE_ID(N'bigint')))
              THEN 1 ELSE 0 END;
            """,conn,tx);
        return SqlInteger.RequireInt32(SqlReadCancellation.Scalar(cmd,ct))==1;
    }

    private static Native? Read(SqlConnection conn,SqlTransaction tx,Guid epoch,long document,long owner,long agreement,
        bool write,CancellationToken ct=default)
    {
        string row = write ? " WITH(UPDLOCK,HOLDLOCK)" : "", shared = write ? " WITH(HOLDLOCK)" : "",
            range = write ? " WITH(FORCESEEK,HOLDLOCK)" : " WITH(FORCESEEK)";
        var archive = write ? SqlServerWorkspace.KpArchiveExistsForContractSql : SqlServerWorkspace.KpArchiveExistsInSnapshotSql;
        var controls = write ? """
            ,c.name,c.[date],c.vat_rate,c.smr_amount,c.transport_amount,c.declared_material,c.declared_total,
             c.source_file,c.source_sheet,c.[order],c.created_at,c.company_id,c.smr_mode,c.smr_percent,c.note,
             c.kp_phase,c.stage_no,c.stage_sum,c.form,c.m2_mode,c.pnr_amount,c.transport_cost,c.transport_note,
             c.pnr_cost,c.consumables_cost,c.other_cost,c.reserve_cost,c.locked_by,c.locked_at,c.discount_percent
            """ : "";
        using var cmd=new SqlCommand($$"""
            SELECT c.kind,c.base_contract_id,c.number,c.annex_number,{{SqlSectionOrderOriginal.AgreementVersionHexSql}},c.ks_site_part{{controls}}
            FROM dbo.contracts c{{row}} JOIN dbo.agreements g{{shared}} ON g.id=c.agreement_id AND g.object_id=c.object_id
            JOIN dbo.objects o{{shared}} ON o.id=c.object_id
            WHERE c.id=@id AND c.object_id=@owner AND g.id=@agreement AND g.archived=0 AND o.archived=0
              AND c.locked=0 AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_rest=0 AND NOT {{archive}}
              AND (c.note IS NULL OR DATALENGTH(c.note)<=65536) AND (c.transport_note IS NULL OR DATALENGTH(c.transport_note)<=65536)
              AND ((DATALENGTH(c.kind)=8 AND c.kind COLLATE Latin1_General_100_BIN2=N'main' AND c.base_contract_id IS NULL)
                 OR (DATALENGTH(c.kind)=6 AND c.kind COLLATE Latin1_General_100_BIN2=N'dop' AND EXISTS(
                     SELECT 1 FROM dbo.contracts b{{shared}} WHERE b.id=c.base_contract_id AND b.object_id=o.id
                     AND b.agreement_id=g.id AND b.kind COLLATE Latin1_General_100_BIN2=N'main' AND DATALENGTH(b.kind)=8
                     AND b.stage_of IS NULL AND b.stage_rest=0 AND b.base_contract_id IS NULL AND b.locked=0)))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml{{shared}} WHERE ml.document_id=c.id AND ml.agreement_id<>g.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts peer{{range}} JOIN dbo.acts a{{range}} ON a.contract_id=peer.id
                  WHERE peer.agreement_id=g.id AND (a.signed IS NULL OR a.signed<>0));
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=document;
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
        cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreement;
        using var reg=SqlReadCancellation.Register(cmd,ct);
        using var r=SqlReadCancellation.ExecuteReader(cmd,ct);
        if (!r.Read()) return null;
        string? Str(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        var basis=new Basis(epoch,document,owner,agreement,r.GetString(0),
            r.IsDBNull(1)?null:SqlInteger.ReadInt64(r,1),Str(2),Str(3),r.GetString(4),Str(5));
        var collateral=Enumerable.Range(6,r.FieldCount-6).Select(i=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i))).ToArray();
        if (r.Read() || r.NextResult()) throw new DBConcurrencyException("Неоднозначный владелец части объекта.");
        return new(basis,collateral);
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireExact(intent);
        var change=intent.Changes[0];
        var expected=original with { SitePart=(string?)change.Expected.Value };
        var desired=original with { SitePart=(string?)change.Desired.Value };
        Native? Current() => Read(conn,tx,original.Epoch,original.DocumentId,original.ObjectId,original.AgreementId,true);
        if (!ReviewedShape(conn,tx,default) || Current() is not { } before || before.Basis!=expected)
            throw new SqlWriteDependencyException("Часть объекта, договор или статус КС изменились. Откройте окно заново.");
        using var cmd=new SqlCommand("""
            UPDATE dbo.contracts SET ks_site_part=@desired WHERE id=@id AND object_id=@owner AND agreement_id=@agreement
              AND ((ks_site_part IS NULL AND @old IS NULL) OR (DATALENGTH(ks_site_part)=DATALENGTH(@old)
                 AND CONVERT(varbinary(510),ks_site_part)=CONVERT(varbinary(510),@old)));
            SELECT CONVERT(int,@@ROWCOUNT);
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=original.DocumentId;
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=original.ObjectId;
        cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=original.AgreementId;
        cmd.Parameters.Add("@old",SqlDbType.NVarChar,255).Value=change.Expected.Value ?? DBNull.Value;
        cmd.Parameters.Add("@desired",SqlDbType.NVarChar,255).Value=change.Desired.Value ?? DBNull.Value;
        if (SqlInteger.RequireInt32(cmd.ExecuteScalar())!=1) throw new DBConcurrencyException("Часть объекта изменилась.");
        var audit=SqlServerWorkspace.LogKsSitePart(conn,tx,original.DocumentId,original.ObjectId);
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,SqlWriteValue.From(before.Basis.SitePart),change.Desired)]);
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if (Current() is not { } after || after.Basis!=desired || !after.Controls.SequenceEqual(before.Controls))
            throw new DBConcurrencyException("Запись части объекта не подтверждена.");
        using var log=new SqlCommand("SELECT id,[user],entity,entity_id,action,details,contract_id,object_id "
            +"FROM dbo.change_log WHERE id=@audit AND ts=@ts",conn,tx);
        log.Parameters.Add("@audit",SqlDbType.BigInt).Value=audit.AuditId;
        log.Parameters.Add("@ts",SqlDbType.DateTime2).Value=audit.Timestamp;
        using var reader=log.ExecuteReader();
        SqlServerWorkspace.RequireExactWorkspaceAudit(reader,audit);
        return receipt;
    }
}

public static partial class SqlServerWorkspace
{
    internal static WorkspaceAuditEvidence LogKsSitePart(SqlConnection conn,SqlTransaction tx,long doc,long obj) =>
        Log(conn,tx,"object",obj,"ks_requisites","Обновлены реквизиты для КС-2 / КС-3",doc,obj,captureExact:true)!;
}
