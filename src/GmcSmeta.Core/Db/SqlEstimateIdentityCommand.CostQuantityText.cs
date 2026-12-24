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

    // Only a distinct native position. Catalog/kind/group transitions and
    // family changes retain their full route. Both real SQL scopes stay intact.
    internal static bool CanFollowConfirmedCostQuantityWithText(SqlWritePreparedCommand earlier,
        SqlWritePreparedCommand next,SqlEstimateIdentityOriginal source)
    {
        if (earlier.Adapter is not SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.Quantity,IsOrdinaryInputLiteral:true} q ||
            next.Adapter is not SqlEstimateIdentityCommand {IsCostTabRootText:true,IsCostTabKindChange:false} t ||
            !ReferenceEquals(q.Intent,earlier.Intent) || !ReferenceEquals(t.Intent,next.Intent) ||
            t.selected is not [var id] || !t.MatchesOrdinaryTextQueueOriginal(source,id,t.field) ||
            !q.PositionIds.All(other=>other!=id) || earlier.FixtureNonce!=source.Nonce || next.FixtureNonce!=source.Nonce ||
            earlier.Intent.ClientSessionId!=next.Intent.ClientSessionId || earlier.Intent.OperationId==next.Intent.OperationId ||
            earlier.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch || next.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch)
            return false;
        // The text command's contract-membership fence is for grouped readers.
        // Our distinct, literal quantity is already acknowledged in this FIFO.
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,source.Owner.ContractId,SqlWriteScopeRole.Membership);
        return !earlier.DomainScope.Requests.Any(r=>r.Key!=membership && next.DomainScope.TryGetMode(r.Key,out var m) &&
            (r.Mode==SqlWriteLockMode.Exclusive || m==SqlWriteLockMode.Exclusive));
    }
}
