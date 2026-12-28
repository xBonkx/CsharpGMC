using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Db;
using MoveCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;
using RestoreCommand = GmcSmeta.Core.Db.SqlStandaloneTrashRestoreCommand;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpTrashAcceptanceTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private const string EmptySnapshot = """
        {"contracts":[{"id":12,"object_id":84,"kind":"kp","locked":false,
          "company_id":27,"agreement_id":null,"base_contract_id":null,"stage_of":null,
          "stage_no":null,"stage_sum":null,"stage_rest":false,"annex_number":"",
          "name":"Вентиляция 🚀  ","note":"","smr_amount":null}],
         "systems":[],"positions":[],"procurement":[],"movements":[],"acts":[],
         "act_lines":[],"shipment_lines":[],"smr_costs":[],"attachments":[],
         "spec_revisions":[],"contract_links":[],"price_links":[]}
        """;

    [Fact]
    public void EmptyKpNativePayloadIsAcceptedByTheStandaloneRestoreReaderAndKeepsOwner()
    {
        using var native = new MemoryStream(Encoding.Unicode.GetBytes(EmptySnapshot));
        var (decoded, digest) = SqlServerTrash.ReadStagePayload(native);
        using var snapshot = decoded;
        var root = snapshot.RootElement;
        SqlServerTrash.RequireEmptyKpPayload(root, document: 12, owner: 84);
        TrashRestoreSafety.ValidateSnapshot(root, "contract");
        var contract = root.GetProperty("contracts")[0];
        Assert.Equal("Вентиляция 🚀  ", contract.GetProperty("name").GetString());
        Assert.Equal("", contract.GetProperty("note").GetString());
        Assert.Equal(JsonValueKind.Null, contract.GetProperty("smr_amount").ValueKind);
        Assert.Equal(new long[] { 27 }, SqlServerTrash.DirectoryReferences(root)["companies"]);
        var deletable = TrashDependencyScope.FromSnapshot(root);
        Assert.True(deletable.MatchesDocument(12));
        Assert.False(deletable.MatchesObject(84));

        var epoch = Guid.NewGuid();
        var entry = new SqlServerTrash.TrashEntry(46, "contract", "Вентиляция 🚀  ", "Площадка", 0,
            new DateTime(2026, 12, 19, 7, 45, 0), "fixture");
        var original = new RestoreCommand.Original(entry, SqlActSignatureCommand.Digest(new
            {
                entry.Id, entry.Kind, entry.Title, entry.ObjectName, entry.Rows, entry.DeletedAt, entry.DeletedBy,
                PayloadDigest = digest
            }), epoch, contract.GetProperty("object_id").GetInt64(), contract.GetProperty("id").GetInt64(),
            DestinationExists: true, [12], [], [], RequiresProtectedIdentity: true);
        var restore = RestoreCommand.CreateOwnedSchema32(Nonce, original, Guid.NewGuid(), Guid.NewGuid());
        var restored = new RestoreCommand.NativeRestoreIdentity(RootId: 31, ObjectId: 84, AuditId: 65);
        var identity = restored.Encode(restore.Intent, Nonce);
        Assert.Equal(restored, restore.RequireRestoredIdentity(restored, identity, identity));
        Assert.Throws<InvalidDataException>(() => restore.RequireRestoredIdentity(restored with { ObjectId = 85 }, identity));
        Assert.Throws<InvalidDataException>(() => restore.RequireRestoredIdentity(restored with { RootId = 12 }, identity));
        Assert.DoesNotContain(restore.Intent.Changes, change => change.Target.Entity == SqlWriteEntity.Contract);
    }

    [Fact]
    public void MoveAndRestoreNeverShareReceipts()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var move = new MoveCommand(Nonce, new(new(epoch, 8, 3, 5), 12, 84, "КП", "Дом", "digest"), operation, session);
        var entry = new SqlServerTrash.TrashEntry(46, "contract", "КП", "Дом", 0,
            new DateTime(2026, 12, 19, 7, 45, 0), "fixture");
        var restore = RestoreCommand.CreateOwnedSchema32(Nonce,
            new(entry, "snapshot", epoch, 84, 12, true, [12], [], [], RequiresProtectedIdentity: true),
            Guid.NewGuid(), session);
        var movedIdentity = SqlWriteGeneratedIds.Encode(move.Intent, Nonce, [entry.Id]);
        var restored = new RestoreCommand.NativeRestoreIdentity(31, 84, 65);
        var restoredIdentity = restored.Encode(restore.Intent, Nonce);

        Assert.Equal(entry.Id, move.DecodeTrashId(movedIdentity, movedIdentity));
        Assert.Throws<InvalidDataException>(() => restore.RequireRestoredIdentity(restored, movedIdentity));
        Assert.Throws<InvalidDataException>(() => move.DecodeTrashId(restoredIdentity, null));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public void TransferRequiresBothStoredCapabilitiesAndProtectedIdentity(bool move, bool restore,
        bool slot, bool expected)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        if (move) kinds.Add(MoveCommand.FixtureKind);
        if (restore) kinds.Add(RestoreCommand.FixtureKind);
        Assert.Equal(expected, MoveCommand.HasRecoverableCapability(kinds, slot));
    }

    [Fact]
    public void ProtectedMoveAndRestoreReadTheExistingMandatorySlotWithoutDynamicSql()
    {
        var move=Source("SqlServerWorkspace.EmptyKpTrash.cs");
        var apply=move[move.IndexOf("internal SqlWriteReceipt ApplyAndRecord",StringComparison.Ordinal)..
            move.IndexOf("private void RequireMoved",StringComparison.Ordinal)];
        Assert.Contains("SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default)",apply);
        var record=apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)",StringComparison.Ordinal);
        var proof=apply.IndexOf("RequireMoved(conn, tx, trashId, forWrite: true",StringComparison.Ordinal);
        var generated=apply.IndexOf("DecodeTrashId(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), SqlWriteGeneratedIds.PayloadBytes(1), default), generated)",StringComparison.Ordinal);
        Assert.True(record>=0&&record<proof&&proof<generated);
        Assert.Contains("DecodeTrashId(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), SqlWriteGeneratedIds.PayloadBytes(1), token), ack.GeneratedIdentity)",move);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(conn",move);
        var restore=Source("SqlStandaloneTrashRestoreCommand.cs");
        Assert.Contains("RequiresProtectedIdentity = SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct)",restore);
        Assert.Contains("var payload = original.RequiresProtectedIdentity",restore);
        Assert.Contains("? emitted ?? SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), NativeRestoreIdentity.PayloadBytes, token)",restore);
        Assert.Contains(": emitted;",restore); // old unprotected restore still uses its audit-only route
        Assert.Contains("var recheckSlot = emitted is not null;",restore);
        Assert.Contains("recheckSlot ? \"\\n\" + SqlWriteGeneratedIds.ReadRequiredPayloadSql : \"\"",restore);
        Assert.Contains("if (recheckSlot) SqlWriteGeneratedIds.BindPayloadRead(cmd, Intent, NativeRestoreIdentity.PayloadBytes)",restore);
        Assert.Contains("GeneratedIdentity = original.RequiresProtectedIdentity ? expected.Encode(intent, FixtureNonce) : null",restore);
        Assert.Contains("RequireRestoredIdentity(actual, payload, emitted)",restore);
        Assert.Contains("NativeRestoreIdentity.Decode(payload, Intent, FixtureNonce) != actual",restore);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayloadSql",restore);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(conn",restore);
    }

    [Fact]
    public void CandidateDigestMatchesTheNativeWitnessUsedByStandardRestore()
    {
        var dump = new Dictionary<string, object?> { ["contracts"] = new[] { new { id = 12, kind = "kp" } } };
        using var native = new MemoryStream(Encoding.Unicode.GetBytes("{\"contracts\":[{\"id\":12,\"kind\":\"kp\"}]}"));
        var (snapshot, digest) = SqlServerTrash.ReadStagePayload(native);
        using (snapshot)
            Assert.Equal(SqlServerTrash.EmptyKpPayloadDigest(dump), digest);
    }

    [Fact]
    public void MenuAvailabilityUsesTheSameExactNativeDocumentAndOwnerProofAsTheWriter()
    {
        var source = Source("SqlServerWorkspace.EmptyKpTrash.cs");
        var probe = source[source.IndexOf("internal static Task<SqlWriteFeedCursor?> ProbeAvailabilityAsync", StringComparison.Ordinal)..
            source.IndexOf("internal static Task<Original> CaptureAsync", StringComparison.Ordinal)];
        Assert.Contains("HasRecoverableCapability(checkpoint.EnabledKinds,", probe);
        Assert.Contains("HasShape(conn, tx, document, owner, forWrite: false, present: true, ct)", probe);
        var sql = MoveCommand.ShapeSql(forWrite: false, present: true);
        Assert.Contains("c.id=@id AND c.object_id=@owner", sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.systems WHERE contract_id=@id)", sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@id)", sql);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MoveRefusesUnseenOrUnreviewedNativeCascadeInBothProofs(bool present)
    {
        var sql = MoveCommand.ShapeSql(forWrite: true, present: present);
        Assert.Contains(MoveCommand.IncomingMetadataVisiblePredicate,MoveCommand.ShapeSql(forWrite:false,present:present));
        Assert.Contains("HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION')", sql);
        Assert.Contains("denied.permission_name IN (N'VIEW DEFINITION',N'CONTROL')", sql);
        Assert.Contains("f.delete_referential_action<>0", sql);
        Assert.Contains("ref_col.name COLLATE Latin1_General_100_BIN2=N'id'", sql);
        Assert.Contains("more.constraint_column_id>1", sql);
        foreach (var (table, key) in new[] { ("contracts", "stage_of"), ("contracts", "base_contract_id"),
            ("systems", "contract_id"), ("acts", "contract_id"), ("attachments", "contract_id"),
            ("smr_costs", "contract_id"), ("price_history", "contract_id"), ("spec_revisions", "contract_id"),
            ("agreement_migration_links", "document_id") })
        {
            Assert.Contains($"(OBJECT_ID(N'dbo.{table}',N'U'),N'{key}')", sql);
            Assert.Contains($"FROM dbo.{table} WITH (HOLDLOCK,FORCESEEK) WHERE {key}=@id", sql);
        }
    }

    [Fact]
    public void CompleteIncomingCatalogProofBelongsOnlyToTheSharedOptionalTrashRoute()
    {
        Assert.Contains(MoveCommand.IncomingMetadataVisiblePredicate,MoveCommand.SafeIncomingSchemaPredicate);
        Assert.Contains("sys.user_token tok",MoveCommand.IncomingMetadataVisiblePredicate);
        Assert.DoesNotContain("JOIN sys.objects",MoveCommand.IncomingMetadataVisiblePredicate);
        Assert.DoesNotContain("HAS_PERMS_BY_NAME",SqlWriteProtocolAdmission.MetadataVisiblePredicate);
        Assert.DoesNotContain("HAS_PERMS_BY_NAME",SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate);
        var dop=Source("SqlServerTrash.EmptyDopWrite.cs");
        var start=dop.IndexOf("internal static void RequireDocumentShape(",StringComparison.Ordinal);
        var shape=dop[start..dop.IndexOf("cmd.Parameters.Add(\"@id\"",start,StringComparison.Ordinal)];
        Assert.Contains("SqlEmptyKpTrashCommand.SafeIncomingSchemaPredicate",shape);
        Assert.Contains("SqlEmptyKpTrashCommand.NoIncomingRanges(hold)",shape);
        Assert.DoesNotContain("HAS_PERMS_BY_NAME",shape);
    }
    [Fact]
    public void MoveChecksRestoreDependenciesAfterJournalBeforeReturningReceipt()
    {
        var source = Source("SqlServerWorkspace.EmptyKpTrash.cs");
        var apply = source.IndexOf("internal SqlWriteReceipt ApplyAndRecord", StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record", apply, StringComparison.Ordinal);
        var terminal = source.IndexOf("RequireMoved(", journal, StringComparison.Ordinal);
        var dependencies = source.IndexOf("RecheckEmptyKpRestoreDependencies", journal, StringComparison.Ordinal);
        var returnReceipt = source.IndexOf("return receipt;", journal, StringComparison.Ordinal);
        Assert.True(journal < terminal && terminal < dependencies && dependencies < returnReceipt,
            "The same restorable snapshot's external references must still be valid after the journal insert.");
        Assert.Contains("before.Dump", source[dependencies..returnReceipt]);
        var trash = Source("SqlServerTrash.EmptyKp.cs");
        Assert.Contains("RequireNoExternalDependencies", trash);
    }

    private static string Source(string file)
    {
        var relative = Path.Combine("src", "GmcSmeta.Core", "Db", file);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }
}
