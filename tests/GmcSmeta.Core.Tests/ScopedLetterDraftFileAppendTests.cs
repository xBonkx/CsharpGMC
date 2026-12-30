using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedLetterDraftFileAppendTests
{
    private static string Hash(string v)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(v)));
    private static SqlServerLetters.DraftBasis Basis(bool ready=true,LetterAttachment? existing=null)
    {
        var d=new LetterDocument{Id=Guid.NewGuid(),ObjectId=9,ContractId=12,AgreementId=3,Revision=2,
            Date="25.12.2026",Number="25.12-01",Subject="prior",Body="unchanged"};
        if(existing is not null)d.Files.Add(existing);
        var raw=JsonSerializer.Serialize(d,LettersRules.Json);
        var key=new SqlServerLetters.CardKey(d.Id,d.Revision,9,12,9,12);
        var header=new SqlServerLetters.ObjectLetterHeader(d.Number,d.Date,d.Subject,d.Recipient,d.Status);
        var time=new DateTime(123456);var history=new SqlServerLetters.DraftHistory[]{
            new(7,1,time,raw.Length*2L,Hash(raw)),new(8,2,time,raw.Length*2L,Hash(raw))};
        return new("abcdef0123456789abcdef0123456789",new(Guid.NewGuid(),4,1,7),key,header,raw,time,time,history,true,true,true,ready);
    }
    private sealed class Evidence : SqlServerLetters.IDraftFileAppendEvidence
    {
        public LetterAttachment File{get;}
        public long Bytes{get;set;}=100;
        public string RootDigest{get;set;}=new string('A',64);
        internal int Checks;
        internal bool Disposed;
        internal Evidence()
        {
            var id=Guid.NewGuid();
            File=new(){Id=id,Title="synthetic",Kind="Приложение",Path=$"files/{id:N}.pdf",
                Pages=1,Included=true,Sha256=new string('a',64)};
        }
        public void RequireCurrent(LetterAttachment expected)
        {
            if(Disposed || JsonSerializer.Serialize(expected,LettersRules.Json)!=JsonSerializer.Serialize(File,LettersRules.Json))
                throw new InvalidDataException("physical witness changed");
            Checks++;
        }
        public void Dispose()=>Disposed=true;
    }

    [Fact]
    public void AppendIsSeparateKindWithSharedDraftReceiptAndExactAbsentChildProof()
    {
        using var e=new Evidence();var basis=Basis();var session=Guid.NewGuid();
        var cmd=SqlServerLetters.DraftCommand.CreateFileAppend(basis,e,Guid.NewGuid(),session);
        Assert.True(cmd.AppendsFile);Assert.True(cmd.Intent.NativeLetterDraft);Assert.True(cmd.Intent.HasGuidTargets);
        Assert.Equal(SqlServerLetters.DraftCommand.FileAppendFixtureKind,cmd.Kind);
        Assert.NotEqual(SqlServerLetters.DraftCommand.FixtureKind,cmd.Kind);
        Assert.True(SqlWriteIntent.HasExactLetterFileAppendShape(cmd.Intent));
        var forged=new SqlWriteIntent(cmd.Intent.OperationId,session,cmd.Kind,cmd.Intent.Changes,cmd.Intent.Expectations,
            protocolEpoch:cmd.Intent.ProtocolEpoch);
        Assert.False(SqlWriteIntent.HasExactLetterFileAppendShape(forged));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.LetterFile&&c.Target.GuidId==e.File.Id&&
            c.Target.Field=="exists"&&c.Expected.MatchesNative(false)&&c.Desired.MatchesNative(true));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Field=="letter_id"&&c.Expected.MatchesNative(null)&&c.Desired.MatchesNative(basis.Key.LetterId));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Field=="position"&&c.Expected.MatchesNative(null)&&c.Desired.MatchesNative(0));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Field=="revision"&&c.Expected.MatchesNative(2L)&&c.Desired.MatchesNative(3L));
        Assert.Contains(cmd.Intent.Expectations,x=>x.Target.Field=="content_bytes"&&x.Expected.MatchesNative(e.Bytes));
        Assert.Contains(cmd.Intent.Expectations,x=>x.Target.Field=="archive_root_digest"&&x.Expected.MatchesNative(e.RootDigest));
        Assert.Contains(cmd.PrepareScope(cmd.Intent).Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Letter,basis.Key.LetterId,
            SqlWriteScopeRole.Membership)&&r.Mode==SqlWriteLockMode.Exclusive);
        Assert.Contains(cmd.PrepareScope(cmd.Intent).Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.LetterFile,e.File.Id,
            SqlWriteScopeRole.State)&&r.Mode==SqlWriteLockMode.Exclusive);
        Assert.True(e.Checks>0);
        Assert.Throws<SqlWriteDependencyException>(cmd.Intent.RequireDurableTargets);
        var generated=SqlWriteGeneratedIds.Encode(cmd.Intent,basis.Nonce,[41L]);
        Assert.Equal(41L,SqlWriteGeneratedIds.Decode(generated,cmd.Intent,basis.Nonce,1).Single());
        // Ordinary writer cannot smuggle an appended file via its existing root route.
        var after=basis.Document();after.Files.Add(e.File);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.DraftCommand.Create(basis,after,Guid.NewGuid(),session));
        // Physical insertion never pretends that prior JSON may erase a native row.
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(session,null!,Guid.NewGuid()));
        cmd.ReleaseFileAppendLease();Assert.True(e.Disposed);
    }

    [Theory]
    [InlineData("no capability")]
    [InlineData("metadata missing")]
    [InlineData("order missing")]
    [InlineData("duplicate")]
    [InlineData("path")]
    [InlineData("role")]
    [InlineData("not included")]
    [InlineData("SHA")]
    [InlineData("size")]
    [InlineData("root")]
    public void RefuseUnprovedPhysicalMembership(string what)
    {
        using var e=new Evidence();var basis=Basis();
        if(what=="no capability")basis=basis with {FileAppendReady=false};
        if(what=="metadata missing")basis=basis with {FileMetadataReady=false};
        if(what=="order missing")basis=basis with {FileOrderReady=false};
        if(what=="duplicate")basis=Basis(existing:e.File);
        if(what=="path")e.File.Path="files/other.pdf";
        if(what=="role")e.File.Kind="Скан письма";
        if(what=="not included")e.File.Included=false;
        if(what=="SHA")e.File.Sha256=new string('Z',64);
        if(what=="size")e.Bytes=SqlServerLetters.DraftFileAppendDelta.MaxPdfBytes+1;
        if(what=="root")e.RootDigest="unverified";
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.DraftCommand.CreateFileAppend(basis,e,Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void ExactRegistryDependsOnExistingDraftAndGuidReaderWithoutDefaultActivation()
    {
        const string parameter="@manifestLetterFileAppendKind";
        const string prerequisite="@manifestLetterDraftKind";
        var kind=SqlServerLetters.DraftCommand.FileAppendFixtureKind;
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
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(c=>c.Kind==kind);
        Assert.Equal("GUID_DRAFT_OR_NATIVE_FILE_RANGES_NOT_VERIFIED",
            SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,true).Reason);
        Assert.Equal("GENERATED_ID_SLOT_NOT_VERIFIED",
            SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false,letterAppendShape:true).Reason);
        Assert.Equal("READY",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,true,letterAppendShape:true).Status);
        Assert.Equal("MISSING",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,0,true,true).Status);
    }

    [Fact]
    public void AppendUsesImmutablePriorPayloadAndRefusesChangedLease()
    {
        using var e=new Evidence();var basis=Basis();
        var append=new SqlServerLetters.DraftFileAppendDelta(basis,e);
        var expected=basis.Document();expected.Files.Add(e.File);
        Assert.Equal(JsonSerializer.Serialize(expected,LettersRules.Json),append.AppendRaw(basis));
        Assert.Empty(basis.Document().Files);
        e.Bytes++;
        Assert.Throws<SqlWriteDependencyException>(append.RequirePhysical);
        e.Bytes--;
        e.File.Title="changed";
        Assert.Throws<SqlWriteDependencyException>(append.RequirePhysical);
    }
}
