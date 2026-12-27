using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Frozen numeric original in the narrow schema28 plain-KP scope.
/// Historical class name retained for the existing purchase-price API.
/// Field identifies the one numeric scalar; a note or another row is not included.
/// </summary>
public sealed class SqlPurchasePriceOriginal
{
    internal SqlNoteWriteBaseline Identity { get; }
    public long PositionId => Identity.PositionId;
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public SqlPositionNumericField Field { get; }
    public SqlWriteValue Price { get; } // historical name; scalar for Field
    public SqlWriteValue NumericValue => Price;
    /// <summary>Null reference means not captured; a captured SQL NULL is a SqlWriteValue.</summary>
    public SqlWriteValue? MarkupCost { get; }
    /// <summary>Raw evidence for SQL CAS; never replace the whole UI formula map from a field refresh.</summary>
    public SqlWriteValue Formulas { get; }
    /// <summary>Logical value of just this field's formula, not a document snapshot.</summary>
    public SqlWriteValue FormulaEvidence => SqlPositionNumericPolicy.HasFormula(Field)
        ? SqlFormulaKeyEvidence.Read(Formulas, SqlPositionNumericPolicy.Column(Field)) : SqlWriteValue.From(null);

    internal SqlPurchasePriceOriginal(SqlNoteWriteBaseline identity, SqlWriteValue price, SqlWriteValue formulas,
        SqlPositionNumericField field, SqlWriteValue? markupCost = null)
    {
        if (identity.EstimateScalarOnly || identity.NumericOwner is not null && field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell or
            SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
            identity.ParentId is not null && !identity.ComponentNumeric ||
            identity.ComponentNumeric && field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.ManualArea))
            throw new ArgumentException("A restricted text original cannot authorize a numeric write.");
        if (markupCost is not null && (field != SqlPositionNumericField.WorkSell || markupCost.Value is not (null or double)))
            throw new ArgumentException("Exact markup cost requires a work-sell original.");
        MarkupCost = markupCost;
        _ = SqlPositionNumericPolicy.Column(field);
        if (field == SqlPositionNumericField.ManualArea && !identity.Schema32Fixture)
            throw new ArgumentException("Manual area requires an owned schema32 original.");
        Field = field;
        if (price.Value is not (null or double) || formulas.Value is not (null or string))
            throw new InvalidDataException("Purchase price requires SQL float and nvarchar originals.");
        Identity = identity;
        Price = price;
        Formulas = formulas;
    }

    private static IReadOnlyList<SqlPurchasePriceOriginal> ReadBounded(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, SqlPositionNumericField field, bool includeMarkupCost = false,
        bool schema32Fixture = false, bool requireInEstimate = false, bool includeComponents = false,
        bool independentMaterialPrice=false,SqlSectionIdentity? numericOwner=null)
    {
        long bytes = 0;
        var budget = schema32Fixture ? new SqlFeedProjectionBudget() : null;
        if (targets.Count > (schema32Fixture ? SqlPurchasePriceKeyCommand.MaxOwnedPositions : SqlPurchasePriceWriteCommand.MaxPositions))
            throw new SqlWriteDependencyException("Exact numeric original selection exceeds its reviewed budget.");
        if (targets.Count <= SqlNoteWriteBaseline.MaxRefreshPositions)
            return SqlPlainPositionRead.Read(conn, tx, targets, SqlPlainPositionField.Numeric, Project, field, includeMarkupCost, schema32Fixture, requireInEstimate, includeComponents,independentMaterialPrice:independentMaterialPrice,numericOwner:numericOwner);
        // Bounded native reads share the same transaction and cumulative byte
        // budget. Chunking transport never splits the atomic write/COMMIT.
        var result = new List<SqlPurchasePriceOriginal>(targets.Count);
        foreach (var chunk in targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            result.AddRange(SqlPlainPositionRead.Read(conn, tx, chunk, SqlPlainPositionField.Numeric, Project, field,
                includeMarkupCost, schema32Fixture, requireInEstimate, includeComponents,independentMaterialPrice:independentMaterialPrice,numericOwner:numericOwner));
        return result.AsReadOnly();

        SqlPurchasePriceOriginal Project(SqlDataReader reader, long contractId, long positionId)
        {
            // Check the LOB length before materializing its string; logical-key
            // intents are small, but a group can still read large physical maps.
            var length = reader.IsDBNull(12) ? 0 : reader.GetChars(12, 0, null, 0, 0);
            if (length > SqlWriteBinaryCodec.MaxTextLength ||
                length * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - bytes)
                throw new SqlWriteDependencyException("Physical formula-map read budget exceeded.");
            bytes += length * 2;
            if (budget is not null)
            {
                budget.ChargeIdentity(reader);
                budget.Charge(length);
            }
            if (field == SqlPositionNumericField.ManualArea &&
                !IsPlainManualArea(reader, includeComponents ? 15 : 13, budget!))
                throw new SqlWriteDependencyException("Ручная площадь сводной строки недоступна.");
            var component = includeComponents && !reader.IsDBNull(13);
            if (component && (field != SqlPositionNumericField.ManualArea && !IsPlainManualArea(reader, 15, budget!) ||
                (field is SqlPositionNumericField.Quantity or SqlPositionNumericField.ManualArea) &&
                !IsPlainManualArea(reader, 14, budget!)))
                throw new SqlWriteDependencyException("Дочерняя строка площади требует связанного пересчёта.");
            if(independentMaterialPrice && !IsPlainManualArea(reader,13,budget!))
                throw new SqlWriteDependencyException("Material price no longer targets a standalone root.");
            var identity=new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture,
                    parentOrdinal: component ? 13 : null, componentNumeric: component);
            if(numericOwner is not null)identity=identity.WithNumericOwner(numericOwner);
            return new(identity,
                SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetDouble(11)),
                SqlWriteValue.From(reader.IsDBNull(12) ? null : reader.GetString(12)), field,
                includeMarkupCost ? SqlWriteValue.From(reader.IsDBNull(13) ? null : reader.GetDouble(13)) : null);
        }
    }

    // One existing owned Snapshot batch returns the native area and,
    // when requested, the child's quantity and purchase price with one formula map.
    // Summary children and parents require a separate dependent writer.
    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadSchema32ComponentAreas(
        SqlConnection conn, SqlTransaction tx, IReadOnlyList<(long ContractId, long PositionId)> targets,
        CancellationToken token, SqlFeedProjectionBudget budget, bool includeQuantity = false, bool includePurchase = false) =>
        SqlPlainPositionRead.Read<SqlPurchasePriceOriginal[]>(
            conn, tx, targets, SqlPlainPositionField.Numeric, (reader, contractId, positionId) =>
            {
                if (reader.IsDBNull(13) || !IsPlainManualArea(reader, 15, budget) ||
                    !IsPlainManualArea(reader, 14, budget)) return [];
                budget.ChargeIdentity(reader);
                var identity = new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true,
                    parentOrdinal: 13, componentNumeric: true);
                var area = new SqlPurchasePriceOriginal(identity,
                    SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetDouble(11)),
                    SqlWriteValue.From(null), SqlPositionNumericField.ManualArea);
                if (!includeQuantity) return [area];
                budget.Charge(reader, 17);
                var map = SqlWriteValue.From(reader.IsDBNull(17) ? null : reader.GetString(17));
                var qty = new SqlPurchasePriceOriginal(identity,
                    SqlWriteValue.From(reader.IsDBNull(16) ? null : reader.GetDouble(16)), map, SqlPositionNumericField.Quantity);
                if (!includePurchase) return [area, qty];
                return [area, qty, new(identity, SqlWriteValue.From(reader.IsDBNull(18) ? null : reader.GetDouble(18)),
                    map, SqlPositionNumericField.PurchasePrice)];
            }, SqlPositionNumericField.ManualArea, schema32Fixture: true, requireInEstimate: true,
            includeComponents: true, token: token, allowIneligible: true, includeComponentQuantity: includeQuantity,
            includeComponentPurchase: includePurchase)
            .SelectMany(row => row)
            .ToArray();

    internal static bool IsPlainManualArea(IDataRecord reader, int extraOrdinal, SqlFeedProjectionBudget budget)
    {
        budget.Charge(reader, extraOrdinal);
        return !GmcSmeta.Core.Domain.Area.IsSummary(reader.IsDBNull(extraOrdinal) ? null : reader.GetString(extraOrdinal));
    }

    public static SqlPurchasePriceOriginal ReadOriginal(string connectionString, long contractId, long positionId,
        SqlPositionNumericField field = SqlPositionNumericField.PurchasePrice) =>
        ReadOriginals(connectionString, [(contractId, positionId)], field)[0];

    public static IReadOnlyList<SqlPurchasePriceOriginal> ReadOriginals(string connectionString,
        IEnumerable<(long ContractId, long PositionId)> requested,
        SqlPositionNumericField field = SqlPositionNumericField.PurchasePrice)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var targets = SqlNoteWriteBaseline.BoundedTargets(requested);
        SqlWriteClientAdmission.RequireScopedPilot(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        var original = ReadBounded(conn, tx, targets, field);
        tx.Commit();
        return original;
    }

    /// <summary>Capture in the same Snapshot as the projection, before accepting user input.</summary>
    public static IReadOnlyList<SqlPurchasePriceOriginal> ReadOriginals(SqlConnection conn, SqlTransaction tx,
        IEnumerable<(long ContractId, long PositionId)> targets,
        SqlPositionNumericField field = SqlPositionNumericField.PurchasePrice)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(targets);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Displayed purchase prices require an active Snapshot.");
        return ReadBounded(conn, tx, SqlNoteWriteBaseline.BoundedTargets(targets), field);
    }

    /// <summary>Capture both source cost and destination sell from one caller-owned displayed Snapshot.</summary>
    public static IReadOnlyList<SqlPurchasePriceOriginal> ReadMarkupOriginals(SqlConnection conn, SqlTransaction tx,
        IEnumerable<(long ContractId, long PositionId)> targets)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(targets);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Displayed markup originals require an active Snapshot.");
        return ReadBounded(conn, tx, SqlNoteWriteBaseline.BoundedTargets(targets), SqlPositionNumericField.WorkSell, includeMarkupCost: true);
    }

    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadCurrentMany(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<SqlPurchasePriceOriginal> originals) =>
        ReadCurrentTargets(conn, tx, originals.Select(o => (o.ContractId, o.PositionId)).ToArray(),
            originals[0].Field);

    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadCurrentTargets(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets,
        SqlPositionNumericField field = SqlPositionNumericField.PurchasePrice, bool includeMarkupCost = false) =>
        ReadBounded(conn, tx, targets, field, includeMarkupCost);

    internal static IReadOnlyList<SqlPurchasePriceOriginal> CaptureOwnedSchema32(string cs, string nonce,
        IEnumerable<(long ContractId, long PositionId)> targets, SqlPositionNumericField field)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _ = SqlPositionNumericPolicy.Column(field);
        var ids = SqlNoteWriteBaseline.BoundedTargets(targets);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        var result = ReadBounded(conn, tx, ids, field, schema32Fixture: true);
        tx.Commit();
        return result;
    }

    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadCurrentSchema32(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, SqlPositionNumericField field,
        bool requireInEstimate = false, bool includeMarkupCost = false, bool includeComponents = false,
        bool independentMaterialPrice=false,SqlSectionIdentity? numericOwner=null) =>
        ReadBounded(conn, tx, targets, field, includeMarkupCost, schema32Fixture: true,
            requireInEstimate: requireInEstimate, includeComponents: includeComponents,
            independentMaterialPrice:independentMaterialPrice,numericOwner:numericOwner);

    internal SqlWriteTarget Target(string field) => new(SqlWriteEntity.Position, PositionId, field);

    internal SqlPurchasePriceOriginal WithConfirmedValues(SqlWriteValue price, SqlWriteValue formulas) =>
        price.Equals(Price) && formulas.Equals(Formulas) ? this : new(Identity, price, formulas, Field, MarkupCost);
}
