namespace GmcSmeta.Core.Tests;

public sealed class AgreementCreationSourceTests
{
    [Fact]
    public void DefaultsAreReadFromFreshMetadataAndOnlyAppliedToNewAnnex()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ContractDialog.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var flow = File.ReadAllText(Path.Combine(app, "MainWindow.SqlServer.cs"));
        var dialog = File.ReadAllText(Path.Combine(app, "ContractDialog.xaml.cs"));
        Assert.Contains("Workspace.ReadObjectDocumentMetadata(_serverConn, objectId)", flow);
        Assert.Contains("baseId is null && copyFrom is null ? AgreementPresentation.Resolve(metadata) : null", flow);
        Assert.Contains("revision != SqlServerDatabase.Revision(_serverConn)", flow);
        Assert.Contains("private bool CanApplyAgreementDefaults => SelectedKind() == \"main\" && _agreement is not null && !_explicitLegalCards;", dialog);
        Assert.Contains("AgreementDefaultsButton.Visibility = CanApplyAgreementDefaults", dialog);
        Assert.Contains("if (!CanApplyAgreementDefaults || _agreement is not { } agreement) return;", dialog);
        Assert.Contains("NumberBox.Text = agreement.Number;", dialog);
        Assert.Contains("DateBox.Text = agreement.Date;", dialog);
        Assert.Contains("CompanyCombo.SelectedItem = company;", dialog);
        Assert.Contains("sourceIdForCompany = baseId ?? copyFrom", flow);
        Assert.Contains("makeContract && info.Kind == \"kp\" ? AgreementPresentation.Resolve(metadata) : null", flow);
        Assert.Contains("if (_isNew) ApplyCompanyVat();", dialog);
        var legal = File.ReadAllText(Path.Combine(app, "ContractDialog.Legal.cs"));
        Assert.Contains("else LegalAgreementCombo.SelectedIndex = -1;", legal);
        var configure = legal.IndexOf("internal void ConfigureAgreements", StringComparison.Ordinal);
        var empty = legal.IndexOf("if (cards.Count == 0) return;", configure, StringComparison.Ordinal);
        var explicitCards = legal.IndexOf("_explicitLegalCards = true;", empty, StringComparison.Ordinal);
        var sync = legal.IndexOf("SyncKind();", explicitCards, StringComparison.Ordinal);
        Assert.True(configure >= 0 && empty > configure && explicitCards > empty && sync > explicitCards);
        Assert.DoesNotContain("cards.Count == 1", legal);
        Assert.Contains("LegalAgreementCombo.SelectedValue is not long", dialog);
        var cardMarkup = File.ReadAllText(Path.Combine(app, "AgreementCardView.xaml"));
        var dialogMarkup = File.ReadAllText(Path.Combine(app, "ContractDialog.xaml"));
        var excel = File.ReadAllText(Path.Combine(app, "ExcelImportPreviewWindow.cs"));
        var search = File.ReadAllText(Path.Combine(app, "MainWindow.CardPositionSearch.cs"));
        Assert.Contains("""x:Name="LegalSelector" DisplayMemberPath="SelectionCaption" SelectedValuePath="Id" """.TrimEnd(), cardMarkup);
        Assert.Contains("""x:Name="LegalAgreementCombo" TabIndex="0" DisplayMemberPath="SelectionCaption" SelectedValuePath="Id" """.TrimEnd(), dialogMarkup);
        Assert.Contains("DisplayMemberPath = nameof(ExcelImportLegalTarget.SelectionCaption)", excel);
        Assert.Contains("AgreementId = r.Kind == \"main\" ? (_legalAgreement.SelectedItem as ExcelImportLegalTarget)?.Id : null", excel);
        Assert.Contains("WorkspaceSearchPolicy.AgreementFilterTitle(g.Key,", search);
        Assert.Contains("CardSearchAgreement.Visibility = groups.Length > 1 ? Visibility.Visible : Visibility.Collapsed", search);
        Assert.Contains("CardSearchAgreement.SelectedIndex = groups.Length == 1 ? 0 : -1", search);
    }

    [Fact]
    public void ExcelDsRequiresExplicitBaseAndEditorKeepsCurrentSnapshotTitle()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ExcelImportPreviewWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var preview = File.ReadAllText(Path.Combine(app, "ExcelImportPreviewWindow.cs"));
        Assert.Contains("new(\"main\", \"Приложение\")", preview);
        Assert.Contains("_baseDocs.SelectedIndex = -1;", preview);
        Assert.DoesNotContain("_baseDocs.SelectedIndex = 0", preview);
        Assert.Contains("c.Kind == \"dop\" && c.BaseContractId is null", preview);
        Assert.Contains("SelectedBaseCompany()", preview);
        Assert.Contains("ApplyAgreementDefaults()", preview);
        Assert.Contains("_annexCompany.SelectedIndex = -1;", preview);
        var editor = File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs"));
        Assert.Contains("EstimateVisualPolicy.HeaderText(est.Title, est.AnnexDisplayTitle,", editor);
        Assert.Contains("TitleText.Text = metadata.IsStage", editor);
        Assert.Contains("? StageMutationPolicy.DisplayTitle(metadata, stageParent)", editor);
        Assert.Contains(": header.Title;", editor);
        Assert.Contains("TitleText.ToolTip = $\"{(metadata.IsStage ? TitleText.Text : header.FullTitle)}", editor);
        var ks = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.xaml.cs"));
        Assert.Contains("SumTotalCaption.Text = \"Сдано по смете\";", ks);
        Assert.Contains("Totals.ReadOneWithRules(conn, contractId, token)", ks);
    }
}
