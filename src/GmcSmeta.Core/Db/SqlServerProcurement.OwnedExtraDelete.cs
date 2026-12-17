using System.Collections.ObjectModel;
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    internal sealed record ExtraOrder(long SystemId, long PositionId, long? Order);
    internal sealed record ExtraDeleteNativeProof(string Digest, IReadOnlyDictionary<long,long> ProcurementIds);
    internal sealed record OwnedExtraDeletePreview(IReadOnlyList<ExtraDeleteDecision> Decisions, OwnedExtraDelete? Command);

    // Reuse the displayed procurement projection and existing deletion policy.
    // Freeze the exact destructive intent before opening the confirmation.
    internal static Task<OwnedExtraDeletePreview> CaptureOwnedExtraDeleteAsync(string connection, string nonce,
        ScopedBuySnapshot displayed, IReadOnlyList<long> positionIds, Guid operation, Guid session,
        CancellationToken token = default)
    {
        var ids = positionIds.ToArray();
        if (ids.Length is < 1 or > 2500 || ids.Any(id => id <= 0) ||
            ids.Distinct().Count() != ids.Length || !displayed.WriteScope || !displayed.ProjectionAdmitted ||
            displayed.Snapshot.Day != DateTime.Today)
            throw new SqlWriteDependencyException("Требуется точный актуальный состав дополнительных закупок.");
        var selected = ids.ToHashSet();
        var before = displayed.Snapshot.Rows.Where(r => selected.Contains(r.PositionId)).ToDictionary(r => r.PositionId);
        if (before.Count != ids.Length || before.Values.Any(r => !r.OutOfKp || r.ParentPositionId is not null || r.Work))
            throw new SqlWriteDependencyException("Выберите корневые дополнительные закупки вне КП.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed.Cursor);
            using (var admission = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1", conn, tx))
            {
                admission.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = OwnedExtraDelete.FixtureKind;
                if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(admission, ct)) != 1)
                    throw new SqlWriteDependencyException("Удаление дополнительных закупок ещё не допущено.");
            }
            var contract = displayed.ContractId;
            var owner = ReadIndependentExtraDeleteOwner(conn, tx, contract, ct);
            var identity = owner.Identity;
            if (identity.ProtocolEpoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола закупок.");
            foreach (var chunk in ids.Chunk(MaxIncrementalBuyRows))
            {
                using var cmd = new SqlCommand(BuyRowsQuery(chunk.Length, includeProcurementIdentity: true), conn, tx);
                cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
                for (var i = 0; i < chunk.Length; i++)
                    cmd.Parameters.Add($"@pos{i}", SqlDbType.BigInt).Value = chunk[i];
                using var cancellation = SqlReadCancellation.Register(cmd, ct);
                using var reader = SqlReadCancellation.ExecuteReader(cmd, ct);
                var rows = ReadBuyRows(reader, displayed.Snapshot.Day, ct);
                if (rows.Count != chunk.Length || rows.Select(r => r.PositionId).Distinct().Count() != chunk.Length ||
                    rows.Any(r => !before.TryGetValue(r.PositionId, out var original) ||
                        !SameExtraPreview(original, r)) || reader.NextResult())
                    throw new SqlWriteDependencyException("Строки изменились. Обновите закупки перед удалением.");
            }
            var plan = InspectExtras(conn, tx, contract, ids, ct).ToArray();
            var decisions = Array.AsReadOnly(plan.Select(p => p.Decision).ToArray());
            if (plan.Any(p => p.Decision.State != "READY"))
                return new OwnedExtraDeletePreview(decisions, null);
            RequireExtraDeleteNoCascades(conn, tx);
            var proof = ReadExtraDeleteProof(conn, tx, contract, plan, ct);
            var systems = plan.Select(p => p.SystemId).Distinct().ToArray();
            var orders = ReadExtraOrders(conn, tx, contract, systems, ct);
            if (!MatchesExtraOrders(displayed.Snapshot, systems, orders))
                throw new SqlWriteDependencyException("Состав или порядок системы изменился. Обновите закупки перед удалением.");
            var signedHistoryProof = owner.HasSignedActs
                ? ReadSignedExtraDeletionProof(conn, tx, contract, ids, ct) : null;
            var foreignHistoryProof = owner.HasForeignActLines
                ? ReadForeignExtraDeletionProof(conn, tx, contract, ids, ct) : null;
            return new OwnedExtraDeletePreview(decisions,
                new OwnedExtraDelete(nonce, cursor, identity, plan, proof, orders, operation, session,
                    owner.StageTarget, signedHistoryProof, foreignHistoryProof));
        }, token);
    }

    private static bool SameExtraPreview(BuyRow before, BuyRow current) =>
        (before with { Flags = Array.Empty<string>() }) == (current with { Flags = Array.Empty<string>() }) &&
        before.Flags.SequenceEqual(current.Flags, StringComparer.Ordinal);

    private static SqlSectionIdentity ReadExtraDeleteOwner(SqlConnection conn, SqlTransaction tx, int contract,
        CancellationToken token, bool allowIndependentStage = false)
    {
        using var cmd = new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var identity = SqlSectionIdentity.ReadOwned(reader, contract, token);
        if (reader.NextResult() || (!allowIndependentStage && identity.StageOf is not null))
            throw new SqlWriteDependencyException("Удаление связанных строк этапа требует отдельного атомарного маршрута.");
        return identity;
    }

    internal sealed record ExtraDeleteOwner(SqlSectionIdentity Identity, SqlWriteValue StageTarget,
        bool HasSignedActs = false, bool HasForeignActLines = false);

    private static ExtraDeleteOwner ReadIndependentExtraDeleteOwner(SqlConnection conn, SqlTransaction tx, int contract,
        CancellationToken token)
    {
        using var cmd = new SqlCommand(SqlSectionOrderOriginal.IndependentExtraDeleteIdentitySql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        token.ThrowIfCancellationRequested();
        if (reader.FieldCount != 18 || reader.GetName(15) != "stage_sum" ||
            reader.GetName(16) != "has_signed_acts" || reader.GetFieldType(16) != typeof(bool) ||
            reader.GetName(17) != "has_foreign_act_lines" || reader.GetFieldType(17) != typeof(bool) || !reader.Read())
            throw new SqlWriteDependencyException("Не подтверждён владелец дополнительных закупок.");
        var identity = SqlSectionIdentity.ReadOwnedRow(reader, contract, 0);
        var stageTarget = SqlWriteValue.From(reader.IsDBNull(15) ? null : (object)reader.GetDouble(15));
        var hasSignedActs = reader.GetBoolean(16);
        var hasForeignActLines = reader.GetBoolean(17);
        if (reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Удаление связанных строк этапа требует отдельного атомарного маршрута.");
        token.ThrowIfCancellationRequested();
        return new(identity, stageTarget, hasSignedActs, hasForeignActLines);
    }

    // Later readback is not a new structural admission. Check the same
    // legal owner without rescanning the entire position/section graph or
    // requiring the agreement row_version/lock state to remain unchanged.
    private static bool ExtraReadbackOwnerMatches(SqlConnection conn, SqlTransaction tx,
        SqlSectionIdentity expected, CancellationToken token)
    {
        using var cmd = new SqlCommand("SELECT " + SqlSectionOrderOriginal.OwnedIdentityColumns + " " +
            SqlSectionOrderOriginal.OwnedIdentityFrom, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = expected.ContractId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read())
        {
            if (reader.NextResult()) throw new InvalidDataException("Unexpected extra owner result.");
            return false;
        }
        var actual = SqlSectionIdentity.ReadOwnedRow(reader, expected.ContractId, 0);
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous extra owner result.");
        return (actual with { AgreementVersion = expected.AgreementVersion, Locked = expected.Locked,
            Number = expected.Number, BaseNumber = expected.BaseNumber }) == expected;
    }

    internal static Task<ScopedBuySnapshot> ReadOwnedExtraDeletionAsync(string cs, string nonce,
        int contract, OwnedExtraDelete command, SqlWriteExecutionResult result, CancellationToken token = default,
        SqlWriteFeedCursor? displayed = null, SqlWriteFeedCursor? historyBasis = null)
    {
        SqlWriteReceipt.RequireConfirmed(command.Intent.ClientSessionId, command.Intent, result);
        if (command.Intent.Changes.Single(c => c.Target.Entity == SqlWriteEntity.Contract).Target.Id != contract ||
            command.FixtureNonce != nonce)
            throw new SqlWriteDependencyException("Квитанция относится к другому договору.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var snapshot = CaptureOwnedBuySnapshot(conn, tx, contract, ct, displayed, historyBasis);
            return snapshot with { ConfirmedExtraDeletion =
                (command.Intent.OperationId, command.CaptureConfirmedAbsence(conn, tx, snapshot.Cursor, result, ct)) };
        }, token);
    }

    private static void RequireExtraDeleteNoCascades(SqlConnection conn, SqlTransaction tx)
    {
        using var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM sys.foreign_keys WHERE referenced_object_id IN " +
            "(OBJECT_ID(N'dbo.positions'),OBJECT_ID(N'dbo.procurement')) AND delete_referential_action<>0", conn, tx);
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 0)
            throw new SqlWriteDependencyException("Каскадное удаление не допущено.");
    }

    private static string ExtraIdList(IEnumerable<long> values)
    {
        var ids = values.Distinct().OrderBy(id => id).ToArray();
        if (ids.Length is < 1 or > 2500 || ids.Any(id => id <= 0))
            throw new SqlWriteDependencyException("Некорректный состав удаления.");
        return string.Join(",", ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));
    }

    // Only selected native rows, including nulls, original text and exact
    // floating-point values; no full document snapshot retained.
    private static ExtraDeleteNativeProof ReadExtraDeleteProof(SqlConnection conn, SqlTransaction tx, int contract,
        IReadOnlyList<ExtraInspection> plan, CancellationToken token, IReadOnlyDictionary<long,long>? expectedProcurementIds = null)
    {
        if (plan.Any(p => p.ProcurementCount is < 0 or > 1))
            throw new SqlWriteDependencyException("Для удаления нужна однозначная связь с закупкой.");
        var ids = ExtraIdList(plan.Select(p => p.Decision.PositionId));
        var selectedProcurement = plan.Where(p => p.ProcurementCount == 1).Select(p => p.Decision.PositionId).ToHashSet();
        var procurementIds = new Dictionary<long,long>(selectedProcurement.Count);
        var physicalIds = new HashSet<long>();
        using var cmd = new SqlCommand(
            "SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@id AND p.id IN (" + ids + ") ORDER BY p.id; " +
            "SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@id AND p.id IN (" + ids +
            ") ORDER BY pr.id;", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var digest = SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            SqlWriteBinaryCodec.Text(writer, "extra-deletion-v1");
            void EncodeRows(long expected, bool positions)
            {
                var physicalOrdinal = positions ? -1 : reader.GetOrdinal("id");
                var positionOrdinal = positions ? -1 : reader.GetOrdinal("position_id");
                writer.Write(reader.FieldCount);
                for (var i = 0; i < reader.FieldCount; i++)
                    SqlWriteBinaryCodec.Text(writer, reader.GetName(i));
                long count = 0;
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count > expected || positions && !reader.IsDBNull(reader.GetOrdinal("stage_src")))
                        throw new SqlWriteDependencyException("Изменились состав или связь дополнительной строки.");
                    if (!positions)
                    {
                        var positionId = SqlInteger.ReadInt64(reader, positionOrdinal);
                        var procurementId = SqlInteger.ReadInt64(reader, physicalOrdinal);
                        if (!selectedProcurement.Contains(positionId) || procurementId <= 0 ||
                            !procurementIds.TryAdd(positionId, procurementId) || !physicalIds.Add(procurementId) ||
                            expectedProcurementIds is not null &&
                                (!expectedProcurementIds.TryGetValue(positionId, out var originalId) || originalId != procurementId))
                            throw new SqlWriteDependencyException("Изменилась точная связь позиции с закупкой.");
                    }
                    writer.Write(true);
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        var value = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        writer.Write(value is byte[]);
                        if (value is byte[] bytes) { writer.Write(bytes.Length); writer.Write(bytes); }
                        else SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(value));
                    }
                }
                writer.Write(false);
                if (count != expected) throw new SqlWriteDependencyException("Изменился исходный состав удаления.");
            }
            EncodeRows(plan.Count, true);
            if (!reader.NextResult()) throw new InvalidDataException("Нет исходных закупочных строк.");
            EncodeRows(plan.Sum(p => p.ProcurementCount), false);
            if (reader.NextResult()) throw new InvalidDataException("Неоднозначный исходный состав.");
        });
        return new(digest, procurementIds);
    }

    private static ExtraOrder[] ReadExtraOrders(SqlConnection conn, SqlTransaction tx, int contract,
        long[] systems, CancellationToken token) =>
        ReadExtraOrders(conn, tx, contract, systems, token, excluded: null, out _);

    private static ExtraOrder[] ReadExtraOrders(SqlConnection conn, SqlTransaction tx, int contract,
        long[] systems, CancellationToken token, HashSet<long>? excluded, out string? survivorAmounts)
    {
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH(UPDLOCK,HOLDLOCK)";
        // Start from systems: an empty system must still exist under the same owner.
        // Position order alone misses a replaced or repriced procurement
        // row. The schema's unique position_id keeps this join one-to-one.
        // Include it only for the transaction-local survivor witness.
        var money = excluded is null ? "" : ",p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,pr.id,pr.cost_price";
        var procurementHold = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH(HOLDLOCK)";
        var procurement = excluded is null ? "" :
            " LEFT JOIN dbo.procurement pr" + procurementHold + " ON pr.position_id=p.id";
        using var cmd = new SqlCommand("SELECT sy.id,p.id,p.[order]" + money + " FROM dbo.systems sy" + hint +
            " LEFT JOIN dbo.positions p" + hint + " ON p.system_id=sy.id" + procurement +
            " WHERE sy.contract_id=@id AND sy.id IN (" +
            ExtraIdList(systems) + ") ORDER BY sy.id,p.[order],p.id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<ExtraOrder>();
        var seenSystems = new HashSet<long>();
        void Read(BinaryWriter? witness)
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var systemId = SqlInteger.ReadInt64(reader, 0);
                seenSystems.Add(systemId);
                if (reader.IsDBNull(1)) continue;
                if (rows.Count >= SqlWriteBinaryCodec.MaxItems)
                    throw new SqlWriteDependencyException("Состав порядка превышает допустимый размер атомарного пакета.");
                var positionId = SqlInteger.ReadInt64(reader, 1);
                rows.Add(new(systemId, positionId, reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader, 2)));
                if (witness is null || excluded!.Contains(positionId)) continue;
                witness.Write(positionId);
                var hasProcurement = !reader.IsDBNull(9);
                witness.Write(hasProcurement);
                if (hasProcurement) witness.Write(SqlInteger.ReadInt64(reader, 9));
                for (var field = 3; field < 11; field++)
                {
                    if (field == 9) continue; // Physical procurement PK encoded above.
                    var hasValue = !reader.IsDBNull(field);
                    witness.Write(hasValue);
                    if (hasValue) witness.Write(BitConverter.DoubleToInt64Bits(reader.GetDouble(field)));
                }
            }
        }
        survivorAmounts = null;
        if (excluded is null) Read(null);
        else survivorAmounts = SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            SqlWriteBinaryCodec.Text(writer, "extra-delete-survivor-amounts-v2");
            Read(writer);
        });
        if (reader.NextResult()) throw new InvalidDataException("Неоднозначный порядок закупок.");
        if (!seenSystems.SetEquals(systems))
            throw new SqlWriteDependencyException("Изменился владелец системы закупок.");
        return rows.ToArray();
    }

    // The full BuySnapshot already carries every native position order and
    // every system, including empty ones. Use it at both ends of deletion:
    // never adopt a peer's newly read order during preview, or mistake a
    // disappeared empty system for a confirmed surviving system after ACK.
    internal static bool MatchesExtraOrders(BuySnapshot snapshot, IReadOnlyList<long> systems,
        IReadOnlyList<ExtraOrder> orders)
    {
        var affected = systems.ToHashSet();
        var present = new HashSet<long>();
        foreach (var system in snapshot.Systems)
            if (affected.Contains(system.Id) && !present.Add(system.Id))
                return false;
        if (!present.SetEquals(affected)) return false;

        return snapshot.Rows.Where(r => affected.Contains(r.SystemId))
            .Select(r => new ExtraOrder(r.SystemId, r.PositionId, r.PositionOrder))
            .OrderBy(r => r.SystemId).ThenBy(r => r.Order).ThenBy(r => r.PositionId)
            .SequenceEqual(orders);
    }

    private static string ExtraOrderProof(IEnumerable<ExtraOrder> orders) =>
        SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            foreach (var row in orders)
            {
                writer.Write(row.SystemId);
                writer.Write(row.PositionId);
                writer.Write(row.Order.HasValue);
                if (row.Order is long order) writer.Write(order);
            }
        });

    internal sealed class OwnedExtraDelete : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_procurement_extra_delete";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly SqlWriteFeedCursor cursor;
        private readonly SqlSectionIdentity identity;
        private readonly ExtraDeleteOwner owner;
        private readonly ExtraInspection[] plan;
        private readonly string proof;
        private readonly string? signedHistoryProof;
        private readonly string? foreignHistoryProof;
        private readonly IReadOnlyDictionary<long,long> procurementIds;
        private readonly ExtraOrder[] originalOrders, expectedOrders;
        private readonly long[] ids, systems;

        internal OwnedExtraDelete(string nonce, SqlWriteFeedCursor cursor, SqlSectionIdentity identity,
            ExtraInspection[] plan, ExtraDeleteNativeProof proof, ExtraOrder[] orders, Guid operation, Guid session,
            SqlWriteValue? stageTarget = null, string? signedHistoryProof = null, string? foreignHistoryProof = null)
        {
            if (!Guid.TryParseExact(nonce, "N", out _) || cursor.IsPartial ||
                identity.ProtocolEpoch != cursor.ProtocolEpoch ||
                identity.Locked || !identity.Schema32Fixture || plan.Length is < 1 or > 2500 ||
                proof.Digest.Length != 64 || !proof.Digest.All(Uri.IsHexDigit) ||
                plan.Any(p => p.Decision.State != "READY" || p.SystemId <= 0 || p.ProcurementCount is < 0 or > 1))
                throw new SqlWriteDependencyException("Не подтверждён исходный состав удаления.");
            FixtureNonce = nonce;
            this.cursor = cursor;
            this.identity = identity;
            if (signedHistoryProof is not null &&
                (signedHistoryProof.Length != 64 || !signedHistoryProof.All(Uri.IsHexDigit)))
                throw new SqlWriteDependencyException("Требуется точный исходный состав подписанных КС.");
            this.signedHistoryProof = signedHistoryProof;
            if (foreignHistoryProof is not null &&
                (foreignHistoryProof.Length != 64 || !foreignHistoryProof.All(Uri.IsHexDigit)))
                throw new SqlWriteDependencyException("Требуется точный исходный состав связанных строк КС.");
            this.foreignHistoryProof = foreignHistoryProof;
            owner = new(identity, stageTarget ?? SqlWriteValue.From(null), signedHistoryProof is not null,
                foreignHistoryProof is not null);
            if (owner.StageTarget.Value is not (null or double))
                throw new SqlWriteDependencyException("Требуется исходная сумма этапа SQL FLOAT или NULL.");
            this.plan = plan.ToArray();
            this.proof = proof.Digest;
            var captured = proof.ProcurementIds.ToDictionary(pair => pair.Key, pair => pair.Value);
            var expectedProcurement = this.plan.Where(p => p.ProcurementCount == 1).Select(p => p.Decision.PositionId).ToHashSet();
            if (!expectedProcurement.SetEquals(captured.Keys) || captured.Values.Any(id => id <= 0) ||
                captured.Values.Distinct().Count() != captured.Count)
                throw new SqlWriteDependencyException("Исходные ID закупок не соответствуют составу удаления.");
            procurementIds = new ReadOnlyDictionary<long,long>(captured);
            originalOrders = orders.ToArray();
            ids = this.plan.Select(p => p.Decision.PositionId).OrderBy(id => id).ToArray();
            systems = this.plan.Select(p => p.SystemId).Distinct().OrderBy(id => id).ToArray();
            var selected = ids.ToHashSet();
            var byId = originalOrders.ToDictionary(r => r.PositionId);
            if (ids.Length != selected.Count || ids.Any(id => id <= 0) ||
                originalOrders.Any(r => r.PositionId <= 0 || r.SystemId <= 0) ||
                !originalOrders.SequenceEqual(originalOrders.OrderBy(r => r.SystemId).ThenBy(r => r.Order).ThenBy(r => r.PositionId)) ||
                this.plan.Any(p => !byId.TryGetValue(p.Decision.PositionId, out var row) || row.SystemId != p.SystemId) ||
                !systems.ToHashSet().SetEquals(originalOrders.Select(r => r.SystemId)))
                throw new SqlWriteDependencyException("Исходный порядок не соответствует удалению.");
            expectedOrders = originalOrders.Where(r => !selected.Contains(r.PositionId))
                .GroupBy(r => r.SystemId).SelectMany(g => g.Select((r, i) => r with { Order = (long)i })).ToArray();
            var changes = ids.Select(id => new SqlWriteChange(new(SqlWriteEntity.Position, id, "extra_delete"),
                    SqlWriteValue.From(this.proof), SqlWriteValue.From(null)))
                .Append(new SqlWriteChange(new(SqlWriteEntity.Contract, identity.ContractId, "extra_delete_order"),
                    SqlWriteValue.From(ExtraOrderProof(originalOrders)), SqlWriteValue.From(ExtraOrderProof(expectedOrders))));
            var dependencies = identity.Dependencies().Append(new SqlWriteExpectation(
                new(SqlWriteEntity.Contract, identity.ContractId, "stage_sum"), owner.StageTarget));
            if (signedHistoryProof is not null)
                dependencies = dependencies.Append(new SqlWriteExpectation(
                    new(SqlWriteEntity.Contract, identity.ContractId, "extra_delete_signed_history"),
                    SqlWriteValue.From(signedHistoryProof)));
            if (foreignHistoryProof is not null)
                dependencies = dependencies.Append(new SqlWriteExpectation(
                    new(SqlWriteEntity.Contract, identity.ContractId, "extra_delete_foreign_history"),
                    SqlWriteValue.From(foreignHistoryProof)));
            Intent = new(operation, session, Kind, changes, dependencies,
                atomicGroupId: operation, protocolEpoch: cursor.ProtocolEpoch);
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new SqlWriteDependencyException("Требуется исходное намерение удаления.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            // Renumbering and membership deletion are document-structural;
            // this fence is local to the affected contract, not the database.
            return new(identity.IdentityScopes().Append(new SqlWriteScopeRequest(
                new(SqlWriteEntity.Contract, identity.ContractId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Extra deletion requires terminal journal proof.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var contract = checked((int)identity.ContractId);
            RequireExtraDeleteNoCascades(conn, tx);
            // Accept earlier disjoint amount changes; compare this transaction's
            // locked, pre-DML survivors, not the previously displayed amounts.
            var excluded = ids.ToHashSet();
            if (ReadIndependentExtraDeleteOwner(conn, tx, contract, default) != owner ||
                !InspectExtras(conn, tx, contract, plan.Select(p => p.Decision.PositionId).ToArray()).SequenceEqual(plan) ||
                ReadExtraDeleteProof(conn, tx, contract, plan, default, procurementIds).Digest != proof ||
                !ReadExtraOrders(conn, tx, contract, systems, default, excluded, out var survivorAmounts)
                    .SequenceEqual(originalOrders) ||
                survivorAmounts is null || !MatchesSignedHistory(conn, tx, contract) ||
                !MatchesForeignHistory(conn, tx, contract))
                throw new SqlWriteDependencyException("Исходные строки, связи или порядок изменились. Удаление отменено целиком.");
            ApplyExtraDeletion(conn, tx, contract, plan, procurementIds);
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            VerifyTerminalDeletion(conn, tx, excluded, survivorAmounts);
            return receipt;
        }

        // Only on a new operation, after journal INSERT and under the same
        // transaction/scope. Reconciling an already applied operation must not
        // depend on later mutations of the procurement list.
        private void VerifyTerminalDeletion(SqlConnection conn, SqlTransaction tx, HashSet<long> excluded,
            string survivorAmounts)
        {
            var contract = checked((int)identity.ContractId);
            if (ReadIndependentExtraDeleteOwner(conn, tx, contract, default) != owner ||
                !ReadExtraOrders(conn, tx, contract, systems, default, excluded,
                    out var actualSurvivorAmounts).SequenceEqual(expectedOrders) ||
                !string.Equals(survivorAmounts, actualSurvivorAmounts, StringComparison.Ordinal) ||
                !ExtraDeletionAbsent(conn, tx, ids, default, procurementIds) ||
                !MatchesSignedHistory(conn, tx, contract) ||
                !MatchesForeignHistory(conn, tx, contract))
                throw new InvalidDataException("После записи квитанции не подтверждены удаление, порядок или владелец.");
        }

        // Only local signed owners need this additional bounded proof; the
        // ordinary route does not read the KS graph. Do not compare it during
        // reconciliation: a later legitimate edit is not evidence of replay.
        private bool MatchesSignedHistory(SqlConnection conn, SqlTransaction tx, int contract) =>
            signedHistoryProof is null ||
            ReadSignedExtraDeletionProof(conn, tx, contract, ids, default) == signedHistoryProof;

        private bool MatchesForeignHistory(SqlConnection conn, SqlTransaction tx, int contract) =>
            foreignHistoryProof is null ||
            ReadForeignExtraDeletionProof(conn, tx, contract, ids, default) == foreignHistoryProof;

        internal bool CaptureConfirmedAbsence(SqlConnection conn, SqlTransaction tx, SqlWriteFeedCursor next,
            SqlWriteExecutionResult result, CancellationToken token)
        {
            SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
            return next.IsCompletedContinuationOf(cursor) && ExtraReadbackOwnerMatches(conn, tx, identity, token) &&
                ExtraDeletionAbsent(conn, tx, ids, token, procurementIds);
        }

        internal bool MatchesReadback(ScopedBuySnapshot current, Guid owner, SqlWriteExecutionResult result)
        {
            SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            if (current.ContractId != identity.ContractId || !current.Cursor.IsCompletedContinuationOf(cursor) ||
                current.ConfirmedExtraDeletion is not { NativeAbsent: true } evidence ||
                evidence.OperationId != Intent.OperationId)
                return false;
            var deleted = ids.ToHashSet();
            if (current.Snapshot.Rows.Any(r => deleted.Contains(r.PositionId))) return false;
            return MatchesExtraOrders(current.Snapshot, systems, expectedOrders);
        }
    }
}
