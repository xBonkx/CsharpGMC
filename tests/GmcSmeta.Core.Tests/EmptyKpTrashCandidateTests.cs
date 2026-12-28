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

    private const string Filled = """
        {"contracts":[{"id":12,"object_id":84,"kind":"kp","locked":false,"company_id":27,"m2_mode":""}],
         "systems":[{"id":3,"contract_id":12}],"positions":[{"id":3,"system_id":3,"price":999.125}],
         "acts":[],"act_lines":[],"procurement":[],"movements":[],"shipment_lines":[],"smr_costs":[],
         "attachments":[],"spec_revisions":[],"contract_links":[],"price_links":[]}
        """;

    [Fact]
    public void FilledKpPreservesTypedKeysAndRequiresItsOwnCapabilityAndReceipt()
    {
        using var snapshot=JsonDocument.Parse(Filled);
        var rows=SqlServerTrash.RequirePopulatedKpPayload(snapshot.RootElement,12,84);
        Assert.Equal(new long[]{3},rows.Systems);
        Assert.Equal(new long[]{3},rows.Positions); // ids in separate physical tables can coincide
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireEmptyKpPayload(snapshot.RootElement,12,84));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequirePopulatedKpPayload(snapshot.RootElement,12,8));
        var empty=Create();
        var populated=new Command(Nonce,empty.Basis with {Sections=1,Positions=1},
            empty.Intent.OperationId,empty.Intent.ClientSessionId);
        Assert.Equal(Command.PopulatedFixtureKind,populated.Intent.Kind);
        Assert.DoesNotContain(Command.PopulatedFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.NotEqual(empty.Intent.RequestFingerprint,populated.Intent.RequestFingerprint);
        var id=SqlWriteGeneratedIds.Encode(empty.Intent,Nonce,[38]);
        Assert.Throws<InvalidDataException>(()=>populated.DecodeTrashId(id,null));
    }

    [Theory]
    [InlineData("\"locked\":false","\"locked\":true")]
    [InlineData("\"m2_mode\":\"\"","\"m2_mode\":\"sys\"")]
    [InlineData("\"company_id\":27","\"agreement_id\":7")]
    [InlineData("\"acts\":[]","\"acts\":[{\"id\":4,\"contract_id\":12}]")]
    [InlineData("\"procurement\":[]","\"procurement\":[{\"id\":4,\"position_id\":3}]")]
    public void PopulatedMoveNeverConvertsProtectedDataIntoDiscard(string before,string after)
    {
        using var snapshot=JsonDocument.Parse(Filled.Replace(before,after,StringComparison.Ordinal));
        Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.RequirePopulatedKpPayload(snapshot.RootElement,12,84));
    }

    private const string ProcurementFilled = """
        {"contracts":[{"id":12,"object_id":84,"kind":"kp","locked":false,"company_id":27,"m2_mode":""}],
         "systems":[{"id":3,"contract_id":12}],"positions":[{"id":3,"system_id":3,"price":999.125,"purchase_price":null}],
         "acts":[],"act_lines":[],"procurement":[{"id":3,"position_id":3,"supplier_id":43,"source":"buy",
            "stage":"ordered","order_ref":"","invoice_ref":"№21","paid_date":null,"due_date":"2026-12-28T00:00:00",
            "cost_price":0,"responsible":"Иван","replacement":"","direct_to_site":false,"note":"","buy_name":"Клапан",
            "updated_at":"2026-12-28T08:12:34.1234567","updated_by":"user"}],"movements":[],"shipment_lines":[],
         "smr_costs":[],"attachments":[],"spec_revisions":[],"contract_links":[],"price_links":[]}
        """;

    [Fact]
    public void MarkedProcurementSnapshotReconstructsTheExactProtectedDeleteRequest()
    {
        var dump=JsonSerializer.Deserialize<Dictionary<string,object?>>(ProcurementFilled)!;
        var empty=Create();
        var command=new Command(Nonce,empty.Basis with {Sections=1,Positions=1,ProcurementCount=1,
            Digest=SqlServerTrash.EmptyKpPayloadDigest(dump)},empty.Intent.OperationId,empty.Intent.ClientSessionId);
        Assert.Equal(Command.ProcurementFixtureKind,command.Intent.Kind);
        var payload=JsonSerializer.Serialize(SqlServerTrash.MarkProcurementKpPayload(dump,command));
        using var snapshot=JsonDocument.Parse(payload);
        var entry=new SqlServerTrash.TrashEntry(38,"contract",command.Basis.Title,command.Basis.ObjectName,1,DateTime.Now,"user");
        var decoded=SqlServerTrash.DecodeProcurementKpPayload(snapshot.RootElement,entry,Nonce,command.Basis.Cursor.ProtocolEpoch);
        Assert.Equal(command.Intent.RequestFingerprint,decoded.Command.Intent.RequestFingerprint);
        Assert.Equal(new long[]{3},decoded.Rows.Procurement);
        Assert.Equal(new long[]{43},SqlServerTrash.DirectoryReferences(snapshot.RootElement)["suppliers"]);
        Assert.ThrowsAny<InvalidOperationException>(()=>TrashRestoreSafety.ValidateSnapshot(snapshot.RootElement,"contract"));
        Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.ReadOrdinaryForgetRows(snapshot.RootElement,"contract",1));
        using var tampered=JsonDocument.Parse(payload.Replace("\"cost_price\":0","\"cost_price\":1"));
        var forged=SqlServerTrash.DecodeProcurementKpPayload(tampered.RootElement,entry,Nonce,command.Basis.Cursor.ProtocolEpoch);
        Assert.NotEqual(command.Intent.RequestFingerprint,forged.Command.Intent.RequestFingerprint);
        Assert.Throws<InvalidDataException>(()=>forged.Command.DecodeTrashId(SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[38]),null));
    }

    [Theory]
    [InlineData("\"position_id\":3","\"position_id\":9")]
    [InlineData("\"supplier_id\":43","\"supplier_id\":0")]
    [InlineData("\"movements\":[]","\"movements\":[{\"id\":1,\"position_id\":3}]")]
    [InlineData("\"shipment_lines\":[]","\"shipment_lines\":[{\"id\":1,\"position_id\":3}]")]
    public void ProcurementExtensionNeverAdmitsForeignOrUnsupportedData(string before,string after)
    {
        using var snapshot=JsonDocument.Parse(ProcurementFilled.Replace(before,after,StringComparison.Ordinal));
        Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.RequirePopulatedKpPayload(snapshot.RootElement,12,84,true));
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
    public void CandidateCannotStartWithDefaultFixtureOrDirectWriter()
    {
        var command = Create();
        using var disconnected = new SqlConnection();
        Assert.DoesNotContain(Command.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(Command.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        // Only the admitted typed executor can enter ApplyAndRecord. ISqlWriteAdapter.Apply is never a fallback.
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
