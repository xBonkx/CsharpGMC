using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlActQuantityCommand
{
    internal sealed record ExtraReadbackOwner(long SystemId,SqlWriteValue Quantity);
    internal sealed record FormulaReadbackCoverage(IReadOnlySet<long> OrdinaryPositions,
        IReadOnlySet<long> ExtraPositions,IReadOnlySet<long> ExtraLines,bool PositionalSmr,int Count);

    // Existing native complete-graph SELECT also returns physical owners.
    // Share their exact operand test with the separate selected-extra writer.
    internal sealed class PhysicalFormulaReadback(Original fresh)
    {
        private readonly Dictionary<long,FixedExtra> extras=fresh.FixedExtras.ToDictionary(x=>x.LineId);
        private readonly Dictionary<long,Row> rows=fresh.Rows.ToDictionary(x=>x.PositionId);

        internal bool Matches(SqlActExtraCommand.Position position,SqlActExtraCommand.Line line)
        {
            if(position.Extra)
                return fresh.ExtraReadbackOwners?.TryGetValue(position.Id,out var owner)==true &&
                    owner.SystemId==position.SystemId && owner.Quantity.MatchesNative(position.Qty) &&
                    extras.TryGetValue(line.Id,out var extra) && extra.MatchesNativeLine(line);
            return fresh.OrdinaryReadbackLineIds?.GetValueOrDefault(position.Id)==line.Id &&
                rows.TryGetValue(position.Id,out var row) && row.SystemId==position.SystemId &&
                row.Quantity.MatchesNative(line.Qty) && row.Formula==line.Formula &&
                SameNativeAmount(row.HistoricalPrice??(double)row.Price.Value!,line.Price) &&
                SameNativeAmount(row.HistoricalWorkPrice??(double)row.WorkPrice.Value!,line.WorkPrice);
        }
    }

    // Every existing complete formula writer uses this same Snapshot graph,
    // including the inverse. Reuse its native row/rate operands rather than
    // issuing another logical-position SELECT for already-read formulas.
    // The remaining receipt targets (physical disappearance, manual charges,
    // incomplete evidence) retain the old SQL path.
    internal FormulaReadbackCoverage? ReuseFormulaReadback(long contractId,long actId,SqlWriteReceipt receipt,Original? fresh)
    {
        var h=original.Header;
        if(!original.FullFormulaScope || !OwnReceipt(receipt) || fresh is not {FullFormulaScope:true} ||
            original.Rows.Length>MaxFormulaRows || fresh.Rows.Length!=original.Rows.Length ||
            h.ActId!=actId || h.Identity.ContractId!=contractId || fresh.Header.ActId!=actId ||
            !fresh.Header.Identity.SameNative(h.Identity) || fresh.Header.Identity.Signed ||
            fresh.AllowExtraFinancialMetadata!=original.AllowExtraFinancialMetadata ||
            fresh.AllowChildStage!=original.AllowChildStage ||
            fresh.Header.ExtraFinancialStorageDigest!=h.ExtraFinancialStorageDigest ||
            fresh.Header.OrdinaryInitialSignedPeer!=h.OrdinaryInitialSignedPeer ||
            !fresh.OtherLines.SequenceEqual(original.OtherLines) ||
            !fresh.FixedExtras.SequenceEqual(ExpectedExtras(original,extraPlan))) return null;

        var after=receipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
        var ordinary=new HashSet<long>(); var extraPositions=new HashSet<long>(); var extraLines=new HashSet<long>();
        var witnessed=0;
        for(var i=0;i<original.Rows.Length;i++)
        {
            var before=original.Rows[i]; var row=fresh.Rows[i];
            if(before.ActId!=actId || row.Target!=before.Target || row.SystemId!=before.SystemId ||
                !row.Price.Equals(before.Price) || !row.WorkPrice.Equals(before.WorkPrice) || !row.Limit.Equals(before.Limit) ||
                !after.TryGetValue(before.Target,out var quantity) || !quantity.Equals(row.Quantity) ||
                !after.TryGetValue(before.FormulaTarget,out var expression) || !expression.MatchesNative(row.Formula) ||
                !MatchReadbackRates(before,row,after,false,ref witnessed) || !ordinary.Add(row.PositionId)) return null;
            witnessed+=2;
        }
        // The authoritative reader has already validated formula source scope.
        // No re-parsing or calculator: the receipt binds every stored expression
        // and native operand. Check positional SMR only when it was journaled.
        var smr=original.PositionalSmr is not null &&
            after.TryGetValue(original.SmrTarget,out var work) && work.Equals(fresh.PositionalSmr);
        if(original.PositionalSmr is null && fresh.PositionalSmr is not null ||
            original.PositionalSmr is not null && !smr) return null;
        if(smr) witnessed++;

        // A surviving extra is already present in the fixed-extra SELECT,
        // even if its own @formula was replaced by a literal and ReadRows no
        // longer needs its full linked evidence. Reuse that exact native
        // owner/aggregate plus the matched physical line and historical rates.
        // An absent FixedExtra means only "not in this act"; never infer
        // deletion of either physical ID from this result.
        if(extraPlan is null && !SqlActExtraCommand.SameFormulaEvidence(fresh.LinkedExtraEvidence,original.LinkedExtraEvidence))
            return null;
        if(extraPlan is not null)
        {
            var physical=new PhysicalFormulaReadback(fresh);
            foreach(var edit in extraPlan.Edits)
            {
                if(edit.AfterLine is not { } line || edit.AfterPosition is not { } position ||
                    !physical.Matches(position,line)) continue;
                extraLines.Add(line.Id);
                extraPositions.Add(position.Id);
                witnessed+=1+(line.Formula!=edit.Before.Formula ? 1 : 0)+(position.Extra ? 1 : 0);
            }
        }
        return new(ordinary,extraPositions,extraLines,smr,witnessed);
    }

    internal bool CanReuseEntireFormulaReceipt(FormulaReadbackCoverage coverage,SqlWriteReceipt receipt)=>
        coverage.Count==receipt.Changes.Count && !RequiresTerminalGraph &&
        original.Header.Identity is {Signed:false,Form:"",DocumentKind:"main",BaseContractId:null,
            SpecialForm:null,ExplicitGroup:null,GroupFingerprint:null,LinkedInitialNet:null,GrossAdjustmentCents:0} &&
        !original.HasManualFinancialSettings;
}
