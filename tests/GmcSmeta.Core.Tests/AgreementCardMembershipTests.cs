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
            new(Document(2,9,"dop",44,true) with { BaseContractId=1 },""),
        ];
        SqlServerWorkspace.RequireSameAgreementDocuments(displayed,new HashSet<(long, string, int?, int?)>{(2,"dop",1,null),(1,"main",null,null)});
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireSameAgreementDocuments(displayed,new HashSet<(long, string, int?, int?)>{(1,"main",null,null),(3,"dop",null,null)}));
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireSameAgreementDocuments(displayed,new HashSet<(long, string, int?, int?)>{(2,"dop",1,null)}));
    }

    [Theory]
    [InlineData("dop", null, null)]
    [InlineData("MAIN", null, null)]
    [InlineData("main ", null, null)]
    [InlineData("main", 0, null)]
    [InlineData("main", 12, null)]
    [InlineData("main", null, 0)]
    [InlineData("main", null, 12)]
    public void SameDocumentIdWithDifferentRoleOrNullablePeerIsRejected(string kind, int? baseId, int? stageOf)
    {
        SqlServerWorkspace.AgreementCardDocument[] displayed = [new(Document(1,9,"main",44,true),"")];
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireSameAgreementDocuments(displayed,
                new HashSet<(long, string, int?, int?)> { (1,kind,baseId,stageOf) }));
    }

    private static DocRow Document(int id,int owner,string kind,long? linked,bool active) =>
        new(id,owner,kind,"","Title","Name","Number","Date",false,0,0,0,0)
        {
            LegalIdentity=linked is long legal ? new DocumentLegalIdentity(legal,active,"","",null,"") : null
        };
}
