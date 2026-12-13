using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// One or up to 32 explicitly atomic purchase prices with exact raw formula maps.
/// No automatic rebase, no legacy fallback, no document-wide snapshot.
/// The signed exception is limited to the admitted plain-KP scope.
/// </summary>
public sealed class SqlPurchasePriceWriteCommand : ISqlWriteAdapter
{
    public const string CommandKind = "position_purchase_price";
    public const string HistoryKind = "position_purchase_price_history";
    public const int MaxPositions = SqlNoteWriteBatchAdapter.MaxPositions;
    public string Kind => Intent.Kind;
    public SqlWriteIntent Intent { get; }
    public IReadOnlyList<SqlPurchasePriceOriginal> Originals { get; }
    public SqlPurchasePriceOriginal Original => Originals.Single();
    private readonly SqlWriteScopePlan scope;
    private readonly string[] details;

    private SqlPurchasePriceWriteCommand(SqlPurchasePriceOriginal[] originals, SqlWriteIntent intent)
    {
        Originals = Array.AsReadOnly(originals);
        Intent = intent;
        scope = new(originals.SelectMany(o => SqlPlainPositionRead.IdentityScopes(o.Identity))
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        details = new string[originals.Length];
        static string Display(SqlWriteValue value) => value.Value is null ? "" :
            Convert.ToDecimal(value.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        for (var index = 0; index < originals.Length; index++)
        {
            var original = originals[index];
            var (price, _) = GetChanges(intent, index, original);
            details[index] = $"{original.Identity.ContractName} / {original.Identity.SystemName} / {original.Identity.Name.Value}: purchase_price: «{Display(price.Expected)}» → «{Display(price.Desired)}»";
        }
    }

    public static SqlPurchasePriceWriteCommand Create(SqlPurchasePriceOriginal original, Guid operationId, Guid clientSessionId, string input)
    {
        ArgumentNullException.ThrowIfNull(original);
        return CreateCore([original], operationId, clientSessionId,
            new Dictionary<long, string> { [original.PositionId] = input }, null);
    }

    public static SqlPurchasePriceWriteCommand CreateGroup(IEnumerable<SqlPurchasePriceOriginal> originals,
        Guid operationId, Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        return CreateCore(originals.Take(MaxPositions + 1).ToArray(), operationId, clientSessionId, inputs, atomicGroupId);
    }

    private static SqlPurchasePriceWriteCommand CreateCore(SqlPurchasePriceOriginal[] originals, Guid operationId,
        Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, Guid? atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (originals.Length is < 1 or > MaxPositions || originals.Any(o => o is null || o.Field != SqlPositionNumericField.PurchasePrice) ||
            originals.Select(o => o.PositionId).Distinct().Count() != originals.Length ||
            originals.Select(o => o.ProtocolEpoch).Distinct().Count() != 1 ||
            inputs.Count != originals.Length || originals.Any(o => !inputs.ContainsKey(o.PositionId)))
            throw new ArgumentException("One to 32 distinct originals in one epoch with exact matching inputs required.");
        Array.Sort(originals, (a, b) => a.PositionId.CompareTo(b.PositionId));
        var changes = new SqlWriteChange[originals.Length * 2];
        for (var index = 0; index < originals.Length; index++)
        {
            var o = originals[index];
            var desired = SqlServerDatabase.PrepareScopedPurchasePrice(o.Price, o.Formulas, inputs[o.PositionId]);
            changes[index * 2] = new(o.Target("formulas"), o.Formulas, desired.Formulas);
            changes[index * 2 + 1] = new(o.Target("purchase_price"), o.Price, desired.Price);
        }
        var intent = new SqlWriteIntent(operationId, clientSessionId, CommandKind, changes,
            originals.SelectMany(o => o.Identity.Dependencies(requireUnsigned: false)), atomicGroupId, originals[0].ProtocolEpoch);
        return new(originals, intent);
    }

    // Intent order is canonical: position ID, then formulas before purchase_price.
    internal static (SqlWriteChange Price, SqlWriteChange Formulas) GetChanges(SqlWriteIntent intent, int index, SqlPurchasePriceOriginal original)
    {
        var formulas = intent.Changes[index * 2];
        var price = intent.Changes[index * 2 + 1];
        if (formulas.Target != original.Target("formulas") || price.Target != original.Target("purchase_price"))
            throw new InvalidOperationException("Purchase price group target order mismatch.");
        return (price, formulas);
    }

    public SqlPurchasePriceOriginal AdvanceConfirmed(SqlWriteExecutionResult result) => AdvanceConfirmedMany(result).Single();

    public IReadOnlyList<SqlPurchasePriceOriginal> AdvanceConfirmedMany(SqlWriteExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.State != SqlWriteExecutionState.ConfirmedApplied || result.Receipt is not { } receipt ||
            receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint || receipt.Changes.Count != Originals.Count * 2)
            throw new InvalidOperationException("Only this exact confirmed price receipt can advance its originals.");
        var advanced = new SqlPurchasePriceOriginal[Originals.Count];
        for (var index = 0; index < Originals.Count; index++)
        {
            var original = Originals[index];
            var formulas = receipt.Changes[index * 2];
            var price = receipt.Changes[index * 2 + 1];
            if (price.Target != original.Target("purchase_price") || formulas.Target != original.Target("formulas") ||
                !price.Before.Equals(original.Price) || !formulas.Before.Equals(original.Formulas))
                throw new InvalidOperationException("Price receipt original mismatch.");
            advanced[index] = original.WithConfirmedValues(price.After, formulas.After);
        }
        return Array.AsReadOnly(advanced);
    }

    public SqlPurchasePriceWriteCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result);
        var advanced = AdvanceConfirmedMany(result);
        return new(advanced.ToArray(), step.CreateInverse(operationId, HistoryKind));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (!ReferenceEquals(Intent, intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Only this exact prepared price command may be dispatched.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return scope;
    }

    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current = SqlPurchasePriceOriginal.ReadCurrentMany(connection, transaction, Originals);
        // Check every dependency before classifying a single numeric conflict.
        for (var index = 0; index < Originals.Count; index++)
        {
            var before = Originals[index];
            var now = current[index];
            if (!SqlPlainPositionRead.SameIdentity(before.Identity, now.Identity))
                throw new SqlWriteDependencyException("Price identity, ownership or protocol changed.");
            if (!now.Formulas.Equals(before.Formulas))
                throw new SqlWriteDependencyException("Formula map changed after the displayed original.");
        }
        var firstConflict = -1;
        var count = 0;
        for (var index = 0; index < Originals.Count; index++)
        {
            if (current[index].Price.Equals(Originals[index].Price)) continue;
            if (firstConflict < 0) firstConflict = index;
            count++;
        }
        if (firstConflict >= 0)
        {
            var (change, _) = GetChanges(Intent, firstConflict, Originals[firstConflict]);
            throw new SqlWriteConflictException(new(change.Target, change.Expected,
                current[firstConflict].Price, change.Desired, Isolated: count == 1));
        }
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return SqlPurchasePriceWriteSql.Apply(connection, transaction, Intent, Originals, details);
    }
}
