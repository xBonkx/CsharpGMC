using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedAccessListIssueTests
{
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static SqlWriteFeedCursor Cursor() => new(Guid.NewGuid(), 20, 1, 7);
    private static AccessSite Site() => new(7, "Объект", "Адрес", "Стройка", "Работы", @"C:\docs", "Заказчик", "№1", "01.02.2026");
    private static PeoplePerson Person(long id = 3) => new(id, " Иванов  Иван " + id, "Прораб", "1.2.1980", "заметка", "", "", true, 1);
    private static PeopleCar Car(long id = 3) => new(id, "Марка " + id, "А 123 ВВ 125", "", true, 1);
    private static AccessCompany Company(long id = 21) => new(id, "ООО Ромашка", "Адрес", "ИНН", "", "Петров Пётр");
    private static SqlAccessListIssueCommand.Snapshot Basis(SqlWriteFeedCursor cursor) =>
        new(cursor, Site(), [Person(), Person(4), Person(5)], [Car(), Car(6)], [Company(), Company(22)], true);

    private static AccessListPublishedFile.Evidence PublishFixture(string path, SqlAccessListIssueCommand.Plan plan, byte[]? bytes = null)
    {
        // Tests only the byte witness lifecycle, not real XLSX rendering.
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        output.Write(bytes ?? new byte[] { 1, 2, 3 });
        return AccessListPublishedFile.ConfirmWritten(output, plan);
    }

    [Fact]
    public void OnePlanPreservesExactOrderBirthCarsRequisitesAndOriginalPayload()
    {
        var operation = Guid.NewGuid();
        var original = Basis(Cursor());
        var plan = SqlAccessListIssueCommand.Prepare(original, [4, 3], [6, 3], 21, "  Текст\r\n ", operation);
        Assert.Equal(new long[] { 4, 3 }, plan.Document.People.Select(p => p.Id));
        Assert.Equal(new long[] { 6, 3 }, plan.Document.Cars.Select(c => c.Id));
        Assert.Equal("1.2.1980", plan.Document.People[1].Birth);
        Assert.Equal(Person().Fio, plan.Document.People[1].Fio);
        Assert.Equal("А 123 ВВ 125", plan.Document.Cars[1].Plate);
        Assert.Equal("ИНН Юр.адрес: Адрес", plan.Document.Requisites);
        Assert.Equal("Генеральный директор ООО Ромашка Петров Пётр", plan.Document.Signer);
        Assert.Equal("  Текст\r\n ", plan.Document.Intro);
        using var json = JsonDocument.Parse(plan.Payload);
        Assert.Equal(operation, json.RootElement.GetProperty("OperationId").GetGuid());
        Assert.Equal(plan.Document.People[1].Birth, json.RootElement.GetProperty("People")[1].GetProperty("Birth").GetString());
        Assert.Equal(plan.Document.Cars[1].Plate, json.RootElement.GetProperty("Cars")[1].GetProperty("Plate").GetString());
        original.People[0].Selected = true;
        Assert.Equal(Person().Fio, plan.Document.People[1].Fio); // not a mutable display row
        Assert.Equal(AccessListLetterhead.GmcRequisites, AccessListLetterhead.ForCompany(Company() with { Name = "ООО ГМЦ" }).Requisites);
        var withoutCompany = SqlAccessListIssueCommand.Prepare(original, [3], [], null, "", Guid.NewGuid());
        Assert.Null(withoutCompany.Document.CompanyId);
        Assert.Equal("", withoutCompany.Document.Requisites);
        Assert.Equal("", withoutCompany.Document.Signer);
    }

    [Fact]
    public void RefusesAbsentDuplicateUnadmittedOrNonObjectBasisBeforeFilePublication()
    {
        var basis = Basis(Cursor());
        var operation = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => SqlAccessListIssueCommand.Prepare(basis, [], [3], 21, "", operation));
        Assert.Throws<ArgumentException>(() => SqlAccessListIssueCommand.Prepare(basis, [3, 3], [], 21, "", operation));
        Assert.Throws<ArgumentException>(() => SqlAccessListIssueCommand.Prepare(basis, [3], [3, 3], 21, "", operation));
        Assert.Throws<SqlWriteDependencyException>(() => SqlAccessListIssueCommand.Prepare(basis, [9], [], 21, "", operation));
        Assert.Throws<SqlWriteDependencyException>(() => SqlAccessListIssueCommand.Prepare(basis, [3], [9], 21, "", operation));
        Assert.Throws<SqlWriteDependencyException>(() => SqlAccessListIssueCommand.Prepare(basis, [3], [], 9, "", operation));
        Assert.Throws<SqlWriteDependencyException>(() => SqlAccessListIssueCommand.Prepare(basis with { ListIssueReady = false }, [3], [], 21, "", operation));
        Assert.Throws<SqlWriteDependencyException>(() => SqlAccessListIssueCommand.Prepare(basis with { Site = Site() with { AgreementId = 12 } }, [3], [], 21, "", operation));
        Assert.Throws<ArgumentException>(() => SqlAccessListIssueCommand.Prepare(basis,
            Enumerable.Range(1, SqlAccessListIssueCommand.MaxSelected + 1).Select(x => (long)x).ToArray(), [], 21, "", operation));
    }

    [Fact]
    public void IntentIsExactSelectedProofWithoutExpandingDurablePersonDomain()
    {
        var dir = Directory.CreateTempSubdirectory("gmc-list-plan-");
        try
        {
            var path = Path.Combine(dir.FullName, "list.xlsx");
            var basis = Basis(Cursor());
            var operation = Guid.NewGuid(); var session = Guid.NewGuid();
            string Fingerprint(SqlAccessListIssueCommand.Snapshot snapshot, long[]? people = null, byte[]? bytes = null)
            {
                var plan = SqlAccessListIssueCommand.Prepare(snapshot, people ?? [3, 4], [3], 21, "same", operation);
                if (File.Exists(path)) File.Delete(path); // isolated test fixture only
                var fileProof = PublishFixture(path, plan, bytes);
                using var command = SqlAccessListIssueCommand.OpenPublished(Nonce, plan, fileProof, session);
                command.Intent.RequireDurableTargets();
                Assert.Single(command.Intent.Changes);
                Assert.All(command.Intent.Expectations, x => Assert.NotEqual(SqlWriteEntity.Person, x.Target.Entity));
                return command.Intent.RequestFingerprint;
            }
            var original = Fingerprint(basis);
            Assert.Equal(original, Fingerprint(basis with { People = [Person(), Person(4), Person(5) with { Birth = "other" }] }));
            Assert.Equal(original, Fingerprint(basis with { People = [Person() with { Note = "other" }, Person(4)] }));
            Assert.Equal(original, Fingerprint(basis with { Cars = [Car(), Car(6) with { Model = "other" }] }));
            Assert.Equal(original, Fingerprint(basis with { Companies = [Company(), Company(22) with { Address = "other" }] }));
            Assert.NotEqual(original, Fingerprint(basis with { People = [Person() with { Birth = "4.5.1988" }, Person(4)] }));
            Assert.NotEqual(original, Fingerprint(basis with { People = [Person() with { Active = false }, Person(4)] }));
            Assert.NotEqual(original, Fingerprint(basis with { Cars = [Car() with { Model = "other" }] }));
            Assert.NotEqual(original, Fingerprint(basis with { Cars = [Car() with { Plate = "other" }] }));
            Assert.NotEqual(original, Fingerprint(basis with { Cars = [Car() with { Active = false }] }));
            Assert.NotEqual(original, Fingerprint(basis with { Companies = [Company() with { Address = "other" }] }));
            Assert.NotEqual(original, Fingerprint(basis with { Site = Site() with { ContractNumber = "№2" } }));
            Assert.NotEqual(original, Fingerprint(basis, [4, 3]));
            Assert.NotEqual(original, Fingerprint(basis, bytes: [3, 2, 1]));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExactSharedDirectoryAndOwnerScopesConflictOnlyWithAffectedNativeRows()
    {
        var dir = Directory.CreateTempSubdirectory("gmc-list-scope-");
        try
        {
            var path = Path.Combine(dir.FullName, "list.xlsx");
            var plan = SqlAccessListIssueCommand.Prepare(Basis(Cursor()), [3], [6], 21, "", Guid.NewGuid());
            var fileProof = PublishFixture(path, plan);
            using var command = SqlAccessListIssueCommand.OpenPublished(Nonce, plan, fileProof, Guid.NewGuid());
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            Assert.Equal(Nonce, prepared.FixtureNonce);
            var equivalent = new SqlWriteIntent(command.Intent.OperationId, command.Intent.ClientSessionId, command.Kind,
                command.Intent.Changes, command.Intent.Expectations.Where(e => e.Target != command.Intent.Changes[0].Target),
                protocolEpoch: command.Intent.ProtocolEpoch);
            Assert.Equal(command.Intent.RequestFingerprint, equivalent.RequestFingerprint);
            Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.Prepare(equivalent, command));
            var scope = command.PrepareScope(command.Intent);
            bool Conflicts(SqlWriteEntity entity, long id, SqlWriteScopeRole role, string? field = null) =>
                scope.ConflictsWith(new SqlWriteScopePlan([new(new(entity, id, role, field), SqlWriteLockMode.Exclusive)]));
            Assert.True(Conflicts(SqlWriteEntity.Person, 3, SqlWriteScopeRole.Field, SqlCarActiveCommand.ActiveField));
            Assert.True(Conflicts(SqlWriteEntity.Car, 6, SqlWriteScopeRole.Field, SqlCarActiveCommand.ActiveField));
            Assert.False(Conflicts(SqlWriteEntity.Person, 4, SqlWriteScopeRole.Field, SqlCarActiveCommand.ActiveField));
            Assert.False(Conflicts(SqlWriteEntity.Car, 3, SqlWriteScopeRole.Identity));
            Assert.True(Conflicts(SqlWriteEntity.Company, 21, SqlWriteScopeRole.Identity));
            Assert.False(Conflicts(SqlWriteEntity.Company, 22, SqlWriteScopeRole.Identity));
            Assert.True(Conflicts(SqlWriteEntity.Object, 7, SqlWriteScopeRole.Membership));
            Assert.True(Conflicts(SqlWriteEntity.Object, 7, SqlWriteScopeRole.State));
            Assert.False(Conflicts(SqlWriteEntity.Object, 8, SqlWriteScopeRole.State));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ListPreparationReusesOnlyTheExistingFolderAccessListOwnerRange()
    {
        Assert.Equal(1, SqlEmptyFolderTrashRanges.AccessListOwnerSlot);
        Assert.Equal(("access_lists", "object_id"), SqlEmptyFolderTrashRanges.Preparable[0]);
        Assert.Equal(SqlCatalogPurchaseIndexes.CreateEmptyFolderReferenceRangeSql(1), SqlEmptyFolderTrashRanges.CreateAccessListOwnerRangeSql(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlEmptyFolderTrashRanges.CreateAccessListOwnerRangeSql(2));
        var proof = SqlEmptyFolderTrashRanges.AccessListOwnerRangeProofSql;
        Assert.Contains("dbo.access_lists", proof);
        Assert.Contains("object_id", proof);
        Assert.DoesNotContain("dbo.shipments", proof);
        Assert.DoesNotContain("dbo.metal_entries", proof);
    }

    [Fact]
    public async Task JournalRecoveryRequiresExactOwnIdAndNativeTerminalRowWithoutResubmission()
    {
        var dir = Directory.CreateTempSubdirectory("gmc-list-receipt-");
        try
        {
            var path = Path.Combine(dir.FullName, "list.xlsx");
            var plan = SqlAccessListIssueCommand.Prepare(Basis(Cursor()), [3], [], null, "", Guid.NewGuid());
            var fileProof = PublishFixture(path, plan);
            var session = Guid.NewGuid();
            using var command = SqlAccessListIssueCommand.OpenPublished(Nonce, plan, fileProof, session);
            var row = new AccessHistory(99, 7, "list", new DateTime(2026, 12, 29, 1, 2, 3), command.FilePath, Environment.UserName, command.Payload);
            var generated = command.EncodeGenerated(command.Intent, 99, row);
            var evidence = command.DecodeConfirmed(generated, null); // journal ACK carries base receipt, not generated identity
            Assert.Equal(99, evidence.Id);
            Assert.True(command.MatchesReadback(row, evidence.Id, evidence.NativeDigest));
            Assert.False(command.MatchesReadback(row with { CreatedAt = row.CreatedAt.AddTicks(1) }, evidence.Id, evidence.NativeDigest));
            Assert.False(command.MatchesReadback(row with { User = "different" }, evidence.Id, evidence.NativeDigest));
            Assert.False(command.MatchesReadback(row with { ObjectId = 8 }, evidence.Id, evidence.NativeDigest));
            Assert.False(command.MatchesReadback(row with { Data = row.Data + " " }, evidence.Id, evidence.NativeDigest));
            Assert.False(command.MatchesReadback(row with { File = row.File + "x" }, evidence.Id, evidence.NativeDigest));
            Assert.False(command.MatchesReadback(row with { Id = 100 }, evidence.Id, evidence.NativeDigest));
            Assert.False(command.MatchesReadback(null, evidence.Id, evidence.NativeDigest));
            var changed = generated.ToArray(); changed[^1] ^= 1;
            Assert.Throws<InvalidDataException>(() => command.DecodeConfirmed(generated, changed));
            Assert.Throws<InvalidDataException>(() => command.DecodeConfirmed(null, null));
            using var foreign = SqlAccessListIssueCommand.OpenPublished(Nonce, plan, fileProof, Guid.NewGuid());
            Assert.Throws<InvalidDataException>(() => foreign.DecodeConfirmed(generated, null));
            var unknown = new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed);
            await Assert.ThrowsAsync<InvalidOperationException>(() => command.ReadConfirmedAsync("must-not-open", session, unknown));
            Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void FileLeaseRetainsPublishedBytesAndNeverDeletesOrOverwrites()
    {
        var dir = Directory.CreateTempSubdirectory("gmc-list-file-");
        try
        {
            var path = Path.Combine(dir.FullName, "list.xlsx");
            var basis = Basis(Cursor()); var operation = Guid.NewGuid();
            var plan = SqlAccessListIssueCommand.Prepare(basis, [3], [], 21, "", operation);
            var fileProof = PublishFixture(path, plan);
            var otherPlan = SqlAccessListIssueCommand.Prepare(basis, [4], [], 21, "", operation);
            Assert.Throws<IOException>(() => SqlAccessListIssueCommand.OpenPublished(Nonce, otherPlan, fileProof, Guid.NewGuid()));
            using (var published = AccessListPublishedFile.Open(fileProof, plan))
            {
                Assert.True(published.IsUnchanged());
                Assert.Equal(3, published.Proof.Length);
                Assert.Equal(64, published.Proof.Sha256.Length);
                if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => File.WriteAllBytes(path, [3, 2, 1]));
            }
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
            File.WriteAllBytes(path, [3, 2, 1]);
            Assert.Throws<IOException>(() => AccessListPublishedFile.Open(fileProof, plan));
            File.Delete(path);
            using var later = AccessListPublishedFile.Open(PublishFixture(path, plan, [3, 2, 1]), plan);
            Assert.True(later.IsUnchanged());
            var evidenceType = typeof(AccessListPublishedFile.Evidence);
            Assert.Empty(evidenceType.GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                .Where(c => !c.IsPrivate));
            Assert.All(evidenceType.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic),
                property => Assert.False(property.CanWrite));
            using var invalidExtension = new FileStream(Path.Combine(dir.FullName, "other.docx"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None);
            invalidExtension.WriteByte(1);
            Assert.Throws<IOException>(() => AccessListPublishedFile.ConfirmWritten(invalidExtension, plan));
        }
        finally { dir.Delete(true); }
    }
}
