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

        internal bool HasOwnedOrdinaryRateDonor(int donorId) =>
            Rows.TryGetValue(donorId, out var donor) && donor.Owner == Data.Source.Id &&
            donor.Parent is null && donor.StageSource is null;

        internal bool HasOwnedOrdinaryRatePair(int donorId, int recipientId) =>
            Materials && SourceObject > 0 && SourceObject == TargetObject && Data.Source.Id != Data.Target.Id &&
            HasOwnedOrdinaryRateDonor(donorId) &&
            Rows.TryGetValue(recipientId, out var recipient) && recipient.Owner == Data.Target.Id &&
            recipient.Parent is null && recipient.StageSource is null;

        internal bool HasOwnedPurchaseRatePair(int donorId, int recipientId) =>
            HasOwnedOrdinaryRatePair(donorId, recipientId) &&
            Rows[donorId] is { PlannedPurchaseEligible: true, ProcurementId: null, Supplier: null } donor &&
            Rows[recipientId] is { PlannedPurchaseEligible: true, ProcurementId: null, Supplier: null } recipient &&
            donor.PurchasePrice is double source && double.IsFinite(source) && source >= 0d &&
            (recipient.PurchasePrice is not double target || double.IsFinite(target) && target >= 0d) &&
            !Data.ProtectedPrices.Contains(recipientId) && SafePurchaseFormula(donor) && SafePurchaseFormula(recipient);

        private static bool SafePurchaseFormula(NativeRateRow row)
        {
            try { return HasNoRateFormula(row, "purchase_price"); }
            catch (InvalidDataException) { return false; }
        }

        internal sealed record RateSelection(int DonorId, int RecipientId,
            IReadOnlyList<(int Field, decimal Amount)>? Reviewed);

        internal OwnedCommand PrepareSingleCustomerPrice(int donorId, int recipientId, bool zeroConfirmed,
            Guid operation, Guid session, bool replaceConfirmed = false,
            IReadOnlyList<(int Field, decimal Amount)>? reviewed = null, IReadOnlyDictionary<int, int>? manualChoice = null) =>
            PrepareRates([new(donorId, recipientId, reviewed)], [RateFields.Price],
                zeroConfirmed ? new HashSet<int> { donorId } : null, replaceConfirmed, operation, session, manualChoice);

        internal OwnedCommand PrepareSingleWorkRates(int donorId, int recipientId,
            IReadOnlyList<(int Field, decimal Amount)> reviewed, bool replaceConfirmed, Guid operation, Guid session,
            IReadOnlyDictionary<int, int>? manualChoice = null) =>
            PrepareRates([new(donorId, recipientId, reviewed)], [RateFields.WorkCost, RateFields.WorkSell],
                null, replaceConfirmed, operation, session, manualChoice);

        internal OwnedCommand PrepareBatch(IReadOnlyList<RateSelection> selection, bool work, IReadOnlySet<int> zeroConfirmed,
            bool replaceConfirmed, Guid operation, Guid session, IReadOnlyDictionary<int, int>? manualChoice)
        {
            if (selection.Count < 2 || selection.Any(s => s.Reviewed is not { Count: > 0 }))
                throw new SqlWriteDependencyException("Нужен полный предпросмотр выбранных строк.");
            return PrepareRates(selection, work ? [RateFields.WorkCost, RateFields.WorkSell] : [RateFields.Price],
                work ? null : zeroConfirmed, replaceConfirmed, operation, session, manualChoice);
        }

        internal OwnedCommand PreparePurchaseRates(IReadOnlyList<RateSelection> selection, bool replaceConfirmed,
            Guid operation, Guid session, IReadOnlyDictionary<int, int>? manualChoice = null)
        {
            if (selection.Any(s => s.Reviewed is not { Count: > 0 } || !HasOwnedPurchaseRatePair(s.DonorId, s.RecipientId)))
                throw new SqlWriteDependencyException("Закупочная цена требует подтверждённой пары без поставщика, закупки, движения, акта и формулы.");
            return PrepareRates(selection, [RateFields.PurchasePrice], null, replaceConfirmed, operation, session, manualChoice);
        }

        private OwnedCommand PrepareRates(IReadOnlyList<RateSelection> selection, int[] fields, IReadOnlySet<int>? zeroConfirmed,
            bool replaceConfirmed, Guid operation, Guid session, IReadOnlyDictionary<int, int>? manualChoice)
        {
            if (selection.Count is < 1 or > MaxReadRows || selection.Select(s => s.DonorId).Distinct().Count() != selection.Count ||
                selection.Select(s => s.RecipientId).Distinct().Count() != selection.Count ||
                selection.Any(s => !HasOwnedOrdinaryRatePair(s.DonorId, s.RecipientId)))
                throw new SqlWriteDependencyException("Перенос возможен только для разных обычных строк двух КП одного объекта.");
            if (manualChoice is { Count: > 0 })
            {
                var sources = Data.Source.Rows.ToDictionary(r => r.Id);
                var targets = Data.Target.Rows.ToDictionary(r => r.Id);
                if (selection.Any(s => s.Reviewed is null) || manualChoice.Any(choice =>
                    !HasOwnedOrdinaryRatePair(choice.Key, choice.Value) ||
                    !sources.TryGetValue(choice.Key, out var source) || !targets.TryGetValue(choice.Value, out var target) ||
                    !RateTransfer.Compatible(source, target)))
                    throw new SqlWriteDependencyException("Ручная пара больше не подходит. Выберите строку заново.");
            }
            // Re-evaluate the exact manual choice on the whole match set;
            // hiding another claimant cannot authorize a different recipient.
            var pairs = RateTransfer.MakePreview(Data, fields, overwrite: replaceConfirmed, manual: manualChoice,
                allowZero: zeroConfirmed).ToDictionary(r => r.Source.Id);
            var changes = new List<SqlWriteChange>(selection.Count);
            foreach (var (donorId, recipientId, reviewed) in selection)
            {
                var explicitlySelected = manualChoice is not null && manualChoice.TryGetValue(donorId, out var picked) && picked == recipientId;
                if (pairs.GetValueOrDefault(donorId) is not { Target.Id: var matched, HasChanges: true } pair ||
                    matched != recipientId || pair.Exact == explicitlySelected || pair.SupplierChange is not null ||
                    reviewed is not null && !pair.Changes.SequenceEqual(reviewed))
                    throw new SqlWriteDependencyException("Не все выбранные строки совпали с предпросмотром. Перенос всего набора отклонён.");

                var donor = Rows[donorId];
                var recipient = Rows[recipientId];
                foreach (var (field, amount) in pair.Changes)
                {
                    var column = ColumnOfRate(field);
                    var previous = recipient.Value(column) as double?;
                    if (previous is double old &&
                            (!double.IsFinite(old) ||
                             (field == RateFields.Price && old == 0d ? zeroConfirmed?.Contains(donorId) != true : !replaceConfirmed)) ||
                        donor.Value(column) is not double rate || !double.IsFinite(rate) || rate != (double)amount ||
                        field == RateFields.Price && rate <= 0d || field is (RateFields.WorkSell or RateFields.PurchasePrice) && rate < 0d ||
                        !HasNoRateFormula(donor, column) || !HasNoRateFormula(recipient, column))
                        throw new SqlWriteDependencyException("В наборе есть неподтверждённое значение или формула. Ничего не перенесено.");
                    changes.Add(new(new(SqlWriteEntity.Position, recipientId, column), SqlWriteValue.From(previous), SqlWriteValue.From(rate)));
                }
            }
            // Identity of the complete reviewed original, not only the values being replaced.
            var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { Data.Source, Data.Target, Manual = manualChoice?.OrderBy(m => m.Key), Protection = Data.ProtectedPrices.Order(), SourceObject, TargetObject,
                    SourceCompany, TargetCompany,
                    Native = Rows.Values.OrderBy(r => r.Id) }, new JsonSerializerOptions { IncludeFields = true })));
            var witness = new SqlWriteExpectation(new(SqlWriteEntity.Contract, Data.Target.Id, "rate_transfer_original"),
                SqlWriteValue.From(proof));
            return new(this, new(operation, session, OwnedCommand.FixtureKind, changes, [witness],
                atomicGroupId: operation, protocolEpoch: Epoch), history: false);
        }
    }

    // work_cost/work_sell are planning scalars, unlike the separate work_price
    // formula key. The receipt proof still preserves the entire formula map.
    private static bool HasNoRateFormula(NativeRateRow row, string field) => field is not ("price" or "purchase_price") ||
        SqlFormulaKeyEvidence.Read(SqlWriteValue.From(row.Formulas), field).Value is null;

    internal sealed partial class OwnedCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_kp_rate_transfer";
        private static readonly string[] NativeFields =
            ["work_cost", "work_sell", "purchase_price", "price", "formulas", "supplier_id", "updated_at", "updated_by"];
        private readonly OwnedOriginal original;
        private readonly IReadOnlyDictionary<long, Dictionary<string, SqlWriteChange>> positions;
        private readonly bool history;
        private readonly bool purchase;
        private readonly SqlWriteScopePlan scopes;
        internal string FixtureNonce => original.Nonce;
        public string Kind => FixtureKind;
        internal int SourceId => original.Data.Source.Id;
        internal SqlWriteIntent Intent { get; }

        internal OwnedCommand(OwnedOriginal original, SqlWriteIntent intent, bool history)
        {
            this.original = original;
            purchase = intent.Changes.All(c => c.Target.Field == "purchase_price");
            if (intent.Changes.Count == 0 ||
                intent.Changes.Any(c => c.Target.Entity != SqlWriteEntity.Position ||
                    !original.Rows.TryGetValue(c.Target.Id, out var row) || row.Owner != original.Data.Target.Id ||
                    purchase && row is not { PlannedPurchaseEligible: true, ProcurementId: null, Supplier: null }) ||
                !(purchase || intent.Changes.All(c => c.Target.Field == "price") ||
                    intent.Changes.All(c => c.Target.Field is "work_cost" or "work_sell")))
                throw new SqlWriteDependencyException("Выберите для всего набора закупочную цену, цену клиента или расценки СМР.");
            // The six shared contract keys and the standard executor keys
            // also count. Do not silently split the user's selected batch.
            if (6 + intent.Changes.Count + intent.Changes.Count(c => c.Target.Field is "price" or "purchase_price") >
                SqlWriteScopeLocks.MaxDomainRequests)
                throw new SqlWriteDependencyException("Слишком много строк для одного переноса. Уменьшите выделение; ничего не записано.");
            positions = intent.Changes.GroupBy(c => c.Target.Id).ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Target.Field));
            this.history = history;
            Intent = intent;
            scopes = new(new[] { original.Data.Source.Id, original.Data.Target.Id }.SelectMany(id =>
                    new[] { SqlWriteScopeRole.Identity, SqlWriteScopeRole.State, SqlWriteScopeRole.Structure }.Select(role =>
                        new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Shared)))
                .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive)))
                .Concat(intent.Changes.Where(c => c.Target.Field is "price" or "purchase_price").Select(c => SqlPlainPositionRead.FieldScope(
                    new(SqlWriteEntity.Position, c.Target.Id, "formula_" + c.Target.Field), SqlWriteLockMode.Shared))));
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
                requiredObjectId: original.TargetObject, purchase: purchase);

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
            var currentTargets = current.Data.Target.Rows.Select(r => (long)r.Id).ToHashSet();
            foreach (var (position, changes) in positions)
                if (!currentTargets.Contains(position) || !current.Rows.TryGetValue(position, out var native) ||
                    !SameCoordinates(original.Rows[position], native) ||
                    (purchase || changes.ContainsKey("price")) && current.Data.ProtectedPrices.Contains(checked((int)position)) ||
                    purchase && native is not { PlannedPurchaseEligible: true, ProcurementId: null, Supplier: null } ||
                    changes.Values.Any(c => !HasNoRateFormula(native, c.Target.Field) || !c.Expected.MatchesNative(native.Value(c.Target.Field))))
                    throw new SqlWriteDependencyException("Строка или цена изменились. Перенос всего набора отклонён.");
        }

        private static bool SameNative(IReadOnlyDictionary<long, NativeRateRow> before, IReadOnlyDictionary<long, NativeRateRow> after) =>
            before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var row) &&
                SameCoordinates(pair.Value, row) && NativeFields.All(f => SqlWriteValue.From(pair.Value.Value(f)).MatchesNative(row.Value(f))));

        private static bool SameCoordinates(NativeRateRow a, NativeRateRow b) => a.Id == b.Id && a.Owner == b.Owner &&
            a.System == b.System && a.Parent == b.Parent && a.StageSource == b.StageSource &&
            a.ProcurementId == b.ProcurementId && a.PlannedPurchaseEligible == b.PlannedPurchaseEligible;

        // Only the executor's explicit terminal-proof branch may write this command.
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Перенос расценок требует записи журнала и проверки перед COMMIT.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            RequireOwnedRateIndexedRanges(conn, tx, default, purchase);
            var current = ReadCurrent(conn, tx);
            RequireCurrent(current);
            UpdateRates(conn, tx);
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
                    $" · {original.Data.Source.Title} · {positions.Count} поз.";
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
                var changes = positions.GetValueOrDefault(id);
                if (!after.Rows.TryGetValue(id, out var row) || !SameCoordinates(old, row) ||
                    NativeFields.Any(field => !(changes?.TryGetValue(field, out var change) == true
                        ? change.Desired : SqlWriteValue.From(old.Value(field))).MatchesNative(row.Value(field))))
                    throw new SqlWriteDependencyException("Проверка результата переноса не пройдена: изменилось другое значение.");
            }
            return Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,
                SqlWriteValue.From(before.Rows[c.Target.Id].Value(c.Target.Field)),
                SqlWriteValue.From(after.Rows[c.Target.Id].Value(c.Target.Field)))).ToArray();
        }

        private void UpdateRates(SqlConnection conn, SqlTransaction tx)
        {
            if (positions.Count > 1)
            {
                UpdateRateBatch(conn, tx);
                return;
            }
            var (position, changes) = positions.Single();
            // The one-row command keeps its existing direct write path.
            var assignments = string.Join(",", changes.Keys.Select(field => $"{field}=@{field}"));
            using var cmd = new SqlCommand($"""
                UPDATE p WITH (ROWLOCK) SET {assignments} FROM dbo.positions p
                JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                WHERE p.id=@position AND sy.contract_id=@contract;
                IF @@ROWCOUNT<>1 THROW 51007,N'Строка переноса больше не принадлежит КП',1;
                """, conn, tx);
            foreach (var (field, change) in changes)
                cmd.Parameters.Add("@" + field, SqlDbType.Float).Value = change.Desired.Value ?? DBNull.Value;
            cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Data.Target.Id;
            cmd.ExecuteNonQuery();
        }
    }
}
