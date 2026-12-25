using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial record AcceptedMoneyImage
{
    // Procurement facts are not estimate price inputs. Keep the actual native
    // invoice changes separate from position/contract money and from PLAN.
    private (CostMaterialsData Source, IReadOnlyDictionary<long, (CostMaterialsPosition Before, CostMaterialsPosition After)> Rows)? MaterialFacts { get; init; }
    private SqlWritePreparedCommand? MaterialFactsWriter { get; init; }
    internal bool HasMaterialFacts => MaterialFacts.HasValue;
    internal bool HasDiscountFacts => HasMaterialFacts && DiscountWriter is not null;
    private static IEnumerable<long> FactSummaryIds(IReadOnlyDictionary<long, (CostMaterialsPosition Before, CostMaterialsPosition After)> rows) =>
        rows.Values.Select(p => p.Before.ParentId ?? p.Before.Id);
    internal IEnumerable<long> AffectedSummaryIds => (MaterialFacts is { } facts ? FactSummaryIds(facts.Rows) : Enumerable.Empty<long>())
        .Concat(Positions.Values.Select(p => (long)(p.Before.ParentPositionId ?? p.Before.Id)));
    internal IEnumerable<long> AffectedMaterialIds => (MaterialFacts is { } facts ? facts.Rows.Keys : Enumerable.Empty<long>()).Concat(Positions.Keys);

    // The existing discount/invoice lane has admitted a disjoint first positive
    // fact on this same native Materials snapshot. Preserve both immutable
    // postimages; neither is an editable or journal original for the other.
    internal AcceptedMoneyImage? WithFirstInvoice(SqlWritePreparedCommand prefix,SqlWritePreparedCommand next,
        SqlProcurementFieldOriginal fact,CostMaterialsData source,
        IReadOnlyDictionary<long,CostMaterialsPosition> before,IReadOnlyDictionary<long,CostMaterialsPosition> after,
        SqlWriteValue nativePlan,CancellationToken token)
    {
        if (HasMaterialFacts || before.Count!=1 || !before.TryGetValue(fact.PositionId,out var row) ||
            !after.TryGetValue(fact.PositionId,out var projected) ||
            !AllowsFirstInvoice(prefix,next,fact,row,projected,nativePlan) ||
            FromMaterialFacts(Basis,source,next,new Dictionary<long,SqlProcurementFieldOriginal>{{fact.PositionId,fact}},before,after,token)
                is not {} invoice) return null;
        return this with {MaterialFacts=invoice.MaterialFacts,MaterialFactsWriter=next};
    }

    private AcceptedMoneyImage WithoutFacts() => this with {MaterialFacts=null,MaterialFactsWriter=null};

    private bool FactCheckpointMatches(string nonce,Guid session,SqlWriteFeedCursor floor,IReadOnlySet<string>? kinds) =>
        !HasDiscountFacts || MaterialFactsWriter is {} fact && fact.FixtureNonce==nonce &&
            fact.Intent.ClientSessionId==session && fact.Intent.ProtocolEpoch==floor.ProtocolEpoch &&
            kinds?.Contains(fact.Intent.Kind)==true;

    internal static AcceptedMoneyImage? FromMaterialFacts(EstimateDocument basis, CostMaterialsData source,
        SqlWritePreparedCommand writer, IReadOnlyDictionary<long, SqlProcurementFieldOriginal> originals,
        IReadOnlyDictionary<long, CostMaterialsPosition> before, IReadOnlyDictionary<long, CostMaterialsPosition> after,
        CancellationToken token)
    {
        if (basis.Totals.Kind != "kp" || basis.Totals.Id != basis.ContractId || basis.Locked || basis.MoneyFromStages || source.Locked || source.TransportAmount != basis.Totals.Transport ||
            writer.Adapter is not SqlProcurementFieldCommand { IsMaterialInvoiceFact: true, Field: SqlProcurementField.FactCost } command ||
            !ReferenceEquals(command.Intent, writer.Intent) || command.ContractId != basis.ContractId || command.FixtureNonce is null ||
            writer.Intent.Changes.Count != before.Count || after.Count != before.Count || before.Count == 0) return null;
        var changes = writer.Intent.Changes.ToDictionary(c => c.Target);
        var views = new Dictionary<long, (CostMaterialsPosition Before, CostMaterialsPosition After)>();
        var ids = before.Keys.ToHashSet();
        foreach (var row in CostRowPreview.IndexedCandidatesOrAll(source.Positions, ids, static p => p.Id))
        {
            token.ThrowIfCancellationRequested();
            if (!before.TryGetValue(row.Id, out var old)) continue;
            if (!ReferenceEquals(row, old) || row is not { NativeProcurementId: long procurement, Work: false, IsAreaSummary: false } ||
                !after.TryGetValue(row.Id, out var next) || !originals.TryGetValue(row.Id, out var original) ||
                original.PositionId != row.Id || original.ProcurementId != procurement || original.NativeParentId != row.ParentId ||
                original.ContractId != basis.ContractId || original.Identity.SystemId != row.SystemId || original.DocumentLocked ||
                !SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(original) && !SqlProcurementFieldCommand.IsMaterialComponentInvoiceFactOriginal(original) ||
                original.ProtocolEpoch != writer.Intent.ProtocolEpoch ||
                !original.Identity.Name.MatchesNative(row.Name) || !original.Identity.Unit.MatchesNative(row.Unit) ||
                !original.Dependencies().All(e => writer.Intent.Expectations.Contains(e)) ||
                !changes.Remove(original.Target("cost_price"), out var change) || !original.Value.Equals(change.Expected) ||
                !Decode(change.Expected, out var previous) || previous != row.Fact || !Decode(change.Desired, out var fact) ||
                next != (row with { Fact = fact }) || !views.TryAdd(row.Id, (row, next))) return null;
        }
        if (views.Count != before.Count || changes.Count != 0) return null;
        return new(basis, basis, new Dictionary<long, (EstimateRow, EstimateRow)>(), [], writer.Intent.Changes.ToArray())
        { MaterialFacts = (source, views), MaterialFactsWriter = writer };
    }

    private CostMaterialsData? ProjectMaterialFacts(CostMaterialsData source, CancellationToken token)
    {
        if (MaterialFacts is not { } facts || !ReferenceEquals(facts.Source, source)) return null;
        token.ThrowIfCancellationRequested();
        return MaterialsProjection.PreviewRows(source, facts.Rows.Keys.ToHashSet(), row => facts.Rows[row.Id].After);
    }

    private CostSummaryData? ProjectMaterialFactsSummary(CostSummaryData source, CostMaterialsData? materials, CancellationToken token)
    {
        if (MaterialFacts is not { } facts || !ReferenceEquals(facts.Source, materials) ||
            source.DocumentTotals != Basis.Totals || source.SmrContract != Basis.Totals.Smr ||
            Basis.RoundRows is bool roundRows && source.RoundClientRows != roundRows ||
            source.RowRounding is { } rule && Basis.RowRounding != rule) return null;
        var touched = FactSummaryIds(facts.Rows).ToHashSet();
        var parents = facts.Rows.Values.Where(p => p.Before.ParentId.HasValue).Select(p => p.Before.ParentId!.Value).ToHashSet();
        // The Summary reader accumulates component costs in SQL order, with
        // rounding after each contribution. Use its same accumulator and the
        // entire proven sibling membership, not a subtraction of rounded totals.
        var roots = facts.Source.Positions.Where(p=>p.ParentId is null && touched.Contains(p.Id)).ToDictionary(p=>p.Id);
        var children = facts.Source.Positions.Where(p => p.ParentId is long parent && parents.Contains(parent))
            .GroupBy(p=>p.ParentId!.Value).ToDictionary(g=>g.Key,g=>new Queue<CostMaterialsPosition>(g));
        var oldCosts = new SqlServerCostSummary.SummaryComponentCosts();
        var newCosts = new SqlServerCostSummary.SummaryComponentCosts();
        var components = source.PlanComponents.ToArray();
        for (var i = 0; i < components.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var member = components[i];
            if (!parents.Contains(member.Parent)) continue;
            if (!children.TryGetValue(member.Parent,out var siblings) || !siblings.TryDequeue(out var leaf) ||
                leaf.Id != member.Id || leaf.SystemId != member.System ||
                leaf.NativeProcurementId != member.Procurement || leaf.Fact.HasValue != member.Fact) return null;
            var next = facts.Rows.TryGetValue(leaf.Id, out var change) ? change.After : leaf;
            if (leaf.UnitCost is decimal oldCost) oldCosts.Add(member.Parent, leaf.Qty, oldCost);
            if (next.UnitCost is decimal newCost) newCosts.Add(member.Parent, next.Qty, newCost);
            components[i] = member with { Fact = next.Fact.HasValue };
        }
        if (children.Values.Any(q=>q.Count!=0)) return null;
        var rows = new Dictionary<long, CostSummaryRow>();
        foreach (var row in CostRowPreview.IndexedCandidatesOrAll(source.Rows, touched, SqlServerCostSummary.PreviewRowId))
        {
            token.ThrowIfCancellationRequested();
            if (!touched.Contains(row.Id)) continue;
            if (!roots.TryGetValue(row.Id,out var old) || old.Work || old.IsAreaSummary || row.Work ||
                row.SystemId != old.SystemId || row.Name != old.Name || row.Unit != old.Unit || row.Supplier != old.Supplier ||
                row.Qty != old.Qty || row.UPrice != old.Price || !row.ProcurementIdentityKnown || row.NativeProcurementId != old.NativeProcurementId ||
                row.Plan != old.Plan || row.FactPrice != old.Fact || row.Fact != old.Fact.HasValue || row.UCost != old.UnitCost ||
                !Totals.NativeClientValues.CompatibleSale(row.NativeSaleValues,old.NativeSaleValues)) return null;
            var next = facts.Rows.TryGetValue(row.Id,out var pair)
                ? row with { Fact = pair.After.Fact.HasValue, FactPrice = pair.After.Fact, UCost = pair.After.UnitCost } : row;
            var component = row.ComponentCost;
            if (parents.Contains(row.Id))
            {
                var prior = oldCosts.For(row.Id);
                if (row.ComponentCost != (prior ?? 0m) || row.Kids != prior.HasValue) return null;
                var updated = newCosts.For(row.Id);
                component = updated ?? 0m;
                next = next with { ComponentCost = component, Kids = updated.HasValue };
            }
            if (!rows.TryAdd(row.Id, SqlServerCostSummary.FinalizeRow(next with { MCost = component }, roundClientRows: source.RoundClientRows))) return null;
        }
        if (rows.Count != touched.Count || SqlServerCostSummary.OverlaySummaryMoney(source, [rows], CostMissingPrice.None,
                out _, token) is not { } result) return null;
        return result with { PlanComponents = components, Origin = null };
    }
}
