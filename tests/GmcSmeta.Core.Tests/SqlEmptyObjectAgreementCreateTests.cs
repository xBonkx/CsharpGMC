using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlEmptyObjectAgreementCreateTests
{
    [Fact]
    public void ScopeUsesExactObjectStateAndExclusiveMembership()
    {
        var scope=SqlEmptyObjectAgreementCreate.Scope(17);
        Assert.Equal(4,scope.Requests.Count);
        Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,17,SqlWriteScopeRole.Identity) &&
            r.Mode==SqlWriteLockMode.Shared);
        SqlWriteScopePlan ObjectEdit(long id)=>new([
            new(new(SqlWriteEntity.Object,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)]);
        Assert.True(scope.ConflictsWith(ObjectEdit(17)));
        Assert.False(scope.ConflictsWith(ObjectEdit(18)));
        SqlWriteScopePlan TagDetach(long id)=>new([
            new(new(SqlWriteEntity.Object,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Object,id,"form"),SqlWriteLockMode.Exclusive)]);
        Assert.True(scope.ConflictsWith(TagDetach(17)));
        Assert.False(scope.ConflictsWith(TagDetach(18)));
        Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,17,SqlWriteScopeRole.State) &&
            r.Mode==SqlWriteLockMode.Shared);
        Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,17,SqlWriteScopeRole.Membership) &&
            r.Mode==SqlWriteLockMode.Exclusive);
        Assert.False(scope.ConflictsWith(SqlEmptyObjectAgreementCreate.Scope(18)));
        Assert.True(scope.ConflictsWith(SqlEmptyObjectAgreementCreate.Scope(17)));
    }

    [Fact]
    public void PrecommitProofRejectsEvenAnUnlinkedContractWithoutWideningRecovery()
    {
        const string unlinked = "OR EXISTS(SELECT 1 FROM dbo.contracts WHERE object_id=@object)";
        var beforeCommit=SqlEmptyObjectAgreementCreate.CreatedProofSql(requireEmptyObject:true);
        var recovery=SqlEmptyObjectAgreementCreate.CreatedProofSql(requireEmptyObject:false);
        Assert.Contains(unlinked,beforeCommit);
        Assert.DoesNotContain(unlinked,recovery);
        Assert.Equal(recovery,beforeCommit.Replace(unlinked+" ", "", StringComparison.Ordinal));
        Assert.Contains("EXISTS(SELECT 1 FROM dbo.contracts WHERE agreement_id=a.id)",recovery);
        Assert.Contains("EXISTS(SELECT 1 FROM dbo.agreement_migration_links WHERE agreement_id=a.id)",recovery);
        Assert.Contains("EXISTS(SELECT 1 FROM dbo.agreement_files WHERE agreement_id=a.id)",recovery);
    }

    [Fact]
    public void NativeExpectedValuesPreserveNullDatesCompanyAndOrdinalText()
    {
        var print=new SqlServerKsRequisites.Values(17,"object","customer","site","org","post",
            "signer","role","second","s-post","s-name","work","12.12.2026","");
        var value=new SqlServerAgreements.Values(0,17,"A","",null,"desc ", "",
            "address","contractor","c-post","c-name",print);
        var cols=SqlEmptyObjectAgreementCreate.NativeValues(value);
        Assert.Equal(19,cols.Count);
        Assert.Null(cols[1].Value);
        Assert.Null(cols[2].Value);
        Assert.Equal("desc ",cols[3].Value);
        Assert.Equal(new DateTime(2026,12,12),cols[4].Value);
        Assert.Null(cols[5].Value);
        Assert.Equal("work",cols[18].Value);
    }
}
