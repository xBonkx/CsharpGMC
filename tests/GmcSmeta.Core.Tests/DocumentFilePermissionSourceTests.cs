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
        Assert.Contains("!_archived && SqlSchemaCompatibility", app);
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
        Assert.Contains("catch (Exception error) when (error is not (SqlServerAttachments.RegistrationUnconfirmedException or AttachmentFencedCopiesRetainedException))", app);
        Assert.Contains("foreach (var path in ownedPaths)", app);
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
        Assert.DoesNotContain("_sqlConnectionString", code);
    }

    [Fact]
    public void DocumentFileMenusRetainExplicitOwnedModeAndRejectStaleOwner()
    {
        var main = Read("GmcSmeta.App", "MainWindow.xaml.cs");
        Assert.Contains("private sealed record DocumentFileRoute", main);
        Assert.Contains("owner.CanOpenOwnedFiles(connection, nonce)", main);
        Assert.Contains("ReferenceEquals(PageHost.Content, owner)", main);
        Assert.Contains("var nonce = ScopedShellNonce;", main);
        Assert.Contains("return new(connection, null, nonce, _estimateOpenGeneration);", main);
        Assert.Contains("route.NavigationGeneration == _estimateOpenGeneration && route.Nonce == ScopedShellNonce", main);
        Assert.Contains("route.Nonce is null || PageHost.Content is not EstimateView", main);
        Assert.DoesNotContain("return new(connection, null, null);", main);
        var shell = Read("GmcSmeta.App", "MainWindow.SqlServer.cs");
        Assert.Contains("?.ScopedNonce ?? _ownedShellNonce", shell);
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
        Assert.Contains("AgreementCardView.ShowOwnedPdfCard(this, connection, nonce, target.Id, legalId)", agreement);
        Assert.Contains("PageHost.Content is EstimateView { ScopedNonce: not null }", agreement);
        Assert.Contains("if (!SqlWritesEnabled) return;", agreement);
    }
}
