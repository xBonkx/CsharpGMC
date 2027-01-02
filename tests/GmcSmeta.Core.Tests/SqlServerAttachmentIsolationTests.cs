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
        var first = SqlServerAttachments.IsolatedStorageFolder(root, 12);
        var second = SqlServerAttachments.IsolatedStorageFolder(root, 13);
        Assert.Equal(Path.Combine(root, "workspace", "attachments", "12"), first);
        Assert.NotEqual(first, second);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerAttachments.IsolatedStorageFolder(root, 0));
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
    public void ScopedAttachmentReceiptChecksPhysicalOwnerAndFinalPrimarySet()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        string Source(string file)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
        var helper=Source("SqlServerAttachments.cs");
        Assert.Contains("EntrySelect(includeOwner: true) + \" WITH (UPDLOCK) WHERE id IN (\"",helper);
        Assert.Contains("SqlInteger.ReadInt64(reader, 9) != contractId",helper);
        var metadata=Source("SqlAttachmentMetadataCommand.cs");
        Assert.True(metadata.IndexOf("var finalContext =",StringComparison.Ordinal) >
            metadata.IndexOf("SqlServerAttachments.ApplyRole(conn",StringComparison.Ordinal));
        Assert.Contains("finalContext.Archived || finalContext.ObjectId != objectId",metadata);
        var register=Source("SqlAttachmentRegisterCommand.cs");
        Assert.Contains("!string.Equals(finalContext.Folder, objectFolder, StringComparison.Ordinal)",register);
        Assert.Contains("primaryIds.Length == 0 ? new[] { ids[0] } : primaryIds",register);
        Assert.True(register.IndexOf("var finalContext =",StringComparison.Ordinal) >
            register.IndexOf("SqlServerAttachments.ApplyRegistration(conn",StringComparison.Ordinal));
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

    [Fact]
    public void ScopedNativeDecoderDistinguishesNullsFromIdenticalDisplayValues()
    {
        using var table = new System.Data.DataTable();
        foreach (var type in new[] { typeof(long), typeof(string), typeof(string), typeof(long), typeof(string),
            typeof(DateTime), typeof(string), typeof(string), typeof(bool) })
            table.Columns.Add(new System.Data.DataColumn { DataType = type });
        table.Rows.Add(11L, "a.pdf", "a.pdf", 4L, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
        table.Rows.Add(11L, "a.pdf", "a.pdf", 4L, "", DateTime.MinValue, "", "", false);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        var nativeNull = SqlServerAttachments.ReadEntry(reader);
        Assert.True(reader.Read());
        var nativeValue = SqlServerAttachments.ReadEntry(reader);
        Assert.Equal(nativeValue, nativeNull with { Nulls = SqlServerAttachments.NullMetadata.None });
        Assert.NotEqual(nativeValue, nativeNull);

        const string nonce = "abcdef0123456789abcdef0123456789";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        var basis = new SqlServerAttachments.ScopedSnapshot(101, 202, "", false, [nativeNull], new(Guid.NewGuid(), 10, 2, 1));
        var op = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlWriteIntent Delete(SqlServerAttachments.ScopedSnapshot snapshot) =>
            SqlAttachmentMetadataCommand.CreateDelete(cs, nonce, snapshot, [11L], op, session).Intent;
        var nulls = Delete(basis);
        foreach (var flag in Enum.GetValues<SqlServerAttachments.NullMetadata>().Where(flag => flag != 0))
        {
            var changed = Delete(basis with { Entries = [nativeNull with { Nulls = nativeNull.Nulls & ~flag }] });
            Assert.NotEqual(nulls.Changes.Single().Expected, changed.Changes.Single().Expected);
            Assert.Equal(nulls.Changes.Single().Desired, changed.Changes.Single().Desired);
        }
    }
    [Fact]
    public void OwnedAttachmentMutationUsesArchiveMarkerWithoutChangingLegacyContext()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        var helper = Source("SqlServerAttachments.cs");
        Assert.Contains("SqlServerWorkspace.KpArchiveExistsForContractSql", helper);
        Assert.Contains("ContextSql(hint, ownedMutation)", helper);
        Assert.Contains("ContextSql(\"\", ownedMutation: tx is not null, inspectAbsentOwner: inspectAbsentOwner)", helper);
        Assert.Contains("ownedMutation = false", helper);
        var register = Source("SqlAttachmentRegisterCommand.cs");
        Assert.Contains("requireGeneratedIdentity: true, ownedMutation: true", register);
        Assert.Contains("var finalContext = SqlServerAttachments.ReadContext(conn, tx, contractId, ownedMutation: true)", register);
        var metadata = Source("SqlAttachmentMetadataCommand.cs");
        Assert.Contains("var context = SqlServerAttachments.ReadContext(conn, tx, contractId, ownedMutation: true)", metadata);
        Assert.Contains("var finalContext = SqlServerAttachments.ReadContext(conn, tx, contractId, ownedMutation: true)", metadata);
        Assert.DoesNotContain("        RequireActiveOwnerAfterWrite(conn, tx);", register);
        Assert.DoesNotContain("        RequireActiveOwnerAfterWrite(conn, tx);", metadata);
    }

    [Fact]
    public void ExecutorChecksAttachmentTerminalProofAfterJournalOnlyForNewWrites()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlWriteExecutor.cs"));
        int At(string value)
        {
            var index = source.IndexOf(value, StringComparison.Ordinal);
            Assert.True(index >= 0, value);
            return index;
        }
        var prior = At("return (prior, prior.State == SqlWriteJournalState.Recorded);");
        var validate = At("adapter.Validate(conn, tx, intent);");
        var journal = At("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);");
        var terminal = At("return (SqlWriteJournalResult.Recorded(receipt), false);");
        Assert.True(prior < validate && validate < journal);
        var register = At("attachmentRegister.VerifyTerminalRegistration(conn, tx, receipt);");
        var metadata = At("attachmentMetadata.RequireActiveOwnerAfterWrite(conn, tx);");
        Assert.True(journal < register && register < terminal);
        Assert.True(journal < metadata && metadata < terminal);
        var role = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlAttachmentMetadataCommand.cs"));
        var write = role.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var verifyRole = role.IndexOf("internal void RequireActiveOwnerAfterWrite(", StringComparison.Ordinal);
        Assert.True(0 <= write && write < verifyRole);
        var roleApply = role[write..verifyRole];
        var roleProof = role[verifyRole..];
        Assert.Contains("SqlServerAttachments.ApplyRole(conn", roleApply);
        var deleteDml = roleApply.IndexOf("SqlServerAttachments.ApplyDelete(conn", StringComparison.Ordinal);
        var roleDml = roleApply.IndexOf("SqlServerAttachments.ApplyRole(conn", StringComparison.Ordinal);
        Assert.True(0 <= deleteDml && deleteDml < roleDml);
        Assert.DoesNotContain("RequireExactAfter(conn, tx);", roleApply);
        Assert.Equal(1, roleApply.Split("SqlServerAttachments.ReadMutationEntries(conn, tx, contractId, affected, includePrimary)").Length - 1);
        Assert.Contains("Proof(actualBefore), Proof(after)", roleApply);
        Assert.DoesNotContain("if (delete) return;", roleProof);
        Assert.Contains("RequireExactAfter(conn, tx);", roleProof);
        Assert.Contains("if (!actualAfter.SequenceEqual(after))", roleProof);
        Assert.DoesNotContain("ApplyRole(", roleProof);
        var adapter = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlAttachmentRegisterCommand.cs"));
        var apply = adapter.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var verify = adapter.IndexOf("internal void VerifyTerminalRegistration(", StringComparison.Ordinal);
        Assert.True(0 <= apply && apply < verify);
        var provisional = adapter[apply..verify];
        Assert.Contains("SqlServerAttachments.ApplyRegistration(conn", provisional);
        Assert.Contains("Digest(expected)", provisional);
        Assert.DoesNotContain("ExecuteReader", provisional);
        var proof = adapter[verify..];
        Assert.DoesNotContain("ApplyRegistration(", proof);
        Assert.Contains("SqlWriteGeneratedIds.Decode(", proof);
        Assert.Contains("offsets.Remove(SqlInteger.ReadInt64(reader, 0), out var offset)", proof);
        Assert.Contains("if (!actual.SequenceEqual(expected))", proof);
        Assert.Contains("SqlServerAttachments.RequireSignedPrimaryIds(reader,", proof);
        Assert.Contains("finalContext.Archived || finalContext.ObjectId != objectId", proof);
    }
}
