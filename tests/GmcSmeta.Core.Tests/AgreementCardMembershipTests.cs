using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementCardMembershipTests
{
    [Theory]
    [InlineData("main", 9, 44L, true, true, 44L, true)]
    [InlineData("dop", 9, 44L, true, true, 44L, true)]
    [InlineData("MAIN", 9, 44L, true, true, 44L, false)]
    [InlineData("main ", 9, 44L, true, true, 44L, false)]
    [InlineData("kp", 9, 44L, true, true, 44L, false)]
    [InlineData("main", 8, 44L, true, true, 44L, false)]
    [InlineData("main", 9, 44L, false, true, 44L, false)]
    [InlineData("main", 9, 45L, true, true, 44L, false)]
    [InlineData("main", 9, null, false, true, 44L, false)]
    [InlineData("main", 9, 44L, true, true, null, false)]
    [InlineData("dop", 9, null, false, false, null, true)]
    public void DisplayFiltersExactKindActiveCardAndOwner(string kind,int owner,long? linked,bool active,
        bool legalEnabled,long? selected,bool expected)
    {
        var row=Document(1,owner,kind,linked,active);
        Assert.Equal(expected,SqlServerWorkspace.IsAgreementCardDocument(row,9,legalEnabled,selected));
    }

    [Fact]
    public void SameCountReassociationIsRejectedButOrderAndSignedStateDoNotChangeMembership()
    {
        SqlServerWorkspace.AgreementCardDocument[] displayed=
        [
            new(Document(1,9,"main",44,true) with { Locked=true },""),
            new(Document(2,9,"dop",44,true),""),
        ];
        SqlServerWorkspace.RequireSameAgreementDocuments(displayed,new HashSet<long>{2,1});
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireSameAgreementDocuments(displayed,new HashSet<long>{1,3}));
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireSameAgreementDocuments(displayed,new HashSet<long>{2}));
    }

    private static DocRow Document(int id,int owner,string kind,long? linked,bool active) =>
        new(id,owner,kind,"","Title","Name","Number","Date",false,0,0,0,0)
        {
            LegalIdentity=linked is long legal ? new DocumentLegalIdentity(legal,active,"","",null,"") : null
        };
}
