using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlExcelCreateCommand
{
    internal sealed record LegalChoice(ExcelImportLegalTarget Target, CompanyInfo Company, string Native)
    {
        internal double? NativeVat { get; init; }
    }
    internal sealed record LegalBase(DocRow Document, string Native);

    // Reuse the leading indexes installed for the reviewed owned legal
    // fixture. No schema creation/hints on the existing ordinary path.
    private const string LegalIndexes = """
        SELECT CASE WHEN NOT EXISTS (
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
            WHERE (@draft=1 OR needed.tbl NOT IN(N'agreement_migration_links',N'agreement_files',N'attachments'))
              AND (@ds=1 OR needed.idx NOT IN (N'IX_s1_subject_base',N'IX_s1_subject_stage',N'IX_s1_subject_acts'))
              AND NOT EXISTS (
                SELECT 1 FROM sys.indexes i JOIN sys.index_columns k
                   ON i.object_id=k.object_id AND i.index_id=k.index_id AND k.key_ordinal=1
                JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.'+needed.tbl,N'U') AND i.name=needed.idx
                   AND i.type IN (1,2) AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                   AND i.allow_row_locks=1 AND c.name=needed.col
                   AND c.system_type_id=c.user_type_id AND c.system_type_id=TYPE_ID(N'bigint')
                   AND c.is_computed=0)
        ) THEN 1 ELSE 0 END;
        """;

    internal static bool ReviewedLegalShape(SqlConnection conn, SqlTransaction tx, CancellationToken token, bool ds = false, bool firstMain = false)
    {
        if (!SqlServerAgreements.Enabled(conn, tx, token)) return false;
        using var cmd = new SqlCommand(LegalIndexes, conn, tx);
        cmd.Parameters.Add("@ds", SqlDbType.Bit).Value = ds;
        cmd.Parameters.Add("@draft", SqlDbType.Bit).Value = firstMain;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
    }

    internal static LegalChoice[] ReadLegal(SqlConnection conn, SqlTransaction tx, long objectId, long? agreementId,
        bool locked, CancellationToken token)
    {
        var selection = agreementId is null ? " WITH (FORCESEEK(IX_s1_subject_agreement_owner(object_id))) " :
            locked ? " WITH (HOLDLOCK) " : " ";
        var company = locked ? " WITH (HOLDLOCK) " : " ";
        using var cmd = new SqlCommand("""
            SELECT TOP(101) a.id,a.number,CONVERT(nvarchar(10),a.agreement_date,104),co.id,co.name,co.vat_rate,
              a.agreement_date,a.object_id,a.archived,a.subject,a.works_start,a.works_end,a.customer_address,
              a.contractor_full,a.contractor_post,a.contractor_name,a.customer_full,a.cust_org,a.cust_post,
              a.cust_name,a.second_role,a.second_org,a.second_post,a.second_name,a.work_title,a.created_utc
            FROM dbo.agreements a
            """ + selection + "JOIN dbo.companies co" + company +
            "ON co.id=a.company_id WHERE a.object_id=@owner AND a.archived=0" +
            (agreementId.HasValue ? " AND a.id=@agreement" : "") + " ORDER BY a.id;", conn, tx);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = objectId;
        if (agreementId is long key) cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = key;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<LegalChoice>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count == 100) return []; // never show a partial choice list
            var values = new object[reader.FieldCount];
            for (var i = 0; i < values.Length; i++)
            {
                if (reader.GetFieldType(i) == typeof(string) && !reader.IsDBNull(i) &&
                    reader.GetChars(i, 0, null, 0, 0) > 4000)
                    throw new SqlWriteDependencyException("Реквизиты превышают проверенный предел импорта Excel.");
                values[i] = reader.GetValue(i);
            }
            var native = LegalNativeDigest(values);
            long id = SqlInteger.ReadInt64(reader, 0);
            long companyId = SqlInteger.ReadInt64(reader, 3);
            var target = new ExcelImportLegalTarget(id, objectId, reader.GetString(1),
                reader.IsDBNull(2) ? "" : reader.GetString(2), companyId, false);
            var directory = new CompanyInfo(companyId, reader.IsDBNull(4) ? "" : reader.GetString(4),
                reader.IsDBNull(5) ? 22m : Convert.ToDecimal(values[5], System.Globalization.CultureInfo.InvariantCulture));
            rows.Add(new(target, directory, native) { NativeVat = values[5] is double exactVat ? exactVat : null });
        }
        if (reader.NextResult()) throw new DBConcurrencyException("Неоднозначные реквизиты импорта Excel.");
        return rows.ToArray();
    }

    private static string LegalNativeDigest(IEnumerable<object> values) =>
        SqlActSignatureCommand.Digest(values.Select(v => v switch
        {
            DBNull => null,
            string text => NativeText(text),
            double amount => BitConverter.DoubleToInt64Bits(amount),
            _ => v
        }).ToArray());

    // Creation still admits the first ordinary child only. The paired empty
    // DS lifecycle may pass its exact retained member IDs from the legal-card
    // range: they must be actual ordinary direct children, not just ignored.
    private const string DsNativeColumns = """
        c.id,c.object_id,c.agreement_id,c.company_id,c.kind,c.name,c.number,c.[date],
        c.locked,c.stage_of,c.stage_no,c.stage_rest,c.base_contract_id,c.[order],c.annex_number
        """;

    internal static SqlCommand BindDsBaseRead(long objectId, long? parent, long? generated,
        bool lockExactParent, bool requireUnlocked, long[] retained, bool allowLockedRetained = false, bool allowRetainedMain = false)
    {
        if (allowLockedRetained && retained.Length == 0)
            throw new SqlWriteDependencyException("Не подтверждены сохраняемые ДС.");
        if (allowRetainedMain && (!parent.HasValue || !requireUnlocked))
            throw new SqlWriteDependencyException("Не подтверждён сохраняемый MAIN.");
        if (retained.Length != 0 && (!parent.HasValue || !requireUnlocked ||
            retained.Length >= SqlEmptyKpCreateCommand.MaxMembers ||
            retained.Any(id => id <= 0 || id == parent || id == generated) ||
            retained.Distinct().Count() != retained.Length))
            throw new SqlWriteDependencyException("Не подтверждён набор других ДС основания.");
        var keys = retained.Select((_, i) => "@retainedDop" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var inRetained = string.Join(",", keys);
        bool locked = parent.HasValue && lockExactParent;
        var hold = locked ? ",HOLDLOCK" : "";
        var root = locked ? " WITH (HOLDLOCK) " : " WITH (FORCESEEK(IX_s1_subject_object_docs(object_id))) ";
        var mainActs=$"EXISTS(SELECT 1 FROM dbo.acts WITH(FORCESEEK(IX_s1_subject_acts(contract_id)){hold}) WHERE contract_id=c.id)";
        var rootProof=allowRetainedMain ? $",CONVERT(bit,CASE WHEN {mainActs} THEN 1 ELSE 0 END) AS retained_main_acts" : "";
        var financialTerms=allowRetainedMain ? ",c.form,c.smr_mode" : "";
        var cmd = new SqlCommand($$"""
            SELECT TOP(101) {{DsNativeColumns}}{{rootProof}}{{financialTerms}}
            FROM dbo.contracts c{{root}}
            WHERE c.object_id=@owner AND c.kind=N'main'
              AND CONVERT(varbinary(32),c.kind)=0x6D00610069006E00 AND DATALENGTH(c.kind)=8
              AND c.agreement_id IS NOT NULL AND c.company_id IS NOT NULL
              AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL
              {{(parent.HasValue ? "AND c.id=@parent" : "")}}
              {{(allowRetainedMain ? "AND c.locked IN (0,1)" : requireUnlocked ? "AND c.locked=0" : "")}}
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){{hold}})
                    WHERE base_contract_id=c.id AND (@added IS NULL OR id<>@added)
                    {{(retained.Length == 0 ? "" : "AND id NOT IN (" + inRetained + ")")}})
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_stage(stage_of)){{hold}})
                    WHERE stage_of=c.id)
              {{(allowRetainedMain ? "" : "AND NOT " + mainActs)}}
            ORDER BY c.id;
            """);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = objectId;
        if (parent is long parentId) cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = parentId;
        cmd.Parameters.Add("@added", SqlDbType.BigInt).Value = (object?)generated ?? DBNull.Value;
        if (retained.Length != 0)
        {
            // Complete native positive proof of every allowed sibling in the
            // same base range. A foreign/nested member cannot be hidden by
            // its legal ID. Only the paired trash reader explicitly opts into
            // reading a locked peer, then proves its full native signature.
            var archive = locked ? SqlServerWorkspace.KpArchiveExistsForContractSql :
                SqlServerWorkspace.KpArchiveExistsInSnapshotSql;
            cmd.CommandText += $$"""
                SELECT {{DsNativeColumns}}{{financialTerms}}
                FROM dbo.contracts c WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){{hold}})
                JOIN dbo.contracts p ON p.id=c.base_contract_id AND p.object_id=c.object_id
                    AND p.agreement_id=c.agreement_id AND p.company_id=c.company_id
                WHERE c.base_contract_id=@parent AND c.object_id=@owner AND c.id IN ({{inRetained}})
                  AND CONVERT(varbinary(32),c.kind)=0x64006F007000 AND DATALENGTH(c.kind)=6
                  AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_sum IS NULL AND c.stage_rest=0
                  AND {{(allowLockedRetained ? "c.locked IN (0,1)" : "c.locked=0")}} AND DATALENGTH(c.annex_number)=0 AND NOT {{archive}}
                  AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links WITH(FORCESEEK{{hold}})
                        WHERE document_id=c.id AND agreement_id<>c.agreement_id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){{hold}})
                        WHERE base_contract_id=c.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_stage(stage_of)){{hold}})
                        WHERE stage_of=c.id)
                ORDER BY c.id;
                """;
            for (var i = 0; i < keys.Length; i++)
                cmd.Parameters.Add(keys[i], SqlDbType.BigInt).Value = retained[i];
        }
        return cmd;
    }

    internal static Dictionary<long, string> ReadDsBases(SqlConnection conn, SqlTransaction tx,
        long objectId, long? parent, long? generated, CancellationToken token,
        bool lockExactParent = true, bool requireUnlocked = false, IReadOnlyList<long>? retainedDops = null) =>
        ReadDsBases(conn, tx, objectId, parent, generated, token, lockExactParent, requireUnlocked, retainedDops,
            retainedSignatureEpoch: null, out _, out _);

    // All ordinary Excel/create callers retain their old lock guard. Only the
    // paired empty DS lifecycle may additionally pin an existing signature.
    internal static Dictionary<long, string> ReadDsBases(SqlConnection conn, SqlTransaction tx,
        long objectId, long? parent, long? generated, CancellationToken token,
        bool lockExactParent, bool requireUnlocked, IReadOnlyList<long>? retainedDops,
        Guid? retainedSignatureEpoch, out bool hasLockedRetained, out bool expandedTerms, bool allowRetainedMain = false,bool selectedContribution=false)
    {
        if(selectedContribution && !allowRetainedMain || allowRetainedMain && !retainedSignatureEpoch.HasValue)
            throw new SqlWriteDependencyException("Нет подтверждённого поколения сохраняемого MAIN.");
        hasLockedRetained = false;
        expandedTerms=false;
        var retained = retainedDops?.ToArray() ?? [];
        using var cmd = BindDsBaseRead(objectId, parent, generated, lockExactParent, requireUnlocked, retained,
            allowLockedRetained: retainedSignatureEpoch.HasValue && retained.Length != 0, allowRetainedMain: allowRetainedMain);
        cmd.Connection = conn;
        cmd.Transaction = tx;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new Dictionary<long, string>();
        var signatures = new List<(long Id, long Agreement, long Company)>();
        var retainedContent=new List<(long Id,long Agreement,long Company,bool Locked)>();
        var hasExpandedTerms=selectedContribution;
        (long Id,long Agreement,long Company,bool Locked)? protectedMain=null;
        bool ReadRows(int limit)
        {
            var count = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (count++ == limit) return false; // never expose a partial list
                var id = SqlInteger.ReadInt64(reader, 0);
                var rootProof=allowRetainedMain && id==parent;
                var termsOrdinal=rootProof?16:15;
                if(reader.FieldCount!=termsOrdinal+(allowRetainedMain?2:0))
                    throw new SqlWriteDependencyException("Не подтверждён точный состав реквизитов основания.");
                var values = new object[15];
                for (var i = 0; i < values.Length; i++)
                {
                    if (reader.GetFieldType(i) == typeof(string) && !reader.IsDBNull(i) &&
                        reader.GetChars(i, 0, null, 0, 0) > 4000)
                        throw new SqlWriteDependencyException("Реквизиты основания превышают проверенный предел импорта Excel.");
                    values[i] = reader.GetValue(i);
                }
                rows.Add(id, LegalNativeDigest(values));
                if(allowRetainedMain)
                {
                    var form=reader.GetValue(termsOrdinal);var mode=reader.GetValue(termsOrdinal+1);
                    hasExpandedTerms|=form is string {Length:>0} || mode is "pos" or "percent" or "systems";
                    retainedContent.Add((id,SqlInteger.ReadInt64(reader,2),SqlInteger.ReadInt64(reader,3),SqlFlag.Read(reader,8)));
                }
                if(rootProof && (SqlFlag.Read(reader,8) || SqlFlag.Read(reader,values.Length)))
                    protectedMain=(id,SqlInteger.ReadInt64(reader,2),SqlInteger.ReadInt64(reader,3),SqlFlag.Read(reader,8));
                if (retainedSignatureEpoch.HasValue && id != parent && SqlFlag.Read(reader, 8))
                    signatures.Add((id, SqlInteger.ReadInt64(reader, 2), SqlInteger.ReadInt64(reader, 3)));
            }
            return true;
        }
        if (!ReadRows(100)) return [];
        if (retained.Length != 0 && (!reader.NextResult() || !ReadRows(retained.Length) ||
            rows.Count != retained.Length + 1 || !rows.ContainsKey(parent!.Value) || retained.Any(id => !rows.ContainsKey(id))))
            throw new SqlWriteDependencyException("Не подтверждён полный состав прямых ДС основания.");
        if (reader.NextResult()) throw new DBConcurrencyException("Неоднозначное основание ДС Excel.");
        reader.Close();
        expandedTerms=hasExpandedTerms;
        if(expandedTerms)
        {
            foreach(var member in retainedContent)
            {
                var content=member.Id==parent
                    ? SqlServerWorkspace.SqlContractLockCommand.ReadRetainedMainContent(conn,tx,member.Id,objectId,
                        member.Agreement,member.Company,retainedSignatureEpoch!.Value,member.Locked,token)
                    : SqlServerWorkspace.SqlContractLockCommand.ReadRetainedDopContent(conn,tx,member.Id,objectId,
                        member.Agreement,member.Company,parent!.Value,retainedSignatureEpoch!.Value,member.Locked,token);
                rows[member.Id]=SqlActSignatureCommand.Digest(new {Header=rows[member.Id],Content=content});
            }
            hasLockedRetained=retainedContent.Any(m=>m.Locked);
            return rows;
        }
        foreach (var signed in signatures)
        {
            var signature = SqlServerWorkspace.SqlContractLockCommand.ReadRetainedDopSignature(conn, tx,
                signed.Id, objectId, signed.Agreement, signed.Company, parent!.Value, retainedSignatureEpoch!.Value, token,
                allowNumberedMain: allowRetainedMain);
            rows[signed.Id] = SqlActSignatureCommand.Digest(new { Header = rows[signed.Id], Signature = signature });
        }
        if(protectedMain is { } main)
        {
            var content=SqlServerWorkspace.SqlContractLockCommand.ReadRetainedMainContent(conn,tx,main.Id,objectId,
                main.Agreement,main.Company,retainedSignatureEpoch!.Value,main.Locked,token);
            rows[main.Id]=SqlActSignatureCommand.Digest(new {Header=rows[main.Id],Content=content});
        }
        hasLockedRetained = signatures.Count != 0 || protectedMain?.Locked==true;
        return rows;
    }

    private static IReadOnlyList<LegalBase> CaptureDsBases(SqlConnection conn, SqlTransaction tx, long objectId,
        IReadOnlyList<LegalChoice> cards, CancellationToken token)
    {
        if (objectId > int.MaxValue || cards.Count == 0 || !ReviewedLegalShape(conn, tx, token, ds: true))
            return [];
        var native = ReadDsBases(conn, tx, objectId, null, null, token);
        if (native.Count == 0) return [];
        return Workspace.ReadObjectDocumentMetadata(conn, (int)objectId, tx, token)
            .Where(d => d.LegalIdentity is { ActiveCard: true, AgreementId: long agreement } &&
                cards.Any(card => card.Target.Id == agreement && card.Company.Id == d.CompanyId) &&
                native.ContainsKey(d.Id)).Select(d => new LegalBase(d, native[d.Id])).ToArray();
    }

    private bool DsBaseCurrent(SqlConnection conn, SqlTransaction tx, long? generated) =>
        dsBase is null || ReadDsBases(conn, tx, original.ObjectId, dsBase.Document.Id, generated, default)
            .TryGetValue(dsBase.Document.Id, out var native) && native == dsBase.Native;

    internal static bool NewMainAvailable(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        // The compound import must never create a legal card on an Excel-only grant.
        var lockManifest = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH(HOLDLOCK)";
        using var cmd = new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.gmc_write_adapters" +
            lockManifest + " WHERE protocol_version=2 AND kind=@kind AND enabled=1) THEN 1 ELSE 0 END", conn, tx);
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlOwnedEmptyAgreementCreate.FixtureKind;
        return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token)) && ReviewedLegalShape(conn, tx, token, ds: true, firstMain: true)
            && SqlServerExcelImport.HasOwnedObjectForeignKeys(conn, tx);
    }

    internal static bool IsFirstMain(IReadOnlyList<ExcelImportChoice> choices, long? company) =>
        company is > 0 && choices is [{ Kind: "main" } choice, ..] &&
        choices.All(c => c is { Kind: "main" or "dop", AgreementId: null, BaseContractId: null, M2Mode: "" } &&
            c.CompanyId == company && c.UseFirstImportedMain == (c.Kind == "dop")) &&
        ExcelImportAgreementPolicy.SameDraft(choices.Where(c => c.Kind == "main")) &&
        choices.DistinctBy(c => (c.Block.Sheet, c.Block.FirstRow, c.Block.LastRow)).Count() == choices.Count &&
        !string.IsNullOrWhiteSpace(choice.Number) && choice.Number.Trim().Length <= 64 &&
        !string.IsNullOrWhiteSpace(choice.Date) && AgreementPresentation.TryDate(choice.Date, out _);

    // Explicitly confirmed blank draft; no inferred signatories, legal parent or existing card.
    internal static SqlServerAgreements.Values FirstMainDraft(long objectId, string name, ExcelImportChoice choice) =>
        SqlServerAgreements.Validate(new(0, objectId, choice.Number, choice.Date, choice.CompanyId,
            "", "", "", "", "", "", new(objectId, name.Trim(), "", "", "", "", "", "", "", "", "",
                "Монтаж системы вентиляции", "", "")));

    private static void RequireCreateShape(IReadOnlyList<ExcelImportChoice> choices, LegalChoice? legal)
    {
        if (legal is null && choices.Any(c => c.Kind != "kp" || c.BaseContractId.HasValue ||
                c.AgreementId.HasValue || c.CompanyId.HasValue))
            throw new SqlWriteDependencyException("В S-01 выберите обычное КП, одно приложение или первое ДС к основанию без этапов и актов.");
    }

    private static LegalChoice? SelectLegal(Basis basis, IReadOnlyList<ExcelImportChoice> choices, out LegalBase? parent)
    {
        parent = null;
        if (choices.Count != 1 || choices[0] is not { CompanyId: > 0, M2Mode: "" } choice)
            return null;
        if (choice is { Kind: "dop", AgreementId: null, BaseContractId: > 0 })
        {
            var selected = basis.Bases.SingleOrDefault(x => x.Document.Id == choice.BaseContractId);
            if (selected?.Document is not { Kind: "main", StageOf: null, StageNo: 0, StageRest: false,
                    BaseContractId: null, LegalIdentity: { ActiveCard: true, AgreementId: long attached } } d ||
                d.ObjectId != basis.ObjectId || d.CompanyId != choice.CompanyId)
                return null;
            var linked = basis.Legal.SingleOrDefault(x => x.Target.Id == attached &&
                x.Target.ObjectId == basis.ObjectId && x.Company.Id == choice.CompanyId && !x.Target.Archived);
            if (linked is null) return null;
            ExcelImportAgreementPolicy.ValidateBaseCompany(choice, d.CompanyId);
            parent = selected;
            return linked;
        }
        if (choice is not { Kind: "main", AgreementId: > 0, BaseContractId: null }) return null;
        var legal = basis.Legal.SingleOrDefault(x => x.Target.Id == choice.AgreementId &&
            x.Target.ObjectId == basis.ObjectId && x.Company.Id == choice.CompanyId && !x.Target.Archived);
        if (legal is null) return null;
        ExcelImportAgreementPolicy.ValidateLegalTarget(choice, [legal.Target]);
        return legal;
    }

    internal static bool MatchesLegal(LegalChoice expected, IReadOnlyList<LegalChoice> actual) =>
        actual.Count == 1 && actual[0] == expected;

    private long[] ReadLegalMembers(SqlConnection conn, SqlTransaction tx, long? generated = null) =>
        ReadLegalMembers(conn,tx,original.ObjectId,legal!.Target.Id,true,generated,default);

    internal static long[] ReadLegalMembers(SqlConnection conn, SqlTransaction tx, long objectId, long agreementId,
        bool locked, long? generated, CancellationToken token)
    {
        var hint = locked ? ", HOLDLOCK" : "";
        using var cmd = new SqlCommand($$"""
            SELECT TOP(10001) id,object_id FROM dbo.contracts
            WITH (FORCESEEK(IX_s1_subject_member(agreement_id)){{hint}})
            WHERE agreement_id=@agreement ORDER BY id;
            """, conn, tx);
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreementId;
        using var cancel = SqlReadCancellation.Register(cmd,token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd,token);
        var members = new List<long>();
        var sawGenerated = false;
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            if (SqlInteger.ReadInt64(reader, 1) != objectId || members.Count == 10000)
                throw new SqlWriteDependencyException("Не подтверждён состав выбранного юридического договора Excel.");
            if (id == generated) sawGenerated = true;
            else members.Add(id);
        }
        if ((generated.HasValue && !sawGenerated) || reader.NextResult())
            throw new SqlWriteDependencyException("Нет точной новой привязки юридического договора Excel.");
        return members.ToArray();
    }

    private bool LegalCurrent(SqlConnection conn, SqlTransaction tx, bool locked, CancellationToken token) =>
        legal is null || MatchesLegal(legal, ReadLegal(conn, tx, original.ObjectId, legal.Target.Id, locked, token));

    private IReadOnlyList<Member> ReadLegalPublication(SqlConnection conn, SqlTransaction tx, IReadOnlyList<long> ids,
        CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand("""
            SELECT c.id,c.source_file,c.source_sheet
            FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
            WHERE c.id=@id AND c.object_id=@owner AND o.archived=0
              AND c.agreement_id=@agreement AND c.company_id=@company
              AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0
            """ + (dsBase is null ? """
              AND CONVERT(varbinary(32),c.kind)=0x6D00610069006E00 AND DATALENGTH(c.kind)=8
              AND c.base_contract_id IS NULL;
            """ : """
              AND CONVERT(varbinary(32),c.kind)=0x64006F007000 AND DATALENGTH(c.kind)=6
              AND c.base_contract_id=@base
              AND EXISTS(SELECT 1 FROM dbo.contracts p WHERE p.id=@base
                  AND p.object_id=c.object_id AND p.agreement_id=c.agreement_id AND p.company_id=c.company_id
                  AND CONVERT(varbinary(32),p.kind)=0x6D00610069006E00 AND DATALENGTH(p.kind)=8
                  AND p.stage_of IS NULL AND p.stage_no IS NULL AND p.stage_rest=0 AND p.base_contract_id IS NULL);
            """), conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = ids.Single();
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = original.ObjectId;
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = legal!.Target.Id;
        cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = legal.Company.Id;
        if (dsBase is not null) cmd.Parameters.Add("@base", SqlDbType.BigInt).Value = dsBase.Document.Id;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) return [];
        var member = new Member(SqlInteger.ReadInt64(reader, 0), null, reader.GetString(1), reader.GetString(2));
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Неоднозначный результат импорта Excel.");
        return [member];
    }
}
