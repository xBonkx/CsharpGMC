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
        internal readonly bool SupplierTouchSlot;
        internal readonly long SourceObject, TargetObject;
        internal readonly ReviewedRateObjects? ReviewedObjects;
        internal readonly long? SourceCompany, TargetCompany;
        internal readonly IReadOnlyDictionary<long, NativeRateRow> Rows;

        internal OwnedOriginal(string nonce, Guid epoch, TransferData data, bool materials,
            IEnumerable<NativeRateRow> native, long sourceObject, long targetObject,
            long? sourceCompany = null, long? targetCompany = null, ReviewedRateObjects? reviewedObjects = null,
            bool supplierTouchSlot = false)
        {
            Nonce = nonce;
            Epoch = epoch;
            Data = new(Freeze(data.Source), Freeze(data.Target), data.ProtectedPrices);
            Materials = materials;
            SupplierTouchSlot = supplierTouchSlot;
            SourceObject = sourceObject;
            TargetObject = targetObject;
            ReviewedObjects = reviewedObjects;
            SourceCompany = sourceCompany;
            TargetCompany = targetCompany;
            Rows = new System.Collections.ObjectModel.ReadOnlyDictionary<long, NativeRateRow>(native.ToDictionary(row => row.Id));
            static RateDocument Freeze(RateDocument doc) => doc with { Rows = Array.AsReadOnly(doc.Rows.ToArray()) };
        }

        internal bool HasOwnedOrdinaryRateDonor(int donorId) =>
            Rows.TryGetValue(donorId, out var donor) && donor.Owner == Data.Source.Id &&
            donor.Parent is null && donor.StageSource is null;

        internal bool HasOwnedOrdinaryRatePair(int donorId, int recipientId) =>
            Materials && SourceObject > 0 && (ReviewedObjects?.Matches(SourceObject,TargetObject) ?? (SourceObject == TargetObject)) &&
            Data.Source.Id != Data.Target.Id &&
            HasOwnedOrdinaryRateDonor(donorId) &&
            Rows.TryGetValue(recipientId, out var recipient) && recipient.Owner == Data.Target.Id &&
            recipient.Parent is null && recipient.StageSource is null;

        internal bool HasOwnedPurchaseRatePair(int donorId, int recipientId) =>
            HasOwnedOrdinaryRatePair(donorId, recipientId) &&
            Rows[donorId] is { CanKeepPurchase: true } donor && Rows[recipientId] is { CanKeepPurchase: true } recipient &&
            // The legacy transfer never changes a recipient's supplier when the donor has none.
            (donor.Supplier is null || donor.Supplier == recipient.Supplier &&
                donor.RetainedPlan?.SupplierName == recipient.RetainedPlan?.SupplierName ||
             SupplierTouchSlot &&
                donor.Supplier is >0 && (recipient.ProcurementId is >0 || recipient.CanCreatePurchase && TargetCompany is (null or >0)) && donor.Supplier!=recipient.Supplier) &&
            donor.PurchasePrice is double source && double.IsFinite(source) && source >= 0d &&
            (recipient.PurchasePrice is not double target || double.IsFinite(target) && target >= 0d) &&
            !Data.ProtectedPrices.Contains(recipientId) && EligibleFormulaPair(donor,recipient,"purchase_price");

        internal bool NeedsSupplierSwitch(int donorId,int recipientId) => Rows.TryGetValue(donorId,out var donor) &&
            Rows.TryGetValue(recipientId,out var recipient) && donor.Supplier is >0 && donor.Supplier!=recipient.Supplier;

        // Stock fill-blank behavior, or the explicit price-only mode even
        // during replacement. Retain the exact native purchase assignment (or
        // its proved absence); a caption alone never identifies a supplier.
        internal bool KeepsReviewedSupplier(TransferRow pair, bool overwrite, bool preserveSuppliers = false) =>
            pair.SupplierChange is null && pair.Target is { } target &&
            pair.Changes.Length == 1 && pair.Changes[0].Field == RateFields.PurchasePrice &&
            Rows.TryGetValue(pair.Source.Id, out var from) && Rows.TryGetValue(target.Id, out var to) &&
            from.Supplier is > 0 && from.Supplier != to.Supplier &&
            from.Supplier == pair.Source.SupplierId && to.Supplier == target.SupplierId &&
            (preserveSuppliers || !overwrite && to.Supplier is > 0 && to.PurchasePrice is null && target.Rate(RateFields.PurchasePrice) is null) &&
            !string.IsNullOrWhiteSpace(pair.Source.Supplier) && from.RetainedPlan?.SupplierName == pair.Source.Supplier &&
            (to.Supplier is > 0 ? !string.IsNullOrWhiteSpace(target.Supplier) && to.RetainedPlan?.SupplierName == target.Supplier &&
                pair.Source.Supplier != target.Supplier : preserveSuppliers && to.Supplier is null && target.Supplier.Length==0 &&
                to.RetainedPlan?.SupplierName is null);

        internal bool HasOwnedSupplierOnlyPair(int donorId,int recipientId)
        {
            // Legacy MakePreview offers a supplier alone when the displayed
            // purchase prices are equal. Keep both native FLOAT values intact.
            if(!HasOwnedPurchaseRatePair(donorId,recipientId) || !NeedsSupplierSwitch(donorId,recipientId) ||
                Rows[recipientId].PurchasePrice is not double target) return false;
            try { return Money.FromDouble(Rows[donorId].PurchasePrice!.Value)==Money.FromDouble(target); }
            catch(OverflowException) { return false; }
        }

        private static bool SamePlanDisplay(NativeRateRow native, RateRow shown)
        {
            if (shown.SupplierId!=native.Supplier ||
                native.RetainedPlan is { } plan && plan.ItemName!=shown.Name) return false;
            // Production purchase reads always supply this native witness.
            // Legacy preview deliberately rounds quantities/prices; verify
            // that projection while retaining the raw values for CAS.
            if (native.PurchaseQuantityNative is not { } qty) return true;
            try
            {
                return (qty.Value is null ? 0m : Money.FromDouble((double)qty.Value))==shown.Qty &&
                    (native.PurchasePrice is double price ? Money.FromDouble(price) : (decimal?)null)==shown.Rate(RateFields.PurchasePrice) &&
                    string.Equals(native.Formulas??"",shown.Formulas,StringComparison.Ordinal);
            }
            catch (Exception ex) when (ex is OverflowException or InvalidCastException) { return false; }
        }

        internal bool HasOwnedCustomerPriceFormulaPair(int donorId, int recipientId) =>
            Rows.TryGetValue(donorId,out var donor) && Rows.TryGetValue(recipientId,out var target) &&
            EligibleFormulaPair(donor,target,"price");

        private enum FormulaRate { Missing, Evaluated, Blocked }
        // A preview can visit one pair several times (filters, selections, manual matching).
        // Each nonempty immutable native map is verified only once per row/field.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(long,string),FormulaRate> formulaRates = new();
        private FormulaRate CheckFormula(NativeRateRow row, string field)
        {
            if (field is not ("purchase_price" or "price") || string.IsNullOrEmpty(row.Formulas)) return FormulaRate.Missing;
            return formulaRates.GetOrAdd((row.Id,field), static (key, original) =>
            {
                var native = original.Rows[key.Item1];
                try
                {
                    var value = SqlFormulaKeyEvidence.Read(SqlWriteValue.From(native.Formulas),key.Item2).Value;
                    if (value is null) return FormulaRate.Missing;
                    // Legacy copies the evaluated number and removes only the target key.
                    // SQL NULL, a JSON null key and a stale cached value remain distinct.
                    if (value is string json &&
                        JsonSerializer.Deserialize<string>(json) is { Length: > 0 and <= 41 } input &&
                        NumberText.FormulaText(input) is not null && NumberText.Parse(input) is decimal expected &&
                        native.Value(key.Item2) is double d && double.IsFinite(d) && d == (double)expected)
                        return FormulaRate.Evaluated;
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException or OverflowException) { }
                return FormulaRate.Blocked;
            },this);
        }
        private bool EligibleFormulaPair(NativeRateRow donor, NativeRateRow target, string field) =>
            CheckFormula(donor,field) != FormulaRate.Blocked && CheckFormula(target,field) != FormulaRate.Blocked;

        internal bool HasTargetRateFormula(int recipientId,int field) =>
            Rows.TryGetValue(recipientId,out var row) && row.Owner==Data.Target.Id &&
            CheckFormula(row,ColumnOfRate(field))==FormulaRate.Evaluated;

        internal sealed record RateSelection(int DonorId, int RecipientId,
            IReadOnlyList<(int Field, decimal Amount)>? Reviewed,string? ReviewedSupplier=null);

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
            Guid operation, Guid session, IReadOnlyDictionary<int, int>? manualChoice = null, bool preserveSuppliers = false)
        {
            if (selection.Any(s => s.Reviewed is null || s.Reviewed.Count==0 && s.ReviewedSupplier is null ||
                !HasOwnedPurchaseRatePair(s.DonorId, s.RecipientId)))
                throw new SqlWriteDependencyException("Закупочная цена требует проверенного плана без счёта, движения и акта, с проверяемыми формулами. При наличии фактической цены поставщик не меняется. Назначение поставщика требует чистого плана либо обычной пустой позиции и защищённой квитанции.");
            return PrepareRates(selection, [RateFields.PurchasePrice], null, replaceConfirmed, operation, session, manualChoice, preserveSuppliers);
        }

        private OwnedCommand PrepareRates(IReadOnlyList<RateSelection> selection, int[] fields, IReadOnlySet<int>? zeroConfirmed,
            bool replaceConfirmed, Guid operation, Guid session, IReadOnlyDictionary<int, int>? manualChoice, bool preserveSuppliers = false)
        {
            if (selection.Count is < 1 or > MaxReadRows || selection.Select(s => s.DonorId).Distinct().Count() != selection.Count ||
                selection.Select(s => s.RecipientId).Distinct().Count() != selection.Count ||
                selection.Any(s => !HasOwnedOrdinaryRatePair(s.DonorId, s.RecipientId)))
                throw new SqlWriteDependencyException("Перенос возможен только для разных обычных строк двух выбранных КП с подтверждёнными объектами.");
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
                allowZero: zeroConfirmed, includeSuppliers: !preserveSuppliers).ToDictionary(r => r.Source.Id);
            var changes = new List<SqlWriteChange>(selection.Count);
            var dependencies=new List<SqlWriteExpectation>();
            var fromFormula = false;
            var supplierSwitches=new List<SupplierSwitch>();
            foreach (var (donorId, recipientId, reviewed, reviewedSupplier) in selection)
            {
                var explicitlySelected = manualChoice is not null && manualChoice.TryGetValue(donorId, out var picked) && picked == recipientId;
                if (pairs.GetValueOrDefault(donorId) is not { Target.Id: var matched, HasChanges: true } pair ||
                    matched != recipientId || pair.Exact == explicitlySelected || pair.SupplierChange!=reviewedSupplier ||
                    reviewed is not null && !pair.Changes.SequenceEqual(reviewed))
                    throw new SqlWriteDependencyException("Не все выбранные строки совпали с предпросмотром. Перенос всего набора отклонён.");

                var donor = Rows[donorId];
                var recipient = Rows[recipientId];
                if (fields is [RateFields.PurchasePrice] && (!SamePlanDisplay(donor,pair.Source) || !SamePlanDisplay(recipient,pair.Target!)))
                    throw new SqlWriteDependencyException("Изменились закупочное наименование или поставщик. Повторите предпросмотр.");
                if(fields is [RateFields.PurchasePrice] && NeedsSupplierSwitch(donorId,recipientId) &&
                    !KeepsReviewedSupplier(pair, replaceConfirmed, preserveSuppliers))
                {
                    if(!SupplierTouchSlot || pair.SupplierChange is null ||
                        pair.Changes.Length==0 && !HasOwnedSupplierOnlyPair(donorId,recipientId) ||
                        donor.RetainedPlan?.SupplierName!=pair.SupplierChange || !(recipient.ProcurementId is >0 || recipient.CanCreatePurchase) ||
                        !string.Equals(recipient.RetainedPlan?.SupplierName??"",pair.Target!.Supplier,StringComparison.Ordinal))
                        throw new SqlWriteDependencyException("Назначение поставщика требует проверенной закупки и цены.");
                    supplierSwitches.Add(new(recipientId,donorId));
                    changes.Add(new(SupplierTarget(recipient),SqlWriteValue.From(recipient.Supplier),SqlWriteValue.From(donor.Supplier)));
                    if(pair.Changes.Length==0) dependencies.AddRange(SupplierOnlyPriceDependencies(recipient));
                }
                else if(pair.SupplierChange is not null)
                    throw new SqlWriteDependencyException("Поставщик не соответствует исходному снимку.");
                foreach (var (field, amount) in pair.Changes)
                {
                    var column = ColumnOfRate(field);
                    var previous = recipient.Value(column) as double?;
                    if (previous is double old &&
                            (!double.IsFinite(old) ||
                             (field == RateFields.Price && old == 0d ? zeroConfirmed?.Contains(donorId) != true : !replaceConfirmed)) ||
                        donor.Value(column) is not double rate || !double.IsFinite(rate) || Money.FromDouble(rate) != amount ||
                        field == RateFields.Price && rate <= 0d || field is (RateFields.WorkSell or RateFields.PurchasePrice) && rate < 0d ||
                        !EligibleFormulaPair(donor, recipient, column))
                        throw new SqlWriteDependencyException("В наборе есть неподтверждённое значение или формула. Ничего не перенесено.");
                    var clearFormula = CheckFormula(recipient,column)==FormulaRate.Evaluated;
                    fromFormula |= CheckFormula(donor,column)==FormulaRate.Evaluated || clearFormula;
                    // ReadDocument projects FLOAT prices with Money.FromDouble; the original
                    // transfer writes that reviewed number. Still retain the exact raw donor
                    // in the native witness, so a hidden-bit peer change refuses the whole set.
                    changes.Add(new(new(SqlWriteEntity.Position, recipientId, column), SqlWriteValue.From(previous), SqlWriteValue.From((double)amount)));
                    if (clearFormula)
                        changes.Add(new(new(SqlWriteEntity.Position, recipientId, "formula_"+column),
                            SqlFormulaKeyEvidence.Read(SqlWriteValue.From(recipient.Formulas),column), SqlWriteValue.From(null)));
                }
            }
            // Identity of the complete reviewed original, not only the values being replaced.
            var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { Data.Source, Data.Target, Manual = manualChoice?.OrderBy(m => m.Key), Protection = Data.ProtectedPrices.Order(), SourceObject, TargetObject,
                    SourceCompany, TargetCompany,
                    Native = Rows.Values.OrderBy(r => r.Id) }, new JsonSerializerOptions { IncludeFields = true })));
            var witness = new SqlWriteExpectation(new(SqlWriteEntity.Contract, Data.Target.Id, "rate_transfer_original"),
                SqlWriteValue.From(proof));
            dependencies.Add(witness);
            foreach(var switched in supplierSwitches)
                {
                    var target=SupplierTarget(Rows[switched.Position]);
                    dependencies.Add(new(new(target.Entity,target.Id,"transfer_supplier_donor"),SqlWriteValue.From(switched.Donor)));
                }
            var retained=fields is [RateFields.PurchasePrice] ? selection.SelectMany(s=>new[]{s.DonorId,s.RecipientId})
                .Distinct().Select(id=>Rows[id]).ToArray() : [];
            dependencies.AddRange(retained.Select(RetainedFactDependency).OfType<SqlWriteExpectation>());
            return new(this, new(operation, session, OwnedCommand.FixtureKind, changes, dependencies,
                atomicGroupId: operation, protocolEpoch: Epoch), history: false, fromFormula: fromFormula,
                retained:retained,supplierSwitches:supplierSwitches.ToArray());
        }
    }

    private static SqlWriteExpectation? RetainedFactDependency(NativeRateRow row) =>
        row is {ProcurementId:long plan,RetainedPlan:{FactPrice:double fact}}
            ? new(new(SqlWriteEntity.Procurement,plan,"cost_price"),SqlWriteValue.From(fact)) : null;

    // work_cost/work_sell are planning scalars, unlike the separate work_price
    // formula key. The receipt proof still preserves the entire formula map.
    private static bool MatchesUnchangedFormula(NativeRateRow row, string field, Dictionary<string,SqlWriteChange> changes) =>
        field is not ("price" or "purchase_price") || changes.ContainsKey("formula_"+field) ||
        SqlFormulaKeyEvidence.Read(SqlWriteValue.From(row.Formulas),field).Value is null;

    internal sealed partial class OwnedCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_kp_rate_transfer";
        private static readonly string[] NativeFields =
            ["work_cost", "work_sell", "purchase_price", "price", "formulas", "supplier_id", "updated_at", "updated_by"];
        private readonly OwnedOriginal original;
        private readonly IReadOnlyDictionary<long, Dictionary<string, SqlWriteChange>> positions;
        private readonly bool history, redo, fromFormula;
        private readonly NativeRateRow[] retained;
        private readonly bool purchase;
        private readonly SqlWriteScopePlan scopes;
        internal string FixtureNonce => original.Nonce;
        public string Kind => FixtureKind;
        internal int SourceId => original.Data.Source.Id;
        internal SqlWriteIntent Intent { get; }

        internal OwnedCommand(OwnedOriginal original, SqlWriteIntent intent, bool history, bool redo = false, bool fromFormula = false, NativeRateRow[]? retained = null,
            SupplierSwitch[]? supplierSwitches=null,SqlWriteGeneratedIds.RequestIdentity? priorSupplierTouch=null)
        {
            this.original = original;
            this.retained = retained ?? [];
            this.supplierSwitches=(supplierSwitches??[]).OrderBy(s=>s.Position).ToArray();
            this.priorSupplierTouch=priorSupplierTouch;
            var rates=intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Field!="material_supplier_creation").ToArray();
            var other=intent.Changes.Where(c=>c.Target.Entity!=SqlWriteEntity.Position || c.Target.Field=="material_supplier_creation").ToArray();
            purchase = rates.All(c => c.Target.Field is "purchase_price" or "formula_purchase_price");
            if (rates.Length == 0 && this.supplierSwitches.Length==0 ||
                rates.Any(c =>
                    !original.Rows.TryGetValue(c.Target.Id, out var row) || row.Owner != original.Data.Target.Id ||
                    purchase && (!row.CanKeepPurchase || RetainedFactDependency(row) is { } fact &&
                        (!this.retained.Contains(row) || !intent.Expectations.Contains(fact)))) ||
                this.retained.Any(r=>RetainedFactDependency(r) is { } fact && !intent.Expectations.Contains(fact)) ||
                !(purchase || rates.All(c => c.Target.Field is "price" or "formula_price") ||
                    rates.All(c => c.Target.Field is "work_cost" or "work_sell")) ||
                !ValidSupplierSwitches(original,intent,this.supplierSwitches,priorSupplierTouch,other,rates,history,redo))
                throw new SqlWriteDependencyException("Выберите для всего набора закупочную цену, цену клиента или расценки СМР.");
            supplierChanges=this.supplierSwitches.ToDictionary(s=>s.Position,s=>other.Single(c=>c.Target==SupplierTarget(original.Rows[s.Position])));
            supplierPositions=supplierChanges.ToDictionary(p=>p.Value.Target,p=>p.Key);
            var targets = rates.GroupBy(c => c.Target.Id).ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Target.Field));
            foreach(var pair in this.supplierSwitches) targets.TryAdd(pair.Position,new());
            positions=targets;
            if (positions.Values.Any(c=>FormulaChange(c) is { } formula &&
                (!c.ContainsKey(formula.Target.Field[8..]) ||
                 (history && !redo ? formula.Expected.Value is not null || formula.Desired.Value is null :
                     formula.Expected.Value is null || formula.Desired.Value is not null))))
                throw new SqlWriteDependencyException("Формула заменяется или восстанавливается только вместе со своей ценой.");
            // The six shared contract keys and the standard executor keys
            // also count. Do not silently split the user's selected batch.
            if (6 + intent.Changes.Count + positions.Values.Count(c => FormulaChange(c) is null && (c.ContainsKey("price") || c.ContainsKey("purchase_price"))) >
                SqlWriteScopeLocks.MaxDomainRequests)
                throw new SqlWriteDependencyException("Слишком много строк для одного переноса. Уменьшите выделение; ничего не записано.");
            this.history = history;
            this.redo = redo;
            this.fromFormula = fromFormula;
            Intent = intent;
            scopes = new(new[] { original.Data.Source.Id, original.Data.Target.Id }.SelectMany(id =>
                    new[] { SqlWriteScopeRole.Identity, SqlWriteScopeRole.State, SqlWriteScopeRole.Structure }.Select(role =>
                        new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Shared)))
                .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive)))
                .Concat(intent.Changes.Where(c => c.Target.Field is "price" or "purchase_price").Select(c => SqlPlainPositionRead.FieldScope(
                    new(SqlWriteEntity.Position, c.Target.Id, "formula_" + c.Target.Field), SqlWriteLockMode.Shared)))
                .Concat(positions.Where(p=>p.Value.Count==0).SelectMany(p=>SupplierOnlyPriceDependencies(original.Rows[p.Key])
                    .Select(d=>SqlPlainPositionRead.FieldScope(d.Target,SqlWriteLockMode.Shared))))
                .Concat(this.retained.SelectMany(KeepPlanScopes))
                .Concat(CreatedSwitches.Select(pair=>new SqlWriteScopeRequest(new(SqlWriteEntity.Position,pair.Position,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive))));
            _ = scopes.WithExecutorPrefix(intent.OperationId); // reject oversized atomics, never split a reviewed operation
        }

        private static IEnumerable<SqlWriteScopeRequest> KeepPlanScopes(NativeRateRow row)
        {
            // Fence absence as well as an existing plan. A concurrent first
            // assignment must not appear between formula/price validation and
            // the terminal snapshot of a price-only transfer.
            yield return new(new(SqlWriteEntity.Position,row.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared);
            if(row.ProcurementId is not long procurement) yield break;
            yield return new(new(SqlWriteEntity.Procurement,procurement,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared);
            yield return SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Procurement,procurement,"supplier_id"),SqlWriteLockMode.Shared);
            if(RetainedFactDependency(row) is { } fact) yield return SqlPlainPositionRead.FieldScope(fact.Target,SqlWriteLockMode.Shared);
            if (row.Supplier is long supplier) yield return new(new(SqlWriteEntity.Supplier,supplier,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared);
        }

        internal OwnedCommand CreateInverse(Guid operation, Guid session, SqlWriteExecutionResult result)
        {
            var inverse=SqlWriteUndoStep.FromConfirmed(session,Intent,result).CreateInverse(operation,Kind);
            if(supplierSwitches.Length>0) inverse=BindPriorSupplierProof(inverse,new(Intent));
            return new(original,inverse,history:true,redo:history&&!redo,fromFormula:fromFormula,retained:retained,
                supplierSwitches:supplierSwitches,priorSupplierTouch:supplierSwitches.Length==0?null:new SqlWriteGeneratedIds.RequestIdentity(Intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scopes; }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (!ReferenceEquals(intent, Intent))
                throw new InvalidOperationException("Требуется исходное подтверждение переноса.");
        }

        private OwnedOriginal ReadCurrent(SqlConnection conn, SqlTransaction tx) =>
            ReadOwned(conn, tx, original.Nonce, original.Epoch, original.Data.Source.Id,
                original.Data.Target.Id, original.Materials, default,
                original.ReviewedObjects ?? new ReviewedRateObjects(original.SourceObject,original.TargetObject), purchase);

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, FixtureNonce);
            SqlWriteProtocolAdmission.RequireEpoch(conn, tx, intent);
            // ApplyAndRecord proves indexed ranges and exact originals together before taking business locks.
        }

        internal void RequireCurrent(OwnedOriginal current,IReadOnlyDictionary<long,ProcurementTouch>? priorTouches=null)
        {
            // Undo owns the target postimage. A new copy from a different object or
            // from an evaluated formula must still prove the whole reviewed source.
            var recheckPreview = !history || redo && (fromFormula || retained.Length != 0 || original.SourceObject != original.TargetObject);
            if (current.SourceObject != original.SourceObject || current.TargetObject != original.TargetObject ||
                current.SourceCompany != original.SourceCompany || current.TargetCompany != original.TargetCompany ||
                supplierSwitches.Length>0 && (!current.SupplierTouchSlot || history && !HasCompleteTouches(priorTouches)) ||
                recheckPreview && (!current.Data.Equals(original.Data) || !SameNative(original.Rows, current.Rows)))
                throw new SqlWriteDependencyException("КП изменились после предпросмотра. Сначала сверьте перенос.");
            var currentTargets = current.Data.Target.Rows.Select(r => (long)r.Id).ToHashSet();
            foreach (var (position, changes) in positions)
                if (!currentTargets.Contains(position) || !current.Rows.TryGetValue(position, out var native) ||
                    !SameCoordinates(ExpectedSupplierOriginal(original.Rows[position],priorTouches?.GetValueOrDefault(position)), native) ||
                    (purchase || changes.ContainsKey("price")) && current.Data.ProtectedPrices.Contains(checked((int)position)) ||
                    purchase && !native.CanKeepPurchase ||
                    !MatchesRateOriginal(native,changes))
                    throw new SqlWriteDependencyException("Строка или цена изменились. Перенос всего набора отклонён.");
        }

        private bool MatchesSupplierOnlyPrice(NativeRateRow row)=>
            SupplierOnlyPriceDependencies(original.Rows[row.Id]).All(d=>d.Expected.MatchesNative(row.Value(d.Target.Field)));

        private bool MatchesRateOriginal(NativeRateRow row, Dictionary<string,SqlWriteChange> changes)
        {
            try { return changes.Count==0 ? MatchesSupplierOnlyPrice(row) :
                changes.Values.All(c=>MatchesUnchangedFormula(row,c.Target.Field,changes) &&
                c.Expected.MatchesNative(row.Value(c.Target.Field))); }
            catch (InvalidDataException) { return false; }
        }

        private static SqlWriteChange? FormulaChange(Dictionary<string,SqlWriteChange> changes) =>
            changes.GetValueOrDefault("formula_price") ?? changes.GetValueOrDefault("formula_purchase_price");

        // Shared logical-key patch preserves all unrelated formulas. Reinstall the exact
        // original raw map on Undo only when today's map is the unchanged own postimage.
        private SqlWriteValue NextFormulas(NativeRateRow row, SqlWriteChange formula)
        {
            var map=SqlWriteValue.From(row.Formulas);
            var field=formula.Target.Field[8..];
            var patched=SqlFormulaKeyEvidence.Patch(map,field,formula.Expected,formula.Desired);
            if (history && !redo)
            {
                var old=SqlWriteValue.From(original.Rows[row.Id].Formulas);
                if (map.Equals(SqlFormulaKeyEvidence.Patch(old,field,formula.Desired,formula.Expected))) return old;
            }
            return patched;
        }

        private static bool SameNative(IReadOnlyDictionary<long, NativeRateRow> before, IReadOnlyDictionary<long, NativeRateRow> after) =>
            before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var row) &&
                SameCoordinates(pair.Value, row) && SamePurchaseQuantity(pair.Value,row) && NativeFields.All(f => SqlWriteValue.From(pair.Value.Value(f)).MatchesNative(row.Value(f))));

        private static bool SamePurchaseQuantity(NativeRateRow a,NativeRateRow b) =>
            Equals(a.PurchaseQuantityNative,b.PurchaseQuantityNative);

        private static bool SameCoordinates(NativeRateRow a, NativeRateRow b) => a.Id == b.Id && a.Owner == b.Owner &&
            a.System == b.System && a.Parent == b.Parent && a.StageSource == b.StageSource &&
            a.ProcurementId == b.ProcurementId && a.PlannedPurchaseEligible == b.PlannedPurchaseEligible &&
            a.RetainedPlan == b.RetainedPlan && (a.RetainedPlan is null ||
                a.Supplier == b.Supplier && a.UpdatedAt == b.UpdatedAt && a.UpdatedBy == b.UpdatedBy &&
                SqlWriteValue.From(a.RetainedPlan.FactPrice).MatchesNative(b.RetainedPlan!.FactPrice));

        // Only the executor's explicit terminal-proof branch may write this command.
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Перенос расценок требует записи журнала и проверки перед COMMIT.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            RequireOwnedRateIndexedRanges(conn, tx, default, purchase);
            var current = ReadCurrent(conn, tx);
            var priorTouches=priorSupplierTouch is { } historyProof?ReadSupplierTouches(conn,tx,historyProof,default):null;
            RequireCurrent(current,priorTouches);
            RequireCreationRoots(conn,tx,default,history&&!redo?priorTouches:null);
            UpdateRates(conn, tx,current);
            var touches=supplierSwitches.Length==0?null:UpdateSuppliers(conn,tx,priorTouches);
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
            RequireCreationRoots(conn,tx,default,history&&!redo?null:touches);
            var applied = RequireResult(current, ReadCurrent(conn, tx),touches);
            var receipt = new SqlWriteReceipt(intent, applied) { GeneratedIdentity=touches is null?null:EncodeSupplierTouches(touches) };
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            RequireCreationRoots(conn,tx,default,history&&!redo?null:touches);
            _ = RequireResult(current, ReadCurrent(conn, tx),touches);
            return receipt;
        }

        internal SqlWriteAppliedChange[] RequireResult(OwnedOriginal before, OwnedOriginal after,IReadOnlyDictionary<long,ProcurementTouch>? touches=null)
        {
            if(supplierSwitches.Length>0 && !HasCompleteTouches(touches))
                throw new SqlWriteDependencyException("Нет полного подтверждения закупок.");
            if(history&&!redo)
                foreach(var created in CreatedSwitches)
                {
                    var oldPlan=before.Rows[created.Position];
                    var deleted=touches![created.Position];
                    if(deleted.Id!=oldPlan.ProcurementId || deleted.At!=oldPlan.UpdatedAt || deleted.By!=oldPlan.UpdatedBy)
                        throw new SqlWriteDependencyException("Не подтверждён точный ID и отметка удалённой закупки.");
                }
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
                var formula = changes is null ? null : FormulaChange(changes);
                var expected=ExpectedSupplierResult(old,touches?.GetValueOrDefault(id));
                if (!after.Rows.TryGetValue(id, out var row) || !SameCoordinates(expected, row) || !SamePurchaseQuantity(old,row) ||
                    NativeFields.Any(field => !(changes?.TryGetValue(field, out var change) == true
                        ? change.Desired : field=="formulas" && formula is not null ? NextFormulas(old,formula)
                        : SqlWriteValue.From(expected.Value(field))).MatchesNative(row.Value(field))))
                    throw new SqlWriteDependencyException("Проверка результата переноса не пройдена: изменилось другое значение.");
            }
            return Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,
                SqlWriteValue.From(before.Rows[ReceiptPosition(c.Target)].Value(c.Target.Field)),
                SqlWriteValue.From(after.Rows[ReceiptPosition(c.Target)].Value(c.Target.Field)))).ToArray();
        }

        private void UpdateRates(SqlConnection conn, SqlTransaction tx,OwnedOriginal current)
        {
            var changed=positions.Where(pair=>pair.Value.Count>0).ToArray();
            if(changed.Length==0) return; // Supplier-only receipt: do not touch prices, formulas or position triggers.
            if (changed.Length > 1)
            {
                UpdateRateBatch(conn, tx,current,changed);
                return;
            }
            var (position, changes) = changed.Single();
            // The one-row command keeps its existing direct write path.
            var formula=FormulaChange(changes);
            var rates=changes.Values.Where(c=>c!=formula).ToArray();
            var assignments = string.Join(",", rates.Select(c => $"{c.Target.Field}=@{c.Target.Field}")) +
                (formula is null ? "" : ",formulas=@formulas");
            using var cmd = new SqlCommand($"""
                UPDATE p WITH (ROWLOCK) SET {assignments} FROM dbo.positions p
                JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                WHERE p.id=@position AND sy.contract_id=@contract;
                IF @@ROWCOUNT<>1 THROW 51007,N'Строка переноса больше не принадлежит КП',1;
                """, conn, tx);
            foreach (var change in rates)
                cmd.Parameters.Add("@" + change.Target.Field, SqlDbType.Float).Value = change.Desired.Value ?? DBNull.Value;
            if (formula is not null)
                cmd.Parameters.Add("@formulas",SqlDbType.NVarChar,-1).Value=NextFormulas(current.Rows[position],formula).Value ?? DBNull.Value;
            cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Data.Target.Id;
            cmd.ExecuteNonQuery();
        }
    }
}
