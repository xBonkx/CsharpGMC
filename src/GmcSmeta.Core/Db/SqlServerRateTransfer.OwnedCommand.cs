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

        internal bool HasOwnedOrdinaryRatePair(int donorId, int recipientId) =>
            Materials && SourceObject > 0 && SourceObject == TargetObject && Data.Source.Id != Data.Target.Id &&
            Rows.TryGetValue(donorId, out var donor) && donor.Owner == Data.Source.Id &&
            Rows.TryGetValue(recipientId, out var recipient) && recipient.Owner == Data.Target.Id &&
            donor.Parent is null && donor.StageSource is null && recipient.Parent is null && recipient.StageSource is null;

        // One exact, unprotected material match. Replacing the reviewed native
        // value requires explicit confirmation. No other field is written.
        internal OwnedCommand PrepareSingleCustomerPrice(int donorId, int recipientId, bool zeroConfirmed,
            Guid operation, Guid session, bool replaceConfirmed = false)
        {
            if (!HasOwnedOrdinaryRatePair(donorId, recipientId))
                throw new SqlWriteDependencyException("Перенос возможен только между обычными строками двух КП одного объекта.");
            var donor = Rows[donorId];
            var recipient = Rows[recipientId];
            if (recipient.Price is double previous &&
                    (!double.IsFinite(previous) || (previous == 0d ? !zeroConfirmed : !replaceConfirmed)) ||
                donor.Price is not double rate || !double.IsFinite(rate) || rate <= 0d ||
                !HasNoCustomerFormula(donor) || !HasNoCustomerFormula(recipient))
                throw new SqlWriteDependencyException("Нужна цена без формулы; замену заполненной цены нужно подтвердить.");

            // Keep the entire match set: hiding other sources may not turn
            // an ambiguous match into a confirmed automatic match.
            var pairs = RateTransfer.MakePreview(Data, [RateFields.Price], overwrite: replaceConfirmed,
                allowZero: zeroConfirmed ? new HashSet<int> { donorId } : null);
            if (pairs.SingleOrDefault(r => r.Source.Id == donorId) is not
                { Exact: true, Target.Id: var matched, Changes: [{ Field: RateFields.Price, Amount: var amount }] } ||
                matched != recipientId || rate != (double)amount)
                throw new SqlWriteDependencyException("Нет точного совпадения или исходная цена связана с актом, этапом или другим режимом НДС.");
            var target = new SqlWriteTarget(SqlWriteEntity.Position, recipientId, "price");
            var change = new SqlWriteChange(target, SqlWriteValue.From(recipient.Price), SqlWriteValue.From(rate));
            // Identity of the complete reviewed original, not only the values being replaced.
            var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { Data.Source, Data.Target, Protection = Data.ProtectedPrices.Order(), SourceObject, TargetObject,
                    SourceCompany, TargetCompany,
                    Native = Rows.Values.OrderBy(r => r.Id) }, new JsonSerializerOptions { IncludeFields = true })));
            var witness = new SqlWriteExpectation(new(SqlWriteEntity.Contract, Data.Target.Id, "rate_transfer_original"),
                SqlWriteValue.From(proof));
            return new(this, new(operation, session, OwnedCommand.FixtureKind, [change], [witness],
                atomicGroupId: operation, protocolEpoch: Epoch), history: false);
        }
    }

    private static bool HasNoCustomerFormula(NativeRateRow row) =>
        SqlFormulaKeyEvidence.Read(SqlWriteValue.From(row.Formulas), "price").Value is null;

    internal sealed partial class OwnedCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_kp_rate_transfer";
        private static readonly string[] NativeFields =
            ["work_cost", "work_sell", "purchase_price", "price", "formulas", "supplier_id", "updated_at", "updated_by"];
        private readonly OwnedOriginal original;
        private readonly SqlWriteChange change;
        private readonly bool history;
        private readonly SqlWriteScopePlan scopes;
        internal string FixtureNonce => original.Nonce;
        public string Kind => FixtureKind;
        internal int SourceId => original.Data.Source.Id;
        internal SqlWriteIntent Intent { get; }

        internal OwnedCommand(OwnedOriginal original, SqlWriteIntent intent, bool history)
        {
            this.original = original;
            if (intent.Changes is not [{ Target: { Entity: SqlWriteEntity.Position, Field: "price" } } onePrice] ||
                !original.Rows.TryGetValue(onePrice.Target.Id, out var row) || row.Owner != original.Data.Target.Id)
                throw new SqlWriteDependencyException("Перенос допускает только одну цену клиента КП-получателя.");
            change = onePrice;
            this.history = history;
            Intent = intent;
            scopes = new(new[] { original.Data.Source.Id, original.Data.Target.Id }.SelectMany(id =>
                    new[] { SqlWriteScopeRole.Identity, SqlWriteScopeRole.State, SqlWriteScopeRole.Structure }.Select(role =>
                        new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Shared)))
                .Append(SqlPlainPositionRead.FieldScope(change.Target, SqlWriteLockMode.Exclusive))
                .Append(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Position, change.Target.Id, "formula_price"),
                    SqlWriteLockMode.Shared)));
            _ = scopes.WithExecutorPrefix(intent.OperationId); // reject oversized atomics, never split a reviewed operation
        }

        internal OwnedCommand CreateInverse(Guid operation, Guid session, SqlWriteExecutionResult result) =>
            new(original, SqlWriteUndoStep.FromConfirmed(session, Intent, result).CreateInverse(operation, Kind),
                history: true);

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scopes; }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (!ReferenceEquals(intent, Intent))
                throw new InvalidOperationException("Требуется исходное подтверждение переноса.");
        }

        private OwnedOriginal ReadCurrent(SqlConnection conn, SqlTransaction tx) =>
            ReadOwned(conn, tx, original.Nonce, original.Epoch, original.Data.Source.Id,
                original.Data.Target.Id, original.Materials, default,
                requiredObjectId: original.TargetObject);

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, FixtureNonce);
            SqlWriteProtocolAdmission.RequireEpoch(conn, tx, intent);
            // ApplyAndRecord proves indexed ranges and exact originals together before taking business locks.
        }

        internal void RequireCurrent(OwnedOriginal current)
        {
            if (current.SourceObject != original.SourceObject || current.TargetObject != original.TargetObject ||
                current.SourceCompany != original.SourceCompany || current.TargetCompany != original.TargetCompany ||
                !history && (!current.Data.Equals(original.Data) || !SameNative(original.Rows, current.Rows)))
                throw new SqlWriteDependencyException("КП изменились после предпросмотра. Сначала сверьте перенос.");
            var id = change.Target.Id;
            if (!current.Data.Target.Rows.Any(r => r.Id == id) || !current.Rows.TryGetValue(id, out var native) ||
                !SameCoordinates(original.Rows[id], native) || !HasNoCustomerFormula(native) ||
                current.Data.ProtectedPrices.Contains(checked((int)id)) || !change.Expected.MatchesNative(native.Price))
                throw new SqlWriteDependencyException("Строка или цена изменились. Перенос отклонён.");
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
            RequireOwnedRateIndexedRanges(conn, tx, default);
            var current = ReadCurrent(conn, tx);
            RequireCurrent(current);
            UpdatePrice(conn, tx);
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
                    $" · {original.Data.Source.Title} · 1 поз.";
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
            foreach (var (id, old) in before.Rows)
            {
                if (!after.Rows.TryGetValue(id, out var row) || !SameCoordinates(old, row) ||
                    NativeFields.Any(field => !(id == change.Target.Id && field == "price"
                        ? change.Desired : SqlWriteValue.From(old.Value(field))).MatchesNative(row.Value(field))))
                    throw new SqlWriteDependencyException("Проверка результата переноса не пройдена: изменилось другое значение.");
            }
            var idWritten = change.Target.Id;
            return [new(change.Target, SqlWriteValue.From(before.Rows[idWritten].Price),
                SqlWriteValue.From(after.Rows[idWritten].Price))];
        }

        private void UpdatePrice(SqlConnection conn, SqlTransaction tx)
        {
            using var cmd = new SqlCommand("""
                UPDATE p WITH (ROWLOCK) SET price=@price FROM dbo.positions p
                JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                WHERE p.id=@position AND sy.contract_id=@contract;
                IF @@ROWCOUNT<>1 THROW 51007,N'Строка переноса больше не принадлежит КП',1;
                """, conn, tx);
            cmd.Parameters.Add("@price", SqlDbType.Float).Value = change.Desired.Value ?? DBNull.Value;
            cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = change.Target.Id;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Data.Target.Id;
            cmd.ExecuteNonQuery();
        }
    }
}
