namespace GmcSmeta.Core.Tests;

public sealed class ContractDialogVatInputSourceTests
{
    [Fact]
    public void ExistingDocumentKeepsUnassignedCompanyWhileNewDocumentGetsDefault()
    {
        var source = AppResourceSource.ReadSource("ContractDialog.xaml.cs");
        Assert.Contains("_isNew = false;", source);
        Assert.Contains("_isNew = true;", source);
        Assert.Contains("FillCompanies(companies, info.CompanyId);", source);
        Assert.Contains("FillCompanies(companies, defaultCompany);", source);
        Assert.Contains("if (_isNew && selected is null && current is null)", source);
        Assert.Contains("CompanyCombo.SelectedItem = selected ?? items[0];", source);
    }

    [Fact]
    public void ExistingDocumentRateIsRestoredForOriginalCompanyIncludingNull()
    {
        var source = AppResourceSource.ReadSource("ContractDialog.xaml.cs");
        Assert.Contains("_initialCompanyId = info.CompanyId;", source);
        Assert.Contains("_initialVatText = info.VatRate.ToString(", source);
        var apply = source.IndexOf("private void ApplyCompanyVat()", StringComparison.Ordinal);
        var restore = source.IndexOf("if (_initialVatText is not null && companyId == _initialCompanyId)", apply, StringComparison.Ordinal);
        var vat = source.IndexOf("VatBox.Text = _initialVatText;", restore, StringComparison.Ordinal);
        var hint = source.IndexOf("ShowVatHint();", vat, StringComparison.Ordinal);
        var directory = source.IndexOf("_vatByCompany.TryGetValue(id, out var vat)", hint, StringComparison.Ordinal);
        Assert.True(apply >= 0 && restore > apply && vat > restore && hint > vat && directory > hint);
    }

    [Fact]
    public void VatInputIsValidatedBeforeConfirmationAndUsesSharedNullableParser()
    {
        var source = AppResourceSource.ReadSource("ContractDialog.xaml.cs");
        var ok = source.IndexOf("private void Ok_Click", StringComparison.Ordinal);
        var validate = source.IndexOf("if (!TryReadVatInput(out var vat))", ok, StringComparison.Ordinal);
        var focus = source.IndexOf("VatBox.Focus();", validate, StringComparison.Ordinal);
        var select = source.IndexOf("VatBox.SelectAll();", focus, StringComparison.Ordinal);
        var refuse = source.IndexOf("return;", select, StringComparison.Ordinal);
        Assert.True(ok >= 0 && validate > ok && focus > validate && select > focus && refuse > select);
        var result = source.IndexOf("var result = new ContractDialogResult", refuse, StringComparison.Ordinal);
        Assert.True(result > refuse);
        var creation = source.IndexOf("if (_isNew)", result, StringComparison.Ordinal);
        var sharedValidation = source.IndexOf("WorkspaceInputPolicy.ValidateContract(new SqlServerWorkspace.NewContractData(result.Kind,", creation, StringComparison.Ordinal);
        var invalid = source.IndexOf("catch (ArgumentException ex)", sharedValidation, StringComparison.Ordinal);
        var retainDraft = source.IndexOf("return;", invalid, StringComparison.Ordinal);
        var publish = source.IndexOf("Result = result;", retainDraft, StringComparison.Ordinal);
        var submit = source.IndexOf("DialogResult = true;", publish, StringComparison.Ordinal);
        Assert.True(creation > result && sharedValidation > creation && invalid > sharedValidation &&
            retainDraft > invalid && publish > retainDraft && submit > publish);
        Assert.Contains("vat, NoteBox.Text,", source[result..publish]);
        Assert.Contains("AgreementId = result.AgreementId, AnnexNumber = result.AnnexNumber", source[sharedValidation..invalid]);
        Assert.Contains("internal decimal? VatValue() => GmcSmeta.Core.NumberText.Parse(VatBox.Text);", source);
        var helper = source.IndexOf("internal bool TryReadVatInput(out decimal? value)", StringComparison.Ordinal);
        var validation = source[helper..];
        Assert.Contains("value = VatValue();", validation);
        Assert.Contains("VatBox.Visibility != Visibility.Visible || VatBox.IsReadOnly || !VatBox.IsEnabled", validation);
        Assert.Contains("string.IsNullOrWhiteSpace(VatBox.Text) || value.HasValue;", validation);
    }
}
