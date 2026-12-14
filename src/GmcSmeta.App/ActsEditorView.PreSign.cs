using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    /// <summary>
    /// Audit a fresh read of the act, never the optimistic/stale WPF grid.
    /// Revision is checked before and after loading to reject torn snapshots.
    /// </summary>
    private async Task<(KsPreSignAudit.Report Report, string Revision)> ReadPreSignAuditAsync(
        long actId, int contractId, string expectedRevision, CellWriteBaseline? baseline)
    {
        var connectionString = _connectionString;
        return await Task.Run(() =>
        {
            using var conn = SqlServerDatabase.Open(connectionString);
            var before = SqlServerDatabase.Revision(conn);
            if (string.IsNullOrWhiteSpace(before) || (baseline is not null && baseline.ContractId != contractId))
                throw new InvalidOperationException("Не подтверждён исходный документ КС-2.");
            if (before != expectedRevision)
            {
                var current = baseline is null ? null :
                    SqlServerDatabase.ReadCellWriteBaseline(conn, null, contractId);
                if (baseline?.MatchesDocument(current) != true || SqlServerDatabase.Revision(conn) != before)
                    throw new InvalidOperationException("Данные этого договора изменились. Обновите КС-2.");
            }
            var sheet = SqlServerActs.ActSheet(conn, actId, contractId);
            var after = SqlServerDatabase.Revision(conn);
            if (!string.Equals(before, after, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Акт изменился во время проверки. Повторите проверку после обновления.");
            // The original revision remains the command's evidence. The
            // newer read head is accepted only after the document comparison.
            return (Report: KsPreSignAudit.Check(sheet.Positions), Revision: expectedRevision);
        });
    }

    // Audit the same authoritative projection as the scoped editor, with
    // no editable originals or legacy revision. This grants no signing right.
    private static async Task<KsPreSignAudit.Report> ReadScopedPreSignAuditAsync(ActCommandTarget target)
    {
        var snapshot=await ReadOwnedActSnapshotAsync(target.ConnectionString,target.ScopedNonce!,
            target.ContractId,target.ActId,true,false,default,target.ScopedCursor).ConfigureAwait(false);
        var act=snapshot.Acts.Single(a=>a.Id==target.ActId);
        if(act.Number!=target.ActNumber || act.Date!=target.ActDate || snapshot.Sheet is null)
            throw new InvalidOperationException("Акт изменился. Обновите КС-2 перед проверкой.");
        return KsPreSignAudit.Check(snapshot.Sheet.Positions);
    }

    private async Task ChangeScopedSignatureAsync(bool signed)
    {
        RevertSignedCheck();
        var target=CaptureScopedReadTarget();
        var basis=_scopedInputs?.Signature;
        if(!ScopedSignatureCanSubmit || target is null || basis is null)
        {
            SetStatus("Завершите ввод и обновите КС-2 перед изменением подписи.",true);
            return;
        }
        try
        {
            if(signed)
            {
                if(!Confirm("Проверка перед подписанием КС-2",basis.AuditText+
                    "\n\nОтметить этот акт как подписанный и заблокировать его редактирование?")) return;
            }
            else if(!Confirm("Акт подписан","Снять отметку «Подписан» и разрешить изменения?")) return;
            if(!ScopedSignatureCanSubmit || !IsCurrentReadCommand(target) ||
                !ReferenceEquals(basis,_scopedInputs?.Signature)) return;
            var command=SqlActSignatureCommand.CreateOwnedSchema32(target.ScopedNonce!,basis,
                Guid.NewGuid(),_scopedSession,signed);
            await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),
                signed?"Отметить КС-2 как подписанную":"Снять отметку «Подписан»");
        }
        catch(Exception ex) { SetStatus("Не удалось изменить подпись КС-2: "+ex.Message,true); }
    }

    private void RevertSignedCheck()
    {
        var previous = _building;
        _building = true;
        try { SignedCheck.IsChecked = _signed; }
        finally { _building = previous; }
    }

    private async void PreSignCheck_Click(object sender, RoutedEventArgs e)
    {
        var target = CaptureReadCommand(sender);
        if (target is null) return;
        try
        {
            KsPreSignAudit.Report report;
            if(target.ScopedNonce is not null)
                report=await ReadScopedPreSignAuditAsync(target);
            else
            {
                var audit=await ReadPreSignAuditAsync(target.ActId,target.ContractId,target.Revision,target.WriteBaseline);
                if(audit.Revision!=target.Revision)
                    throw new InvalidOperationException("Акт изменился. Обновите КС перед проверкой.");
                report=audit.Report;
            }
            if (!IsVisible || !IsCurrentReadCommand(target)) return;
            MessageBox.Show(Window.GetWindow(this), report.Format(),
                "ГМЦ-Смета — проверка КС-2", MessageBoxButton.OK,
                report.HasWarnings ? MessageBoxImage.Warning : MessageBoxImage.Information);
            SetStatus(report.HasWarnings
                ? $"Проверка КС-2: {report.Issues.Count} замечаний. Акт не изменён."
                : "Проверка КС-2: замечаний не обнаружено. Акт не изменён.");
        }
        catch (Exception ex)
        {
            if (!IsVisible || !IsCurrentReadCommand(target)) return;
            SetStatus("Не удалось проверить КС-2: " + ex.Message, true);
            MessageBox.Show(Window.GetWindow(this),
                "Проверка КС-2 не завершена. Никаких изменений не выполнено.\n" + ex.Message,
                "ГМЦ-Смета — проверка КС-2", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
