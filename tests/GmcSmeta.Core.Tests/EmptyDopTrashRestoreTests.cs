using System.Text.Json;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyDopTrashRestoreTests
{
    private const string Snapshot = """
        {"empty_legal_dop":{"protocol":1,"document_id":53,"object_id":15,"agreement_id":42,
         "parent_main_id":21,"company_id":8,"number":"ДС №02 ","annex_number":"",
         "operation_id":"09af273cb0c847558ddae5c9b0ee3e03","client_session_id":"9833db3461694dfe8de0c1996d7dc0fb"},
         "contracts":[{"id":53,"object_id":15,"agreement_id":42,"base_contract_id":21,"company_id":8,
           "kind":"dop","number":"ДС №02 ","annex_number":"","stage_of":null,"stage_no":null,
           "stage_rest":false,"locked":false,"note":"original","order":4}],
         "systems":[],"positions":[],"procurement":[],"movements":[],"acts":[],"act_lines":[],
         "shipment_lines":[],"smr_costs":[],"attachments":[],"spec_revisions":[],"contract_links":[],"price_links":[]}
        """;

    [Theory]
    [InlineData("ДС №02 ")]
    [InlineData("")]
    public void Read_versioned_trash_pair_never_changes_original_number(string number)
    {
        using var document = JsonDocument.Parse(Snapshot.Replace("ДС №02 ", number, StringComparison.Ordinal));
        var identity = SqlServerTrash.RequireEmptyDopEnvelope(document.RootElement);
        Assert.Equal(new SqlServerTrash.EmptyDopEvidence(53, 15, 42, 21, 8, number, "", 4,
            Guid.ParseExact("09af273cb0c847558ddae5c9b0ee3e03", "N"),
            Guid.ParseExact("9833db3461694dfe8de0c1996d7dc0fb", "N")), identity);
    }

    [Theory]
    [InlineData("\"protocol\":1", "\"protocol\":1,\"protocol\":1")]
    [InlineData("\"document_id\":53", "\"document_id\":54")]
    [InlineData("\"parent_main_id\":21", "\"parent_main_id\":210")]
    [InlineData("\"base_contract_id\":21", "\"base_contract_id\":\"21\"")]
    [InlineData("\"agreement_id\":42", "\"agreement_id\":15,\"AgReEmEnT_iD\":42")]
    [InlineData("\"kind\":\"dop\"", "\"kind\":\"dop \"")]
    [InlineData("\"stage_no\":null", "\"stage_no\":0")]
    [InlineData("\"locked\":false", "\"locked\":true")]
    [InlineData("\"acts\":[]", "\"acts\":[{\"id\":1}]")]
    [InlineData("\"attachments\":[]", "\"attachments\":[{\"id\":1}]")]
    [InlineData(",\"positions\":[]", "")]
    [InlineData("\"spec_revisions\":[]", "\"future\":[]")]
    [InlineData("\"annex_number\":\"\"", "\"annex_number\":\" \"")]
    [InlineData("\"order\":4", "\"order\":null")]
    [InlineData("09af273cb0c847558ddae5c9b0ee3e03", "00000000000000000000000000000000")]
    [InlineData("9833db3461694dfe8de0c1996d7dc0fb", "9833DB3461694DFE8DE0C1996D7DC0FB")]
    public void Refuse_corrupt_trash_snapshot_before_any_restore(string from, string to)
    {
        Assert.Contains(from, Snapshot);
        using var document = JsonDocument.Parse(Snapshot.Replace(from, to, StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => SqlServerTrash.RequireEmptyDopEnvelope(document.RootElement));
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("\"smr_amount\":0", "\"smr_amount\":0.001", false)]
    [InlineData("\"pnr_amount\":0", "\"pnr_amount\":2", false)]
    [InlineData("\"transport_amount\":0", "\"transport_amount\":-2", false)]
    [InlineData("\"discount_percent\":0", "\"discount_percent\":1", false)]
    [InlineData("\"declared_total\":null", "\"declared_total\":0", false)]
    [InlineData("\"form\":\"\"", "\"form\":\"r4\"", false)]
    [InlineData("\"smr_mode\":\"sum\"", "\"smr_mode\":\"percent\"", false)]
    [InlineData("\"vat_rate\":22", "\"vat_rate\":20", false)]
    [InlineData("\"vat_rate\":22", "\"vat_rate\":22.000000000000004", false)]
    [InlineData(",\"reserve_cost\":null", "", false)]
    public void OnlyAnExactlyNeutralOrdinaryEmptyDsCanTravelAroundRetainedPeerActs(string from, string to, bool accepted)
    {
        var header = """
            "order":4,"form":"","smr_mode":"sum","m2_mode":"","ks_site_part":"","transport_note":"",
            "vat_rate":22,"declared_material":null,"declared_total":null,"stage_sum":null,
            "smr_percent":0,"smr_amount":0,"transport_amount":0,"pnr_amount":0,"discount_percent":0,
            "transport_cost":null,"pnr_cost":null,"consumables_cost":null,"other_cost":null,"reserve_cost":null
            """;
        var snapshot = Snapshot.Replace("\"order\":4", header, StringComparison.Ordinal);
        if (from != "")
        {
            Assert.Contains(from, snapshot);
            snapshot = snapshot.Replace(from, to, StringComparison.Ordinal);
        }
        using var document = JsonDocument.Parse(snapshot);
        var vat = BitConverter.DoubleToInt64Bits(22d);
        if (accepted) SqlServerTrash.RequireNeutralEmptyDop(document.RootElement, vat);
        else Assert.Throws<SqlWriteDependencyException>(() => SqlServerTrash.RequireNeutralEmptyDop(document.RootElement, vat));
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("\"smr_amount\":25.25", "\"smr_amount\":-1", false)]
    [InlineData("\"form\":\"\"", "\"form\":\"r4\"", false)]
    [InlineData("\"smr_mode\":\"sum\"", "\"smr_mode\":\"pos\"", false)]
    [InlineData("\"reserve_cost\":null", "\"reserve_cost\":5", false)]
    [InlineData("\"declared_total\":null", "\"declared_total\":0", false)]
    [InlineData("\"discount_percent\":12.3456789", "\"discount_percent\":101", false)]
    public void ExactNonneutralEmptyDsContributionComesFromItsExistingEnvelope(string from,string to,bool accepted)
    {
        var header="""
            "order":4,"form":"","smr_mode":"sum","m2_mode":"","ks_site_part":"","transport_note":"",
            "vat_rate":22,"declared_material":null,"declared_total":null,"stage_sum":null,
            "smr_percent":0,"smr_amount":25.25,"transport_amount":4.5,"pnr_amount":7.25,"discount_percent":12.3456789,
            "transport_cost":null,"pnr_cost":null,"consumables_cost":null,"other_cost":null,"reserve_cost":null
            """;
        var payload=Snapshot.Replace("\"order\":4",header,StringComparison.Ordinal);
        if(from.Length!=0) payload=payload.Replace(from,to,StringComparison.Ordinal);
        using var envelope=JsonDocument.Parse(payload);
        var contribution=SqlServerTrash.ReadNonneutralEmptyDopContribution(envelope.RootElement);
        if(!accepted) { Assert.Null(contribution); return; }
        Assert.NotNull(contribution);
        Assert.Equal(BitConverter.DoubleToInt64Bits(22d),contribution!.VatRateBits);
        Assert.Equal(GmcSmeta.Core.Domain.Totals.CalculateOne(new GmcSmeta.Core.Domain.TagRules(),
            new(53,"dop","",22m,"sum",25.25m,0m,4.5m,7.25m,12.3456789m),[],[],0),contribution.Totals);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireNeutralEmptyDop(envelope.RootElement,contribution.VatRateBits));
    }

    [Fact]
    public void Ordinary_restore_and_forget_stay_closed_to_dop()
    {
        using var document = JsonDocument.Parse(Snapshot);
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateSnapshot(document.RootElement, "contract"));
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateSnapshot(document.RootElement, "contract", true, true));
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateForget(document.RootElement, "contract"));
    }


    [Theory]
    [InlineData("", "", true)]
    [InlineData("\"id\":64", "\"id\":53", false)]
    [InlineData("\"object_id\":15", "\"object_id\":16", false)]
    [InlineData("\"base_contract_id\":21", "\"base_contract_id\":12", false)]
    [InlineData("\"agreement_id\":42", "\"agreement_id\":24", false)]
    [InlineData("ДС №02 ", "ДС №02", false)]
    [InlineData("\"note\":\"original\"", "\"note\":null", false)]
    [InlineData("\"order\":4", "\"order\":5", false)]
    [InlineData("\"systems\":[]", "\"systems\":[{\"id\":222}]", false)]
    public void Terminal_proof_accepts_only_new_id_with_unchanged_native_snapshot(string from, string to, bool allowed)
    {
        using var expected = JsonDocument.Parse(Snapshot);
        string actual = "{" + string.Join(",", expected.RootElement.EnumerateObject()
            .Where(item => item.Name != SqlServerTrash.EmptyDopMarker).Select(item => JsonSerializer.Serialize(item.Name) + ":" + item.Value.GetRawText())) + "}";
        actual = actual.Replace("\"id\":53", "\"id\":64", StringComparison.Ordinal);
        if (from != "")
        {
            Assert.Contains(from, actual);
            actual = actual.Replace(from, to, StringComparison.Ordinal);
        }
        using var current = JsonDocument.Parse(actual);
        if (allowed) SqlServerTrash.RequireRestoredEmptyDopRows(expected.RootElement, current.RootElement, 64);
        else Assert.Throws<InvalidDataException>(() => SqlServerTrash.RequireRestoredEmptyDopRows(expected.RootElement, current.RootElement, 64));
    }

    [Fact]
    public void Paired_scope_fences_trash_parent_legal_object_and_old_doc_without_standalone_fallback()
    {
        using var snapshot = JsonDocument.Parse(Snapshot);
        var evidence = SqlServerTrash.RequireEmptyDopEnvelope(snapshot.RootElement);
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 10, 4, 17);
        const string nonce = "09af273cb0c847558ddae5c9b0ee3e03";
        var basis = new SqlServerTrash.SqlEmptyDopTrashRestoreCommand.Original(
            new SqlServerTrash.TrashEntry(90, "contract", "ДС", "Объект", 0, DateTime.Today, "tester"),
            new string('A', 64), new string('B', 64), cursor, evidence,
            new("Main exact", "Card exact", "Members exact", "Объект"), snapshot.RootElement);
        var command = new SqlServerTrash.SqlEmptyDopTrashRestoreCommand(nonce, basis, Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(epoch, command.Intent.ProtocolEpoch);
        Assert.NotEqual(SqlStandaloneTrashRestoreCommand.FixtureKind, command.Kind);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        var locks = command.PrepareScope(command.Intent).Requests;
        foreach (var key in new SqlWriteScopeKey[]
        {
            new(SqlWriteEntity.Trash, 90, SqlWriteScopeRole.State),
            new(SqlWriteEntity.Contract, evidence.ParentMainId, SqlWriteScopeRole.Membership),
            new(SqlWriteEntity.Contract, evidence.OldId, SqlWriteScopeRole.State),
            new(SqlWriteEntity.Agreement, evidence.AgreementId, SqlWriteScopeRole.Membership),
            new(SqlWriteEntity.Object, evidence.ObjectId, SqlWriteScopeRole.Membership)
        })
            Assert.Contains(locks, entry => entry.Key == key && entry.Mode == SqlWriteLockMode.Exclusive);
        var other = new SqlServerTrash.SqlEmptyDopTrashRestoreCommand(nonce, basis, Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => command.PrepareScope(other.Intent));
    }

    [Fact]
    public void Final_forget_of_exact_paired_dop_has_only_one_trash_change_and_pins_retained_family()
    {
        using var snapshot = JsonDocument.Parse(Snapshot);
        var evidence = SqlServerTrash.RequireEmptyDopEnvelope(snapshot.RootElement);
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 10, 4, 17);
        const string nonce = "09af273cb0c847558ddae5c9b0ee3e03";
        var entry = new SqlServerTrash.TrashEntry(90, "contract", "ДС", "Объект", 0, DateTime.Today.AddYears(-1), "tester")
            { IsPairedEmptyDop = true, PairedEmptyDopRestoreAvailable = true };
        var basis = new SqlServerTrash.SqlEmptyDopTrashRestoreCommand.Original(entry,
            new string('A', 64), new string('B', 64), cursor, evidence,
            new("Main exact", "Card exact", "Members exact", "Объект", new(0, "Signed peer act exact")), snapshot.RootElement);
        var original = new SqlTrashForgetCommand.Original(entry, basis.Digest, epoch, basis);
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlTrashForgetCommand Create(SqlTrashForgetCommand.Original source) =>
            SqlTrashForgetCommand.CreateOwnedSchema32(nonce, source, operation, session);
        var forget = Create(original);
        var change = Assert.Single(forget.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Trash, entry.Id, "snapshot"), change.Target);
        Assert.Equal(SqlWriteValue.From(basis.Digest), change.Expected);
        Assert.Equal(SqlWriteValue.From(null), change.Desired);
        Assert.Contains(SqlServerTrash.SqlEmptyDopTrashRestoreCommand.LifecycleProof(basis), forget.Intent.Expectations);
        var forgetScope = forget.PrepareScope(forget.Intent);
        var restored = new SqlServerTrash.SqlEmptyDopTrashRestoreCommand(nonce, basis, Guid.NewGuid(), session);
        Assert.True(forgetScope.ConflictsWith(restored.PrepareScope(restored.Intent)));
        foreach (var request in SqlServerTrash.SqlEmptyDopTrashRestoreCommand.LifecycleScopes(basis,
            SqlServerTrash.SqlEmptyDopTrashRestoreCommand.LifecycleProof(basis).Target))
            Assert.Contains(request, forgetScope.Requests);
        Assert.False(forgetScope.ConflictsWith(new([
            new(new(SqlWriteEntity.Object, basis.Evidence.ObjectId + 1, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)])));
        Assert.NotEqual(forget.Intent.RequestFingerprint,
            Create(original with { Paired = basis with { Family = basis.Family with { RetainedActs = new(0, "Different act") } } })
                .Intent.RequestFingerprint);
        Assert.Throws<ArgumentException>(() => Create(original with { Paired = null }));
        Assert.Throws<ArgumentException>(() => Create(original with { Digest = new string('C', 64) }));
        Assert.Throws<ArgumentException>(() => Create(original with { Entry = entry with { Id = 91 } }));
        Assert.Throws<ArgumentException>(() => Create(original with { Epoch = Guid.NewGuid() }));
        Assert.Throws<InvalidDataException>(() => SqlTrashForgetCommand.CreateOwnedSchema32(nonce,
            original, basis.Evidence.OperationId, session));
        using var forged = JsonDocument.Parse(Snapshot.Replace("\"acts\":[]", "\"acts\":[{\"id\":1}]"));
        Assert.Throws<InvalidDataException>(() => Create(original with { Paired = basis with { Envelope = forged.RootElement } }));
    }

    [Fact]
    public void Final_forget_reuses_exact_native_move_receipt_and_checks_family_after_its_own_journal()
    {
        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        var command = File.ReadAllText(Path.Combine(db, "SqlTrashForgetCommand.cs"));
        Assert.Contains("PairedDop.CaptureOwnedEntryAsync(cs, nonce, displayed, shown, token, forForget: true)", command);
        var apply = command[command.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal)..];
        Assert.Contains("PairedDop.ReadBefore(conn, tx, record, paired.Cursor, FixtureNonce", apply);
        Assert.Contains("current.Evidence != paired.Evidence || current.Family != paired.Family", apply);
        Assert.Contains("record.Document.RootElement, Marker, original.Paired?.Evidence", apply);
        Assert.Contains("if (forWrite && original.Paired is { } paired)", command);
        Assert.Contains("PairedDop.VerifyForgottenFamily(conn, tx, paired, FixtureNonce, token);", command);
        var paired = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopRestore.cs"));
        Assert.Contains("SqlEmptyDopTrashCommand.RequireSourceReceipt(conn, tx, cursor.ProtocolEpoch, nonce, evidence,", paired);
        Assert.Contains("SqlEmptyDopTrashCommand.RequireDocumentShape(conn, tx, evidence, forWrite, present: false, token);", paired);
        Assert.Contains("(!forForget && record.Entry.DaysLeft <= 0)", paired);
        Assert.Contains("source.Entry.Id, source.PayloadDigest, forWrite: true, token, checkExternal: true, allowRetainedMain: false) != source.Family", paired);
        var core = File.ReadAllText(Path.Combine(db, "SqlServerTrashRestore.cs"));
        var forget = core[core.IndexOf("internal static bool ForgetCore", StringComparison.Ordinal)..
            core.IndexOf("public static int Purge", StringComparison.Ordinal)];
        Assert.Contains("TrashRestoreSafety.ValidateForget(root, kind);", forget);
        Assert.Contains("RequireEmptyDopEnvelope(root) != provenEmptyDop", forget);
        Assert.Contains("ReadCompleteEmptyContractRow(conn, tx, root)", forget);
        Assert.Contains("RequireNoExternalDependencies(conn, tx, root)", forget);
        Assert.Contains("DELETE dbo.trash WHERE id=@id", forget);
        Assert.DoesNotContain("DELETE dbo.contracts", forget);
    }
}
