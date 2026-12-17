using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedMaterialsMarkupBasis(SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<long, SqlMaterialMarkupOriginal> Originals, IReadOnlyList<long> FullRootMembership,
        string SelectionDigest);
    private ScopedMaterialsMarkupBasis? _scopedMaterialsMarkup;

    private static ScopedMaterialsMarkupBasis? ReadScopedMaterialsMarkup(SqlConnection connection,
        SqlTransaction transaction, int contract, CostMaterialsData data, SqlWriteFeedCursor cursor,
        IReadOnlySet<string> enabledKinds, CancellationToken token)
    {
        if (cursor.IsPartial || !enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)) return null;
        var ids = data.Positions.Where(row => row.ParentId is null)
            .Select(row => row.Id).Take(SqlPurchasePriceKeyCommand.MaxOwnedPositions + 1).ToArray();
        if (ids.Length is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            var rows = SqlMaterialMarkupOriginal.ReadCurrent(connection, transaction, contract, ids);
            if (rows.Any(row => row.Sale.ProtocolEpoch != cursor.ProtocolEpoch)) return null;
            token.ThrowIfCancellationRequested();
            var membership = data.Positions.Where(row => row.ParentId is null).Select(row => row.Id).Order().ToArray();
            var nativeMembership = SqlMaterialMarkupOriginal.ReadRootMembership(connection, transaction, contract, out var digest);
            if (membership.Length > SqlPurchasePriceKeyCommand.MaxOwnedPositions || !membership.SequenceEqual(nativeMembership)) return null;
            return new(cursor, rows.ToDictionary(row => row.PositionId), membership, digest);
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    private bool MatchesScopedMaterialsMarkup(long id, ScopedMaterialsMarkupBasis basis)
    {
        if (!_materialsById.TryGetValue(id, out var source) || source.ParentId is not null ||
            !basis.Originals.TryGetValue(id, out var row) || row.Sale.ContractId != _contractId ||
            row.Sale.ProtocolEpoch != basis.Cursor.ProtocolEpoch || row.Sale.Identity.SystemId != source.SystemId ||
            row.ProcurementId != source.NativeProcurementId ||
            !string.Equals(row.Sale.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) ||
            !string.Equals(row.Sale.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal)) return false;
        decimal? Display(SqlWriteValue value) => value.Value is double raw ? Money.FromDouble(raw) : null;
        return (Display(row.Sale.Price) ?? 0m) == source.Price &&
            Display(row.Plan.Price) == source.Plan && Display(row.Fact) == source.Fact;
    }
}
