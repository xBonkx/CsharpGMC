using System.IO;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Private, ephemeral retention metadata. The native command/result still
    // own history, and these certificates are never permission for an editor,
    // a SQL command, an inverse, or a journal reconciliation.
    private sealed record LinkedMixedHistoryOwner(SqlSectionIdentity Native,Guid Session,string Nonce,string Connection);
    private sealed record LinkedMixedHistoryCertificate(LinkedMixedHistoryOwner Owner,
        SqlLinkedMixedHistoryReceiptProof Proof,SqlWriteReceipt Receipt);
    private readonly Dictionary<SqlWritePreparedCommand,LinkedMixedHistoryCertificate> _linkedMixedHistory=new(ReferenceEqualityComparer.Instance);

    private LinkedMixedHistoryOwner? CurrentLinkedMixedHistoryOwner()
    {
        if(_detached||_estimate is not {Locked:false,MoneyFromStages:true} document||
            _scopedCursor is not {IsPartial:false} cursor||_scopedEstimateIdentity is not {} identity||
            _scopedEstimateFinancial is not {} basis||!ReferenceEquals(cursor,_scopedIdentityCursor)||
            !ReferenceEquals(cursor,basis.Cursor)||_scopedReadNonce is not {} nonce||
            identity.Nonce!=nonce||basis.Original.FixtureNonce!=nonce||identity.Owner!=basis.Original.Identity||
            identity.Owner is not {Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null} owner||
            owner.ContractId!=document.ContractId||owner.ContractId!=_contractId||owner.ObjectId!=_objectId||
            owner.ProtocolEpoch!=cursor.ProtocolEpoch)return null;
        return new(owner,_scopedSession,nonce,_sqlConnectionString);
    }

    private bool ExactMixedHistoryIntent(LinkedMixedHistoryOwner owner,SqlWritePreparedCommand command,SqlWriteExecutionResult result)=>
        command.FixtureNonce==owner.Nonce&&command.Intent.AtomicGroupId is null&&
        ScopedQueueIntentCurrent(command,owner.Connection,owner.Nonce,owner.Native.ProtocolEpoch)&&
        SqlWriteReceipt.IsConfirmed(owner.Session,command.Intent,result)&&
        result.Receipt!.Changes.SequenceEqual(command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));

    private SqlLinkedMixedHistoryReceiptProof? LinkedMixedTypedProof(LinkedMixedHistoryOwner owner,SqlWritePreparedCommand command,SqlWriteReceipt receipt)=>
        command.Adapter switch
        {
            SqlFinancialGraphCommand graph when ReferenceEquals(command.Intent,graph.Intent)=>graph.LinkedMixedHistoryProof(owner.Native,owner.Nonce,receipt),
            SqlEstimateIdentityCommand identity when ReferenceEquals(command.Intent,identity.Intent)&&_scopedEstimateIdentity is {} shown=>identity.LinkedMixedHistoryProof(shown,owner.Native,owner.Nonce,receipt),
            _=>null
        };

    private bool ExactMixedHistoryCollector(SqlWritePreparedCommand prepared,SqlWriteExecutionResult confirmed,
        ScopedCellBurst? burst,ScopedCellInput? item)=>
        burst is not null&&item is not null&&ScopedCellBurstCurrent(burst,readingOwn:true)&&
        burst.Next>0&&burst.Next<=burst.Accepted.Count&&ReferenceEquals(burst.Accepted[burst.Next-1],item)&&
        ReferenceEquals(item.Command,prepared)&&item.Completion.IsCompletedSuccessfully&&
        ReferenceEquals(item.Completion.Result.ScopedResult,confirmed)&&item.ConfirmedReceipt is null;

    // This generic note adapter is eligible ONLY for the exact adopted linked
    // quantity→note handoff. Its target and role come from that native
    // transfer, not from an arbitrary note or a text-looking receipt.
    private SqlLinkedMixedHistoryReceiptProof? LinkedTransferredNoteProof(SqlWritePreparedCommand prepared,SqlWriteReceipt receipt,
        ScopedCellBurst burst,ScopedCellInput item,LinkedMixedHistoryOwner owner)
    {
        if(burst is not {AddressedPurchaseLane:true,CompanyRows:{} roots,DeferredLinkedNoteTransfer:{} transfer}||
            item.Field!="note"||roots.Count!=1||!roots.Contains(item.Id)||transfer.Tail.Source.Id!=item.Id||
            transfer.Tail.Session!=owner.Session||transfer.Tail.Burst.Nonce!=owner.Nonce||transfer.Tail.Burst.Connection!=owner.Connection||
            transfer.Native.NoteOwner!=owner.Native||!transfer.Native.IsIndependentCompanyRootNote||!transfer.Owner()||
            prepared.Adapter is not SqlSchema32NoteCommand note||!ReferenceEquals(prepared.Intent,note.Intent)||
            receipt.Changes is not [var delta]||delta.Target!=new SqlWriteTarget(SqlWriteEntity.Position,item.Id,"note")||
            !delta.Before.Equals(transfer.Native.OriginalNote)||!delta.After.Equals(transfer.Tail.Desired)||
            _scopedEstimateFinancial is not {} basis||AddressedInputTarget(basis,prepared)!=item.Id||
            basis.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(item.Id) is not [var copy]||copy!=transfer.Tail.Copy)return null;
        return new(LinkedMixedHistorySuffix.Kind.Text,delta.Target,"linked-note",Copy:copy);
    }

    private LinkedMixedHistoryCertificate? CertifyMixedHistoryForward(SqlWritePreparedCommand prepared,SqlWriteExecutionResult confirmed,
        bool stageBurst,bool cellBurst,bool recovered,ScopedCellBurst? burst,ScopedCellInput? item)
    {
        // Do not infer a forgotten acceptance from an F5 or uncertain FIFO
        // repair. Typed normal dispatch is already a confirmed exact command.
        if(stageBurst||recovered||confirmed.AlreadyRecorded||CurrentLinkedMixedHistoryOwner() is not {} owner||
            !ExactMixedHistoryIntent(owner,prepared,confirmed)||cellBurst&&!ExactMixedHistoryCollector(prepared,confirmed,burst,item))return null;
        var receipt=confirmed.Receipt!;
        var proof=LinkedMixedTypedProof(owner,prepared,receipt);
        if(proof is null&&cellBurst&&burst is not null&&item is not null)
            proof=LinkedTransferredNoteProof(prepared,receipt,burst,item,owner);
        return proof is null?null:new(owner,proof,receipt);
    }

    private LinkedMixedHistoryCertificate? CertifyMixedHistoryInverse(
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous,
        SqlWritePreparedCommand prepared,SqlWriteExecutionResult confirmed)
    {
        if(CurrentLinkedMixedHistoryOwner() is not {} owner||
            !_linkedMixedHistory.TryGetValue(previous.Command,out var certificate)||certificate.Owner!=owner||
            !ReferenceEquals(certificate.Receipt,previous.Result.Receipt)||
            !ExactMixedHistoryIntent(owner,previous.Command,previous.Result)||!ExactMixedHistoryIntent(owner,prepared,confirmed)||
            prepared.Intent.OperationId==previous.Command.Intent.OperationId||
            !confirmed.Receipt!.Changes.SequenceEqual(certificate.Receipt.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.After,c.Before))))return null;

        var old=certificate.Proof;
        var proof=LinkedMixedTypedProof(owner,prepared,confirmed.Receipt);
        // A generic note inverse may inherit only the source's exact proven
        // transferred role. Still require the current native note/pair and
        // ordinary inverse adapter's own dependency proof.
        if(proof is null&&old.Role=="linked-note"&&old.Copy is long copy&&
            prepared.Adapter is SqlSchema32NoteCommand note&&ReferenceEquals(prepared.Intent,note.Intent)&&
            confirmed.Receipt.Changes is [var delta]&&delta.Target==old.Target&&
            _scopedEstimateFinancial is {} basis&&AddressedInputTarget(basis,prepared)==old.Target.Id&&
            _scopedCells?.Notes.TryGetValue(old.Target.Id,out var native)==true&&native.IsIndependentCompanyRootNote&&
            native.NoteOwner==owner.Native&&delta.Before.Equals(native.OriginalNote)&&
            basis.Original.Graph.CachedLinkedTopology is {} topology&&topology.Incoming(old.Target.Id) is [var currentCopy]&&currentCopy==copy)
            proof=old;
        if(proof is null||proof.Category!=old.Category||proof.Target!=old.Target||proof.Role!=old.Role||
            proof.Copy!=old.Copy||proof.PairDigest!=old.PairDigest||
            proof.CatalogBefore!=old.CatalogAfter||proof.CatalogAfter!=old.CatalogBefore)return null;
        return new(owner,proof,confirmed.Receipt);
    }

    private LinkedMixedHistoryCertificate? TryMixedHistoryCertificate(SqlWritePreparedCommand prepared,SqlWriteExecutionResult confirmed,
        int direction,bool stageBurst,bool cellBurst,bool recovered,ScopedCellBurst? burst,ScopedCellInput? item,
        List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> source)
    {
        // Recovery never acquires or moves a certificate, in either direction.
        if(recovered||confirmed.AlreadyRecorded)return null;
        // Metadata failure cannot make a confirmed SQL mutation look failed.
        // Fall back to the unchanged ordinary/compact history policy.
        try
        {
            return direction==0?CertifyMixedHistoryForward(prepared,confirmed,stageBurst,cellBurst,recovered,burst,item):
                source.Count!=0?CertifyMixedHistoryInverse(source[^1],prepared,confirmed):null;
        }
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or InvalidDataException or OverflowException)
        {return null;}
    }

    private int MixedLinkedHistorySuffixCount(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> history)
    {
        if(CurrentLinkedMixedHistoryOwner() is not {} owner)return 0;
        return LinkedMixedHistorySuffix.Count(history,owner,step=>
            _linkedMixedHistory.TryGetValue(step.Command,out var proof)&&ReferenceEquals(proof.Receipt,step.Result.Receipt)&&
            ExactMixedHistoryIntent(owner,step.Command,step.Result)
                ?new LinkedMixedHistorySuffix.Entry<LinkedMixedHistoryOwner>(proof.Owner,proof.Proof.Category):null);
    }

    private void PruneMixedHistoryCertificates()
    {
        if(_linkedMixedHistory.Count==0)return;
        var retained=new HashSet<SqlWritePreparedCommand>(_scopedUndo.Select(s=>s.Command).Concat(_scopedRedo.Select(s=>s.Command)),
            ReferenceEqualityComparer.Instance);
        foreach(var old in _linkedMixedHistory.Keys.Where(command=>!retained.Contains(command)).ToArray())
            _linkedMixedHistory.Remove(old);
    }
}
