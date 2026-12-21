using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private bool _creatingAct;

    private long _creationSourceGeneration;
    private bool CanCreateActFromSavedGroup =>
        _publishedGroupReport is { CanLeaveForOwnedGroupMutation: true } report &&
        ReferenceEquals(EditorGroupHost.Content, report) && report.SourceDocumentId == _contractId;


    private void ActSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if(ReferenceEquals(e.Source,ActSourceCombo)) ++_creationSourceGeneration;
        UpdateTreeCommandState();
    }

    private void RefreshCreationSources(AllContractActsWindow overview)
    {
        var documents = overview.SourceDocuments;
        var selectedId = (ActSourceCombo.SelectedItem as SqlServerKsContractScope.Document)?.Id ?? _contractId;
        if (!ReferenceEquals(ActSourceCombo.ItemsSource, documents)) ActSourceCombo.ItemsSource = documents;
        ActSourceCombo.SelectedValue = documents.Any(d => d.Id == selectedId) ? selectedId : (long)_contractId;
        if (ActSourceCombo.SelectedIndex < 0 && documents.Count > 0)
            ActSourceCombo.SelectedIndex = 0;
        UpdateTreeCommandState();
    }

    private async void NewAct_Click(object sender, RoutedEventArgs e)
    {
        if (_creatingAct || _treeCommandPending || !_bound || !IsVisible || !ActsPage.IsVisible ||
            _allActs is not { } overview || ActSourceCombo.SelectedItem is not SqlServerKsContractScope.Document source ||
            overview.CaptureCreationTarget(source.Id) is not { } target) return;

        // Refresh can reselect the source even while the ComboBox is disabled.
        // A switch away and back invalidates the original period selection.
        var sourceGeneration = _creationSourceGeneration;
        var connectionString = _connectionString;
        var hostDocumentId = _contractId;
        var nonce = _ownedKs2Nonce;
        var editorCursor = EmbeddedEditor.ScopedReadCursor;
        var visit = _groupPresentationVersion;
        var presentation = EditorGroupHost.Content;
        bool PresentationCurrent() => visit == _groupPresentationVersion &&
            ReferenceEquals(presentation, EditorGroupHost.Content) &&
            (presentation is null || CanCreateActFromSavedGroup);
        bool StillCurrent() => ReferenceEquals(_allActs, overview) && _contractId == hostDocumentId &&
            _connectionString == connectionString && IsLoaded && IsVisible && ActsPage.IsVisible &&
            _creationSourceGeneration == sourceGeneration && ReferenceEquals(ActSourceCombo.SelectedItem,source) &&
            overview.IsCurrentCreationTarget(target) && _ownedKs2Nonce==nonce &&
            (nonce is null ? target.Cursor is null :
                PresentationCurrent() && target.Document.Id==hostDocumentId && target.Cursor is { } treeCursor &&
                editorCursor is { IsPartial:false } &&
                ReferenceEquals(editorCursor,EmbeddedEditor.ScopedReadCursor) &&
                (treeCursor.IsCompletedContinuationOf(editorCursor) || editorCursor.IsCompletedContinuationOf(treeCursor)));
        if (!EmbeddedEditor.CanOfferCreateActFor(source.Id, CanCreateActFromSavedGroup)) return;
        if (!StillCurrent() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || !StillCurrent()) return;

        _creatingAct = true;
        try
        {
            ClearPendingGroup();
            if (nonce is not null && !StillCurrent()) return;
            visit = ++_groupPresentationVersion;
            CloseEditorGroupReport(visit, refresh: false);
            presentation = null;
            UpdateTreeCommandState();
            if (nonce is not null)
            {
                if (!StillCurrent() || !EmbeddedEditor.CanOfferCreateActFor(source.Id)) return;
                await EmbeddedEditor.CreateScopedWorkspaceActAsync(StillCurrent,target.Scope);
            }
            else
                await EmbeddedEditor.CreateWorkspaceActAsync(connectionString, checked((int)target.Document.Id),
                    target.Document.Label, target.Scope.Revision!, StillCurrent, target.Scope);
        }
        finally
        {
            _creatingAct = false;
            if (ReferenceEquals(_allActs, overview) && _contractId == hostDocumentId &&
                _connectionString == connectionString)
            {
                // The editor publishes the exact created ID after its mandatory readback.
                RefreshTreeFromEditor();
            }
            else
            {
                UpdateTreeCommandState();
                _allActs?.RequestRefresh();
            }
        }
    }
}
