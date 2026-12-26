using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Readback only: a single confirmed literal root quantity from the existing
    // company KP identity writer (including its own inverse). Its journal also owns a catalog artifact.
    internal SqlWriteAppliedChange? OwnLiteralCompanyQuantity(SqlWriteReceipt receipt,Guid session,SqlEstimateIdentityOriginal displayed)
    {
        bool history=previous is not null;
        if (!original.EstimateCells || !displayed.EstimateCells || displayed.Owner!=original.Owner || displayed.Nonce!=original.Nonce || field!="qty" ||
            (history ? ForwardQuantityInput is not null : ForwardQuantityInput is null || !ReferenceEquals(displayed,original)) ||
            resize is not null || excelQuantity is not null || groupKey is not null ||
            original.Owner is not { Kind:"kp",Schema32Fixture:true,CompanyId:>0,Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null,Form:"" or "kp",AnnexNumber:"" } ||
            selected is not [var id] || before.Count!=1 || after.Count!=1 || original.HasChildren(id) || displayed.HasChildren(id) ||
            !displayed.Rows.TryGetValue(id,out var shown) || shown!=before[id] || before[id] is not { Parent:null,StageSource:null,SourceOwner:null,Outside:false } ||
            SqlEstimateIdentityOriginal.Summary(before[id]) || !before[id].Formulas.Equals(after[id].Formulas) ||
            session==Guid.Empty || Intent.ClientSessionId!=session || receipt.ClientSessionId!=session ||
            receipt.OperationId!=Intent.OperationId || receipt.RequestFingerprint!=Intent.RequestFingerprint || Intent.AtomicGroupId is not null ||
            receipt.Changes is not [var formula,var quantity] || Intent.Changes.Count!=2 ||
            formula.Target!=Target(id,"formula_qty") || formula.Before.Value is not null || formula.After.Value is not null ||
            quantity.Target!=Target(id,"qty") || quantity.Before.Equals(quantity.After) ||
            quantity.Before.Value is not (null or double) || quantity.After.Value is not double && !(history && quantity.After.Value is null) ||
            !quantity.Before.Equals(before[id].Quantity) || !quantity.After.Equals(after[id].Quantity) ||
            !MatchesCompanyQuantityArtifact(receipt)) return null;
        return quantity;
    }

    // Current owner is the existing estimate-cell admission read, and native
    // is the complete map advanced only through the actual rows decoded by
    // ReadSparseSqlAsync in this same Snapshot. Keep each durable artifact;
    // do not read the already verified owner and position once per receipt.
    internal bool MatchesCompanyQuantityNativeReceipt(SqlWriteReceipt receipt,SqlEstimateIdentityOriginal displayed,
        SqlEstimateIdentityOriginal native,SqlSectionIdentity currentOwner,IReadOnlyDictionary<long,CatalogDelta> persisted)
    {
        if(IsCostTabRootText || summaryParents.Count!=0 || currentOwner!=original.Owner ||
            !native.EstimateCells || native.Owner!=currentOwner || native.Nonce!=displayed.Nonce ||
            OwnLiteralCompanyQuantity(receipt,receipt.ClientSessionId,displayed) is not { } quantity ||
            !MatchesCompanyQuantityArtifact(receipt,persisted) ||
            !native.Rows.TryGetValue(quantity.Target.Id,out var row) ||
            !displayed.MatchesOwnCompanyQuantity(native.Nonce,currentOwner,row,quantity)) return false;
        // Same native operands as RequireCurrent; the full identity match also
        // includes catalog and the entire native formula map for this literal.
        return row.Catalog.MatchesNative(persisted[row.Id].After) &&
            EvidenceFields(row.Id).All(f=>Value(row,f).Equals(Value(after[row.Id],f)));
    }

    // The existing owner/position Snapshot and each individual immutable
    // catalog artifact are still checked. Only the repeated SQL transports of
    // the small generated-payload rows are collapsed into one ordered reader.
    internal static IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)>?
        ReadCompanyQuantityReceipts(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal displayed,
        SqlEstimateIdentityOriginal native,SqlSectionIdentity currentOwner,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,Guid session,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(!SingleRowProofBatchShape(writes) || writes.Any(w=>w.Command.OwnLiteralCompanyQuantity(w.Receipt,session,displayed) is null)) return null;
        // The linked route keeps its fixed stage and exact independent root
        // ranges on sparse readback too; the standalone proof is unchanged.
        if(writes.Any(w=>w.Command.linkedQuantity is not null) &&
            (writes[0].Command.linkedQuantity is not {} linked || writes.Any(w=>!ReferenceEquals(w.Command.linkedQuantity,linked)) ||
                !linked.ConfirmNativeRoots(conn,tx,writes.Select(w=>w.Command.selected[0]).ToArray(),token)))return null;
        return ReadCompanyQuantityArtifacts(conn,tx,displayed,native,currentOwner,writes,session,token);
    }

    // Private common artifact phase. A copied-root caller must first prove
    // its same-Snapshot global pair/terms; the no-copy caller still requires
    // ConfirmNativeRoots. Never expose a generic ignore-references switch.
    private static IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)>?
        ReadCompanyQuantityArtifacts(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal displayed,
        SqlEstimateIdentityOriginal native,SqlSectionIdentity currentOwner,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,Guid session,CancellationToken token)
    {
        var proofs=ReadSingleRowProofBatch(conn,tx,writes,readIncomingLinks:false,token);
        return VerifyCompanyQuantityProofs(displayed,native,currentOwner,writes,session,proofs);
    }

    internal static IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)>?
        VerifyCompanyQuantityProofs(SqlEstimateIdentityOriginal displayed,SqlEstimateIdentityOriginal native,SqlSectionIdentity currentOwner,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,Guid session,(byte[] Payload,bool HasReferences)?[]? proofs)
    {
        if(!SingleRowProofBatchShape(writes) || proofs is null || proofs.Length!=writes.Length || proofs.Any(p=>p is null)) return null;
        var result=new List<(SqlEstimateIdentityCommand,SqlWriteReceipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>)>(writes.Length);
        try
        {
            for(var i=0;i<writes.Length;i++)
            {
                var (command,receipt)=writes[i];var proof=proofs[i]!.Value;
                if(proof.HasReferences || receipt.ClientSessionId!=session || writes.Length>1 && command.ForwardQuantityInput is null ||
                    receipt.GeneratedIdentity is not {} own || !own.AsSpan().SequenceEqual(proof.Payload) ||
                    !command.MatchesCompanyQuantityNativeReceipt(receipt,displayed,native,currentOwner,command.DecodeProof(proof.Payload,new(command.Intent)))) return null;
                result.Add((command,receipt,command.Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired)));
            }
            return result;
        }
        catch(InvalidDataException) { return null; }
    }

    internal bool MatchesCompanyQuantityArtifact(SqlWriteReceipt receipt,IReadOnlyDictionary<long,CatalogDelta>? persisted=null)
    {
        if (receipt.GeneratedIdentity is not { } payload || selected is not [var id]) return false;
        try
        {
            var proof=DecodeProof(payload,new(Intent));
            return proof.TryGetValue(id,out var delta) && delta.Before==delta.After &&
                before[id].Catalog.MatchesNative(delta.Before) && after[id].Catalog.MatchesNative(delta.After) &&
                (persisted is null || persisted.Count==1 && persisted.TryGetValue(id,out var current) && current==delta);
        }
        catch (InvalidDataException) { return false; }
    }
}
