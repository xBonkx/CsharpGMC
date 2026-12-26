using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class LegalNavigationIdentityTests
{
    private static DocRow Doc(int id, string kind = "main", long? legalId = 100) =>
        new(id, 12, kind, kind, "Legacy", "Монтаж", "77", "28.11.2026", false, 1m, 2m, 3m, 1)
        {
            CompanyId = 8,
            LegalIdentity = new(legalId, legalId.HasValue, "77", "28.11.2026", 8, "3")
        };

    [Fact]
    public void SameNumberAndDateNeverMergeDistinctLegalCards()
    {
        var a = Doc(1);
        var b = Doc(2, legalId: 200);
        Assert.Null(AgreementPresentation.Resolve(new[] { a, b }));
        Assert.Null(AgreementPresentation.Resolve(new[] { a, Doc(3, legalId: null) }));
        Assert.Null(AgreementPresentation.Resolve(new[] { a, b with { LegalIdentity = b.LegalIdentity! with { ActiveCard = false } } }));
    }

    [Fact]
    public void ExplicitLegalHeadingUsesCardNotLegacyNumber()
    {
        var a = Doc(1) with { Number = "legacy", Date = "01.01.2020" };
        var b = Doc(2);
        Assert.Equal("Договор № 77 от 28.11.2026",
            AgreementPresentation.Resolve(new[] { a, b })!.Heading);
        Assert.StartsWith("Приложение № 3", AgreementPresentation.NavigationName(a, true));
        Assert.Contains("договор не привязан", AgreementPresentation.NavigationName(Doc(3, legalId: null)));
        Assert.Contains("недействующая связь", AgreementPresentation.NavigationName(b with
            { LegalIdentity = b.LegalIdentity! with { ActiveCard = false } }));
    }

    [Fact]
    public void SupplementUsesExactBaseAndLegalOwner()
    {
        var main = Doc(1);
        var supplement = Doc(2, "dop") with { BaseContractId = 1 };
        Assert.True(AgreementPresentation.IsSupplementOf(supplement, main));
        var unrelated = supplement with { LegalIdentity = supplement.LegalIdentity! with { AgreementId = 200 } };
        Assert.False(AgreementPresentation.IsSupplementOf(unrelated, main));
        Assert.False(AgreementPresentation.IsSupplementOf(supplement with { ObjectId = 99 }, main));
        Assert.Null(AgreementPresentation.Resolve(new[] { main, unrelated }));
        Assert.Equal(new[] { 1, 2 }, Workspace.OrderDocumentCards(new[] { supplement, main }).Select(d => d.Id));
        Assert.Equal(new[] { 2, 1 }, Workspace.OrderDocumentCards(new[] { unrelated, main }).Select(d => d.Id));
    }

    [Fact]
    public void StagesAndRemainderUseExactParentAndNeverNestUnderAnotherCard()
    {
        var full = Doc(1, "kp");
        var stage = Doc(2, "kp") with { StageOf = 1, StageNo = 1 };
        var rest = Doc(3, "kp") with { StageOf = 1, StageRest = true };
        var foreign = Doc(4, "kp", 200) with { StageOf = 1, StageNo = 2 };
        var roots = Navigation.Documents(new[] { rest, stage, foreign, full });
        Assert.Equal(new[] { 4, 1 }, roots.Select(r => r.Document.Id));
        Assert.Equal(new[] { 2, 3 }, roots.Single(r => r.Document.Id == 1).Children.Select(n => n.Document.Id));
        Assert.Equal(new[] { 1 }, Workspace.CountedDocumentIds(new[] { full, stage, rest }, NavigationMode.Kp));
    }

    [Fact]
    public void ExactStageAndRootBatchNeverSuppliesMismatchedFullKpAndRetainsNativeMetadata()
    {
        var parent = new ObjectRow(1, "Owner", "", "", false, "");
        var root = Doc(1, "kp") with { ObjectId = parent.Id, Locked = true };
        var stage = Doc(2, "kp") with { ObjectId = parent.Id, StageOf = root.Id, StageNo = 5, StageRest = true };
        var other = Doc(3, "kp") with { ObjectId = parent.Id };
        var result = Workspace.ResolveDocumentLink(parent, new[] { stage, root }, stage.Id, root.Id);
        // Returning the original references preserves each legal/locked/stage
        // value for the caller's independent snapshot and permission check.
        Assert.Same(stage, result.Document);
        Assert.Same(root, result.FullDocument);
        Assert.Same(root, Workspace.ResolveDocumentLink(parent, new[] { root }, root.Id, root.Id).FullDocument);
        Assert.Null(Workspace.ResolveDocumentLink(parent, new[] { stage }, stage.Id, root.Id).FullDocument);
        Assert.Null(Workspace.ResolveDocumentLink(parent, new[] { stage, other }, stage.Id, other.Id).FullDocument);
        Assert.Null(Workspace.ResolveDocumentLink(parent, new[] { stage }, stage.Id, stage.Id).FullDocument);
        Assert.Null(Workspace.ResolveDocumentLink(null, new[] { root, stage }, stage.Id, root.Id).Document);
        Assert.Null(Workspace.ResolveDocumentLink(parent with { Id = 99 }, new[] { root, stage }, stage.Id, root.Id).Document);
        foreach (var invalid in new[]
            { root with { ObjectId = 99 }, root with { Kind = "main" }, root with { StageOf = 3 },
                root with { StageRest = true }, root with { KpArchivedOn = "2026-12-26" } })
            Assert.Null(Workspace.ResolveDocumentLink(parent, new[] { stage, invalid }, stage.Id, root.Id).FullDocument);
        Assert.Null(Workspace.ResolveDocumentLink(parent, new[] { stage with { KpArchivedOn = "2026-12-26" }, root },
            stage.Id, root.Id).FullDocument);
        Assert.Null(Workspace.ResolveDocumentLink(parent, new[] { stage with { Kind = "main" }, root },
            stage.Id, root.Id).FullDocument);
        Assert.Null(Workspace.ResolveDocumentLink(parent, new[] { stage, root }, stage.Id, null).FullDocument);
    }

    [Fact]
    public void SchemaProjectionIsScopedAndOldSchemaQueryRemainsAvailable()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Domain/Workspace.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0", source);
        Assert.Contains("LegalMetadataEnabled(conn, token)", source);
        Assert.Contains("LegalIdentity = reader.FieldCount >= 20", source);
        Assert.Contains("KpArchivedOn = reader.FieldCount is 15 or 21", source);
        Assert.Contains("reader.IsDBNull(14) ? null : SqlInteger.ReadInt64(reader, 14)", source);
        Assert.Contains("base_contract_id, \\\"order\\\", company_id FROM contracts", source);
    }
}
