using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class LettersWindowLifecycleTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData(true, -1)]
    [InlineData(true, 1)]
    [InlineData(false, -1)]
    [InlineData(false, 1)]
    public void AttachmentMoveFindsNativeSelectedRowInSortedOrNativeDisplay(bool sorted, int offset)
    {
        var a = new LetterAttachment { Title = "A" };
        var b = new LetterAttachment { Title = "B" };
        var c = new LetterAttachment { Title = "C" };
        LetterAttachment[] native = [b, a, c];
        var display = sorted ? native.OrderBy(f => f.Title).ToArray() : native.ToArray();
        var selected = display[sorted ? 0 : 1];
        Assert.Same(a, selected);
        var move = LettersRules.FindAttachmentMove(native, selected, offset);
        Assert.Equal((1, 1 + offset), move!.Value);
        if (sorted) Assert.NotEqual(Array.IndexOf(display, selected), move.Value.From);
        var (from, to) = move.Value;
        var first = native[from];
        var neighbor = native[to];
        (native[from], native[to]) = (neighbor, first);
        Assert.Equal(offset < 0 ? new[] { a, b, c } : new[] { b, c, a }, native);
        Assert.Same(selected, native[to]);
        // Refused commit restores these same two source references, not the view ordinals.
        (native[from], native[to]) = (first, neighbor);
        Assert.Equal(new[] { b, a, c }, native);
        Assert.Same(selected, native[from]);
    }

    [Fact]
    public void AttachmentMoveRefusesStaleEqualIdAmbiguousAndOutOfBoundsTargets()
    {
        var a = new LetterAttachment { Title = "A" };
        var b = new LetterAttachment { Title = "B" };
        LetterAttachment[] native = [a, b];
        var stale = new LetterAttachment { Id = a.Id, Title = a.Title };
        Assert.Null(LettersRules.FindAttachmentMove(native, stale, 1));
        Assert.Null(LettersRules.FindAttachmentMove(native, null, 1));
        Assert.Null(LettersRules.FindAttachmentMove(native, a, -1));
        Assert.Null(LettersRules.FindAttachmentMove(native, b, 1));
        Assert.Null(LettersRules.FindAttachmentMove(native, a, 0));
        Assert.Null(LettersRules.FindAttachmentMove(native, a, 2));
        Assert.Null(LettersRules.FindAttachmentMove(new[] { a, a, b }, a, 1));
        Assert.Equal(new[] { a, b }, native);
    }

    [Fact]
    public void LegacyAttachmentMoveUsesExactSourcePairAndRestoresSelectionByReference()
    {
        var source = Source("LetterEditorWindow.xaml.cs");
        var move = source.IndexOf("private Task MoveAsync(int offset)", StringComparison.Ordinal);
        var legacy = source.IndexOf("var letter = _letter;", move, StringComparison.Ordinal);
        var end = source.IndexOf("private async void Releases_DoubleClick", legacy, StringComparison.Ordinal);
        Assert.True(move >= 0 && legacy > move && end > legacy);
        var body = source[legacy..end];
        Assert.Contains("var legacyFile = SelectedFile;", body);
        Assert.Contains("letter.Sent is not null || !LegacyAdmissionCurrent", body);
        Assert.Contains("LettersRules.FindAttachmentMove(letter.Files, legacyFile, offset)", body);
        Assert.Contains("(letter.Files[i], letter.Files[j]) = (adjacent, first);", body);
        Assert.Contains("var saved = await TrySaveAsync();", body);
        Assert.Contains("if (!saved) (letter.Files[i], letter.Files[j]) = (first, adjacent);", body);
        Assert.Contains("if (_closed || !ReferenceEquals(letter, _letter)) return;", body);
        Assert.Contains("FilesGrid.SelectedItem = first;", body);
        Assert.DoesNotContain("SelectedIndex", body);
    }

    [Theory]
    [InlineData("Object_Click", "using var cmd = new SqlCommand", "var obj =")]
    public void LetterPickersRequireLegacyAdmissionBeforeReadAndDraftApplication(
        string handler, string query, string apply)
    {
        var source = Source("LetterEditorWindow.xaml.cs");
        var start = source.IndexOf($"private async void {handler}(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("    });", source.IndexOf("catch (Exception ex)", start, StringComparison.Ordinal),
            StringComparison.Ordinal);
        var route = source[start..end];
        var open = route.IndexOf("SqlServerDatabase.Open(", StringComparison.Ordinal);
        var gate = route.IndexOf("SqlWriteClientAdmission.RequireLegacyWorkspace(conn);", StringComparison.Ordinal);
        var sql = route.IndexOf(query, StringComparison.Ordinal);
        Assert.True(open >= 0 && open < gate && gate < sql, "The same reopened connection must pass the server guard before reading the picker.");
        var firstOwner = route.IndexOf("if (!LegacyAdmissionCurrent) return;", sql, StringComparison.Ordinal);
        var modal = route.IndexOf("var choice = Select(", StringComparison.Ordinal);
        var secondOwner = route.IndexOf("|| !LegacyAdmissionCurrent", modal, StringComparison.Ordinal);
        Assert.True(sql < firstOwner && firstOwner < modal && modal < secondOwner &&
            secondOwner < route.IndexOf(apply, StringComparison.Ordinal));
    }

    [Fact]
    public void CompanyPickerReusesScopedOrLegacyReaderAndRechecksOwnerBeforeApplyingText()
    {
        var source=Source("LetterEditorWindow.xaml.cs");
        var start=source.IndexOf("private async void Company_Click(",StringComparison.Ordinal);
        var end=source.IndexOf("private async void Object_Click(",start,StringComparison.Ordinal);
        var route=source[start..end];
        Assert.Contains("EditorWriteAdmissionCurrent",route);
        Assert.Contains("ReferenceEquals(draft.Basis,basis)",route);
        Assert.Contains("?await SqlServerLetters.ReadScopedDraftCompaniesAsync",route);
        AssertBefore(route,"using var conn = SqlServerDatabase.Open","SqlWriteClientAdmission.RequireLegacyWorkspace(conn);",
            "SqlServerAgreements.Companies(conn,sortByName:true)");
        AssertBefore(route,"var values=draft is not null","if (!Current()) return;","var choice = Select(");
        AssertBefore(route,"var choice = Select(","if (choice is null || !Current()) return;","SenderBox.Text");
        Assert.DoesNotContain("new SqlCommand",route);
        var core=Source(Path.Combine("..","GmcSmeta.Core","Db","SqlServerLetters.Draft.cs"));
        AssertBefore(core,"ReadScopedDraftCompaniesAsync(","basis.SameImage(ReadDraftImage","SqlServerAgreements.Companies(conn,tx,ct,sortByName:true)");
    }

    [Fact]
    public void LetterSendingReadsNativeAfterImageAndOnlyPublishesAfterCommit()
    {
        var source = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLetters.cs"));
        var insert = source.IndexOf("INSERT INTO dbo.gmc_letter_sending", StringComparison.Ordinal);
        var verify = source.IndexOf("validatedObjectId, validatedContractId, existing?.Sent ?? document.Sent)", StringComparison.Ordinal);
        Assert.Contains("FROM dbo.gmc_letter_sending WHERE letter_id=@id;", source);
        Assert.Contains("sending is null ? \"\" : ReadNativeSending", source);
        Assert.Contains("!HasExactSendingAfterImage(reader, document.Id, sending) || !reader.NextResult()", source);
        var commit = source.IndexOf("CommitPreservingArchive(tx)", insert, StringComparison.Ordinal);
        Assert.True(insert >= 0 && insert < verify && verify < commit);

        var mark = source[source.IndexOf("public void MarkSent(", StringComparison.Ordinal)..];
        Assert.Contains("var pending = document.PrepareSave(appendRelease: false);", mark);
        Assert.DoesNotContain("try { Save(document);", mark);
        var save = mark.IndexOf("Save(pending);", StringComparison.Ordinal);
        Assert.True(save >= 0 && save < mark.IndexOf("document.Sent = pending.Sent;", StringComparison.Ordinal));
    }

    [Fact]
    public void LetterMutationsRecheckLegacyAdmissionInsideBothWriteTransactions()
    {
        var save = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLetters.cs"));
        var restore = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLettersBackup.cs"));
        AssertBefore(save, "private void SaveCore", "RequireLegacyWriteAdmission(conn, tx);", "GMC.Letters.Number.");
        AssertBefore(restore, "public static void Restore", "SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, tx);", "TABLOCKX");
        Assert.Contains("SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, tx);", save);
        Assert.DoesNotContain("internal static void RequireLegacyWriteAdmission", save);
    }

    [Fact]
    public void ArchiveRestoreCoreDoesNotOwnAdmissionOrCommit()
    {
        var source = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLettersBackup.cs"));
        var wrapper = source[source.IndexOf("public static void Restore(", StringComparison.Ordinal)..
            source.IndexOf("internal static void ValidateRestoreInputs(", StringComparison.Ordinal)];
        AssertBefore(wrapper, "public static void Restore(", "ValidateRestoreInputs(letters, releases);", "SqlServerDatabase.Open(connectionString)");
        AssertBefore(wrapper, "public static void Restore(", "BeginTransaction(IsolationLevel.Serializable)", "RequireLegacyWriteAdmission(conn, tx);");
        AssertBefore(wrapper, "public static void Restore(", "RequireLegacyWriteAdmission(conn, tx);", "RestoreCore(conn, tx, letters, history, releases);");
        AssertBefore(wrapper, "public static void Restore(", "RestoreCore(conn, tx, letters, history, releases);", "CommitPreservingArchive(tx);");

        var core = source[source.IndexOf("internal static void RestoreCore(", StringComparison.Ordinal)..];
        AssertBefore(core, "internal static void RestoreCore(", "TABLOCKX,HOLDLOCK", "INSERT dbo.gmc_letters");
        Assert.Contains("INSERT dbo.gmc_letter_files", core);
        Assert.Contains("INSERT dbo.gmc_letter_sending", core);
        Assert.Contains("INSERT dbo.gmc_letter_history", core);
        Assert.Contains("INSERT dbo.gmc_letter_releases", core);
        Assert.DoesNotContain("BeginTransaction", core);
        Assert.DoesNotContain("SqlServerDatabase.Open", core);
        Assert.DoesNotContain("RequireLegacyWriteAdmission", core);
        Assert.DoesNotContain("CommitPreservingArchive", core);
        Assert.DoesNotContain("tx.Commit(", core);
    }

    [Theory]
    [InlineData("pre-commit", false)]
    [InlineData("commit", true)]
    [InlineData("transaction-dispose", true)]
    [InlineData("connection-dispose", true)]
    [InlineData("already-classified", true)]
    [InlineData("success", false)]
    public void LetterWritesKeepTheSameFilesWhenCommitOrCleanupIsUncertain(string point, bool uncertain)
    {
        var failure = new IOException(point);
        var classified = new LetterCommitUncertainException("existing commit classification", failure);
        var order = new List<string>();
        var attempts = 0;
        Action<Action> write = markCommitStarted =>
        {
            attempts++;
            using var connection = new RestoreResource(() =>
            {
                order.Add("connection");
                if (point == "connection-dispose") throw failure;
            });
            using var transaction = new RestoreResource(() =>
            {
                order.Add("transaction");
                if (point == "transaction-dispose") throw failure;
            });
            if (point == "pre-commit") throw failure;
            markCommitStarted();
            order.Add("commit");
            if (point == "commit") throw failure;
            if (point == "already-classified") throw classified;
        };
        Action<Action<Action>>[] boundaries = [SqlServerLettersBackup.RunRestoreWithCommitBoundary,
            operation => SqlServerLetters.RunWithCommitBoundary(operation, "save outcome uncertain")];
        foreach (var run in boundaries)
        {
            order.Clear();
            attempts = 0;
            var error = Record.Exception(() => run(write));
            Assert.Equal(1, attempts);
            Assert.Equal(point == "pre-commit" ? ["transaction", "connection"] :
                new[] { "commit", "transaction", "connection" }, order);
            if (point == "success") Assert.Null(error);
            else if (point == "already-classified") Assert.Same(classified, error);
            else if (uncertain) Assert.Same(failure, Assert.IsType<LetterCommitUncertainException>(error).InnerException);
            else Assert.Same(failure, error);
        }
    }

    private sealed class RestoreResource(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    [Fact]
    public void RestoreBoundaryIncludesProviderDisposalAndProtectsPublishedPath()
    {
        var sql = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLettersBackup.cs"));
        AssertBefore(sql, "public static void Restore(", "RunRestoreWithCommitBoundary(markCommitStarted =>", "using var conn");
        AssertBefore(sql, "public static void Restore(", "RestoreCore(conn, tx, letters, history, releases);", "markCommitStarted();");
        AssertBefore(sql, "public static void Restore(", "markCommitStarted();", "CommitPreservingArchive(tx);");

        var archive = Source("LettersArchive.cs");
        AssertBefore(archive, "public static LettersArchive RestoreBackup(", "Directory.Move(staging, destination);",
            "SqlServerLettersBackup.Restore(connectionString, docs, history, releases);");
        AssertBefore(archive, "public static LettersArchive RestoreBackup(", "catch (LetterCommitUncertainException ex)",
            "if (published && Directory.Exists(destination))");
        var unknown = archive.IndexOf("catch (LetterCommitUncertainException ex)",
            archive.IndexOf("public static LettersArchive RestoreBackup(", StringComparison.Ordinal), StringComparison.Ordinal);
        var unknownHandler = archive[unknown..archive.IndexOf("catch (Exception ex) when (restoredSql)", unknown, StringComparison.Ordinal)];
        Assert.Contains("throw new LetterCommitUncertainException", unknownHandler);
        Assert.DoesNotContain("DeleteProfileTree", unknownHandler);
    }

    [Fact]
    public void LetterSaveBoundaryProtectsPublishedAttachmentAndReleaseOnProviderCleanupFailure()
    {
        var sql = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLetters.cs"));
        AssertBefore(sql, "private void SaveCore(", "RunWithCommitBoundary(markCommitStarted =>",
            "SaveOnce(original, release, validateContext, useAgreementRecipient, preserveHistoricalContext, copySource, markCommitStarted,");
        AssertBefore(sql, "private void SaveOnce(", "using var conn = Open();", "using var tx = conn.BeginTransaction");
        AssertBefore(sql, "private void SaveOnce(", "VerifySavedLetterAfterImage(conn, tx, document,", "markCommitStarted();");
        AssertBefore(sql, "private void SaveOnce(", "markCommitStarted();", "CommitPreservingArchive(tx);");
        AssertBefore(sql, "private void SaveOnce(", "original.AcceptSaved(document);", "markCommitStarted();");

        var archive = Source("LettersArchive.cs");
        // Publication is now shared with the scoped append. Prove the move and
        // returned receipt inside that helper, not a later unrelated method.
        var publish = ArchiveSection(archive, "private static ArchivePublication PublishOriginal(", "public LetterAttachment AddFile(");
        AssertBefore(publish, "private static ArchivePublication PublishOriginal(", "File.Move(temporary,dest);", "return new(file,dest);");
        Assert.DoesNotContain("Sql.Save(", publish);
        var add = ArchiveSection(archive, "public LetterAttachment AddFile(", "internal sealed class ScopedPublishedAppend");
        AssertBefore(add, "public LetterAttachment AddFile(", "var publication=PublishOriginal(Root,letter,input,kind,false);", "var item=publication.File;");
        AssertBefore(add, "public LetterAttachment AddFile(", "var item=publication.File;", "letter.Files.Add(item);");
        AssertBefore(add, "public LetterAttachment AddFile(", "letter.Files.Add(item);", "try { Sql.Save(letter); }");
        // The inner uncertain catch must rethrow without removing membership.
        AssertBefore(add, "try { Sql.Save(letter);", "catch(LetterCommitUncertainException){throw;}", "catch {letter.Files.Remove(item);throw;}");
        AssertUnknownArchiveAttemptBeforeCleanup(add, "File.Delete(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(publication.Destination));");
        var build = ArchiveSection(archive, "public string Build(", "public string ReleasePath(");
        AssertBefore(build, "public string Build(", "Directory.Move(staging, destination);", "Sql.Save(letter, new LetterRelease(");
        AssertBefore(build, "public string Build(", "using (var ms = File.OpenRead(Path.Combine(destination,", "Sql.Save(letter, new LetterRelease(");
        AssertUnknownArchiveAttemptBeforeCleanup(build, "DeleteProfileTree(destination);");
    }

    [Fact]
    public void UnknownLetterSaveUsesItsExactHistoryAttemptWithoutUnlockingWrites()
    {
        var sql = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLetters.cs"));
        AssertBefore(sql, "private void SaveOnce(", "VerifySavedLetterAfterImage(conn, tx, document,", "retainAttempt(document.Id, historyId, rev, json);");
        AssertBefore(sql, "private void SaveOnce(", "retainAttempt(document.Id, historyId, rev, json);", "CommitPreservingArchive(tx);");
        Assert.Contains("SELECT revision,saved_utc,payload_json,id FROM dbo.gmc_letter_history", sql);
        var windows = Source("LetterEditorWindow.xaml.cs");
        Assert.Contains("_pendingSaveAttempt ??= ex.SaveAttempt;", windows);
        var start = windows.IndexOf("private async void History_Click", StringComparison.Ordinal);
        var end = windows.IndexOf("}, allowReadOnly: true);", start, StringComparison.Ordinal);
        var history = windows[start..end];
        AssertBefore(history, "var attempt", "RequireLegacyAdmission();", "ReadHistory(_letter.Id, attempt)");
        AssertBefore(history, "ReadHistory(_letter.Id, attempt)", "RequireLegacyAdmission();", "matchedAttempt=matched;");
        AssertBefore(history, "matchedAttempt=matched;", "if(!Current())return;", "var dialog");
        Assert.Contains("WITH (READCOMMITTEDLOCK)", sql);
        Assert.Contains("ReadHistory(id, null).Versions", sql);
        Assert.Contains("return (list, matched);", sql);
        var archive = Source("LettersArchive.cs");
        var attachment = ArchiveSection(archive, "public LetterAttachment AddFile(", "internal sealed class ScopedPublishedAppend");
        var release = ArchiveSection(archive, "public string Build(", "public string ReleasePath(");
        AssertUnknownArchiveAttemptBeforeCleanup(attachment, "File.Delete(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(publication.Destination));");
        AssertUnknownArchiveAttemptBeforeCleanup(release, "DeleteProfileTree(destination);");
        Assert.DoesNotContain("Sql.Save(", history);
        Assert.DoesNotContain("TrySaveAsync()", history);
        Assert.DoesNotContain("_commitUncertain = false", history);
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("another-archive", false)]
    [InlineData("another-guid", false)]
    [InlineData("another-history-id", false)]
    [InlineData("another-revision", false)]
    [InlineData("different-payload-case", false)]
    [InlineData("trailing-payload-space", false)]
    public void OnlyTheNativeOriginalAttemptConfirmsUnknownLetterSave(string variant, bool expected)
    {
        var owner = new object();
        var id = Guid.NewGuid();
        const long historyId = 4_294_967_296;
        const long revision = 17;
        const string payload = "{\"Text\":\"A 𐐷\"}";
        var attempt = new LetterSaveAttempt(owner, id, historyId, revision, payload);
        Assert.Equal(expected, attempt.IsExactHistory(
            variant == "another-archive" ? new object() : owner,
            variant == "another-guid" ? Guid.NewGuid() : id,
            variant == "another-history-id" ? historyId + 1 : historyId,
            variant == "another-revision" ? revision + 1 : revision,
            variant == "different-payload-case" ? payload.ToLowerInvariant() :
                variant == "trailing-payload-space" ? payload + " " : payload));
    }

    [Fact]
    public void LetterSavePublishesPreparedMetadataOnlyAfterCommit()
    {
        var original = new GmcSmeta.Core.Domain.LetterDocument { Number = "draft", Revision = 3 };
        var pending = original.PrepareSave(appendRelease: true);
        pending.Number = "allocated";
        pending.AgreementId = 12;
        pending.ContractLabel = "checked";
        pending.Recipient = "legal recipient";
        pending.Releases.Add("exports/confirmed");
        pending.Revision = 4;
        Assert.Equal("draft", original.Number);
        Assert.Null(original.AgreementId);
        Assert.Empty(original.Releases);
        Assert.Equal(3L, original.Revision);

        original.AcceptSaved(pending);
        Assert.Equal("allocated", original.Number);
        Assert.Equal(12L, original.AgreementId);
        Assert.Equal("checked", original.ContractLabel);
        Assert.Equal("legal recipient", original.Recipient);
        Assert.Equal("exports/confirmed", Assert.Single(original.Releases));
        Assert.Equal(4L, original.Revision);

        var source = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLetters.cs"));
        var save = source[source.IndexOf("private void SaveCore(", StringComparison.Ordinal)..
            source.IndexOf("private static long WriteLetterAndHistory(", StringComparison.Ordinal)];
        AssertBefore(save, "JsonSerializer.Serialize(existing, LettersRules.Json) == json && release is null", "tx.Commit();", "original.AcceptSaved(document);");
        AssertBefore(save, "var historyId=WriteLetterAndHistory(conn,tx,document,day,rev,json,existing?.Revision)",
            "VerifySavedLetterAfterImage(conn, tx, document, day, rev, historyId, json", "CommitPreservingArchive(tx);");
        AssertBefore(save, "VerifySavedLetterAfterImage(conn, tx, document, day, rev, historyId, json", "CommitPreservingArchive(tx);", "original.AcceptSaved(document);");
        var history = source[source.IndexOf("private static long WriteLetterAndHistory(", StringComparison.Ordinal)..
            source.IndexOf("private static void BindLetterAfterImage(", StringComparison.Ordinal)];
        AssertBefore(history, "using (var history", "OUTPUT INSERTED.id INTO @written", "return historyId;");
        var scoped = Source("LetterEditorWindow.ScopedDraft.cs");
        AssertBefore(scoped, "private async Task<bool> ResolveDraftAsync()", "SqlWriteReceipt.IsConfirmed(draft.Session,pending.Command.Intent,result)",
            "pending.Command.ReadConfirmedAsync(_connectionString,result,draft.Session,default)");
        AssertBefore(scoped, "pending.Command.ReadConfirmedAsync(_connectionString,result,draft.Session,default)", "if(!EditorWriteAdmissionCurrent)", "_letter=confirmed.Basis.Document();");
    }

    private static string ArchiveSection(string archive, string start, string end)
    {
        var first = archive.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0, $"Missing archive section {start}.");
        var last = archive.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        Assert.True(last > first, $"Missing archive section end {end}.");
        return archive[first..last];
    }

    private static void AssertUnknownArchiveAttemptBeforeCleanup(string route, string cleanup)
    {
        // The unknown handler may only wrap/rethrow with the very same attempt;
        // the adjacent generic failure handler owns cleanup instead. Whitespace
        // in either initializer is not a change to the recovery contract.
        var uncertain = System.Text.RegularExpressions.Regex.Match(route,
            @"catch\s*\(\s*LetterCommitUncertainException\s+ex\s*\)\s*\{\s*throw\s+new\s+LetterCommitUncertainException\([^;]*,\s*ex\s*\)\s*\{\s*SaveAttempt\s*=\s*ex\.SaveAttempt\s*\}\s*;\s*\}\s*catch\s*\{");
        Assert.True(uncertain.Success, "Unknown archive result must preserve the exact attempt and not clean up published files.");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(route, @"SaveAttempt\s*=\s*ex\.SaveAttempt").Cast<System.Text.RegularExpressions.Match>());
        var cleanupAt = route.IndexOf(cleanup, uncertain.Index + uncertain.Length, StringComparison.Ordinal);
        Assert.True(cleanupAt >= uncertain.Index + uncertain.Length, "Only the adjacent generic failure handler may clean up the publication.");
    }

    private static void AssertBefore(string source, string anchor, string first, string second)
    {
        var start = source.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var a = source.IndexOf(first, start, StringComparison.Ordinal);
        var b = source.IndexOf(second, start, StringComparison.Ordinal);
        Assert.True(a > start && b > a, $"Expected {first} before {second} in {anchor}.");
    }

    [Fact]
    public void AdvisoryNumberPreviewNeverReservesWriterYearLock()
    {
        var source = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLetters.cs"));
        var preview = source.IndexOf("public string SuggestNumber", StringComparison.Ordinal);
        Assert.True(preview >= 0);
        var create = source.IndexOf("public LetterDocument Create", preview, StringComparison.Ordinal);
        Assert.True(create > preview);
        var advisory = source[preview..create];
        Assert.Contains("Allocate(conn, null", advisory);
        Assert.DoesNotContain("BeginTransaction", advisory);
        Assert.DoesNotContain("Lock(conn", advisory);
        var writer = source.IndexOf("private void SaveCore", StringComparison.Ordinal);
        Assert.True(writer > create);
        var write = source[writer..];
        Assert.Contains("BeginTransaction(IsolationLevel.Serializable)", write);
        Assert.Contains("Lock(conn, tx, \"GMC.Letters.Number.\"", write);
        Assert.Contains("document.Number = Allocate(conn, tx, day, document.Id)", write);
    }

    [Fact]
    public void ListRequestsAreDebouncedAndSingleFlight()
    {
        var code = Source("LettersWindow.xaml.cs");
        Assert.Contains("Loaded += InitializeAsync;", code);
        Assert.Contains("await Task.Run(() => new LettersArchive", code);
        Assert.Contains("if (_closed || _busy || _reading || _archive is null || !LegacyAdmissionCurrent) return;", code);
        Assert.Contains("while (_refreshRequested && !_closed && !_busy && LegacyAdmissionCurrent)", code);
        Assert.Contains("generation != _generation || !ReferenceEquals(archive, _archive)", code);
        AssertBefore(code, "private async void InitializeAsync", "await Task.Run(() => new LettersArchive", "_archive = archive;");
        AssertBefore(code, "private async Task RefreshAsync", "if (!LegacyAdmissionCurrent) continue;", "LetterList.ItemsSource = letters;");
        Assert.Contains("await Task.Run(() => archive.Sql.ListAsync(query, status, token, Belongs), token)", code);
        Assert.Contains("_listReadCancellation?.Cancel();", code);
        Assert.Contains("token.IsCancellationRequested || generation != _generation", code);
        Assert.Contains("_listReadCancellation = null;", code);
        Assert.Contains("_searchTimer.Stop();", code);
        Assert.Contains("GridSearchDebounce.Create(ApplyLetterSearch, () => !_closed, delayMs: 200)", code);
        Assert.Contains("_searchTimer.Restart();", code);
    }

    [Fact]
    public void ActionsCaptureArchiveAndKeepCloseBlockedUntilOutcome()
    {
        var code = Source("LettersWindow.xaml.cs");
        Assert.Contains("if (_closed || _busy || !_ready || _archive is not { } archive) return;", code);
        Assert.Contains("if (_busy) e.Cancel = true;", code);
        Assert.Contains("await Task.Run(() => archive.Sql.Save(doc", code);
        Assert.Contains("await Task.Run(() => archive.Sql.Get(selected.Id))", code);
        Assert.Contains("ItemsControl.ContainerFromElement(LetterList, source) is DataGridRow row", code);
        Assert.Contains("ReferenceEquals(row.Item, Selected())", code);
        Assert.Contains("current.Revision != chosen.Revision || !LetterContext.CanAttach(current)", code);
        Assert.Contains("archive.Sql.Save(current, validateContext: true)", code);
        Assert.Contains("await Task.Run(() => archive.Backup(path))", code);
        Assert.Contains("await Task.Run(() => LettersArchive.RestoreBackup", code);
        Assert.Contains("MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString)", code);
        AssertBefore(code, "private async void InitializeAsync", "RequireLegacyAdmission();", "await Task.Run(() => new LettersArchive");
        AssertBefore(code, "private async void New_Click", "RequireLegacyAdmission();", "await Task.Run(() => archive.Sql.Save(doc");
        AssertBefore(code, "private async void Copy_Click", "RequireLegacyAdmission();", "await Task.Run(() => archive.Sql.Create");
        AssertBefore(code, "private async void AttachExisting_Click", "picker.ShowDialog()", "RequireLegacyAdmission();");
        AssertBefore(code, "private async void Root_Click", "RequireLegacyAdmission();", "await Task.Run(() => new LettersArchive");
        AssertBefore(code, "private async void Restore_Click", "RequireLegacyAdmission();", "await Task.Run(() => LettersArchive.RestoreBackup");
        Assert.Contains("ProtectOwnerCloseWhile(this, () => _busy)", code);
    }

    [Fact]
    public void BackupPublishesOnlyCompleteZipAndKeepsRootGuard()
    {
        var code = Source("LettersArchive.cs");
        var start = code.IndexOf("public void Backup(", StringComparison.Ordinal);
        var end = code.IndexOf("public static void ValidateRestoreZip", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var backup = code[start..end];
        Assert.Contains("zipPath.StartsWith(Root.TrimEnd", backup);
        Assert.Contains("ExportFilePublication.Write(zipPath, stream => WriteBackup(stream));", backup);
        Assert.Contains("new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)", backup);
        Assert.Contains("AddJson(zip, \"history.json\", snapshot.History);", backup);
        Assert.Contains("AddJson(zip, \"releases.json\", snapshot.Releases);", backup);
        Assert.Contains("WriteCommittedFiles(zip, snapshot, Resolve);", backup);
        Assert.Contains("CollectOriginals(snapshot.Letters, snapshot.History)", backup);
        Assert.Contains("SHA256.HashData(manifest)", backup);
        Assert.Contains("digest.AppendData(buffer, 0, count)", backup);
        Assert.Contains("receipt.ManifestSha256", backup);
        Assert.DoesNotContain("EnumerateProfileFiles", backup);
        AssertBefore(code, "public static LettersArchive RestoreBackup", "receiptSet.SetEquals", "Directory.Move(staging, destination)");
        AssertBefore(code, "public static LettersArchive RestoreBackup", "CollectOriginals(docs", "SqlServerLettersBackup.Restore(");
        Assert.Contains("var letters = snapshot.Letters;", backup);
        AssertBefore(backup, "private void WriteBackup", "SqlServerLettersBackup.Capture(_connectionString)", "new ZipArchive(");
        Assert.DoesNotContain("Sql.List()", backup);
        Assert.DoesNotContain("SqlServerLettersBackup.ExportHistory", backup);
        Assert.DoesNotContain("ZipFile.Open(zipPath", backup);

        var sql = Source(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerLettersBackup.cs"));
        AssertBefore(sql, "public static ArchiveSnapshot Capture", "SqlWriteClientAdmission.RequireLegacyWorkspace(conn)", "conn.BeginTransaction(");
        Assert.Contains("state == 1 ? IsolationLevel.Snapshot : IsolationLevel.Serializable", sql);
        AssertBefore(sql, "public static ArchiveSnapshot Capture", "SqlServerLetters.ListSql + \"; \" + HistorySql", "r.NextResult()");
        AssertBefore(sql, "public static ArchiveSnapshot Capture", "history = ReadHistory(r);", "tx.Commit();");
        AssertBefore(sql, "public static ArchiveSnapshot Capture", "history = ReadHistory(r);", "releases.Add(new ReleaseRecord(");
        AssertBefore(sql, "public static ArchiveSnapshot Capture", "releases.Add(new ReleaseRecord(", "tx.Commit();");
        AssertBefore(sql, "public static ArchiveSnapshot Capture", "tx.Commit();", "return new ArchiveSnapshot(letters, history, releases);");
    }

    [Fact]
    public void EditorUsesExclusiveWorkerAndStaForDocumentRendering()
    {
        var code = Source("LetterEditorWindow.xaml.cs");
        Assert.Contains("await Task.Run(() => _archive.Sql.Save(_letter))", code);
        Assert.Contains("await RunStaAsync(() => _archive.Build(_letter, combine))", code);
        Assert.Contains("thread.SetApartmentState(ApartmentState.STA)", code);
        Assert.Contains("FilesGrid.ItemsSource = _letter.Files.ToArray();", code);
        Assert.Contains("if (_busy) { e.Cancel = true; return; }", code);
        Assert.Contains("Dispatcher.BeginInvoke(new Action(Close))", code);
        Assert.Contains("request != _numberRequest", code);
        Assert.Contains("await Task.Run(() => _archive.Sql.ReadHistory(_letter.Id, attempt))", code);
        Assert.Contains("MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString)", code);
        AssertBefore(code, "private async Task<bool> TrySaveAsync", "RequireLegacyAdmission();", "await Task.Run(() => _archive.Sql.Save(_letter))");
        AssertBefore(code, "private async void FileAdd_Click", "RequireLegacyAdmission();", "await RunStaAsync(() => _archive.AddFile");
        AssertBefore(code, "private async void Preview_Click", "RequireLegacyAdmission();", "await RunStaAsync(() => _archive.Preview");
        AssertBefore(code, "private async Task<string?> BuildAsync", "RequireLegacyAdmission();", "await RunStaAsync(() => _archive.Build");
        AssertBefore(code, "private async void Sent_Click", "dialog.ShowDialog()", "RequireLegacyAdmission();");
        AssertBefore(code, "private async void Sent_Click", "RequireLegacyAdmission();", "await Task.Run(() => _archive.Sql.MarkSent");
        Assert.Contains("if (_commitUncertain || _revisionConflict || !EditorWriteAdmissionCurrent)", code);
        Assert.Contains("if (!allowReadOnly && (_commitUncertain || _revisionConflict || !EditorWriteAdmissionCurrent))", code);
        Assert.Contains("private bool LegacyAdmissionCurrent => !SnapshotOnly && !_closed && MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString);", code);
        AssertBefore(code, "private async Task<bool> TrySaveAsync", "if(_scopedDraft is not null)return await TrySaveScopedDraftAsync();", "RequireLegacyAdmission();");
        var scoped = Source("LetterEditorWindow.ScopedDraft.cs");
        Assert.Contains("private bool EditorWriteAdmissionCurrent=>_scopedDraft is {} draft?", scoped);
        Assert.Contains("!_closed && draft.Owner() && SqlRuntimeAdmission.GuidReaderReady:LegacyAdmissionCurrent;", scoped);
        Assert.Contains("if(!EditorWriteAdmissionCurrent || _revisionConflict)return false;", scoped);
        AssertBefore(scoped, "private async Task<bool> TrySaveScopedDraftAsync(Action<LetterDocument>? fileEdit=null)",
            "if(draft.Pending is not null)return fileEdit is null && await ResolveDraftAsync();", "var proposed=DraftInput(fileEdit);");
        AssertBefore(scoped, "private async Task<bool> TrySaveScopedDraftAsync(Action<LetterDocument>? fileEdit=null)",
            "if(draft.Pending is not null)return fileEdit is null && await ResolveDraftAsync();", "SqlServerLetters.DraftCommand.Create(");
        Assert.Contains("ProtectOwnerCloseWhile(this, () => _busy)", code);
    }

    [Fact]
    public void ListReaderObservesCancellationAndSharesLegacySearchPolicy()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerLetters.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerLetters.cs"));
        Assert.Contains("await OpenReadAsync(token).ConfigureAwait(false)", code);
        Assert.Contains("SqlServerDatabase.OpenAsync(_connectionString, token)", code);
        Assert.Contains("RequirePilotConnection(await SqlServerDatabase.OpenAsync", code);
        Assert.Contains("await cmd.ExecuteReaderAsync(token)", code);
        Assert.Contains("await reader.ReadAsync(token)", code);
        Assert.Contains("token.ThrowIfCancellationRequested();", code);
        Assert.Contains("if (MatchesList(item, query, status)) list.Add(item);", code);
        Assert.Contains("MatchesList(item, query, status) && (belongs is null || belongs(item))", code);
        Assert.Contains("StringComparison.CurrentCultureIgnoreCase", code);
        Assert.Contains("ORDER BY updated_utc DESC,id DESC", code);
        var ensure = code[code.IndexOf("public void EnsureSchema()", StringComparison.Ordinal)..
            code.IndexOf("private const string Schema =", StringComparison.Ordinal)];
        var fastPath = ensure.IndexOf("SqlInteger.RequireInt64(ready.ExecuteScalar()) == 1) return;", StringComparison.Ordinal);
        var transaction = ensure.IndexOf("conn.BeginTransaction()", StringComparison.Ordinal);
        var protocolLock = ensure.IndexOf("SqlWriteScopeKey.ForProtocol().Resource", StringComparison.Ordinal);
        var schemaLock = ensure.IndexOf("GMC.Letters.Schema", StringComparison.Ordinal);
        var recheck = ensure.IndexOf("SchemaReadyPredicate", schemaLock, StringComparison.Ordinal);
        var visibility = ensure.IndexOf("SqlWriteProtocolAdmission.MetadataVisiblePredicate", StringComparison.Ordinal);
        var protocol = ensure.IndexOf("SqlWriteClientAdmission.ProtocolFootprintPresentPredicate", StringComparison.Ordinal);
        var ddl = ensure.IndexOf(" + Schema, conn, tx)", StringComparison.Ordinal);
        Assert.True(fastPath >= 0 && fastPath < transaction && transaction < protocolLock && protocolLock < schemaLock &&
            schemaLock < recheck && recheck < visibility && visibility < protocol && protocol < ddl);
        Assert.Contains("THROW 51006,'Letter schema requires explicit migration',1;", ensure);
    }

    [Fact]
    public void NewLetterPrefillsRecipientButExistingAttachmentDoesNot()
    {
        var window = Source("LettersWindow.xaml.cs");
        Assert.Contains("useAgreementRecipient: _contractContext is not null", window);
        Assert.Contains("archive.Sql.Save(current, validateContext: true)", window);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerLetters.AgreementContext.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var folder = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var save = File.ReadAllText(Path.Combine(folder, "SqlServerLetters.cs"));
        Assert.Contains("useAgreementRecipient && (!validateContext || existing is not null || release is not null)", save);
        Assert.Contains("ApplyAgreementContext(conn, tx, document, objectId, useAgreementRecipient);", save);
        var context = File.ReadAllText(Path.Combine(folder, "SqlServerLetters.AgreementContext.cs"));
        Assert.Contains("!SqlServerAgreements.Enabled(conn, tx)", context);
        Assert.Contains("a.id=c.agreement_id AND a.object_id=c.object_id", context);
        Assert.Contains("a.archived=0", context);
        Assert.Contains("c.id=@contract AND c.object_id=@object", context);
        Assert.Contains("WITH(HOLDLOCK)", context);
    }
    [Fact]
    public void SendingMetadataDialogValidatesVisibleDraftBeforePublishingAcceptedSnapshot()
    {
        var code=Source("LetterEditorWindow.xaml.cs");
        var start=code.IndexOf("internal static (Window Dialog, Func<SendingMetadata?> Accepted) CreateSendingDialog(",StringComparison.Ordinal);
        var end=code.IndexOf("private async void History_Click",start,StringComparison.Ordinal);
        var helper=code[start..end];
        var date=helper.IndexOf("LettersRules.ParseDate(sentDate)",StringComparison.Ordinal);
        var required=helper.IndexOf("string.IsNullOrWhiteSpace(sentChannel) || string.IsNullOrWhiteSpace(sentDestination)",StringComparison.Ordinal);
        var result=helper.IndexOf("accepted = new SendingMetadata(sentDate, sentChannel, sentDestination)",StringComparison.Ordinal);
        var close=helper.IndexOf("dialog.DialogResult = true;",StringComparison.Ordinal);
        Assert.True(date>=0&&date<required&&required<result&&result<close);
        Assert.Contains("var sentDate = date.Text.Trim();",helper);
        Assert.Contains("var sentDestination = destination.Text.Trim();",helper);
        Assert.Contains("return;",helper[required..result]);
        Assert.Contains("ModalFormKeyboard.Configure(dialog, date, cancel, date, channel, destination, confirm, cancel)",helper);
        var sent=code[code.IndexOf("private async void Sent_Click",StringComparison.Ordinal)..start];
        Assert.Contains("var release = await BuildAsync();",sent);
        Assert.Contains("if (dialog.ShowDialog() != true || accepted() is not { } sending) return;",sent);
        Assert.Contains("var sentDate = sending.Date;",sent);
        Assert.Contains("var sentChannel = sending.Channel;",sent);
        Assert.Contains("var sentDestination = sending.Destination;",sent);
        AssertBefore(code,"private async void Sent_Click","dialog.ShowDialog()","RequireLegacyAdmission();");
        AssertBefore(code,"private async void Sent_Click","RequireLegacyAdmission();","await Task.Run(() => _archive.Sql.MarkSent");
    }

}
