using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlDocumentActionsAdmissionTests
{
    [Theory]
    [InlineData(SqlServerRateTransfer.OwnedCommand.FixtureKind, "@manifestKpRateTransferKind", false)]
    [InlineData(SqlAreaBySystemCommand.FixtureKind, "@manifestAreaBySystemKind", true)]
    [InlineData(SqlServerWorkspace.SqlContractTransferCommand.FixtureKind, "@manifestAnnexMoveKind", true)]
    public void DocumentActionRequiresAnExplicitExactKindWithoutExpandingDefaultInstall(
        string kind, string parameter, bool generatesIdentity)
    {
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.Equal(57, SqlWriteProtocolAdmission.RuntimeInstallKinds.Length);
        using var manifest = new SqlCommand();
        var proof = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(manifest);
        Assert.Equal(kind, manifest.Parameters[parameter].Value);
        Assert.Contains("WHERE protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(" + parameter + ")", proof);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," + parameter + ")", proof);

        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), kind,
            [new(new(SqlWriteEntity.Contract, 1, "review_action"), SqlWriteValue.From(null), SqlWriteValue.From("x"))],
            protocolEpoch: Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(intent, new Impostor(kind)));
        using var entering = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entering, intent, schema32FixtureNonce: Guid.NewGuid().ToString("N"));
        Assert.Contains("WHERE kind=@kind AND protocol_version=2 AND enabled=1" +
            " AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)",
            entering.CommandText);
        Assert.Equal(generatesIdentity, entering.CommandText.Contains(SqlWriteGeneratedIds.RequireFixtureColumnSql,
            StringComparison.Ordinal));
    }

    private sealed class Impostor(string name) : ISqlWriteAdapter
    {
        public string Kind => name;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => throw new InvalidOperationException();
        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => throw new InvalidOperationException();
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => throw new InvalidOperationException();
    }
}
