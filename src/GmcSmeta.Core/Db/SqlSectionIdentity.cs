using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Structural-only document identity. Legal and ordinary documents
/// share the order/rename DML but never acquire a financial writer from it.</summary>
internal sealed record SqlSectionIdentity(long ContractId,long ObjectId,Guid ProtocolEpoch,string Form,
    string Kind,long? CompanyId,long? AgreementId,long? BaseContractId,string AnnexNumber,
    string? AgreementVersion,string? Number,string? BaseNumber,bool Locked,bool Schema32Fixture,long? StageOf=null,string? ParentKind=null,long? ParentBaseId=null)
{
    internal static SqlSectionIdentity FromLegacy(SqlTotalsArticleOriginal original) =>
        new(original.ContractId,original.ObjectId,original.ProtocolEpoch,(string)original.Form.Value!,
            "kp",null,null,null,"",null,null,null,
            !original.Locked.Equals(SqlWriteValue.From(false)),false);

    internal static SqlSectionIdentity ReadOwned(SqlDataReader reader,long contractId,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!reader.Read()) throw new SqlWriteDependencyException("Document is missing, protected or outside section scope.");
        var result=ReadOwnedRow(reader,contractId,0);
        if(reader.Read()) throw new InvalidDataException("Ambiguous section document identity.");
        token.ThrowIfCancellationRequested();
        return result;
    }

    // Decode the same owner columns inside a bounded position projection;
    // unlike ReadOwned, the caller owns the reader's row/result lifecycle.
    internal static SqlSectionIdentity ReadOwnedRow(SqlDataReader reader,long contractId,int offset,
        SqlFeedProjectionBudget? budget=null)
    {
        long? Id(int i)=>reader.IsDBNull(offset+i)?null:SqlInteger.ReadInt64(reader,offset+i);
        string? Text(int i)
        {
            budget?.Charge(reader,offset+i);
            return reader.IsDBNull(offset+i)?null:reader.GetString(offset+i);
        }
        string RequiredText(int i)=>Text(i) ?? throw new InvalidDataException("Missing native document identity.");
        return new(contractId,SqlInteger.ReadInt64(reader,offset+1),reader.GetGuid(offset),
            RequiredText(2),RequiredText(3),Id(4),Id(5),Id(6),RequiredText(7),
            Text(8),Text(9),Text(10),SqlFlag.Read(reader,offset+11),true,Id(12),Text(13),Id(14));
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        SqlWriteExpectation Contract(string field,object? value)=>new(new(SqlWriteEntity.Contract,ContractId,field),SqlWriteValue.From(value));
        yield return Contract("object_id",ObjectId);
        yield return Contract("kind",Kind);
        yield return Contract("form",Form);
        yield return Contract("company_id",CompanyId);
        yield return Contract("base_contract_id",BaseContractId);
        yield return Contract("stage_of",StageOf);
        yield return Contract("stage_rest",false);
        yield return Contract("kp_archived",false);
        yield return new(new(SqlWriteEntity.Object,ObjectId,"archived"),SqlWriteValue.From(false));
        if(!Schema32Fixture) yield break;
        yield return Contract("agreement_id",AgreementId);
        yield return Contract("annex_number",AnnexNumber);
        yield return Contract("number",Number);
        if(AgreementId is long agreement)
        {
            yield return new(new(SqlWriteEntity.Agreement,agreement,"archived"),SqlWriteValue.From(false));
            yield return new(new(SqlWriteEntity.Agreement,agreement,"row_version"),SqlWriteValue.From(AgreementVersion));
        }
        else yield return Contract("agreement_mapping_present",false);
        if(StageOf is long full)
        {
            yield return new(new(SqlWriteEntity.Contract,full,"object_id"),SqlWriteValue.From(ObjectId));
            yield return new(new(SqlWriteEntity.Contract,full,"locked"),SqlWriteValue.From(false));
            yield return new(new(SqlWriteEntity.Contract,full,"stage_rest"),SqlWriteValue.From(false));
            yield return new(new(SqlWriteEntity.Contract,full,"kind"),SqlWriteValue.From(ParentKind));
            yield return new(new(SqlWriteEntity.Contract,full,"base_contract_id"),SqlWriteValue.From(ParentBaseId));
            yield return new(new(SqlWriteEntity.Contract,full,"agreement_id"),SqlWriteValue.From(AgreementId));
            yield return new(new(SqlWriteEntity.Contract,full,"company_id"),SqlWriteValue.From(CompanyId));
        }
        if((BaseContractId??ParentBaseId) is long parent)
        {
            yield return new(new(SqlWriteEntity.Contract,parent,"object_id"),SqlWriteValue.From(ObjectId));
            yield return new(new(SqlWriteEntity.Contract,parent,"agreement_id"),SqlWriteValue.From(AgreementId));
            yield return new(new(SqlWriteEntity.Contract,parent,"number"),SqlWriteValue.From(BaseNumber));
        }
    }

    internal IEnumerable<SqlWriteScopeRequest> IdentityScopes(bool exclusiveContract=true)
    {
        yield return new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared);
        yield return new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared);
        foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership})
            yield return new(new(SqlWriteEntity.Contract,ContractId,role),
                exclusiveContract ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared);
        if(AgreementId is long agreement)
            foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership})
                yield return new(new(SqlWriteEntity.Agreement,agreement,role),SqlWriteLockMode.Shared);
        // Stage allocation/rest and legal-act writers take the same parent
        // fences; the selected stage's exclusive scopes remain local to it.
        foreach(var parent in new[]{BaseContractId,StageOf,ParentBaseId}.OfType<long>().Distinct())
            foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Identity})
                yield return new(new(SqlWriteEntity.Contract,parent,role),SqlWriteLockMode.Shared);
    }
}
