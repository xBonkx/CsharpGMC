using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlDirectoryCreateAdmissionTests
{
    private static readonly string Nonce=Guid.NewGuid().ToString("N");
    private static readonly Guid Epoch=Guid.NewGuid(), Session=Guid.NewGuid();
    private static SqlCarActiveCommand.Snapshot Basis()=>new(new(Epoch,13,9,47),[],[],PersonCreateReady:true,CarCreateReady:true);
    private static (ISqlWriteAdapter Adapter,SqlWriteIntent Intent) Make(bool person)
    {
        if(person)
        {
            var cmd=new SqlPersonCreateCommand(Nonce,Basis(),new(0,"QA Employee","Post","","Note","","",true,0),Guid.NewGuid(),Session);
            return (cmd,cmd.Intent);
        }
        else
        {
            var cmd=new SqlCarCreateCommand(Nonce,Basis(),new(0,"QA car","A123BC77","Note",true,0),Guid.NewGuid(),Session);
            return (cmd,cmd.Intent);
        }
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void OwnExactTypedIntentUsesCompatibleNumericReceiptAndNotificationReader(bool person)
    {
        var (adapter,intent)=Make(person);
        intent.RequireDurableTargets();
        var prepared=SqlWriteExecutor.Prepare(intent,adapter);
        Assert.Equal(Nonce,prepared.FixtureNonce);
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(intent.Kind,adapter));
        var other=Make(!person);
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(intent.Kind,other.Adapter));
        var another=Make(person);
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.Prepare(intent,another.Adapter));
        var forged=new SqlWritePreparedCommand(intent,another.Adapter,prepared.DomainScope,prepared.ExecutionScope,Nonce);
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.ExecutePrepared("never open SQL",forged));
        var wrongNonce=new SqlWritePreparedCommand(intent,adapter,prepared.DomainScope,prepared.ExecutionScope,Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.ExecutePrepared("never open SQL",wrongNonce));
        var change=Assert.Single(intent.Changes);
        var generated=SqlWriteGeneratedIds.Encode(intent,Nonce,[55L]);
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]){GeneratedIdentity=generated};
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),intent);
        Assert.Equal(receipt.Changes,decoded.Changes);
        var notification=SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,Epoch),intent.OperationId,
            intent.ClientSessionId,Epoch,intent.RequestFingerprint,14);
        Assert.Equal(change.Target,Assert.Single(notification.Targets));
        Assert.Equal(55L,Assert.Single(SqlWriteGeneratedIds.Decode(generated,intent,Nonce,1)));
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,intent,schema32FixtureNonce:Nonce);
        Assert.Contains(SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql,entry.CommandText);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)",entry.CommandText);
        using var recovery=new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery,intent.Kind);
        Assert.Equal(intent.Kind,recovery.Parameters["@generatedFenceKind"].Value);
        Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate,recovery.CommandText);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void CreationKindsNeverAdmitGenericSameEntityWrongFieldOrSpoofedIdentity(bool person)
    {
        var (_,intent)=Make(person); var original=Assert.Single(intent.Changes);
        SqlWriteIntent Changed(SqlWriteChange c,string? kind=null)=>new(Guid.NewGuid(),Session,kind??intent.Kind,[c],protocolEpoch:Epoch);
        Assert.Throws<SqlWriteDependencyException>(()=>Changed(original with {Target=new(original.Target.Entity,99,original.Target.Field)}).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>Changed(original with {Target=new(original.Target.Entity,1,"active")}).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>Changed(original with {Desired=SqlWriteValue.From("wrong")}).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>Changed(original with {Expected=SqlWriteValue.From("not absence")}).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>Changed(original with {Target=new(person?SqlWriteEntity.Car:SqlWriteEntity.Person,1,original.Target.Field)}).RequireDurableTargets());
        if(person) Assert.Throws<SqlWriteDependencyException>(()=>Changed(original,SqlCarActiveCommand.FixtureKind).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),Session,intent.Kind,[original],
            [new(new(SqlWriteEntity.Car,99,"active"),SqlWriteValue.From(false))],protocolEpoch:Epoch).RequireDurableTargets());
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void OnlyExactOptionalRowAndGeneratedSlotWithItsOwnShapeBecomesReady(bool person)
    {
        var (_,intent)=Make(person); var kind=intent.Kind;
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(c=>c.Kind==kind);
        Assert.True(capability.RequiresGeneratedIdentity);
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        Assert.Equal("MISSING",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,0,true,true).Status);
        Assert.Equal("ADAPTER_DISABLED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,2,true,true).Reason);
        Assert.Equal("GENERATED_ID_SLOT_NOT_VERIFIED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false,directoryCreateShape:true).Reason);
        Assert.Equal("DIRECTORY_CREATE_NATIVE_SHAPE_OR_RIGHTS_NOT_VERIFIED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,true).Reason);
        Assert.Equal("INCOMPATIBLE",SqlRuntimeOptionalAdapterStatus.Classify(capability,false,1,true,true,directoryCreateShape:true).Status);
        Assert.Equal("READY",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,true,directoryCreateShape:true).Status);
        using var oldReader=new SqlCommand(); using var guidReader=new SqlCommand();
        var legacy=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(oldReader,false);
        var guid=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(guidReader,true);
        var param=person?"@manifestPersonCreateKind":"@manifestCarCreateKind";
        Assert.Equal(kind,oldReader.Parameters[param].Value); Assert.Equal(kind,guidReader.Parameters[param].Value);
        Assert.Contains("DATALENGTH("+param+")",legacy); Assert.Contains("DATALENGTH("+param+")",guid);
        Assert.False(oldReader.Parameters.Contains("@manifestLetterDraftCreateKind"));
        Assert.True(guidReader.Parameters.Contains("@manifestLetterDraftCreateKind"));
    }

    [Fact]
    public void OfficialActivationIsIndependentAndUnknownCommitUsesReadOnlyStatus()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var upgrade=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var activation=upgrade[upgrade.IndexOf("internal static bool EnablePersonCreate",StringComparison.Ordinal)..
            upgrade.IndexOf("internal static bool EnableCompanyDelete",StringComparison.Ordinal)];
        Assert.Contains("SqlPersonCreateCommand.FixtureKind",activation);
        Assert.Contains("SqlCarCreateCommand.FixtureKind",activation);
        Assert.Contains("SqlServerPeopleAccess.ReviewedPersonCreateShape",activation);
        Assert.Contains("SqlServerPeopleAccess.ReviewedCarCreateShape",activation);
        Assert.DoesNotContain("EnablePersonActive",activation);
        Assert.DoesNotContain("GRANT",activation);
        Assert.DoesNotContain("EnsureRequiredRanges",activation);
        var setup=File.ReadAllText(Path.Combine(app,"..","..","tools","runtime-setup","GmcSmeta.RuntimeSetup","Program.cs"));
        Assert.Contains("--enable-person-create",setup);
        Assert.Contains("--enable-car-create",setup);
        Assert.Contains("Inspect --person-create-status; do not retry an uncertain activation.",setup);
        Assert.Contains("Inspect --car-create-status; do not retry an uncertain activation.",setup);
        var status=setup[setup.IndexOf("if (optionalStatus || supplierDirectoryStatus || directoryCreateStatus || directoryReorderStatus || personDeleteStatus || carDeleteStatus)",StringComparison.Ordinal)..
            setup.IndexOf("using var conn = new SqlConnection(target.ConnectionString)",StringComparison.Ordinal)];
        Assert.Contains("SqlRuntimeOptionalAdapterStatus.Read",status);
        Assert.Contains("SqlPersonCreateCommand.FixtureKind:SqlCarCreateCommand.FixtureKind",status);
        Assert.DoesNotContain("Backup(",status);
        Assert.DoesNotContain("EnableKind",status);
    }
}
