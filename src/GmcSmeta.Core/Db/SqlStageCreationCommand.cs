using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Creation of a normal stage or the missing calculated remainder.
/// Existing creation, allocation and financial DML stay in one transaction.
/// Creation is a lifecycle operation: generated identities are recovered from
/// the committed audit marker, never from a later MAX(id) lookup.</summary>
internal sealed class SqlStageCreationCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_stage_create";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Member(long Id, int Number, bool Rest, bool Locked, string Name, bool HasTarget);
    internal sealed record Original(Guid Epoch, long FullId, long ObjectId, long? AgreementId,
        string Name, string HeaderDigest, IReadOnlyList<Member> Members, bool Rest, string? RestDigest)
    {
        public SqlStageTargetCommand.TagWitness? RestMaterialTag { get; init; }
    }
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;

    private SqlStageCreationCommand(string nonce, Original original, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned fixture nonce required.", nameof(nonce));
        FixtureNonce = nonce;
        this.original = original;
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, original.FullId,
            original.Rest ? "rest_creation" : "stage_creation");
        Intent = new(operation, session, FixtureKind,
            [new(target, SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
            [new(new(SqlWriteEntity.Contract, original.FullId, "stage_creation_snapshot"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(original)))], protocolEpoch: original.Epoch);
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            // The common group header digest includes the object name;
            // object header edits take this identity key exclusively.
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            // Existing insertion takes the next order within the object.
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, original.FullId, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, original.FullId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, original.FullId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, original.FullId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, original.FullId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)
        };
        if (original.AgreementId is long agreement)
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity,
                SqlWriteScopeRole.Membership, SqlWriteScopeRole.Aggregate })
                requests.Add(new(new(SqlWriteEntity.Agreement, agreement, role),
                    role == SqlWriteScopeRole.Membership ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared));
        requests.AddRange(original.Members.Select(m => new SqlWriteScopeRequest(
            new(SqlWriteEntity.Contract, m.Id, SqlWriteScopeRole.State),
            original.Rest ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared)));
        if (original.RestMaterialTag is { } tag)
            requests.AddRange(SqlStageTargetCommand.MaterialTagScopes([tag]));
        scope = new(requests);
    }

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long fullId, bool rest,
        CancellationToken token = default, bool validateCreation = true,
        ICollection<SqlStageTargetCommand.StageMoney>? allocationMoney = null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, fullId, token);
        var protectRestTag = rest && allocationMoney is not null;
        using var cmd = new SqlCommand($"""
            SELECT pm.epoch,f.object_id,f.agreement_id,f.name,f.number,f.[date],f.vat_rate,
                   f.company_id,f.smr_mode,f.smr_percent,f.kp_phase,f.form,f.m2_mode,
                   {SqlSectionOrderOriginal.AgreementVersionHexSql},o.name,
                   CASE WHEN @rest=1 THEN f.smr_amount END,
                   CASE WHEN @rest=1 THEN f.transport_amount END,
                   CASE WHEN @rest=1 THEN f.pnr_amount END
            FROM dbo.contracts f
            """ + (protectRestTag ? " WITH (HOLDLOCK,FORCESEEK) " : " ") + """
            JOIN dbo.objects o ON o.id=f.object_id
            LEFT JOIN dbo.agreements g ON g.id=f.agreement_id AND g.object_id=f.object_id
            CROSS JOIN dbo.gmc_write_protocol pm
            WHERE f.id=@full AND f.kind=N'kp' AND f.stage_of IS NULL AND f.stage_rest=0
              AND f.base_contract_id IS NULL AND f.locked=0 AND o.archived=0
              AND pm.id=1 AND pm.protocol_version=2
              AND (f.agreement_id IS NULL OR (g.id IS NOT NULL AND g.archived=0))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                  WHERE ml.document_id=f.id AND (f.agreement_id IS NULL OR ml.agreement_id<>f.agreement_id))
              AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),f.id)
                  AND m.[value] IS NOT NULL)
              AND (
            """ + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ");" + """
            SELECT s.id,s.stage_no,s.stage_rest,s.locked,s.name,
                CASE WHEN s.object_id=f.object_id AND s.kind=N'kp' AND s.base_contract_id IS NULL
                    AND (s.agreement_id=f.agreement_id OR (s.agreement_id IS NULL AND f.agreement_id IS NULL))
                    AND (s.company_id=f.company_id OR (s.company_id IS NULL AND f.company_id IS NULL))
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                        WHERE ml.document_id=s.id AND (f.agreement_id IS NULL OR ml.agreement_id<>f.agreement_id))
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta m
                        WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),s.id) AND m.[value] IS NOT NULL)
                    THEN 1 ELSE 0 END, CASE WHEN s.stage_sum IS NULL THEN 0 ELSE 1 END
            FROM dbo.contracts s JOIN dbo.contracts f ON f.id=s.stage_of
            WHERE f.id=@full ORDER BY s.id;
            """, conn, tx);
        // Transaction-local allocation money witness; keep the display digest unchanged.
        if (allocationMoney is not null)
            cmd.CommandText += """
                SELECT id,stage_rest,locked,form,stage_sum,smr_mode,smr_percent,smr_amount,transport_amount,pnr_amount
                FROM dbo.contracts WHERE id=@full OR stage_of=@full ORDER BY id;
                """;
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@rest", SqlDbType.Bit).Value = rest;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        Guid epoch; long objectId; long? agreement; string name, digest;
        var members = new List<Member>();
        using (var r = SqlReadCancellation.ExecuteReader(cmd, token))
        {
            if (!r.Read() || r.IsDBNull(3))
                throw new SqlWriteDependencyException("Полное КП недоступно для создания этапа.");
            epoch = r.GetGuid(0); objectId = SqlInteger.ReadInt64(r, 1);
            agreement = r.IsDBNull(2) ? null : SqlInteger.ReadInt64(r, 2);
            name = r.GetString(3);
            var header = new object[r.FieldCount];
            r.GetValues(header);
            digest = SqlActSignatureCommand.Digest(header.Select(v => v is DBNull ? null : v).ToArray());
            if (r.Read() || !r.NextResult()) throw new SqlWriteDependencyException("Неоднозначное полное КП.");
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (members.Count >= 200 || Enumerable.Range(0, 5).Any(r.IsDBNull) || r.GetInt32(5) != 1)
                    throw new SqlWriteDependencyException("Неоднозначный состав этапов.");
                members.Add(new(SqlInteger.ReadInt64(r, 0), SqlInteger.ReadInt32(r, 1),
                    SqlFlag.Read(r, 2), SqlFlag.Read(r, 3), r.GetString(4), r.GetInt32(6) == 1));
            }
            if (r.NextResult() != (allocationMoney is not null))
                throw new InvalidDataException("Unexpected stage creation result.");
            if (allocationMoney is not null)
            {
                foreach (var id in members.Select(m => m.Id).Append(fullId).OrderBy(id => id))
                {
                    token.ThrowIfCancellationRequested();
                    if (!r.Read() || SqlInteger.ReadInt64(r, 0) != id || r.IsDBNull(1) || r.IsDBNull(2))
                        throw new InvalidDataException("Не подтверждён денежный состав этапов.");
                    allocationMoney.Add(SqlStageTargetCommand.ReadStageMoneyRow(r));
                }
                if (r.Read() || r.NextResult())
                    throw new InvalidDataException("Unexpected stage allocation money result.");
            }
        }
        if (members.Count(m => m.Rest) > 1 || members.Select(m => m.Number).Distinct().Count() != members.Count ||
            members.Any(m => m.Number <= 0) || rest && members.Any(m => m.Rest))
            throw new SqlWriteDependencyException("Номер этапа или остаток уже существует.");
        var next = checked(members.Select(m => m.Number).DefaultIfEmpty(0).Max() + 1);
        var title = rest ? "Остаток" : $"Этап {next}";
        if (validateCreation && (name.Trim().Length == 0 ? title : name.Trim() + " — " + title).Length > 255)
            throw new SqlWriteDependencyException("Название создаваемого этапа слишком длинное.");
        // Rest clones source metadata and components and uses current stage
        // quantities and money. Hash native SQL values in bounded row order,
        // not an additional retained full-document Undo snapshot.
        // Hold the exact SQL tag row or key gap before scanning RestDigest or
        // running money DML. Snapshot capture remains an unhinted read.
        var restTag = rest
            ? SqlStageTargetCommand.ReadContractMaterialTags(conn, tx, [fullId], token,
                exactNativeText: true, protectNativeKeys: protectRestTag).Single() : null;
        var restDigest = rest ? ReadRestDigest(conn, tx, fullId, token) : null;
        return new(epoch, fullId, objectId, agreement, name, digest, members.AsReadOnly(), rest, restDigest)
        {
            RestMaterialTag = restTag
        };
    }

    internal static string ReadRestDigest(SqlConnection conn, SqlTransaction tx, long fullId, CancellationToken token,
        bool includeExistingRest = false)
    {
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        AppendRestDigestRead(cmd, includeExistingRest);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadRestDigestResults(r, token);
    }

    // Append the same source proof to the terminal creation query. That
    // query has already proved the exact generated rest identity separately.
    internal static void AppendRestDigestRead(SqlCommand cmd, bool includeExistingRest = false,
        long? createdRest = null)
    {
        if (createdRest is <= 0 || createdRest.HasValue && includeExistingRest)
            throw new ArgumentException("Only a new remainder may be excluded.", nameof(createdRest));
        cmd.CommandText += "\n" + """
            SELECT s.id,s.stage_sum FROM dbo.contracts s WHERE s.stage_of=@full
                AND (@createdRest IS NULL OR s.id<>@createdRest OR s.stage_rest<>1) ORDER BY s.id;
            SELECT sy.id,sy.parent_id,sy.name,sy.[order],sy.heading,sy.smr_amount
                FROM dbo.systems sy WHERE sy.contract_id=@full ORDER BY sy.id;
            SELECT p.id,p.system_id,p.parent_id,p.catalog_item_id,p.num,p.basis,p.name,p.unit,p.qty,p.price,
                p.purchase_price,p.note,p.extra_json,p.[order],p.out_of_kp,p.formulas,p.area_manual,
                p.work_price,p.cost_note,p.cost_color,p.work_sell,p.work_cost
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@full AND p.out_of_kp=0 AND
                    (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions root
                        JOIN dbo.systems rootSy ON rootSy.id=root.system_id
                        WHERE root.id=p.parent_id AND rootSy.contract_id=@full
                          AND root.parent_id IS NULL AND root.out_of_kp=0))
                ORDER BY p.id;
            SELECT sy.contract_id,p.id,p.stage_src,p.qty
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts c ON c.id=sy.contract_id
                WHERE c.stage_of=@full AND c.stage_rest=0 AND p.parent_id IS NULL AND p.out_of_kp=0
                ORDER BY sy.contract_id,p.id;
            SELECT [key],rules FROM dbo.tags
                WHERE [key]=(SELECT form FROM dbo.contracts WHERE id=@full) ORDER BY [key];
            SELECT smr_mode,smr_amount,transport_amount,pnr_amount FROM dbo.contracts WHERE id=@full AND @existing=1;
            SELECT sy.* FROM dbo.systems sy JOIN dbo.contracts s ON s.id=sy.contract_id
                WHERE s.stage_of=@full AND s.stage_rest=1 AND @existing=1 ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts s ON s.id=sy.contract_id
                WHERE s.stage_of=@full AND s.stage_rest=1 AND @existing=1 ORDER BY p.id;
            """;
        cmd.Parameters.Add("@existing", SqlDbType.Bit).Value = includeExistingRest;
        cmd.Parameters.Add("@createdRest", SqlDbType.BigInt).Value = (object?)createdRest ?? DBNull.Value;
    }

    internal static string ReadRestDigestResults(IDataReader r, CancellationToken token,
        Action<IDataRecord>? inspectFirstResult = null)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var stream = new System.Security.Cryptography.CryptoStream(Stream.Null, sha,
            System.Security.Cryptography.CryptoStreamMode.Write);
        var count = 0;
        do
        {
            stream.WriteByte(0x1e);
            var fields = new object[r.FieldCount];
            var textOrdinals = Enumerable.Range(0, r.FieldCount)
                .Where(i => r.GetFieldType(i) == typeof(string)).ToArray();
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > 100000) throw new SqlWriteDependencyException("Состав остатка превышает проверенный предел.");
                inspectFirstResult?.Invoke(r);
                ReadRestDigestRow(r, fields, textOrdinals);
                System.Text.Json.JsonSerializer.Serialize(stream, fields);
                stream.WriteByte(0x0a);
                Array.Clear(fields);
            }
            inspectFirstResult = null;
        } while (r.NextResult());
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    // Only one row is serialized at a time; do not cap the total streamed
    // document at a single retained-row budget or change its digest format.
    internal static void ReadRestDigestRow(IDataRecord reader, object[] fields, IReadOnlyList<int> textOrdinals)
    {
        var budget = new SqlFeedProjectionBudget();
        foreach (var ordinal in textOrdinals) budget.Charge(reader, ordinal);
        if (reader.GetValues(fields) != fields.Length)
            throw new InvalidDataException("Incomplete stage digest row.");
        for (var i = 0; i < fields.Length; i++)
            if (fields[i] is DBNull) fields[i] = null!;
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long fullId, bool rest,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            return Read(conn, tx, fullId, rest, ct);
        }, token);

    internal static SqlStageCreationCommand CreateOwnedSchema32(string nonce, Original original,
        Guid operation, Guid session) => new(nonce, original, operation, session);

    internal long ReadCreatedId(SqlConnection conn, SqlTransaction tx, long fullId, Guid operation,
        CancellationToken token = default)
    {
        if (fullId != original.FullId || operation != Intent.OperationId)
            throw new SqlWriteDependencyException("Не совпадает операция создания этапа.");
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand("""
            SELECT TOP(2) l.entity_id,
                CASE WHEN f.object_id=@object AND s.object_id=@object
                    AND (f.agreement_id=@agreement OR (f.agreement_id IS NULL AND @agreement IS NULL))
                    AND (s.agreement_id=@agreement OR (s.agreement_id IS NULL AND @agreement IS NULL))
                    AND f.kind=N'kp' AND f.stage_of IS NULL AND f.stage_rest=0 AND f.base_contract_id IS NULL
                    AND s.kind=N'kp' AND s.base_contract_id IS NULL AND s.stage_rest=@rest
                    THEN 1 ELSE 0 END
            FROM dbo.change_log l
            JOIN dbo.contracts s ON s.id=l.entity_id AND s.stage_of=@full
            JOIN dbo.contracts f ON f.id=s.stage_of
            WHERE l.contract_id=s.id AND l.entity=N'contract' AND l.action=N'create'
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = (object?)original.AgreementId ?? DBNull.Value;
        cmd.Parameters.Add("@rest", SqlDbType.Bit).Value = original.Rest;
        cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 64).Value = SqlActLifecycleCommand.CreationMarker(operation);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) throw new SqlWriteDependencyException("Не найден ID созданного этапа.");
        var id = SqlInteger.ReadInt64(r, 0);
        if (id <= 0 || r.GetInt32(1) != 1 || r.Read() || r.NextResult())
            throw new InvalidDataException("Неоднозначное создание этапа или изменился владелец.");
        token.ThrowIfCancellationRequested();
        return id;
    }

    internal Task<long> ReadConfirmedCreatedIdAsync(string cs, Guid owner, SqlWriteExecutionResult result)
    {
        _ = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, FixtureNonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            if (cursor.ProtocolEpoch != Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола этапов.");
            return ReadCreatedId(conn, tx, original.FullId, Intent.OperationId, ct);
        }, default);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact stage creation intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    internal bool RequiresRestTagProof => original.Rest;

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordTerminal: false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordTerminal: true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool recordTerminal)
    {
        RequireIntent(intent);
        if (recordTerminal && !original.Rest)
            throw new InvalidOperationException("A derived remainder is required for this terminal route.");
        var beforeMoney = new List<SqlStageTargetCommand.StageMoney>();
        var current = Read(conn, tx, original.FullId, original.Rest, allocationMoney: beforeMoney);
        if (current with { Members = original.Members } != original ||
            !current.Members.Select(m => (m.Id, m.Number, m.Rest))
                .SequenceEqual(original.Members.Select(m => (m.Id, m.Number, m.Rest))))
            throw new SqlWriteDependencyException("Полное КП или этапы изменились после подтверждения.");
        // A newly created rest is excluded from distribution by definition.
        // Reuse the same verified projection for mutation and readback.
        var distribution = original.Rest
            ? SqlServerStages.ReadStageDistributionCore(conn, original.FullId, tx, default).Rows : null;
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)]);
        var recorded = false;
        Func<long, bool>? record = recordTerminal ? restId =>
        {
            if (recorded) throw new InvalidOperationException("Rest creation receipt already recorded.");
            VerifyRestTag(conn, tx, restId);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            recorded = true;
            VerifyRestTag(conn, tx, restId);
            return true; // force exact rest proof after the journal's own DML
        } : null;
        var id = original.Rest
            ? SqlServerStages.ApplyCreateRest(conn, tx, original.FullId, intent.OperationId, distribution, afterFinalWrite: record)
            : SqlServerStages.ApplyCreateStage(conn, tx, original.FullId, intent.OperationId);
        if (recordTerminal && !recorded)
            throw new InvalidOperationException("Rest creation receipt was not recorded before terminal proof.");
        var after = SqlServerStages.StagesOf(conn, original.FullId, tx: tx);
        var created = after.Single(s => s.Id == id);
        var expectedNo = current.Members.Select(m => m.Number).DefaultIfEmpty(0).Max() + 1;
        var title = original.Rest ? "Остаток" : $"Этап {expectedNo}";
        var name = original.Name.Trim().Length == 0 ? title : original.Name.Trim() + " — " + title;
        if (created.No != expectedNo || created.Name != name || created.Rest != original.Rest ||
            created.Locked != original.Rest || created.StageSum is not null ||
            !after.Where(s => s.Id != id).Select(s => new Member(s.Id, s.No, s.Rest, s.Locked, s.Name, s.StageSum is not null))
                .OrderBy(m => m.Id).SequenceEqual(current.Members) ||
            ReadCreatedId(conn, tx, original.FullId, intent.OperationId) != id)
            throw new InvalidDataException("Созданный этап не соответствует операции.");
        SqlServerStages.VerifyCreatedStage(conn, tx, original.FullId, id, original.Rest, distribution, beforeMoney, current.RestDigest);
        if (!recordTerminal) VerifyRestTag(conn, tx, id);
        return receipt;
    }

    private void VerifyRestTag(SqlConnection conn, SqlTransaction tx, long restId)
    {
        if (original.RestMaterialTag is not { } expected) return;
        var forms = SqlStageTargetCommand.ReadContractMaterialTags(conn, tx, [original.FullId, restId], default, exactNativeText: true);
        if (forms.Single(t => t.ContractId == original.FullId) != expected ||
            forms.Single(t => t.ContractId == restId) != (expected with { ContractId = restId }))
            throw new InvalidDataException("Изменены формы полного КП или созданного остатка.");
    }
}
