namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Prove the exact native preimage and actual owned acknowledgement: a stale
    // visual value or an in-transaction receipt alone must never release the read.
    internal static bool IsConfirmedPlainCostQuantity(SqlEstimateIdentityOriginal source,
        SqlWritePreparedCommand earlier, SqlWriteExecutionResult? result, SqlScopedNumericCell basis, Guid session)
    {
        if (!source.EstimateCells || source.Owner is not {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,
                AgreementId:null,BaseContractId:null,StageOf:null,AnnexNumber:""} owner ||
            earlier.Adapter is not SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.Quantity,IsOrdinaryInputLiteral:true} q ||
            !ReferenceEquals(earlier.Intent,q.Intent) || earlier.FixtureNonce!=source.Nonce || q.FixtureNonce!=source.Nonce ||
            !SqlWriteReceipt.IsConfirmed(session,earlier.Intent,result) || earlier.Intent.ProtocolEpoch!=owner.ProtocolEpoch ||
            basis.Field!=q.Field || basis.FormulaEvidence.Value is not null ||
            basis.Identity is not {Schema32Fixture:true,ComponentNumeric:false,ParentId:null,StageSourceId:null} native ||
            native.ContractId!=owner.ContractId || native.ObjectId!=owner.ObjectId || native.ProtocolEpoch!=owner.ProtocolEpoch ||
            !source.Rows.TryGetValue(native.PositionId,out var row) || source.HasChildren(row.Id) ||
            row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} || row.System!=native.SystemId ||
            !row.Name.Equals(native.Name) || !row.Unit.Equals(native.Unit) || !row.Quantity.Equals(basis.Value) ||
            !SupportsCostTabRootText(source,row.Id,"name") || !native.Form.MatchesNative(owner.Form) ||
            result.Receipt!.Changes is not [var formula,var value]) return false;
        return formula.Target==Target(row.Id,"formula_qty") && formula.Before.Value is null && formula.After.Value is null &&
            value.Target==Target(row.Id,"qty") && value.Before.Equals(basis.Value) && value.After.Value is double v &&
            double.IsFinite(v) && !value.Before.Equals(value.After);
    }

    // Catalog/kind/group transitions and
    // family changes retain their full route. Both real SQL scopes stay intact.
    internal static bool CanFollowConfirmedCostQuantityWithText(SqlWritePreparedCommand earlier,
        SqlWritePreparedCommand next,SqlEstimateIdentityOriginal source, SqlWriteExecutionResult? confirmed=null, SqlScopedNumericCell? basis=null)
    {
        if (earlier.Adapter is not SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.Quantity,IsOrdinaryInputLiteral:true} q ||
            next.Adapter is not SqlEstimateIdentityCommand {IsCostTabRootText:true,IsCostTabKindChange:false} t ||
            !ReferenceEquals(q.Intent,earlier.Intent) || !ReferenceEquals(t.Intent,next.Intent) ||
            t.selected is not [var id] || !t.MatchesOrdinaryTextQueueOriginal(source,id,t.field) ||
            earlier.FixtureNonce!=source.Nonce || next.FixtureNonce!=source.Nonce ||
            earlier.Intent.ClientSessionId!=next.Intent.ClientSessionId || earlier.Intent.OperationId==next.Intent.OperationId ||
            earlier.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch || next.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch)
            return false;
        // The text command's contract-membership fence is for grouped readers.
        // Our distinct, literal quantity is already acknowledged in this FIFO.
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,source.Owner.ContractId,SqlWriteScopeRole.Membership);
        bool same=q.PositionIds.Single()==id;
        if(same && (basis is null || basis.PositionId!=id || !source.Rows[id].Catalog.Equals(basis.Identity.CatalogId) ||
            !IsConfirmedPlainCostQuantity(source,earlier,confirmed,basis,next.Intent.ClientSessionId) ||
            !SqlPlainPositionRead.SameIdentity(q.AdvanceOwnedLogical(next.Intent.ClientSessionId,confirmed!).Identity,basis.Identity)))return false;
        // The text writer rechecks the full native formula map. An absent qty
        // key stayed absent: the literal writer preserves that raw map verbatim.
        // Identity, membership and catalog are reads of the FINISHED qty writer;
        // text may change them only under its normal guarded native transaction.
        bool Allowed(SqlWriteScopeRequest r,SqlWriteLockMode m)=>
            r.Key==membership && r.Mode==SqlWriteLockMode.Shared && m==SqlWriteLockMode.Exclusive ||
            same && (r.Mode==SqlWriteLockMode.Shared && m==SqlWriteLockMode.Exclusive &&
                (r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Identity) ||
                 r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Membership) ||
                 r.Key==SqlPlainPositionRead.FieldScope(Target(id,t.field),m).Key ||
                 r.Key==SqlPlainPositionRead.FieldScope(Target(id,"catalog_item_id"),m).Key) ||
                r.Mode==SqlWriteLockMode.Exclusive && m==SqlWriteLockMode.Shared &&
                r.Key==SqlPlainPositionRead.FieldScope(Target(id,"formulas"),m).Key);
        return !earlier.DomainScope.Requests.Any(r=>next.DomainScope.TryGetMode(r.Key,out var m) &&
            (r.Mode==SqlWriteLockMode.Exclusive || m==SqlWriteLockMode.Exclusive) && !Allowed(r,m));
    }

    // Only after VerifyRootTextBatch matched the persisted assignment and references
    // in this same Snapshot. Never treat a coincidentally equal numeric cell on a
    // renamed position as a successful quantity readback.
    internal bool MatchesQuantityThenText(SqlWritePreparedCommand quantity,SqlWriteExecutionResult qtyResult,
        SqlScopedNumericCell prior,SqlWritePreparedCommand text,SqlWriteExecutionResult textResult,
        SqlEstimateIdentityOriginal observed,SqlScopedNumericCell current,Guid session)
    {
        if(!ReferenceEquals(this,text.Adapter) || current.Field!=SqlPositionNumericField.Quantity ||
            selected is not [var id] || current.PositionId!=id || prior.PositionId!=id ||
            !SqlWriteReceipt.IsConfirmed(session,Intent,textResult) || textResult.Receipt!.GeneratedIdentity is not {} payload ||
            !CanFollowConfirmedCostQuantityWithText(quantity,text,original,qtyResult,prior) ||
            observed.Owner!=original.Owner || observed.Nonce!=original.Nonce || !observed.EstimateCells ||
            !observed.Rows.TryGetValue(id,out var native) || observed.HasChildren(id) ||
            !SqlPlainPositionRead.SameIdentityOwner(prior.Identity,current.Identity) ||
            !current.Value.Equals(qtyResult.Receipt!.Changes[1].After) || current.FormulaEvidence.Value is not null ||
            !current.Identity.Name.Equals(native.Name) || !current.Identity.Unit.Equals(native.Unit) ||
            !current.Identity.CatalogId.Equals(native.Catalog))return false;
        try
        {
            var catalog=DecodeProof(payload,new(Intent))[id];
            return original.Rows[id].Catalog.MatchesNative(catalog.Before) && native.Catalog.MatchesNative(catalog.After) &&
                native==(after[id] with {Quantity=current.Value,Catalog=native.Catalog});
        }
        catch(System.IO.InvalidDataException){return false;}
    }
}
