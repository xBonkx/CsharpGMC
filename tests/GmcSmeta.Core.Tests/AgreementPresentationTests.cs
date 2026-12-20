using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementPresentationTests
{
    [Theory]
    [InlineData("КП", "", "", "", "КП")]
    [InlineData("Договор", "12", "01.02.2026", "Монтаж", "Договор № 12 от 01.02.2026 — Монтаж")]
    [InlineData("Допсоглашение", "", "01.02.2026", "", "Допсоглашение от 01.02.2026")]
    [InlineData("КП", " ", "", "  А ", "КП №   —   А ")]
    public void DocumentTitlePreservesEmptyAndUntrimmedFields(string kind, string number, string date, string name, string expected) =>
        Assert.Equal(expected, AgreementPresentation.FormatDocumentTitle(kind, number, date, name));

    private static DocRow Main(int id, string number = "Д-1", string date = "23.01.2025") =>
        new(id, 12, "main", "Договор", "Договор № " + number, "Смета " + id, number, date,
            false, 0m, 0m, 0m, 0) { CompanyId = 8 };

    [Fact]
    public void SameDisplayedRequisitesYieldHeadingWithoutChangingOriginalTitle()
    {
        var one = Main(1);
        var two = Main(2);
        var ds = Main(3) with { Kind = "dop", Number = "4", BaseContractId = 2 };
        Assert.Equal("Договор № Д-1 от 23.01.2025", AgreementPresentation.Heading(
            new[] { (one, "ООО А"), (two, "ООО А"), (ds, "ООО А") }));
        Assert.Equal("Смета 1", AgreementPresentation.AnnexTitle(one));
        Assert.Contains("Д-1", AgreementPresentation.NavigationName(one));
        Assert.Equal("Договор № Д-1", one.Title);
    }

    [Fact]
    public void ConflictsMissingRequisitesAndUnlinkedDsDoNotInventHeading()
    {
        var one = Main(1);
        Assert.Null(AgreementPresentation.Heading(new[] { (one, "А"), (Main(2, "Д-2"), "А") }));
        Assert.Null(AgreementPresentation.Heading(new[] { (one, "А"), (Main(2, date: "24.01.2025"), "А") }));
        Assert.Null(AgreementPresentation.Heading(new[] { (one, "А"), (Main(2) with { CompanyId = 9 }, "Б") }));
        Assert.Null(AgreementPresentation.Heading(new[] { (Main(1, ""), "А") }));
        Assert.Null(AgreementPresentation.Heading(new[] { (one, "") }));
        Assert.Null(AgreementPresentation.Heading(new[] { (one, "А"), (Main(3) with { Kind = "dop" }, "А") }));
        Assert.Null(AgreementPresentation.Heading(new[] { (Main(3) with { Kind = "kp" }, "А") }));
        Assert.Equal("Приложение без названия", AgreementPresentation.AnnexTitle(one with { Name = "" }));
        Assert.Null(AgreementPresentation.Resolve(new[] { one, Main(2) with { CompanyId = 9 } }));
        Assert.Null(AgreementPresentation.Resolve(new[] { one with { CompanyId = null } }));
        Assert.Null(AgreementPresentation.Resolve(new[] { one with { Date = "31.02.2025" } }));
        Assert.Equal("23.01.2025", AgreementPresentation.Resolve(new[] { one, Main(2, date: "2025-01-23") })!.Date);
        Assert.Equal("Смета 1", AgreementPresentation.NavigationName(one, shortTitle: true));
        Assert.Equal("23.01.2025", AgreementPresentation.Resolve(new[] { one, Main(2, date: "2025-01-23 13:15:00") })!.Date);
        Assert.Equal("Длинное название приложения", AgreementPresentation.AnnexTitle(7, " Длинное название приложения "));
        Assert.Equal("Приложение без названия", AgreementPresentation.AnnexTitle(7, " "));
    }

    [Theory]
    [InlineData("", "", "Приложение без названия", "Приложение без названия")]
    [InlineData("  ", "23.01.2025", "Приложение без названия · дата договора 23.01.2025", "Приложение без названия")]
    [InlineData(" Д-1 ", "", "Приложение без названия · договор № Д-1", "Приложение без названия · договор № Д-1")]
    [InlineData("Д-1", "23.01.2025", "Приложение без названия · договор № Д-1 от 23.01.2025", "Приложение без названия · договор № Д-1")]
    public void MissingAnnexNameUsesNeutralCaptionAndActualLegalRequisites(string number, string date,
        string full, string navigation)
    {
        var doc = Main(7, number, date) with { Name = " ", Title = "Старый заголовок" };
        Assert.Equal(full, AgreementPresentation.FullAnnexTitle(doc));
        Assert.Equal(navigation, AgreementPresentation.NavigationName(doc));
        Assert.Equal("Приложение без названия", AgreementPresentation.NavigationName(doc, shortTitle: true));
        Assert.Equal("Старый заголовок", doc.Title);
    }

    [Fact]
    public void SupplementCaptionUsesActualAnnexNameWithoutLegalNumber()
    {
        var main = Main(7) with { Name = "", Title = "Договор № Д-1 от 23.01.2025" };
        Assert.Equal("Приложение без названия", AgreementPresentation.LinkedDocumentTitle(main));
        Assert.Equal("Монтаж — этап 1", AgreementPresentation.LinkedDocumentTitle(main with { Name = " Монтаж — этап 1 " }));
        Assert.Equal("", AgreementPresentation.LinkedDocumentTitle(null));
        var supplement = Main(8) with { Kind = "dop", BaseContractId = 7, Title = "Допсоглашение № 3 от 24.01.2025" };
        var totals = new ContractTotals(8, "dop", "", 22m, 1000m, 500m, 1500m, 1500m, 0m, 20);
        var estimate = new EstimateCardData("А", "", 22m, false, 2, 20,
            totals, new EstimateStatistics(1000m, 500m, 0));
        var card = new ObjectDocumentCard(supplement, estimate, main.Title, "")
        {
            BasePrefix = "к приложению: ",
            BaseDisplayTitle = AgreementPresentation.LinkedDocumentTitle(main),
            ShortAgreementTitle = true
        };
        Assert.Equal("к приложению: Приложение без названия", card.BaseCaption);
        Assert.Equal(supplement.Title, card.DisplayTitle);
        Assert.Equal(main.Title, card.BaseTitle);
        Assert.Equal("", (card with { BaseDisplayTitle = "" }).BaseCaption);
        var proposal = supplement with { Kind = "kp", Title = "КП № 10" };
        Assert.Equal(proposal.Title, (card with { Document = proposal }).DisplayTitle);
        Assert.Equal("Приложение без названия", (card with { Document = main }).DisplayTitle);
    }
}
