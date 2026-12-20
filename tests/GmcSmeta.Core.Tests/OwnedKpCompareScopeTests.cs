using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OwnedKpCompareScopeTests
{
    [Fact]
    public void OrdinaryComparisonDoesNotRequireWriteRightsOrAdmitLegalOrArchivedCards()
    {
        DocRow kp = new(7, 42, "kp", "КП", "КП №7", "Вентиляция", "7", "", true, 0, 0, 0, 0)
        {
            CompanyId = 12,
            LegalIdentity = new(null, false, "", "", null, "")
        };
        Assert.True(SqlServerCompare.IsOrdinaryKp(kp)); // locked is still readable
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { ObjectId = 0 }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { Kind = "main" }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { StageOf = 6 }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { StageRest = true }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { BaseContractId = 2 }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { KpArchivedOn = "2026-12-19" }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { LegalIdentity = null }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { LegalIdentity = new(18, true, "К", "", 12, "") }));
        Assert.False(SqlServerCompare.IsOrdinaryKp(kp with { LegalIdentity = new(null, false, "", "", null, "A") }));
    }

    [Fact]
    public void ApplicationReadComparisonKeepsTheExactActiveAgreementAndSameObject()
    {
        DocRow source = new(7, 42, "main", "Приложение", "Приложение №7", "Вентиляция", "7", "", true, 0, 0, 0, 0)
        {
            LegalIdentity = new(18, true, "К", "", 12, "7")
        };
        var other = source with { Id = 8 };
        Assert.True(SqlServerCompare.IsOwnedApplication(source)); // signed is still readable
        Assert.True(SqlServerCompare.IsOwnedComparisonCandidate(source, other));
        Assert.True(SqlServerCompare.IsOwnedComparisonCandidate(source, other with
            { Kind = "kp", LegalIdentity = new(null, false, "", "", null, "") }));
        Assert.False(SqlServerCompare.IsOwnedComparisonCandidate(source, other with { ObjectId = 43 }));
        Assert.False(SqlServerCompare.IsOwnedComparisonCandidate(source,
            other with { LegalIdentity = source.LegalIdentity! with { AgreementId = 19 } }));
        Assert.False(SqlServerCompare.IsOwnedComparisonCandidate(source,
            other with { LegalIdentity = source.LegalIdentity! with { ActiveCard = false } }));
        Assert.False(SqlServerCompare.IsOwnedComparisonCandidate(source, other with { StageOf = 7 }));
        Assert.False(SqlServerCompare.IsOwnedComparisonCandidate(source, other with { StageRest = true }));
        Assert.False(SqlServerCompare.IsOwnedComparisonCandidate(source, other with { Kind = "dop" }));
        Assert.True(SqlServerCompare.IsOwnedComparisonCandidate(source, other with { Kind = "dop", BaseContractId = 7 }));
    }

    [Fact]
    public void MenuPairUsesOpenShellVisitAndBothReadbackAndExportRecheckScopedShape()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.SqlServer.cs");
        var editor = AppResourceSource.ReadSource("EstimateView.Header.cs");
        var actions = AppResourceSource.ReadSource("EstimateView.DocumentActions.cs");
        var dialog = AppResourceSource.ReadSource("CompareDialog.xaml.cs");
        Assert.Contains("main.CanOfferOwnedEstimateComparison(document, this)", actions);
        Assert.Contains("visit == _scopedEstimateVisit", editor);
        Assert.Contains("main.IsCurrentEstimatePage(doc.Id, doc.ObjectId, this)", editor);
        Assert.Contains("SqlServerCompare.IsOrdinaryKp(doc)", shell);
        Assert.Contains("!ordinaryKpOnly || SqlServerCompare.IsOwnedComparisonCandidate(doc, candidate)", shell);
        Assert.Contains("docs.Any(d => d.Id == a) && docs.Any(d => d.Id == b)", shell);
        Assert.Contains("scopedOwner.Unloaded += RetireComparison", shell);
        Assert.Contains("finally { scopedOwner.Unloaded -= RetireComparison; }", shell);
        Assert.Contains("a.Id, b.Id, displayed, token, _ordinaryOwnedKpOnly", dialog);
        Assert.Contains("res, cursor, kinds, token, _ordinaryOwnedKpOnly", dialog);
        Assert.Contains("token, _ordinaryOwnedKpOnly, _applicationOrigin", dialog);
        var sql = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db", "SqlServerCompare.cs"));
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, id, ct, tx)", sql);
        Assert.Contains("origin.LegalIdentity != current.LegalIdentity", sql);
        Assert.Contains("!IsOwnedComparisonCandidate(current, left) || !IsOwnedComparisonCandidate(current, right)", sql);
        Assert.Contains("o.id=@object AND o.archived=0", SqlServerCompare.ApplicationOwnedPairFilter);
        var filter = SqlServerCompare.OrdinaryOwnedPairFilter;
        Assert.Contains("stage_of IS NULL AND stage_rest=0 AND base_contract_id IS NULL", filter);
        Assert.Contains("agreement_id IS NULL", filter);
        Assert.Contains("o.id=@object AND o.archived=0", filter);
        Assert.Contains("gmc_kp_archived:", filter);
        Assert.Contains("agreement_migration_links", filter);
        Assert.DoesNotContain("meta.rev", filter);
    }
}
