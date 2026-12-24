using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCompanyReferenceRangeTests
{
    [Fact]
    public void TrustedForeignKeyOrExactNativeLeadingRangeMustCoverBothOwners()
    {
        var proof=SqlCompanyReferenceRanges.ProofSql;
        foreach(var fragment in new[]{
            "(1,N'dbo.contracts',N'company_id')","(2,N'dbo.agreements',N'company_id')",
            "k.key_ordinal=1","k.is_included_column=0","i.type IN(1,2)","i.has_filter=0",
            "i.is_disabled=0","i.is_hypothetical=0","i.allow_row_locks=1","st.is_memory_optimized=0",
            "c.user_type_id=c.system_type_id","c.system_type_id=TYPE_ID(N'bigint')","c.max_length=8","c.is_computed=0",
            "f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0",
            "p.name=N'company_id' AND c.name=N'id'","other.constraint_column_id<>k.constraint_column_id",
            "THEN N'' ELSE idx.name END AS name","proof.name IS NOT NULL"})
            Assert.Contains(fragment,proof);
        Assert.DoesNotContain("wanted.slot<10",proof); // leading-key absence, not identity tail
        Assert.False(SqlCompanyReferenceRanges.Complete(new Dictionary<int,string>{[1]=""}));
        Assert.False(SqlCompanyReferenceRanges.Complete(new Dictionary<int,string>{[1]="ix",[3]="ix"}));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlCompanyReferenceRanges.CreationAbsenceSql(new Dictionary<int,string>{[2]="ix"}));
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public void OnlyTheMissingTrustedFkRequiresAnIndexedNegativeWindow(bool trustedContracts,bool trustedAgreements)
    {
        var witnesses=new Dictionary<int,string>{[1]=trustedContracts?"":"ix]contract",[2]=trustedAgreements?"":"ix agreement"};
        Assert.True(SqlCompanyReferenceRanges.Complete(witnesses));
        var sql=SqlCompanyReferenceRanges.CreationAbsenceSql(witnesses);
        if(trustedContracts&&trustedAgreements) { Assert.Null(sql); return; }
        Assert.NotNull(sql);
        const string contract="dbo.contracts AS d WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([ix]]contract] (company_id))) WHERE d.company_id=@id";
        const string agreement="dbo.agreements AS d WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([ix agreement] (company_id))) WHERE d.company_id=@id";
        Assert.Equal(!trustedContracts,sql.Contains(contract,StringComparison.Ordinal));
        Assert.Equal(!trustedAgreements,sql.Contains(agreement,StringComparison.Ordinal));
        Assert.Equal(!trustedContracts&&!trustedAgreements,sql.Contains(" OR EXISTS(",StringComparison.Ordinal));
        Assert.DoesNotContain("COUNT",sql);
        Assert.DoesNotContain("IS NULL",sql);
        Assert.DoesNotContain("UPDATE",sql);
        Assert.DoesNotContain("TABLOCK",sql);
        Assert.EndsWith("THEN 1 ELSE 0 END;",sql);
    }

    [Fact]
    public void DeleteAlwaysRequiresTwoExactIndexesAndRejectsUnreviewedInboundForeignKeys()
    {
        Assert.Contains("SELECT slot,name FROM native_indexes WHERE",SqlCompanyReferenceRanges.DeleteProofSql);
        Assert.Contains("f.referenced_object_id=OBJECT_ID(N'dbo.companies',N'U')",SqlCompanyReferenceRanges.KnownInboundPredicate);
        Assert.Contains("f.parent_object_id IN(OBJECT_ID(N'dbo.contracts',N'U'),OBJECT_ID(N'dbo.agreements',N'U'))",SqlCompanyReferenceRanges.KnownInboundPredicate);
        Assert.Contains("p.name=N'company_id' AND c.name=N'id'",SqlCompanyReferenceRanges.KnownInboundPredicate);
        Assert.Contains("other.constraint_column_id<>k.constraint_column_id",SqlCompanyReferenceRanges.KnownInboundPredicate);
        // ON DELETE SET NULL (legacy) cannot be trusted as proof of unused.
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCompanyReferenceRanges.DeletionPresencePredicate(
            new Dictionary<int,string>{[1]="",[2]="index"}));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCompanyReferenceRanges.DeletionPresencePredicate(
            new Dictionary<int,string>{[1]="index"}));
        var both=new Dictionary<int,string>{[1]="contract", [2]="agreement"};
        Assert.True(SqlCompanyReferenceRanges.Indexed(both));
        var sql=SqlCompanyReferenceRanges.DeletionPresencePredicate(both);
        Assert.Contains("dbo.contracts AS d WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([contract] (company_id))) WHERE d.company_id=@id",sql);
        Assert.Contains("dbo.agreements AS d WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([agreement] (company_id))) WHERE d.company_id=@id",sql);
        Assert.DoesNotContain("UPDATE",sql);
        Assert.DoesNotContain("TABLOCK",sql);
    }

    [Theory]
    [InlineData(true,"contracts")]
    [InlineData(false,"agreements")]
    public void AdminIndexPreparationUsesTheSameExactNativeRangeDdl(bool contracts,string table)
    {
        var ddl=SqlCatalogPurchaseIndexes.CreateCompanyReferenceSql(contracts);
        Assert.Contains("OBJECT_ID(N'dbo."+table+"',N'U')",ddl);
        Assert.Contains("c.name=N'company_id'",ddl);
        Assert.Contains("c.system_type_id=TYPE_ID(N'bigint') AND c.user_type_id=c.system_type_id",ddl);
        Assert.Contains("c.max_length=8 AND c.is_computed=0 AND t.is_memory_optimized=0",ddl);
        Assert.Contains("name=N'IX_gmc_catalog_"+table+"_company_id'",ddl);
        Assert.Contains("CREATE INDEX [IX_gmc_catalog_"+table+"_company_id] ON dbo."+table+"(company_id);",ddl);
        Assert.DoesNotContain("DROP INDEX",ddl);
        Assert.DoesNotContain("ALTER TABLE",ddl);
        Assert.DoesNotContain("UPDATE",ddl);
    }
}
