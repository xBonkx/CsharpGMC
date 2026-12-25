namespace GmcSmeta.Core.Tests;

public sealed class AuxiliaryWriteReceiptGuardTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
    }

    [Fact]
    public void PtoReleaseRequiresExactSavedRevisionAndObject()
    {
        var source = Source("SqlServerPto.cs");
        var release = source[source.IndexOf("public void RegisterRelease(", StringComparison.Ordinal)..source.IndexOf("public IReadOnlyList<PtoReleaseRecord> Releases(", StringComparison.Ordinal)];
        Assert.Contains("long expectedRevision)", release);
        Assert.Contains("if(expectedRevision<=0)", release);
        Assert.Contains("CheckObject(conn,tx,release.ObjectId)", release);
        Assert.Contains("id=@pid AND object_id=@obj AND revision=@rev", release);
        Assert.DoesNotContain("@rev IS NULL", release);
    }

    [Fact]
    public void LetterSendingChecksReceiptWithinSaveTransactionBeforeWrite()
    {
        var source = Source("SqlServerLetters.cs");
        var save = source[source.IndexOf("public void Save(LetterDocument", StringComparison.Ordinal)..source.IndexOf("public void MarkSent(", StringComparison.Ordinal)];
        var transaction = save.IndexOf("BeginTransaction(IsolationLevel.Serializable)", StringComparison.Ordinal);
        var receipt = save.IndexOf("dbo.gmc_letter_releases WITH (UPDLOCK,HOLDLOCK)", StringComparison.Ordinal);
        var fingerprint = save.IndexOf("fingerprint.TrimEnd() != LettersRules.Fingerprint(document)", StringComparison.Ordinal);
        var insert = save.IndexOf("INSERT INTO dbo.gmc_letters", StringComparison.Ordinal);
        Assert.True(transaction >= 0 && transaction < receipt && receipt < fingerprint && fingerprint < insert);
        Assert.Contains("!existing.Releases.Contains(document.Sent.Release)", save);
    }

    [Fact]
    public void LetterSaveVerifiesFinalLetterAndExactNewHistoryBeforePublishing()
    {
        var source = Source("SqlServerLetters.cs");
        var save = source[source.IndexOf("private void SaveCore(", StringComparison.Ordinal)..
            source.IndexOf("internal static bool HasExactSendingAfterImage(", StringComparison.Ordinal)];
        var legacy = save.IndexOf("SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, tx)", StringComparison.Ordinal);
        var witness = save.IndexOf("WriteLetterAndHistory(conn,tx,document,day,rev,json,existing?.Revision)", StringComparison.Ordinal);
        var shared=source[source.IndexOf("private static long WriteLetterAndHistory(",StringComparison.Ordinal)..
            source.IndexOf("private static void BindLetterAfterImage(",StringComparison.Ordinal)];
        Assert.Contains("OUTPUT INSERTED.id INTO @written",shared);
        Assert.Contains("INSERT INTO dbo.gmc_letter_history",shared);
        Assert.Contains("WHERE id=@id AND revision=@previous",shared);
        var sending = save.IndexOf("INSERT INTO dbo.gmc_letter_sending", StringComparison.Ordinal);
        var verification = save.IndexOf("VerifySavedLetterAfterImage(conn, tx, document, day, rev, historyId, json, release, copyBefore, agreementOwner,", StringComparison.Ordinal);
        var commit = save.IndexOf("CommitPreservingArchive(tx);", StringComparison.Ordinal);
        var accept = save.IndexOf("original.AcceptSaved(document);", commit, StringComparison.Ordinal);
        Assert.True(legacy >= 0 && witness > legacy && sending > witness && verification > sending &&
            commit > verification && accept > commit);
        var check = save[save.IndexOf("private static void VerifySavedLetterAfterImage(", StringComparison.Ordinal)..];
        Assert.Contains("FROM dbo.gmc_letters WHERE id=@id AND revision=@rev AND letter_date=@date", check);
        Assert.Contains("FROM dbo.gmc_letter_history WHERE id=@history AND letter_id=@id AND revision=@rev", check);
        Assert.Contains("DATALENGTH(payload_json)=DATALENGTH(@json)", check);
        Assert.Contains("CONVERT(varbinary(max),payload_json)=CONVERT(varbinary(max),@json)", check);
        Assert.DoesNotContain("BeginTransaction", check);
        Assert.DoesNotContain("Commit(", check);
    }

    [Fact]
    public void PassportExportChecksExistingObjectBeforeReceipt()
    {
        var source = Source("SqlServerPassports.cs");
        var export = source[source.IndexOf("public void RegisterExport(", StringComparison.Ordinal)..source.IndexOf("public bool HasAnyExports(", StringComparison.Ordinal)];
        var guard = export.IndexOf("CheckObject(conn, tx, objectId)", StringComparison.Ordinal);
        var receipt = export.IndexOf("INSERT dbo.gmc_passport_exports", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < receipt);
        Assert.Contains("id=@id AND object_id=@obj AND revision=@rev", export);
    }
}
