using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private void ToggleKpArchive(DocRow doc)
    {
        if (doc.Kind != "kp" || doc.IsStage || doc.StageRest ||
            _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent ||
            CaptureObjectMutation(parent) is not { } captured ||
            !DocumentLocallyCurrent(doc) || !CanStartDocumentMutation(doc)) return;
        try
        {
            if (!DocumentMatchesServer(doc, captured.Revision))
                throw new InvalidOperationException("КП изменилось. Обновите список.");
            var archive = !doc.IsKpArchived;
            if (archive && (doc.BaseContractId is not null ||
                _docs.Any(d => d.StageOf == doc.Id || d.BaseContractId == doc.Id)))
                throw new InvalidOperationException("У КП есть связанные этапы или документы. Отдельное архивирование пока недоступно.");
            var title = archive ? "Архивирование КП" : "Возврат КП в работу";
            var prompt = archive
                ? $"Перенести только КП «{doc.NavigationName}» в архив?\n\nПапка и остальные документы останутся в работе. Все данные КП сохранятся."
                : $"Вернуть КП «{doc.NavigationName}» в работу в исходной папке?";
            if (MessageBox.Show(this, prompt, title, MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!ObjectMutationCurrent(parent, captured) || !DocumentLocallyCurrent(doc) ||
                !CanStartDocumentMutation(doc) || !DocumentMatchesServer(doc, captured.Revision))
                throw new InvalidOperationException("КП или состояние сохранения изменилось. Повторите операцию.");
            if (!SqlServerWorkspace.SetKpArchived(captured.Connection, doc.Id, archive, captured.Revision)) return;

            // Prevent the old editor from remaining usable while the navigation
            // refresh runs. Its writes are settled before we discard the cache.
            if (_openDocumentId == doc.Id) ShowEmptyPage();
            _estimateCache.Remove(doc.Id);
            _estimateCacheOrder.Remove(doc.Id);
            // The archive action does not change the object or any sibling.
            var index = _docs.FindIndex(d => d.Id == doc.Id);
            if (index >= 0)
                _docs[index] = _docs[index] with { KpArchivedOn = archive
                    ? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "" };
            ++_navigationDataGeneration;
            RefreshNavigation();
            ReloadAndSelect(parent.Id);
            StatusText.Text = archive ? "КП перенесено в архив" : "КП возвращено в работу";
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Архив КП", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
