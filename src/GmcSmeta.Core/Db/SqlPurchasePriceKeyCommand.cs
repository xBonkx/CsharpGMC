using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Shared candidate for plain numeric and internal planning fields. Historical class
/// name and purchase-price kind retained for compatibility. Unlike the raw-map command,
/// the immutable intent and receipt do not own any foreign formula keys.
/// Same physical formulas lock and SQL CAS as the earlier adapter; no new writer queue.
/// </summary>
public sealed class SqlPurchasePriceKeyCommand : ISqlWriteAdapter
{
    public const string CommandKind = "position_purchase_price_key";
    public const string HistoryKind = "position_purchase_price_key_history";
    public string Kind => Intent.Kind;
    public SqlWriteIntent Intent { get; }
    public SqlPositionNumericField Field { get; }
    public const string MarkupKind = "position_work_sell_markup";
    public const string MarkupHistoryKind = "position_work_sell_markup_history";
    private sealed record Basis(SqlNoteWriteBaseline Identity, SqlWriteValue Price, SqlWriteValue Formula, SqlWriteValue? MarkupCost);
    private readonly Basis[] originals;
    private readonly SqlWriteScopePlan scope;
    private readonly string[] details;
    private readonly SqlCostGroupOriginal? displayGroup;
    private readonly bool markup;

    private SqlPurchasePriceKeyCommand(Basis[] originals, SqlWriteIntent intent, SqlPositionNumericField field,
        SqlCostGroupOriginal? displayGroup = null)
    {
        this.displayGroup = displayGroup;
        markup = originals[0].MarkupCost is not null;
        Field = field;
        this.originals = originals;
        Intent = intent;
        // The entire physical JSON column still serializes its short read/patch/write.
        // This is a physical lock, NOT an expected whole-map value in the intent.
        scope = new(originals.SelectMany(o => SqlPlainPositionRead.IdentityScopes(o.Identity))
            .Concat(SqlPositionNumericPolicy.HasFormula(field) ? originals.Select(o => SqlPlainPositionRead.FieldScope(
                Target(o, "formulas"), SqlWriteLockMode.Exclusive)) : [])
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        details = new string[originals.Length];
        for (var i = 0; i < originals.Length; i++)
        {
            var o = originals[i];
            var (_, price) = Changes(i);
            static string Display(SqlWriteValue v) => v.Value is null ? "" :
                Convert.ToDecimal(v.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            details[i] = $"{o.Identity.ContractName} / {o.Identity.SystemName} / {o.Identity.Name.Value}: {SqlPositionNumericPolicy.Column(Field)}: «{Display(price.Expected)}» → «{Display(price.Desired)}»";
        }
    }

    private static SqlWriteTarget Target(Basis original, string field) =>
        new(SqlWriteEntity.Position, original.Identity.PositionId, field);

    public static SqlPurchasePriceKeyCommand Create(SqlPurchasePriceOriginal original,
        Guid operationId, Guid clientSessionId, string input)
    {
        ArgumentNullException.ThrowIfNull(original);
        return CreateCore([original], operationId, clientSessionId,
            new Dictionary<long, string> { [original.PositionId] = input }, null);
    }

    public static SqlPurchasePriceKeyCommand CreateGroup(IEnumerable<SqlPurchasePriceOriginal> originals,
        Guid operationId, Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        return CreateCore(originals.Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).ToArray(),
            operationId, clientSessionId, inputs, atomicGroupId);
    }

    /// <summary>Full unfiltered group captured with originals in the same Snapshot.
    /// No implicit split and no silent expansion of a stale selection.</summary>
    public static SqlPurchasePriceKeyCommand CreateDisplayGroup(SqlCostGroupOriginal displayGroup,
        IEnumerable<SqlPurchasePriceOriginal> originals, Guid operationId, Guid clientSessionId,
        IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(displayGroup);
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        return CreateCore(originals.Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).ToArray(),
            operationId, clientSessionId, inputs, atomicGroupId, displayGroup);
    }

