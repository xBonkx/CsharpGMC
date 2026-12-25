using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedLetterDraftTests
{
    private static string Hash(string v)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(v)));
    private static (LetterDocument Doc,SqlServerLetters.DraftBasis Basis) Basis()
    {
        var d=new LetterDocument{Id=Guid.NewGuid(),ObjectId=9,ContractId=12,AgreementId=3,Revision=2,
            Date="25.12.2026",Number="25.12-01",Subject="Исходная тема",Body="Текст"};
        var raw=JsonSerializer.Serialize(d,LettersRules.Json);
        var key=new SqlServerLetters.CardKey(d.Id,d.Revision,9,12,9,12);
        var header=new SqlServerLetters.ObjectLetterHeader(d.Number,d.Date,d.Subject,d.Recipient,d.Status);
        var time=new DateTime(123456);var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),4,1,7);
        var history=new SqlServerLetters.DraftHistory[]{new(7,1,time,raw.Length*2L,Hash(raw)),
            new(8,2,time,raw.Length*2L,Hash(raw))};
        return (d,new("abcdef0123456789abcdef0123456789",cursor,key,header,raw,time,time,history));
    }

    [Fact]
    public void ExistingDraftUsesTypedLetterIdentityAndExactAppendOnlyRevisionEvenForUndo()
    {
        var (d,basis)=Basis();var session=Guid.NewGuid();
        Assert.Null(SqlServerLetters.DraftCommand.Create(basis,d,Guid.NewGuid(),session));
        d.Subject="Исправлено";
        var command=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(basis,d,Guid.NewGuid(),session));
        Assert.True(command.Intent.NativeLetterDraft);
        Assert.True(command.Intent.HasGuidTargets);
        Assert.All(command.Intent.Expectations,e=>{Assert.Equal(SqlWriteEntity.Letter,e.Target.Entity);Assert.Equal(d.Id,e.Target.GuidId);});
        Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="revision" && c.Expected.MatchesNative(2L) && c.Desired.MatchesNative(3L));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="history_digest" && e.Expected.MatchesNative(basis.HistoryDigest));
        Assert.Contains(command.PrepareScope(command.Intent).Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Letter,d.Id,SqlWriteScopeRole.State));
        // No real process/runtime-generation admission in these in-memory tests.
        Assert.Throws<SqlWriteDependencyException>(command.Intent.RequireDurableTargets);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,basis.Nonce,[9L])};
        Assert.Equal(9L,SqlWriteGeneratedIds.Decode(receipt.GeneratedIdentity!,command.Intent,basis.Nonce,1).Single());
        var raw=JsonSerializer.Serialize(d,LettersRules.Json);
        var next=basis with {Key=basis.Key with {Revision=3},Header=basis.Header with {Subject=d.Subject},Raw=raw,
            History=[..basis.History,new(9,3,basis.Updated,raw.Length*2L,Hash(raw))]};
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var observed=new SqlServerLetters.DraftCommand.Confirmed(command,result,next,9);
        var inverse=command.CreateInverse(session,observed,Guid.NewGuid());
        Assert.Contains(inverse.Intent.Changes,c=>c.Target.Field=="revision" && c.Expected.MatchesNative(3L) && c.Desired.MatchesNative(4L));
        Assert.Contains(inverse.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(basis.Digest));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),observed,Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {History=[next.History[1],next.History[2]]}},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {HistoryId=8},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {Nonce="foreign"}},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {Cursor=new(Guid.NewGuid(),4,1,7)}},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {Cursor=new(basis.Cursor.ProtocolEpoch,4,1,99)}},Guid.NewGuid()));
    }

    [Theory]
    [InlineData("date")]
    [InlineData("number")]
    [InlineData("owner")]
    [InlineData("files")]
    [InlineData("release")]
    [InlineData("revision")]
    public void DraftDoesNotAdmitUnprovedNumberFileContextOrLifecycleChange(string drift)
    {
        var (d,b)=Basis();
        if(drift=="date")d.Date="24.12.2026";
        if(drift=="number")d.Number="25.12-02";
        if(drift=="owner")d.ObjectId=88;
        if(drift=="files")d.Files.Add(new(){Title="file",Path="files/a.pdf",Pages=1,Sha256=new string('a',64)});
        if(drift=="release")d.Releases.Add("exports/one.pdf");
        if(drift=="revision")d.Revision++;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.DraftCommand.Create(b,d,Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void RuntimeTwoOnlyRegistryAndActualSharedDraftDmlAreUsed()
    {
        using var v1=new Microsoft.Data.SqlClient.SqlCommand();using var v2=new Microsoft.Data.SqlClient.SqlCommand();
        _=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(v1,false);
        _=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(v2,true);
        Assert.False(v1.Parameters.Contains("@manifestLetterDraftKind"));
        Assert.Equal(SqlServerLetters.DraftCommand.FixtureKind,v2.Parameters["@manifestLetterDraftKind"].Value);
        Assert.DoesNotContain(SqlServerLetters.DraftCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.Draft.cs");
        Assert.Contains("WriteLetterAndHistory(conn,tx,document",sql);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",sql);
        Assert.Contains("terminal.SameImage(ReadDraftImage",sql);
        Assert.Contains("SqlWriteGeneratedIds.Read(conn,tx,intent,1",sql);
        Assert.DoesNotContain("DELETE FROM dbo.gmc_letter",sql);
        Assert.DoesNotContain("INSERT INTO dbo.gmc_letter_files",sql);
        var editor=AppResourceSource.ReadSource("LetterEditorWindow.ScopedDraft.cs");
        Assert.Contains("draft.Order.Reserve()",editor);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32",editor);
        Assert.Contains("pending.Command.ReadConfirmedAsync",editor);
        Assert.DoesNotContain("_archive.Sql.Save",editor);
    }
}
