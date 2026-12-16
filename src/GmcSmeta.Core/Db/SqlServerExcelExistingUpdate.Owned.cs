using System.Data;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelExistingUpdate
{
    // One ordinary root selected through the existing specification diff.
    // No implicit add, area collapse, manual mapping or linked-row fallback.
    internal sealed record OwnedPreview(ExcelExistingUpdatePlan Plan, SqlSectionIdentity Owner,
        IReadOnlyDictionary<long, OwnedRow> Native);
    internal sealed record OwnedRow(long Id, double Quantity, string Extra, string Collateral);
    private const int MaxOwnedPreviewRows = 2500;
    private static readonly UnicodeEncoding StrictOwnedUtf16 = new(false, false, true);

    internal static OwnedPreview PrepareOwnedOnWorker(string cs, string nonce, SqlSectionIdentity expected,
        string filePath, ExcelImportBlock block, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = FileFingerprint(source, token);
        return SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
        {
            var owner = ReadOwnedExistingOwner(conn, tx, expected.ContractId, ct);
            if (owner != expected)
                throw new SqlWriteDependencyException("Изменился исходный владелец спецификации.");
            var native = ReadOwnedRows(conn, tx, owner.ContractId, null, ct);
            var projection = ReadSpecificationRows(conn, tx, owner.ContractId, "", ct);
            var composition = new ExcelExistingComposition(owner.ContractId, owner.ObjectId, "",
                projection.NativeSections);
            var plan = ExcelExistingUpdatePlan.Build(owner.ContractId, owner.ProtocolEpoch.ToString("N"), hash,
                projection.Rows, ExcelExistingUpdatePlan.Flatten([block], ct), projection.InsertionSystems,
                scopeKey: block.Sheet + ":" + block.FirstRow + "-" + block.LastRow, token: ct,
                additionBlocker: _ => "В этом режиме можно обновить только существующую позицию.",
                composition: composition);
            return new OwnedPreview(plan, owner, native);
        }, token);
    }

    private static SqlSectionIdentity ReadOwnedExistingOwner(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token)
    {
        var owner = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contractId, token);
        if (!owner.Schema32Fixture || owner.Locked || owner.Kind != "kp" || owner.StageOf is not null ||
            owner.BaseContractId is not null || owner.AgreementId is not null)
            throw new SqlWriteDependencyException("Требуется независимый неподписанный черновик КП.");
        using var cmd = new SqlCommand("""
            SELECT CONVERT(int,CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.contracts d
                WHERE d.base_contract_id=c.id OR d.stage_of=c.id) AND DATALENGTH(c.m2_mode)=0
                AND (SELECT COUNT(*) FROM (SELECT TOP (2501) p.id FROM dbo.positions p
                    JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=c.id) limited)<=2500
                AND (SELECT COUNT(*) FROM (SELECT TOP (2501) s.id FROM dbo.systems s
                    WHERE s.contract_id=c.id) limited)<=2500 THEN 1 ELSE 0 END)
            FROM dbo.contracts c WHERE c.id=@id;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        if (!Equals(SqlReadCancellation.Scalar(cmd, token), 1))
            throw new SqlWriteDependencyException("Обновление допускает только ограниченный независимый КП без свёртки м².");
        return owner;
    }

    private static Dictionary<long, OwnedRow> ReadOwnedRows(SqlConnection conn, SqlTransaction tx,
        long contractId, long? id, CancellationToken token)
    {
        using var cmd = new SqlCommand("SELECT TOP (2501) p.qty,CONVERT(varbinary(max),p.extra_json)," + ExistingPreservedProjection + """
             FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
             LEFT JOIN dbo.procurement q ON q.position_id=p.id
             WHERE s.contract_id=@contract AND (@id IS NULL OR p.id=@id)
                AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.area_manual IS NULL
                AND p.qty IS NOT NULL AND p.extra_json IS NOT NULL
                AND (p.source_row>0 OR p.extra_json LIKE N'%"src"%')
                AND ISNULL(p.formulas,N'') IN (N'',N'{}')
                AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id OR child.stage_src=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sh WHERE sh.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
                AND (q.id IS NULL OR NOT (
             """ + ProtectedProcurement + ")) ORDER BY p.id;", conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id.HasValue ? id.Value : DBNull.Value;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var result = new Dictionary<long, OwnedRow>();
        var budget = new SqlFeedProjectionBudget();
        long binaryBytesRemaining = 16 * 1024 * 1024;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (result.Count >= MaxOwnedPreviewRows)
                throw new SqlWriteDependencyException("Превышен предел исходных строк Excel.");
            var key = SqlInteger.ReadInt64(reader, 2);
            var extraBytes = reader.GetBytes(1, 0, null, 0, 0);
            if ((extraBytes & 1) != 0)
                throw new SqlWriteDependencyException("Некорректный нативный UTF-16 исходной строки Excel.");
            budget.Charge(extraBytes / 2);
            var extra = StrictOwnedUtf16.GetString(reader.GetFieldValue<byte[]>(1));
            var qty = reader.GetDouble(0);
            if (!double.IsFinite(qty))
                throw new InvalidDataException("Нет точного исходного количества Excel.");
            var evidence = SqlWriteFingerprint.ComputeEvidence(writer =>
            {
                for (int i = 2; i < reader.FieldCount; i++)
                {
                    if (reader.IsDBNull(i)) { writer.Write((byte)0); continue; }
                    if (reader.GetFieldType(i) == typeof(byte[]))
                    {
                        var bytes = reader.GetBytes(i, 0, null, 0, 0);
                        if (bytes > SqlWriteBinaryCodec.MaxTextLength * sizeof(char) || bytes > binaryBytesRemaining)
                            throw new SqlWriteDependencyException("Превышен предел исходных реквизитов Excel.");
                        binaryBytesRemaining -= bytes;
                        writer.Write((byte)1);
                        writer.Write((int)bytes);
                        var buffer = new byte[Math.Min((int)bytes, 4096)];
                        for (long offset = 0; offset < bytes;)
                        {
                            var read = reader.GetBytes(i, offset, buffer, 0, buffer.Length);
                            if (read <= 0) throw new InvalidDataException("Нет полного исходного значения Excel.");
                            writer.Write(buffer, 0, checked((int)read));
                            offset += read;
                        }
                    }
                    else
                    {
                        writer.Write((byte)2);
                        SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(reader.GetValue(i)));
                    }
                }
            });
            if (!result.TryAdd(key, new(key, qty, extra, evidence)))
                throw new InvalidDataException("Повтор исходной строки Excel.");
        }
        if (reader.NextResult()) throw new InvalidDataException("Лишний снимок Excel.");
        return result;
    }

    internal sealed class OwnedExistingCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_excel_existing_update";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly SqlSectionIdentity owner;
        private readonly OwnedRow before;
        private readonly OwnedRow after;
        private readonly ExcelExistingUpdatePlan? forwardPlan;
        private readonly SqlWriteScopePlan scope;

        internal static OwnedExistingCommand Create(string nonce, OwnedPreview preview,
            ExcelExistingUpdatePlan approved, Guid operation, Guid session)
        {
            if (!ReferenceEquals(preview.Plan, approved))
                throw new SqlWriteDependencyException("Нужен исходный подтверждённый план Excel.");
            var selected = approved.Selected();
            if (selected.Count != 1 || selected[0] is not
                { Action: ExcelExistingAction.ApplyQuantity, Existing: { IsImported: true, ParentId: null,
                    AreaMember: false, HasChildren: false } existing, Source: { ParentOrdinal: null } source } ||
                !preview.Native.TryGetValue(existing.Id, out var raw) || source.Quantity == existing.Quantity ||
                existing.ExtraJson != raw.Extra || Convert.ToDecimal(raw.Quantity) != existing.Quantity)
                throw new SqlWriteDependencyException("Выберите одно подтверждённое изменение обычной существующей позиции.");
            var desired = raw with { Quantity = (double)source.Quantity,
                Extra = ExcelSourceIdentity.Applied(raw.Extra, source.Name, source.Quantity) };
            return new(nonce, preview.Owner, raw, desired, operation, session, approved);
        }

        private OwnedExistingCommand(string nonce, SqlSectionIdentity owner, OwnedRow before, OwnedRow after,
            Guid operation, Guid session, ExcelExistingUpdatePlan? forwardPlan, SqlWriteIntent? inverse = null)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || before.Id != after.Id ||
                before.Collateral != after.Collateral || before.Id <= 0)
                throw new SqlWriteDependencyException("Требуется исходный scoped Excel снимок.");
            FixtureNonce = nonce;
            this.owner = owner;
            this.before = before;
            this.after = after;
            this.forwardPlan = forwardPlan;
            var id = before.Id;
            SqlWriteTarget Target(string key) => new(SqlWriteEntity.Position, id, key);
            Intent = inverse ?? new SqlWriteIntent(operation, session, FixtureKind, [
                new(Target("qty"), SqlWriteValue.From(before.Quantity), SqlWriteValue.From(after.Quantity)),
                new(Target("extra_json"), SqlWriteValue.From(before.Extra), SqlWriteValue.From(after.Extra))
            ], owner.Dependencies().Concat([
                new(Target("excel_existing_native"), SqlWriteValue.From(before.Collateral)),
                new(Target("excel_existing_plan"), SqlWriteValue.From(forwardPlan!.OperationId()))
            ]), protocolEpoch: owner.ProtocolEpoch);
            scope = new(owner.IdentityScopes().Concat([
                new(new(SqlWriteEntity.Position, id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Position, id, SqlWriteScopeRole.Field,"qty"), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Position, id, SqlWriteScopeRole.Field,"extra_json"), SqlWriteLockMode.Exclusive)
            ]));
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (Intent.RequestFingerprint != intent.RequestFingerprint)
                throw new SqlWriteDependencyException("Исходный план Excel изменился.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Excel требует проверки после журнала.");

        private OwnedRow Current(SqlConnection conn, SqlTransaction tx, CancellationToken token)
        {
            if (ReadOwnedExistingOwner(conn, tx, owner.ContractId, token) != owner ||
                !ReadOwnedRows(conn, tx, owner.ContractId, before.Id, token).TryGetValue(before.Id, out var row))
                throw new SqlWriteDependencyException("Владелец или состав выбранной строки Excel изменился.");
            return row;
        }

        private static bool Exact(OwnedRow a, OwnedRow b) => a.Id == b.Id && a.Extra == b.Extra &&
            a.Collateral == b.Collateral &&
            BitConverter.DoubleToInt64Bits(a.Quantity) == BitConverter.DoubleToInt64Bits(b.Quantity);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            if (!Exact(Current(conn, tx, default), before))
                throw new DBConcurrencyException("Данные исходной строки Excel изменились.");
            if (forwardPlan is not null)
            {
                var projection = ReadSpecificationRows(conn, tx, owner.ContractId, "", default);
                var composition = new ExcelExistingComposition(owner.ContractId, owner.ObjectId, "", projection.NativeSections);
                if (!forwardPlan.MatchesSourceComposition(projection.Rows, projection.InsertionSystems, default, composition))
                    throw new DBConcurrencyException("Состав КП изменился после предпросмотра Excel.");
            }
            using (var update = new SqlCommand("""
                UPDATE p SET qty=@qty,extra_json=@extra FROM dbo.positions p
                JOIN dbo.systems s ON s.id=p.system_id
                WHERE p.id=@id AND s.contract_id=@contract AND CONVERT(binary(8),p.qty)=CONVERT(binary(8),@oldQty)
                  AND DATALENGTH(p.extra_json)=DATALENGTH(@oldExtra)
                  AND CONVERT(varbinary(max),p.extra_json)=CONVERT(varbinary(max),@oldExtra)
                """, conn, tx))
            {
                update.Parameters.Add("@id", SqlDbType.BigInt).Value = before.Id;
                update.Parameters.Add("@contract", SqlDbType.BigInt).Value = owner.ContractId;
                update.Parameters.Add("@qty", SqlDbType.Float).Value = after.Quantity;
                update.Parameters.Add("@oldQty", SqlDbType.Float).Value = before.Quantity;
                update.Parameters.Add("@extra", SqlDbType.NVarChar, -1).Value = after.Extra;
                update.Parameters.Add("@oldExtra", SqlDbType.NVarChar, -1).Value = before.Extra;
                if (SqlDmlCount.Execute(update) != 1) throw new DBConcurrencyException("Строка Excel не обновлена.");
            }
            using (var audit = new SqlCommand("""
                INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                VALUES(SYSDATETIME(),@user,N'position',@position,N'excel_qty',@detail,@contract,@obj)
                """, conn, tx))
            {
                CommonParams(audit, owner.ContractId, owner.ObjectId, forwardPlan?.PlanId ?? "");
                audit.Parameters.Add("@position", SqlDbType.BigInt).Value = before.Id;
                audit.Parameters.Add("@detail", SqlDbType.NVarChar, 100).Value =
                    "Excel scoped quantity/provenance; op=" + intent.OperationId.ToString("N");
                if (SqlDmlCount.Execute(audit) != 1) throw new DBConcurrencyException("Аудит строки Excel не записан.");
            }
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)));
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            if (!Exact(Current(conn, tx, default), after))
                throw new DBConcurrencyException("Итоговые нативные данные Excel не подтверждены после журнала.");
            return receipt;
        }

        internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(SqlConnection conn,
            SqlTransaction tx, CancellationToken token)
        {
            var actual = Current(conn, tx, token);
            return Exact(actual, after)
                ? Intent.Changes.ToDictionary(c => c.Target, c => c.Desired)
                : new Dictionary<SqlWriteTarget, SqlWriteValue>();
        }

        internal OwnedExistingCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation) =>
            new(FixtureNonce, owner, after, before, operation, session, null,
                SqlWriteUndoStep.FromConfirmed(session, Intent, result).CreateInverse(operation, FixtureKind));
    }
}
