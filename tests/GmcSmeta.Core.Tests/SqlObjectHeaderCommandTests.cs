using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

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
}
