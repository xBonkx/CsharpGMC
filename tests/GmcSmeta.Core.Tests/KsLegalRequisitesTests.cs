using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsLegalRequisitesTests
{
    [Fact]
    public void DsUsesBaseAgreementDateAndContractorAndKeepsOwnSupplement()
    {
        var p = Fixture();
        var legal = KsLegalRequisites.ForDocument(p, 2);
        Assert.Equal("Д-42", legal.Number);
        Assert.Equal("23.01.2025", legal.Date);
        Assert.Equal("ООО Подрядчик", legal.Contractor.LegalName);
        var ds = KsLegalRequisites.ForAct(p, p.Report.Acts[0]);
        Assert.Equal(new KsLegalRequisites.Supplement("4", "11.08.2026"), ds);
    }

    [Fact]
    public void ExplicitActSupplementOverridesDocumentAndExtraLinesArePreserved()
    {
        var p = Fixture();
        var act = p.Report.Acts[0] with { DsNo = "№ 5", DsDate = "2026-09-09", DsExtra = "Первое основание\r\nВторое основание\nПервое основание" };
        var supplements = KsLegalRequisites.ForActSupplements(p, act);
        Assert.Equal(new[] { "№5 от 09.09.2026", "Первое основание", "Второе основание" }, supplements.Select(s => s.Label));
    }

    [Fact]
    public void MissingBaseIsNeverReplacedWithFirstMain()
    {
        var p = Fixture();
        var ds = p.Scope.Documents[1] with { BaseContractId = 999 };
        p = p with { Scope = p.Scope with { Documents = new[] { p.Scope.Documents[0], ds } } };
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.ForDocument(p, 2));
    }

    [Fact]
    public void UnlinkedDsRequiresExactlyOneMain()
    {
        var p = Fixture();
        var ds = p.Scope.Documents[1] with { BaseContractId = null };
        p = p with { Scope = p.Scope with { Documents = new[] { p.Scope.Documents[0], ds } } };
        Assert.Equal("23.01.2025", KsLegalRequisites.ForDocument(p, 2).Date);
        p = p with { Scope = p.Scope with { Documents = p.Scope.Documents.Append(p.Scope.Documents[0] with { Id = 3 }).ToArray() } };
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.ForDocument(p, 2));
    }

    [Fact]
    public void SummaryRejectsConflictingMainDatesWithoutChangingScope()
    {
        var p = Fixture();
        var other = p.Scope.Documents[0] with { Id = 3 };
        var contractors = p.Contractors.ToDictionary(x => x.Key, x => x.Value);
        contractors[3] = contractors[1] with { DocumentId = 3, ContractDate = "24.01.2025" };
        p = p with { Scope = p.Scope with { Documents = p.Scope.Documents.Append(other).ToArray() }, Contractors = contractors,
            Report = p.Report with { Acts = p.Report.Acts.Append(p.Report.Acts[0] with { Id = 2, ContractId = 3 }).ToArray() } };
        var ids = p.Scope.Documents.Select(d => d.Id).ToArray();
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.ForSummary(p));
        Assert.Equal(ids, p.Scope.Documents.Select(d => d.Id));
    }

    [Fact]
    public void InvalidLegalDateIsNotPrintedAsDsDate()
    {
        var p = Fixture();
        var contractors = p.Contractors.ToDictionary(x => x.Key, x => x.Value);
        contractors[1] = contractors[1] with { ContractDate = "31.02.2025" };
        p = p with { Contractors = contractors };
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.ForDocument(p, 2));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void PreviousForeignOrUnlinkedGroupBlocksOnlyGroupedPrint(
        bool grouped, bool missingLink, bool allowed)
    {
        var p = Fixture();
        var current = p.Report.Acts[0] with { Number = "2" };
        var previous = current with { Id = 9, ContractId = 1, Number = "1", Date = current.Date.AddDays(-1) };
        var scope = p.Scope with { Acts = new[] { previous, current } };
        var legal = PrintAgreements(p);
        if (missingLink) legal.Remove(1);
        var report = grouped ? KsGroupReport.Calculate(scope, "2") : KsGroupReport.CalculateSingle(scope, current.Id);
        if (allowed)
            Assert.Equal(102L, KsLegalRequisites.RequirePrintAgreement(scope, report, legal, grouped));
        else
            Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.RequirePrintAgreement(scope, report, legal, grouped));
    }

    [Fact]
    public void GroupedPrintAllowsPriorAnnexOfSameLegalAgreement()
    {
        var p = Fixture();
        var current = p.Report.Acts[0] with { Number = "2" };
        var previous = current with { Id = 9, ContractId = 1, Number = "1", Date = current.Date.AddDays(-1) };
        var scope = p.Scope with { Acts = new[] { previous, current } };
        var legal = PrintAgreements(p);
        legal[1] = legal[1] with { SourceId = legal[2].SourceId };
        var report = KsGroupReport.Calculate(scope, "2", selectedDocumentOnly: true);
        Assert.Equal(102L, KsLegalRequisites.RequirePrintAgreement(scope, report, legal, true));
        Assert.Single(report.Previous);
    }

    [Fact]
    public void GroupedPrintAllowsFutureForeignActButRejectsItsOwnGroup()
    {
        var p = Fixture();
        var current = p.Report.Acts[0];
        var future = current with { Id = 9, ContractId = 1, Number = "2", Date = current.Date.AddDays(1) };
        var scope = p.Scope with { Acts = new[] { current, future } };
        var legal = PrintAgreements(p);
        Assert.Equal(102L, KsLegalRequisites.RequirePrintAgreement(scope,
            KsGroupReport.Calculate(scope, "1"), legal, true));
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.RequirePrintAgreement(scope,
            KsGroupReport.Calculate(scope, "2"), legal, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImportedOpeningRejectsAmbiguousLegalOwnership(bool grouped)
    {
        var p = Fixture();
        var current = p.Report.Acts[0];
        var scope = p.Scope with { Opening = new Ks3OpeningBalance(current.Date.AddDays(-1), 100m) };
        var legal = PrintAgreements(p);
        var report = grouped ? KsGroupReport.Calculate(scope, "1") : KsGroupReport.CalculateSingle(scope, current.Id);
        Assert.True(report.GrossCumulative);
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.RequirePrintAgreement(scope, report, legal, grouped));
        legal[1] = legal[1] with { SourceId = legal[2].SourceId };
        Assert.Equal(102L, KsLegalRequisites.RequirePrintAgreement(scope, report, legal, grouped));
        Assert.Equal(100m, report.SinceStartNet - report.PeriodGross);
    }

    [Fact]
    public void OpeningBeforeItsEffectiveDateDoesNotBlockNormalSingleReport()
    {
        var p = Fixture();
        var current = p.Report.Acts[0];
        var scope = p.Scope with { Opening = new Ks3OpeningBalance(current.Date, 100m) };
        var report = KsGroupReport.CalculateSingle(scope, current.Id);
        Assert.False(report.GrossCumulative);
        Assert.Equal(102L, KsLegalRequisites.RequirePrintAgreement(scope, report, PrintAgreements(p), false));
    }

    [Fact]
    public void MissingSelectedLinkBlocksPrintEvenWhenCurrentActHasLegalRequisites()
    {
        var p = Fixture();
        var legal = PrintAgreements(p);
        legal.Remove(2);
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.RequirePrintAgreement(p.Scope, p.Report, legal, true));
    }

    [Theory]
    [InlineData(101L, true)]
    [InlineData(102L, false)]
    [InlineData(0L, false)]
    public void OverviewRequiresAllDocumentsEvenWithoutActs(long otherLegalId, bool allowed)
    {
        var p = Fixture();
        var mapping = new Dictionary<long, long> { [2] = 101 };
        if (otherLegalId != 0) mapping[1] = otherLegalId;
        if (allowed)
            KsLegalScopePolicy.RequireOverview(p.Scope, mapping);
        else
            Assert.Throws<InvalidOperationException>(() => KsLegalScopePolicy.RequireOverview(p.Scope, mapping));
    }

    [Fact]
    public void OverviewCannotBypassMissingSelectedMappingOnEmptyScope()
    {
        var p = Fixture();
        var scope = p.Scope with { Acts = Array.Empty<SqlServerActs.ActInfo>() };
        Assert.Throws<InvalidOperationException>(() =>
            KsLegalScopePolicy.RequireOverview(scope, new Dictionary<long, long>()));
    }

    [Fact]
    public void OverviewRejectsActWithUnexpectedDocumentEvenWhenAllDocumentsMatch()
    {
        var p = Fixture();
        var scope = p.Scope with { Acts = new[] { p.Report.Acts[0] with { ContractId = 999 } } };
        Assert.Throws<InvalidOperationException>(() =>
            KsLegalScopePolicy.RequireOverview(scope, new Dictionary<long, long> { [1] = 101, [2] = 101 }));
    }

    [Fact]
    public void FinancialPreviewUsesSameGuardAsPrintForAmbiguousOpening()
    {
        var p = Fixture();
        var act = p.Report.Acts[0];
        var scope = p.Scope with { Opening = new Ks3OpeningBalance(act.Date.AddDays(-1), 100m) };
        var report = KsGroupReport.CalculateSingle(scope, act.Id);
        var print = PrintAgreements(p);
        var ownership = print.ToDictionary(pair => pair.Key, pair => pair.Value.SourceId);
        Assert.Throws<InvalidOperationException>(() => KsLegalScopePolicy.RequireReport(scope, report, ownership, false));
        Assert.Throws<InvalidOperationException>(() => KsLegalRequisites.RequirePrintAgreement(scope, report, print, false));
        ownership[1] = ownership[2];
        print[1] = print[1] with { SourceId = print[2].SourceId };
        Assert.Equal(KsLegalRequisites.RequirePrintAgreement(scope, report, print, false),
            KsLegalScopePolicy.RequireReport(scope, report, ownership, false));
    }

    [Fact]
    public void MissingSameAgreementAnnexBlocksOverviewAndGroupedButNotSingleWithoutOpening()
    {
        var p = Fixture();
        var mapping = new Dictionary<long, long> { [1] = 101, [2] = 101, [3] = 101 };
        Assert.Throws<InvalidOperationException>(() => KsLegalScopePolicy.RequireOverview(p.Scope, mapping));
        Assert.Throws<InvalidOperationException>(() => KsLegalScopePolicy.RequireReport(p.Scope, p.Report, mapping, true));
        Assert.Equal(101L, KsLegalScopePolicy.RequireReport(p.Scope,
            KsGroupReport.CalculateSingle(p.Scope, p.Report.Acts[0].Id), mapping, false));
        mapping[3] = 202;
        KsLegalScopePolicy.RequireOverview(p.Scope, mapping);
        Assert.Equal(101L, KsLegalScopePolicy.RequireReport(p.Scope, p.Report, mapping, true));
    }

    [Fact]
    public void OmittedAnnexBlocksSingleWithHistoricalOpening()
    {
        var p = Fixture();
        var act = p.Report.Acts[0];
        var scope = p.Scope with { Opening = new Ks3OpeningBalance(act.Date.AddDays(-1), 100m) };
        var mapping = new Dictionary<long, long> { [1] = 101, [2] = 101, [3] = 101 };
        var report = KsGroupReport.CalculateSingle(scope, act.Id);
        Assert.True(report.GrossCumulative);
        Assert.Throws<InvalidOperationException>(() => KsLegalScopePolicy.RequireReport(scope, report, mapping, false));
    }

    [Fact]
    public void ExportWarningsUsePrintSnapshotAndDoNotRequireOptionalSecondSigner()
    {
        var p = Fixture();
        var missing = KsExportRequisitesAudit.Missing(p);
        Assert.Contains("Заказчик: полное наименование и адрес", missing);
        Assert.Contains("Заказчик: ФИО подписанта", missing);
        Assert.DoesNotContain(missing, s => s.StartsWith("Второй подписант:"));
        Assert.DoesNotContain(missing, s => s.StartsWith("Подрядчик:"));
        var r = p.Requisites with { CustomerFull = "ООО Заказчик, адрес", CustomerOrganization = "ООО Заказчик",
            CustomerPosition = "Директор", CustomerName = "Иванов И.И." };
        Assert.Empty(KsExportRequisitesAudit.Missing(p with { Requisites = r }));
        Assert.Contains("Второй подписант: ФИО", KsExportRequisitesAudit.Missing(p with
            { Requisites = r with { SecondRole = "Техзаказчик" } }));
        var contractors = p.Contractors.ToDictionary(x => x.Key, x => x.Value);
        contractors[1] = contractors[1] with { SignerName = "" };
        Assert.Contains("Подрядчик: ФИО подписанта",
            KsExportRequisitesAudit.Missing(p with { Requisites = r, Contractors = contractors }));
    }

    [Theory]
    [InlineData(1L, "ООО «КОНСОЛЬ»", "ООО «ГМЦ СТРОЙ»")]
    [InlineData(2L, "ООО «ГМЦ СТРОЙ»", "ООО «КОНСОЛЬ»")]
    public void LegalCompanyIdWinsOverStaleContractorText(long companyId, string expected, string stale)
    {
        var p = Fixture();
        var companies = new Dictionary<long, SqlServerAgreements.Company>
        {
            [1] = new(1, "ООО «КОНСОЛЬ»", "ООО «КОНСОЛЬ», адрес 1", "Директор", "Подписант 1"),
            [2] = new(2, "ООО «ГМЦ СТРОЙ»", "ООО «ГМЦ СТРОЙ», адрес 2", "Директор", "Подписант 2")
        };
        var card = new SqlServerAgreements.Values(101, 10, "Д-42", "23.01.2025", companyId,
            "", "", "", stale, "Директор по договору", "Иванов И.И.", p.Requisites);
        var agreement = KsLegalRequisites.FromLegalCard(2, card, companies);
        Assert.Equal(expected, agreement.Contractor.CompanyName);
        Assert.StartsWith(expected, agreement.Contractor.LegalName);
        Assert.DoesNotContain(stale, agreement.Contractor.LegalName);
        Assert.Equal("Иванов И.И.", agreement.Contractor.SignerName);
        Assert.Equal("Д-42", agreement.Number);
        Assert.Equal(101L, agreement.SourceId);
        var print = p with { LegalAgreements = new Dictionary<long, KsLegalRequisites.Agreement> { [2] = agreement } };
        Assert.Equal(agreement, KsLegalRequisites.ForSummary(print));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(999L)]
    public void MissingLegalCompanyNeverFallsBackToStaleContractor(long? companyId)
    {
        var p = Fixture();
        var card = new SqlServerAgreements.Values(101, 10, "Д-42", "23.01.2025", companyId,
            "", "", "", "Чужая организация", "Директор", "Иванов", p.Requisites);
        var agreement = KsLegalRequisites.FromLegalCard(2, card, new Dictionary<long, SqlServerAgreements.Company>());
        Assert.Equal("", agreement.Contractor.CompanyName);
        Assert.Equal("", agreement.Contractor.LegalName);
        Assert.Equal("", agreement.Contractor.SignerName);
        var print = p with { LegalAgreements = new Dictionary<long, KsLegalRequisites.Agreement> { [2] = agreement } };
        Assert.Contains("Подрядчик: организация", KsExportRequisitesAudit.Missing(print));
    }

    [Fact]
    public void BlankCompanyFullNameUsesOnlySelectedCompanyName()
    {
        var p = Fixture();
        var card = new SqlServerAgreements.Values(101, 10, "Д-42", "23.01.2025", 1,
            "", "", "", "Чужая организация", "", "", p.Requisites);
        var company = new SqlServerAgreements.Company(1, "ООО «КОНСОЛЬ»", " ", "Директор", "Иванов");
        var agreement = KsLegalRequisites.FromLegalCard(2, card,
            new Dictionary<long, SqlServerAgreements.Company> { [1] = company });
        Assert.Equal(company.Name, agreement.Contractor.LegalName);
        Assert.Empty(agreement.Contractor.SignerName);
    }

    [Fact]
    public void LegalPrintCompanyScopePreservesEveryCardsCompanyLookup()
    {
        var p = Fixture();
        var card = new SqlServerAgreements.Values(101, 10, "D-42", "23.01.2025", 1,
            "", "", "", "Stale", "Director", "Signer", p.Requisites);
        var cards = new[] { card, card with { Id = 102 }, card with { Id = 103, CompanyId = null },
            card with { Id = 104, CompanyId = 999 }, card with { Id = 105, CompanyId = -1 },
            card with { Id = 106, CompanyId = 2 } };
        var all = new[] { new SqlServerAgreements.Company(1, "A", "Full A", "", ""),
            new SqlServerAgreements.Company(2, "B", "", "", ""),
            new SqlServerAgreements.Company(-1, "Legacy C", "Full C", "", ""),
            new SqlServerAgreements.Company(3, "Foreign", "Other", "", ""),
            new SqlServerAgreements.Company(4, "Unused", "Other", "", "") }.ToDictionary(c => c.Id);
        var scope = SqlServerAgreements.LegalCompanyScope(cards);
        Assert.Equal(new long[] { 1, 999, -1, 2 }, scope);
        var scoped = all.Where(c => scope!.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value);
        Assert.Equal(5, all.Count);
        Assert.Equal(3, scoped.Count);
        Assert.Equal(cards.Select(c => KsLegalRequisites.FromLegalCard(c.Id, c, all)).ToArray(),
            cards.Select(c => KsLegalRequisites.FromLegalCard(c.Id, c, scoped)).ToArray());
        Assert.Equal("", KsLegalRequisites.FromLegalCard(103, cards[2], scoped).Contractor.CompanyName);
        Assert.Equal("", KsLegalRequisites.FromLegalCard(104, cards[3], scoped).Contractor.CompanyName);
        Assert.Equal("B", KsLegalRequisites.FromLegalCard(106, cards[5], scoped).Contractor.LegalName);
    }

    [Fact]
    public void LegalCompanyReadUsesBoundedParametersAndPreservesLegacyCommands()
    {
        using var conn = new Microsoft.Data.SqlClient.SqlConnection();
        const string select = "SELECT id,name,legal_full,signer_post,signer_name FROM dbo.companies ";
        using var scoped = SqlServerAgreements.CreateCompanyReadCommand(conn, null, companyIds: [4, -7, 999]);
        Assert.Equal(select + "WHERE id IN (@company0,@company1,@company2) ORDER BY [order],id", scoped.CommandText);
        Assert.Equal(new long[] { 4, -7, 999 }, scoped.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>()
            .Select(parameter => Assert.IsType<long>(parameter.Value)).ToArray());
        Assert.All(scoped.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>(), parameter =>
            Assert.Equal(System.Data.SqlDbType.BigInt, parameter.SqlDbType));
        using var full = SqlServerAgreements.CreateCompanyReadCommand(conn, null);
        Assert.Equal(select + "ORDER BY [order],id", full.CommandText);
        Assert.Empty(full.Parameters.Cast<object>());
        using var named = SqlServerAgreements.CreateCompanyReadCommand(conn, null, sortByName: true);
        Assert.Equal(select + "ORDER BY name,id", named.CommandText);
        using var locked = SqlServerAgreements.CreateCompanyReadCommand(conn, null, lockCompany: 5);
        Assert.Equal(select + "WITH(HOLDLOCK) WHERE id=@company", locked.CommandText);
        Assert.Equal(5L, Assert.IsType<long>(locked.Parameters["@company"].Value));
        Assert.Throws<ArgumentException>(() => SqlServerAgreements.CreateCompanyReadCommand(conn, null, companyIds: []));
        Assert.Throws<ArgumentException>(() => SqlServerAgreements.CreateCompanyReadCommand(conn, null, companyIds: [1, 1]));
        Assert.Throws<ArgumentException>(() => SqlServerAgreements.CreateCompanyReadCommand(conn, null, lockCompany: 1, companyIds: [1]));
    }

    [Fact]
    public void LegalCompanyScopeEmptyAndOverLimitKeepZeroOrOneReadCommand()
    {
        var p = Fixture();
        var card = new SqlServerAgreements.Values(101, 10, "D-42", "23.01.2025", null,
            "", "", "", "", "", "", p.Requisites);
        using var unopened = new Microsoft.Data.SqlClient.SqlConnection();
        Assert.Empty(SqlServerAgreements.LegalCompanyScope([card])!);
        Assert.Empty(SqlServerAgreements.CompaniesForLegalCards(unopened, null, [card], CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerAgreements.CompaniesForLegalCards(unopened, null, [card], cancelled.Token));
        var atLimit = Enumerable.Range(1, 512).Select(i => card with { Id = i, CompanyId = i }).ToArray();
        var ids = SqlServerAgreements.LegalCompanyScope(atLimit);
        Assert.Equal(512, ids!.Length);
        using var bounded = SqlServerAgreements.CreateCompanyReadCommand(unopened, null, companyIds: ids);
        Assert.Equal(512, bounded.Parameters.Count);
        IEnumerable<SqlServerAgreements.Values> Oversized()
        {
            foreach (var item in atLimit) yield return item;
            yield return card with { Id = 513, CompanyId = 513 };
            throw new InvalidOperationException("Full fallback needs no further distinct IDs.");
        }
        Assert.Null(SqlServerAgreements.LegalCompanyScope(Oversized()));
        Assert.Throws<ArgumentException>(() => SqlServerAgreements.CreateCompanyReadCommand(unopened, null,
            companyIds: Enumerable.Range(1, 513).Select(i => (long)i).ToArray()));
    }

    [Fact]
    public void ExportCanOfferSignerOnlyForTheExactSingleUnsignedDocumentAndCurrentGeneration()
    {
        var seed = Fixture();
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 0, 3);
        var own = OwnedSingleExport(cursor);
        var act = own.Report.Acts[0];
        var scope = own.Scope;
        long? Target(SqlServerKsPrintData.Package package) =>
            KsExportRequisitesAudit.OwnedSignerFillObject([package], 1, 101, cursor);
        Assert.Equal(10, Target(own));
        Assert.Null(Target(own with { ReadCursor = new(Guid.NewGuid(), 12, 0, 3) }));
        Assert.Null(Target(own with { ReadKinds = new HashSet<string>() }));
        Assert.Null(Target(own with { Scope = scope with { LegalAgreementId = 102 } }));
        Assert.Null(Target(own with { Scope = scope with { Documents = seed.Scope.Documents } }));
        Assert.Null(Target(own with { Scope = scope with { Acts = [act with { Signed = true }] } }));
        Assert.Null(Target(own with { Report = own.Report with { Acts = [act with { ContractId = 2 }] } }));
        Assert.Null(Target(own with { Requisites = own.Requisites with { CustomerName = "ФИО",
            CustomerPosition = "Должность", CustomerOrganization = "Организация" } }));
    }

    [Fact]
    public void ExportFillNeedsAnActuallyWritableMissingFieldAndDoesNotUseStaleText()
    {
        var shown = Fixture().Requisites with { CustomerName = "Иванов" };
        var basis = new SqlKsCustomerSignerCommand.Basis(Guid.NewGuid(), 1, shown.ObjectId, 101, "Д-42", "",
            "0000000000000001", "Иванов");
        Assert.False(KsExportRequisitesAudit.CanFillOwnedSigner(null, shown, shown));
        Assert.False(KsExportRequisitesAudit.CanFillOwnedSigner(basis, shown, shown));
        var exact = basis with { Position = new("", 255) };
        Assert.True(KsExportRequisitesAudit.CanFillOwnedSigner(exact, shown, shown));
        Assert.False(KsExportRequisitesAudit.CanFillOwnedSigner(exact, shown, shown with { CustomerPosition = "Директор" }));
        Assert.False(KsExportRequisitesAudit.CanFillOwnedSigner(exact with { ObjectId = 11 }, shown, shown));
    }

    [Fact]
    public void Ks3ReloadAcceptsFilledRequisitesOnlyInAFreshExactSingleActReport()
    {
        var epoch = Guid.NewGuid();
        var shown = OwnedSingleExport(new(epoch, 10, 0, 3));
        var editFloor = new SqlWriteFeedCursor(epoch, 12, 0, 3);
        var current = shown with { ReadCursor = new(epoch, 13, 0, 3),
            Requisites = shown.Requisites with { CustomerName = "Иванов" } };
        bool CanReload(SqlServerKsPrintData.Package candidate) =>
            KsExportRequisitesAudit.CanRefreshOwnedSingleActAfterSignerEdit(shown, candidate, editFloor);
        Assert.True(CanReload(current));
        Assert.False(CanReload(shown));
        Assert.False(CanReload(current with { ReadCursor = new(epoch, 11, 0, 3) }));
        Assert.False(CanReload(current with { ReadCursor = new(Guid.NewGuid(), 13, 0, 3) }));
        Assert.False(CanReload(current with { Report = current.Report with { Key = "Другая группа" } }));
        Assert.False(CanReload(current with { Scope = current.Scope with { LegalAgreementId = 102 } }));
        var act = current.Report.Acts[0];
        Assert.False(CanReload(current with { Report = current.Report with { Acts = [act with { Id = 22 }] } }));
        Assert.False(CanReload(current with { Report = current.Report with { Acts = [act, act with { Id = 22 }] } }));
        Assert.False(CanReload(current with { Report = current.Report with { Acts = [act with { Signed = true }] } }));
        Assert.False(CanReload(current with { Scope = current.Scope with { Documents = Fixture().Scope.Documents } }));
    }

    private static SqlServerKsPrintData.Package OwnedSingleExport(SqlWriteFeedCursor cursor)
    {
        var seed = Fixture();
        var act = seed.Report.Acts[0] with { ContractId = 1 };
        var scope = seed.Scope with
        {
            SelectedDocumentId = 1, LegalAgreementId = 101, Documents = [seed.Scope.Documents[0]], Acts = [act]
        };
        return seed with
        {
            Scope = scope, Report = KsGroupReport.CalculateSingle(scope, act.Id),
            ReadCursor = cursor, ReadKinds = new HashSet<string> { SqlKsCustomerSignerCommand.FixtureKind },
            LegalAgreements = PrintAgreements(seed)
        };
    }

    private static Dictionary<long, KsLegalRequisites.Agreement> PrintAgreements(SqlServerKsPrintData.Package p) =>
        new()
        {
            [1] = new(101, "Д-42", "23.01.2025", p.Contractors[1]),
            [2] = new(102, "Д-42", "23.01.2025", p.Contractors[1])
        };

    private static SqlServerKsPrintData.Package Fixture()
    {
        var main = new SqlServerKsContractScope.Document(1, 10, "main", "Д-42", "Приложение", null, "dns", 22m, "");
        var ds = main with { Id = 2, Kind = "dop", Number = "4", BaseContractId = 1 };
        var act = new SqlServerActs.ActInfo(1, "1", new DateTime(2026, 11, 27), null, null, false, 0, 0, 2);
        var scope = new SqlServerKsContractScope.Scope(2, "Д-42", new[] { main, ds }, new[] { act });
        var report = KsGroupReport.Calculate(scope, "1");
        var requisites = new SqlServerKsRequisites.Values(10, "Стройка", "", "Заказчик", "", "", "", "", "", "", "", "", "", "");
        return new(scope, report, requisites, Array.Empty<SqlServerKsPrintData.Line>(), new Dictionary<long, SqlServerKsPrintData.Contractor>
        {
            [1] = new(1, "2025-01-23 12:00:00", "Подрядчик", "ООО Подрядчик", "Директор", "Иванов"),
            [2] = new(2, "2026-08-11", "Другая компания ДС", "Другая компания ДС", "", "")
        });
    }
}
