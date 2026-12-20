using System.Data;
using GmcSmeta.Core.Db;
using Xunit;
using static GmcSmeta.Core.Db.SqlServerWorkspace;

namespace GmcSmeta.Core.Tests;

public sealed class OwnedLegalTransferTests
{
    [Fact]
    public void TransferRecordsTheExactReceiptBeforeProvingTerminalStateWithoutLegacyRevision()
    {
        const string path="src/GmcSmeta.Core/Db/SqlServerWorkspace.ContractTransferOwned.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"AGENTS.md"))) root=root.Parent;
        Assert.NotNull(root);
        var full=Path.Combine(root!.FullName,path);
        Assert.True(File.Exists(full),"Missing scoped transfer adapter.");
        var file=File.ReadAllText(full);
        var route=file.Split("internal SqlWriteReceipt ApplyAndRecord(",StringSplitOptions.None)[1]
            .Split("internal Task<long> ReadConfirmedTargetLegalIdAsync(",StringSplitOptions.None)[0];
        var apply=route.IndexOf("ApplyContractTransferInTransaction(",StringComparison.Ordinal);
        var journal=route.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal);
        var terminal=route.IndexOf("VerifyOwnedTransferPostimage(",StringComparison.Ordinal);
        var audit=route.IndexOf("RequireExactWorkspaceAudit(",StringComparison.Ordinal);
        Assert.True(apply>=0 && apply<journal && journal<terminal && terminal<audit);
        Assert.Contains("WHERE id=@id AND ts=@ts",route);
        Assert.Contains("journal_table_object_id=@journal AND journal_tracking_begin_version=@tracking",file);
        Assert.DoesNotContain("BumpRevision",file);
        Assert.DoesNotContain("CheckRevision",file);
        Assert.DoesNotContain("tx.Commit(",file);
    }

    static readonly Guid Epoch=Guid.Parse("5ab4f5c2-56ad-41e6-b87a-a3f293f891f8");
    static readonly string Deployment=Guid.Parse("80e650d2-872e-43cc-a1e9-c7fa9334d8e6").ToString("N");

    [Fact]
    public void ConfirmationCanOnlyTransferBothExactOwnersAndTheOriginalGroup()
    {
        var before=Basis();
        before.RequireSame(Basis());
        var otherJournal=new SqlWriteFeedCursor(Epoch,31,9,307);
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(otherCursor:otherJournal)));
        var member=before.Documents[1];
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(
            otherDestination:before.Destination with{ Site=SqlWriteValue.From("") })));
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(
            otherSource:before.Source with{ Name=SqlWriteValue.From("Другой объект") })));
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(
            otherMembers:[before.Documents[0],member with { Order=73 }])));
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(
            otherMembers:[before.Documents[0],member with { NativeHeader=member.NativeHeader! with
                { AnnexNumber=SqlWriteValue.From("") } }])));
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(
            otherMembers:[before.Documents[0],member with { Id=41 }])));
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(
            otherMembers:[before.Documents[0]])));
        var legal=before.LegalSourceValues.ToArray();
        legal[3]=SqlWriteValue.From(null); // The same caption, different native legal row.
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(otherNative:legal)));
        Assert.Throws<SqlWriteDependencyException>(()=>Basis(otherDestination:before.Source));
        Assert.Throws<SqlWriteDependencyException>(()=>Basis(
            otherMembers:[before.Documents[0],member with { LegalId=700 }]));
    }

    [Fact]
    public void GroupIsImmutableAndTransferConflictsWithBothObjectMembershipsButNotUnrelatedObjects()
    {
        var original=Basis();
        var input=original.Documents.ToArray();
        var captured=Basis(otherMembers:input);
        input[0]=input[0] with { Order=30 };
        Assert.Equal(original.Documents[0],captured.Documents[0]);
        Assert.Equal(original.Baseline,captured.Baseline);
        var scope=TransferScope(captured);
        Assert.True(scope.ConflictsWith(SqlEmptyObjectAgreementCreate.Scope(20)));
        Assert.True(scope.ConflictsWith(SqlEmptyObjectAgreementCreate.Scope(30)));
        Assert.False(scope.ConflictsWith(SqlEmptyObjectAgreementCreate.Scope(40)));
        Assert.True(scope.ConflictsWith(new([
            new(new(SqlWriteEntity.Contract,32,SqlWriteScopeRole.State),SqlWriteLockMode.Shared)])));
        Assert.True(scope.ConflictsWith(new([
            new(new(SqlWriteEntity.Agreement,44,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Shared)])));
        Assert.Equal(scope.Requests.Select(x=>x.Key.Resource).Order(StringComparer.Ordinal),
            scope.Requests.Select(x=>x.Key.Resource));
    }

    [Fact]
    public void IntentInvalidatesBothFoldersAndEveryMemberWithoutInventingTheGeneratedLegalId()
    {
        var command=new SqlOwnedLegalTransfer(Deployment,Basis(),Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal(Epoch,command.Intent.ProtocolEpoch);
        Assert.Equal(new long[] {20,30},command.Intent.Changes.Where(x=>x.Target.Entity==SqlWriteEntity.Object)
            .Select(x=>x.Target.Id));
        Assert.Equal(new long[] {31,32},command.Intent.Changes.Where(x=>x.Target.Entity==SqlWriteEntity.Contract)
            .Select(x=>x.Target.Id));
        Assert.All(command.Intent.Changes,x=>Assert.NotEqual(x.Expected,x.Desired));
        if(!SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(command.Kind))
            Assert.Throws<SqlWriteDependencyException>(()=>command.PrepareScope(command.Intent));
    }

    [Fact]
    public void RecoveryUsesTheDurablePhysicalIdentityRatherThanAnySelectableOrPreviouslyAcknowledgedCard()
    {
        var original=Basis();
        var command=new SqlOwnedLegalTransfer(Deployment,original,Guid.NewGuid(),Guid.NewGuid());
        var payload=SqlWriteGeneratedIds.Encode(command.Intent,Deployment,[55]);
        long Recover(byte[]? ack,byte[]? stored)=>
            SqlOwnedLegalTransfer.DecodeTransferReceipt(command.Intent,Deployment,original.SourceLegalId,ack,stored);
        Assert.Equal(55,Recover(payload,payload));
        Assert.Equal(55,Recover(null,payload));
        Assert.Throws<InvalidDataException>(()=>Recover(payload,null));
        Assert.Throws<InvalidDataException>(()=>Recover(SqlWriteGeneratedIds.Encode(command.Intent,Deployment,[56]),payload));
        Assert.Throws<InvalidDataException>(()=>Recover(null,SqlWriteGeneratedIds.Encode(command.Intent,Deployment,[44])));
        var other=new SqlOwnedLegalTransfer(Deployment,original,Guid.NewGuid(),command.Intent.ClientSessionId);
        Assert.Throws<InvalidDataException>(()=>Recover(null,SqlWriteGeneratedIds.Encode(other.Intent,Deployment,[55])));
    }

    private static TransferOriginal Basis(TransferEndpoint? otherSource=null,TransferEndpoint? otherDestination=null,
        TransferDocument[]? otherMembers=null,SqlWriteValue[]? otherNative=null,SqlWriteFeedCursor? otherCursor=null)
    {
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var capture=otherCursor??new SqlWriteFeedCursor(Epoch,31,9,306);
        var source=otherSource??new(20,V("Откуда"),V(""),V(null));
        var target=otherDestination??new(30,V("Куда"),V(""),V(null));
        var print=new SqlServerKsRequisites.Values(20,"Откуда","","","","","","","","","","","",SitePart:"");
        var legal=new SqlServerAgreements.Values(44,20,"№ 123","",null,"","","","","","",print);
        var header=new TransferNativeHeader(V("100"),V(null),V(null),V(20d),V(""),V(false),V(""),V(null))
            { AnnexNumber=V(null) };
        return new(capture,31,source,target,legal,otherNative??SqlEmptyObjectAgreementCreate.NativeValues(legal),
            otherMembers??[
                new(31,20,"main",null){ Order=2,LegalId=44,NativeHeader=header },
                new(32,20,"dop",null){ Order=5,LegalId=44,BaseContractId=31,NativeHeader=header }
            ]);
    }
}
