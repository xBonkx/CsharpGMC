using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpCopyUndoFixtureSourceTests
{
    [Fact]
    public void OwnUndoScenariosAreOnlyInDedicatedNonDefaultOwnedProfile()
    {
        var program=Source("Program.cs");
        Assert.Contains("if (args is [\"--sql-concurrency-schema32-kp-copy-undo\"])",program);
        var runner=Source("SqlConcurrencyBaselineChecks.cs");
        Assert.Contains("strictFixtureOnly || financialGraphOnly || kpCopyUndoOnly",runner);
        Assert.Contains("kpCopyUndoOnly ? SqlKpCopyUndoFixtureChecks.BaseDdl() : PilotSchema.Ddl",runner);
        Assert.Contains("SqlKpCopyUndoFixtureChecks.Run(cs, nonce, seed, value => phase = value, kpCopyPassed!)",runner);
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
    }

    [Fact]
    public void FreshInstanceClaimSpansEmptyCheckAndCreationOnlyInOptInFixture()
    {
        var runner=Source("SqlConcurrencyBaselineChecks.cs");
        var preflight=runner.IndexOf("phase = \"fresh_instance_preflight\"",StringComparison.Ordinal);
        var opened=runner.IndexOf("master.Open();",StringComparison.Ordinal);
        var compatibility=runner.IndexOf("compatibility_level>=130",StringComparison.Ordinal);
        var locked=runner.IndexOf("@LockOwner=N'Session',@LockTimeout=0",StringComparison.Ordinal);
        var empty=runner.IndexOf("COUNT(*) FROM sys.databases WHERE database_id>4",StringComparison.Ordinal);
        var create=runner.IndexOf("phase = \"create_owned_database\"",StringComparison.Ordinal);
        Assert.True(preflight>=0 && opened>preflight && compatibility>opened && locked>compatibility && empty>locked && create>empty);
        Assert.Contains("if (kpCopyUndoOnly)",runner[opened..compatibility]);
        Assert.Contains("Pooling = false, Enlist = false",runner[preflight..opened]);
        Assert.Contains("ProtocolResults = kpCopyPassed?.ToArray() ?? protocolResults",runner);

    }

    private static string Source(string name,[CallerFilePath]string test="") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!,"../GmcSmeta.Pilot.E2E",name)));
}
