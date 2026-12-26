namespace GmcSmeta.Launcher;

/// <summary>
/// Где лаунчер хранит скачанные версии и своё состояние.
/// Настройки самой WPF-программы лежат отдельно, в %APPDATA%\GMC-Smeta-Next.
/// </summary>
internal sealed class AppPaths
{
    public string Root { get; }
    public string Apps { get; }
    public string Downloads { get; }
    public string StateFile { get; }
    public string PreviousStateFile => Path.Combine(Root, "previous-installed.txt");

    internal bool IsDemo { get; }
    internal bool IsOffice { get; }

    private AppPaths(string root, bool isDemo = false, bool isOffice = false)
    {
        Root = root;
        IsDemo = isDemo;
        IsOffice = isOffice;
        Apps = Path.Combine(root, "apps");
        Downloads = Path.Combine(root, "cache");
        StateFile = Path.Combine(root, "installed.txt");
    }

    public static AppPaths Create(bool office = false)
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        baseDir = ResolveInstallBase(baseDir, office);
        var paths = new AppPaths(Path.Combine(baseDir, office ? "GMC-Smeta-Office" : "GMC-Smeta-Next"), isOffice: office);
        if (office)
        {
            EnsureUnredirectedDirectories(baseDir, "GMC-Smeta-Office", "apps");
            EnsureUnredirectedDirectories(baseDir, "GMC-Smeta-Office", "cache");
        }
        else
        {
            Directory.CreateDirectory(paths.Apps);
            Directory.CreateDirectory(paths.Downloads);
        }
        return paths;
    }

    internal static string ResolveInstallBase(string baseDir, bool office)
    {
        if (!string.IsNullOrWhiteSpace(baseDir)) return baseDir;
        if (office)
            throw new InvalidOperationException("Не найден локальный профиль Windows для рабочего лаунчера.");
        return Path.GetTempPath();
    }

    public static AppPaths CreateDemo(string database)
    {
        DemoReleasePolicy.ValidateDatabase(database);
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
            throw new InvalidOperationException("Не найден локальный профиль Windows.");
        var paths = new AppPaths(Path.Combine(baseDir, "GMC-Smeta-Demo", "CSharp", database, "launcher"), isDemo: true);
        EnsureUnredirectedDirectories(baseDir, "GMC-Smeta-Demo", "CSharp", database, "launcher", "apps");
        EnsureUnredirectedDirectories(baseDir, "GMC-Smeta-Demo", "CSharp", database, "launcher", "cache");
        return paths;
    }

    // Check each application-owned segment before creating any of its children.
    internal static void EnsureUnredirectedDirectories(string baseDir, params string[] segments)
    {
        var current = Path.GetFullPath(baseDir);
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or ".." ||
                Path.GetFileName(segment) != segment || Path.IsPathRooted(segment))
                throw new InvalidOperationException("Некорректный сегмент каталога лаунчера.");
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException)
            {
                Directory.CreateDirectory(current);
                attributes = File.GetAttributes(current);
            }
            catch (DirectoryNotFoundException)
            {
                Directory.CreateDirectory(current);
                attributes = File.GetAttributes(current);
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                (attributes & FileAttributes.Directory) == 0)
                throw new InvalidOperationException("Каталог лаунчера не может использовать перенаправленный путь.");
        }
    }

    /// <summary>Файл с токеном GitHub, если пользователь не хочет полагаться на git credential manager.</summary>
    public static string TokenFile
    {
        get
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(roaming)) roaming = Path.GetTempPath();
            return Path.Combine(roaming, "GMC-Smeta-Next", "github-token.txt");
        }
    }
}
