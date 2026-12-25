using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // One typed area dependency: the existing KP identity command owns the
    // selected child, its native formula key and its computed m² parent.
    internal static bool SupportsMaterialAreaQuantity(SqlEstimateIdentityOriginal source,
        CostMaterialsPosition child, CostMaterialsPosition parent) =>
        source.EstimateCells && source.Owner is { Schema32Fixture:true,Kind:"kp",Locked:false,StageOf:null,
            AgreementId:null,BaseContractId:null,AnnexNumber:"" } &&
        child is { ParentId:long root, IsAreaSummary:false, Work:false } &&
        parent is { ParentId:null, IsAreaSummary:true, Work:false } && root==parent.Id &&
        child.SystemId==parent.SystemId && !source.HasChildren(child.Id) &&
        source.Supports(child.Id,"qty") && source.Rows.TryGetValue(child.Id,out var leaf) &&
        source.Rows.TryGetValue(root,out var header) && leaf.StageSource is null &&
        header.StageSource is null && SqlEstimateIdentityOriginal.Summary(header) &&
        MatchesMaterialAreaRow(leaf,child) && MatchesMaterialAreaRow(header,parent);

    private static bool MatchesMaterialAreaRow(SqlEstimateIdentityOriginal.Row native,CostMaterialsPosition row) =>
        native.Id==row.Id && native.System==row.SystemId && native.Parent==row.ParentId &&
        native.StageSource is null && native.Outside!=true && !row.Work &&
        SqlEstimateIdentityOriginal.Summary(native)==row.IsAreaSummary &&
        (native.Name.Value as string??"")==row.Name && (native.Unit.Value as string??"")==row.Unit &&
        (native.Quantity.Value is null || native.Quantity.Value is double q && Math.Abs(q)<=(double)NumberText.MaxNumber) &&
        AreaNumber(native.Quantity)==row.Qty;

    private static decimal AreaNumber(SqlWriteValue value) =>
        value.Value is double raw ? Money.FromDouble(raw) : 0m;

    // This immutable result belongs to the actual native writer and both
    // completed owner snapshots. It is not a new edit baseline or receipt.
    internal sealed record MaterialAreaPreview(SqlEstimateIdentityCommand Command,
        EstimateDocument Basis, CostMaterialsData Materials, EstimateDocument Image);

    internal MaterialAreaPreview? PreviewMaterialAreaQuantity(EstimateDocument basis,
        CostMaterialsData materials,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (field!="qty" || selected is not [var child] || summaryParents.Count!=1 ||
            basis.Locked || materials.Locked || basis.MoneyFromStages || basis.RoundRows is not bool roundRows ||
            basis.ContractId!=original.Owner.ContractId || basis.Form!=original.Owner.Form ||
            basis.Totals.Id!=basis.ContractId || basis.Totals.Transport!=materials.TransportAmount ||
            basis.Positions!=original.Rows.Count) return null;
        long parent=summaryParents.Single();
        var family=new Dictionary<long,CostMaterialsPosition>();
        foreach(var row in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if(row.ParentId is long owner && owner!=parent && before.ContainsKey(owner))return null;
            if(row.Id!=parent && row.ParentId!=parent && !before.ContainsKey(row.Id))continue;
            if(!before.TryGetValue(row.Id,out var native) || !MatchesMaterialAreaRow(native,row) ||
                row.Id!=parent && (row.ParentId!=parent || row.SystemId!=before[parent].System) ||
                !family.TryAdd(row.Id,row))return null;
        }
        if(family.Count!=before.Count || !family.TryGetValue(parent,out var root) ||
            !family.TryGetValue(child,out var leaf) || !SupportsMaterialAreaQuantity(original,leaf,root))return null;
        var positions=new List<EstimateRow>();
        var sections=new List<EstimateRow>();
        var seen=new HashSet<long>();
        var projected=new List<EstimateRow>(basis.Rows.Count);
        foreach(var row in basis.Rows)
        {
            token.ThrowIfCancellationRequested();
            if(row.IsSystem)
            {
                sections.Add(row);projected.Add(row);continue;
            }
            if(!EstimateDeletePreview.MatchesPositionSlot(basis,row,positions.Count))return null;
            positions.Add(row);
            if(!family.TryGetValue(row.Id,out var material))
            {
                if(row.ParentPositionId is int owner && before.ContainsKey(owner))return null;
                projected.Add(row);continue;
            }
            var native=before[row.Id];var next=after[row.Id];
            if(!seen.Add(row.Id) || row.OutOfKp || row.IsSub!=material.ParentId.HasValue ||
                row.ParentPositionId!=material.ParentId || row.SystemId!=material.SystemId ||
                row.Name!=material.Name || row.Unit!=material.Unit || row.Qty!=material.Qty ||
                row.Price!=material.Price || row.PurchasePrice!=material.Plan ||
                row.IsAreaSummary!=material.IsAreaSummary || !native.Manual.MatchesNative(row.AreaManual) ||
                (native.Formulas.Value as string??"")!=row.Formulas) return null;
            var qty=AreaNumber(next.Quantity);
            projected.Add(qty==row.Qty ? row : row with {Qty=qty,Amount=Money.Amount(qty,row.Price)});
        }
        if(seen.Count!=before.Count || positions.Count!=basis.Positions ||
            positions.Select(p=>p.Id).Distinct().Count()!=positions.Count ||
            sections.Count!=basis.Systems || sections.Select(s=>s.SystemId).Distinct().Count()!=sections.Count) return null;
        var systemIds=sections.Select(s=>s.SystemId).ToHashSet();
        if(positions.Any(p=>!systemIds.Contains(p.SystemId)) ||
            sections.Any(s=>!EstimateDeletePreview.HasKnownSectionParent(s,systemIds.Contains)))return null;
        // Reuse the canonical complete document calculation, including the
        // parent as a billable root and excluding its component contributions.
        if(!EstimateDeletePreview.MatchesMoneyBasis(basis,positions,sections,roundRows,token))return null;
        return new(this,basis,materials,EstimateDeletePreview.Calculate(basis,projected,roundRows,token));
    }
}
