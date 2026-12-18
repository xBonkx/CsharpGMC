using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceNavigationTests
{
    [Fact]
    public void NavigationProjectionMovesExactlyOneOrdinaryKpBetweenExistingObjects()
    {
        var a = new ObjectRow(1, "A", "", "", false, "");
        var b = a with { Id = 2, Name = "B" };
        var first = new DocRow(7, a.Id, "kp", "КП", "КП", "", "", "", false, 0, 0, 0, 0);
        var moved = first with { ObjectId = b.Id };
        var other = first with { Id = 8, ObjectId = b.Id };
        var before = Navigation.Select([a, b], [first, other], NavigationMode.Kp);
        var after = Navigation.Select([a, b], [moved, other], NavigationMode.Kp);
        Assert.Empty(after.Single(g => g.Object.Id == a.Id).Documents);
        Assert.Equal([7, 8], after.Single(g => g.Object.Id == b.Id).Documents.Select(d => d.Id));
        Assert.All(before, g => Assert.False(NavigationReusePolicy.SameBranch(g,
            after.Single(n => n.Object.Id == g.Object.Id))));
    }

    [Fact]
    public void F5RebuildsMovedPlainKpTreeBeforeReleasingItsOriginalEditor()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App/MainWindow.Navigation.cs"));
        var refresh = source.Split("private async void RefreshWorkspaceNavigation()")[1]
            .Split("private async Task ReloadNavigationDataAsync(")[0];
        var replacement = refresh.Split("if (!estimate.MatchesDocumentIdentity(doc))")[1]
            .Split("var kpFloor =")[0];
        Assert.Contains("nonce is not null && estimate.ScopedNonce == nonce", replacement);
        Assert.Contains("doc is { Kind: \"kp\", IsStage: false, StageRest: false, IsKpArchived: false }", replacement);
        Assert.Contains("_documentNodes.TryGetValue(doc.Id, out var oldNode)", replacement);
        Assert.Contains("shown.ObjectId != doc.ObjectId", replacement);
        Assert.Contains("estimate.MatchesDocumentIdentity(doc with { ObjectId = shown.ObjectId })", replacement);
        Assert.Contains("IsCurrent() && _openDocumentId == doc.Id", replacement);
        Assert.Contains("ReferenceEquals(estimate, PageHost.Content)", replacement);
        Assert.Contains("CanLeaveScopedEstimate()", replacement);
        Assert.Contains("loaded.Cursor?.IsCompletedContinuationOf(ScopedShellCursor) == true", replacement);
        var before = replacement.IndexOf("if (!MoveCurrent()) return;", StringComparison.Ordinal);
        var rebuild = replacement.IndexOf("RefreshNavigation();", StringComparison.Ordinal);
        var after = replacement.LastIndexOf("if (!MoveCurrent()) return;", StringComparison.Ordinal);
        var release = replacement.IndexOf("_estimateCache.Remove(doc.Id);", StringComparison.Ordinal);
        var open = replacement.IndexOf("OpenEstimate(doc.Id);", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < rebuild && rebuild < after && after < release && release < open);
    }

    [Fact]
    public void OrdinaryOwnedObjectCardFencesTreeMembershipBeforeReadAndPublication()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App", name));
        Assert.Contains("else if (node.Tag is ObjectRow obj) ShowObject(obj);", Read("MainWindow.xaml.cs"));
        var route = Read("MainWindow.ObjectCards.cs");
        Assert.Contains("treeGeneration == _navigationDataGeneration", route);
        Assert.Contains("_objects.Any(candidate => ReferenceEquals(candidate, row))", route);
        var preRead = route.IndexOf("!TreeCurrent(o, dataGeneration)", StringComparison.Ordinal);
        var read = route.IndexOf("await SqlFeedSnapshot.RunOwnedSchema32Async", StringComparison.Ordinal);
        var beforePublish = route.LastIndexOf("!TreeCurrent(o, dataGeneration)", StringComparison.Ordinal);
        var publish = route.IndexOf("PublishScopedObjectRows(scoped);", StringComparison.Ordinal);
        var treeRefresh = route.IndexOf("RefreshNavigation();", publish, StringComparison.Ordinal);
        var afterTree = route.IndexOf("!TreeCurrent(scoped.Object, dataGeneration + 1)", StringComparison.Ordinal);
        var bind = route.IndexOf("PrepareObjectHeader(o, mode, documents.AgreementHeading)", StringComparison.Ordinal);
        Assert.True(preRead >= 0 && preRead < read && read < beforePublish && beforePublish < publish);
        Assert.True(publish < treeRefresh && treeRefresh < afterTree && afterTree < bind);
        Assert.Contains("scoped.Cursor.IsCompletedContinuationOf(ScopedShellCursor)", route);
    }

    [Fact]
    public void SearchWordsPreserveCyrillicAndOrder()
    {
        Assert.Equal(["клапан", "500", "250"], SqlServerWorkspaceNavigation.Words("  клапан 500 250 "));
        Assert.Empty(SqlServerWorkspaceNavigation.Words("  "));
    }

    [Theory]
    [InlineData("клапан", "%клапан%")]
    [InlineData("100%_[~", "%100~%~_~[~~%")]
    public void SearchEscapesSqlWildcards(string source, string expected) =>
        Assert.Equal(expected, SqlServerWorkspaceNavigation.LikePattern(source));

    [Fact]
    public void SearchLimitsIndependentWordsBeforeSendingSql()
    {
        var words = SqlServerWorkspaceNavigation.Words("1 2 3 4 5 6 7 8");
        Assert.Equal(6, words.Length);
        Assert.Equal(80, SqlServerWorkspaceNavigation.Words(new string('a', 250))[0].Length);
    }

    [Theory]
    [InlineData("ДНС / Р4", "днс_р4")]
    [InlineData("  ", "tag")]
    [InlineData("Customer 123", "customer_123")]
    public void TagKeyMatchesPythonNaming(string name, string expected) =>
        Assert.Equal(expected, SqlServerWorkspaceReferenceWrites.TagKey(name));

    [Fact]
    public void TagRuleValidationAcceptsOnlyKnownFlags()
    {
        var rules = SqlServerWorkspaceReferenceWrites.NormalizeRules(
            "{\"vat_top\":true,\"basis\":true}");
        using var json = JsonDocument.Parse(rules);
        Assert.True(json.RootElement.GetProperty("vat_top").GetBoolean());
        Assert.True(json.RootElement.GetProperty("basis").GetBoolean());
        Assert.False(json.RootElement.GetProperty("ks_dns").GetBoolean());
        Assert.Equal(6, json.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public void InvalidTagRulesDoNotReachSql()
    {
        Assert.Throws<ArgumentException>(() =>
            SqlServerWorkspaceReferenceWrites.NormalizeRules("{bad"));
        Assert.Throws<ArgumentException>(() =>
            SqlServerWorkspaceReferenceWrites.NormalizeRules("{\"erase_audit\":true}"));
    }

    [Theory]
    [InlineData(12, "Д-77", "28.11.2026", "Монтаж", "Договор № Д-77 от 28.11.2026 — Монтаж")]
    [InlineData(14, "", "", "", "Договор без номера")]
    public void LegalSearchCaptionPreservesIndependentNumber(long id, string number, string date, string subject, string expected) =>
        Assert.Equal(expected, SqlServerWorkspaceNavigation.AgreementSearchTitle(id, number, date, subject));

    [Fact]
    public void LegalHitCarriesAgreementIdentityNotAnAnnex()
    {
        var hit = new SqlServerWorkspaceNavigation.SearchHit("agreement", 17, 0, 0, "Договор № Д-77", "Объект")
            { AgreementId = 12345678901L };
        Assert.Equal("Юридический договор", hit.KindTitle);
        Assert.Equal(17, hit.ObjectId);
        Assert.Equal(0, hit.ContractId);
        Assert.Equal(12345678901L, hit.AgreementId);
    }

    [Fact]
    public async Task GlobalSearchRejectsForbiddenDatabaseBeforeOpening()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => SqlServerWorkspaceNavigation.SearchAsync(
            "Server=localhost;Database=master;Integrated Security=true", "Договор"));
    }

    [Fact]
    public void LegalSearchUsesExactIdAndActiveSchemaGuard()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName, path));
        var sql = Read("src/GmcSmeta.Core/Db/SqlServerWorkspaceNavigation.cs");
        Assert.Contains("if (legalEnabled)", sql);
        Assert.Contains("a.archived=0 AND o.archived=0", sql);
        Assert.Contains("AgreementId = id", sql);
        Assert.Contains("SqlServerDatabase.OpenAsync(connectionString, cancellationToken)", sql);
        var route = Read("src/GmcSmeta.App/MainWindow.Navigation.cs");
        Assert.Contains("OpenAgreementCard(target, legalId);", route);
        var page = Read("src/GmcSmeta.App/AgreementCardView.xaml.cs");
        Assert.Contains("await LoadCard(_initialLegalId);", page);
        var read = Read("src/GmcSmeta.Core/Db/SqlServerWorkspace.AgreementCard.cs");
        // Требование выбора юрлица и явная ветка «новая карточка» перенесены
        // в requiresLegalSelection/SelectLegalCard.
        Assert.Contains("legalId is null && cards.Count > 1", read);
        Assert.Contains("if (legalId == 0) return null;", read);
        // The helper now projects the companies before the legacy caller
        // checks its starting revision and returns that same snapshot.
        var projection = read.IndexOf("var snapshot = ReadAgreementCardCore(", StringComparison.Ordinal);
        var fence = read.IndexOf("revision == SqlServerDatabase.Revision(conn)", StringComparison.Ordinal);
        var publish = read.IndexOf("return snapshot;", StringComparison.Ordinal);
        var companies = read.IndexOf("var legalCompanies =", StringComparison.Ordinal);
        var card = read.IndexOf("LegalCompanies = legalCompanies", StringComparison.Ordinal);
        Assert.True(projection >= 0 && fence > projection && publish > fence);
        Assert.True(companies >= 0 && card > companies);
    }

    [Fact]
    public void SearchPresentationDoesNotChangeNavigationIds()
    {
        var hit = new SqlServerWorkspaceNavigation.SearchHit(
            "position", 17, 25, 123456, "Клапан", "Объект › КП › Система");
        Assert.Equal("Позиция", hit.KindTitle);
        Assert.Equal(17, hit.ObjectId);
        Assert.Equal(25, hit.ContractId);
        Assert.Contains("Клапан", hit.Display);
    }
}
