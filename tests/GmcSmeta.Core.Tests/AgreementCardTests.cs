using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementCardTests
{
    [Fact]
    public void CardFilterUsesCalendarDateWithoutInternalKey()
    {
        Assert.Equal("Договор № 29-01 от 29.01.2025",
            WorkspaceSearchPolicy.AgreementFilterTitle(9, "29-01", "2025-01-29 00:00:00"));
    }

    private static SqlServerKsRequisites.Values Print() =>
        new(12, "Договор", "Заказчик", "Стройка", "Организация", "Директор", "Иванов",
            "", "", "", "", "Монтаж", "27.11.2026", "");

    [Fact]
    public void SharedFieldsValidateWithoutAnAnnex()
    {
        SqlServerWorkspace.ValidateSharedPrint(12, Print());
        SqlServerWorkspace.ValidateSharedPrint(12, Print() with { WorksStart = "" });
    }

    [Fact]
    public void RejectsWrongCardLocalSitePartAndInvalidDate()
    {
        Assert.Throws<ArgumentException>(() => SqlServerWorkspace.ValidateSharedPrint(13, Print()));
        Assert.Throws<ArgumentException>(() => SqlServerWorkspace.ValidateSharedPrint(12, Print() with { SitePart = "Корпус 1" }));
        Assert.Throws<ArgumentException>(() => SqlServerWorkspace.ValidateSharedPrint(12, Print() with { WorksStart = "31.02.2026" }));
        Assert.Throws<ArgumentException>(() => SqlServerWorkspace.ValidateSharedPrint(12, Print() with { CustomerFull = new string('a', 2001) }));
    }

    [Theory]
    [InlineData("Server=localhost;Database=master;Integrated Security=true")]
    [InlineData("Server=localhost;Database=Cutover_Test;Integrated Security=true")]
    public void SaveNeverOpensNonPilotDatabase(string connection) =>
        Assert.Throws<InvalidOperationException>(() => SqlServerWorkspace.SaveAgreementCard(
            connection, 12, new ObjectProperties("Договор"), Print(), "revision"));

    [Fact]
    public void LegalCardsWithSameNumberAndDateHaveDistinctCaptions()
    {
        var first = new SqlServerAgreements.Values(1, 12, "7", "27.11.2026", 2,
            "", "", "", "", "", "", Print());
        var second = first with { Id = 2 };
        Assert.Equal(first.Caption, second.Caption); // Preserve ordinary printable/legacy captions.
        Assert.NotEqual(first.SelectionCaption, second.SelectionCaption);
        Assert.EndsWith(" · ID 1", first.SelectionCaption);
        Assert.EndsWith(" · ID 2", second.SelectionCaption);
        Assert.Equal(WorkspaceSearchPolicy.AgreementSelectionTitle(first.Id, first.Number, first.Date), first.SelectionCaption);
        var excel = new ExcelImportLegalTarget(first.Id, first.ObjectId, first.Number, first.Date, first.CompanyId, false);
        Assert.Equal(first.SelectionCaption, excel.SelectionCaption);
        Assert.Equal(excel.Caption, (excel with { Id = 2 }).Caption);
        Assert.NotEqual(excel.SelectionCaption, (excel with { Id = 2 }).SelectionCaption);
    }

    [Fact]
    public void SearchDistinguishesLegalCardsWithIdenticalVisibleRequisites()
    {
        var first = SqlServerWorkspaceNavigation.AgreementSearchTitle(1, "7", "27.11.2026", "Монтаж");
        var second = SqlServerWorkspaceNavigation.AgreementSearchTitle(2, "7", "27.11.2026", "Монтаж");
        Assert.Equal(first, second);
    }

    [Fact]
    public void InitialCardSelectionNeverGuessesBetweenLegalCards()
    {
        var first = new SqlServerAgreements.Values(1, 12, "7", "27.11.2026", 2,
            "", "", "", "", "", "", Print());
        var second = first with { Id = 2 };
        Assert.Null(SqlServerWorkspace.SelectLegalCard(new[] { first, second }, null));
        Assert.Equal(first, SqlServerWorkspace.SelectLegalCard(new[] { first }, null));
        Assert.Equal(second, SqlServerWorkspace.SelectLegalCard(new[] { first, second }, 2));
        // Explicit new card (ID 0) never selects a copy source, even
        // when there is exactly one existing legal agreement.
        Assert.Null(SqlServerWorkspace.SelectLegalCard(Array.Empty<SqlServerAgreements.Values>(), 0));
        Assert.Null(SqlServerWorkspace.SelectLegalCard(new[] { first }, 0));
        Assert.Null(SqlServerWorkspace.SelectLegalCard(new[] { first, second }, 0));
        Assert.Throws<InvalidOperationException>(() => SqlServerWorkspace.SelectLegalCard(new[] { first, second }, 99));
    }

    [Fact]
    public void Scoped_card_keeps_the_published_application_grid_available_for_read_only_use()
    {
        var markup = System.Xml.Linq.XDocument.Parse(AppResourceSource.ReadSource("AgreementCardView.xaml"));
        System.Xml.Linq.XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        System.Xml.Linq.XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(markup.Descendants(ui + "DataGrid"),
            element => (string?)element.Attribute(xaml + "Name") == "SourceGrid");
        Assert.Equal("True", (string?)grid.Attribute("IsReadOnly"));
        Assert.Equal("False", (string?)grid.Attribute("CanUserAddRows"));
        Assert.Equal("False", (string?)grid.Attribute("CanUserDeleteRows"));
        Assert.Null(grid.Attribute("IsEnabled"));
        var card = AppResourceSource.ReadSource("AgreementCardView.xaml.cs");
        Assert.DoesNotContain("SourceGrid.IsEnabled = false", card);
        var bind = card.IndexOf("SourceGrid.ItemsSource = snapshot.Documents;", StringComparison.Ordinal);
        var ready = card.IndexOf("Fields.IsEnabled = true;", bind, StringComparison.Ordinal);
        Assert.True(bind > 0 && ready > bind);
        Assert.Contains("if (!Current()) return false;", card[bind..ready]);
    }

    [Fact]
    public void Scoped_card_builds_no_legacy_edit_cells_for_the_application_grid()
    {
        var markup = AppResourceSource.ReadSource("AgreementCardView.xaml");
        var card = AppResourceSource.ReadSource("AgreementCardView.xaml.cs");
        var initialize = card.IndexOf("InitializeComponent();", StringComparison.Ordinal);
        var unload = card.IndexOf("Unloaded +=", initialize, StringComparison.Ordinal);
        var scoped = card[initialize..unload];
        Assert.Contains("if (_scopedNonce is not null)", scoped);
        Assert.Contains("SourceGrid.Columns.Remove(EditSourceDocumentColumn);", scoped);
        Assert.Contains("x:Name=\"EditSourceDocumentColumn\"", markup);
        Assert.Contains("Click=\"EditDocument_Click\"", markup);
        var handler = card[card.IndexOf("private void EditDocument_Click", StringComparison.Ordinal)..];
        Assert.Contains("if (!LegacyCardCurrent()", handler);
    }

    [Fact]
    public void EmbeddedPageAndKsReadTheSameSharedObjectFields()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AgreementCardView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var db = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var flow = File.ReadAllText(Path.Combine(app, "MainWindow.SqlServer.cs"));
        Assert.Contains("OpenAgreementCard(target);", flow);
        var view = File.ReadAllText(Path.Combine(app, "MainWindow.AgreementCard.cs"));
        Assert.Contains("ShowPage(page);", view);
        Assert.DoesNotContain("ShowDialog", view);
        Assert.Contains("EditSqlServerContractProperties(doc, makeContract: false);", view);
        var markup = File.ReadAllText(Path.Combine(app, "AgreementCardView.xaml"));
        Assert.Contains("Название объекта (в дереве)", markup);
        Assert.Contains("x:Name=\"AgreementNumberBox\" IsReadOnly=\"True\"", markup);
        Assert.Contains("x:Name=\"AgreementDateBox\" IsReadOnly=\"True\"", markup);
        Assert.Contains("x:Name=\"CompanyBox\" IsReadOnly=\"True\"", markup);
        Assert.Contains("x:Name=\"SourceGrid\"", markup);
        var write = File.ReadAllText(Path.Combine(db, "SqlServerWorkspace.AgreementCard.cs"));
        Assert.Contains("CheckRevision(conn, tx, expectedRevision);", write);
        Assert.Contains("UPDATE dbo.objects SET", write);
        Assert.DoesNotContain("UPDATE dbo.contracts", write);
        Assert.Contains("var legacyPrintFields = legal is null", write);
        Assert.Contains("return savedLegalId;", write);
        var page = File.ReadAllText(Path.Combine(app, "AgreementCardView.xaml.cs"));
        Assert.Contains("await LoadCard(savedLegalId)", page);
        // Normal load and PDF readback now share the same admission policy.
        var canSave = page[page.IndexOf("private bool CanSaveCard", StringComparison.Ordinal)..
            page.IndexOf("private bool CanEditOwnedSubject", StringComparison.Ordinal)];
        Assert.Contains("!snapshot.RequiresLegalSelection && (LegacyCardCurrent() || CanEditOwnedSubject(snapshot, resolvedPdf) ||", canSave);
        Assert.Contains("CanEditOwnedAddress(snapshot, resolvedPdf) || CanEditCompany(snapshot, resolvedPdf) || CanEditOwnedDate(snapshot,resolvedPdf));", canSave);
        Assert.Contains("SaveButton.IsEnabled = CanSaveCard(snapshot);", page);
        Assert.Contains("CanEditOwnedField(snapshot,snapshot.OwnedSubjectBasis,resolvedPdf) && LegalSelectionCurrent(snapshot);", page);
        Assert.Contains("LegalSubjectBox.IsReadOnly = _snapshot is not", page);
        Assert.Contains("_legacyAdmission?.Invoke() == true", page);
        Assert.Contains("if (!CardVisitCurrent(visit) || _saving || _loadingCard", page);
        Assert.Contains("if (!CardVisitCurrent(visit) || !ReferenceEquals(snapshot, _snapshot)) return;", page);
        var shell = File.ReadAllText(Path.Combine(app, "MainWindow.AgreementCard.cs"));
        Assert.Contains("legacyAdmission: () =>", shell);
        Assert.Contains("!_startupClosed && SqlWritesEnabled && _sqlConnectionString == connection", shell);
        Assert.Contains("ReferenceEquals(PageHost.Content, page)", shell);
        Assert.Contains("SetSelectionOnly(snapshot.RequiresLegalSelection);", page);
        var read = File.ReadAllText(Path.Combine(db, "SqlServerKsRequisites.cs"));
        Assert.Contains("FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id", read);
        Assert.Contains("customer_full,site_full,cust_org,cust_post,cust_name", read);
        Assert.Contains("SqlServerWorkspace.RequirePilotDatabase(connectionString);", read);
        Assert.Contains("Нет действующей привязки юридического договора", read);
        Assert.Contains("UPDATE dbo.objects SET site_full=@site WHERE id=@id", read);
        Assert.Contains("if (legal is not null)", read);
    }
}
