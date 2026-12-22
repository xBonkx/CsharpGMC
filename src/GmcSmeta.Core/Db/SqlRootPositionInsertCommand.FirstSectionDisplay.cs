using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    internal sealed record FirstSectionDisplay(EstimateDocument? Removed, CopiedRow[]? Redo);

    private static bool FirstDisplayBasis(EstimateDocument d) =>
        BatchMoneyBasis(d) && (d.SmrMode != "systems" || d.Totals.Smr == 0m);

    private static bool EmptyFirstDisplay(EstimateDocument d) =>
        d.Systems == 0 && d.Positions == 0 && d.Rows.Count == 0 && FirstDisplayBasis(d);

    private static bool MatchesFirstDisplayRow(EstimateRow row,int system,SqlCatalogRootPick pick,double qty) =>
        !row.IsSystem && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp && row.ParentPositionId is null &&
        row.SystemId == system && row.Name == pick.Name && row.Unit == pick.Unit && row.Qty == Money.FromDouble(qty) &&
        pick.Price.Value is double sale && row.Price == Money.FromDouble(sale) &&
        row.PurchasePrice == (pick.PurchasePrice.Value is double p ? Money.FromDouble(p) : (decimal?)null) &&
        row.Basis == "" && row.Note == "" && row.Formulas == "" && row.CostColor == "" &&
        row.AreaManual is null && row.WorkPrice is null && !EstimateStatistics.IsWorkName(row.Name);

    // Only the protected catalog picker supplies these detached rows. A local negative
    // section is a calculation input, never a native identity or a replacement for the empty snapshot.
    internal static EstimateDocument? PreviewFirstCatalogMoney(EstimateDocument empty,EstimateRow heading,
        IReadOnlyList<CopiedRow> picks,IReadOnlyList<EstimateRow> drafts)
    {
        if (!EmptyFirstDisplay(empty) || !heading.IsSystem || heading.SystemId >= 0 || heading.Id != heading.SystemId ||
            heading.ParentSystemId.HasValue || heading.Name != SqlServerDatabase.FirstSectionName ||
            picks.Count is 0 or >= SqlPositionOrderOriginal.MaxPositions || picks.Count != drafts.Count) return null;
        try
        {
            var ids = new HashSet<int> {heading.SystemId};
            for (int i=0;i<drafts.Count;i++)
                if (picks[i] is not SqlCatalogCopiedRow p || !Admitted(p.Source.Owner) ||
                    p.Source.Owner.ContractId != empty.ContractId || drafts[i].Id >= 0 || !ids.Add(drafts[i].Id) ||
                    !MatchesFirstDisplayRow(drafts[i],heading.SystemId,p.Source,(double)p.Quantity)) return null;
            // The common calculator independently reproduces the empty contract's existing
            // transport/discount/SMR/VAT before adding any drafts; an empty КП need not cost zero.
            var result=EstimateEditPreview.TryCreate(empty with {Systems=1,Rows=[heading],
                NativeSectionOrders=null,NativeSectionSources=null,NativePositionOrders=null},drafts,[]);
            // The generic draft path round-trips SQL FLOAT once. It must still match
            // the native reader values which were just proved against the offers.
            return result is not null && result.PositionsInOrder.Count==drafts.Count &&
                !result.PositionsInOrder.Where((r,i)=>r.Qty!=drafts[i].Qty || r.Price!=drafts[i].Price).Any() ? result : null;
        }
        catch (OverflowException) { return null; }
    }

    internal FirstSectionDisplay? PreviewFirstSectionHistory(EstimateDocument document,Original shown,Guid session,
        SqlWriteExecutionResult result,FirstSectionIds ids,bool redoOffersCurrent)
    {
        if (firstSectionCatalog is not { Count: > 0 } picks || !original.RequiresProtectedIdentity ||
            !FirstDisplayBasis(document) || original.Identity.ContractId != document.ContractId ||
            ids.SectionId is <= 0 or > int.MaxValue || ids.PositionIds.Count != picks.Count ||
            !SqlWriteReceipt.IsConfirmed(session,Intent,result)) return null;
        try
        {
            if (RemovesRoot)
            {
                // Undo's own intent pins the ordered section/row IDs. Its durable deletion
                // markers and current catalog donors were read together by the history resolver.
                if (!redoOffersCurrent || !EmptyFirstDisplay(document) || !SameOriginal(shown,original) ||
                    reverse is not { PositionIds: { } ordered } || reverse.SectionId != ids.SectionId || !ordered.SequenceEqual(ids.PositionIds)) return null;
                return new(null,picks.Select(p=>(CopiedRow)new SqlCatalogCopiedRow(p.Pick,Money.FromDouble(p.Quantity))).ToArray());
            }
            if (result.Receipt?.GeneratedIdentity is not { } payload ||
                !SameOwner(shown,original with { SystemId=ids.SectionId, Name=SqlServerDatabase.FirstSectionName }) ||
                document.Systems != 1 || document.Positions != picks.Count || document.Rows.Count != picks.Count+1 ||
                document.Rows[0] is not { IsSystem:true,ParentSystemId:null } section || section.SystemId != ids.SectionId ||
                section.Name != SqlServerDatabase.FirstSectionName || document.NativeSectionOrders![section.SystemId] != 0)
                return null;
            VerifyProtectedFirstSectionIds(new(Intent),payload,null,ids);
            if (!Members(shown).SequenceEqual(ids.PositionIds.Select((id,i)=>new SqlSectionOrderOriginal.Entry(id,null,i,null,false)).OrderBy(e=>e.Id)))
                return null;
            for (int i=0;i<picks.Count;i++)
            {
                var row=document.Rows[i+1];
                if (row.Id != ids.PositionIds[i] || document.NativePositionOrders![row.Id].Order != i ||
                    document.NativePositionOrders[row.Id].Outside != false ||
                    !MatchesFirstDisplayRow(row,section.SystemId,picks[i].Pick,picks[i].Quantity))
                    return null;
            }
            var empty=EstimateDeletePreview.TryCreate(document,ids.PositionIds);
            return empty?.Rows is [{ IsSystem:true,Amount:0m }] && empty.Positions == 0
                ? new(empty with { Systems=0, Rows=[], NativeSectionOrders=null,NativeSectionSources=null,NativePositionOrders=null },null) : null;
        }
        catch (InvalidDataException) { return null; }
        catch (OverflowException) { return null; }
    }
}