    /// <summary>Markup uses a frozen cost/sell pair and exact fixed selection;
    /// pass a full captured group when the selection came from a group row.</summary>
    public static SqlPurchasePriceKeyCommand CreateMarkup(IEnumerable<SqlPurchasePriceOriginal> originals,
        Guid operationId, Guid clientSessionId, decimal percent, Guid atomicGroupId,
        SqlCostGroupOriginal? displayGroup = null)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        SqlPositionNumericPolicy.RequireMarkupPercent(percent);
        return CreateCore(originals.Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).ToArray(),
            operationId, clientSessionId, null, atomicGroupId, displayGroup, percent);
    }

    private static SqlPurchasePriceKeyCommand CreateCore(SqlPurchasePriceOriginal[] rows,
        Guid operationId, Guid session, IReadOnlyDictionary<long, string>? inputs, Guid? group,
        SqlCostGroupOriginal? displayGroup = null, decimal? markupPercent = null)
    {
        if (markupPercent is null) ArgumentNullException.ThrowIfNull(inputs);
        if (rows.Length is < 1 or > SqlPurchasePriceWriteCommand.MaxPositions || rows.Any(o => o is null) ||
            rows.Select(o => o.PositionId).Distinct().Count() != rows.Length ||
            rows.Select(o => o.ProtocolEpoch).Distinct().Count() != 1 ||
            rows.Select(o => o.Field).Distinct().Count() != 1 ||
            (markupPercent is null
                ? inputs!.Count != rows.Length || rows.Any(o => !inputs.ContainsKey(o.PositionId))
                : rows.Any(o => o.Field != SqlPositionNumericField.WorkSell || o.MarkupCost is null)))
            throw new ArgumentException("Exact bounded group of distinct displayed originals required.");
        displayGroup?.RequireTargets(rows);
        Array.Sort(rows, (a, b) => a.PositionId.CompareTo(b.PositionId));
        var field = rows[0].Field;
        var column = SqlPositionNumericPolicy.Column(field);
        var originals = new Basis[rows.Length];
        var hasFormula = SqlPositionNumericPolicy.HasFormula(field);
        var stride = hasFormula ? 2 : 1;
        var changes = new SqlWriteChange[rows.Length * stride];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var formula = row.FormulaEvidence;
            var original = originals[i] = new(row.Identity, row.Price, formula, markupPercent is null ? null : row.MarkupCost);
            var desired = markupPercent is decimal percent
                ? (Value: SqlPositionNumericPolicy.PrepareMarkup(row.Price, row.MarkupCost!, percent), Formula: formula)
                : SqlPositionNumericPolicy.Prepare(field, row.Price, formula, inputs![row.PositionId]);
            if (hasFormula)
                changes[i * stride] = new(Target(original, SqlPositionNumericPolicy.FormulaTarget(field)), formula, desired.Formula);
            changes[i * stride + stride - 1] = new(Target(original, column), row.Price, desired.Value);
        }
        var dependencies = originals.SelectMany(o => SqlPositionNumericPolicy.Dependencies(o.Identity, field));
        if (displayGroup is not null) dependencies = dependencies.Append(displayGroup.Evidence);
        if (markupPercent is not null)
            dependencies = dependencies.Concat(originals.Select(o => new SqlWriteExpectation(Target(o, "work_cost"), o.MarkupCost!)));
        var intent = new SqlWriteIntent(operationId, session, markupPercent is null ? SqlPositionNumericPolicy.Kind(field) : MarkupKind, changes,
            dependencies, group, rows[0].ProtocolEpoch);
        return new(originals, intent, field, displayGroup);
    }

    private (SqlWriteChange? Formula, SqlWriteChange Price) Changes(int index)
    {
        var hasFormula = SqlPositionNumericPolicy.HasFormula(Field);
        var formula = hasFormula ? Intent.Changes[index * 2] : null;
        var price = Intent.Changes[hasFormula ? index * 2 + 1 : index];
        if (formula is not null && formula.Target != Target(originals[index], SqlPositionNumericPolicy.FormulaTarget(Field)) ||
            price.Target != Target(originals[index], SqlPositionNumericPolicy.Column(Field)))
            throw new InvalidOperationException("Logical price target order mismatch.");
        return (formula, price);
    }

    public SqlPurchasePriceKeyCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
        => CreateInverse(ownerSession, result, operationId, allowUnchanged: false);

    internal SqlPurchasePriceKeyCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId, bool allowUnchanged)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result, allowUnchanged);
        var advanced = new Basis[originals.Length];
        // The inverse needs only our exact confirmed logical values, not the
        // latest whole map. Never synthesize a raw-map UI baseline from the ACK.
        for (var i = 0; i < advanced.Length; i++)
        {
            var (formula, price) = Changes(i);
            var f = formula is null ? null : result.Receipt!.Changes[i * 2];
            var p = result.Receipt!.Changes[formula is null ? i : i * 2 + 1];
            if (formula is not null && (f!.Target != formula.Target ||
                !f.Before.Equals(formula.Expected) || !f.After.Equals(formula.Desired)) ||
                p.Target != price.Target || !p.Before.Equals(price.Expected) || !p.After.Equals(price.Desired))
                throw new InvalidOperationException("Logical numeric receipt mismatch.");
            advanced[i] = new(originals[i].Identity, p.After, f?.After ?? SqlWriteValue.From(null), originals[i].MarkupCost);
        }
        return new(advanced, step.CreateInverse(operationId, markup ? MarkupHistoryKind : SqlPositionNumericPolicy.Kind(Field, history: true)), Field, displayGroup);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (!ReferenceEquals(intent, Intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact logical purchase price intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return scope;
    }

    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        // Apply performs domain validation and patch construction together in one
        // current read under the already acquired physical scopes. No cached mutable
        // transaction state and no duplicate provider read.
        RequireIntent(intent);
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // All group-changing writers must acquire exclusive contract Membership;
        // the shared scope is already present in IdentityScopes for every target.
        displayGroup?.RequireCurrent(connection, transaction);
        var current = SqlPurchasePriceOriginal.ReadCurrentTargets(connection, transaction,
            originals.Select(o => (o.Identity.ContractId, o.Identity.PositionId)).ToArray(), Field, includeMarkupCost: markup);
        var column = SqlPositionNumericPolicy.Column(Field);
        var edits = new SqlPurchasePricePhysicalEdit[originals.Length];
        long physicalBytes = 0;
        SqlWriteConflict? firstConflict = null;
        var conflicts = 0;
        for (var i = 0; i < originals.Length; i++)
        {
            var old = originals[i];
            var now = current[i];
            if (!SqlPlainPositionRead.SameIdentity(old.Identity, now.Identity))
                throw new SqlWriteDependencyException("Price identity, ownership or protocol changed.");
            if (markup && !old.MarkupCost!.Equals(now.MarkupCost))
                throw new SqlWriteDependencyException("Displayed work cost changed; recalculate markup before saving.");
            var (formula, price) = Changes(i);
            var actualFormula = now.FormulaEvidence;
            void Check(SqlWriteChange change, SqlWriteValue actual)
            {
                if (change.Expected.Equals(actual)) return;
                firstConflict ??= new(change.Target, change.Expected, actual, change.Desired, Isolated: false);
                conflicts++;
            }
            if (formula is not null) Check(formula, actualFormula);
            Check(price, now.Price);
            if (conflicts != 0) continue;
            var patched = formula is null ? now.Formulas :
                SqlFormulaKeyEvidence.Patch(now.Formulas, column, actualFormula, formula.Desired);
            physicalBytes += 2L * (((string?)now.Formulas.Value)?.Length ?? 0);
            physicalBytes += 2L * (((string?)patched.Value)?.Length ?? 0);
            if (physicalBytes > SqlWriteBinaryCodec.MaxPayloadBytes)
                throw new SqlWriteDependencyException("Physical formula-map write budget exceeded.");
            edits[i] = new(now, price, new(now.Target("formulas"), now.Formulas, patched), details[i]);
        }
        if (firstConflict is not null)
            throw new SqlWriteConflictException(firstConflict with { Isolated = conflicts == 1 });
        return SqlPurchasePriceWriteSql.ApplyPhysical(connection, transaction, Intent, edits, logicalKey: true);
    }
}
