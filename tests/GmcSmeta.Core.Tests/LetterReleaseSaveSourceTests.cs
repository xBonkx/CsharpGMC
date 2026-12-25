namespace GmcSmeta.Core.Tests;

public sealed class LetterReleaseSaveSourceTests
{
    [Fact]
    public void ValidatedObjectAndOptionalContractAreRecheckedEvenWithoutAgreement()
    {
        const string path = "src/GmcSmeta.Core/Db/SqlServerLetters.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, path));
        Assert.Contains("validatedObjectId = objectId;", source);
        Assert.Contains("validatedContractId = document.ContractId;", source);
        Assert.Contains("SELECT COUNT_BIG(*) \" + ValidatedLetterOwner", source);
        Assert.Contains("validatedObjectId is null ? \"\" : verifyValidatedOwner", source);
        Assert.Contains("\" AND EXISTS (SELECT 1 \" + ValidatedLetterOwner", source);
    }

    [Fact]
    public void FreshAgreementBindingProvesTheSameLiveOwnerInTheFinalSaveBatch()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerLetters.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var context = File.ReadAllText(Path.Combine(root.FullName,
            "src/GmcSmeta.Core/Db/SqlServerLetters.AgreementContext.cs"));
        var save = source[source.IndexOf("private void SaveCore(", StringComparison.Ordinal)..
            source.IndexOf("private static long WriteLetterAndHistory(", StringComparison.Ordinal)];
        var owner = save.IndexOf("agreementOwner = ApplyAgreementContext(conn, tx", StringComparison.Ordinal);
        var history = save.IndexOf("var historyId=WriteLetterAndHistory(conn,tx,document,day,rev,json,existing?.Revision)", StringComparison.Ordinal);
        var proof = save.IndexOf("VerifySavedLetterAfterImage(conn, tx, document, day, rev, historyId, json, release, copyBefore, agreementOwner,", StringComparison.Ordinal);
        var commit = save.IndexOf("CommitPreservingArchive(tx);", StringComparison.Ordinal);
        Assert.True(owner >= 0 && history > owner && proof > history && commit > proof);
        var shared = source[source.IndexOf("private static long WriteLetterAndHistory(", StringComparison.Ordinal)..
            source.IndexOf("private static void BindLetterAfterImage(", StringComparison.Ordinal)];
        Assert.Contains("INSERT INTO dbo.gmc_letter_history(letter_id,revision,payload_json)", shared);
        Assert.Contains("OUTPUT INSERTED.id INTO @written VALUES(@id,@rev,@json)", shared);
        Assert.Contains("return historyId;", shared);
        Assert.Contains("return new(objectId, contractId, agreementId);", context);
        Assert.Contains("a.id=c.agreement_id AND a.object_id=c.object_id", context);
        Assert.Contains("c.id=@contract AND c.object_id=@object_id", context);
        Assert.Contains("c.kind IN(N'main',N'dop') AND a.archived=0", context);
        Assert.Contains("agreementOwner is null ? \"\" : verifyAgreementOwner", source);
        Assert.Contains("AND a.id=@agreement_id", source);
        Assert.Contains("Value = objectId", source);
        Assert.Contains("validatedContractId is long contractId ? contractId : DBNull.Value", source);
        Assert.Contains("Value = owner.AgreementId", source);
    }

    [Fact]
    public void CopyProvesItsLockedSourceStillMatchesAfterDestinationAndHistoryWrites()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerLetters.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var save = source[source.IndexOf("private void SaveCore(", StringComparison.Ordinal)..
            source.IndexOf("private static void BindLetterAfterImage(", StringComparison.Ordinal)];
        var admission = save.IndexOf("RequireLegacyWriteAdmission(conn, tx)", StringComparison.Ordinal);
        var lockedRead = save.IndexOf("Read(conn, tx, copySource.Id, true, out var sourceJson)", StringComparison.Ordinal);
        var audit = save.IndexOf("WriteLetterAndHistory(conn,tx,document,day,rev,json,existing?.Revision)", StringComparison.Ordinal);
        var shared=save[save.IndexOf("private static long WriteLetterAndHistory(",StringComparison.Ordinal)..];
        Assert.Contains("INSERT INTO dbo.gmc_letter_history",shared);
        Assert.Contains("OUTPUT INSERTED.id INTO @written",shared);
        var proof = save.IndexOf("json, release, copyBefore, agreementOwner,", StringComparison.Ordinal);
        var commit = save.IndexOf("CommitPreservingArchive(tx);", StringComparison.Ordinal);
        Assert.True(admission >= 0 && lockedRead > admission && audit > lockedRead && proof > audit && commit > proof);
        Assert.Contains("copyBefore = new(current.Id, current.Revision, sourceJson);", save);
        Assert.Contains("current.AgreementId != copySource.AgreementId", save);

        var terminal = source[source.IndexOf("private static void VerifySavedLetterAfterImage(", StringComparison.Ordinal)..
            source.IndexOf("internal static bool HasExactLetterAfterImage(", StringComparison.Ordinal)];
        Assert.Contains("s.id=@source_id AND s.revision=@source_rev", terminal);
        Assert.Contains("DATALENGTH(s.payload_json)=DATALENGTH(@source_json)", terminal);
        Assert.Contains("CONVERT(varbinary(max),s.payload_json)=CONVERT(varbinary(max),@source_json)", terminal);
        Assert.Contains("""copyBefore is null ? "" : verifyCopySource""", terminal);
        Assert.Contains("""Add("@source_json", SqlDbType.NVarChar, -1).Value = copy.Json""", terminal);
        Assert.Contains("if (!HasExactLetterAfterImage(reader))", terminal);
    }

    [Fact]
    public void CreatedReleaseIsVerifiedByOwnIdInTheTerminalLetterBatch()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerLetters.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var start = source.IndexOf("private void SaveCore(", StringComparison.Ordinal);
        var binding = source.IndexOf("private static void BindLetterAfterImage(", StringComparison.Ordinal);
        var terminal = source.IndexOf("private static void VerifySavedLetterAfterImage(", StringComparison.Ordinal);
        var result = source.IndexOf("internal static bool HasExactLetterAfterImage(", StringComparison.Ordinal);
        Assert.True(start >= 0 && binding > start && terminal > binding && result > terminal);
        var save = source[start..binding];
        var sent = save.IndexOf("INSERT INTO dbo.gmc_letter_sending", StringComparison.Ordinal);
        var release = save.IndexOf("VerifySavedLetterAfterImage(conn, tx, document, day, rev, historyId, json, release, copyBefore, agreementOwner,",
            StringComparison.Ordinal);
        var commit = save.IndexOf("CommitPreservingArchive(tx);", StringComparison.Ordinal);
        Assert.True(sent >= 0 && release > sent && commit > release);
        Assert.DoesNotContain("INSERT INTO dbo.gmc_letter_releases", save);
        // Current validations prohibit the release and first sending write in the same save.
        Assert.Contains("existing?.Sent is not null && release is not null", save);
        Assert.Contains("existing is null || release is not null || !existing.Releases.Contains(document.Sent.Release)", save);

        var command = source[terminal..result];
        Assert.Contains("OUTPUT INSERTED.id INTO @written_release", command);
        Assert.Contains("(SELECT COUNT_BIG(*) FROM @written_release)=1", command);
        Assert.Contains("JOIN dbo.gmc_letter_releases AS r ON r.id=w.id", command);
        Assert.Contains("w.id>0 AND r.letter_id=@id AND r.combined=@combined", command);
        Assert.Contains("DATALENGTH(r.relative_path)=DATALENGTH(@path)", command);
        Assert.Contains("CONVERT(varbinary(max),r.relative_path)=CONVERT(varbinary(max),@path)", command);
        Assert.Contains("DATALENGTH(r.fingerprint)=DATALENGTH(@hash)", command);
        Assert.Contains("DATALENGTH(r.manifest_sha256)=DATALENGTH(@manifest)", command);
        Assert.Contains("CONVERT(varbinary(max),r.fingerprint)=CONVERT(varbinary(max),@hash)", command);
        Assert.Contains("CONVERT(varbinary(max),r.manifest_sha256)=CONVERT(varbinary(max),@manifest)", command);
        Assert.Contains("SqlDbType.NVarChar, 450", command);
        Assert.Contains("SqlDbType.Char, 64", command);
        Assert.Contains("SqlDbType.Bit", command);
        Assert.Contains("if (!HasExactLetterAfterImage(reader))", command);
        Assert.Single(command.Split("cmd.ExecuteReader()", StringSplitOptions.None).Skip(1));
        Assert.DoesNotContain("ExecuteNonQuery", command);
    }
}
