using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    internal sealed class OwnedOriginal
    {
        internal readonly string Nonce;
        internal readonly Guid Epoch;
        internal TransferData Data { get; }
        internal readonly bool Materials;
        internal readonly long SourceObject, TargetObject;
        internal readonly long? SourceCompany, TargetCompany;
        internal readonly IReadOnlyDictionary<long, NativeRateRow> Rows;

        internal OwnedOriginal(string nonce, Guid epoch, TransferData data, bool materials,
            IEnumerable<NativeRateRow> native, long sourceObject, long targetObject,
            long? sourceCompany = null, long? targetCompany = null)
        {
            Nonce = nonce;
            Epoch = epoch;
            Data = new(Freeze(data.Source), Freeze(data.Target), data.ProtectedPrices);
            Materials = materials;
            SourceObject = sourceObject;
            TargetObject = targetObject;
            SourceCompany = sourceCompany;
            TargetCompany = targetCompany;
            Rows = new System.Collections.ObjectModel.ReadOnlyDictionary<long, NativeRateRow>(native.ToDictionary(row => row.Id));
            static RateDocument Freeze(RateDocument doc) => doc with { Rows = Array.AsReadOnly(doc.Rows.ToArray()) };
        }

        internal OwnedCommand Prepare(IReadOnlyList<int> fields, bool overwrite,
            IReadOnlyDictionary<int, int> manual, IReadOnlySet<int> excluded, IReadOnlySet<int> allowZero, Guid operation, Guid session)
        {
            if (fields.Count == 0 || fields.Distinct().Count() != fields.Count ||
                fields.Any(f => f is < RateFields.WorkCost or > RateFields.Price) ||
                Materials != fields.Any(f => f is RateFields.PurchasePrice or RateFields.Price))
                throw new SqlWriteDependencyException("Изменились выбранные столбцы. Проверьте перенос заново.");
            var rows = RateTransfer.MakePreview(Data, fields, overwrite, manual, excluded, allowZero);
            var changes = new List<SqlWriteChange>();
            var targets = new Dictionary<SqlWriteTarget, long>();
            var stamp = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified);
            foreach (var row in rows.Where(row => row.HasChanges))
            {
                if (row.Target is null || !Rows.TryGetValue(row.Target.Id, out var current) || current.Owner != Data.Target.Id ||
                    !Rows.TryGetValue(row.Source.Id, out var source) || source.Owner != Data.Source.Id)
                    throw new SqlWriteDependencyException("Пара строк для переноса больше недоступна.");
                foreach (var (field, amount) in row.Changes)
                    Append(SqlWriteEntity.Position, current.Id, ColumnOfRate(field), (double)amount);
                var reset = row.Changes.Where(c => c.Field is RateFields.PurchasePrice or RateFields.Price).ToArray();
                if (reset.Length != 0)
                    Append(SqlWriteEntity.Position, current.Id, "formulas", ResetRateFormulas(current.Formulas, reset.Select(c => c.Field)));
                if (row.SupplierChange is not null)
                {
                    if (current.ProcurementId is not long id || source.Supplier is not long supplier ||
                        supplier != row.Source.SupplierId)
                        throw new SqlWriteDependencyException("Весь перенос отменён: сначала создайте запись закупки для поставщика в КП-получателе.");
                    Append(SqlWriteEntity.Procurement, id, "supplier_id", supplier);
                    Append(SqlWriteEntity.Procurement, id, "updated_at", stamp);
                    Append(SqlWriteEntity.Procurement, id, "updated_by", Environment.UserName);
                }

                void Append(SqlWriteEntity entity, long id, string field, object? desired)
                {
                    var before = SqlWriteValue.From(current.Value(field));
                    var after = SqlWriteValue.From(desired);
                    if (before.Equals(after)) return;
                    var target = new SqlWriteTarget(entity, id, field);
                    changes.Add(new(target, before, after));
                    targets.Add(target, current.Id);
                }
            }
            if (changes.Count == 0) throw new SqlWriteDependencyException("Нет расценок для переноса.");
            // Identity of the complete reviewed original, not only the values being replaced.
            var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { Data.Source, Data.Target, Protection = Data.ProtectedPrices.Order(), SourceObject, TargetObject,
                    SourceCompany, TargetCompany,
                    Native = Rows.Values.OrderBy(r => r.Id) }, new JsonSerializerOptions { IncludeFields = true })));
            var witness = new SqlWriteExpectation(new(SqlWriteEntity.Contract, Data.Target.Id, "rate_transfer_original"),
                SqlWriteValue.From(proof));
            return new(this, new(operation, session, OwnedCommand.FixtureKind, changes, [witness],
                atomicGroupId: operation, protocolEpoch: Epoch), targets, history: false);
        }
    }

    internal sealed partial class OwnedCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_kp_rate_transfer";
        private static readonly string[] NativeFields =
            ["work_cost", "work_sell", "purchase_price", "price", "formulas", "supplier_id", "updated_at", "updated_by"];
        private readonly OwnedOriginal original;
        private readonly IReadOnlyDictionary<SqlWriteTarget, long> writtenRows;
        private readonly bool history;
        private readonly SqlWriteScopePlan scopes;
        internal string FixtureNonce => original.Nonce;
        public string Kind => FixtureKind;
        internal SqlWriteIntent Intent { get; }

        internal OwnedCommand(OwnedOriginal original, SqlWriteIntent intent, IReadOnlyDictionary<SqlWriteTarget, long> targets, bool history)
        {
            this.original = original;
            writtenRows = targets;
            this.history = history;
            Intent = intent;
            scopes = new(new[] { original.Data.Source.Id, original.Data.Target.Id }.SelectMany(id =>
                    new[] { SqlWriteScopeRole.Identity, SqlWriteScopeRole.State, SqlWriteScopeRole.Structure }.Select(role =>
                        new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Shared)))
                .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive)))
                .Concat(intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.Procurement).Select(c =>
                    new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement, c.Target.Id,
                        SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared))));
            _ = scopes.WithExecutorPrefix(intent.OperationId); // reject oversized atomics, never split a reviewed operation
        }

        internal OwnedCommand CreateInverse(Guid operation, Guid session, SqlWriteExecutionResult result) =>
            new(original, SqlWriteUndoStep.FromConfirmed(session, Intent, result).CreateInverse(operation, Kind),
                writtenRows, history: true);

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scopes; }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (!ReferenceEquals(intent, Intent))
                throw new InvalidOperationException("Требуется исходное подтверждение переноса.");
        }

        private OwnedOriginal ReadCurrent(SqlConnection conn, SqlTransaction tx) =>
            ReadOwned(conn, tx, original.Nonce, original.Epoch, original.Data.Source.Id,
                original.Data.Target.Id, original.Materials, default);

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, FixtureNonce);
            SqlWriteProtocolAdmission.RequireEpoch(conn, tx, intent);
            RequireCurrent(ReadCurrent(conn, tx));
        }

        internal void RequireCurrent(OwnedOriginal current)
        {
            if (current.SourceObject != original.SourceObject || current.TargetObject != original.TargetObject ||
                current.SourceCompany != original.SourceCompany || current.TargetCompany != original.TargetCompany ||
                !history && (!current.Data.Equals(original.Data) || !SameNative(original.Rows, current.Rows)))
                throw new SqlWriteDependencyException("КП изменились после предпросмотра. Сначала сверьте перенос.");
            var membership = current.Data.Target.Rows.Select(r => (long)r.Id).ToHashSet();
            foreach (var change in Intent.Changes)
            {
                var id = writtenRows[change.Target];
                if (!membership.Contains(id) || !current.Rows.TryGetValue(id, out var native) ||
                    !SameCoordinates(original.Rows[id], native) ||
                    change.Target.Field == "price" && current.Data.ProtectedPrices.Contains(checked((int)id)) ||
                    !change.Expected.MatchesNative(native.Value(change.Target.Field)))
                    throw new SqlWriteDependencyException("Строка, цена или реквизит переноса изменились. Весь пакет отклонён.");
            }
        }

        private static bool SameNative(IReadOnlyDictionary<long, NativeRateRow> before, IReadOnlyDictionary<long, NativeRateRow> after) =>
            before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var row) &&
                SameCoordinates(pair.Value, row) && NativeFields.All(f => SqlWriteValue.From(pair.Value.Value(f)).MatchesNative(row.Value(f))));

        private static bool SameCoordinates(NativeRateRow a, NativeRateRow b) => a.Id == b.Id && a.Owner == b.Owner &&
            a.System == b.System && a.Parent == b.Parent && a.StageSource == b.StageSource && a.ProcurementId == b.ProcurementId;

        // Only the executor's explicit terminal-proof branch may write this command.
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Перенос расценок требует записи журнала и проверки перед COMMIT.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var current = ReadCurrent(conn, tx);
            RequireCurrent(current);
            foreach (var group in intent.Changes.GroupBy(c => (c.Target.Entity, c.Target.Id)))
                UpdateRates(conn, tx, group.Key.Entity, group.Key.Id, writtenRows[group.First().Target], group.ToArray());
            using (var audit = new SqlCommand("""
                INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id)
                VALUES (SYSDATETIME(),@user,N'contract',@id,N'update',@details,@id,@object)
                """, conn, tx))
            {
                audit.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
                audit.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Data.Target.Id;
                audit.Parameters.Add("@object", SqlDbType.BigInt).Value = original.TargetObject;
                audit.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                    (history ? "История переноса расценок" : "Перенос расценок") +
                    $" · {original.Data.Source.Title} · {writtenRows.Values.Distinct().Count()} поз.";
                audit.ExecuteNonQuery();
            }
            var applied = RequireResult(current, ReadCurrent(conn, tx));
            var receipt = new SqlWriteReceipt(intent, applied);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            _ = RequireResult(current, ReadCurrent(conn, tx));
            return receipt;
        }

        internal SqlWriteAppliedChange[] RequireResult(OwnedOriginal before, OwnedOriginal after)
        {
            static RateDocument Shape(RateDocument doc) => doc with {
                Rows = doc.Rows.Select(r => r with { Prices = [], Formulas = "", SupplierId = null, Supplier = "" }).ToArray() };
            var beforeShape = new TransferData(Shape(before.Data.Source), Shape(before.Data.Target), before.Data.ProtectedPrices);
            var afterShape = new TransferData(Shape(after.Data.Source), Shape(after.Data.Target), after.Data.ProtectedPrices);
            if (before.SourceObject != after.SourceObject || before.TargetObject != after.TargetObject ||
                before.SourceCompany != after.SourceCompany || before.TargetCompany != after.TargetCompany ||
                !beforeShape.Equals(afterShape) || before.Rows.Count != after.Rows.Count)
                throw new SqlWriteDependencyException("Проверка результата переноса не пройдена: изменилась структура КП.");
            var mutations = Intent.Changes.ToDictionary(c => (writtenRows[c.Target], c.Target.Field), c => c.Desired);
            foreach (var (id, old) in before.Rows)
            {
                if (!after.Rows.TryGetValue(id, out var row) || !SameCoordinates(old, row) ||
                    NativeFields.Any(f => !(mutations.GetValueOrDefault((id, f)) ?? SqlWriteValue.From(old.Value(f)))
                        .MatchesNative(row.Value(f))))
                    throw new SqlWriteDependencyException("Проверка результата переноса не пройдена: изменилось другое значение.");
            }
            return Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,
                SqlWriteValue.From(before.Rows[writtenRows[c.Target]].Value(c.Target.Field)),
                SqlWriteValue.From(after.Rows[writtenRows[c.Target]].Value(c.Target.Field)))).ToArray();
        }

        private void UpdateRates(SqlConnection conn, SqlTransaction tx, SqlWriteEntity entity, long id, long row,
            IReadOnlyList<SqlWriteChange> fields)
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            var set = new List<string>();
            foreach (var change in fields)
            {
                var name = change.Target.Field;
                var type = (entity, name) switch
                {
                    (SqlWriteEntity.Position, "work_cost" or "work_sell" or "purchase_price" or "price") => SqlDbType.Float,
                    (SqlWriteEntity.Position, "formulas") => SqlDbType.NVarChar,
                    (SqlWriteEntity.Procurement, "supplier_id") => SqlDbType.BigInt,
                    (SqlWriteEntity.Procurement, "updated_at") => SqlDbType.DateTime2,
                    (SqlWriteEntity.Procurement, "updated_by") => SqlDbType.NVarChar,
                    _ => throw new InvalidOperationException("Некорректное поле для переноса.")
                };
                var parameter = "@field" + set.Count;
                var p = cmd.Parameters.Add(parameter, type);
                if (name == "formulas") p.Size = -1;
                if (name == "updated_by") p.Size = 64;
                p.Value = change.Desired.Value ?? DBNull.Value;
                set.Add($"[{name}]={parameter}");
            }
            var target = entity == SqlWriteEntity.Position ? "p" : "pr";
            var join = entity == SqlWriteEntity.Position ? "" : " JOIN dbo.procurement pr ON pr.position_id=p.id";
            cmd.CommandText = $"UPDATE {target} SET {string.Join(",", set)} FROM dbo.positions p{join}" +
                $" JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@position AND {target}.id=@id AND sy.contract_id=@contract;" +
                " IF @@ROWCOUNT<>1 THROW 51007,N'Строка переноса больше не принадлежит КП',1;";
            cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = row;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Data.Target.Id;
            cmd.ExecuteNonQuery();
        }
    }
}
