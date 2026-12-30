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
    public void SourceVersionAndExactOrdinaryMembersCannotBeRelaxed()
    {
        var before=Basis();
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(otherStamp:before.LegalSourceStamp with {Version="0000000000000002"})));
        Assert.Throws<DBConcurrencyException>(()=>before.RequireSame(Basis(otherStamp:before.LegalSourceStamp with {CreatedUtc=before.LegalSourceStamp.CreatedUtc.AddTicks(1)})));
        Assert.Throws<SqlWriteDependencyException>(()=>Basis(otherStamp:before.LegalSourceStamp with {Version="not a native rowversion"}));
        var member=before.Documents[1];
        Assert.Throws<SqlWriteDependencyException>(()=>Basis(otherMembers:[before.Documents[0],member with {StageOf=31}]));
        Assert.Throws<SqlWriteDependencyException>(()=>Basis(otherMembers:[before.Documents[0],member with {
            NativeHeader=member.NativeHeader! with {Locked=SqlWriteValue.From(true)}}]));
        Assert.Equal((SqlWriteScopeLocks.MaxDomainRequests-12)/4,MaxOwnedTransferMembers);
    }

    [Fact]
    public void OptionalActivationRequiresNativeLegalMembershipRangesAndStrictGeneratedReader()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var shape=File.ReadAllText(Path.Combine(db,"SqlServerWorkspace.ContractTransferAvailability.cs"));
        Assert.Contains("SqlExcelCreateCommand.ReviewedLegalShape(conn,tx,token,ds:true,firstMain:true)",shape);
        Assert.Contains("SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate",shape);
        Assert.Contains("SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof",shape);
        Assert.Contains("IncomingMetadataVisiblePredicate",shape);
        Assert.Contains("p1.name=N'agreement_id' AND r1.name=N'id'",shape);
        Assert.Contains("p2.name=N'object_id' AND r2.name=N'object_id'",shape);
        Assert.Contains("f.is_disabled=0 AND f.is_not_trusted=0",shape);
        Assert.Contains("dbo.movements m",shape);
        Assert.Contains("base_contract_id=@id",shape);
        // Restored standard schema32 keeps stage_no SQL BIGINT; its display
        // reader narrows checked, and the transfer admits only SQL NULL.
        Assert.Contains("(N'contracts',N'stage_no',N'bigint',8,1)",shape);
        Assert.DoesNotContain("(N'contracts',N'stage_no',N'int',4,1)",shape);
        Assert.Equal(2,shape.Split("N'stage_no'",StringSplitOptions.None).Length);
        Assert.Contains("stage_of IS NOT NULL OR stage_no IS NOT NULL OR stage_rest<>0 OR locked<>0",shape);
        Assert.Contains("RequireNoIncomingLegalTransferArchive(conn,tx,source,destination",shape);
        var archives=File.ReadAllText(Path.Combine(db,"TrashExternalDependencies.cs"));
        var transfer=archives.Split("internal static void RequireNoIncomingLegalTransferArchive(")[1].Split("// Only the exact own-copy")[0];
        Assert.Contains("objects=new[] {new {id=source},new {id=destination}}",transfer);
        Assert.Contains("agreements=agreements.Select(id=>new {id})",transfer);
        Assert.Contains("RequireNoExternalDependencies(conn,tx,snapshot,typedDependency:true)",transfer);
        var source=File.ReadAllText(Path.Combine(db,"SqlServerWorkspace.ContractTransferOwned.cs"));
        Assert.Contains("RequireOwnedLegalTransferShape(conn,tx,ct)",source);
        Assert.Contains("RequireOwnedLegalTransferShape(conn,tx,default)",source);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token)",source);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(conn,tx,Intent,1,token)",source);
        Assert.Equal(2,source.Split("RequireAdditionalOwnedTransferHistory(",StringSplitOptions.None).Length-1);
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal Task<long> ReadConfirmedTargetLegalIdAsync(")[0];
        Assert.True(apply.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal)<
                    apply.IndexOf("ReadTransferIdentity(conn,tx,default)",StringComparison.Ordinal));
        Assert.True(apply.IndexOf("ReadTransferIdentity(conn,tx,default)",StringComparison.Ordinal)<
                    apply.IndexOf("VerifyOwnedTransferPostimage(",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{\"DocumentId\":32}",true)]
    [InlineData("{\"document_id\":31}",true)]
    [InlineData("{\"agreement_id\":44}",true)]
    [InlineData("{\"ContractId\":32}",true)]
    [InlineData("{\"DocumentId\":900,\"AgreementId\":800}",false)]
    [InlineData("{\"person_id\":52}",false)]
    public void HistoricalOrderCannotHideAnIncomingDocumentOrAgreement(string payload,bool expected)
    {
        var scope=TrashDependencyScope.FromSnapshot(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            objects=new[] {new {id=20},new {id=30}},
            contracts=new[] {new {id=31},new {id=32}},
            agreements=new[] {new {id=44}}
        }));
        Assert.Equal(expected,TransferOrderReferences(scope,payload));
        Assert.Throws<SqlWriteDependencyException>(()=>TransferOrderReferences(scope,"{\"DocumentId\":900,\"document_id\":901}"));
        Assert.Throws<SqlWriteDependencyException>(()=>TransferOrderReferences(scope,"{\"DocumentId\":900,\"ContractId\":901}"));
        Assert.Throws<SqlWriteDependencyException>(()=>TransferOrderReferences(scope,"{\"DocumentId\":\"32\"}"));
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
        TransferDocument[]? otherMembers=null,SqlWriteValue[]? otherNative=null,SqlWriteFeedCursor? otherCursor=null,TransferLegalStamp? otherStamp=null)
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
            ],otherStamp??new("0000000000000001",new DateTime(2026,1,1)));
    }
}
