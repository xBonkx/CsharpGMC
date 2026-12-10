namespace GmcSmeta.Core.Tests;

// CTX-020.01 (silent-write, приёмка r3): «Снять блокировку сметы» и «Удалить»
// (строка сметы) не должны отказывать молча — каждый guard до confirm-диалога
// обязан показать причину отказа в строке состояния. Сама запись при этом идёт
// с ревизией, зафиксированной на момент открытия команды, и завершается
// обязательной сверкой (readback) — см. E2E-покрытие unlock/delete round-trip.
public sealed class EstimateMutationGuardFeedbackSourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    private static string Between(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, startMarker + " not found");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.True(end > start, endMarker + " not found after " + startMarker);
        return source[start..end];
    }

    [Fact]
    public void LockToggleReportsWhyTheCommandDeclines()
    {
        var header = Source("GmcSmeta.App", "EstimateView.Header.cs");
        var toggle = Between(header,
            "private async void LockToggle_Click", "private void SetSmrControls");
        Assert.Contains("CanChangeHeader(snapshot, revision, allowLocked: true)", toggle);
        Assert.Contains(
            "SetStatus(\"Блокировка: документ изменился или занят сохранением. Откройте меню заново.\", true)",
            toggle);
        // подтверждение по умолчанию «Нет»; запись — с зафиксированной ревизией
        Assert.Contains("MessageBoxImage.Question, MessageBoxResult.No", toggle);
        Assert.Contains(
            "SqlServerWorkspace.SetContractLocked(_sqlConnectionString, _contractId, toLock, revision)", toggle);
        // отказ записи шапки не может быть молчаливым: readback стирает transient-статус
        Assert.Contains("MessageBox.Show(Window.GetWindow(this),", header);
        Assert.Contains("Данные перечитаны с SQL Server; неподтверждённая правка не повторялась.", header);
    }

    [Fact]
    public void RowDeleteReportsWhyTheCommandDeclines()
    {
        var sections = Source("GmcSmeta.App", "EstimateView.Sections.cs");
        var position = Between(sections,
            "private async void DeletePosition_Click", "/// <summary>Run every structural command");
        var section = Between(sections,
            "private async void DeleteSection_Click", "private async void MoveSection_Click");
        foreach (var delete in new[] { position, section })
        {
            Assert.Contains("SetStatus(\"Удаление: смета заблокирована. Сними блокировку («Действия»).\", true)",
                delete);
            Assert.Contains("Заверши редактирование ячейки перед удалением.", delete);
        }
        // Legacy fallback retains the fixed dialog revision. The normal route
        // accepts a visible selection and chains only confirmed SQL revisions.
        Assert.Contains("SqlServerDatabase.DeletePositions(", position);
        Assert.Contains("positionIds, rev, baseline)", position);
        Assert.Contains("EnqueuePositionDeleteAsync(snapshot, positionIds, selected)", position);
        Assert.Contains("ReferenceEquals(displaySnapshot, _deletePreview ?? _estimate)", position);
        var queue = Source("GmcSmeta.App", "EstimateView.DeleteQueue.cs");
        Assert.Contains("PublishDeletePreview(snapshot, session.Queue.PreviewIds)", queue);
        Assert.Contains("session.Revision != _serverRevision", queue);
        Assert.Contains("session.Revision = _serverRevision = result.Revision", queue);
        Assert.Contains("SqlServerDatabase.DeletePositions(", queue);
        Assert.Contains("session.Queue.Stop(attempted)", queue);
        Assert.Contains("await ReloadDocumentAsync();", queue);
        Assert.True(queue.IndexOf("PublishDeletePreview(snapshot, session.Queue.PreviewIds)", StringComparison.Ordinal) <
            queue.IndexOf("await DrainPositionDeletesAsync(session, selected)", StringComparison.Ordinal));
        var drain = queue[queue.IndexOf("private async Task DrainPositionDeletesAsync", StringComparison.Ordinal)..];
        Assert.Contains("var baseline = MoveWriteBaseline(revision)", drain);
        Assert.Contains("batch, revision, baseline", drain);
        Assert.Contains("AcceptMoveReceipt(result)", drain);
        Assert.True(drain.IndexOf("await _writeLock.WaitWithoutBaselineAsync()", StringComparison.Ordinal) <
            drain.IndexOf("SqlServerDatabase.DeletePositions(", StringComparison.Ordinal));
        Assert.True(drain.IndexOf("if (!result.Saved)", StringComparison.Ordinal) <
            drain.IndexOf("session.Queue.ConfirmActive()", StringComparison.Ordinal));
    }
}
