using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Reviewed optional owned schema32 fixture only. Never borrows the PDF or
// create capability and never overwrites unrelated card requisites.
internal sealed class SqlOwnedAgreementSubjectCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_agreement_subject";
    internal const string AddressKind = "fixture32_agreement_customer_address";
    internal sealed record Original(Guid Epoch, long ObjectId, long AgreementId, long MainId, string MainNumber, string Subject)
    {
        internal bool Address { get; init; }
        internal string? RowVersion { get; init; }
    }
    private sealed record Native(string Subject, SqlWriteValue[] Collateral,string? Version);
    private Original? witnessed;
    private readonly Original original;
    private readonly string desired;
    internal bool IsAddress => original.Address;
    public string Kind => IsAddress ? AddressKind : FixtureKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }

    internal SqlOwnedAgreementSubjectCommand(string nonce, Original original, string desired, Guid operation, Guid owner)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || original.ObjectId <= 0 ||
            original.AgreementId <= 0 || original.MainId <= 0 || original.Epoch == Guid.Empty || original.MainNumber.Length > 200 ||
            original.Address && !Version(original.RowVersion))
            throw new SqlWriteDependencyException("Не подтверждён юридический договор.");
        if (desired is null || desired.Length > 2000)
            throw new ArgumentException("В поле договора допустимо до 2000 символов.");
        if (StringComparer.Ordinal.Equals(original.Subject, desired))
            throw new ArgumentException("Поле договора не изменено.");
        FixtureNonce = nonce;
        this.original = original;
        this.desired = desired;
        var dependencies = new List<SqlWriteExpectation>
        {
            new(new(SqlWriteEntity.Agreement, original.AgreementId, "subject_owner"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new { original.ObjectId, original.MainId, original.MainNumber })))
        };
        if (IsAddress) dependencies.Add(new(new(SqlWriteEntity.Agreement,original.AgreementId,"row_version"),SqlWriteValue.From(original.RowVersion)));
        Intent = new(operation, owner, Kind,
            [new(new(SqlWriteEntity.Agreement, original.AgreementId, IsAddress ? "customer_address" : "subject"),
                SqlWriteValue.From(original.Subject), SqlWriteValue.From(desired))],dependencies,protocolEpoch: original.Epoch);
    }

    private static bool Version(string? token) => token is { Length:16 } && token.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    internal bool CanUndoAddress(Guid owner,SqlWriteExecutionResult result,Original? displayed) =>
        IsAddress && witnessed is not null && witnessed==displayed && SqlWriteReceipt.IsConfirmed(owner,Intent,result);
    internal SqlOwnedAgreementSubjectCommand UndoAddress(Guid owner,SqlWriteExecutionResult result,Original? displayed)
    {
        if (!CanUndoAddress(owner,result,displayed)) throw new InvalidOperationException("Нет собственной актуальной записи адреса для отмены.");
        return new(FixtureNonce,witnessed!,original.Subject,Guid.NewGuid(),owner);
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
        DECLARE @fields int=ISNULL((SELECT SUM(CASE WHEN CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@subjectKind) THEN 1 ELSE 2 END)
            FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1 AND
            ((DATALENGTH(kind)=DATALENGTH(@subjectKind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@subjectKind))
              OR (DATALENGTH(kind)=DATALENGTH(@addressKind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@addressKind)
                AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U') AND name=N'customer_address'
                    AND user_type_id=TYPE_ID(N'nvarchar') AND system_type_id=user_type_id AND max_length=4000 AND is_nullable=0 AND is_computed=0)
                AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U') AND name=N'row_version'
                    AND user_type_id=TYPE_ID(N'timestamp') AND system_type_id=user_type_id AND max_length=8 AND is_nullable=0)))),0);
        IF @fields=0 BEGIN SELECT 0; RETURN; END;
        -- A card signer reuses the address guard but also requires its own admission.
        IF (@fields & 2)<>0 AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters
            WHERE protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@signerKind)
              AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@signerKind))
            SET @fields=@fields|4;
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
        THEN @fields ELSE 0 END;
        """;

    private static int ReviewedFields(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        using var cmd=new SqlCommand(Shape,conn,tx);
        cmd.Parameters.Add("@subjectKind",SqlDbType.NVarChar,64).Value=FixtureKind;
        cmd.Parameters.Add("@addressKind",SqlDbType.NVarChar,64).Value=AddressKind;
        cmd.Parameters.Add("@signerKind",SqlDbType.NVarChar,64).Value=SqlKsCustomerSignerCommand.FixtureKind;
        return SqlInteger.RequireInt32(SqlReadCancellation.Scalar(cmd,token));
    }

    internal static (Original? Subject,Original? Address,bool SignerEnabled) CaptureForCard(SqlConnection conn, SqlTransaction tx,
        SqlServerWorkspace.AgreementCardSnapshot card, SqlWriteFeedCursor cursor, CancellationToken token)
    {
        if (cursor.IsPartial || card.LegalCards.Count != 1 || card.Documents.Count != 1 ||
            card.SelectedLegal is not { } legal || card.Documents[0].Document is not { Kind: "main" } doc ||
            doc.Number.Length > 200) return default;
        var fields=ReviewedFields(conn,tx,token);
        Original? Capture(bool address)
        {
            if ((fields & (address?2:1))==0 || address && string.IsNullOrWhiteSpace(doc.Number)) return null;
            var text=address?legal.CustomerAddress:legal.Subject;
            var basis=new Original(cursor.ProtocolEpoch,legal.ObjectId,legal.Id,doc.Id,doc.Number,text){Address=address};
            var native=Read(conn,tx,basis,text,write:false,token);
            return native is not null && native.Subject==text && (!address || Version(native.Version))
                ? basis with { RowVersion=native.Version } : null;
        }
        return (Capture(false),Capture(true),(fields&4)!=0);
    }

    // The card has a stricter scope than the KS print editor: no attached files,
    // downstream forms or acts. Reuse its reviewed indexed ranges inside the
    // actual signer transaction; a prior Snapshot cannot authorize a write.
    internal static void RequireSignerCard(SqlConnection conn, SqlTransaction tx, Original card, string version)
    {
        if (!card.Address || (ReviewedFields(conn,tx,default)&6)!=6 ||
            Read(conn,tx,card,card.Subject,write:true) is not { } native || native.Version!=version)
            throw new SqlWriteDependencyException("Изменились версия, реквизиты или связи юридической карточки.");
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
        // The only permitted identifiers come from the closed two-field choice.
        var column=key.Address ? "customer_address" : "subject";
        if(key.Address) collateral=collateral.Replace("a.customer_address","a.subject",StringComparison.Ordinal);
        var version=key.Address ? $",{SqlSectionOrderOriginal.AgreementVersionHexSqlForA}" : "";
        var addressOwner=key.Address ? " AND DATALENGTH(c.form)=0 AND DATALENGTH(c.annex_number)=0" +
            " AND (c.company_id=a.company_id OR c.company_id IS NULL AND a.company_id IS NULL)" : "";
        var actFilter=key.Address ? "" : " AND signed=1";
        var sql = $$"""
            SELECT a.{{column}}{{version}}{{collateral}}
            FROM dbo.agreements a{{row}}
            JOIN dbo.objects o{{row}} ON o.id=a.object_id AND o.archived=0
            JOIN dbo.contracts c{{row}} ON c.id=@main AND c.object_id=o.id AND c.agreement_id=a.id
            WHERE a.id=@agreement AND a.object_id=@object AND a.archived=0{{addressOwner}}
              AND DATALENGTH(a.{{column}})=DATALENGTH(@expectedSubject)
              AND CONVERT(varbinary(4000),a.{{column}})=CONVERT(varbinary(4000),@expectedSubject)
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
              AND NOT EXISTS(SELECT 1 FROM dbo.acts WITH(FORCESEEK(IX_s1_subject_acts(contract_id)){{hold}}) WHERE contract_id=@main{{actFilter}})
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
        var start=key.Address?2:1;
        var result = new Native(reader.GetString(0), Enumerable.Range(start, reader.FieldCount - start).Select(i =>
        {
            var value = reader.IsDBNull(i) ? null : reader.GetValue(i);
            return SqlWriteValue.From(value is byte[] bytes ? Convert.ToHexString(bytes) : value);
        }).ToArray(),key.Address ? reader.GetString(1) : null);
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
        if ((ReviewedFields(conn,tx,default) & (IsAddress?2:1))==0 || Read(conn, tx, original, original.Subject, write: true) is not { } before ||
            !StringComparer.Ordinal.Equals(before.Subject, original.Subject) || IsAddress && before.Version!=original.RowVersion)
            throw new SqlWriteDependencyException("Реквизиты, владелец или состав договора изменились.");
        string? addressVersion=null;
        using (var cmd = new SqlCommand(IsAddress ? """
            DECLARE @out TABLE(v binary(8) NOT NULL);
            UPDATE dbo.agreements SET customer_address=@desired OUTPUT inserted.row_version INTO @out(v)
            WHERE id=@agreement AND object_id=@object AND archived=0 AND row_version=CONVERT(binary(8),@rowVersion,2)
              AND DATALENGTH(customer_address)=DATALENGTH(@original)
              AND CONVERT(varbinary(4000),customer_address)=CONVERT(varbinary(4000),@original);
            SELECT CASE WHEN COUNT(*)=1 THEN MAX(CONVERT(varchar(16),v,2)) END FROM @out;
            """ : """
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
            if (IsAddress)
            {
                cmd.Parameters.Add("@rowVersion",SqlDbType.VarChar,16).Value=original.RowVersion;
                addressVersion=cmd.ExecuteScalar() as string;
                if(!Version(addressVersion) || addressVersion==original.RowVersion) throw new DBConcurrencyException("Адрес договора изменился.");
            }
            else if (SqlInteger.RequireInt32(cmd.ExecuteScalar()) != 1)
                throw new DBConcurrencyException("Предмет договора изменился.");
        }
        var audit = SqlServerWorkspace.LogOwnedAgreementSubject(conn, tx, original.ObjectId);
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)]);
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        var terminal = Read(conn, tx, original, desired, write: true, audit: audit);
        if (terminal is null || !StringComparer.Ordinal.Equals(terminal.Subject, desired) ||
            !terminal.Collateral.SequenceEqual(before.Collateral) || IsAddress && terminal.Version!=addressVersion)
            throw new DBConcurrencyException(IsAddress?"Адрес или состав договора после записи не подтверждены.":"Запись предмета или состав договора не подтверждены.");
        if(IsAddress) witnessed=original with { Subject=desired, RowVersion=addressVersion };
        return receipt;
    }
}
