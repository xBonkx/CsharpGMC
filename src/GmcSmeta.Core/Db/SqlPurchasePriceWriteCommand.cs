using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// First numeric candidate: one purchase price and its exact raw formula map.
/// No automatic rebase, no legacy fallback, no document-wide snapshot.
/// The signed exception is limited to the admitted plain-KP scope.
/// </summary>
public sealed class SqlPurchasePriceWriteCommand : ISqlWriteAdapter
{
    public const string CommandKind = "position_purchase_price";
    public const string HistoryKind = "position_purchase_price_history";
    public string Kind => Intent.Kind;
    public SqlWriteIntent Intent { get; }
    public SqlPurchasePriceOriginal Original { get; }
    private readonly SqlWriteScopePlan scope;
    private readonly string details;

    private SqlPurchasePriceWriteCommand(SqlPurchasePriceOriginal original, SqlWriteIntent intent)
    {
        Original = original;
        Intent = intent;
        scope = new(SqlPlainPositionRead.IdentityScopes(original.Identity)
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        var price = intent.Changes.Single(c => c.Target == original.Target("purchase_price"));
        static string Display(SqlWriteValue value) => value.Value is null ? "" :
            Convert.ToDecimal(value.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        details = $"{original.Identity.ContractName} / {original.Identity.SystemName} / {original.Identity.Name.Value}: purchase_price: «{Display(price.Expected)}» → «{Display(price.Desired)}»";
    }

    public static SqlPurchasePriceWriteCommand Create(SqlPurchasePriceOriginal original, Guid operationId, Guid clientSessionId, string input)
    {
        ArgumentNullException.ThrowIfNull(original);
        var desired = SqlServerDatabase.PrepareScopedPurchasePrice(original.Price, original.Formulas, input);
        var intent = new SqlWriteIntent(operationId, clientSessionId, CommandKind,
            [new(original.Target("purchase_price"), original.Price, desired.Price),
             new(original.Target("formulas"), original.Formulas, desired.Formulas)],
            original.Identity.Dependencies(requireUnsigned: false), protocolEpoch: original.ProtocolEpoch);
        return new(original, intent);
    }

    public SqlPurchasePriceOriginal AdvanceConfirmed(SqlWriteExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.State != SqlWriteExecutionState.ConfirmedApplied || result.Receipt is not { } receipt ||
            receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint || receipt.Changes.Count != 2)
            throw new InvalidOperationException("Only this exact confirmed price receipt can advance its original.");
        var price = receipt.Changes.Single(c => c.Target == Original.Target("purchase_price"));
        var formulas = receipt.Changes.Single(c => c.Target == Original.Target("formulas"));
        if (!price.Before.Equals(Original.Price) || !formulas.Before.Equals(Original.Formulas))
            throw new InvalidOperationException("Price receipt original mismatch.");
        return Original.WithConfirmedValues(price.After, formulas.After);
    }

    public SqlPurchasePriceWriteCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result);
        var advanced = AdvanceConfirmed(result);
        return new(advanced, step.CreateInverse(operationId, HistoryKind));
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
        var current = SqlPurchasePriceOriginal.ReadCurrent(connection, transaction, Original);
        if (!SqlPlainPositionRead.SameIdentity(Original.Identity, current.Identity))
            throw new SqlWriteDependencyException("Price identity, ownership or protocol changed.");
        // Whole raw JSON is currently an exact atomic field. A changed map is a
        // dependency conflict even if the purchase-price key itself is unchanged.
        if (!current.Formulas.Equals(Original.Formulas))
            throw new SqlWriteDependencyException("Formula map changed after the displayed original.");
        if (!current.Price.Equals(Original.Price))
        {
            var change = Intent.Changes.Single(c => c.Target == Original.Target("purchase_price"));
            throw new SqlWriteConflictException(new(change.Target, change.Expected, current.Price, change.Desired, Isolated: true));
        }
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return SqlPurchasePriceWriteSql.Apply(connection, transaction, Intent, Original, details);
    }
}
