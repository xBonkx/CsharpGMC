using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private SqlPurchasePriceKeyCommand? materialMarkup { get; init; }
    private SqlWriteExpectation? materialHistoryPeer { get; init; }
    internal bool IsMaterialMarkupHistory => materialMarkup is not null;

    internal sealed record MaterialHistoryBasis(SqlFinancialGraphOriginal Original,
        IReadOnlyList<SqlMaterialMarkupOriginal> Operands, SqlWriteExpectation? PlainPeer);

    // Call while capturing the same displayed Snapshot/FIFO owner. Do not
    // adopt a newer unshown basis between confirmation and queue admission.
    internal MaterialHistoryBasis ReadMaterialMarkupHistoryBasis(SqlConnection conn, SqlTransaction tx, string nonce)
    {
        RequireMaterialSnapshot(conn, tx);
        var current = SqlFinancialGraphOriginal.Capture(conn, tx, original.Identity.ContractId, nonce);
        var key = RequireMaterialHistoryOwner(current);
        var peer = IdentifyMaterialHistoryPeer(current.Graph, key);
        return new(current, ReadMaterialHistoryOperands(conn, tx, key),
            peer is long id ? ReadMaterialHistoryPeer(conn, tx, id) : null);
    }

    internal SqlFinancialGraphCommand CreateMaterialMarkupHistoryInverse(Guid session,
        SqlWriteExecutionResult result, Guid operation, MaterialHistoryBasis current)
    {
        var key = RequireMaterialHistoryOwner(current.Original);
        var reverse = SqlWriteUndoStep.FromConfirmed(session, Intent, result).CreateInverse(operation, Kind);
        key.RequireMaterialMarkupDependencies(current.Operands);
        var peer = IdentifyMaterialHistoryPeer(current.Original.Graph, key);
        var plain = current.PlainPeer;
        if ((peer is long id && (plain is null || plain.Target != PeerArea(id) || !PlainArea(plain.Expected))) ||
            (peer is null && plain is not null) ||
            (materialHistoryPeer is not null && materialHistoryPeer != plain))
            throw MaterialHistoryConflict();

        var cells = current.Original.Graph.Cells.ToDictionary(p => p.Key, p => p.Value);
        // Restore the exact physical receipt delta, never today's derived
        // result: an unsigned KS price can differ from its estimate price.
        foreach (var change in reverse.Changes)
        {
            if (!cells[change.Target].Equals(change.Expected) ||
                !original.Graph.Cells[change.Target].Equals(change.Desired))
                throw MaterialHistoryConflict();
            cells[change.Target] = change.Desired;
        }
        var target = new SqlLinkedFinancialGraph.Snapshot(current.Original.Graph.OwnerId, cells);
        void Guard(SqlConnection conn, SqlTransaction tx) => RequireMaterialHistoryChecks(conn, tx, key, plain);
        var dependencies = extraDependencies.Where(d => d != materialHistoryPeer);
        if (plain is not null) dependencies = dependencies.Append(plain);
        return new(current.Original, target, operation, session, null, inverse: true, externalGuard: Guard,
            extraDependencies: dependencies, witnesses: reverse.Changes)
            { materialMarkup = key, materialHistoryPeer = plain };
    }

    // Additional native evidence alongside existing exact MatchesReadback.
    // The caller supplies the graph captured in this same publication Snapshot.
    internal bool MatchesMaterialMarkupHistoryReadback(SqlConnection conn, SqlTransaction tx,
        SqlFinancialGraphOriginal current, SqlWriteReceipt receipt)
    {
        RequireMaterialSnapshot(conn, tx);
        if (materialMarkup is not { } key || !MatchesReadback(current) ||
            receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint)
            return false;
        try
        {
            RequireMaterialHistoryChecks(conn, tx, key, materialHistoryPeer);
            return true;
        }
        catch (SqlWriteDependencyException) { return false; }
    }

    private SqlPurchasePriceKeyCommand RequireMaterialHistoryOwner(SqlFinancialGraphOriginal current)
    {
        if (materialMarkup is not { MaterialMarkupRootMembership: not null } key ||
            key.FixtureNonce != FixtureNonce || current.FixtureNonce != FixtureNonce ||
            original.Identity != current.Identity || current.Graph.OwnerId != original.Identity.ContractId ||
            current.Identity is not { Kind: "kp", Locked: false, StageOf: null, Schema32Fixture: true,
                AgreementId: null, BaseContractId: null, CompanyId: null })
            throw MaterialHistoryConflict();
        return key;
    }

    private long? IdentifyMaterialHistoryPeer(SqlLinkedFinancialGraph.Snapshot current, SqlPurchasePriceKeyCommand key)
    {
        var drift = SqlLinkedFinancialGraph.Changes(expected, current);
        if (drift.Count == 0) return materialHistoryPeer?.Target.Id;
        if (drift.Count != 1 || drift[0].Target is not { Entity: SqlWriteEntity.Position, Field: "qty" } field ||
            !IsFiniteQuantity(drift[0].Expected) || !IsFiniteQuantity(drift[0].Desired) ||
            materialHistoryPeer is { } previous && previous.Target.Id != field.Id)
            throw MaterialHistoryConflict();
        var id = field.Id;
        var rows = key.MaterialMarkupOriginals!;
        var cells = current.Cells;
        SqlWriteValue Cell(string field) => cells[new(SqlWriteEntity.Position, id, field)];
        if (!key.MaterialMarkupRootMembership!.Contains(id) || rows.Any(row => row.PositionId == id) ||
            !Cell("parent_id").MatchesNative(null) || !Cell("stage_src").MatchesNative(null) ||
            !Cell("out_of_kp").MatchesNative(false) || Cell("system_id").Value is not long system ||
            !cells[new(SqlWriteEntity.System, system, "contract_id")].MatchesNative(current.OwnerId) ||
            cells.Any(entry => entry.Key.Entity == SqlWriteEntity.Contract && entry.Key.Id != current.OwnerId ||
                (entry.Key.Entity == SqlWriteEntity.ActLine && entry.Key.Field == "position_id" ||
                 entry.Key.Entity == SqlWriteEntity.Position && entry.Key.Field is "parent_id" or "stage_src") &&
                entry.Value.MatchesNative(id)))
            throw MaterialHistoryConflict();
        var peerGroup = MaterialsMerge.IdentityKey(Cell("name").Value as string, Cell("unit").Value as string);
        if (rows.Any(r => MaterialsMerge.IdentityKey(r.Sale.Identity.Name.Value as string, r.Sale.Identity.Unit.Value as string) == peerGroup) ||
            !LocalMaterialHistoryFormulas(current, id) || !LocalMaterialHistoryFormulas(original.Graph, id))
            throw MaterialHistoryConflict();
        return id;
    }

    // Stored Estimate formulas are self-contained arithmetic. Inspect both
    // maps; markup may have removed a reference from the current one.
    private static bool LocalMaterialHistoryFormulas(SqlLinkedFinancialGraph.Snapshot graph, long peer)
    {
        try
        {
            foreach (var cell in graph.Cells.Where(p => p.Key.Entity == SqlWriteEntity.Position && p.Key.Field == "formulas"))
            {
                if (cell.Value.Value is null) continue;
                if (cell.Value.Value is not string raw) return false;
                if (string.IsNullOrWhiteSpace(raw)) continue;
                using var map = JsonDocument.Parse(raw);
                if (map.RootElement.ValueKind != JsonValueKind.Object) return false;
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in map.RootElement.EnumerateObject())
                    if (cell.Key.Id == peer || !keys.Add(item.Name) || item.Value.ValueKind != JsonValueKind.String ||
                        NumberText.Parse(item.Value.GetString()) is null)
                        return false;
            }
            return true;
        }
        catch (JsonException) { return false; }
    }

    // Used both by the exact pre-/post-journal guard and visible publication.
    private void RequireMaterialHistoryChecks(SqlConnection conn, SqlTransaction tx,
        SqlPurchasePriceKeyCommand key, SqlWriteExpectation? peer)
    {
        _ = ReadMaterialHistoryOperands(conn, tx, key);
        if (peer is not null && ReadMaterialHistoryPeer(conn, tx, peer.Target.Id) != peer)
            throw MaterialHistoryConflict();
    }

    private static IReadOnlyList<SqlMaterialMarkupOriginal> ReadMaterialHistoryOperands(SqlConnection conn,
        SqlTransaction tx, SqlPurchasePriceKeyCommand key)
    {
        key.RequireMaterialMarkupMembership(conn, tx);
        var rows = key.MaterialMarkupOriginals!;
        var result = SqlMaterialMarkupOriginal.ReadCurrent(conn, tx, rows[0].Sale.ContractId,
            rows.Select(row => row.PositionId).ToArray(), snapshotRead: tx.IsolationLevel == IsolationLevel.Snapshot);
        key.RequireMaterialMarkupDependencies(result);
        return result;
    }

    internal static string MaterialHistoryPeerSql(IsolationLevel isolation)
    {
        // Snapshot publication needs one database version; a lock hint on
        // just this position would change the isolation semantics of its read.
        // On the existing write transaction retain the exact range through COMMIT.
        var hint = isolation switch
        {
            IsolationLevel.Snapshot => "",
            IsolationLevel.ReadCommitted => " WITH(HOLDLOCK)",
            _ => throw new InvalidOperationException("Неверная изоляция проверки наценки Материалов.")
        };
        return $"""
            SELECT p.extra_json FROM dbo.positions p{hint}
            JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE p.id=@position AND sy.contract_id=@owner AND p.parent_id IS NULL
              AND p.stage_src IS NULL AND p.out_of_kp=0
              AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)<=4);
            """;
    }

    private SqlWriteExpectation ReadMaterialHistoryPeer(SqlConnection conn, SqlTransaction tx, long id)
    {
        using var cmd = new SqlCommand(MaterialHistoryPeerSql(tx.IsolationLevel), conn, tx);
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = original.Identity.ContractId;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw MaterialHistoryConflict();
        var raw = SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetString(0));
        if (!PlainArea(raw) || reader.Read() || reader.NextResult()) throw MaterialHistoryConflict();
        return new(PeerArea(id), raw);
    }

    private static void RequireMaterialSnapshot(SqlConnection conn, SqlTransaction tx)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("История наценки требует снимок Материалов.");
    }
    private static SqlWriteTarget PeerArea(long id) => new(SqlWriteEntity.Position, id, "extra_json");
    private static bool PlainArea(SqlWriteValue value) => value.Value is null or "" or "{}";
    private static bool IsFiniteQuantity(SqlWriteValue value) => value.Value is double qty && double.IsFinite(qty);
    private static SqlWriteDependencyException MaterialHistoryConflict() =>
        new("Нельзя отменить наценку: изменились её финансовые зависимости.");
}
