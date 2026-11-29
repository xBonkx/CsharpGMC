using System.Text.Json;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class TrashExternalDependenciesTests
{
    private static TrashDependencyScope ObjectScope() => TrashDependencyScope.FromSnapshot(
        JsonSerializer.Deserialize<JsonElement>("""
        {"objects":[{"id":11}],"contracts":[{"id":21},{"id":22}],"agreements":[{"id":31}]}
        """));
    private static TrashDependencyScope DocumentScope() => TrashDependencyScope.FromSnapshot(
        JsonSerializer.Deserialize<JsonElement>("""
        {"contracts":[{"id":21,"object_id":11}]}
        """));

    [Theory]
    [InlineData("""{"ObjectId":11}""", true)]
    [InlineData("""{"ContractId":22}""", true)]
    [InlineData("""{"AgreementId":31}""", true)]
    [InlineData("""{"object_id":11,"contractId":null}""", true)]
    [InlineData("""{"ObjectId":110,"ContractId":210,"AgreementId":310}""", false)]
    [InlineData("""{"ObjectId":null,"ContractId":null,"Body":"21"}""", false)]
    public void ObjectScopeIncludesOwnedDocumentsAndLegalCardsOnly(string payload, bool matches)
        => Assert.Equal(matches, ObjectScope().MatchesPayload(payload));

    [Theory]
    [InlineData("""{"ObjectId":11}""", false)]
    [InlineData("""{"ObjectId":11,"ContractId":22}""", false)]
    [InlineData("""{"ObjectId":11,"ContractId":21}""", true)]
    [InlineData("""{"ContractId":21}""", true)]
    [InlineData("""{"AgreementId":31}""", false)]
    public void DocumentScopeDoesNotCaptureEntireObjectArchive(string payload, bool matches)
        => Assert.Equal(matches, DocumentScope().MatchesPayload(payload));

    [Theory]
    [InlineData("""{"ObjectId":11,"object_id":12}""")]
    [InlineData("""{"ContractId":"21"}""")]
    [InlineData("""{"ContractId":21.5}""")]
    [InlineData("""{"AgreementId":-1}""")]
    [InlineData("""[]""")]
    public void MalformedContextCannotBeClassifiedAsUnrelated(string payload)
        => Assert.Throws<InvalidDataException>(() => ObjectScope().MatchesPayload(payload));

    [Fact]
    public void RelationalIdsUseExactScope()
    {
        var scope = ObjectScope();
        Assert.True(scope.MatchesObject(11));
        Assert.False(scope.MatchesObject(21));
        Assert.True(scope.MatchesDocument(22));
        Assert.False(scope.MatchesDocument(null));
        Assert.True(scope.MatchesAgreement(31));
        Assert.False(DocumentScope().MatchesObject(11));
    }

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void CaptureRestoreAndForgetRecheckArchiveReferencesBeforeMutation()
    {
        var capture = Source("GmcSmeta.Core/Db/SqlServerTrash.cs");
        Assert.Equal(2, capture.Split("RequireNoExternalDependencies(conn, tx, snapshot);").Length - 1);
        var restore = Source("GmcSmeta.Core/Db/SqlServerTrashRestore.cs");
        var preflight = restore.IndexOf("RequireNoExternalDependencies(conn, tx, snapshot.RootElement)", StringComparison.Ordinal);
        Assert.True(preflight >= 0 && preflight < restore.IndexOf("InsertReplacementObject(conn", StringComparison.Ordinal));
        var forget = restore[restore.IndexOf("public static bool Forget", StringComparison.Ordinal)..];
        Assert.True(forget.IndexOf("RequireNoExternalDependencies(conn, tx, snapshot.RootElement)", StringComparison.Ordinal) <
            forget.IndexOf("DELETE dbo.trash", StringComparison.Ordinal));
        Assert.Contains("SnapshotRows(snapshot.RootElement, table, columns[table])", forget);
        var guard = Source("GmcSmeta.Core/Db/TrashExternalDependencies.cs");
        foreach (var table in new[] { "gmc_letters", "gmc_letter_history", "gmc_pto_packages", "gmc_pto_history",
            "gmc_pto_object_profiles", "gmc_pto_releases", "gmc_passports", "gmc_passport_history",
            "gmc_passport_exports", "agreement_migration_links" })
            Assert.Contains("\"" + table + "\"", guard);
        Assert.Contains("@LockOwner='Transaction'", guard);
        Assert.Contains("WITH (HOLDLOCK)", guard);
    }

    [Fact]
    public void RestoreConfirmationRechecksExactSelection()
    {
        var source = Source("GmcSmeta.App/TrashWindow.xaml.cs");
        var start = source.IndexOf("private async Task RestoreAsync()", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task ForgetAsync()", start, StringComparison.Ordinal);
        var restore = source[start..end];
        var confirmation = restore.IndexOf("MessageBoxResult.No", StringComparison.Ordinal);
        var guard = restore.IndexOf("!ReferenceEquals(TrashGrid.SelectedItem, row)", StringComparison.Ordinal);
        var mutation = restore.IndexOf("BeginMutation();", StringComparison.Ordinal);
        Assert.True(confirmation >= 0 && guard > confirmation && mutation > guard);
    }
}
