using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;
using Header = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlObjectHeaderCommandTests
{
    [Fact]
    public void IntentPreservesNativeNullAndFencesExactObject()
    {
        var tag = new SqlServerWorkspace.SqlObjectHeaderCommand.TagEvidence("",null,null);
        var basis = new SqlServerWorkspace.SqlObjectHeaderCommand.Basis(Guid.NewGuid(),42,
            new string?[] { "old",null,null,null,null,null },tag,tag);
        var cmd = SqlServerWorkspace.SqlObjectHeaderCommand.Create(Guid.NewGuid().ToString("N"),basis,
            new ObjectProperties("new","","","","",""),Guid.NewGuid(),Guid.NewGuid());
        var customer = cmd.Intent.Changes.Single(c=>c.Target.Field=="customer");
        Assert.Null(customer.Expected.Value);
        Assert.Equal("", customer.Desired.Value);
        var scope = cmd.PrepareScope(cmd.Intent);
        Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,42,SqlWriteScopeRole.Identity) &&
            r.Mode==SqlWriteLockMode.Exclusive);
        Assert.DoesNotContain(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,43,SqlWriteScopeRole.Identity));
        var forged = new SqlWriteIntent(Guid.NewGuid(),cmd.Intent.ClientSessionId,cmd.Kind,cmd.Intent.Changes,
            protocolEpoch:basis.Epoch);
        Assert.Throws<ArgumentException>(()=>cmd.PrepareScope(forged));
    }

    [Fact]
    public void RenameIntentAndInverseOwnOnlyNameAndActiveObject()
    {
        var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,10,2,123);
        var owner=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        var basis=new SqlServerWorkspace.SqlObjectHeaderCommand.RenameBasis(cursor,42," old ");
        var command=SqlServerWorkspace.SqlObjectHeaderCommand.CreateRename(nonce,basis," new ",Guid.NewGuid(),owner);
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal("name",change.Target.Field);
        Assert.Equal(" old ",change.Expected.Value);
        Assert.Equal("new",change.Desired.Value);
        Assert.Equal(new[]{"archived","name"},command.Intent.Expectations.Select(c=>c.Target.Field).ToArray());
        var scopes=command.PrepareScope(command.Intent).Requests;
        Assert.Equal(3,scopes.Count);
        Assert.Contains(scopes,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,42,SqlWriteScopeRole.State) &&
            r.Mode==SqlWriteLockMode.Shared);
        Assert.Contains(scopes,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,42,SqlWriteScopeRole.Field,"name"));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]));
        var inverse=command.CreateInverse(owner,result,Guid.NewGuid());
        var reversed=Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.Desired,reversed.Expected);
        Assert.Equal(change.Expected,reversed.Desired);
        Assert.Throws<ArgumentException>(()=>SqlServerWorkspace.SqlObjectHeaderCommand.CreateRename(
            nonce,basis,new string('x',256),Guid.NewGuid(),owner));
    }

    [Fact]
    public void DialogNameEditDoesNotNormalizeUnchangedNativeFields()
    {
        var tag = new SqlServerWorkspace.SqlObjectHeaderCommand.TagEvidence("",null,null);
        var basis = new SqlServerWorkspace.SqlObjectHeaderCommand.Basis(Guid.NewGuid(),42,
            new string?[] { "old"," customer ",null,"",null,null },tag,tag);
        var cmd = SqlServerWorkspace.SqlObjectHeaderCommand.Create(Guid.NewGuid().ToString("N"),basis,
            new ObjectProperties("new","customer","","","",""),Guid.NewGuid(),Guid.NewGuid(),
            preserveUnchangedDisplay:true);
        var change=Assert.Single(cmd.Intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)));
        Assert.Equal("name",change.Target.Field);
        Assert.Equal("new",change.Desired.Value);
        Assert.Null(cmd.Intent.Changes.Single(c=>c.Target.Field=="address").Desired.Value);
        Assert.Equal(" customer ",cmd.Intent.Changes.Single(c=>c.Target.Field=="customer").Desired.Value);
    }

    [Fact]
    public void FullHeaderInverseHistoryRejectsOnlyExactFieldOrNativeTagEvidence()
    {
        var tag=new Header.TagEvidence("custom","Name","Rules",21);
        var epoch=Guid.NewGuid();
        var owner=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        var basis=new Header.Basis(epoch,42,["old",null,null,null,null,"custom"],tag,tag);
        var command=Header.Create(nonce,basis,new ObjectProperties("new","","","","","custom"),
            Guid.NewGuid(),owner,preserveUnchangedDisplay:true);
        var recorded=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var inverse=command.CreateInverse(owner,recorded,Guid.NewGuid());
        var name=inverse.Intent.Changes.Single(c=>c.Target.Field=="name");
        var conflict=new SqlWriteConflict(name.Target,name.Expected,SqlWriteValue.From("peer"),name.Desired,false);
        var tagError=nameof(Header.TagEvidenceChangedException);
        Assert.True(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,conflict:conflict)));
        Assert.True(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:tagError)));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,
            conflict:conflict with { Target=new(SqlWriteEntity.Object,43,"name") })));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:tagError,sqlErrorNumber:1205)));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:nameof(SqlWriteDependencyException))));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.ConfirmedFenced)));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Unconfirmed,errorType:tagError)));

        var cursor=new SqlWriteFeedCursor(epoch,10,2,123);
        var rename=Header.CreateRename(nonce,new(cursor,42,"old"),"new",Guid.NewGuid(),owner);
        Assert.False(rename.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:tagError)));
    }
}
