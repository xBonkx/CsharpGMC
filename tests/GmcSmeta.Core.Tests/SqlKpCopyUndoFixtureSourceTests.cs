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
        Assert.Contains("SqlKpCopyUndoFixtureChecks.Run(cs, nonce, seed)",runner);
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
    }

    private static string Source(string name,[CallerFilePath]string test="") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!,"../GmcSmeta.Pilot.E2E",name)));
}
