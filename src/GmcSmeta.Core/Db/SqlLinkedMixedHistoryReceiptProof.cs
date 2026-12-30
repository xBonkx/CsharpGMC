namespace GmcSmeta.Core.Db;

// Metadata for local history retention only. These methods neither admit a
// writer nor reconstruct an inverse. The existing native writer, journal and
// publication continue to verify every operation.
internal sealed record SqlLinkedMixedHistoryReceiptProof(
    LinkedMixedHistorySuffix.Kind Category, SqlWriteTarget Target, string Role,
    long? Copy = null, long? CatalogBefore = null, long? CatalogAfter = null, string? PairDigest = null);

internal sealed partial class SqlFinancialGraphCommand
{
    internal SqlLinkedMixedHistoryReceiptProof? LinkedMixedHistoryProof(SqlSectionIdentity owner,string nonce,SqlWriteReceipt receipt)
    {
        if(!IsCompactAddressedRestCopyHistory||original.Identity!=owner||original.FixtureNonce!=nonce||
            restCopySale is not {} pair||pair.Root==pair.Copy||pair.Copy<=0||Intent.AtomicGroupId is not null||
            receipt.OperationId!=Intent.OperationId||receipt.ClientSessionId!=Intent.ClientSessionId||
            receipt.RequestFingerprint!=Intent.RequestFingerprint||receipt.GeneratedIdentity is not null||
            !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))||
            !pair.CanApply(original,expected,Intent.Changes,inverse)||
            !Intent.Expectations.Contains(new(new(SqlWriteEntity.Position,pair.Root,"rest_sale_incoming"),SqlWriteValue.From(pair.Copy)))||
            !Intent.Expectations.Contains(new(new(SqlWriteEntity.Position,pair.Copy,"rest_sale_incoming"),SqlWriteValue.From(null))))return null;
        var target=new SqlWriteTarget(SqlWriteEntity.Position,pair.Root,pair.Field);
        var delta=receipt.Changes.SingleOrDefault(c=>c.Target==target);
        var formula=receipt.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,pair.Root,"formulas"));
        // Native literal preparation may canonicalize raw JSON even when
        // all logical keys are unchanged. The typed CanApply and whole exact
        // receipt above retain raw Before/After. Require the selected key
        // absent in both maps and all other logical JSON evidence unchanged.
        // Price alone additionally owns the actual mirrored Rest-copy value.
        if(delta is null||delta.Before.Equals(delta.After)||formula is null||
            !SqlFormulaKeyEvidence.SameLiteralMap(formula.Before,formula.After,pair.Field))return null;
        if(pair.Field=="price")
        {
            if(receipt.Changes.Count!=3||receipt.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,pair.Copy,"price")) is not {} copied||
                !copied.Before.Equals(delta.Before)||!copied.After.Equals(delta.After)||
                delta.Before.Value is not double||delta.After.Value is not double)return null;
        }
        else if(pair.Field=="purchase_price")
        {
            if(receipt.Changes.Count!=2||delta.Before.Value is not (null or double)||delta.After.Value is not (null or double))return null;
        }
        else return null;
        return new(LinkedMixedHistorySuffix.Kind.Numeric,target,"money",Copy:pair.Copy);
    }
}

internal sealed partial class SqlEstimateIdentityCommand
{
    internal SqlLinkedMixedHistoryReceiptProof? LinkedMixedHistoryProof(SqlEstimateIdentityOriginal displayed,SqlSectionIdentity owner,string nonce,SqlWriteReceipt receipt)
    {
        if(!original.EstimateCells||original.Owner!=owner||original.Nonce!=nonce||displayed.Owner!=owner||displayed.Nonce!=nonce||
            Intent.AtomicGroupId is not null||selected is not [var root]||
            receipt.OperationId!=Intent.OperationId||receipt.ClientSessionId!=Intent.ClientSessionId||
            receipt.RequestFingerprint!=Intent.RequestFingerprint||
            receipt.Changes.Where(c=>!c.Before.Equals(c.After)).ToArray() is not [var delta]||
            delta.Target!=new SqlWriteTarget(SqlWriteEntity.Position,root,field))return null;
        if(IsLinkedRestCopyQuantity&&field=="qty"&&linkedQuantity?.MixedHistoryCopy(root) is long copy&&copy>0&&
            receipt.Changes is [var formula,var quantity]&&formula.Target==new SqlWriteTarget(SqlWriteEntity.Position,root,"formula_qty")&&
            formula.Before.Value is null&&formula.After.Value is null&&quantity==delta&&
            MatchesCompanyQuantityArtifact(receipt)&&OwnLiteralCompanyQuantity(receipt,Intent.ClientSessionId,displayed)==delta&&
            Intent.Expectations.SingleOrDefault(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,root,"linked_qty_rest_copy"))?.Expected.MatchesNative(copy)==true)
            return new(LinkedMixedHistorySuffix.Kind.Numeric,delta.Target,"quantity",Copy:copy);

        // Only the already typed, native copied-root label roles. No ordinary
        // text/area/group/cost-tab command can qualify via its name or unit.
        if(field is not ("name" or "unit")||IsCostTabRootText||receipt.GeneratedIdentity is not {} payload)return null;
        string role,marker,digest; long labelCopy;
        if(linkedRetainedLabel is {} retained&&retained.Root==root&&MatchesLinkedRetainedCatalogArtifact(receipt))
            (role,marker,digest,labelCopy)=("retained","estimate_linked_retained_pair",retained.Digest(),retained.Copy);
        else if(linkedExistingKeyLabel is {} existing&&existing.Root==root&&MatchesLinkedExistingKeyArtifact(receipt))
            (role,marker,digest,labelCopy)=("existing","estimate_linked_existing_pair",existing.Digest(),existing.Copy);
        else if(linkedNewKeyLabel is {} created&&created.Root==root&&MatchesLinkedNewKeyArtifact(receipt))
            (role,marker,digest,labelCopy)=("new","estimate_linked_new_key_pair",created.Digest(),created.Copy);
        else return null;
        if(labelCopy<=0||labelCopy==root||Intent.Expectations.SingleOrDefault(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,root,marker))?.Expected.MatchesNative(digest)!=true)return null;
        try
        {
            var map=DecodeProof(payload,new(Intent));
            if(map.Count!=1||!map.TryGetValue(root,out var catalog)||catalog.Before is not long beforeId||beforeId<=0||
                catalog.After is not long afterId||afterId<=0)return null;
            return new(LinkedMixedHistorySuffix.Kind.Text,delta.Target,role,Copy:labelCopy,CatalogBefore:beforeId,CatalogAfter:afterId,PairDigest:digest);
        }
        catch(InvalidDataException){return null;}
    }
}
