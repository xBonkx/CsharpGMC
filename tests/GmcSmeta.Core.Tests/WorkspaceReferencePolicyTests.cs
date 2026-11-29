using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceReferencePolicyTests
{
    private static SqlServerWorkspaceNavigation.CompanyEntry Company() =>
        new(1, "ООО Тест", "", "", "", "", 22m, "", "", "", 0, 0);

    [Fact]
    public void CompanyValidationKeepsBoundsAndRejectsBadInputWithoutSql()
    {
        WorkspaceReferencePolicy.ValidateCompany(Company() with { VatRate = 100m, Name = new string('x', 255) });
        Assert.Throws<ArgumentException>(() => WorkspaceReferencePolicy.ValidateCompany(Company() with { Name = " " }));
        Assert.Throws<ArgumentException>(() => WorkspaceReferencePolicy.ValidateCompany(Company() with { VatRate = 100.01m }));
        Assert.Throws<ArgumentException>(() => WorkspaceReferencePolicy.ValidateCompany(Company() with { SignerPost = new string('x', 129) }));
        Assert.Throws<ArgumentException>(() => WorkspaceReferencePolicy.ValidateCompany(Company() with { Logo = new byte[5_000_001] }));
    }

    [Fact]
    public void TagValidationPreservesRuleAndKeyContracts()
    {
        var tag = new SqlServerWorkspaceNavigation.TagEntry(1, "old", "Тег", "{\"basis\":true}", "", 0, 0);
        Assert.Equal(SqlServerWorkspaceReferenceWrites.NormalizeRules(tag.Rules), WorkspaceReferencePolicy.PrepareTag(tag));
        Assert.Throws<ArgumentException>(() => WorkspaceReferencePolicy.PrepareTag(tag with { Name = "" }));
        Assert.Throws<ArgumentException>(() => WorkspaceReferencePolicy.PrepareTag(tag with { Rules = "{\"unknown\":true}" }));
        Assert.Equal("днс_р4", WorkspaceReferencePolicy.TagKey(" ДНС / Р4 "));
        Assert.Equal(new string('x', 30) + "_2", WorkspaceReferencePolicy.CollisionKey(new string('x', 32), 2));
    }

    [Fact]
    public void SearchPolicyPreservesEscapingTokenLimitsAndLegalIdentity()
    {
        Assert.Equal("%100~%~_~[~~%", WorkspaceSearchPolicy.LikePattern("100%_[~"));
        Assert.Equal(new[] { "1.5", "2", "3", "4", "5", "6" }, WorkspaceSearchPolicy.Words("1,5 2 3 4 5 6 7"));
        Assert.Equal(80, WorkspaceSearchPolicy.Words(new string('a', 100))[0].Length);
        Assert.NotEqual(WorkspaceSearchPolicy.AgreementSearchTitle(1, "77", "28.11.2026", ""),
            WorkspaceSearchPolicy.AgreementSearchTitle(2, "77", "28.11.2026", ""));
    }

    [Theory]
    [InlineData("main", true, "Приложение № 3 · прежний № 77 от 28.11.2026 — Монтаж")]
    [InlineData("main", false, "Договор № 77 от 28.11.2026 — Монтаж")]
    [InlineData("dop", true, "ДС № 77 от 28.11.2026 — Монтаж")]
    [InlineData("kp", true, "КП № 77 от 28.11.2026 — Монтаж")]
    public void DocumentCaptionDoesNotInferLegalIdentity(string kind, bool legal, string expected) =>
        Assert.Equal(expected, WorkspaceSearchPolicy.DocumentTitle(kind, legal, "3", "77", "28.11.2026", "Монтаж"));
}
