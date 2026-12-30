using GmcSmeta.Core;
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

    private async Task RefreshOwnedAgreementDateAsync(DocumentFileRoute route,object? page,int owner,
        AgreementCardView.OwnedDateNavigation date,bool folderAndTag,(DocRow Document,SqlWriteFeedCursor Floor)? application)
    {
        if(route.Nonce is not { } nonce || owner!=date.ObjectId ||
            !DocumentFileRouteCurrent(route) || !ReferenceEquals(page,PageHost.Content)) return;
        var mode=CurrentMode;
        var generation=_navigationDataGeneration;
        bool Current()=>DocumentFileRouteCurrent(route) && ReferenceEquals(page,PageHost.Content) &&
            CurrentMode==mode && _navigationDataGeneration==generation;
        try
        {
            var floor=SqlFeedSnapshot.RequireRecoveryBasis(RequireScopedShellCursor(),date.Floor);
            var fresh=await SqlFeedSnapshot.RunOwnedSchema32Async(route.Connection,nonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
                if(!cursor.IsCompletedContinuationOf(date.Floor))
                    throw new SqlWriteDependencyException("Legal date navigation history changed.");
                return Workspace.ReadScopedObjectNavigation(conn,tx,owner,null,cursor,ct,mode);
            },default);
            if(!Current() || !fresh.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            PublishScopedObjectRows(fresh);
            if(folderAndTag && CanOpenOwnedObjectLegalCard(fresh.Object))
            {
                // Use the acknowledged canonical target rather than the old
                // pre-modal owner/card. The dialog owns its own exact guard.
                RefreshNavigation();
                _=OpenOwnedObjectHeaderAsync(owner,nonce,folderAndTagOnly:true);
                return;
            }
            if(application is { } app && fresh.Cursor.IsCompletedContinuationOf(app.Floor) &&
                app.Document.ObjectId==owner && DocumentLocallyCurrent(app.Document) && CanStartDocumentMutation(app.Document))
            {
                OpenEstimate(app.Document.Id);
                if(PageHost.Content is EstimateView editor && IsCurrentEstimatePage(app.Document.Id,owner,editor))
                    editor.RequestAgreementHeaderEdit(app.Document,route.Connection,nonce,fresh.Cursor,()=>ScopedShellCursor);
                return;
            }
            if(ReferenceEquals(page,ObjectPage) && _selectedObject?.Id==owner)
            {
                RefreshNavigation();
                ShowObject(fresh.Object,fresh); // preserve already loaded cards, no second owner query
            }
            else if(_openDocumentId is int open && (open==date.MainId || open==date.DopId) &&
                page is EstimateView {CanTransferDocument:true} && CanLeaveScopedEstimate() &&
                fresh.Documents.SingleOrDefault(d=>d.Id==open && d.ObjectId==owner) is { } affected)
                OpenScopedEstimate(affected,route.Connection,nonce,rebuildTree:true); // existing attach refresh/history
            else
                RefreshNavigation();
            if(application is not null || folderAndTag)
                StatusText.Text="Дата сохранена. Откройте актуальную карточку для следующего действия.";
        }
        catch(Exception ex)
        {
            // The receipt is already final. Do not retry the write or present
            // the submitted date as a current navigation value.
            if(DocumentFileRouteCurrent(route) && ReferenceEquals(page,PageHost.Content))
                StatusText.Text="Дата сохранена; обновите список (F5): "+ex.Message;
            LogError(ex);
        }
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
            if (action.DateChange is { } date)
            {
                // The modal retained the acknowledged owner and complete floor,
                // not its submitted date. Read the affected owner once and use
                // the same canonical navigation/card projection on return.
                _ = RefreshOwnedAgreementDateAsync(route,pageAtOpen,target.Id,date,action.FolderAndTag,action.Application);
                return;
            }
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
