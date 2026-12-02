using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KpLegalPrintTests
{
    private static SqlServerKpRequisites.Values Legacy() => new(
        new[] { "Выбранная компания", "Адрес" }, null, "Выбранная компания",
        "Старый пост", "Старый подписант", "Чужой заказчик", "Чужой пост", "Чужое имя",
        "Старый номер", "01.01.2020") { RawSmrPercent = 7.5 };

    [Fact]
    public void LegalRequisitesOverrideLegacyWithoutCrossCardFallback()
    {
        var result = SqlServerKpRequisites.ApplyLegal(Legacy(),
            new("77", "21.11.2026", "5"), "Юридический подрядчик", "Директор", "Иванов",
            "", "Юридический заказчик", "", "Петров");
        Assert.Equal("Юридический подрядчик", result.CompanyName);
        Assert.Equal("Иванов", result.CompanySignerName);
        Assert.Equal("Юридический заказчик", result.Customer);
        Assert.Equal("", result.CustomerPost);
        Assert.Equal("Петров", result.CustomerName);
        Assert.Equal("77", result.BaseContractNumber);
        Assert.Equal("21.11.2026", result.BaseContractDate);
        Assert.Equal(7.5, result.RawSmrPercent);
    }

    [Fact]
    public void MainTitleUsesActualAnnexAndLegalNumberNotDocumentNumber()
    {
        var data = Legacy() with { Legal = new("77", "21.11.2026", "5") };
        Assert.Equal("Приложение № 5 к Договору подряда № 77 от 21.11.2026 г.",
            SqlServerKpRequisites.PrintTitle("main", "999", "01.01.2020", data));
        Assert.Equal("Приложение к Договору подряда № 77 от 21.11.2026 г.",
            SqlServerKpRequisites.PrintTitle("main", "999", "01.01.2020", data with
            { Legal = data.Legal! with { AnnexNumber = "" } }));
    }

    [Fact]
    public void SupplementUsesOwnNumberAndLegalBaseWhileKpAndLegacyKeepTitles()
    {
        var data = Legacy() with { Legal = new("77", "21.11.2026", "") };
        Assert.Equal("Приложение к Дополнительному соглашению № 88 от 25.11.2026 г.",
            SqlServerKpRequisites.PrintTitle("dop", "88", "25.11.2026", data));
        Assert.Equal("Коммерческое предложение", SqlServerKpRequisites.PrintTitle("kp", "88", "25.11.2026", data));
        Assert.Equal("Приложение № 1 к Договору подряда № 88 от 25.11.2026 г.",
            SqlServerKpRequisites.PrintTitle("main", "88", "25.11.2026", Legacy()));
    }

    [Fact]
    public void BothRenderersUseSharedTitleAndSqlScopesAgreementToObject()
    {
        var sql = Source("src/GmcSmeta.Core/Db/SqlServerKpRequisites.cs");
        Assert.Contains("a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0", sql);
        Assert.Contains("CASE WHEN c.agreement_id IS NULL THEN c.company_id ELSE a.company_id END", sql);
        Assert.Contains("if (r.IsDBNull(18))", sql);
        Assert.Contains("SqlInteger.ReadInt64(r, 30) != SqlInteger.ReadInt64(r, 17)", sql);
        foreach (var file in new[] { "KpExcelForms.cs", "KpPdfForms.cs" })
            Assert.Matches(@"SqlServerKpRequisites\.PrintTitle\(\s*header\.Kind, header\.Number, header\.Date, requisites\)",
                Source("src/GmcSmeta.App/" + file));
    }

    private static string Source(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }
}
