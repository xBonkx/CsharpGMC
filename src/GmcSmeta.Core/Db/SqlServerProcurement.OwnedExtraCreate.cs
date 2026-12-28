using System.Data;
using System.IO;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    internal sealed record ExtraDestination(SystemChoice? System, long NextPositionOrder, long? NewSystemOrder);

    // Compare the destination displayed when the user chose it; a new
    // baseline must never silently replace the chosen section.
    internal static Task<OwnedExtraCreate> PrepareOwnedExtraCreateAsync(string cs, string nonce,
        ScopedBuySnapshot displayed, long? selectedSystem, string name, string unit, decimal quantity,
        decimal? cost, Guid operation, Guid session, CancellationToken token = default)
    {
        if (ValidateExtra(name, unit, quantity, cost) is { } problem)
            throw new ArgumentException(problem);
        if (!displayed.WriteScope || !displayed.ProjectionAdmitted || displayed.Snapshot.Day != DateTime.Today ||
            selectedSystem is <= 0)
            throw new SqlWriteDependencyException("Нет актуального исходного снимка закупок.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed.Cursor);
            using (var admission = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1", conn, tx))
            {
                admission.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = OwnedExtraCreate.FixtureKind;
                if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(admission, ct)) != 1)
                    throw new SqlWriteDependencyException("Создание дополнительных закупок ещё не допущено.");
            }
            var identity = ReadExtraDeleteOwner(conn, tx, displayed.ContractId, ct);
            if (identity.ProtocolEpoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола закупок.");
            var destination = ReadExtraDestination(conn, tx, displayed.ContractId, selectedSystem, ct);
            RequireDisplayedExtraDestination(displayed.Snapshot, selectedSystem, destination);
            return new OwnedExtraCreate(nonce, cursor, identity, selectedSystem, destination,
                name, unit, quantity, cost, operation, session,
                SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct));
        }, token);
    }

    internal static void RequireDisplayedExtraDestination(BuySnapshot displayed, long? selectedSystem,
        ExtraDestination destination)
    {
        var expectedId = selectedSystem ?? displayed.DefaultExtraSystemId;
        var expected = expectedId is long id ? displayed.Systems.SingleOrDefault(s => s.Id == id) : null;
        if (destination.System != expected || expectedId.HasValue && expected is null)
            throw new SqlWriteDependencyException("Выбранный раздел изменился. Обновите закупки.");
        if (expected is not null)
        {
            var next = displayed.Rows.Where(r => r.SystemId == expected.Id).Select(r => r.PositionOrder).Max() ?? -1L;
            if (destination.NextPositionOrder != checked(next + 1))
                throw new SqlWriteDependencyException("Порядок раздела изменился. Обновите закупки.");
        }
        else if (destination.NewSystemOrder !=
            checked((long)displayed.Systems.Select(s => (int?)s.Order).Max().GetValueOrDefault(-1) + 1))
            throw new SqlWriteDependencyException("Состав разделов изменился. Обновите закупки.");
    }

    private static ExtraDestination ReadExtraDestination(SqlConnection conn, SqlTransaction tx, int contract,
        long? selectedSystem, CancellationToken token)
    {
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH(UPDLOCK,HOLDLOCK)";
        using var cmd = new SqlCommand("""
            DECLARE @chosen bigint;
            SELECT TOP(1) @chosen=id FROM dbo.systems
            """ + hint + """
             WHERE contract_id=@id AND ((@system IS NOT NULL AND id=@system) OR
                (@system IS NULL AND
            """ + " " + DefaultExtraSystemNameSql + """
            )) ORDER BY id;
            SELECT sy.id,sy.parent_id,sy.name,sy.[order],sy.stage_sys_src,
                (SELECT COALESCE(MAX(CONVERT(bigint,p.[order])),-1)+1 FROM dbo.positions p
            """ + hint + """
                 WHERE p.system_id=sy.id)
            FROM dbo.systems sy WHERE sy.id=@chosen;
            IF @chosen IS NULL
              SELECT COALESCE(MAX(CONVERT(bigint,[order])),-1)+1 FROM dbo.systems
            """ + hint + """
             WHERE contract_id=@id;
            ELSE SELECT CAST(NULL AS bigint);
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = (object?)selectedSystem ?? DBNull.Value;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        SystemChoice? system = null;
        long next = 0;
        if (reader.Read())
        {
            if (!reader.IsDBNull(4) || reader.IsDBNull(2) || reader.IsDBNull(3))
                throw new SqlWriteDependencyException("Связанный раздел этапа не допущен к созданию.");
            system = new(SqlInteger.ReadInt64(reader, 0), reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1),
                reader.GetString(2), SqlInteger.ReadInt32(reader, 3));
            next = SqlInteger.ReadInt64(reader, 5);
            if (reader.Read()) throw new InvalidDataException("Неоднозначный раздел закупок.");
        }
        if (!reader.NextResult() || !reader.Read()) throw new InvalidDataException("Нет исходного порядка разделов.");
        long? newOrder = reader.IsDBNull(0) ? null : SqlInteger.ReadInt64(reader, 0);
        if (reader.Read() || reader.NextResult() || selectedSystem.HasValue && system is null ||
            next is < 0 or > int.MaxValue || newOrder is < 0 or > int.MaxValue)
            throw new SqlWriteDependencyException("Некорректный исходный раздел закупок.");
        return new(system, next, newOrder);
    }

    internal static Task<ScopedBuySnapshot> ReadOwnedExtraCreationAsync(string cs, string nonce,
        int contract, OwnedExtraCreate command, SqlWriteExecutionResult result, CancellationToken token = default,
        SqlWriteFeedCursor? displayed = null, SqlWriteFeedCursor? historyBasis = null)
    {
        SqlWriteReceipt.RequireConfirmed(command.Intent.ClientSessionId, command.Intent, result);
        if (command.Intent.Changes.Single().Target.Id != contract || command.FixtureNonce != nonce)
            throw new SqlWriteDependencyException("Квитанция относится к другому договору.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var snapshot = CaptureOwnedBuySnapshot(conn, tx, contract, ct, displayed, historyBasis);
            return snapshot with { ConfirmedExtraCreation =
                (command.Intent.OperationId, command.CaptureConfirmedId(conn, tx, snapshot.Cursor, result, ct)) };
        }, token);
    }

    internal sealed class OwnedExtraCreate : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_procurement_extra_create";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly SqlWriteFeedCursor cursor;
        private readonly SqlSectionIdentity identity;
        private readonly ExtraDestination destination;
        private readonly long? selectedSystem;
        private readonly string name, unit;
        private readonly decimal quantity;
        private readonly decimal? cost;
        private readonly bool requiresProtectedIdentity;
        private long? confirmedPositionId, confirmedSystemId, confirmedProcurementId;

        internal OwnedExtraCreate(string nonce, SqlWriteFeedCursor cursor, SqlSectionIdentity identity,
            long? selectedSystem, ExtraDestination destination, string name, string unit, decimal quantity,
            decimal? cost, Guid operation, Guid session, bool requiresProtectedIdentity)
        {
            if (ValidateExtra(name, unit, quantity, cost) is { } problem) throw new ArgumentException(problem);
            if (!Guid.TryParseExact(nonce, "N", out _) || cursor.IsPartial ||
                identity.ProtocolEpoch != cursor.ProtocolEpoch || !identity.Schema32Fixture || identity.Locked ||
                identity.StageOf is not null || selectedSystem is <= 0 ||
                selectedSystem.HasValue && selectedSystem != destination.System?.Id ||
                (destination.System is null) != destination.NewSystemOrder.HasValue ||
                destination.NextPositionOrder is < 0 or > int.MaxValue ||
                destination.NewSystemOrder is < 0 or > int.MaxValue ||
                destination.System is { Id: <= 0 })
                throw new SqlWriteDependencyException("Не подтверждён исходный раздел создания.");
            FixtureNonce = nonce;
            this.cursor = cursor;
            this.identity = identity;
            this.selectedSystem = selectedSystem;
            this.destination = destination;
            this.name = name.Trim();
            this.unit = unit.Trim();
            this.quantity = quantity;
            this.cost = cost;
            this.requiresProtectedIdentity = requiresProtectedIdentity;
            SqlWriteExpectation Field(string field, object? value) =>
                new(new(SqlWriteEntity.Contract, identity.ContractId, field), SqlWriteValue.From(value));
            Intent = new(operation, session, Kind,
                [new(new(SqlWriteEntity.Contract, identity.ContractId, "extra_create"),
                    SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
                identity.Dependencies().Concat([
                    Field("extra_selected_system", selectedSystem), Field("extra_system", destination.System?.Id),
                    Field("extra_system_name", destination.System?.Name), Field("extra_system_parent", destination.System?.ParentId),
                    Field("extra_system_order", destination.System?.Order), Field("extra_new_system_order", destination.NewSystemOrder),
                    Field("extra_position_order", destination.NextPositionOrder), Field("extra_name", this.name),
                    Field("extra_unit", this.unit), Field("extra_qty", (double)quantity), Field("extra_cost", (double?)cost)
                ]).Concat(requiresProtectedIdentity
                    ? [Field("extra_protected_identity", true)]
                    : Array.Empty<SqlWriteExpectation>()), protocolEpoch: cursor.ProtocolEpoch);
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new SqlWriteDependencyException("Требуется исходное намерение создания.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            return new(identity.IdentityScopes().Append(new SqlWriteScopeRequest(
                new(SqlWriteEntity.Contract, identity.ContractId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireIntent(intent);
            var contract = checked((int)identity.ContractId);
            if (ReadExtraDeleteOwner(conn, tx, contract, default) != identity ||
                ReadExtraDestination(conn, tx, contract, selectedSystem, default) != destination)
                throw new SqlWriteDependencyException("Исходный раздел или порядок изменились. Создание отменено.");
            var result = ApplyAddExtra(conn, tx, contract, destination.System?.Id,
                name, unit, quantity, cost, intent.OperationId);
            if (!result.Saved || result.Id is not > 0) throw new SqlWriteDependencyException(result.Error ?? "Строка не создана.");
            if (result.CreatedSystemId is not > 0 || cost.HasValue != (result.CreatedProcurementId is > 0))
                throw new InvalidDataException("Нет точных ключей созданной строки закупки.");
            var change = intent.Changes.Single();
            var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            {
                GeneratedIdentity = requiresProtectedIdentity
                    ? new ExtraGeneratedIdentity(result.Id.Value, result.CreatedSystemId.Value, result.CreatedProcurementId)
                        .Encode(intent, FixtureNonce)
                    : null
            };
            if (record)
                SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            // The provisional journal can fire triggers too. Verify just once, after
            // the last write, so rollback includes both the creation and its receipt.
            if (ReadCreatedId(conn, tx, default, result.CreatedSystemId, result.CreatedProcurementId) != result.Id ||
                ReadExtraDeleteOwner(conn, tx, contract, default) != identity)
                throw new InvalidDataException("Созданная строка не соответствует точным исходным реквизитам.");
            confirmedPositionId = result.Id;
            confirmedSystemId = result.CreatedSystemId;
            confirmedProcurementId = result.CreatedProcurementId;
            return receipt;
        }

        // Count marker candidates before checking the full audit payload and live row.
        // OUTPUT alone is pre-trigger evidence, never proof of current data.
        internal long? ReadCreatedId(SqlConnection conn, SqlTransaction tx, CancellationToken token,
            long? createdSystemId = null, long? createdProcurementId = null)
        {
            using var cmd = new SqlCommand("""
                WITH marker AS (
                    SELECT TOP(2) entity_id,details FROM dbo.change_log
                    WHERE contract_id=@contract AND object_id=@object AND entity=N'position' AND action=N'create'
                      AND RIGHT(details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker ORDER BY id
                ), witness AS (SELECT entity_id,details,COUNT_BIG(*) OVER() AS witnesses FROM marker)
                SELECT p.id,w.witnesses FROM witness w JOIN dbo.positions p ON p.id=w.entity_id
                JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@contract
                WHERE (@created_system IS NULL OR sy.id=@created_system)
                  AND ((@system IS NOT NULL AND sy.id=@system
                    AND (sy.parent_id=@system_parent OR sy.parent_id IS NULL AND @system_parent IS NULL)
                    AND sy.[order]=@existing_system_order
                    AND CONVERT(varbinary(max),sy.name)=CONVERT(varbinary(max),@system_name))
                    OR (@system IS NULL AND sy.parent_id IS NULL AND sy.[order]=@system_order
                        AND sy.name COLLATE Latin1_General_100_BIN2=N'Вне КП' AND DATALENGTH(sy.name)=DATALENGTH(N'Вне КП')
                        AND sy.smr_amount IS NULL AND DATALENGTH(sy.heading)=0 AND DATALENGTH(sy.source_num)=0))
                  AND sy.stage_sys_src IS NULL AND p.parent_id IS NULL AND p.stage_src IS NULL
                  AND p.catalog_item_id IS NULL AND p.out_of_kp=1 AND p.[order]=@position_order
                  AND p.name COLLATE Latin1_General_100_BIN2=@name AND DATALENGTH(p.name)=DATALENGTH(@name)
                  AND p.unit COLLATE Latin1_General_100_BIN2=@unit AND DATALENGTH(p.unit)=DATALENGTH(@unit)
                  AND p.qty=@qty AND p.price=0 AND p.purchase_price IS NULL
                  AND DATALENGTH(p.num)=0 AND DATALENGTH(p.basis)=0 AND DATALENGTH(p.note)=0
                  AND DATALENGTH(p.extra_json)=0 AND DATALENGTH(p.formulas)=0
                  AND p.source_row IS NULL AND p.area_manual IS NULL AND p.work_price IS NULL
                  AND DATALENGTH(p.cost_note)=0 AND DATALENGTH(p.cost_color)=0 AND p.work_sell IS NULL AND p.work_cost IS NULL
                  AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id OR child.stage_src=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
                  AND ((@cost IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)
                        AND DATALENGTH(w.details)=DATALENGTH(@audit_details)
                        AND CONVERT(varbinary(max),w.details)=CONVERT(varbinary(max),@audit_details))
                    OR (@cost IS NOT NULL AND (SELECT COUNT_BIG(*) FROM dbo.procurement pr WHERE pr.position_id=p.id)=1
                      AND EXISTS(SELECT 1 FROM dbo.procurement pr
                        CROSS APPLY (VALUES (@pair_prefix+CONVERT(nvarchar(20),p.id)+N':'+
                            CONVERT(nvarchar(20),sy.id)+N':'+CONVERT(nvarchar(20),pr.id)+N']'+@marker)) pair(audit_details)
                        WHERE pr.position_id=p.id AND pr.id>0 AND pr.cost_price=@cost
                        AND (@created_procurement IS NULL OR pr.id=@created_procurement)
                        AND DATALENGTH(w.details)=DATALENGTH(pair.audit_details)
                        AND CONVERT(varbinary(max),w.details)=CONVERT(varbinary(max),pair.audit_details)
                        AND pr.supplier_id IS NULL AND DATALENGTH(pr.stage)=0 AND DATALENGTH(pr.order_ref)=0
                        AND DATALENGTH(pr.invoice_ref)=0 AND pr.due_date IS NULL AND DATALENGTH(pr.replacement)=0
                        AND DATALENGTH(pr.note)=0 AND pr.direct_to_site=0
                        AND CONVERT(varbinary(max),pr.source)=CONVERT(varbinary(max),N'buy')
                        AND DATALENGTH(pr.responsible)=0 AND pr.paid_date IS NULL
                        AND pr.buy_name COLLATE Latin1_General_100_BIN2=@name AND DATALENGTH(pr.buy_name)=DATALENGTH(@name))));
                """, conn, tx);
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = identity.ContractId;
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = identity.ObjectId;
            var marker = SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
            cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 64).Value = marker;
            cmd.Parameters.Add("@audit_details", SqlDbType.NVarChar, -1).Value = "вне КП: " + name + marker;
            cmd.Parameters.Add("@pair_prefix", SqlDbType.NVarChar, -1).Value = "вне КП: " + name + " [S-01-PAIR:";
            cmd.Parameters.Add("@created_procurement", SqlDbType.BigInt).Value = (object?)createdProcurementId ?? DBNull.Value;
            cmd.Parameters.Add("@created_system", SqlDbType.BigInt).Value = (object?)createdSystemId ?? DBNull.Value;
            cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = (object?)destination.System?.Id ?? DBNull.Value;
            cmd.Parameters.Add("@system_parent", SqlDbType.BigInt).Value = (object?)destination.System?.ParentId ?? DBNull.Value;
            cmd.Parameters.Add("@existing_system_order", SqlDbType.Int).Value = (object?)destination.System?.Order ?? DBNull.Value;
            cmd.Parameters.Add("@system_name", SqlDbType.NVarChar, -1).Value = (object?)destination.System?.Name ?? DBNull.Value;
            cmd.Parameters.Add("@system_order", SqlDbType.BigInt).Value = (object?)destination.NewSystemOrder ?? DBNull.Value;
            cmd.Parameters.Add("@position_order", SqlDbType.BigInt).Value = destination.NextPositionOrder;
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
            cmd.Parameters.Add("@unit", SqlDbType.NVarChar, 32).Value = unit;
            cmd.Parameters.Add("@qty", SqlDbType.Float).Value = (double)quantity;
            cmd.Parameters.Add("@cost", SqlDbType.Float).Value = (object?)(double?)cost ?? DBNull.Value;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!reader.Read())
            {
                if (reader.NextResult()) throw new InvalidDataException("Неоднозначная квитанция создания.");
                return null;
            }
            var id = SqlInteger.ReadInt64(reader, 0);
            var witnesses = SqlInteger.ReadInt64(reader, 1);
            if (reader.Read() || reader.NextResult() || id <= 0 || witnesses != 1) return null;
            return id;
        }

        internal long? CaptureConfirmedId(SqlConnection conn, SqlTransaction tx, SqlWriteFeedCursor next,
            SqlWriteExecutionResult result, CancellationToken token)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
            if (!next.IsCompletedContinuationOf(cursor) || !ExtraReadbackOwnerMatches(conn, tx, identity, token))
                return null;
            if (requiresProtectedIdentity || receipt.GeneratedIdentity is not null)
            {
                var payload = SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), ExtraGeneratedIdentity.PayloadBytes,
                    token);
                if (payload is null || receipt.GeneratedIdentity is { } emitted && !emitted.AsSpan().SequenceEqual(payload))
                    return null;
                var proof = ExtraGeneratedIdentity.Decode(payload, Intent, FixtureNonce);
                if (cost.HasValue != proof.ProcurementId.HasValue)
                    return null;
                return ReadCreatedId(conn, tx, token, proof.SystemId, proof.ProcurementId) == proof.PositionId
                    ? proof.PositionId : null;
            }

            // Compatibility only for a v1 command prepared on a slotless fixture.
            // Normal ACK carries the captured keys. A fresh cost-bearing recovery
            // must match the durable pair in the audit; old marker-only audits
            // cannot prove a procurement PK and must not accept a replacement row.
            var id = ReadCreatedId(conn, tx, token, confirmedSystemId, confirmedProcurementId);
            return confirmedPositionId is long expected && id != expected ? null : id;
        }

        internal bool MatchesReadback(ScopedBuySnapshot current, Guid owner, SqlWriteExecutionResult result)
        {
            SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            return current.ContractId == identity.ContractId && current.Cursor.IsCompletedContinuationOf(cursor) &&
                current.ConfirmedExtraCreation is { } evidence && evidence.OperationId == Intent.OperationId &&
                evidence.PositionId is long id && current.Snapshot.Rows.Count(r => r.PositionId == id) == 1;
        }
    }
    // Ordered roles, not a set: a position, system and procurement row may
    // have the same numeric key in three independent SQL namespaces.
    internal readonly record struct ExtraGeneratedIdentity(long PositionId, long SystemId, long? ProcurementId)
    {
        private const int Version = 3;
        internal static int PayloadBytes => SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch: true)
            - sizeof(int) + 16 + 3 * sizeof(long);

        internal byte[] Encode(SqlWriteIntent intent, string nonce)
        {
            Validate();
            if (intent.ProtocolEpoch is not Guid epoch || epoch == Guid.Empty)
                throw new InvalidDataException("Generated extra identity requires an admitted epoch.");
            using var buffer = new MemoryStream(PayloadBytes);
            using var writer = new BinaryWriter(buffer);
            SqlWriteBinaryCodec.WriteJournalIdentity(writer, Version, intent.OperationId, intent.ClientSessionId,
                epoch, intent.RequestFingerprint);
            SqlWriteBinaryCodec.WriteGuid(writer, Owner(nonce));
            writer.Write(PositionId);
            writer.Write(SystemId);
            writer.Write(ProcurementId.GetValueOrDefault());
            return buffer.ToArray();
        }

        internal static ExtraGeneratedIdentity Decode(byte[] payload, SqlWriteIntent intent, string nonce)
        {
            if (payload.Length != PayloadBytes || intent.ProtocolEpoch is not Guid epoch || epoch == Guid.Empty)
                throw new InvalidDataException("Invalid generated extra identity size or epoch.");
            using var reader = new BinaryReader(new MemoryStream(payload, writable: false));
            if (!SqlWriteBinaryCodec.MatchesJournalIdentity(reader, Version, intent.OperationId, intent.ClientSessionId,
                    epoch, intent.RequestFingerprint) || SqlWriteBinaryCodec.ReadGuid(reader) != Owner(nonce))
                throw new InvalidDataException("Generated extra identity belongs to another operation or fixture.");
            var position = reader.ReadInt64();
            var system = reader.ReadInt64();
            var procurement = reader.ReadInt64();
            var value = new ExtraGeneratedIdentity(position, system, procurement == 0 ? null : procurement);
            value.Validate();
            return value;
        }

        private void Validate()
        {
            if (PositionId <= 0 || SystemId <= 0 || ProcurementId is <= 0)
                throw new InvalidDataException("Invalid generated extra native keys.");
        }

        private static Guid Owner(string nonce) => SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)
            ? Guid.ParseExact(nonce, "N")
            : throw new InvalidDataException("Generated extra identity requires a canonical fixture owner.");
    }

}
