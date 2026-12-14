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
}
