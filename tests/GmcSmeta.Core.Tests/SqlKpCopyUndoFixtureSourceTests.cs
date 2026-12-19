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

    [Fact]
    public void LivePreflightMustRefuseMissingOptionalRegistryBeforeAnyLocalDbAllocation()
    {
        var program=Source("Program.cs");
        Assert.Contains("if (args is [\"--sql-concurrency-schema32-kp-copy-undo-live-preflight\"])", program);
        var selector=program.Split("if (args is [\"--sql-concurrency-schema32-kp-copy-undo\"])",2)[1]
            .Split("if (args.Contains",2)[0];
        Assert.Contains("SqlKpCopyUndoFixtureChecks.CheckLiveRegistry()",selector);
        Assert.Contains("? SqlConcurrencyBaselineChecks.Run(kpCopyUndoOnly: true) : 2",selector);
        var fixture=Source("SqlKpCopyUndoFixtureChecks.cs");
        var gate=fixture.Split("internal static int CheckLiveRegistry()",2)[1]
            .Split("internal static void Run(",2)[0];
        Assert.Contains("SqlWriteProtocolAdmission.IsFixture32Kind(SqlKpCopyCommand.FixtureKind)",gate);
        Assert.DoesNotContain("SqlConnection",gate);
        var script=Path.Combine(RepositoryRoot(),"tools","sql-concurrency","Invoke-KpCopyUndo.ps1");
        var wrapper=File.ReadAllText(script);
        Assert.True(wrapper.Contains("--sql-concurrency-schema32-kp-copy-undo-live-preflight",StringComparison.Ordinal) &&
            wrapper.IndexOf("--sql-concurrency-schema32-kp-copy-undo-live-preflight",StringComparison.Ordinal) <
            wrapper.IndexOf("Set-Stage 'localdb-version'",StringComparison.Ordinal));
    }

    [Fact]
    public void DiscardedAcknowledgementsAndMissingWritesReconcileWithoutExecutingAgain()
    {
        var fixture=Source("SqlKpCopyUndoFixtureChecks.cs");
        Assert.Contains("var repeated = Recover(undo.Intent)",fixture);
        Assert.DoesNotContain("var repeated = Execute(undo.Intent, undo)",fixture);
        Assert.Contains("var missing = StageCopy(",fixture);
        Assert.Contains("var fence = Recover(missing.Intent)",fixture);
        Assert.Contains("SqlWriteExecutionState.ConfirmedFenced",fixture);
        Assert.Contains("JournalRows(missing.Intent) == 1",fixture);
    }

    private static string RepositoryRoot([CallerFilePath]string test="") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!,"../.."));

    private static string Source(string name,[CallerFilePath]string test="") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!,"../GmcSmeta.Pilot.E2E",name)));
}
