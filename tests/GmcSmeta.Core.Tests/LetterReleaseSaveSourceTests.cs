namespace GmcSmeta.Core.Tests;

public sealed class LetterReleaseSaveSourceTests
{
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
        var sent = save.IndexOf("VerifySendingAfterImage(conn, tx", StringComparison.Ordinal);
        var release = save.IndexOf("VerifySavedLetterAfterImage(conn, tx, document, day, rev, historyId, json, release);",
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
