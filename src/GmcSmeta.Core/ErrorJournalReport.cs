using System.Text;
using System.Text.Json;

namespace GmcSmeta.Core;

/// <summary>Read-only report shared by the application window and local diagnostics.</summary>
public static class ErrorJournalReport
{
    public static string Read(string? errorFile = null, string? crashDirectory = null)
    {
        errorFile ??= new ErrorLog().FilePath;
        crashDirectory ??= CrashJournal.DefaultDirectory;
        var report = new StringBuilder("ГМЦ-Смета — журнал ошибок этого компьютера\n");
        report.AppendLine("Отчёт не содержит содержимого смет, паролей и текстов SQL-запросов.");
        report.AppendLine();
        var count = 0;
        if (Directory.Exists(crashDirectory))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(crashDirectory, "crash-*.json")
                    .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Take(CrashJournal.RetainedReports))
                {
                    try
                    {
                        if (new FileInfo(file).Length > 256 * 1024) { report.AppendLine("Слишком большой отчёт пропущен."); continue; }
                        using var data = JsonDocument.Parse(File.ReadAllText(file));
                        var root = data.RootElement;
                        report.AppendLine($"{Text(root, "TimestampUtc")} · версия {Text(root, "Version")} · {Text(root, "Machine")}");
                        report.AppendLine($"Источник: {Text(root, "Origin")} · код обращения: {Text(root, "CorrelationId")}");
                        foreach (var error in root.GetProperty("Exceptions").EnumerateArray())
                        {
                            report.AppendLine(Text(error, "Type") + " · " + Text(error, "HResult"));
                            foreach (var frame in error.GetProperty("Frames").EnumerateArray())
                                report.AppendLine("  " + Text(frame, "Method") + " [IL " + Text(frame, "IlOffset") + "]");
                        }
                        report.AppendLine();
                        count++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
                    { report.AppendLine("Один из отчётов недоступен или повреждён."); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { report.AppendLine("Папка аварийных отчётов недоступна."); }
        }
        if (File.Exists(errorFile))
        {
            try
            {
                report.AppendLine("Ошибки отдельных операций:");
                foreach (var line in File.ReadLines(errorFile).TakeLast(100))
                {
                    try
                    {
                        using var data = JsonDocument.Parse(line);
                        var root = data.RootElement;
                        report.AppendLine($"{Text(root, "TimestampUtc")} · {Text(root, "Category")} · {Text(root, "ExceptionType")} · {Text(root, "CorrelationId")}");
                        count++;
                    }
                    catch (JsonException) { report.AppendLine("Повреждённая запись операции пропущена."); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { report.AppendLine("Журнал отдельных операций недоступен."); }
        }
        if (count == 0) report.AppendLine("Сохранённых записей пока нет. Старое падение задним числом восстановить нельзя.");
        report.AppendLine();
        report.AppendLine("При аварии последняя запись в базе могла завершиться без подтверждения. После запуска проверьте данные перед повторным вводом.");
        return report.ToString();
    }

    private static string Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) ? value.ToString() : "—";
}
