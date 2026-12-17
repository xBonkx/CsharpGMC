using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlPurchasePriceKeyCommand
{
    internal IReadOnlyList<SqlMaterialMarkupOriginal>? MaterialMarkupOriginals { get; set; }
    internal bool IsOwnedMaterialMarkup => MaterialMarkupOriginals is not null;
    internal IReadOnlyList<long>? MaterialMarkupRootMembership { get; set; }
    internal string? MaterialMarkupSelectionDigest { get; set; }

    internal static SqlPurchasePriceKeyCommand? CreateOwnedMaterialMarkup(string nonce,
        IReadOnlyList<SqlMaterialMarkupOriginal> rows, Guid operation, Guid session,
        decimal factor, bool priceFromCost, bool onlyEmpty, bool wholeRubles, out int skipped,
        SqlCostGroupOriginal? selectionGroup = null, IReadOnlyList<long>? fullRootMembership = null,
        string? fullRootSelectionDigest = null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || rows.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            rows.Select(row => row.PositionId).Distinct().Count() != rows.Count ||
            rows.Select(row => row.Sale.ContractId).Distinct().Count() != 1 ||
            rows.Select(row => row.Sale.ProtocolEpoch).Distinct().Count() != 1 ||
            rows.Any(row => !row.Sale.Identity.Schema32Fixture ||
                row.Sale.Field != SqlPositionNumericField.SalePrice || row.Plan.Field != SqlPositionNumericField.PurchasePrice ||
                !SqlPlainPositionRead.SameIdentity(row.Sale.Identity, row.Plan.Identity) ||
                row.ProcurementId is <= 0 || row.ProcurementId is null && row.Fact.Value is not null))
            throw new SqlWriteDependencyException("Exact displayed material operand sets required.");
        if (factor <= 0m || factor > 101m) throw new ArgumentOutOfRangeException(nameof(factor));
        var sorted = rows.OrderBy(row => row.PositionId).ToArray();
        var fullRoots = fullRootMembership?.Order().ToArray();
        if (fullRoots is not null && (fullRoots.Length is < 1 or > MaxOwnedPositions ||
            fullRoots.Any(id => id <= 0) || fullRoots.Distinct().Count() != fullRoots.Length ||
            rows.Any(row => Array.BinarySearch(fullRoots, row.PositionId) < 0)))
            throw new SqlWriteDependencyException("Exact full material root membership required.");
        selectionGroup?.RequireOwnedTargets(sorted.Select(row => SqlScopedNumericCell.From(row.Target(priceFromCost))).ToArray());
        var field = priceFromCost ? SqlPositionNumericField.SalePrice : SqlPositionNumericField.PurchasePrice;
        var column = SqlPositionNumericPolicy.Column(field);
        var changes = new List<SqlWriteChange>();
        var dependencies = new List<SqlWriteExpectation>();
        skipped = 0;
        foreach (var row in sorted)
        {
            var original = row.Target(priceFromCost);
            var retail = SqlMaterialMarkupOriginal.Decimal(row.Sale.Price) ?? 0m;
            var planned = SqlMaterialMarkupOriginal.Decimal(row.Plan.Price);
            var fact = SqlMaterialMarkupOriginal.Decimal(row.Fact);
            var target = SqlServerCostOperations.MaterialMarkupTarget(retail, planned, fact, factor,
                priceFromCost, onlyEmpty, wholeRubles);
            if (target is null) skipped++;
            bool edit = target is decimal value && (priceFromCost ? retail != value : planned != value);
            var desired = edit ? SqlWriteValue.From((double)target!.Value) : original.Price;
            var formula = original.FormulaEvidence;
            changes.Add(new(new(SqlWriteEntity.Position, row.PositionId, column), original.Price, desired));
            changes.Add(new(new(SqlWriteEntity.Position, row.PositionId, "formula_" + column), formula,
                edit ? SqlWriteValue.From(null) : formula));

            dependencies.Add(new(new(SqlWriteEntity.Position, row.PositionId, "out_of_kp"), SqlWriteValue.From(false)));
            dependencies.Add(new(new(SqlWriteEntity.Position, row.PositionId, "material_markup_procurement_id"),
                SqlWriteValue.From(row.ProcurementId)));
            var peer = priceFromCost ? row.Plan : row.Sale;
            dependencies.Add(new(new(SqlWriteEntity.Position, row.PositionId, SqlPositionNumericPolicy.Column(peer.Field)), peer.Price));
            dependencies.Add(new(new(SqlWriteEntity.Position, row.PositionId, SqlPositionNumericPolicy.FormulaTarget(peer.Field)), peer.FormulaEvidence));
            if (row.ProcurementId is long procurement)
                dependencies.Add(new(new(SqlWriteEntity.Procurement, procurement, "cost_price"), row.Fact));
        }
        if (fullRoots is not null)
            dependencies.Add(new(new(SqlWriteEntity.Contract, sorted[0].Sale.ContractId, "material_markup_roots"),
                SqlWriteValue.From(fullRootSelectionDigest ?? string.Join(",", fullRoots.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture))))));
        if (selectionGroup is not null) dependencies.Add(selectionGroup.Evidence);
        // This is the immutable material plan for the complete graph adapter.
        // Its graph owns real legal/stage identity and performs the native
        // current/terminal checks. Bind every retained identity without
        // repeating synthetic plain-owner expectations for each operand.
        var identityDigest = SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            writer.Write(sorted.Length);
            foreach (var row in sorted)
                foreach (var dependency in row.Target(priceFromCost).Identity.Dependencies(!priceFromCost).Distinct())
                { SqlWriteBinaryCodec.Target(writer, dependency.Target); SqlWriteBinaryCodec.Scalar(writer, dependency.Expected); }
        });
        dependencies.Add(new(new(SqlWriteEntity.Contract, sorted[0].Sale.ContractId, "material_markup_origins"),
            SqlWriteValue.From(identityDigest)));
        var intent = new SqlWriteIntent(operation, session, FixtureKind, changes, dependencies.Distinct(),
            Guid.NewGuid(), sorted[0].Sale.ProtocolEpoch);
        return new SqlPurchasePriceKeyCommand(sorted.Select(row =>
            new Basis(row.Target(priceFromCost).Identity, row.Target(priceFromCost).Price,
                row.Target(priceFromCost).FormulaEvidence, null)).ToArray(), intent, field,
                displayGroup: selectionGroup, fixtureNonce: nonce)
            { MaterialMarkupOriginals = sorted, MaterialMarkupRootMembership = fullRoots,
                MaterialMarkupSelectionDigest = fullRootSelectionDigest };
    }

    internal IReadOnlyList<SqlPurchasePriceOriginal> ReadCurrentMaterialMarkup(SqlConnection connection,
        SqlTransaction transaction)
    {
        var expected = MaterialMarkupOriginals ?? throw new InvalidOperationException("Material markup operands required.");
        RequireMaterialMarkupMembership(connection, transaction);
        var current = SqlMaterialMarkupOriginal.ReadCurrent(connection, transaction,
            expected[0].Sale.ContractId, expected.Select(row => row.PositionId).ToArray());
        RequireMaterialMarkupDependencies(current);
        return current.Select(row => row.Target(Field == SqlPositionNumericField.SalePrice)).ToArray();
    }

    internal void RequireMaterialMarkupMembership(SqlConnection connection, SqlTransaction transaction)
    {
        if (MaterialMarkupRootMembership is not { } roots) return;
        var current = SqlMaterialMarkupOriginal.ReadRootMembership(connection, transaction,
            originals[0].Identity.ContractId, out var digest);
        if (!roots.SequenceEqual(current) || MaterialMarkupSelectionDigest is { } expected && expected != digest)
            throw new SqlWriteDependencyException("Material root selection membership changed.");
    }

    internal void RequireMaterialMarkupDependencies(IReadOnlyList<SqlMaterialMarkupOriginal> current)
    {
        var expected = MaterialMarkupOriginals ?? throw new InvalidOperationException("Material markup operands required.");
        if (expected.Count != current.Count) throw new SqlWriteDependencyException("Material selection changed.");
        for (var index = 0; index < expected.Count; index++)
        {
            var before = expected[index]; var now = current[index];
            var peer = Field == SqlPositionNumericField.SalePrice ? before.Plan : before.Sale;
            var currentPeer = Field == SqlPositionNumericField.SalePrice ? now.Plan : now.Sale;
            if (!SqlPlainPositionRead.SameIdentity(before.Sale.Identity, now.Sale.Identity) ||
                before.ProcurementId != now.ProcurementId || !before.Fact.Equals(now.Fact) ||
                !peer.Price.Equals(currentPeer.Price) || !peer.FormulaEvidence.Equals(currentPeer.FormulaEvidence))
                throw new SqlWriteDependencyException("Material markup source or procurement membership changed.");
        }
    }
}
