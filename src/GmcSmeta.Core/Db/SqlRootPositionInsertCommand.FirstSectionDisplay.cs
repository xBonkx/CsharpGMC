using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    // Detached calculation only; the journal independently authorizes the ordered IDs and live offers.
    internal sealed record FirstSectionDisplay(FirstSectionIds Candidate, EstimateDocument? Removed, CopiedRow[]? Redo)
    {
        internal bool MatchesJournal(FirstSectionIds actual,bool redoOffersCurrent) =>
            (Redo is null || redoOffersCurrent) && Candidate.SectionId==actual.SectionId &&
            Candidate.PositionIds.SequenceEqual(actual.PositionIds);
    }

    private CopiedRow[] FirstSectionRoots() => firstSectionCatalog is { } picks ?
        picks.Select(p=>(CopiedRow)new SqlCatalogCopiedRow(p.Pick,Money.FromDouble(p.Quantity))).ToArray() :
        batch!.Where(p=>p.ParentOrdinal is null).Select(p=>p.Row).ToArray();

    private static bool MatchesFirstCopy(EstimateRow row,int system,CopiedRow input,long? parent) =>
        (input is FirstFormulaCopy f ? parent is null && f.Unchanged : input is FirstChildFormulaCopy ?
            parent.HasValue : input.GetType()==typeof(CopiedRow) && PlainDisplayRoot(input)) &&
        // Components have zero sale and no SMR; a proved purchase plan is not a root sale.
        (parent.HasValue || input is FirstFormulaCopy || HasMaterialClipboardRootShape(input)) && MatchesDisplayRow(row,input,system,parent);

    private static bool FirstDisplayBasis(EstimateDocument d,IReadOnlyDictionary<long,string>? ownFormulas=null) =>
        BatchMoneyBasis(d,ownFormulas) && (d.SmrMode != "systems" || d.Totals.Smr == 0m);

    private static bool EmptyFirstDisplay(EstimateDocument d) =>
        d.Systems == 0 && d.Positions == 0 && d.Rows.Count == 0 && FirstDisplayBasis(d);

    private static bool MatchesFirstDisplayRow(EstimateRow row,int system,SqlCatalogRootPick pick,double qty) =>
        !row.IsSystem && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp && row.ParentPositionId is null &&
        row.SystemId == system && row.Name == pick.Name && row.Unit == pick.Unit && row.Qty == Money.FromDouble(qty) &&
        pick.Price.Value is double sale && row.Price == Money.FromDouble(sale) &&
        row.PurchasePrice == (pick.PurchasePrice.Value is double p ? Money.FromDouble(p) : (decimal?)null) &&
        row.Basis == "" && row.Note == "" && row.Formulas == "" && row.CostColor == "" &&
        row.AreaManual is null && row.WorkPrice is null && !EstimateStatistics.IsWorkName(row.Name);

    // The protected catalog picker or admitted plain clipboard supplies detached rows. A local negative
    // section is a calculation input, never a native identity or a replacement for the empty snapshot.
    internal static EstimateDocument? PreviewFirstCatalogMoney(EstimateDocument empty,EstimateRow heading,
        IReadOnlyList<CopiedRow> picks,IReadOnlyList<EstimateRow> drafts,bool ordinaryClipboard=false)
    {
        if (!EmptyFirstDisplay(empty) || !heading.IsSystem || heading.SystemId >= 0 || heading.Id != heading.SystemId ||
            heading.ParentSystemId.HasValue || heading.Name != SqlServerDatabase.FirstSectionName ||
            picks.Count == 0 || drafts.Count is 0 or >= SqlPositionOrderOriginal.MaxPositions) return null;
        try
        {
            var ids = new HashSet<int> {heading.SystemId};
            int i=0;
            foreach (var (pick,parent) in FlattenClipboardFamilies(picks))
            {
                if (i>=drafts.Count || drafts[i].Id >= 0 || !ids.Add(drafts[i].Id)) return null;
                if (pick is SqlCatalogCopiedRow p)
                {
                    if (ordinaryClipboard || !Admitted(p.Source.Owner) || p.Source.Owner.ContractId != empty.ContractId ||
                        !MatchesFirstDisplayRow(drafts[i],heading.SystemId,p.Source,(double)p.Quantity)) return null;
                }
                else if (!ordinaryClipboard || !MatchesFirstCopy(drafts[i],heading.SystemId,pick,parent is int at ? drafts[at].Id : null)) return null;
                i++;
            }
            if (i!=drafts.Count) return null;
            // The common calculator independently reproduces the empty contract's existing
            // transport/discount/SMR/VAT before adding any drafts; an empty КП need not cost zero.
            var result=EstimateEditPreview.TryCreate(empty with {Systems=1,Rows=[heading],
                NativeSectionOrders=null,NativeSectionSources=null,NativePositionOrders=null},drafts,[]);
            // The generic draft path round-trips SQL FLOAT once. It must still match
            // the native reader values which were just proved against the offers.
            return result is not null && result.PositionsInOrder.Count==drafts.Count &&
                !result.PositionsInOrder.Where((r,n)=>r.Qty!=drafts[n].Qty || r.Price!=drafts[n].Price ||
                    r.PurchasePrice!=drafts[n].PurchasePrice || r.WorkPrice!=drafts[n].WorkPrice).Any() ?
                result with {Statistics=EstimateReader.Statistics(result.Totals)} : null;
        }
        catch (OverflowException) { return null; }
    }

    internal FirstSectionDisplay? PrepareFirstSectionHistory(EstimateDocument document,Original shown,Guid session,
        SqlWriteExecutionResult result)
    {
        if (!CreatesFirstSection || !original.RequiresProtectedIdentity ||
            original.Identity.ContractId != document.ContractId ||
            !SqlWriteReceipt.IsConfirmed(session,Intent,result)) return null;
        try
        {
            if (RemovesRoot)
            {
                // The inverse owns the frozen ordinals. Current donor values and removal
                // markers must still be resolved together before publishing any draft.
                if (!EmptyFirstDisplay(document) || !SameOriginal(shown,original) ||
                    reverse is not { SectionId: long system,PositionIds: { } ordered } || system>int.MaxValue) return null;
                var restored=new FirstSectionIds(system,ordered);
                if (batch is not null && result.Receipt?.GeneratedIdentity is { } emitted)
                    VerifyProtectedFirstSectionIds(new(Intent),emitted,null,restored);
                return new(restored,null,FirstSectionRoots());
            }
            if (result.Receipt?.GeneratedIdentity is not { } payload ||
                document.Systems != 1 || document.Positions != FirstSectionCount || document.Rows.Count != FirstSectionCount+1 ||
                document.Rows[0] is not { IsSystem:true,ParentSystemId:null } section || section.SystemId <= 0 ||
                !SameOwner(shown,original with { SystemId=section.SystemId, Name=SqlServerDatabase.FirstSectionName }) ||
                section.Name != SqlServerDatabase.FirstSectionName || document.NativeSectionOrders?.GetValueOrDefault(section.SystemId) != 0)
                return null;
            var ids=DecodeFirstSectionIds(new(Intent),payload);
            if (section.SystemId!=ids.SectionId) return null;
            Dictionary<long,string>? ownFormulas=null;
            if (batch is not null)
                for (int i=0;i<batch.Length;i++)
                    if (batch[i].Row is FirstFormulaCopy or FirstChildFormulaCopy)
                        (ownFormulas??=new()).Add(ids.PositionIds[i],batch[i].Row.Formulas);
            if (!FirstDisplayBasis(document,ownFormulas)) return null;
            if (!Members(shown).SequenceEqual(InsertedMembers(ids.PositionIds)))
                return null;
            for (int i=0;i<FirstSectionCount;i++)
            {
                var row=document.Rows[i+1];
                if (row.Id != ids.PositionIds[i] || document.NativePositionOrders![row.Id].Order != i ||
                    document.NativePositionOrders[row.Id].Outside != false ||
                    !(batch is not null ? MatchesFirstCopy(row,section.SystemId,batch[i].Row,ExpectedClipboardParent(ids.PositionIds,i)) :
                        MatchesFirstDisplayRow(row,section.SystemId,firstSectionCatalog![i].Pick,firstSectionCatalog[i].Quantity)))
                    return null;
            }
            // Every live row was matched above to the sole section and its typed receipt.
            // Compare the published financial columns, not a classification guessed from the row name.
            if (document.RoundRows is not bool round || !EstimateDeletePreview.MatchesMoneyBasis(
                document,document.PositionsInOrder,[section],round,default,true)) return null;
            var empty=EstimateDeletePreview.Calculate(document,[],round);
            return new(ids,empty with { Systems=0, NativeSectionOrders=null,NativeSectionSources=null,NativePositionOrders=null },null);
        }
        catch (InvalidDataException) { return null; }
        catch (OverflowException) { return null; }
    }
}
