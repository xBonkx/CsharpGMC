using System.Text.Encodings.Web;
using System.Text.Json;

namespace GmcSmeta.Core;

/// <summary>
/// Настройки и пути приложения: GMC_SMETA_HOME указывает на папку программы,
/// персональные настройки хранятся в профиле. Данные смет открываются только через SQL Server.
/// </summary>
public static class AppConfig
{
    public const string AppName = "ГМЦ-Смета";
    public const string AppId = "GMC-Smeta";
    public const string AppVersion = "0.66.4";
    public const decimal DefaultVatRate = 22.0m;
    public const string LauncherName = "GMC-Smeta-Start.exe";
    /// <summary>Домашняя папка программы (её сообщает лаунчер).</summary>
    public static string ProgramDir()
    {
        var home = Environment.GetEnvironmentVariable("GMC_SMETA_HOME");
        return !string.IsNullOrWhiteSpace(home) ? home! : AppContext.BaseDirectory.TrimEnd('\\', '/');
    }

    /// <summary>Папка, из которой реально запущен exe (локальная копия при старте через лаунчер).</summary>
    public static string RunningDir() => AppContext.BaseDirectory.TrimEnd('\\', '/');

    public static string SettingsPath()
    {
        var root = GmcSmeta.Core.Isolation.IsolatedProfile.Active
            ? GmcSmeta.Core.Isolation.IsolatedProfile.ApplicationData
            : Environment.GetEnvironmentVariable("APPDATA");
        if (string.IsNullOrWhiteSpace(root))
            root = GmcSmeta.Core.Isolation.IsolatedProfile.ApplicationData;
        var dir = Path.Combine(root!, AppId);
        GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(dir);
        return GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(dir, "settings.json"));
    }

    /// <summary>
    /// Настройки пользователя. Читаются как «сырой» JSON: неизвестные ключи нужно сохранять
    /// как есть (их пишет Python-версия, и обратно она их ждёт).
    /// </summary>
    public static Dictionary<string, JsonElement> LoadSettings()
    {
        var path = SettingsPath();
        var data = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (File.Exists(path))
        {
            try
            {
                var text = File.ReadAllText(path);          // BOM (файл из Блокнота) снимается сам
                var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text);
                if (parsed is not null) data = parsed;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                data = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            }
        }

        var docs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");

        if (GmcSmeta.Core.Isolation.IsolatedProfile.Active)
        {
            var workspace = IsolatedWorkspaceDirectory();
            data["db_path"] = ToElement(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(workspace, "workspace.marker")));
            docs = workspace;
        }
        // In office mode preserve any unknown setting from the Python profile,
        // but do not synthesize a file database path or use it for a connection.

        foreach (var key in new[] { "last_import_dir", "last_export_dir", "last_attach_dir" })
        {
            if (GmcSmeta.Core.Isolation.IsolatedProfile.Active)
            {
                // Stored office/UNC paths are not suggested automatically in an isolated profile.
                // A user can still explicitly choose an export destination.
                if (!data.TryGetValue(key, out var isolatedValue) || isolatedValue.ValueKind != JsonValueKind.String ||
                    !GmcSmeta.Core.Isolation.IsolatedProfile.IsWithin(docs, isolatedValue.GetString()) ||
                    !GmcSmeta.Core.Isolation.IsolatedProfile.IsUnredirectedProfilePath(docs, isolatedValue.GetString()!))
                    data[key] = ToElement(docs);
            }
            else if (data.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String
                && IsProgramDir(v.GetString() ?? ""))
                data[key] = ToElement(docs);
            if (!data.ContainsKey(key))
                data[key] = ToElement(docs);
        }
        return data;
    }

    internal static string IsolatedWorkspaceDirectory() => Isolation.IsolatedProfile.EnsureProfileDirectory(
        Path.Combine(Isolation.IsolatedProfile.ProfileRoot, "workspace"));

    // The directory suggested by the object is not an explicit user export choice.
    public static string InitialObjectExportDirectory(string? siteFolder) =>
        InitialObjectExportDirectory(siteFolder, Isolation.IsolatedProfile.Active ? IsolatedWorkspaceDirectory() : null);

    internal static string InitialObjectExportDirectory(string? siteFolder, string? isolatedWorkspace)
    {
        if (isolatedWorkspace is not null && (siteFolder is null ||
            !Isolation.IsolatedProfile.IsUnredirectedProfilePath(isolatedWorkspace, siteFolder))) return isolatedWorkspace;
        return Directory.Exists(siteFolder) ? siteFolder! :
            isolatedWorkspace ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    public static void SaveSettings(Dictionary<string, JsonElement> data)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        File.WriteAllText(SettingsPath(), JsonSerializer.Serialize(data, options));
    }

    /// <summary>Путь внутри папки программы (её нельзя предлагать для сохранения: обновление её заменит).</summary>
    public static bool IsProgramDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return Inside(path, ProgramDir()) || Inside(path, RunningDir());
    }

    private static bool Inside(string path, string dir)
    {
        var a = Path.GetFullPath(path).TrimEnd('\\', '/');
        var b = Path.GetFullPath(dir).TrimEnd('\\', '/');
        return a.Equals(b, StringComparison.OrdinalIgnoreCase)
               || a.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static string CurrentUser()
    {
        var u = Environment.UserName;
        return string.IsNullOrWhiteSpace(u) ? "?" : u;
    }

    private static JsonElement ToElement(object value) => JsonSerializer.SerializeToElement(value);
}
