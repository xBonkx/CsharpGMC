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
