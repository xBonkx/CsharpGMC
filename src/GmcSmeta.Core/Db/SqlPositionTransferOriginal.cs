using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed class SqlPositionTransferOriginal
{
    internal sealed record Row(long Id, long SystemId, long? ParentId, int Order, long? StageSource, bool? Outside);
    internal SqlSectionIdentity Identity { get; }
    internal IReadOnlyList<SqlSectionOrderOriginal.Entry> Sections { get; }
    internal IReadOnlyList<Row> Rows { get; }

    // The existing structural SQL identity proves the legal agreement and base
    // document. Section transfer stays inside that same owner; the physical
    // transfer guard still rejects linked rows and documents with stages.
    internal static bool SupportsOwner(SqlSectionIdentity identity) =>
        identity.Schema32Fixture && !identity.Locked && identity.StageOf is null &&
        (identity.Kind switch
        {
            "kp" => identity.BaseContractId is null && identity.AnnexNumber.Length == 0,
            "main" => identity.AgreementId is > 0 && identity.AgreementVersion is not null &&
                identity.BaseContractId is null && identity.AnnexNumber.Length == 0 &&
                !string.IsNullOrEmpty(identity.Number),
            "dop" => identity.AgreementId is > 0 && identity.AgreementVersion is not null &&
                identity.BaseContractId is > 0 && identity.BaseContractId != identity.ContractId &&
                !string.IsNullOrEmpty(identity.Number) && !string.IsNullOrEmpty(identity.BaseNumber),
            _ => false
        });

    private SqlPositionTransferOriginal(SqlSectionIdentity identity,
        IEnumerable<SqlSectionOrderOriginal.Entry> sections, IEnumerable<Row> rows)
        : this(identity,sections,rows,null,out _) { }

    private SqlPositionTransferOriginal(SqlSectionIdentity identity,
        IEnumerable<SqlSectionOrderOriginal.Entry> sections, IEnumerable<Row> rows,
        (IReadOnlyList<long> Ids,long Target,long? After)? placement,out EstimateDragPlan.PositionsResult plan)
    {
        Identity = identity;
        // Keep the first excess entry as a rejection witness, never truncate
        // a graph to its admissible prefix. Bound before sorting/enumerating.
        Sections = SqlSectionOrderOriginal.CaptureBoundedTree(sections);
        Rows = Array.AsReadOnly(rows.Take(EstimateDragPlan.MaxPositions + 1).OrderBy(e => e.Id).ToArray());
        if (!SupportsOwner(identity) ||
            Sections.Any(e => e.StageSource is not null) || Rows.Any(e => e.StageSource is not null) ||
            Rows.Count is < 1 or > EstimateDragPlan.MaxPositions || Rows.Select(e => e.Id).Distinct().Count() != Rows.Count)
            throw new SqlWriteDependencyException("Exact supported document transfer snapshot required.");
        // The shared planner validates system membership and complete root/component topology.
        if (placement is { } requested) plan = Plan(requested.Ids, requested.Target, requested.After);
        else
        {
            var root = Rows.First(e => e.ParentId is null);
            plan = Plan([root.Id], root.SystemId, null);
        }
    }

    internal EstimateDragPlan.PositionsResult Plan(IReadOnlyList<long> ids, long target, long? after) =>
        EstimateDragPlan.PlacePositions(Rows.Select(e => new EstimateDragPlan.Position(e.Id, e.SystemId, e.ParentId, e.Order)).ToArray(),
            Sections.Select(e => new EstimateDragPlan.Section(e.Id, e.ParentId, e.Order, "")).ToArray(), ids, target, after);

    internal static SqlPositionTransferOriginal FromDisplayed(SqlSectionIdentity identity, EstimateDocument document) =>
        FromDisplayed(identity, document, null, out _);

    internal static SqlPositionTransferOriginal FromDisplayed(SqlSectionIdentity identity, EstimateDocument document,
        (IReadOnlyList<long> Ids,long Target,long? After)? placement, out EstimateDragPlan.PositionsResult plan)
    {
        var sections = SqlSectionOrderOriginal.FromDisplayed(identity, document);
        if (document.NativePositionOrders is not { } native || native.Count is < 1 or > EstimateDragPlan.MaxPositions ||
            native.Count != document.Positions ||
            native.Count != document.PositionsInOrder.Count || document.MoneyFromStages)
            throw new SqlWriteDependencyException("Complete displayed native position membership required.");
        var result = new SqlPositionTransferOriginal(identity, sections.Entries, native.Select(p =>
            p.Value.Order is int order ? new Row(p.Key, p.Value.SystemId, p.Value.ParentId, order, p.Value.StageSource, p.Value.Outside)
                : throw new SqlWriteDependencyException("Native position order is missing.")), placement, out plan);
        var displayed = document.Rows.Where(e => !e.IsSystem).Take(EstimateDragPlan.MaxPositions + 1).ToArray();
        if (displayed.Length != result.Rows.Count) throw new SqlWriteDependencyException("Displayed membership is incomplete.");
        var byId = result.Rows.ToDictionary(e => e.Id);
        var displayedBySystem = displayed.ToLookup(e => (long)e.SystemId);
        if (displayed.Any(e => !byId.TryGetValue(e.Id, out var row) || row.SystemId != e.SystemId ||
            row.ParentId != e.ParentPositionId || (row.Outside == true) != e.OutOfKp))
            throw new SqlWriteDependencyException("Displayed position ownership differs from its native snapshot.");
        foreach (var group in result.Rows.GroupBy(e => e.SystemId))
        {
            var children = group.ToLookup(e => e.ParentId);
            var expected = children[null].OrderBy(e => e.Order).ThenBy(e => e.Id)
                .SelectMany(e => new[] { e.Id }.Concat(children[e.Id].OrderBy(c => c.Order).ThenBy(c => c.Id).Select(c => c.Id)));
            if (!expected.SequenceEqual(displayedBySystem[group.Key].Select(e => (long)e.Id)))
                throw new SqlWriteDependencyException("Displayed position order differs from its native snapshot.");
        }
        return result;
    }

    // Materials omits physical extras outside the estimate. Its SQL reads
    // systems and positions in native order, not the flattened KP tree order.
    // Prove the entire visible membership/order against the frozen KP original
    // before deriving any target from the cost-tab drag gesture.
    internal bool MatchesMaterialsProjection(CostMaterialsData data)
    {
        if (data.Locked || data.Systems.Count != Sections.Count || data.Positions.Count > Rows.Count)
            return false;
        var ordered = Sections.OrderBy(e => e.Order).ThenBy(e => e.Id).ToArray();
        if (!ordered.Select(e => (e.Id, e.ParentId))
            .SequenceEqual(data.Systems.Select(e => (e.Id, e.ParentId))))
            return false;
        var rank = ordered.Select((e, i) => (e.Id, Index: i)).ToDictionary(e => e.Id, e => e.Index);
        return Rows.Where(e => e.Outside != true)
            .OrderBy(e => rank[e.SystemId]).ThenBy(e => e.Order).ThenBy(e => e.Id)
            .Select(e => (e.Id, e.SystemId, e.ParentId))
            .SequenceEqual(data.Positions.Select(e => (e.Id, e.SystemId, e.ParentId)));
    }

    internal static SqlPositionTransferOriginal Read(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default, bool terminalTransfer = false)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, contractId, token);
        var terminal = terminalTransfer ? SqlPositionTransferCommand.TerminalStateSql + "\n" : "";
        using var cmd = new SqlCommand(terminal + SqlSectionOrderOriginal.OwnedIdentitySql + "\n" + """
            SELECT TOP(@limit) id,parent_id,[order],stage_sys_src FROM dbo.systems WHERE contract_id=@id ORDER BY id;
            SELECT TOP(@limit) p.id,p.system_id,p.parent_id,p.[order],p.stage_src,p.out_of_kp
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id ORDER BY p.id;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        if (terminalTransfer)
            cmd.Parameters.Add("@max_tag_rule_bytes", SqlDbType.Int).Value = SqlPositionTransferCommand.MaxTagRuleBytes;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = EstimateDragPlan.MaxPositions + 1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var identity = SqlSectionIdentity.ReadOwned(reader, contractId, token);
        if (!reader.NextResult()) throw new InvalidDataException("Section membership is missing.");
        var sections = new List<SqlSectionOrderOriginal.Entry>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (sections.Count >= SqlSectionOrderOriginal.MaxSections)
                throw new SqlWriteDependencyException("Exact transfer section budget exceeded.");
            sections.Add(new(SqlInteger.ReadInt64(reader, 0), reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1),
                SqlInteger.ReadInt32(reader, 2), reader.IsDBNull(3) ? null : SqlInteger.ReadInt64(reader, 3)));
        }
        if (!reader.NextResult()) throw new InvalidDataException("Position membership is missing.");
        var rows = new List<Row>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count >= EstimateDragPlan.MaxPositions)
                throw new SqlWriteDependencyException("Exact transfer position budget exceeded.");
            rows.Add(new(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
                reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader, 2), SqlInteger.ReadInt32(reader, 3),
                reader.IsDBNull(4) ? null : SqlInteger.ReadInt64(reader, 4), reader.IsDBNull(5) ? null : SqlFlag.Read(reader, 5)));
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected transfer snapshot result.");
        return new(identity, sections, rows);
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies() => Identity.Dependencies()
        .Concat(Sections.SelectMany(e => new SqlWriteExpectation[] {
            new(new(SqlWriteEntity.System,e.Id,"contract_id"),SqlWriteValue.From(Identity.ContractId)),
            new(new(SqlWriteEntity.System,e.Id,"parent_id"),SqlWriteValue.From(e.ParentId)),
            new(new(SqlWriteEntity.System,e.Id,"order"),SqlWriteValue.From(e.Order)),
            new(new(SqlWriteEntity.System,e.Id,"stage_sys_src"),SqlWriteValue.From(e.StageSource)) }))
        .Concat(Rows.SelectMany(e => new SqlWriteExpectation[] {
            new(new(SqlWriteEntity.Position,e.Id,"parent_id"),SqlWriteValue.From(e.ParentId)),
            new(new(SqlWriteEntity.Position,e.Id,"stage_src"),SqlWriteValue.From(e.StageSource)),
            new(new(SqlWriteEntity.Position,e.Id,"out_of_kp"),SqlWriteValue.From(e.Outside)) }));

    private bool SameContainerScope(SqlPositionTransferOriginal other) => Identity == other.Identity &&
        Sections.SequenceEqual(other.Sections);

    internal bool SameScope(SqlPositionTransferOriginal other) =>
        SameContainerScope(other) && Rows.SequenceEqual(other.Rows);

    // System and order are the owned assignments compared against the receipt.
    // The remaining native graph must still match the original operation's scope.
    internal bool MatchesReadbackScope(SqlPositionTransferOriginal other)
    {
        if (!SameContainerScope(other) || Rows.Count != other.Rows.Count) return false;
        for (var i = 0; i < Rows.Count; i++)
        {
            var before = Rows[i];
            var current = other.Rows[i];
            if (before.Id != current.Id || before.ParentId != current.ParentId ||
                before.StageSource != current.StageSource || before.Outside != current.Outside) return false;
        }
        return true;
    }

    internal SqlPositionTransferOriginal Advance(SqlWriteReceipt receipt)
    {
        var values = receipt.Changes.ToDictionary(c => c.Target, c => c.After);
        return new(Identity, Sections, Rows.Select(e => e with {
            SystemId = values[new(SqlWriteEntity.Position,e.Id,"system_id")].Value is long id && id>0
                ? id : throw new InvalidDataException("Invalid confirmed position system."),
            Order = values[new(SqlWriteEntity.Position,e.Id,"order")].Value is int order
                ? order : throw new InvalidDataException("Invalid confirmed position order.") }));
    }
}
