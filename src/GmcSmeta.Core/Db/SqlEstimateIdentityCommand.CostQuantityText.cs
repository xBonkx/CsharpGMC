using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // One ordinary root, one literal native formula key. Procurement-backed,
    // linked and formula-changing writers keep their own distinct guards.
    internal static bool IsPlainTextNumberField(string? field) => field is "qty" or "price" or "purchase_price" or "work_price";
    private static bool PlainTextNumberOwner(SqlEstimateIdentityOriginal source) => source.EstimateCells &&
        source.Owner is {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,AgreementId:null,BaseContractId:null,StageOf:null,AnnexNumber:""};

    private static bool PlainTextNumberBasis(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,SqlScopedNumericCell basis)
    {
        var owner=source.Owner;
        if(!PlainTextNumberOwner(source) || prepared.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} q ||
            !ReferenceEquals(prepared.Intent,q.Intent) || prepared.FixtureNonce!=source.Nonce || q.FixtureNonce!=source.Nonce ||
            prepared.Intent.ProtocolEpoch!=owner.ProtocolEpoch || q.PositionIds.SingleOrDefault()!=basis.PositionId || basis.Field!=q.Field ||
            !IsPlainTextNumberField(SqlPositionNumericPolicy.Column(q.Field)) || basis.FormulaEvidence.Value is not null ||
            basis.Identity is not {Schema32Fixture:true,ComponentNumeric:false,ParentId:null,StageSourceId:null} native ||
            native.ContractId!=owner.ContractId || native.ObjectId!=owner.ObjectId || native.ProtocolEpoch!=owner.ProtocolEpoch ||
            !source.Rows.TryGetValue(native.PositionId,out var row) || source.HasChildren(row.Id) ||
            row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} || row.System!=native.SystemId ||
            !row.Name.Equals(native.Name) || !row.Unit.Equals(native.Unit) || !row.Catalog.Equals(native.CatalogId) ||
            q.Field==SqlPositionNumericField.Quantity && !row.Quantity.Equals(basis.Value) ||
            !SupportsCostTabRootText(source,row.Id,"name") || !native.Form.MatchesNative(owner.Form) ||
            prepared.Intent.Changes is not [var formula,var value])return false;
        var column=SqlPositionNumericPolicy.Column(q.Field);
        try
        {
            return formula.Target==Target(row.Id,"formula_"+column) && formula.Expected.Value is null && formula.Desired.Value is null &&
                SqlFormulaKeyEvidence.Read(row.Formulas,column).Value is null && value.Target==Target(row.Id,column) &&
                value.Expected.Equals(basis.Value) && value.Desired.Value is (null or double) && !value.Expected.Equals(value.Desired) &&
                (q.Field!=SqlPositionNumericField.Quantity || value.Desired.Value is double) &&
                (value.Desired.Value is not double v || double.IsFinite(v)) &&
                native.PositionDependencies(true).All(e=>prepared.Intent.Expectations.Contains(e) ||
                    prepared.Intent.Changes.Any(c=>c.Target==e.Target && c.Expected.Equals(e.Expected)));
        }
        catch(System.IO.InvalidDataException){return false;}
    }

    internal static bool IsConfirmedPlainRootNumber(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand earlier,
        SqlWriteExecutionResult? result,SqlScopedNumericCell basis,Guid session) =>
        PlainTextNumberBasis(source,earlier,basis) && SqlWriteReceipt.IsConfirmed(session,earlier.Intent,result) &&
        earlier.Adapter is SqlPurchasePriceKeyCommand q &&
        SqlPlainPositionRead.SameIdentity(q.AdvanceOwnedLogical(session,result!).Identity,basis.Identity);

    private bool IsPlainMixedText(SqlEstimateIdentityOriginal source) => selected is [var id] &&
        MatchesOrdinaryTextQueueOriginal(source,id,field) && !IsCostTabKindChange &&
        !Intent.Changes[0].Expected.Equals(Intent.Changes[0].Desired) &&
        EstimateStatistics.IsWorkName(before[id].Name.Value as string??"")==EstimateStatistics.IsWorkName(after[id].Name.Value as string??"");

    internal static bool IsConfirmedPlainRootText(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,
        SqlWriteExecutionResult? result,Guid session)
    {
        if(!PlainTextNumberOwner(source) || prepared.Adapter is not SqlEstimateIdentityCommand t || !t.IsPlainMixedText(source) ||
            !ReferenceEquals(t.Intent,prepared.Intent) || !SqlWriteReceipt.IsConfirmed(session,prepared.Intent,result) ||
            result!.Receipt!.GeneratedIdentity is not {} payload)return false;
        try
        {
            var catalog=t.DecodeProof(payload,new(t.Intent));
            return catalog.Count==1 && catalog.TryGetValue(t.selected[0],out var change) &&
                t.before[t.selected[0]].Catalog.MatchesNative(change.Before);
        }
        catch(System.IO.InvalidDataException){return false;}
    }

    // Only the already acknowledged prefix can release its local read lease.
    // The executing commands still acquire every original scope and CAS witness.
    internal static bool CanFollowConfirmedNumberWithText(SqlWritePreparedCommand earlier,SqlWritePreparedCommand next,
        SqlEstimateIdentityOriginal source,SqlWriteExecutionResult? confirmed,SqlScopedNumericCell basis)
    {
        if(next.Adapter is not SqlEstimateIdentityCommand t || !t.IsPlainMixedText(source) || !ReferenceEquals(t.Intent,next.Intent) ||
            !IsConfirmedPlainRootNumber(source,earlier,confirmed,basis,next.Intent.ClientSessionId) ||
            earlier.Intent.OperationId==next.Intent.OperationId)return false;
        var id=t.selected[0];bool same=basis.PositionId==id;
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,source.Owner.ContractId,SqlWriteScopeRole.Membership);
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

    internal static bool CanFollowConfirmedTextWithNumber(SqlWritePreparedCommand earlier,SqlWritePreparedCommand next,
        SqlEstimateIdentityOriginal source,SqlWriteExecutionResult? confirmed,SqlScopedNumericCell basis)
    {
        if(!IsConfirmedPlainRootText(source,earlier,confirmed,next.Intent.ClientSessionId) ||
            !PlainTextNumberBasis(source,next,basis) || earlier.Intent.OperationId==next.Intent.OperationId ||
            earlier.Intent.Changes[0].Target.Id==basis.PositionId)return false; // no inferred same-row catalog rebase
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,source.Owner.ContractId,SqlWriteScopeRole.Membership);
        return !earlier.DomainScope.Requests.Any(r=>next.DomainScope.TryGetMode(r.Key,out var m) &&
            (r.Mode==SqlWriteLockMode.Exclusive || m==SqlWriteLockMode.Exclusive) &&
            !(r.Key==membership && r.Mode==SqlWriteLockMode.Exclusive && m==SqlWriteLockMode.Shared));
    }

    // Only after VerifyRootTextBatch matched the persisted catalog and references
    // in the same Snapshot. Check every native row field plus the numeric receipt.
    internal bool MatchesNumberThenText(SqlWritePreparedCommand number,SqlWriteExecutionResult numberResult,
        SqlScopedNumericCell prior,SqlWritePreparedCommand text,SqlWriteExecutionResult textResult,
        SqlEstimateIdentityOriginal observed,SqlScopedNumericCell current,Guid session)
    {
        if(!ReferenceEquals(this,text.Adapter) || current.Field!=prior.Field ||
            selected is not [var id] || current.PositionId!=id || prior.PositionId!=id ||
            !SqlWriteReceipt.IsConfirmed(session,Intent,textResult) || textResult.Receipt!.GeneratedIdentity is not {} payload ||
            !CanFollowConfirmedNumberWithText(number,text,original,numberResult,prior) ||
            observed.Owner!=original.Owner || observed.Nonce!=original.Nonce || !observed.EstimateCells ||
            !observed.Rows.TryGetValue(id,out var native) || observed.HasChildren(id) ||
            !SqlPlainPositionRead.SameIdentityOwner(prior.Identity,current.Identity) ||
            !current.Value.Equals(numberResult.Receipt!.Changes[1].After) || current.FormulaEvidence.Value is not null ||
            !current.Identity.Name.Equals(native.Name) || !current.Identity.Unit.Equals(native.Unit) ||
            !current.Identity.CatalogId.Equals(native.Catalog))return false;
        try
        {
            var catalog=DecodeProof(payload,new(Intent))[id];
            return original.Rows[id].Catalog.MatchesNative(catalog.Before) && native.Catalog.MatchesNative(catalog.After) &&
                native==(after[id] with {Quantity=prior.Field==SqlPositionNumericField.Quantity?current.Value:after[id].Quantity,Catalog=native.Catalog});
        }
        catch(System.IO.InvalidDataException){return false;}
    }
}
