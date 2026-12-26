using System.IO;
using System.Windows;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class MainWindow
{
    /// <summary>Открытие документа по ссылке .gmcs (links.read_link / find_contract).</summary>
    private void OpenGmcsLink(string path)
    {
        try
        {
            var target = GmcsDocumentLink.Parse(File.ReadAllText(path));
            if (target is null) return;
            var targetId = target.Resolve(_objects, _docs);
            if (targetId is int id && id > 0) OpenEstimate(id);
            else MessageBox.Show(this, "Документ из ссылки не найден в текущей базе.", "Ссылка .gmcs", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Ссылка .gmcs", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool _ownedDocumentLinkBusy;

    internal void CreateGmcsLink(DocRow doc, string? expectedRevision = null)
    {
        try
        {
            if (_ownedDocumentLinkBusy) return;
            if (ScopedShellNonce is not null)
            {
                if (_sqlConnectionString is { } connection &&
                    CaptureDocumentFileRoute(connection) is { Nonce: not null } route &&
                    _objects.FirstOrDefault(o => o.Id == doc.ObjectId) is { } scopedObject)
                    CreateOwnedGmcsLink(doc, scopedObject, route);
                else StatusText.Text = "Завершите сохранение и обновите документ перед созданием ссылки.";
                return; // Never use the legacy revision route for an admitted shell.
            }
            if (_serverConn is not { } conn || !CanStartDocumentMutation(doc) ||
                _objects.FirstOrDefault(o => o.Id == doc.ObjectId) is not { } obj) return;
            var mode = CurrentMode;
            var revision = SqlServerDatabase.Revision(conn);
            if (expectedRevision is not null && revision != expectedRevision)
                throw new InvalidOperationException("Документ изменился. Обновите смету.");
            bool CurrentTarget() => ReferenceEquals(conn, _serverConn) && mode == CurrentMode &&
                DocumentLocallyCurrent(doc) && _objects.Any(o => Equals(o, obj)) &&
                CanStartDocumentMutation(doc) && DocumentMatchesServer(doc, revision) &&
                Workspace.Objects(conn).Any(o => Equals(o, obj)) &&
                revision == SqlServerDatabase.Revision(conn);
            if (!CurrentTarget())
                throw new InvalidOperationException("Карточка или документ изменились. Обновите список.");
            var path = ChooseDocumentLinkPath(doc);
            if (path is null) return;
            if (!CurrentTarget())
                throw new InvalidOperationException("Карточка или документ изменились. Ссылка не сохранена.");
            SaveDocumentLink(doc, obj, path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Ссылка .gmcs", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void CreateOwnedGmcsLink(DocRow doc, ObjectRow obj, DocumentFileRoute route)
    {
        var mode = CurrentMode;
        var page = PageHost.Content;
        var cursor = route.Cursor;
        bool CurrentScopedTarget() => DocumentFileRouteCurrent(route) && mode == CurrentMode &&
            ReferenceEquals(page, PageHost.Content) && CanStartDocumentMutation(doc) &&
            DocumentLocallyCurrent(doc) && _objects.Any(o => Equals(o, obj));
        async Task<bool> ReadMatchesAsync()
        {
            if (!CurrentScopedTarget() || ScopedShellCursor is not { } liveCursor || cursor is null)
                return false;
            // Keep the newest complete floor from the live shell and the
            // preceding metadata read, including across the modal dialog.
            if (liveCursor.IsCompletedContinuationOf(cursor)) cursor = liveCursor;
            else if (!cursor.IsCompletedContinuationOf(liveCursor)) return false;
            var snapshot = await Workspace.ReadOwnedDocumentLinkMetadataAsync(
                route.Connection, route.Nonce!, obj.Id, doc.Id, cursor);
            if (!CurrentScopedTarget() || !snapshot.Cursor.IsCompletedContinuationOf(cursor) ||
                !snapshot.Cursor.IsCompletedContinuationOf(ScopedShellCursor) || !Equals(obj, snapshot.Object) ||
                snapshot.Document is not { } actual || !Equals(DocumentMetadata(doc), DocumentMetadata(actual)))
                return false;
            cursor = snapshot.Cursor;
            return true;
        }

        _ownedDocumentLinkBusy = true;
        try
        {
            if (!await ReadMatchesAsync())
                throw new InvalidOperationException("Карточка или документ изменились. Обновите список.");
            if (!CurrentScopedTarget()) return;
            var path = ChooseDocumentLinkPath(doc);
            if (path is null) return;
            if (!await ReadMatchesAsync())
                throw new InvalidOperationException("Карточка или документ изменились. Ссылка не сохранена.");
            if (!CurrentScopedTarget()) return;
            SaveDocumentLink(doc, obj, path);
        }
        catch (Exception ex)
        {
            if (!_startupClosed)
                MessageBox.Show(this, ex.Message, "Ссылка .gmcs", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _ownedDocumentLinkBusy = false; }
    }

    private string? ChooseDocumentLinkPath(DocRow doc)
    {
        return ContractDocumentSave.Destination(this, "Создать ссылку .gmcs",
            "Ссылка GMC-Smeta (*.gmcs)|*.gmcs", ".gmcs", doc.Title + ".gmcs");
    }

    private void SaveDocumentLink(DocRow doc, ObjectRow obj, string path)
    {
        var data = GmcsDocumentLink.Serialize(doc, obj.Name, Environment.UserName, DateTime.Now);
        PublishDocumentLink(path, data);
        MessageBox.Show(this, "Ссылка создана:\n" + path, "Ссылка .gmcs", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static void PublishDocumentLink(string path, string data)
    {
        // The dialog approved this exact destination. Never append an
        // extension after confirmation and publish to a different file.
        if (!string.Equals(Path.GetExtension(path), ".gmcs", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите имя файла с расширением .gmcs. Ссылка не сохранена.");
        GmcSmeta.Core.ExportFilePublication.Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(data);
        });
    }

}
