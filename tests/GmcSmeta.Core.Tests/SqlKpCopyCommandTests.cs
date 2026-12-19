using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpCopyCommandTests
{
    [Fact]
    public void TheVariantRoutesThroughTheExistingCopierWithoutLegacyRevisionAndRechecksSourceAfterJournal()
    {
        var path = Path.Combine(CoreSources(), "SqlKpCopyCommand.cs");
        Assert.True(File.Exists(path), "There is no scoped variant writer for the existing copy core.");
        var source = File.ReadAllText(path);
        Assert.Contains("SqlServerWorkspace.CopyContractInTransaction", source);
        Assert.Contains("SqlEmptyKpCreateCommand.Read(", source);
        Assert.Contains("SqlEmptyKpCreateCommand.RequireSelectedCompany(", source);
        Assert.Contains("verifiedOrder: nextOrder, beforeStructure: () =>", source);
        var shared = File.ReadAllText(Path.Combine(CoreSources(), "SqlServerWorkspace.cs"))
            .Split("internal static long CopyContractInTransaction(")[1];
        Assert.True(shared.IndexOf("beforeStructure?.Invoke();", StringComparison.Ordinal) <
            shared.IndexOf("CopyStructure(conn, tx, sourceId, id)", StringComparison.Ordinal));
        var record = source.IndexOf("SqlWriteReceiptStore.RecordKpCopy(", StringComparison.Ordinal);
        var terminalCheck = source.IndexOf("SqlKpCopySourceSnapshot.RequireUnchanged(", record + 1, StringComparison.Ordinal);
        Assert.True(record >= 0 && terminalCheck > record);
        Assert.DoesNotContain("BumpRevision", source);
        Assert.DoesNotContain("CheckRevision", source);
        Assert.DoesNotContain("SqlServerWorkspace.CopyContract(", source);
    }

    [Fact]
    public void TheOptionalKindCannotBeCreatedByTheGenericInstallerAndKeepsExistingManifests()
    {
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlKpCopyCommand.FixtureKind));
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        using var bind = new SqlCommand();
        var sql = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(bind);
        Assert.Equal(44, bind.Parameters["@manifestKindCount"].Value);
        Assert.Equal(SqlKpCopyCommand.FixtureKind, bind.Parameters["@manifestKpCopyKind"].Value);
        Assert.Contains("DATALENGTH(@manifestKpCopyKind)", sql);
        Assert.Contains("CONVERT(varbinary(128),@manifestKpCopyKind)", sql);
    }

    [Fact]
    public void PrepareBindsTheExactCopyOwnerAndReusesDestinationMembershipWithoutDeclaringSourceWrites()
    {
        var command = Sample();
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(command.FixtureNonce, prepared.FixtureNonce);
        Assert.True(command.OwnsExecutionPlan(prepared.ExecutionScope));
        Assert.False(command.OwnsExecutionPlan(prepared.DomainScope));
        var scope = prepared.DomainScope.Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Object, 9, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive), scope);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, 77, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared), scope);
        Assert.Single(scope.Where(s => s.Mode == SqlWriteLockMode.Exclusive));
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        var executor = File.ReadAllText(Path.Combine(CoreSources(), "SqlWriteExecutor.cs"));
        Assert.Contains("kpCopy is null ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable", executor);
        Assert.Contains("if (kpCopy is not null && (reconciling || !kpCopy.OwnsIntent(intent)", executor);
        var store = File.ReadAllText(Path.Combine(CoreSources(), "SqlWriteReceiptStore.cs"));
        Assert.Contains("Validate(connection, transaction, intent);", store);
        Assert.Contains("Validate(connection, transaction, kpCopy.Intent, kpCopy);", store);
    }

    [Fact]
    public void TypedGeneratedMapSurvivesReconciliationWithoutAliasingOtherEntityIds()
    {
        var command = Sample();
        var map = new SqlKpCopyReceiptMap(77, 78, [new(4, 9), new(1, 8)], [new(1, 8), new(5, 9)]);
        var encoded = map.Encode(command.Intent, command.FixtureNonce);
        var decoded = SqlKpCopyReceiptMap.Decode(encoded, command.Intent, command.FixtureNonce, 77);
        Assert.Equal(78L, decoded.TargetId);
        Assert.Equal(map.Sections, decoded.Sections.ToArray());
        Assert.Equal(map.Positions, decoded.Positions.ToArray());
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode(encoded, command.Intent, command.FixtureNonce, 76));
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode(encoded, Sample().Intent, command.FixtureNonce, 77));
        Assert.Throws<InvalidDataException>(() =>
            SqlKpCopyReceiptMap.Decode(encoded, command.Intent, Guid.NewGuid().ToString("N"), 77));
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode([.. encoded, 0], command.Intent, command.FixtureNonce, 77));
        Assert.Throws<InvalidDataException>(() => new SqlKpCopyReceiptMap(77, 78, [new(2, 4), new(4, 6)], []));
    }

    [Theory]
    [InlineData(2, "")]
    [InlineData(0, " ")]
    [InlineData(0, "A-1")]
    public void SourceRejectsNativeStageNumberOrNonblankAnnex(int stageNumber, string annex)
    {
        Assert.Throws<SqlWriteDependencyException>(() => Sample(doc => doc with
            { StageNo = stageNumber, LegalIdentity = doc.LegalIdentity! with { AnnexNumber = annex } }));
    }

    [Fact]
    public void TargetUsesOneNativeIdentityGuardBeforeCommitAndBeforePublication()
    {
        var code = File.ReadAllText(Path.Combine(CoreSources(), "SqlKpCopyCommand.cs"));
        Assert.Contains("if (!HasExpectedTarget(conn, tx, basis.ObjectId, id, beforeCommit: true, default)", code);
        Assert.Contains("if (!HasExpectedTarget(conn, tx, basis.ObjectId, id, beforeCommit: false, token))", code);
        var guard = code.Split("private static bool HasExpectedTarget(")[1].Split("private static bool IsStandalone")[0];
        Assert.Contains("c.stage_no IS NULL", guard);
        Assert.Contains("c.agreement_id IS NULL AND c.locked=0", guard);
        Assert.Contains("c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0", guard);
        Assert.Contains("DATALENGTH(c.kp_phase)=DATALENGTH(N'volumes')", guard);
        Assert.Contains("SqlServerWorkspace.KpArchiveExistsInSnapshotSql", guard);
        Assert.DoesNotContain("dbo.positions", guard);
        Assert.DoesNotContain("dbo.agreements", guard);
        var reset = guard.Split("(beforeCommit ? \" AND c.declared_material")[1].Split(" : \"\"")[0];
        Assert.Contains("c.declared_total IS NULL AND c.pnr_cost IS NULL", reset);
        Assert.Contains("c.consumables_cost IS NULL AND c.other_cost IS NULL AND c.reserve_cost IS NULL", reset);
        Assert.DoesNotContain("c.transport_cost IS NULL", guard);
    }

    private static SqlKpCopyCommand Sample(Func<DocRow, DocRow>? shape = null)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 5, 1, 12);
        var source = new SqlKpCopySourceSnapshot.Evidence(nonce, 9, 77, cursor, "source-proof");
        var destination = new SqlEmptyKpCreateCommand.Basis(9, "Object", "", [new(77, 1, null)], [], cursor);
        var doc = new DocRow(77, 9, "kp", "КП", "Источник", "Источник", "", "", true, 0m, 0m, 0m, 0)
            { LegalIdentity = new(null, false, "", "", null, "") };
        var contract = new SqlServerWorkspace.NewContractData("kp", "8", "19.12.2026", "Вариант", null, null);
        return new(nonce, new(source, destination, shape?.Invoke(doc) ?? doc), contract, Guid.NewGuid(), Guid.NewGuid());
    }

    private static string CoreSources()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
    }
}
