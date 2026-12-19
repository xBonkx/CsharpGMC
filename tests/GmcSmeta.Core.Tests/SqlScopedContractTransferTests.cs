using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlServerWorkspace;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedContractTransferTests
{
    [Fact]
    public void ScopedTransferRequiresOneTransactionAndVerifiedGeneratedIdentity()
    {
        const string relative = "src/GmcSmeta.Core/Db";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var scoped = File.ReadAllText(Path.Combine(root.FullName, relative,"SqlServerWorkspace.ContractTransfer.Scoped.cs"));
        var legacy = File.ReadAllText(Path.Combine(root.FullName, relative,"SqlServerWorkspace.ContractTransfer.cs"));
        Assert.DoesNotContain("BumpRevision(", scoped);
        Assert.DoesNotContain("tx.Commit(", scoped);
        Assert.Contains("MoveTransferMember(", legacy);
        Assert.Contains("MoveTransferMember(", scoped);
        var start = scoped.IndexOf("ApplyAndRecord(",StringComparison.Ordinal);
        var journal = scoped.IndexOf("SqlWriteReceiptStore.Record(",start,StringComparison.Ordinal);
        var proof = scoped.IndexOf("RequirePostimage(",journal,StringComparison.Ordinal);
        Assert.True(start>=0 && journal>start && proof>journal);
        var confirmation = scoped[scoped.IndexOf("ReadConfirmedAsync(",StringComparison.Ordinal)..];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed",confirmation);
        Assert.Contains("ReadGenerated",confirmation);
        Assert.DoesNotContain("MoveTransferMember(",confirmation);
    }

    private static SqlContractTransferCommand.Basis Basis(string? annex = "002 ")
    {
        SqlWriteValue V(object? v) => SqlWriteValue.From(v);
        var print = new SqlServerKsRequisites.Values(2,"A","","","","","","","","","","","","");
        var card = new SqlServerAgreements.Values(41,2,"02","01.01.2026",3,"","","","","","",print);
        var doc = new TransferDocument(10,2,"main",null)
        {
            LegalId=41,Order=2,NativeHeader=new(V("02"),V("01.01.2026"),V(3L),V(20d),V(""),V(false),V(null),V(null))
              { AnnexNumber=V(annex) }
        };
        return new(new(2,"A",null),new(4,"B",null),new(doc,"Приложение",V(0),V(false)),
            new(card,V(new DateTime(2026,1,1)),SqlEmptyObjectAgreementCreate.NativeValues(card)),
            [-63L,125L],new SqlWriteFeedCursor(Guid.NewGuid(),5,1,2));
    }

    private static SqlContractTransferCommand Command(SqlContractTransferCommand.Basis basis,Guid op,Guid owner) =>
        new("0123456789abcdef0123456789abcdef",basis,op,owner);

    [Fact]
    public void ConfirmedBasisBindsBothObjectsAndTheExactAnnexNumber()
    {
        var b = Basis();
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var command = Command(b,operation,owner);
        Assert.Equal(3,command.Intent.Changes.Count);
        var scope = command.PrepareScope(command.Intent);
        foreach (var id in new[]{b.Source.Id,b.Target.Id})
            Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,id,SqlWriteScopeRole.Membership) &&
                r.Mode==SqlWriteLockMode.Exclusive);
        var actual = b.Annex.Doc.NativeHeader!;
        var changed = b with { Annex=b.Annex with { Doc=b.Annex.Doc with
            { NativeHeader=actual with { AnnexNumber=SqlWriteValue.From("002") } } } };
        Assert.NotEqual(command.Intent.RequestFingerprint,Command(changed,operation,owner).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrepareScope(Command(changed,operation,owner).Intent));
        Assert.Throws<InvalidOperationException>(()=>command.Apply(null!,null!,command.Intent));
    }

    [Fact]
    public void RefusesLockedStageAndNativeCloneNormalization()
    {
        var b=Basis();
        var owner=Guid.NewGuid();
        var op=Guid.NewGuid();
        var locked=b.Annex.Doc.NativeHeader! with { Locked=SqlWriteValue.From(true) };
        Assert.Throws<SqlWriteDependencyException>(()=>Command(b with
            { Annex=b.Annex with { Doc=b.Annex.Doc with { NativeHeader=locked } } },op,owner));
        Assert.Throws<SqlWriteDependencyException>(()=>Command(b with
            { Annex=b.Annex with { StageNo=SqlWriteValue.From(1) } },op,owner));
        var padded=b.Card.Native.ToArray();
        padded[0]=SqlWriteValue.From("02 ");
        Assert.Throws<SqlWriteDependencyException>(()=>Command(b with
            { Card=b.Card with { Data=b.Card.Data with { Number="02 " },Native=padded } },op,owner));
    }
}
