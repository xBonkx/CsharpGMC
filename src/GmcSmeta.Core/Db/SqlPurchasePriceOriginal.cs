using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Frozen, narrow schema28 plain-KP purchase-price original. The shared formulas
/// column is deliberately treated as one exact dependency until per-key merge
/// has been proved. A note or another row is not part of this original.
/// </summary>
public sealed class SqlPurchasePriceOriginal
{
    internal SqlNoteWriteBaseline Identity { get; }
    public long PositionId => Identity.PositionId;
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public SqlWriteValue Price { get; }
    public SqlWriteValue Formulas { get; }

    private SqlPurchasePriceOriginal(SqlNoteWriteBaseline identity, SqlWriteValue price, SqlWriteValue formulas)
    {
        if (price.Value is not (null or double) || formulas.Value is not (null or string))
            throw new InvalidDataException("Purchase price requires SQL float and nvarchar originals.");
        Identity = identity;
        Price = price;
        Formulas = formulas;
    }

    private static SqlPurchasePriceOriginal Project(SqlDataReader reader, long contractId, long positionId) =>
        new(new SqlNoteWriteBaseline(reader, contractId, positionId),
            SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetDouble(11)),
            SqlWriteValue.From(reader.IsDBNull(12) ? null : reader.GetString(12)));

    public static SqlPurchasePriceOriginal ReadOriginal(string connectionString, long contractId, long positionId) =>
        ReadOriginals(connectionString, [(contractId, positionId)])[0];

    public static IReadOnlyList<SqlPurchasePriceOriginal> ReadOriginals(string connectionString,
        IEnumerable<(long ContractId, long PositionId)> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var targets = SqlNoteWriteBaseline.BoundedTargets(requested);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        var original = SqlPlainPositionRead.Read(conn, tx, targets, SqlPlainPositionField.PurchasePrice, Project);
        tx.Commit();
        return original;
    }

    /// <summary>Capture in the same Snapshot as the projection, before accepting user input.</summary>
    public static IReadOnlyList<SqlPurchasePriceOriginal> ReadOriginals(SqlConnection conn, SqlTransaction tx,
        IEnumerable<(long ContractId, long PositionId)> targets)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(targets);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Displayed purchase prices require an active Snapshot.");
        return SqlPlainPositionRead.Read(conn, tx, SqlNoteWriteBaseline.BoundedTargets(targets),
            SqlPlainPositionField.PurchasePrice, Project);
    }

    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadCurrentMany(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<SqlPurchasePriceOriginal> originals) =>
        ReadCurrentTargets(conn, tx, originals.Select(o => (o.ContractId, o.PositionId)).ToArray());

    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadCurrentTargets(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets) =>
        SqlPlainPositionRead.Read(conn, tx, targets, SqlPlainPositionField.PurchasePrice, Project);

    internal SqlWriteTarget Target(string field) => new(SqlWriteEntity.Position, PositionId, field);

    internal SqlPurchasePriceOriginal WithConfirmedValues(SqlWriteValue price, SqlWriteValue formulas) =>
        price.Equals(Price) && formulas.Equals(Formulas) ? this : new(Identity, price, formulas);
}
