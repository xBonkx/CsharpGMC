using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsContractScopeTests
{
    private static readonly SqlServerKsContractScope.Document Main =
        new(1,10,"main","A-123","Основной договор",null,"",22m,"");
    private static readonly SqlServerKsContractScope.Document Ds =
        new(2,10,"dop","1","ДС №1",1,"",22m,"");
    private static readonly SqlServerKsContractScope.Document Other =
        new(3,10,"main","B-555","Другой договор",null,"",22m,"");

    [Fact]
    public void GroupWriteIgnoresForeignRevisionButNotLocalActsOrAgreement()
    {
        var act = new SqlServerActs.ActInfo(101, "1", new DateTime(2026, 12, 10),
            null, null, false, 1, 100m, ContractId: Main.Id);
        var original = new SqlServerKsContractScope.Scope(Main.Id, Main.Number, [Main, Ds], [act])
            { Revision = "first", LegalAgreementId = 50 };
        Assert.True(SqlServerKsContractScope.MatchesGroupWrite(original,
            original with { Revision = "unrelated" }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(original,
            original with { Acts = [act with { Signed = true }] }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(original,
            original with { Acts = [act with { Total = 101m }] }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(original,
            original with { Documents = [Main], Revision = "new" }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(original,
            original with { LegalAgreementId = 51 }));
        // Semantically equal opening values must not authorize overwriting a
        // different native marker (including a whitespace-only change).
        var stored = original with { Storage = new(null, null, null)
            { Opening = "{\"through\":\"2025-12-31\",\"gross_cents\":100}" } };
        Assert.True(SqlServerKsContractScope.MatchesGroupWrite(stored,
            stored with { Revision = "unrelated" }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(stored,
            stored with { Storage = stored.Storage! with { Opening = stored.Storage!.Opening + " " } }));
        var absent = stored with { Storage = stored.Storage! with { Opening = null } };
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(absent,
            absent with { Storage = absent.Storage! with { Opening = "" } }));
    }

    [Fact]
    public void ExplicitBaseContractGroupsDsWithMain()
    {
        var all = new[] { Main, Ds, Other };
        Assert.Equal("A-123", SqlServerKsContractScope.EffectiveNumber(Ds, all));
        Assert.Equal(new long[] {1,2},
            SqlServerKsContractScope.ResolveDocuments(2,all).Select(x=>x.Id));
        // Bulk resolution must match the standalone number policy, even for
        // repeated main numbers, foreign base IDs, and missing base documents.
        var duplicateNumber = Other with { Number = " A-123 " };
        var foreign = Main with { Id = 90, ObjectId = 99, Number = "foreign" };
        var large = Enumerable.Range(100, 2500).Select(id => Ds with
        {
            Id = id,
            Number = id.ToString(),
            BaseContractId = (id % 4) switch
            {
                0 => Main.Id,
                1 => duplicateNumber.Id,
                2 => foreign.Id,
                _ => null
            }
        }).Concat(new[] { Main, Ds, duplicateNumber, foreign }).ToArray();
        var expected = large.Where(d => d.ObjectId == Main.ObjectId &&
                SqlServerKsContractScope.EffectiveNumber(d, large) == Main.Number)
            .OrderBy(d => d.Id).ToArray();
        Assert.Equal(expected, SqlServerKsContractScope.ResolveDocuments(Main.Id, large));
        Assert.Equal(2503, expected.Length);
    }

    [Fact]
    public void TwoMainApplicationsOfSameLegalNumberRetainEachExactActAndBase()
    {
        var sibling=Other with { Number=" A-123 " };
        var annex=Ds with { Id=4, BaseContractId=sibling.Id };
        var all=new[] { Main, Ds, sibling, annex };
        var docs=SqlServerKsContractScope.ResolveDocuments(annex.Id,all);
        Assert.Equal(new long[] {1,2,3,4},docs.Select(d=>d.Id));
        Assert.Equal("A-123",SqlServerKsContractScope.EffectiveNumber(annex,all));
        var date=new DateTime(2026,12,29);
        var acts=docs.Select(d=>new SqlServerActs.ActInfo(100+d.Id,"1",date,date,date,
            d.Id==Main.Id,1,100m,ContractId:d.Id)).ToArray();
        var scope=new SqlServerKsContractScope.Scope(annex.Id,"A-123",docs,acts) { LegalAgreementId=50 };
        var owners=docs.ToDictionary(d=>d.Id,_=>50L);
        KsLegalScopePolicy.RequireOverview(scope,owners);
        Assert.Equal(3L,scope.Documents.Single(d=>d.Id==annex.Id).BaseContractId);
        owners[sibling.Id]=51;
        Assert.Throws<InvalidOperationException>(()=>KsLegalScopePolicy.RequireOverview(scope,owners));
        owners[sibling.Id]=50;
        Assert.Throws<InvalidOperationException>(()=>KsLegalScopePolicy.RequireOverview(
            scope with {Documents=docs.Where(d=>d.Id!=sibling.Id).ToArray()},owners));
    }

    [Fact]
    public void NeverLeaksContractsAcrossObjectsEvenWithMatchingNumbers()
    {
        var foreign = Main with { Id = 44, ObjectId = 99 };
        var results = SqlServerKsContractScope.ResolveDocuments(1,
            new[] { Main, Ds, Other, foreign });
        Assert.DoesNotContain(results,x=>x.ObjectId==99);
    }

    [Fact]
    public void UnlinkedDsUsesSingleMainContractFallback()
    {
        var unlinked = Ds with { BaseContractId=null };
        Assert.Equal("A-123", SqlServerKsContractScope.EffectiveNumber(
            unlinked, new[] { Main, unlinked }));
    }

    [Fact]
    public void TwoDistinctMainsDoNotGuessUnlinkedDs()
    {
        var unlinked = Ds with { BaseContractId=null };
        Assert.Equal("1", SqlServerKsContractScope.EffectiveNumber(
            unlinked, new[] { Main, Other, unlinked }));
    }

    [Fact]
    public void UnrelatedDsMustNotJoinCurrentAgreement()
    {
        var second = Ds with { Id=5, BaseContractId=3 };
        var group = SqlServerKsContractScope.ResolveDocuments(1,
            new[] { Main, Ds, Other, second });
        Assert.Equal(2,group.Count);
        Assert.DoesNotContain(group, x => x.Id == 5);
    }

    [Fact]
    public void UnnumberedContractsAndTheirAddendaGroupWithinOneObject()
    {
        var first = Main with { Number = "" };
        var second = Other with { Number = "" };
        var foreign = first with { Id = 99, ObjectId = 20 };
        var result = SqlServerKsContractScope.ResolveDocuments(first.Id,
            new[] { first, second, Ds, foreign });
        Assert.Equal(new long[] { first.Id, Ds.Id, second.Id }, result.Select(doc => doc.Id));
    }

    [Fact]
    public void UnknownDocumentFailsExplicitly()
    {
        Assert.Throws<InvalidOperationException>(()=>
            SqlServerKsContractScope.ResolveDocuments(999,new[] {Main}));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(500, 1)]
    [InlineData(501, 2)]
    [InlineData(2500, 5)]
    public void ContractorReadBatchesAreBoundedAndPreserveAllDocumentIds(int count, int batches)
    {
        var docs = Enumerable.Range(1, count).Select(i => Main with { Id = i }).ToArray();
        var result = SqlServerKsPrintData.ContractorBatches(docs).ToArray();
        Assert.Equal(batches, result.Length);
        Assert.All(result, batch => Assert.InRange(batch.Length, 1, 500));
        Assert.Equal(docs.Select(d => d.Id), result.SelectMany(b => b).Select(d => d.Id));
    }

    [Fact]
    public void ContractorReadBatchesNeverMixObjectsOrDuplicateIds()
    {
        var docs = new[] { Main, Ds with { ObjectId = 99 }, Other };
        var batches = SqlServerKsPrintData.ContractorBatches(docs).ToArray();
        Assert.Equal(2, batches.Length);
        Assert.Equal(new long[] { Main.Id, Other.Id }, batches[0].Select(d => d.Id));
        Assert.Equal(99L, Assert.Single(batches[1]).ObjectId);
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerKsPrintData.ContractorBatches(new[] { Main, Main }));
    }

    [Fact]
    public void ContractorCoverageRejectsMissingDocumentEvenWhenOtherRequisitesExist()
    {
        var docs = new[] { Main, Ds };
        var contractors = new Dictionary<long, SqlServerKsPrintData.Contractor>
        {
            [Main.Id] = new(Main.Id, "", "", "", "", "")
        };
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerKsPrintData.RequireContractorCoverage(docs, contractors));
        contractors[Ds.Id] = new(Ds.Id, "", "", "", "", "");
        SqlServerKsPrintData.RequireContractorCoverage(docs, contractors);
    }

}
