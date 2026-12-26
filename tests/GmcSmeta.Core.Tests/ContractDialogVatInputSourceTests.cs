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
    public void VatInputIsValidatedBeforeConfirmationAndUsesSharedNullableParser()
    {
        var source = AppResourceSource.ReadSource("ContractDialog.xaml.cs");
        var ok = source.IndexOf("private void Ok_Click", StringComparison.Ordinal);
        var validate = source.IndexOf("if (!TryReadVatInput(out var vat))", ok, StringComparison.Ordinal);
        var focus = source.IndexOf("VatBox.Focus();", validate, StringComparison.Ordinal);
        var select = source.IndexOf("VatBox.SelectAll();", focus, StringComparison.Ordinal);
        var refuse = source.IndexOf("return;", select, StringComparison.Ordinal);
        var result = source.IndexOf("Result = new ContractDialogResult", refuse, StringComparison.Ordinal);
        var submit = source.IndexOf("DialogResult = true;", result, StringComparison.Ordinal);
        Assert.True(ok >= 0 && validate > ok && focus > validate && select > focus &&
            refuse > select && result > refuse && submit > result);
        Assert.Contains("vat, NoteBox.Text,", source[result..submit]);
        Assert.Contains("internal decimal? VatValue() => GmcSmeta.Core.NumberText.Parse(VatBox.Text);", source);
        var helper = source.IndexOf("internal bool TryReadVatInput(out decimal? value)", StringComparison.Ordinal);
        var validation = source[helper..];
        Assert.Contains("value = VatValue();", validation);
        Assert.Contains("VatBox.Visibility != Visibility.Visible || VatBox.IsReadOnly || !VatBox.IsEnabled", validation);
        Assert.Contains("string.IsNullOrWhiteSpace(VatBox.Text) || value.HasValue;", validation);
    }
}
