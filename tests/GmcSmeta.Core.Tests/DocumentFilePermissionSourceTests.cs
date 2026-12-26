namespace GmcSmeta.Core.Tests;

public sealed class DocumentFilePermissionSourceTests
{
    private static string Read(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void ArchivedAttachmentsRemainReadableButRejectWritesAndPreCopy()
    {
        var sql = Read("GmcSmeta.Core", "Db/SqlServerAttachments.cs");
        Assert.Contains("Archived = context.Archived", sql);
        Assert.Contains("if (context.Archived)", sql);
        Assert.Contains("var revision = SqlServerDatabase.LockRevision(conn, tx)", sql);
        Assert.Equal(3, sql.Split("Check(conn, tx, contractId, expectedRevision)").Length - 1);
        var app = Read("GmcSmeta.App", "AttachmentWindow.cs");
        // Legacy and scoped mutation commands now share the same archive/owner gate.
        Assert.Contains("private bool MutationOwnerCurrent => !_pinnedReadOnly && ReadOwnerCurrent && !_archived;", app);
        Assert.Contains("private bool CanWrite => MutationOwnerCurrent && (_scopedNonce is null ? CanWriteLegacy", app);
        var legacyWrite = app[app.IndexOf("private bool CanWriteLegacy", StringComparison.Ordinal)..
            app.IndexOf("private bool MutationOwnerCurrent", StringComparison.Ordinal)];
        Assert.Contains("LegacyAdmissionCurrent && !_loading && !string.IsNullOrWhiteSpace(_revision)", legacyWrite);
        Assert.Contains("SqlSchemaCompatibility.IsWritablePilot(new SqlConnectionStringBuilder(_connectionString).InitialCatalog,", legacyWrite);
        Assert.Contains("_archived = snapshot.Archived", app);
        Assert.Contains("confirmed.Archived || confirmed.Revision != revision", app);
        Assert.True(app.IndexOf("confirmed.Archived", StringComparison.Ordinal) <
            app.IndexOf("EnsureProfileDirectory(folder)", StringComparison.Ordinal));
        var register = sql.Substring(sql.IndexOf("private static string RegisterCore", StringComparison.Ordinal));
        Assert.Contains("catch (Exception error) when (commitStarted)", sql);
        Assert.Contains("throw new RegistrationUnconfirmedException(files, error);", sql);
        Assert.Contains("commitStarted = true;\n        tx.Commit();", register.Replace("\r\n", "\n"));
        Assert.Contains("FileMode.CreateNew", app);
        Assert.Contains("output.Flush(flushToDisk: true)", app);
        Assert.Contains("ownedPaths.Add(temp);", app);
        Assert.Contains("ownedPaths.Remove(temp);", app);
        Assert.Contains("ownedPaths.Add(dst);", app);
        Assert.Contains("retainCopies = error is SqlServerAttachments.RegistrationUnconfirmedException or AttachmentFencedCopiesRetainedException", app);
        Assert.Contains("AttachmentFileRecovery.FinishCopies(publishedGuards, ownedPaths, retainCopies, failure,", app);
        var recovery = Read("GmcSmeta.Core", "Db/AttachmentFileRecovery.cs");
        Assert.Contains("if (!retainCopies)", recovery);
        Assert.Contains("foreach (var path in ownedPaths)", recovery);
        Assert.Contains("try { delete(path); }", recovery);
        Assert.DoesNotContain("if (File.Exists(temp)) File.Delete", app);
    }

    [Fact]
    public void DocumentLinkChecksOriginalTargetBeforeAndAfterSaveDialog()
    {
        var code = Read("GmcSmeta.App", "MainWindow.DocumentLinks.cs");
        Assert.Contains("ReferenceEquals(conn, _serverConn) && mode == CurrentMode", code);
        Assert.Contains("DocumentMatchesServer(doc, revision)", code);
        Assert.Equal(2, code.Split("if (!CurrentTarget())").Length - 1);
        Assert.Contains("GmcsDocumentLink.Serialize(doc, obj.Name", code);
        var scoped = code[code.IndexOf("private async void CreateOwnedGmcsLink", StringComparison.Ordinal)..
            code.IndexOf("private string? ChooseDocumentLinkPath", StringComparison.Ordinal)];
        Assert.Contains("if (ScopedShellNonce is not null)", code);
        Assert.Contains("CaptureDocumentFileRoute(connection)", code);
        Assert.True(code.IndexOf("CreateOwnedGmcsLink(doc, scopedObject, route)", StringComparison.Ordinal) <
            code.IndexOf("SqlServerDatabase.Revision(conn)", StringComparison.Ordinal));
        Assert.Contains("DocumentFileRouteCurrent(route)", scoped);
        Assert.Contains("Workspace.ReadOwnedDocumentLinkMetadataAsync", scoped);
        Assert.Contains("DocumentMetadata(actual)", scoped);
        Assert.Contains("cursor = snapshot.Cursor", scoped);
        Assert.Contains("if (liveCursor.IsCompletedContinuationOf(cursor)) cursor = liveCursor;", scoped);
        Assert.Contains("else if (!cursor.IsCompletedContinuationOf(liveCursor)) return false;", scoped);
        Assert.Contains("!snapshot.Cursor.IsCompletedContinuationOf(cursor)", scoped);
        Assert.Contains("!snapshot.Cursor.IsCompletedContinuationOf(ScopedShellCursor)", scoped);
        Assert.DoesNotContain("ScopedCursor?.ProtocolEpoch", scoped);
        Assert.True(scoped.IndexOf("cursor = liveCursor", StringComparison.Ordinal) <
            scoped.IndexOf("Workspace.ReadOwnedDocumentLinkMetadataAsync", StringComparison.Ordinal));
        Assert.True(scoped.IndexOf("!snapshot.Cursor.IsCompletedContinuationOf(ScopedShellCursor)", StringComparison.Ordinal) <
            scoped.IndexOf("cursor = snapshot.Cursor", StringComparison.Ordinal));
        Assert.Equal(2, scoped.Split("if (!await ReadMatchesAsync())").Length - 1);
        Assert.DoesNotContain("SqlServerDatabase.Revision", scoped);
        var workspace = Read("GmcSmeta.Core", "Domain/Workspace.cs");
        var projection = workspace[workspace.IndexOf("ReadOwnedDocumentLinkMetadataAsync", StringComparison.Ordinal)..
            workspace.IndexOf("private static void AddObjectParameter", StringComparison.Ordinal)];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", projection);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", projection);
        Assert.Contains("ReadNavigationMetadata(conn, objectId, null, ct, tx, contractId, fullId)", projection);
        Assert.Contains("id == contractId ? document : documents.SingleOrDefault(d => d.Id == id)", projection);
        Assert.DoesNotContain("ReadDocumentMetadata(conn,", projection);
        Assert.Equal(1, projection.Split("var metadata = ReadNavigationMetadata(", StringSplitOptions.None).Length - 1);
        Assert.Contains("DocumentQuery(objectId, contractId", projection);
        Assert.Contains("SqlServerAgreements.Enabled(conn, tx, token)", projection);
        Assert.Equal(1, projection.Split("SqlServerAgreements.Enabled(conn, tx, token)", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, projection.Split("SqlReadCancellation.ExecuteReader(cmd, token)", StringSplitOptions.None).Length - 1);
        Assert.Contains("cmd.Parameters.Add(\"@contract\"", projection);
        Assert.Contains("cmd.Parameters.Add(\"@full\"", projection);
        Assert.Contains("WHERE c.object_id=@object AND c.id IN (@contract,@full)", workspace);
    }

    [Fact]
    public void DocumentFileMenusRetainExplicitOwnedModeAndRejectStaleOwner()
    {
        var main = Read("GmcSmeta.App", "MainWindow.xaml.cs");
        Assert.Contains("private sealed record DocumentFileRoute", main);
        Assert.Contains("owner.CanOpenOwnedFiles(connection, nonce)", main);
        Assert.Contains("ReferenceEquals(PageHost.Content, owner)", main);
        Assert.Contains("var nonce = ScopedShellNonce;", main);
        Assert.Contains("return new(connection, null, nonce, _estimateOpenGeneration, cursor);", main);
        Assert.Contains("route.NavigationGeneration == _estimateOpenGeneration && route.Nonce == ScopedShellNonce", main);
        Assert.Contains("route.Nonce is null || PageHost.Content is not EstimateView", main);
        Assert.DoesNotContain("return new(connection, null, null);", main);
        var shell = Read("GmcSmeta.App", "MainWindow.SqlServer.cs");
        Assert.Contains("_ownedShellNonce ??", shell);
        Assert.Contains("route.Cursor", main);
        Assert.Contains("expectedObjectId: doc.ObjectId, displayed: route.Cursor", main);
        Assert.Contains("_ownedShellNonce = nonce;", shell);
        Assert.Contains("DocumentFileRouteCurrent(route)", main);
        Assert.Contains("route.Nonce", main);
        Assert.Contains("route?.Nonce is null && SqlWritesEnabled", main);
        var estimate = Read("GmcSmeta.App", "EstimateView.ScopedDiscount.cs");
        Assert.Contains("internal bool CanOpenOwnedFiles", estimate);
        Assert.Contains("_scopedCursor is { IsPartial: false }", estimate);
        Assert.Contains("IsLoaded && !_detached && CanTransferDocument", estimate);
        var agreement = Read("GmcSmeta.App", "MainWindow.AgreementCard.cs");
        Assert.Contains("CaptureDocumentFileRoute(connection)", agreement);
        Assert.Contains("AgreementCardView.ShowOwnedPdfCard(this, connection, nonce, target.Id, legalId,", agreement);
        Assert.Contains("PageHost.Content is EstimateView { ScopedNonce: not null }", agreement);
        Assert.Contains("route.Cursor, LiveFloor,", agreement);
        Assert.Contains("DocumentFileRouteCurrent(route) && ReferenceEquals(pageAtOpen, PageHost.Content)", agreement);
        Assert.Contains("if (LiveFloor() is null) return;", agreement);
        Assert.Contains("if (!SqlWritesEnabled) return;", agreement);
    }
}
