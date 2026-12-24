using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // Navigation totals are intentionally absent from metadata-only SQL reads.
    private static DocRow DocumentMetadata(DocRow row) =>
        row with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 };

    private bool DocumentMatchesServer(DocRow expected, string revision)
    {
        if (_serverConn is null || string.IsNullOrWhiteSpace(revision) ||
            SqlServerDatabase.Revision(_serverConn) != revision) return false;
        var actual = Workspace.ReadDocumentMetadata(_serverConn, expected.Id);
        return actual is not null && Equals(DocumentMetadata(expected), DocumentMetadata(actual)) &&
            SqlServerDatabase.Revision(_serverConn) == revision;
    }

    private bool DocumentLocallyCurrent(DocRow expected) =>
        _docs.Any(row => Equals(DocumentMetadata(row), DocumentMetadata(expected)));

    // Opening legacy editing workspaces must not be a back door from a
    // read-only connection, archived card, plain KP or generated stage.
    private bool CanOpenContractWorkspace(DocRow expected)
    {
        if (!SqlWritesEnabled || (expected.Kind is not ("main" or "dop")) ||
            expected.IsStage || expected.StageRest || !CanStartDocumentMutation(expected) ||
            _objects.FirstOrDefault(o => o.Id == expected.ObjectId && !o.Archived) is not { } parent ||
            CaptureObjectMutation(parent) is not { } target ||
            !DocumentMatchesServer(expected, target.Revision))
        {
            StatusText.Text = "Рабочая вкладка недоступна: проверьте тип документа, архив и сохранение.";
            return false;
        }
        return true;
    }

    internal bool IsCurrentEstimatePage(int documentId, int objectId, EstimateView page) =>
        !_startupClosed && _openDocumentId == documentId &&
        ReferenceEquals(PageHost.Content, page) &&
        _docs.Any(d => d.Id == documentId && d.ObjectId == objectId);

    internal void PublishEstimateMetadata(EstimateView page, DocRow metadata)
    {
        if (!IsCurrentEstimatePage(metadata.Id, metadata.ObjectId, page)) return;
        var index = _docs.FindIndex(row => row.Id == metadata.Id);
        if (index < 0 || !_objects.Any(o => o.Id == metadata.ObjectId)) return;
        BeginNavigationVisit(metadata.ObjectId,CurrentMode,page);
        var previous = _docs[index];
        if (Equals(DocumentMetadata(previous), DocumentMetadata(metadata))) return;
        var updated = metadata with
        {
            Materials = previous.Materials, Smr = previous.Smr,
            Total = previous.Total, Positions = previous.Positions
        };
        ++_navigationDataGeneration;
        _docs[index] = updated;
        SynchronizeNavigation(updated, rebuildTree: true);
    }

    // Copying a computed remainder is a read of the source and a write to a new KP.
    internal bool CanCopyStageRest(int documentId, int objectId) =>
        SqlWritesEnabled && !_startupClosed && _openDocumentId == documentId &&
        _objects.Any(o => o.Id == objectId && !o.Archived) &&
        _docs.Any(d => d.Id == documentId && d.ObjectId == objectId && d.StageRest && d.Kind == "kp");

    internal bool CanEditEstimateHeader(int documentId, int objectId) =>
        SqlWritesEnabled && !_startupClosed && _openDocumentId == documentId &&
        _objects.Any(o => o.Id == objectId && !o.Archived) &&
        _docs.Any(d => d.Id == documentId && d.ObjectId == objectId && !d.StageRest && !d.IsKpArchived);

    internal void OpenEstimateObjectTool(EstimateView page, DocRow doc, string revision, bool orders)
    {
        try
        {
            if (!IsCurrentEstimatePage(doc.Id, doc.ObjectId, page) || !CanEditEstimateHeader(doc.Id, doc.ObjectId) ||
                !CanStartDocumentMutation(doc) || !DocumentLocallyCurrent(doc) ||
                _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent ||
                CaptureObjectMutation(parent) is not { } captured || captured.Revision != revision ||
                !DocumentMatchesServer(doc, revision))
            {
                StatusText.Text = "Документ изменился. Обновите смету перед открытием окна.";
                return;
            }
            OpenObjectTool(parent, orders ? "Приказы" : "Допуск", (connection, obj) =>
                orders
                    ? new OrdersWindow(connection, obj.Id, (doc.Kind is "main" or "dop") && !doc.IsStage ? doc.Id : null)
                    : new PeopleWindow(connection, obj.Id));
        }
        catch (Exception ex)
        {
            LogError(ex);
            StatusText.Text = "Не удалось открыть окно: " + ex.Message;
        }
    }

    internal bool CanReceiveSystemCopy(DocRow target, int sourceId, int objectId) =>
        !target.IsKpArchived && CanEditEstimateHeader(sourceId, objectId) && SystemCopySource.CanReceive(target, objectId) &&
        DocumentLocallyCurrent(target) && CanStartDocumentMutation(target);

    internal void RefreshSystemCopyTarget(int targetId)
    {
        if (_estimateCache.TryGetValue(targetId, out var cached)) cached.RequestRefresh();
        _ = ReloadNavigationAfterWriteAsync(rebuildTree: false);
    }

    private bool CanStartDocumentMutation(DocRow expected) =>
        !KpCopyUndoAffects(expected.Id) && !EmptyKpTrashAffects(expected.Id) && !LegalTransferAffects(expected.Id) &&
        !KpArchiveAffects(expected.Id) &&
        (!_estimateCache.TryGetValue(expected.Id, out var cached) || cached.CanTransferDocument);
}
