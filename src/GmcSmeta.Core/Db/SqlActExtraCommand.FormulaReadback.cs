namespace GmcSmeta.Core.Db;

internal sealed partial class SqlActExtraCommand
{
    // The standalone positive extra quantity editor and the dependent
    // deletion planner use physical act-line IDs. Reuse an exact current
    // quantity Snapshot if it already witnessed those IDs/owners/operands.
    // Missing/deleted IDs, unchanged headers and all other structural
    // receipt targets remain on the existing terminal SQL readback path.
    internal SqlActQuantityCommand.FormulaReadbackCoverage? ReuseFormulaReadback(long contractId,long actId,
        SqlWriteReceipt receipt,SqlActQuantityCommand.Original? fresh)
    {
        if(action!=Action.Quantity && formulaDeletion is null ||
            fresh is not {FullFormulaScope:true} || original.Header.ActId!=actId ||
            original.Header.Identity.ContractId!=contractId || fresh.Header.ActId!=actId ||
            !fresh.Header.Identity.SameNative(original.Header.Identity) ||
            fresh.FixedExtras.Select(l=>l.LineId).Distinct().Count()!=fresh.FixedExtras.Count ||
            fresh.Rows.Select(r=>r.PositionId).Distinct().Count()!=fresh.Rows.Length ||
            receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
            receipt.RequestFingerprint!=Intent.RequestFingerprint || receipt.Changes.Count!=Intent.Changes.Count)
            return null;
        var physical=new SqlActQuantityCommand.PhysicalFormulaReadback(fresh);
        var positions=new HashSet<long>(); var lines=new HashSet<long>();
        var witnessed=0;
        if(action==Action.Quantity)
        {
            var position=original.Positions.Single(p=>p.Id==positionId) with {Qty=expectedPositionQty};
            var line=original.Lines.Single(l=>l.PositionId==positionId) with {Qty=qty,Formula=quantityFormula};
            if(physical.Matches(position,line))
            {
                lines.Add(line.Id); positions.Add(position.Id); witnessed=3;
            }
        }
        else
            foreach(var edit in formulaDeletion!.Edits)
                if(edit.AfterLine is { } line && edit.AfterPosition is { } position && physical.Matches(position,line))
                {
                    lines.Add(line.Id);
                    if(position.Extra) positions.Add(position.Id);
                    witnessed+=1+(line.Formula!=edit.Before.Formula ? 1 : 0)+(position.Extra ? 1 : 0);
                }
        return witnessed==0 ? null : new(new HashSet<long>(),positions,lines,false,witnessed);
    }
}
