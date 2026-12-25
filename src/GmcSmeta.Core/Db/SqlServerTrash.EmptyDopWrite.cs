using System.Data;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    internal sealed record EmptyDopActWitness(long VatRateBits, string Native,EmptyDopContribution? SelectedContribution=null);
    internal sealed record EmptyDopFamilyWitness(string MainNative, string AgreementNative, string FolderNative, string ObjectName,
        EmptyDopActWitness? RetainedActs = null);

    private static readonly UTF8Encoding EmptyDopStrictText = new(false, true);

    internal static string EmptyDopFolderNativeDigest(SqlEmptyKpCreateCommand.Basis folder, long? expectedChildId)
    {
        // Reject malformed UTF-16 before JSON can normalize two distinct native values.
        _ = EmptyDopStrictText.GetByteCount(folder.Name);
        if (folder.Form is { } form) _ = EmptyDopStrictText.GetByteCount(form);
        return SqlActSignatureCommand.Digest(new
        {
            folder.Name, folder.Form, Members = folder.Members.Where(m => m.Id != expectedChildId).ToArray()
        });
    }

    // Normalize only the selected/deleted/restored member away. The exact
    // owner MAIN and every retained ordinary DS keep their native identity.
    internal static string EmptyDopFamilyNativeDigest(long main, IReadOnlyList<long> members,
        IReadOnlyDictionary<long, string> native)
    {
        if (main <= 0 || members.Count == 0 || members.Count > SqlEmptyKpCreateCommand.MaxMembers ||
            members.Any(id => id <= 0) || members.Distinct().Count() != members.Count ||
            !native.TryGetValue(main, out var nativeMain) || !members.Contains(main) ||
            !native.Keys.ToHashSet().SetEquals(members))
            throw new SqlWriteDependencyException("Не подтверждён полный состав ДС основания.");
        return members.Count == 1 ? nativeMain : SqlActSignatureCommand.Digest(members.Order()
            .Select(id => new { Id = id, Native = native[id] }).ToArray());
    }

    // Reuse the reviewed base and legal-card range in both directions. Other
    // direct ordinary DS stay in the same card and are frozen in the witness.
    internal static EmptyDopFamilyWitness ReadEmptyDopFamilyWitness(SqlConnection conn, SqlTransaction tx,
        SqlWriteFeedCursor cursor, EmptyDopEvidence evidence, long? expectedChildId, bool forWrite,
        CancellationToken token, bool allowRetainedMain=false,EmptyDopContribution? contribution=null)
    {
        if (contribution is not null && !allowRetainedMain || evidence.ParentMainId > int.MaxValue ||
            !SqlExcelCreateCommand.ReviewedLegalShape(conn, tx, token, ds: true) ||
            Workspace.ReadDocumentMetadata(conn, checked((int)evidence.ParentMainId), token, tx) is not { } main ||
            !(allowRetainedMain ? SqlEmptyDopCreateCommand.SupportsRetainedParent(main) : SqlEmptyDopCreateCommand.SupportsParent(main)) ||
            main.ObjectId != evidence.ObjectId ||
            main.LegalIdentity!.AgreementId != evidence.AgreementId || main.CompanyId != evidence.CompanyId)
            throw new SqlWriteDependencyException("Изменилось исходное основное приложение.");
        var card = SqlExcelCreateCommand.ReadLegal(conn, tx, evidence.ObjectId, evidence.AgreementId, forWrite, token)
            .SingleOrDefault();
        var members = SqlExcelCreateCommand.ReadLegalMembers(conn, tx, evidence.ObjectId, evidence.AgreementId,
            forWrite, expectedChildId, token);
        if (card?.Company.Id != evidence.CompanyId || !members.Contains(evidence.ParentMainId) ||
            members.Length > SqlEmptyKpCreateCommand.MaxMembers)
            throw new SqlWriteDependencyException("Изменилось исходное юридическое основание ДС.");
        var retained = members.Where(id => id != evidence.ParentMainId).ToArray();
        var native = SqlExcelCreateCommand.ReadDsBases(conn, tx, evidence.ObjectId, evidence.ParentMainId, expectedChildId,
            token, lockExactParent: forWrite, requireUnlocked: true, retainedDops: retained,
            retainedSignatureEpoch: cursor.ProtocolEpoch, hasLockedRetained: out var hasLockedRetained,
            expandedTerms: out var expandedTerms, allowRetainedMain: allowRetainedMain,selectedContribution: contribution is not null);
        var nativeFamily = EmptyDopFamilyNativeDigest(evidence.ParentMainId, members, native);

        // Restoring this pair preserves the saved document form, not the folder default.
        var folder = SqlEmptyKpCreateCommand.Read(conn, tx, evidence.ObjectId, cursor, forWrite, token, allowTaggedFolder: true);
        if (expectedChildId is long child &&
                folder.Members.Count(e => e.Id == child && e.Order == evidence.Order && e.CompanyId == evidence.CompanyId) != 1 ||
            folder.Members.Any(e => e.Id != expectedChildId && e.Order == evidence.Order))
            throw new SqlWriteDependencyException("Исходное место ДС в объекте изменилось или уже занято.");
        var acts = retained.Length == 0 && !allowRetainedMain ? null :
            ReadRetainedDopActs(conn, tx, evidence, members, expectedChildId, token, hasLockedRetained,expandedTerms,forWrite,contribution);
        return new(nativeFamily, card.Native, EmptyDopFolderNativeDigest(folder, expectedChildId), folder.Name, acts);
    }

    // The existing object/agreement exclusive membership scope also fences
    // ordinary act edits and signing. The selected DS has no act; all retained
    // native headers/lines and KS-3 storage must remain identical through the
    // paired lifecycle. Use the same native peer read as act deletion/creation.
    private static EmptyDopActWitness? ReadRetainedDopActs(SqlConnection conn, SqlTransaction tx,
        EmptyDopEvidence evidence, IReadOnlyList<long> members, long? selected, CancellationToken token,
        bool hasLockedRetained,bool expandedTerms,bool forWrite,EmptyDopContribution? contribution)
    {
        using var count = new SqlCommand($"""
            SELECT (SELECT COUNT(*) FROM (SELECT TOP({SqlActChargeOriginal.MaxNativePeerActs + 1}) a.id
                    FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                    WHERE c.agreement_id=@agreement) a0),
                (SELECT COUNT(*) FROM (SELECT TOP({SqlActChargeOriginal.MaxNativeActLines + 1}) l.id
                    FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id
                    JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.agreement_id=@agreement) l0),
                main.vat_rate, CONVERT(bit,CASE WHEN NOT EXISTS(
                    SELECT 1 FROM dbo.contracts c WHERE c.agreement_id=@agreement AND
                    (c.vat_rate IS NULL OR CONVERT(binary(8),c.vat_rate)<>CONVERT(binary(8),main.vat_rate)))
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts a
                    JOIN dbo.contracts c ON c.id=a.contract_id
                    JOIN dbo.act_lines l ON l.act_id=a.id
                    LEFT JOIN dbo.positions p ON p.id=l.position_id
                    LEFT JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE c.agreement_id=@agreement AND (sy.contract_id IS NULL OR sy.contract_id<>a.contract_id))
                    THEN 1 ELSE 0 END),
                CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.agreement_id=@agreement AND
                    (c.form IS NULL OR DATALENGTH(c.form)<>0 OR c.smr_mode IS NULL OR
                     DATALENGTH(c.smr_mode)<>6 OR CONVERT(varbinary(32),c.smr_mode)<>0x730075006D00)) THEN 1 ELSE 0 END)
            FROM dbo.contracts main WHERE main.id=@main;
            """, conn, tx);
        count.Parameters.Add("@agreement", SqlDbType.BigInt).Value = evidence.AgreementId;
        count.Parameters.Add("@main", SqlDbType.BigInt).Value = evidence.ParentMainId;
        int acts, lines;
        long vatBits;
        using (var cancellation = SqlReadCancellation.Register(count, token))
        using (var reader = SqlReadCancellation.ExecuteReader(count, token))
        {
            if (!reader.Read()) throw InvalidEmptyDop();
            acts = reader.GetInt32(0);
            lines = reader.GetInt32(1);
            // A signed estimate, like a signed KS, must never acquire a
            // different legal overview merely because the removed DS was empty.
            // Reuse the ordinary native VAT/zero-contribution requirement.
            if (acts == 0 && lines == 0 && !hasLockedRetained && !expandedTerms && contribution is null)
            {
                if (reader.Read() || reader.NextResult()) throw InvalidEmptyDop();
                return null;
            }
            if (acts > SqlActChargeOriginal.MaxNativePeerActs || lines > SqlActChargeOriginal.MaxNativeActLines ||
                reader.IsDBNull(2) || !double.IsFinite(reader.GetDouble(2)) || !SqlFlag.Read(reader, 3) ||
                !expandedTerms && !SqlFlag.Read(reader,4))
                throw new SqlWriteDependencyException("Не подтверждён обычный местный состав КС других ДС.");
            vatBits = BitConverter.DoubleToInt64Bits(reader.GetDouble(2));
            if (reader.Read() || reader.NextResult()) throw InvalidEmptyDop();
        }
        var scope = SqlServerKsContractScope.Read(conn, evidence.ParentMainId, 32, token, tx,
            requireOverview: true, membershipOnly: !expandedTerms);
        var retained = scope.Documents.Where(d => d.Id != selected).OrderBy(d => d.Id).ToArray();
        if (scope.LegalAgreementId != evidence.AgreementId ||
            !retained.Select(d => d.Id).ToHashSet().SetEquals(members) ||
            scope.Acts.Count != acts || scope.Acts.Any(a => a.ContractId == selected) ||
            selected.HasValue && !scope.Documents.Any(d => d.Id == selected))
            throw new SqlWriteDependencyException("Изменился исходный юридический состав КС.");
        if(contribution is not null)
        {
            if(!expandedTerms || contribution.VatRateBits!=vatBits)
                throw new SqlWriteDependencyException("Не подтверждён исходный НДС изменяемой суммы ДС.");
            RequireUnprotectedContributionScope(scope,hasLockedRetained,lines,contribution.Totals.Id);
        }
        var native = SqlActLifecycleCommand.ReadNativeDeletionLines(conn, tx, 0, lines, token,
            agreementId: evidence.AgreementId, expectedPeerActs: acts, boundByCapturedCount: true);
        var proof=new
        {
            Documents = retained, Acts = scope.Acts.OrderBy(a => a.Id).ToArray(),
            scope.AgreementNumber,
            Storage = scope.Storage is { } storage ? new
            {
                storage.Ledger, storage.Order, storage.Initial, storage.Opening, storage.OptionalDeductions
            } : null,
            Native = native
        };
        return new(vatBits,expandedTerms ? SqlActSignatureCommand.Digest(new {Proof=proof,
            Financial=ReadRetainedFinancialProof(conn,tx,scope,retained,members,selected,vatBits,token,forWrite,contribution)}) :
            SqlActSignatureCommand.Digest(proof),contribution);
    }

    internal static void RequireUnprotectedContributionScope(SqlServerKsContractScope.Scope scope,bool locked,int lines,long selectedId)
    {
        if(selectedId<=0 || locked || lines!=0 || scope.Acts.Count!=0 || scope.ExplicitGroups.Groups.Length!=0 ||
            scope.Opening is not null || scope.InitialCosts is not null || scope.OptionalDeductionsActIds.Count!=0 ||
            scope.Storage is not {Ledger:null or "",Order:null or "",Initial:null or "",Opening:null or "",OptionalDeductions:null or ""})
            throw new SqlWriteDependencyException("ДС с суммами нельзя переносить при сохранённой истории КС или подписанной смете.");
    }

    // Use the ordinary document totals reader and the already-loaded complete
    // KS financial scope, never approximate a special form or SMR calculator.
    // A selected DS has zero contribution, or its exact saved own contribution
    // is the only permitted change in a wholly unprotected legal family.
    private static string ReadRetainedFinancialProof(SqlConnection conn,SqlTransaction tx,
        SqlServerKsContractScope.Scope scope,IReadOnlyList<SqlServerKsContractScope.Document> retained,
        IReadOnlyList<long> members,long? selected,long vatBits,CancellationToken token,bool forWrite,EmptyDopContribution? contribution)
    {
        double vat=BitConverter.Int64BitsToDouble(vatBits);
        if(vat is <0d or >100d || scope.Documents.Any(d=>d.SmrMode is not ("sum" or "pos" or "percent" or "systems")))
            throw new SqlWriteDependencyException("Не подтверждены финансовые режимы сохраняемого договора.");
        var totals=RequireRetainedFinancialTotals(Totals.ReadSelected(conn,
            scope.Documents.Select(d=>checked((int)d.Id)),token,tx,32),members,selected,contribution);
        // One exact native key per retained form, including the blank key.
        // The same reviewed tag reader fences the ranges in a write transaction.
        var tags=new List<SqlStageTargetCommand.TagWitness>();
        foreach(var document in retained.GroupBy(d=>d.Form,StringComparer.Ordinal).Select(g=>g.First()).OrderBy(d=>d.Id))
        {
            var tag=SqlStageTargetCommand.ReadContractMaterialTags(conn,tx,[document.Id],token,
                exactNativeText:true,protectNativeKeys: forWrite).Single();
            if(tag.ContractId!=document.Id || tag.Form!=document.Form || tag.Oversized)
                throw new SqlWriteDependencyException("Не подтверждён точный тег сохраняемого договора.");
            if(document.Form.Length!=0)
            {
                if(tag.Id is not long id || tag.Key is not string key || tag.Rules is not string rules)
                    throw new SqlWriteDependencyException("Не подтверждены правила сохраняемой особой формы.");
                _=SqlActChargeOriginal.RequireSpecialForm(document.Form,id,key,rules,vat,rowsExact:false);
            }
            else if(tag.Id is long blank ? blank<=0 || tag.Key!="" || tag.Rules is not (null or "") :
                tag.Key is not null || tag.Rules is not null)
                throw new SqlWriteDependencyException("Не подтверждены правила пустой формы сохраняемого договора.");
            tags.Add(tag);
        }
        var nativeTags=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(tags.Count);
            foreach(var tag in tags)
                foreach(var value in new object?[]{tag.ContractId,tag.Form,tag.Id,tag.Key,tag.Rules,tag.Oversized})
                    SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
        });
        return SqlActSignatureCommand.Digest(new {Totals=totals,NativeTags=nativeTags});
    }

    internal static ContractTotals[] RequireNeutralRetainedTotals(IReadOnlyList<ContractTotals> totals,
        IReadOnlyList<long> members,long? selected) => RequireRetainedFinancialTotals(totals,members,selected,null);

    internal static ContractTotals[] RequireRetainedFinancialTotals(IReadOnlyList<ContractTotals> totals,
        IReadOnlyList<long> members,long? selected,EmptyDopContribution? contribution)
    {
        var expected=members.ToHashSet();
        if(expected.Count!=members.Count || expected.Count==0 || expected.Any(id=>id<=0) ||
            selected is long id && (id<=0 || !expected.Add(id)) || totals.Count!=expected.Count ||
            !totals.Select(t=>(long)t.Id).ToHashSet().SetEquals(expected))
            throw new SqlWriteDependencyException("Не подтверждены полные финансовые итоги сохраняемых документов.");
        if(selected is long child)
        {
            var actual=totals.Single(t=>t.Id==child);
            if(contribution is { } own ? (actual with {Id=own.Totals.Id})!=own.Totals :
                actual is not {Kind:"dop",Form:"",Positions:0,Materials:0m,Smr:0m,Net:0m,Total:0m,Vat:0m,
                    Transport:0m,Pnr:0m,DiscountPercent:0m,DiscountAmount:0m})
                throw new SqlWriteDependencyException("Не подтверждён точный вклад выбранного ДС в итоги договора.");
        }
        return totals.Where(t=>t.Id!=selected).OrderBy(t=>t.Id).ToArray();
    }

    internal sealed class SqlEmptyDopTrashCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_empty_dop_to_trash";
        internal sealed record Basis(SqlWriteFeedCursor Cursor, EmptyDopEvidence Evidence, EmptyDopFamilyWitness Family,
            string Title, string ObjectName, string Digest);
        private readonly Basis original;
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;

        internal SqlEmptyDopTrashCommand(string nonce, Basis source)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || source.Cursor.IsPartial ||
                source.Evidence.OldId is <= 0 or > int.MaxValue)
                throw new SqlWriteDependencyException("Нужно точное исходное ДС.");
            original = source;
            FixtureNonce = nonce;
            Intent = MakeIntent(source.Cursor.ProtocolEpoch, source.Evidence, source.Digest);
        }

        // Reconstruct from the actual stored source payload and the epoch. The
        // protected generated slot gives a durable verification of this entry
        // and exact bytes, without accepting merely well-formed old JSON.
        internal static SqlWriteIntent MakeIntent(Guid epoch, EmptyDopEvidence evidence, string exactPayloadDigest) =>
            new(evidence.OperationId, evidence.ClientSessionId, FixtureKind,
                [new(new(SqlWriteEntity.Contract, evidence.OldId, "exists"), SqlWriteValue.From(true), SqlWriteValue.From(false))],
                [new(new(SqlWriteEntity.Contract, evidence.OldId, "trash_snapshot"), SqlWriteValue.From(exactPayloadDigest))],
                protocolEpoch: epoch);

        internal static void RequireSourceReceipt(SqlConnection conn, SqlTransaction tx, Guid epoch, string nonce,
            EmptyDopEvidence evidence, string exactPayloadDigest, long trashId, CancellationToken token)
        {
            var reconstructed = MakeIntent(epoch, evidence, exactPayloadDigest);
            var ids = SqlWriteGeneratedIds.Read(conn, tx, reconstructed, 1, token);
            if (ids is null || SqlWriteGeneratedIds.Decode(ids, reconstructed, nonce, 1).Single() != trashId)
                throw new SqlWriteDependencyException("Корзина не подтверждена исходной операцией переноса ДС.");
        }

        internal static void RequirePairAvailable(SqlConnection conn, SqlTransaction tx, bool locked, CancellationToken token)
        {
            if (!SqlWriteProtocolAdmission.IsFixture32Kind(FixtureKind) ||
                !SqlWriteProtocolAdmission.IsFixture32Kind(SqlEmptyDopTrashRestoreCommand.FixtureKind) ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token))
                throw new SqlWriteDependencyException("Перенос и восстановление ДС должны быть допущены вместе.");
            var hint = locked ? " WITH(HOLDLOCK)" : "";
            using var cmd = new SqlCommand($"""
                SELECT COUNT_BIG(DISTINCT kind COLLATE Latin1_General_100_BIN2) FROM dbo.gmc_write_adapters{hint}
                WHERE protocol_version=2 AND enabled=1 AND
                  ((kind COLLATE Latin1_General_100_BIN2=@move AND DATALENGTH(kind)=DATALENGTH(@move)) OR
                   (kind COLLATE Latin1_General_100_BIN2=@restore AND DATALENGTH(kind)=DATALENGTH(@restore)));
                """, conn, tx);
            cmd.Parameters.Add("@move", SqlDbType.NVarChar, 64).Value = FixtureKind;
            cmd.Parameters.Add("@restore", SqlDbType.NVarChar, 64).Value = SqlEmptyDopTrashRestoreCommand.FixtureKind;
            if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd, token)) != 2)
                throw new SqlWriteDependencyException("На этом подключении нельзя безопасно перенести и восстановить ДС.");
        }

        internal static Task<Basis> CaptureAsync(string cs, string nonce, SqlWriteFeedCursor displayed, DocRow selected,
            Guid operation, Guid session, CancellationToken token = default)
        {
            if (selected is not { Kind: "dop", Id: > 0, ObjectId: > 0, Locked: false, StageOf: null, StageNo: 0,
                    StageRest: false, Positions: 0, BaseContractId: > 0, CompanyId: > 0,
                    LegalIdentity: { ActiveCard: true, AgreementId: > 0, AnnexNumber: "" } } || displayed.IsPartial ||
                selected.CompanyId != selected.LegalIdentity.CompanyId || operation == Guid.Empty || session == Guid.Empty)
                throw new SqlWriteDependencyException("Выберите пустое ДС действующего договора.");
            return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
                if (!cursor.IsCompletedContinuationOf(displayed))
                    throw new SqlWriteDependencyException("Данные ДС изменились, откройте его заново.");
                RequirePairAvailable(conn, tx, false, ct);
                var evidence = new EmptyDopEvidence(selected.Id, selected.ObjectId, selected.LegalIdentity!.AgreementId!.Value,
                    selected.BaseContractId!.Value, selected.CompanyId!.Value, selected.Number, "", selected.Order,
                    operation, session);
                var basis = Capture(conn, tx, cursor, evidence, false, ct).Original;
                if (basis.Title != selected.Title)
                    throw new SqlWriteDependencyException("Выбранное ДС изменилось.");
                return basis;
            }, token);
        }

        private static (Basis Original, Dictionary<string, object?> Dump) Capture(SqlConnection conn, SqlTransaction tx,
            SqlWriteFeedCursor cursor, EmptyDopEvidence evidence, bool forWrite, CancellationToken token)
        {
            RequireDocumentShape(conn, tx, evidence, forWrite, present: true, token);
            SqlServerWorkspace.RequireDeletionScope(conn, tx, evidence.OldId, wholeObject: false,
                expectedObjectId: evidence.ObjectId);
            SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, evidence.OldId);
            var dump = DumpContracts(conn, tx, [evidence.OldId]);
            foreach (var value in ((List<Dictionary<string, object?>>)dump["contracts"]!).Single().Values.OfType<string>())
                _ = EmptyDopStrictText.GetByteCount(value); // JSON must not substitute unmatched UTF-16 code units.
            dump.Add(EmptyDopMarker, new
            {
                protocol = 1, document_id = evidence.OldId, object_id = evidence.ObjectId,
                agreement_id = evidence.AgreementId, parent_main_id = evidence.ParentMainId, company_id = evidence.CompanyId,
                number = evidence.Number, annex_number = evidence.AnnexNumber,
                operation_id = evidence.OperationId.ToString("N"), client_session_id = evidence.ClientSessionId.ToString("N")
            });
            var envelope = JsonSerializer.SerializeToElement(dump, JsonOptions);
            if (RequireEmptyDopEnvelope(envelope) != evidence)
                throw new SqlWriteDependencyException("Не подтверждён точный снимок ДС.");
            var contribution=ReadNonneutralEmptyDopContribution(envelope);
            var family=ReadEmptyDopFamilyWitness(conn,tx,cursor,evidence,evidence.OldId,forWrite,token,
                allowRetainedMain:true,contribution:contribution);
            if (family.RetainedActs is { SelectedContribution: null } acts) RequireNeutralEmptyDop(envelope, acts.VatRateBits);
            _ = RequireNoExternalDependencies(conn, tx, envelope);
            var document = Workspace.ReadDocumentMetadata(conn, checked((int)evidence.OldId), token, tx)
                ?? throw new SqlWriteDependencyException("ДС больше не существует.");
            return (new(cursor, evidence, family, document.Title, family.ObjectName, EmptyKpPayloadDigest(dump)), dump);
        }

        internal static void RequireDocumentShape(SqlConnection conn, SqlTransaction tx, EmptyDopEvidence e,
            bool forWrite, bool present, CancellationToken token)
        {
            var hold = forWrite ? " WITH (HOLDLOCK,FORCESEEK)" : "";
            var root = forWrite ? " WITH (UPDLOCK,HOLDLOCK,FORCESEEK)" : "";
            var archive = forWrite ? SqlServerWorkspace.KpArchiveExistsForContractSql :
                SqlServerWorkspace.KpArchiveExistsInSnapshotSql;
            var projection = present ? $"""
                EXISTS(SELECT 1 FROM dbo.contracts c{root}
                    WHERE c.id=@id AND c.object_id=@owner AND c.locked=0
                      AND c.kind COLLATE Latin1_General_100_BIN2=N'dop' AND DATALENGTH(c.kind)=6
                      AND c.agreement_id=@agreement AND c.base_contract_id=@main AND c.company_id=@company
                      AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_sum IS NULL AND c.stage_rest=0
                      AND DATALENGTH(c.annex_number)=0 AND NOT {archive})
                """ :
                "NOT EXISTS(SELECT 1 FROM dbo.contracts" + hold + " WHERE id=@id)" +
                " AND NOT EXISTS(SELECT 1 FROM dbo.meta" + hold +
                " WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@id) AND [value] IS NOT NULL)";
            // A catalog view that does not expose constraints on another
            // owner's tables cannot prove that deleting this key is no-cascade.
            const string completeMetadata = """
                HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'VIEW DEFINITION')=1 AND NOT EXISTS (
                     SELECT 1 FROM sys.database_permissions denied JOIN sys.user_token u
                         ON u.principal_id=denied.grantee_principal_id
                     WHERE denied.state=N'D' AND denied.permission_name IN (N'VIEW DEFINITION',N'CONTROL'))
                """;
            using var cmd = new SqlCommand("SELECT CONVERT(bit,CASE WHEN " + completeMetadata + " AND " +
                SqlServerWorkspace.SqlEmptyKpTrashCommand.SafeIncomingSchemaPredicate + " AND " + projection +
                SqlServerWorkspace.SqlEmptyKpTrashCommand.NoIncomingRanges(hold) + " THEN 1 ELSE 0 END);", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = e.OldId;
            cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = e.ObjectId;
            cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = e.AgreementId;
            cmd.Parameters.Add("@main", SqlDbType.BigInt).Value = e.ParentMainId;
            cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = e.CompanyId;
            if (SqlReadCancellation.Scalar(cmd, token) is not true)
                throw new SqlWriteDependencyException("Состав ДС или обозримость его SQL-связей не подтверждены.");
        }

        private void RequireExact(SqlWriteIntent intent)
        {
            if (!ReferenceEquals(intent, Intent))
                throw new ArgumentException("Требуется исходная команда переноса ДС.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            var e = original.Evidence;
            return new(new[] {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, e.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, e.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement, e.AgreementId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement, e.AgreementId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement, e.AgreementId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, e.ParentMainId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, e.ParentMainId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, e.ParentMainId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)
            }.Concat(new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Structure,
                SqlWriteScopeRole.Membership, SqlWriteScopeRole.Aggregate }
                .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, e.OldId, role), SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Перенос ДС требует проверки после квитанции.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireExact(intent);
            if (!ReferenceEquals(conn, tx.Connection) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
                throw new InvalidOperationException("Требуется допущенная транзакция записи S-01.");
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, FixtureNonce);
            SqlWriteProtocolAdmission.RequireEpoch(conn, tx, intent);
            RequirePairAvailable(conn, tx, true, default);
            var e = original.Evidence;
            var before = Capture(conn, tx, original.Cursor, e, true, default);
            if (before.Original != original)
                throw new SqlWriteDependencyException("ДС изменилось после подтверждения.");
            var (trashId, _) = Store(conn, tx, "contract", original.Title, original.ObjectName, before.Dump);
            if (Capture(conn, tx, original.Cursor, e, true, default).Original != original)
                throw new SqlWriteDependencyException("Исходное ДС изменилось при записи в корзину.");
            var audit = SqlServerWorkspace.MoveEmptyDopToTrash(conn, tx, e.OldId, e.ObjectId, trashId, original.Title,
                intent.OperationId);

            var change = intent.Changes.Single();
            var generated = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [trashId]);
            var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
                { GeneratedIdentity = generated };
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            RequireMoved(conn, tx, original.Cursor, trashId, true, default);
            _ = RequireNoExternalDependencies(conn, tx, JsonSerializer.SerializeToElement(before.Dump, JsonOptions));
            RequirePairAvailable(conn, tx, true, default);
            using (var verify = new SqlCommand("""
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
                """, conn, tx))
            {
                verify.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
                verify.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = audit.Timestamp;
                using var reader = verify.ExecuteReader();
                SqlServerWorkspace.RequireExactWorkspaceAudit(reader, audit);
            }
            return receipt;
        }

        private void RequireMoved(SqlConnection conn, SqlTransaction tx, SqlWriteFeedCursor cursor, long trashId,
            bool forWrite, CancellationToken token)
        {
            var e = original.Evidence;
            RequireDocumentShape(conn, tx, e, forWrite, present: false, token);
            if (ReadEmptyDopFamilyWitness(conn, tx, cursor, e, null, forWrite, token, allowRetainedMain: true, contribution: original.Family.RetainedActs?.SelectedContribution) != original.Family)
                throw new SqlWriteDependencyException("Не подтверждена исходная принадлежность перемещённого ДС.");
            using var record = ReadStageRestoreRecord(conn, tx, trashId, forWrite, token);
            var entry = record.Entry;
            if (entry.Kind != "contract" || entry.Id != trashId || entry.Title != original.Title ||
                entry.ObjectName != original.ObjectName || entry.Rows != 0 || entry.DaysLeft <= 0 ||
                entry.DeletedAt is not DateTime at || at > DateTime.Now || string.IsNullOrWhiteSpace(entry.DeletedBy) ||
                record.PayloadDigest != original.Digest || RequireEmptyDopEnvelope(record.Document.RootElement) != e)
                throw new SqlWriteDependencyException("Не подтверждён восстанавливаемый снимок ДС.");
            RequireSourceReceipt(conn, tx, cursor.ProtocolEpoch, FixtureNonce, e, record.PayloadDigest, trashId, token);
        }

        internal long ReadConfirmedEntry(SqlConnection conn, SqlTransaction tx, Guid owner,
            SqlWriteExecutionResult result, SqlWriteFeedCursor cursor, CancellationToken token)
        {
            var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            if (!cursor.IsCompletedContinuationOf(original.Cursor))
                throw new SqlWriteDependencyException("Изменилось поколение истории корзины.");
            var stored = SqlWriteGeneratedIds.Read(conn, tx, Intent, 1, token);
            var trashId = DecodeConfirmedTrashId(stored, ack.GeneratedIdentity);
            RequireMoved(conn, tx, cursor, trashId, false, token);
            return trashId;
        }

        internal long DecodeConfirmedTrashId(byte[]? stored, byte[]? acknowledged)
        {
            // Reconciliation restores the common receipt, then reads its auxiliary ID separately.
            if (stored is null || acknowledged is not null && !stored.AsSpan().SequenceEqual(acknowledged))
                throw new SqlWriteDependencyException("Не подтверждена квитанция переноса ДС.");
            return SqlWriteGeneratedIds.Decode(stored, Intent, FixtureNonce, 1).Single();
        }
    }
}

public static partial class SqlServerWorkspace
{
    internal static WorkspaceAuditEvidence MoveEmptyDopToTrash(SqlConnection conn, SqlTransaction tx, long id,
        long objectId, long trashId, string title, Guid operation)
    {
        RequireSingleDeletion(conn, tx, "contracts", id);
        return Log(conn, tx, "contract", id, "delete",
            FormattableString.Invariant($"{title} | S1:{operation:N}:trash:{trashId}"),
            id, objectId, captureExact: true) ?? throw new DBConcurrencyException("Не подтверждена история переноса ДС.");
    }
}
