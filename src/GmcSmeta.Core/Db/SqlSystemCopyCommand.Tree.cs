using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlSystemCopyCommand
{
    // The full order is a validated, dense, two-level tree. The selected rows
    // therefore form a single block in the same order used by the physical writer.
    private static Entry[] Subtree(IReadOnlyList<Entry> order, long source) =>
        order.Where(e => e.Id == source || e.ParentId == source).ToArray();

    internal Entry[] MappedSections(SqlKpCopyReceiptMap map)
    {
        var source = Subtree(original.Order, original.Source);
        var firstRank = original.Destination?.Sections.Count ?? (source[^1].Order + 1);
        var ids = map.Sections.ToDictionary(e => e.Source, e => e.Target);
        // Legacy CopyGraphInTransaction keeps a subsection's parent only for a
        // copy inside the same document. A different KP receives a new root.
        return source.Select((e, index) => new Entry(ids[e.Id], e.Id == original.Source
                ? original.Destination is null ? e.ParentId : null : map.TargetId,
            firstRank + index)).ToArray();
    }

    // A whole-document area group can have contributors outside the selected
    // tree. Keep those rows with the new root, never in the original document.
    internal IReadOnlyDictionary<long, long> CopyOrigins(IReadOnlyDictionary<long, long> systems)
    {
        if (IsUndo || !systems.TryGetValue(original.Source, out var root) ||
            !Subtree(original.Order, original.Source).Select(e => e.Id).ToHashSet().SetEquals(systems.Keys))
            throw Changed();
        return original.Order.ToDictionary(e => e.Id, e => systems.GetValueOrDefault(e.Id, root));
    }

    private void RequireMap(SqlKpCopyReceiptMap map)
    {
        if (map.SourceId != original.Source) throw Changed();
        map.RequireSystemTree(Subtree(original.Order, original.Source).Select(e => e.Id).ToArray(),
            original.Positions.Select(p => p.Id).ToArray(), original.Order.Select(e => e.Id)
                .Concat(original.Destination?.Sections.Select(e => e.Id) ?? []));
    }

    private SqlKpCopyReceiptMap ReadMap(byte[] payload, SqlWriteIntent intent)
    {
        var map = SqlKpCopyReceiptMap.Decode(payload, intent, FixtureNonce, original.Source);
        if (map.DestinationDigest is null) throw Changed();
        RequireMap(map);
        return map;
    }

    private string SourceDigest(SqlConnection conn, SqlTransaction tx, CancellationToken token) =>
        ReadNative(conn, tx, original.Owner, Subtree(original.Order, original.Source), original.Positions, token,
            standalone: OtherContract is not null);

    private void RequireSourceState(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        RequireOrder(conn, tx, original.Owner.ContractId, original.Order, token);
        if (SourceDigest(conn, tx, token) != original.NativeDigest) throw Changed();
    }

    // Used by both the authoritative writer and its display-only inverse.
    internal static IReadOnlyList<Entry> OrderWithCopy(IReadOnlyList<Entry> original, IReadOnlyList<Entry> added)
    {
        if (added.Count == 0) return original;
        var start = added[0].Order;
        return [..original.Take(start), ..added, ..original.Skip(start).Select(e => e with { Order = e.Order + added.Count })];
    }

    private void RequireDestinationState(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap? created,
        CancellationToken token)
    {
        var added = created is null ? [] : MappedSections(created);
        if (original.Destination is not { } target)
        {
            RequireOrder(conn, tx, original.Owner.ContractId, OrderWithCopy(original.Order,added), token);
            return;
        }
        var snapshotOwner = tx.IsolationLevel == IsolationLevel.Snapshot
            ? SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, target.Identity.ContractId, token) : null;
        var observed = SqlSectionCreateCommand.Read(conn, tx, target.Identity.ContractId, token, snapshotOwner, systemCopy: true);
        if (!MatchesDestinationTree(target, observed, added)) throw Changed();
    }

    internal static bool MatchesDestinationTree(SqlSectionCreateCommand.Original original,
        SqlSectionCreateCommand.Original observed, IReadOnlyList<Entry> added)
    {
        var count = original.Sections.Count;
        return original.Identity == observed.Identity && original.Title == observed.Title &&
            observed.Sections.Count == count + added.Count &&
            observed.Sections.Take(count).SequenceEqual(original.Sections) &&
            observed.Sections.Skip(count).All(e => e.Native is { StageSource: null }) &&
            observed.Sections.Skip(count).Select(e => new Entry(e.Id, e.ParentId, e.Order)).SequenceEqual(added);
    }

    internal const string SectionShapeSql = """
        DECLARE @expectedSections TABLE(id bigint PRIMARY KEY,parent_id bigint NULL,ord int NOT NULL,stage_sys_src bigint NULL);
        INSERT @expectedSections SELECT id,parent_id,ord,stage_sys_src FROM OPENJSON(@sectionShape)
            WITH(id bigint '$.Id',parent_id bigint '$.ParentId',ord int '$.Order',stage_sys_src bigint '$.StageSource');
        """;

    internal static void BindSectionShape(SqlCommand cmd, IReadOnlyList<Entry> sections) =>
        cmd.Parameters.Add("@sectionShape", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(sections);

    private static string ReadNative(SqlConnection conn, SqlTransaction tx, SqlSectionIdentity owner,
        IReadOnlyList<Entry> sections, IReadOnlyList<Position> positions, CancellationToken token, bool standalone = false)
    {
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? "WITH (FORCESEEK)" : "WITH (ROWLOCK,HOLDLOCK,FORCESEEK)";
        var linkedHint = standalone && tx.IsolationLevel != IsolationLevel.Snapshot ? "WITH (HOLDLOCK)" : "";
        using var cmd = new SqlCommand(SectionShapeSql + "\n" + PositionShapeSql + "\n" + $"""
            IF EXISTS (SELECT 1 FROM @expectedSections e JOIN dbo.systems d {hint}
                ON d.parent_id=e.id WHERE NOT EXISTS (SELECT 1 FROM @expectedSections child
                    WHERE child.id=d.id AND child.parent_id=e.id AND d.contract_id=@doc))
                THROW 51007,N'Система связана с чужим подразделом',1;
            IF EXISTS (SELECT 1 FROM @expectedPositions e JOIN dbo.positions d {hint}
                ON d.parent_id=e.id WHERE NOT EXISTS (SELECT 1 FROM @expectedPositions child
                    WHERE child.id=d.id AND child.parent_id=e.id AND child.system_id=e.system_id AND d.system_id=e.system_id))
                THROW 51007,N'Позиция системы связана с чужой строкой',1;
            SELECT c.id AS witness_id,c.object_id,c.m2_mode FROM dbo.contracts c {hint}
            WHERE c.id=@doc AND c.object_id=@owner AND (@standalone=0 OR NOT EXISTS(
                SELECT 1 FROM dbo.contracts linked {linkedHint} WHERE linked.base_contract_id=c.id));
            SELECT sy.id AS witness_id,sy.* FROM @expectedSections e JOIN dbo.systems sy {hint} ON sy.id=e.id
            WHERE sy.contract_id=@doc AND (sy.stage_sys_src=e.stage_sys_src OR sy.stage_sys_src IS NULL AND e.stage_sys_src IS NULL) AND sy.[order]=e.ord
                AND (sy.parent_id=e.parent_id OR (sy.parent_id IS NULL AND e.parent_id IS NULL))
            ORDER BY sy.id;
            SELECT TOP(@limit) p.id AS witness_id,p.* FROM @expectedPositions e JOIN dbo.positions p {hint} ON p.id=e.id
            WHERE p.system_id=e.system_id AND (p.stage_src=e.stage_src OR p.stage_src IS NULL AND e.stage_src IS NULL) AND p.[order]=e.ord AND ISNULL(p.out_of_kp,0)=0
                AND (p.parent_id=e.parent_id OR (p.parent_id IS NULL AND e.parent_id IS NULL))
                AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR ISJSON(p.extra_json)=1)
            ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM @expectedSections e JOIN dbo.positions p {hint} ON p.system_id=e.id;
            """, conn, tx);
        cmd.Parameters.Add("@doc", SqlDbType.BigInt).Value = owner.ContractId;
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner.ObjectId;
        cmd.Parameters.Add("@standalone", SqlDbType.Bit).Value = standalone;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = positions.Count + 1;
        BindSectionShape(cmd, sections);
        BindPositionShape(cmd, positions);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token, CommandBehavior.SequentialAccess);
        return SqlKpCopyDestinationProof.ReadNativeGraph(reader, owner.ContractId, sections.Select(e => e.Id).Order().ToArray(),
            positions.Select(p => p.Id).Order().ToArray(), token, verifyPhysicalCount: true, stageSource: owner.StageOf.HasValue);
    }
}
