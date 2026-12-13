using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Per-key candidate for purchase price. Unlike the earlier raw-map command,
/// the immutable intent and receipt do not own any foreign formula keys.
/// Same physical formulas lock and SQL CAS as the earlier adapter; no new writer queue.
/// </summary>
public sealed class SqlPurchasePriceKeyCommand : ISqlWriteAdapter
{
    public const string CommandKind = "position_purchase_price_key";
    public const string HistoryKind = "position_purchase_price_key_history";
    public string Kind => Intent.Kind;
    public SqlWriteIntent Intent { get; }
    private sealed record Basis(SqlNoteWriteBaseline Identity, SqlWriteValue Price, SqlWriteValue Formula);
    private readonly Basis[] originals;
    private readonly SqlWriteScopePlan scope;
    private readonly string[] details;

    private SqlPurchasePriceKeyCommand(Basis[] originals, SqlWriteIntent intent)
    {
        this.originals = originals;
        Intent = intent;
        // The entire physical JSON column still serializes its short read/patch/write.
        // This is a physical lock, NOT an expected whole-map value in the intent.
        scope = new(originals.SelectMany(o => SqlPlainPositionRead.IdentityScopes(o.Identity))
            .Concat(originals.Select(o => SqlPlainPositionRead.FieldScope(
                Target(o, "formulas"), SqlWriteLockMode.Exclusive)))
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        details = new string[originals.Length];
        for (var i = 0; i < originals.Length; i++)
        {
            var o = originals[i];
            var (_, price) = Changes(i);
            static string Display(SqlWriteValue v) => v.Value is null ? "" :
                Convert.ToDecimal(v.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            details[i] = $"{o.Identity.ContractName} / {o.Identity.SystemName} / {o.Identity.Name.Value}: purchase_price: «{Display(price.Expected)}» → «{Display(price.Desired)}»";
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

    private static SqlPurchasePriceKeyCommand CreateCore(SqlPurchasePriceOriginal[] rows,
        Guid operationId, Guid session, IReadOnlyDictionary<long, string> inputs, Guid? group)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (rows.Length is < 1 or > SqlPurchasePriceWriteCommand.MaxPositions || rows.Any(o => o is null) ||
            rows.Select(o => o.PositionId).Distinct().Count() != rows.Length ||
            rows.Select(o => o.ProtocolEpoch).Distinct().Count() != 1 ||
            inputs.Count != rows.Length || rows.Any(o => !inputs.ContainsKey(o.PositionId)))
            throw new ArgumentException("Exact bounded group of distinct displayed originals required.");
        Array.Sort(rows, (a, b) => a.PositionId.CompareTo(b.PositionId));
        var originals = new Basis[rows.Length];
        var changes = new SqlWriteChange[rows.Length * 2];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var formula = SqlFormulaKeyEvidence.Read(row.Formulas, "purchase_price");
            var original = originals[i] = new(row.Identity, row.Price, formula);
            var input = inputs[row.PositionId];
            ArgumentNullException.ThrowIfNull(input);
            var error = SqlServerDatabase.ValidateCellInput("purchase_price", input, out _, out _, out var value);
            if (error is not null) throw new ArgumentException(error, nameof(inputs));
            var desiredFormula = SqlFormulaKeyEvidence.FromInput("purchase_price", input);
            var oldNumber = row.Price.Value is null ? (decimal?)null : Convert.ToDecimal(row.Price.Value, CultureInfo.InvariantCulture);
            var desiredPrice = oldNumber == value && formula.Equals(desiredFormula) ? row.Price :
                SqlWriteValue.From(value is null ? null : (object)(double)value.Value);
            changes[i * 2] = new(Target(original, SqlFormulaKeyEvidence.PurchaseTarget), formula, desiredFormula);
            changes[i * 2 + 1] = new(Target(original, "purchase_price"), row.Price, desiredPrice);
        }
        var intent = new SqlWriteIntent(operationId, session, CommandKind, changes,
            originals.SelectMany(o => o.Identity.Dependencies(requireUnsigned: false)), group, rows[0].ProtocolEpoch);
        return new(originals, intent);
    }

    private (SqlWriteChange Formula, SqlWriteChange Price) Changes(int index)
    {
        var formula = Intent.Changes[index * 2];
        var price = Intent.Changes[index * 2 + 1];
        if (formula.Target != Target(originals[index], SqlFormulaKeyEvidence.PurchaseTarget) ||
            price.Target != Target(originals[index], "purchase_price"))
            throw new InvalidOperationException("Logical price target order mismatch.");
        return (formula, price);
    }

    public SqlPurchasePriceKeyCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result);
        var advanced = new Basis[originals.Length];
        // The inverse needs only our exact confirmed logical values, not the
        // latest whole map. Never synthesize a raw-map UI baseline from the ACK.
        for (var i = 0; i < advanced.Length; i++)
        {
            var (formula, price) = Changes(i);
            var f = result.Receipt!.Changes[i * 2];
            var p = result.Receipt.Changes[i * 2 + 1];
            if (f.Target != formula.Target || p.Target != price.Target ||
                !f.Before.Equals(formula.Expected) || !p.Before.Equals(price.Expected) ||
                !f.After.Equals(formula.Desired) || !p.After.Equals(price.Desired))
                throw new InvalidOperationException("Logical price receipt mismatch.");
            advanced[i] = new(originals[i].Identity, p.After, f.After);
        }
        return new(advanced, step.CreateInverse(operationId, HistoryKind));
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
        var current = SqlPurchasePriceOriginal.ReadCurrentTargets(connection, transaction,
            originals.Select(o => (o.Identity.ContractId, o.Identity.PositionId)).ToArray());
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
            var (formula, price) = Changes(i);
            var actualFormula = SqlFormulaKeyEvidence.Read(now.Formulas, "purchase_price");
            void Check(SqlWriteChange change, SqlWriteValue actual)
            {
                if (change.Expected.Equals(actual)) return;
                firstConflict ??= new(change.Target, change.Expected, actual, change.Desired, Isolated: false);
                conflicts++;
            }
            Check(formula, actualFormula);
            Check(price, now.Price);
            if (conflicts != 0) continue;
            var patched = SqlFormulaKeyEvidence.Patch(now.Formulas, "purchase_price", actualFormula, formula.Desired);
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
