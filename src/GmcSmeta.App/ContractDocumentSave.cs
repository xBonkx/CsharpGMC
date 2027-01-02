using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using ClosedXML.Excel;
using GmcSmeta.Core;
using Microsoft.Win32;

namespace GmcSmeta.App;

/// <summary>
/// Export-only save path: dialog on the UI thread; render on a worker; write to
/// a sibling temporary file and publish only after a complete XLSX/PDF is ready.
/// Never modifies SQL data, and preserves the old destination on failure.
/// </summary>
public static class ContractDocumentSave
{
    public static Task<bool> XlsxAsync(Window? owner, string proposedName, Func<XLWorkbook> create) =>
        XlsxAsync(owner, proposedName, create, CancellationToken.None);

    public static async Task<bool> XlsxAsync(Window? owner, string proposedName,
        Func<XLWorkbook> create, CancellationToken cancellationToken, Func<bool>? isCurrent = null,
        Func<CancellationToken, Task>? requireFresh = null)
    {
        // The modal dialog can dispatch navigation/refresh events. Evaluate
        // owner guards on the UI thread, not inside the rendering worker.
        if (cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false) return false;
        var path = Destination(owner, "Экспорт Excel", "Excel (*.xlsx)|*.xlsx", ".xlsx", proposedName);
        if (path is null || cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false) return false;
        return await SaveAsync(owner, path, ".xlsx", stream =>
        {
            using var workbook = create();
            if (workbook.Worksheets.Count == 0)
                throw new InvalidDataException("Книга не содержит листов.");
            workbook.SaveAs(stream);
            stream.Flush();
            stream.Position = 0;
            using var check = new XLWorkbook(stream);
            if (check.Worksheets.Count == 0)
                throw new InvalidDataException("Не удалось проверить сохранённую книгу.");
        }, cancellationToken, isCurrent, requireFresh);
    }

    public static async Task<bool> PdfAsync(Window? owner, string proposedName, Func<byte[]> create,
        Func<bool>? isCurrent = null, Func<CancellationToken, Task>? requireFresh = null)
    {
        if (isCurrent?.Invoke() == false) return false;
        var path = Destination(owner, "Экспорт PDF", "PDF (*.pdf)|*.pdf", ".pdf", proposedName);
        if (path is null || isCurrent?.Invoke() == false) return false;
        return await SaveAsync(owner, path, ".pdf", stream =>
        {
            var bytes = create();
            if (bytes.Length < 100 || bytes[0] != '%' || bytes[1] != 'P' ||
                bytes[2] != 'D' || bytes[3] != 'F')
                throw new InvalidDataException("PDF не сформирован.");
            stream.Write(bytes);
        }, isCurrent: isCurrent, requireFresh: requireFresh);
    }

    internal static string? Destination(Window? owner, string title, string filter,
        string extension, string suggested)
    {
        var dialog = CreateDestinationDialog(title, filter, extension, suggested);
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true
            ? dialog.FileName : null;
    }

    internal static SaveFileDialog CreateDestinationDialog(string title, string filter,
        string extension, string suggested)
    {
        var safe = string.Concat(suggested.Select(ch =>
            Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        return IsolatedFileDialogPolicy.Apply(new SaveFileDialog
        {
            Title = title, Filter = filter, DefaultExt = extension,
            FileName = safe, AddExtension = true, OverwritePrompt = true
        });
    }

    internal static void RequireDestinationExtension(string destination, string extension)
    {
        // Never repair a path after the user approved its exact overwrite target.
        if (!string.Equals(Path.GetExtension(destination), extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите имя файла с расширением " + extension + ". " +
                (extension == ".xlsx" ? "Книга не сохранена." : "Документ не сохранён."));
    }

    private static ExportFilePublication.PreparedExport StageDocument(string destination, string extension, Action<Stream> generate)
    {
        RequireDestinationExtension(destination, extension);
        return ExportFilePublication.Stage(destination, generate);
    }

    private static async Task<bool> SaveAsync(Window? owner, string destination, string extension,
        Action<Stream> generate, CancellationToken cancellationToken = default, Func<bool>? isCurrent = null,
        Func<CancellationToken, Task>? requireFresh = null)
    {
        ExportFilePublication.PreparedExport? prepared = null;
        try
        {
            prepared = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return StageDocument(destination, extension, generate);
            });
            // The UI can change during rendering. Check the owner on the
            // Dispatcher before committing the staged file.
            if (cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false) return false;
            if (requireFresh is not null)
            {
                await requireFresh(cancellationToken);
                if (cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false) return false;
                // The proof and final owner check precede a synchronous rename
                // on the Dispatcher; no second worker can publish a stale visit.
                prepared.Publish();
            }
            else await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                prepared.Publish();
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error)
        {
            if (cancellationToken.IsCancellationRequested ||
                (requireFresh is not null && isCurrent?.Invoke() == false)) return false;
            MessageBox.Show(owner, error.Message, "Экспорт документа",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            if (prepared is not null) await Task.Run(prepared.Dispose);
        }

        if (cancellationToken.IsCancellationRequested ||
            (requireFresh is not null && isCurrent?.Invoke() == false)) return true;
        try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }); }
        catch { /* The saved file is valid without a local viewer. */ }
        return true;
    }
}
