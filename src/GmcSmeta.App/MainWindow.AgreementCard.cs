using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal bool TryOpenKsExportRequisites(string connection, SqlServerKsPrintData.Package package)
    {
        // The scoped PDF card cannot satisfy a request to edit missing export requisites.
        if (PageHost.Content is EstimateView { ScopedNonce: not null } ||
            _sqlConnectionString != connection || !SqlWritesEnabled ||
            _objects.FirstOrDefault(o => o.Id == package.Requisites.ObjectId && !o.Archived) is not { } target ||
            package.Report.Acts.FirstOrDefault() is not { } act) return false;
        // A legacy document ID is not a legal card ID. Only use the resolved
        // schema-32 mapping; legacy cards open their existing source list.
        long? legalId = package.LegalAgreements.TryGetValue(act.ContractId, out var legal)
            ? legal.SourceId : null;
        OpenAgreementCard(target, legalId);
        return true;
    }

    private bool CanOpenOwnedObjectLegalCard(ObjectRow target) =>
        ScopedShellNonce is not null && CurrentMode == NavigationMode.Contracts && !target.Archived &&
        !_startupClosed && !_objectCardTransitionPending && ReferenceEquals(PageHost.Content,ObjectPage) &&
        _selectedObject?.Id == target.Id && _displayedObjectId == target.Id;

    private void OpenAgreementCard(ObjectRow target, long? legalId = null)
    {
        if (_sqlConnectionString is not { } connection || target.Archived) return;
        var route = CaptureDocumentFileRoute(connection);
        if (route is null || !DocumentFileRouteCurrent(route)) return;
        if (route.Nonce is { } nonce)
        {
            var pageAtOpen = PageHost.Content;
            SqlWriteFeedCursor? LiveFloor() => DocumentFileRouteCurrent(route) && ReferenceEquals(pageAtOpen, PageHost.Content) &&
                _objects.Any(current => Equals(current, target)) ? ScopedShellCursor : null;
            if (LiveFloor() is null) return;
            var action = AgreementCardView.ShowOwnedPdfCard(this, connection, nonce, target.Id, legalId,
                route.Cursor, LiveFloor, canEditObjectFolderTag: CanOpenOwnedObjectLegalCard(target));
            if (action.FolderAndTag && LiveFloor() is not null && CanOpenOwnedObjectLegalCard(target))
                _ = OpenOwnedObjectHeaderAsync(target.Id, nonce, folderAndTagOnly: true);
            else if (action.Application is { } application && LiveFloor() is { } live &&
                application.Floor.IsCompletedContinuationOf(live) && application.Document.ObjectId == target.Id &&
                DocumentLocallyCurrent(application.Document) && CanStartDocumentMutation(application.Document))
            {
                var document = application.Document;
                OpenEstimate(document.Id);
                if (PageHost.Content is EstimateView editor && IsCurrentEstimatePage(document.Id, document.ObjectId, editor))
                    editor.RequestAgreementHeaderEdit(document, connection, nonce, application.Floor,
                        () => ScopedShellCursor);
            }
            return;
        }
        if (!SqlWritesEnabled) return;
        ActivateDocumentsWorkspace();
        EndPageRename();
        _selectedObject = target;
        _openDocumentId = null;
        var mode = CurrentMode;
        AgreementCardView? page = null;
        page = new AgreementCardView(connection, target.Id, legalId, legacyAdmission: () =>
            !_startupClosed && SqlWritesEnabled && _sqlConnectionString == connection &&
            CurrentMode == mode && ReferenceEquals(PageHost.Content, page) &&
            _selectedObject?.Id == target.Id && _objects.Any(o => o.Id == target.Id && !o.Archived));
        page.BackRequested += () =>
        {
            if (ReferenceEquals(PageHost.Content, page)) ReloadAndSelect(target.Id);
        };
        page.Saved += () =>
        {
            if (ReferenceEquals(PageHost.Content, page)) ReloadAndSelect(target.Id);
        };
        page.EditDocumentRequested += doc =>
        {
            if (ReferenceEquals(PageHost.Content, page) && doc.ObjectId == target.Id)
                EditSqlServerContractProperties(doc, makeContract: false);
        };
        ShowPage(page);
        StatusText.Text = target.Name + " · реквизиты договора";
    }
}
