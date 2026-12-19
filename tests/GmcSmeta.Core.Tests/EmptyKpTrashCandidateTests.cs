using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpTrashCandidateTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private const string Root = """
        {"contracts":[{"id":12,"object_id":84,"kind":"kp","locked":false,
        "company_id":27,"agreement_id":null,"base_contract_id":null,"stage_of":null,"stage_rest":false,"annex_number":""}]}
        """;

    private static Command Create() =>
        new(Nonce, new(new(Guid.NewGuid(), 8, 3, 5), 12, 84, "КП", "Дом", "digest"), Guid.NewGuid(), Guid.NewGuid());

    [Fact]
    public void CompanyBearingEmptyKpSnapshotRemainsCompatibleWithStandaloneRestore()
    {
        using var snapshot = JsonDocument.Parse(Root);
        SqlServerTrash.RequireEmptyKpPayload(snapshot.RootElement, document: 12, owner: 84);
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerTrash.RequireEmptyKpPayload(snapshot.RootElement, 13, 84));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerTrash.RequireEmptyKpPayload(snapshot.RootElement, 12, 41));
    }

    [Theory]
    [InlineData("systems", """[{"id":3,"contract_id":12}]""")]
    [InlineData("acts", """[{"id":4,"contract_id":12}]""")]
    [InlineData("price_links", """[{"id":3,"contract_id":12}]""")]
    [InlineData("attachments", """[{"id":3,"contract_id":12}]""")]
    public void CompoundSnapshotIsNotATargetForTheNoCascadeCandidate(string name, string rows)
    {
        using var snapshot = JsonDocument.Parse(Root[..^1] + "," + JsonSerializer.Serialize(name) + ":" + rows + "}");
        Assert.ThrowsAny<InvalidOperationException>(() => SqlServerTrash.RequireEmptyKpPayload(snapshot.RootElement, 12, 84));
    }

    [Theory]
    [InlineData(@"""locked"":false", @"""locked"":true")]
    [InlineData(@"""agreement_id"":null", @"""agreement_id"":7")]
    [InlineData(@"""stage_of"":null", @"""stage_of"":9")]
    [InlineData(@"""base_contract_id"":null", @"""base_contract_id"":11")]
    public void ProtectedOrLinkedRootNeverProducesATrashCandidate(string oldValue, string newValue)
    {
        using var snapshot = JsonDocument.Parse(Root.Replace(oldValue, newValue, StringComparison.Ordinal));
        Assert.ThrowsAny<InvalidOperationException>(() => SqlServerTrash.RequireEmptyKpPayload(snapshot.RootElement, 12, 84));
    }

    [Fact]
    public void OnlyOwnJournalArtifactCanIdentifyTheExactTrashEntry()
    {
        var command = Create();
        var artifact = SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [38]);
        Assert.Equal(38, command.DecodeTrashId(artifact, null));
        Assert.Equal(38, command.DecodeTrashId(artifact, artifact));
        Assert.Throws<InvalidDataException>(() => command.DecodeTrashId(artifact, [1]));
        Assert.Throws<InvalidDataException>(() => Create().DecodeTrashId(artifact, null));
        Assert.Single(command.Intent.Changes);
    }

    [Fact]
    public void DraftCandidateHasNoRuntimeAdmissionAndCannotStartADatabaseWrite()
    {
        var command = Create();
        using var disconnected = new SqlConnection();
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(Command.FixtureKind));
        Assert.False(Command.ClientCanPrepare);
        var original = command.Basis;
        Assert.Throws<SqlWriteDependencyException>(() => { _ = Command.CaptureAsync("", Nonce, original.Cursor, original.Id, original.ObjectId); });
        // The admission refusal occurs before reading the provided transaction.
        Assert.Throws<SqlWriteDependencyException>(() => command.ApplyAndRecord(disconnected, null!, command.Intent));
        Assert.Throws<InvalidOperationException>(() => command.Apply(disconnected, null!, command.Intent));
        var plan = command.PrepareScope(command.Intent);
        Assert.True(plan.TryGetMode(new(SqlWriteEntity.Object, 84, SqlWriteScopeRole.Membership), out var mode));
        Assert.Equal(SqlWriteLockMode.Exclusive, mode);
    }

    [Fact]
    public void LateDependentsAreReadUnderBoundedKeyLocksBeforeAndAfterRecording()
    {
        var before = Command.ShapeSql(forWrite: true, present: true);
        var terminal = Command.ShapeSql(forWrite: true, present: false);
        foreach (var table in new[] { "systems", "acts", "attachments", "spec_revisions", "price_history",
                     "smr_costs", "agreement_migration_links" })
        {
            Assert.Contains($"FROM dbo.{table} WITH (HOLDLOCK,FORCESEEK)", before);
            Assert.Contains($"FROM dbo.{table} WITH (HOLDLOCK,FORCESEEK)", terminal);
        }
        Assert.Contains("c.id=@id AND c.object_id=@owner AND c.locked=0", before);
        Assert.Contains("gmc_kp_archived:", before);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts WITH (HOLDLOCK,FORCESEEK) WHERE id=@id)", terminal);
        Assert.DoesNotContain("HOLDLOCK", Command.ShapeSql(forWrite: false, present: true));
    }
}
