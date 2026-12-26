using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    // Native work pair operands share one matcher for selected SQL readback
    // and exact carry-forward from the previous complete cohort.
    internal static bool MatchesSummarySupplierWorkCell(CostSummaryRow row,SummarySupplierWitness witness,
        SqlSectionIdentity owner,SqlNoteWriteBaseline identity,SqlPositionNumericField field,SqlWriteValue value) =>
        owner is {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,StageOf:null,AgreementId:null,BaseContractId:null} &&
        identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,NoteOwner:null,ComponentNumeric:false,EstimateScalarOnly:false,Field:"note"} &&
        identity.ProtocolEpoch==owner.ProtocolEpoch && identity.ContractId==owner.ContractId && identity.ObjectId==owner.ObjectId &&
        identity.PositionId==row.Id && identity.SystemId==witness.SystemId && identity.ObjectId==witness.ObjectId &&
        identity.Form.MatchesNative(owner.Form) && identity.Name.MatchesNative(witness.PositionName) &&
        identity.Unit.MatchesNative(witness.Unit) && identity.Form.MatchesNative(witness.Form) &&
        identity.CatalogId.MatchesNative(witness.CatalogId) &&
        field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) && row.NativeCostValues is {} raw &&
        Totals.NativeClientValues.Bits(value.Value,out var bits) &&
        (field==SqlPositionNumericField.WorkCost?raw.WorkCost:raw.WorkSell)==bits;

    // A confirmed presence change rebuilds the plain-cell map in the current
    // Snapshot. Only borrow the disjoint supplier pairs; do not copy any old
    // plain cells. The complete before/after cohort and its byte-exact work
    // operands must still pass the same proof as a supplier reassignment.
    internal static bool TryAppendUnchangedSupplierWork(CostSummaryData before,CostSummaryData after,
        IReadOnlyDictionary<long,SummarySupplierWitness> oldSuppliers,IReadOnlyDictionary<long,SummarySupplierWitness> newSuppliers,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> previous,SqlSectionIdentity owner,IReadOnlySet<string> kinds,
        ((long ContractId,long PositionId)[] Keys,(long ContractId,long PositionId)[] FactKeys) next,
        Dictionary<(long,string),SqlScopedNumericCell> destination,CancellationToken token)
    {
        if(owner.ContractId is <=0 or >int.MaxValue || next.Keys.Length+next.FactKeys.Length is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions ||
            !kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind))return false;
        var retained=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var (_,id) in next.Keys.Concat(next.FactKeys))
        {
            token.ThrowIfCancellationRequested();
            // The changed root(s) received fresh witnesses from this receipt.
            // A work row in that set, even if it looks equal, must take SQL.
            if(!oldSuppliers.TryGetValue(id,out var old) || !newSuppliers.TryGetValue(id,out var current) ||
                !ReferenceEquals(old,current))return false;
            foreach(var field in WorkPairFields)
                if(destination.ContainsKey((id,field)) || !previous.TryGetValue((id,field),out var cell) ||
                    !retained.TryAdd((id,field),cell))return false;
        }
        var prior=SummarySupplierWorkTargets(before,oldSuppliers,checked((int)owner.ContractId),false,kinds);
        if(!CanRetainSummarySupplierWorkPairs(before,after,oldSuppliers,newSuppliers,prior,next,retained,owner,token))return false;
        foreach(var pair in retained)destination.Add(pair.Key,pair.Value);
        return true;
    }

    private static readonly string[] WorkPairFields=["work_cost","work_sell"];

    // Caller has already verified the exact single own supplier receipt,
    // directory/legal selection, same complete checkpoint and unchanged
    // parent graph; this is only native capability-map reuse. The retained
    // SQL eligibility and identity budget apply only while both complete
    // ordered cohorts (including optional fact suffix) remain identical.
    internal static bool CanRetainSummarySupplierWorkPairs(CostSummaryData before,CostSummaryData after,
        IReadOnlyDictionary<long,SummarySupplierWitness> oldSuppliers,IReadOnlyDictionary<long,SummarySupplierWitness> newSuppliers,
        ((long ContractId,long PositionId)[] Keys,(long ContractId,long PositionId)[] FactKeys) prior,
        ((long ContractId,long PositionId)[] Keys,(long ContractId,long PositionId)[] FactKeys) next,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> retained,
        SqlSectionIdentity owner,CancellationToken token=default)
    {
        if(!prior.Keys.SequenceEqual(next.Keys) || !prior.FactKeys.SequenceEqual(next.FactKeys) ||
            owner is not {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,StageOf:null,AgreementId:null,BaseContractId:null})return false;
        var expected=prior.Keys.Concat(prior.FactKeys).ToArray();
        var ids=expected.Select(key=>key.PositionId).ToHashSet();
        if(expected.Length>SqlNoteWriteBaseline.MaxRefreshPositions || retained.Count!=2*expected.Length ||
            expected.Any(key=>key.ContractId!=owner.ContractId || key.PositionId<=0) || ids.Count!=expected.Length)return false;
        if(ids.Count==0)return true;
        // Reuse the existing owned ID index. A legacy/opening row source without
        // that index gets one bounded selected-ID map, not N scans per pair.
        Dictionary<long,CostSummaryRow>? Capture(IReadOnlyList<CostSummaryRow> rows)
        {
            var selected=new Dictionary<long,CostSummaryRow>(ids.Count);
            if(CostRowPreview.HasMatchingIndex(rows,PreviewRowId))
            {
                foreach(var id in ids)
                {
                    if(!CostRowPreview.TryGetUniqueById(rows,id,PreviewRowId,out var row,token))return null;
                    selected.Add(id,row);
                }
            }
            else foreach(var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if(ids.Contains(row.Id) && !selected.TryAdd(row.Id,row))return null;
            }
            return selected.Count==ids.Count?selected:null;
        }
        if(Capture(before.Rows) is not {} previousRows ||
            (ReferenceEquals(before.Rows,after.Rows)?previousRows:Capture(after.Rows)) is not {} currentRows)return false;
        foreach(var id in ids)
        {
            token.ThrowIfCancellationRequested();
            var previous=previousRows[id];var row=currentRows[id];
            if(!oldSuppliers.TryGetValue(id,out var old) || !newSuppliers.TryGetValue(id,out var current) ||
                old.ProcurementId<=0 || old.SupplierId is not >0 || current.SupplierId is not >0 ||
                !ReferenceEquals(old,current) && ((old with {SupplierId=current.SupplierId,SupplierName=current.SupplierName})!=current ||
                    !SqlWriteValue.From(old.NativeInvoiceFact).Equals(SqlWriteValue.From(current.NativeInvoiceFact))) ||
                !old.MatchesPublishedRow(previous))return false;
            bool unchanged=ReferenceEquals(old,current)&&ReferenceEquals(previous,row);
            if(!unchanged && !current.MatchesPublishedRow(row))return false;
            bool Match(SqlPositionNumericField field)=>
                retained.TryGetValue((id,SqlPositionNumericPolicy.Column(field)),out var cell) &&
                cell.Field==field && cell.FormulaEvidence.Value is null &&
                MatchesSummarySupplierWorkCell(previous,old,owner,cell.Identity,field,cell.Value) &&
                (unchanged || MatchesSummarySupplierWorkCell(row,current,owner,cell.Identity,field,cell.Value));
            if(!Match(SqlPositionNumericField.WorkCost) || !Match(SqlPositionNumericField.WorkSell))return false;
        }
        return true;
    }
}
