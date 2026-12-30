using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlDirectoryReorderAdmissionTests
{
    private static readonly string Nonce=Guid.NewGuid().ToString("N");
    private static readonly Guid Epoch=Guid.NewGuid(), Session=Guid.NewGuid();
    private static SqlCarActiveCommand.Snapshot Basis()=>new(new(Epoch,13,9,47),
        [new(1,"A","post","","","","",true,1),new(2,"B","post","","","","",true,2)],
        [new(1,"A","A111PA","",true,1),new(2,"B","B222PE","",true,2)],PersonReorderReady:true,CarReorderReady:true);
    private static SqlDirectoryReorderCommand Make(bool person)=>
        new(Nonce,Basis(),person,false,[1L,2L],2,-1,Guid.NewGuid(),Session);

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void ExactTypedReorderUsesExistingNumericReceiptAndNotificationReader(bool person)
    {
        var adapter=Make(person);var intent=adapter.Intent;
        intent.RequireDurableTargets();
        var prepared=SqlWriteExecutor.Prepare(intent,adapter);
        Assert.Equal(Nonce,prepared.FixtureNonce);
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(intent.Kind,adapter));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(intent.Kind,Make(!person)));
        var another=Make(person);
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.Prepare(intent,another));
        var forged=new SqlWritePreparedCommand(intent,another,prepared.DomainScope,prepared.ExecutionScope,Nonce);
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.ExecutePrepared("never open SQL",forged));
        var wrongNonce=new SqlWritePreparedCommand(intent,adapter,prepared.DomainScope,prepared.ExecutionScope,Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.ExecutePrepared("never open SQL",wrongNonce));
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.Null(receipt.GeneratedIdentity);
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),intent);
        Assert.Equal(receipt.Changes,decoded.Changes);
        var notification=SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,Epoch),intent.OperationId,
            intent.ClientSessionId,Epoch,intent.RequestFingerprint,14);
        Assert.Equal(intent.Changes.Select(c=>c.Target),notification.Targets);
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,intent,schema32FixtureNonce:Nonce);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)",entry.CommandText);
        Assert.DoesNotContain(SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql,entry.CommandText);
        using var fence=new SqlCommand();
        SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(fence,intent.Kind);
        Assert.Equal(intent.Kind,fence.Parameters["@catalogFenceKind"].Value);
        Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate,fence.CommandText);
        Assert.Contains("protocol_version=2 AND enabled=1",fence.CommandText);
        Assert.False(fence.Parameters.Contains("@generatedFenceKind"));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void DifferentKindWrongRankFieldOrMissingExactProofCannotEnterDurableWriter(bool person)
    {
        var command=Make(person);var intent=command.Intent;
        var changes=intent.Changes.ToArray();var digest=intent.Expectations.Single(x=>x.Target.Field==SqlDirectoryReorderCommand.OrderField);
        var wrong=changes.ToArray();wrong[0]=wrong[0] with {Target=new(wrong[0].Target.Entity,wrong[0].Target.Id,"active")};
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),Session,intent.Kind,wrong,[digest],protocolEpoch:Epoch).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),Session,intent.Kind,changes,protocolEpoch:Epoch).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),Session,intent.Kind,changes,
            [digest with {Expected=SqlWriteValue.From("wrong") }],protocolEpoch:Epoch).RequireDurableTargets());
        var wrongKind=person?SqlPersonCreateCommand.FixtureKind:SqlCarCreateCommand.FixtureKind;
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),Session,wrongKind,changes,[digest],protocolEpoch:Epoch).RequireDurableTargets());
        if(person) Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),Session,SqlCarActiveCommand.FixtureKind,changes,[digest],protocolEpoch:Epoch).RequireDurableTargets());
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void OptionalNonGeneratedKindsRequireOwnExactRowAndNativeShape(bool person)
    {
        var kind=Make(person).Kind;var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(c=>c.Kind==kind);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.False(capability.RequiresGeneratedIdentity);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        Assert.Equal("MISSING",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,0,true,false).Status);
        Assert.Equal("ADAPTER_DISABLED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,2,true,false).Reason);
        Assert.Equal("DIRECTORY_REORDER_NATIVE_SHAPE_OR_RIGHTS_NOT_VERIFIED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false).Reason);
        Assert.Equal("INCOMPATIBLE",SqlRuntimeOptionalAdapterStatus.Classify(capability,false,1,true,false,directoryReorderShape:true).Status);
        Assert.Equal("READY",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false,directoryReorderShape:true).Status);
        using var legacy=new SqlCommand();using var guidRuntime=new SqlCommand();
        var proof=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(legacy,false);
        var guidProof=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(guidRuntime,true);
        var param=person?"@manifestPersonReorderKind":"@manifestCarReorderKind";
        Assert.Equal(kind,legacy.Parameters[param].Value);Assert.Equal(kind,guidRuntime.Parameters[param].Value);
        Assert.Contains("DATALENGTH("+param+")",proof);Assert.Contains("DATALENGTH("+param+")",guidProof);
    }

    [Fact]
    public void OfficialActivationIndependentAndUnknownCommitUsesReadOnlyStatus()
    {
        var app=AppResourceSource.AppDirectory();var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var upgrade=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var activation=upgrade[upgrade.IndexOf("internal static bool EnablePersonReorder",StringComparison.Ordinal)..
            upgrade.IndexOf("internal static bool EnableCompanyDelete",StringComparison.Ordinal)];
        Assert.Contains("SqlDirectoryReorderCommand.PersonFixtureKind",activation);
        Assert.Contains("SqlDirectoryReorderCommand.FixtureKind",activation);
        Assert.Contains("ReviewedDirectoryReorderShape(c,t,person:true)",activation);
        Assert.Contains("ReviewedDirectoryReorderShape(c,t,person:false)",activation);
        Assert.DoesNotContain("EnablePersonCreate",activation);Assert.DoesNotContain("HasExactGeneratedIdentitySlot",activation);Assert.DoesNotContain("GRANT",activation);
        var setup=File.ReadAllText(Path.Combine(app,"..","..","tools","runtime-setup","GmcSmeta.RuntimeSetup","Program.cs"));
        Assert.Contains("--enable-person-reorder",setup);Assert.Contains("--enable-car-reorder",setup);
        Assert.Contains("Inspect --person-reorder-status; do not retry an uncertain activation.",setup);
        Assert.Contains("Inspect --car-reorder-status; do not retry an uncertain activation.",setup);
        var status=setup[setup.IndexOf("if (optionalStatus || supplierDirectoryStatus || directoryCreateStatus || directoryReorderStatus || personDeleteStatus || carDeleteStatus)",StringComparison.Ordinal)..
            setup.IndexOf("using var conn = new SqlConnection(target.ConnectionString)",StringComparison.Ordinal)];
        Assert.Contains("SqlRuntimeOptionalAdapterStatus.Read",status);
        Assert.Contains("personReorderStatus?SqlDirectoryReorderCommand.PersonFixtureKind:SqlDirectoryReorderCommand.FixtureKind",status);
        Assert.DoesNotContain("Backup(",status);Assert.DoesNotContain("EnableKind",status);
        var preparation=File.ReadAllText(Path.Combine(db,"SqlWritePreparation.cs"));
        Assert.Contains("SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind or SqlPersonDeleteCommand.FixtureKind or SqlCarDeleteCommand.FixtureKind)",preparation);
        Assert.Contains("SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(command, intent.Kind)",preparation);
    }
}
