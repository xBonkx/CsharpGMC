using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedLetterDraftCreateTests
{
    private static readonly SqlServerLetters.DraftCreateOwner Main=new(7,11,3,"Object","main",null,2,
        "0000000000CA008A","A-3",new DateTime(2026,1,2),"Full Customer","  Customer  ","Construction","Annex-8","C-11");
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static readonly DateTime Day=new(2026,12,30);

    [Theory]
    [InlineData("main","Annex-8")]
    [InlineData("dop","C-11")]
    public void FirstDraftUsesExistingLegalProjectionAndAbsenceNotAnUpdate(string kind,string ownNumber)
    {
        var owner=Main with {Kind=kind,Parent=kind=="main"?null:4};
        var id=Guid.NewGuid();var session=Guid.NewGuid();var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),4,1,2);
        var d=owner.NewLetter(id,Day,"30.12-01");
        Assert.Equal(id,d.Id);Assert.Equal(7L,d.ObjectId);Assert.Equal(11L,d.ContractId);Assert.Equal(3L,d.AgreementId);
        Assert.Equal("Customer",d.Recipient);Assert.Contains(ownNumber,d.ContractLabel);
        Assert.Equal("30.12.2026",d.Date);Assert.True(d.NumberAuto);Assert.Equal(0L,d.Revision);
        Assert.Null(d.Sent);Assert.Empty(d.Files);Assert.Empty(d.Releases);
        var cmd=SqlServerLetters.DraftCreateCommand.FromPrepared(Nonce,cursor,owner,d,Guid.NewGuid(),session);
        Assert.True(cmd.Intent.NativeLetterDraft);Assert.True(cmd.Intent.HasGuidTargets);
        Assert.Equal(SqlServerLetters.DraftCreateCommand.FixtureKind,cmd.Kind);Assert.True(cmd.ForDocument(7,11));
        Assert.False(cmd.ForDocument(7,12));Assert.Equal(id,cmd.LetterId);
        Assert.Equal(3,cmd.Intent.Changes.Count);
        Assert.All(cmd.Intent.Changes,c=>{Assert.Equal(SqlWriteEntity.Letter,c.Target.Entity);Assert.Equal(id,c.Target.GuidId);});
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Field=="exists" && c.Expected.MatchesNative(false) && c.Desired.MatchesNative(true));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Field=="revision" && c.Expected.MatchesNative(null) && c.Desired.MatchesNative(1L));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Expected.MatchesNative(null));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Agreement && e.Target.Id==3);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Contract && e.Target.Id==11 && e.Target.Field=="letter_owner_digest");
        var generated=SqlWriteGeneratedIds.Encode(cmd.Intent,Nonce,[97L]);
        Assert.Equal(97L,SqlWriteGeneratedIds.Decode(generated,cmd.Intent,Nonce,1).Single());
        var forged=new SqlWriteIntent(cmd.Intent.OperationId,session,cmd.Kind,cmd.Intent.Changes,
            protocolEpoch:cursor.ProtocolEpoch);
        Assert.False(forged.NativeLetterDraft);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrepareScope(forged));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("history")]
    [InlineData("body")]
    [InlineData("files")]
    [InlineData("releases")]
    [InlineData("manual number")]
    public void CallerCannotAttachAnExistingOrDirtyPayloadAtCreation(string what)
    {
        var d=Main.NewLetter(Guid.NewGuid(),Day,"30.12-01");
        switch(what)
        {
            case "owner":d.ContractId++;break;
            case "history":d.Revision=1;break;
            case "body":d.Body="nonblank";break;
            case "files":d.Files.Add(new());break;
            case "releases":d.Releases.Add("exports/file.pdf");break;
            default:d.NumberAuto=false;break;
        }
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.DraftCreateCommand.FromPrepared(Nonce,
            new(Guid.NewGuid(),4,1,2),Main,d,Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void NativeCreateRegistryIsOptInGuidGenerationWithExistingDraftDependency()
    {
        const string parameter="@manifestLetterDraftCreateKind";
        const string prerequisite="@manifestLetterDraftKind";
        var kind=SqlServerLetters.DraftCreateCommand.FixtureKind;
        using var v1=new Microsoft.Data.SqlClient.SqlCommand();
        using var v2=new Microsoft.Data.SqlClient.SqlCommand();
        _=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(v1,false);
        var predicate=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(v2,true);
        Assert.False(v1.Parameters.Contains(parameter));
        Assert.False(v1.Parameters.Contains(prerequisite));
        Assert.Equal(kind,v2.Parameters[parameter].Value);
        Assert.Equal(SqlServerLetters.DraftCommand.FixtureKind,v2.Parameters[prerequisite].Value);
        string Flag(string p)
        {
            var proof="MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH("+p+
                ") AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),"+p+") THEN 1 ELSE 0 END) AS ";
            var match=System.Text.RegularExpressions.Regex.Match(predicate,
                System.Text.RegularExpressions.Regex.Escape(proof)+@"(k[0-9]+)\b");
            Assert.True(match.Success);
            return "flags."+match.Groups[1].Value+"=1";
        }
        Assert.Contains("CASE WHEN "+Flag(prerequisite)+" AND "+Flag(parameter)+" THEN 1 ELSE 0 END",predicate);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        using var fence=new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(fence,kind);
        Assert.Equal(kind,fence.Parameters["@generatedFenceKind"].Value);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,fence.CommandText);
    }

    [Theory]
    [InlineData(true,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,1,true,false,"INCOMPATIBLE","GUID_DRAFT_OR_NATIVE_LEGAL_RANGES_NOT_VERIFIED")]
    [InlineData(true,1,true,true,"READY","METADATA_ONLY")]
    [InlineData(false,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    public void CreationMetadataStatusDoesNotPretendToVerifyLiveActivation(bool installed,int state,bool generated,bool ready,
        string status,string reason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(c=>c.Kind==SqlServerLetters.DraftCreateCommand.FixtureKind);
        var result=SqlRuntimeOptionalAdapterStatus.Classify(capability,installed,state,true,generated,letterCreateShape:ready);
        Assert.Equal(status,result.Status);Assert.Equal(reason,result.Reason);
    }

    [Fact]
    public void EqualRenderedLegalCustomerButDifferentNativeWitnessChangesFirstGenerationFingerprint()
    {
        var op=Guid.NewGuid();var session=Guid.NewGuid();var id=Guid.NewGuid();var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),4,1,2);
        var other=Main with {CustomerOrg="Customer"};
        var d=Main.NewLetter(id,Day,"30.12-01");
        Assert.Equal(d.Recipient,other.NewLetter(id,Day,"30.12-01").Recipient);
        var original=SqlServerLetters.DraftCreateCommand.FromPrepared(Nonce,cursor,Main,d,op,session);
        var revised=SqlServerLetters.DraftCreateCommand.FromPrepared(Nonce,cursor,other,d,op,session);
        Assert.NotEqual(original.Intent.RequestFingerprint,revised.Intent.RequestFingerprint);
        Assert.Throws<ArgumentException>(()=>SqlWriteIntent.CreateFirstLetterDraft(op,session,cursor.ProtocolEpoch,
            id,7,11,3,"not-evidence",new string('A',64)));
    }
}
