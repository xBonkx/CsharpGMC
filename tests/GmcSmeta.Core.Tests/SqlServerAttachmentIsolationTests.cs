using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlServerAttachmentIsolationTests
{
    private const string Production = "Server=invalid;Database=GmcSmeta;Integrated Security=true;Connect Timeout=1";
    private const string Pilot = "Server=invalid;Database=GmcSmetaPilot_Attachments;Integrated Security=true;Connect Timeout=1";

    [Fact]
    public void ProductionCannotRegisterOrChangeMetadataOrDelete()
    {
        Assert.Throws<InvalidOperationException>(() => SqlServerAttachments.Register(Production, 1,
            new[] { new SqlServerAttachments.NewFile("scan.pdf", "scan.pdf", 100) }, true, "rev"));
        Assert.Throws<InvalidOperationException>(() => SqlServerAttachments.SetSigned(Production, 1, 2, "scan.pdf", true, true, "rev"));
        Assert.Throws<InvalidOperationException>(() => SqlServerAttachments.Delete(Production, 1, new long[] { 2 }, "rev"));
        Assert.Throws<InvalidOperationException>(() => SqlServerAttachments.StorageFolder(Production, 1, @"\\server\share"));
    }

    [Fact]
    public void NoLocalArchiveFallback()
    {
        Assert.Throws<InvalidOperationException>(() => SqlServerAttachments.StorageFolder(Pilot, 1, ""));
        Assert.Throws<InvalidOperationException>(() => SqlServerAttachments.StorageFolder(Pilot, 1, @"C:\Temp"));
        Assert.Throws<InvalidOperationException>(() => SqlServerAttachments.StorageFolder(Pilot, 1, "relative"));
    }

    [Fact]
    public void UncArchiveIsScopedToPilotAndContract()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(@"\\server\share\object\Договоры\GmcSmetaPilot_Attachments\42",
            SqlServerAttachments.StorageFolder(Pilot, 42, @"\\server\share\object"));
    }

    [Fact]
    public void InvalidSelectionsAreRejectedBeforeConnection()
    {
        Assert.Throws<ArgumentException>(() => SqlServerAttachments.Delete(Pilot, 1, new long[] { 2, 2 }, "rev"));
        Assert.Throws<ArgumentException>(() => SqlServerAttachments.SetSigned(Pilot, 1, 2, "scan.pdf", false, true, "rev"));
    }

    [Fact]
    public void DemoAttachmentFolderIsContractScopedAndNeedsNoNetworkShare()
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-demo-" + Guid.NewGuid().ToString("N"));
        var first = SqlServerAttachments.DemoStorageFolder(root, 12);
        var second = SqlServerAttachments.DemoStorageFolder(root, 13);
        Assert.Equal(Path.Combine(root, "workspace", "attachments", "12"), first);
        Assert.NotEqual(first, second);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerAttachments.DemoStorageFolder(root, 0));
        Assert.False(Directory.Exists(root));
    }


    [Fact]
    public void ScopedRegistrationPlanIsDocumentLocalAndBindsFileMetadata()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        const string objectFolder = @"\\server\share\object";
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
        var basis = new SqlServerAttachments.ScopedSnapshot(7, 1, objectFolder, false, [], cursor);
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlAttachmentRegisterCommand Command(SqlServerAttachments.ScopedSnapshot original, long size) =>
            SqlAttachmentRegisterCommand.CreateOwnedSchema32(cs, nonce, original,
                [new SqlServerAttachments.NewFile("scan.pdf",
                    Path.Combine(SqlServerAttachments.StorageFolder(cs, original.ContractId, original.Folder), "scan.pdf"), size)],
                true, operation, session);
        var first = Command(basis, 100);
        var same = Command(basis, 101);
        var other = Command(basis with { ContractId = 8 }, 100);
        Assert.NotEqual(first.Intent.RequestFingerprint, same.Intent.RequestFingerprint);
        var firstScope = SqlWriteExecutor.Prepare(first.Intent, first).DomainScope;
        Assert.True(firstScope.ConflictsWith(SqlWriteExecutor.Prepare(same.Intent, same).DomainScope));
        Assert.False(firstScope.ConflictsWith(SqlWriteExecutor.Prepare(other.Intent, other).DomainScope));
        SqlWriteScopePlan ObjectEdit(long id) => new([
            new(new(SqlWriteEntity.Object,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)]);
        Assert.True(firstScope.ConflictsWith(ObjectEdit(basis.ObjectId)));
        Assert.False(firstScope.ConflictsWith(ObjectEdit(basis.ObjectId + 1)));
        Assert.Throws<SqlWriteDependencyException>(() => Command(basis with { Archived = true }, 100));
        Assert.Throws<ArgumentException>(() => SqlAttachmentRegisterCommand.CreateOwnedSchema32(cs, nonce, basis,
            [new SqlServerAttachments.NewFile("scan.pdf", @"\\server\share\outside\scan.pdf", 100)],
            true, operation, session));
    }

    [Fact]
    public void ScopedRoleAndDeleteIntentsBindOnlyAffectedMetadataAndProtectPrimary()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
        var date = new DateTime(2026, 12, 14);
        var first = new SqlServerAttachments.Entry(11, "first.pdf", "first.pdf", 100, "u", date, "", "signed_contract", true);
        var second = new SqlServerAttachments.Entry(12, "second.pdf", "second.pdf", 200, "u", date, "", "", false);
        var unrelated = new SqlServerAttachments.Entry(13, "other.txt", "other.txt", 300, "u", date, "", "", false);
        var basis = new SqlServerAttachments.ScopedSnapshot(7, 1, "", false, [first, second, unrelated], cursor);
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlAttachmentMetadataCommand Mark(SqlServerAttachments.ScopedSnapshot o, bool primary) =>
            SqlAttachmentMetadataCommand.CreateRole(cs, nonce, o, 12, true, primary, operation, session);
        var mark = Mark(basis, true);
        var expected = new[] { first with { IsPrimary = false }, second with { Role = "signed_contract", IsPrimary = true } };
        Assert.Equal(SqlActSignatureCommand.Digest(expected), mark.Intent.Changes.Single().Desired.Value);
        Assert.Equal(mark.Intent.RequestFingerprint,
            Mark(basis with { Entries = [first, second, unrelated with { Note = "peer" }] }, true).Intent.RequestFingerprint);
        Assert.NotEqual(mark.Intent.RequestFingerprint,
            Mark(basis with { Entries = [first with { Note = "peer" }, second, unrelated] }, true).Intent.RequestFingerprint);
        var keep = Mark(basis, false);
        Assert.Equal(SqlActSignatureCommand.Digest(new[] { first, second with { Role = "signed_contract" } }),
            keep.Intent.Changes.Single().Desired.Value);
        var auto = Mark(basis with { Entries = [second, unrelated] }, false);
        Assert.Equal(SqlActSignatureCommand.Digest(new[] { second with { Role = "signed_contract", IsPrimary = true } }),
            auto.Intent.Changes.Single().Desired.Value);
        var remove = SqlAttachmentMetadataCommand.CreateDelete(cs, nonce, basis, [12L, 11L], operation, session);
        Assert.Equal(SqlActSignatureCommand.Digest(Array.Empty<SqlServerAttachments.Entry>()),
            remove.Intent.Changes.Single().Desired.Value);
        Assert.Equal(SqlActSignatureCommand.Digest(new[] { first, second }), remove.Intent.Changes.Single().Expected.Value);
        Assert.True(SqlWriteExecutor.Prepare(mark.Intent, mark).DomainScope.ConflictsWith(
            SqlWriteExecutor.Prepare(remove.Intent, remove).DomainScope));
        var peer = Mark(basis with { ContractId = 8 }, true);
        Assert.False(SqlWriteExecutor.Prepare(mark.Intent, mark).DomainScope.ConflictsWith(
            SqlWriteExecutor.Prepare(peer.Intent, peer).DomainScope));
        // A metadata-only edit does not depend on the object folder.
        var objectEdit = new SqlWriteScopePlan([
            new(new(SqlWriteEntity.Object,basis.ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)]);
        var markScope=SqlWriteExecutor.Prepare(mark.Intent,mark).DomainScope;
        Assert.False(markScope.ConflictsWith(objectEdit));
        var registrationScope=SqlServerAttachments.MutationScope(basis.ObjectId,basis.ContractId,
            new(SqlWriteEntity.Contract,basis.ContractId,"attachments_register"),readsFolder:true);
        Assert.True(registrationScope.ConflictsWith(objectEdit));
        Assert.True(registrationScope.ConflictsWith(markScope));
        Assert.Throws<SqlWriteDependencyException>(() => Mark(basis with { Archived = true }, true));
        Assert.Throws<ArgumentException>(() => SqlAttachmentMetadataCommand.CreateDelete(cs, nonce, basis, [11L, 11L], operation, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlAttachmentMetadataCommand.CreateDelete(cs, nonce, basis, [99L], operation, session));
    }
}
