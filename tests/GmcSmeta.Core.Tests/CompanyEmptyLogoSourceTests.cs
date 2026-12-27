namespace GmcSmeta.Core.Tests;

public sealed class CompanyEmptyLogoSourceTests
{
    private static string Slice(string source,string start,string end)
    {
        var from=source.IndexOf(start,StringComparison.Ordinal);
        Assert.True(from>=0,start);
        var to=source.IndexOf(end,from,StringComparison.Ordinal);
        Assert.True(to>from,end);
        return source[from..to];
    }

    [Fact]
    public void CompanyLogoClearUsesSameRawValueAndOwnerGateForButtonAndClick()
    {
        var scoped=AppResourceSource.ReadSource("CompanyWindow.ScopedContacts.cs");
        var predicate=Slice(scoped,"private bool CanClearLogo()","private SqlCompanyContactCommand.Basis? SelectedCompanyBasis()");
        Assert.Contains("_logo is not null && (_ownedCompanies is null || CanEditCompanyLogo());",predicate);
        Assert.Contains("CanEditNewCompany() || SelectedMetadataBasis() is not null",scoped);
        // Keep a present raw logo removable even if its preview cannot be
        // decoded or the stored value is a nonnull, zero-length blob.
        Assert.DoesNotContain("Length",predicate);
        Assert.DoesNotContain("_logoView",predicate);
        var controls=Slice(scoped,"private void UpdateContactActions()","private async Task SaveOwnedContactsAsync(");
        Assert.Contains("_chooseCompanyLogo.IsEnabled=creating||metadata;",controls);
        Assert.Contains("_clearCompanyLogo.IsEnabled=CanClearLogo();",controls);
        Assert.Contains("_contactSave.IsEnabled=(editable||creating||metadata) && _dirty;",controls);
        Assert.Contains("_newCompanyButton.IsEnabled=CanStartCompanyCreation()&&!_dirty;",controls);

        var window=AppResourceSource.ReadSource("WorkspaceReferenceWindows.cs");
        var clear=Slice(window,"var clearLogo=WorkspaceWindowUi.Button(","WorkspaceWindowUi.StyleButton(clearLogo");
        var guard=clear.IndexOf("if(!CanClearLogo()) { UpdateContactActions(); return; }",StringComparison.Ordinal);
        var mutation=clear.IndexOf("_logo=null; _logoView.Source=null; _dirty=true; UpdateContactActions();",StringComparison.Ordinal);
        Assert.True(guard>=0&&mutation>guard);
        Assert.DoesNotContain("SaveOwnedContactsAsync",clear);
        Assert.DoesNotContain("SaveCompany",clear);
    }

    [Fact]
    public void EmptyDraftAndLogoChangesRefreshControlsWithoutRemovingDiscardGuard()
    {
        var window=AppResourceSource.ReadSource("WorkspaceReferenceWindows.cs");
        var company=Slice(window,"public sealed partial class CompanyWindow","public sealed class TagsWindow");
        var create=Slice(company,"private void New()","private async Task RenderLogoAsync()");
        var nil=create.IndexOf("_logo = null; _logoView.Source = null;",StringComparison.Ordinal);
        var clean=create.IndexOf("_dirty = false; _loading = false;",StringComparison.Ordinal);
        var refresh=create.IndexOf("UpdateContactActions();",StringComparison.Ordinal);
        Assert.True(nil>=0&&clean>nil&&refresh>clean);
        var choose=Slice(company,"private async Task PickLogoAsync()","internal static OpenFileDialog CreateLogoPicker()");
        Assert.Contains("_logo = imported.Bytes;",choose);
        Assert.Contains("_dirty = true;",choose);
        Assert.Contains("UpdateContactActions();",choose);
        var closing=Slice(company,"Closing += (_, e) =>","Closed += (_, _) =>");
        Assert.Contains("if (_dirty && MessageBox.Show(this,",closing);
        Assert.Contains("MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No",closing);
        Assert.Contains("e.Cancel = true;",closing);
    }
}
