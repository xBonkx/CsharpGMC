using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Isolation;

public static class IsolatedProfile
{
    public const string Prefix = "GmcSmetaPilot_Test_Agreement_Demo_";
    private static string? _ownedProfileRoot;
    private static OwnedSessionBinding? _ownedBinding;
    internal static bool OwnedShellActive => _ownedProfileRoot is not null || SqlRuntimeAdmission.Active;
    // The binding is published only by ConfigureOwnedProcess, before WPF starts.
    // No reconnect or configuration reload can replace it.
    private static OwnedSessionBinding? CurrentOwnedBinding => _ownedProfileRoot is not null
        ? _ownedBinding ?? throw new InvalidOperationException("Owned shell binding is unavailable.")
        : null;

    internal static SqlWriteFeedCursor? OwnedLaunchCursor => SqlRuntimeAdmission.Active
        ? SqlRuntimeAdmission.LaunchCursor : CurrentOwnedBinding?.Cursor;
    internal static void RequireOwnedProcessTarget(SqlConnectionStringBuilder builder)
    {
        if (SqlRuntimeAdmission.Active) SqlRuntimeAdmission.RequireTarget(builder);
        else CurrentOwnedBinding?.RequireTarget(builder);
    }
    internal static void RequireOwnedProcessNonce(string nonce)
    {
        if (SqlRuntimeAdmission.Active) SqlRuntimeAdmission.RequireDeployment(nonce);
        else CurrentOwnedBinding?.RequireNonce(nonce);
    }
    internal static void RequireOwnedProcessEpoch(Guid epoch)
    {
        if (SqlRuntimeAdmission.Active) SqlRuntimeAdmission.RequireEpoch(epoch);
        else CurrentOwnedBinding?.RequireEpoch(epoch);
    }
    internal static bool OwnedProcessCursorAllowed(SqlWriteFeedCursor cursor) => SqlRuntimeAdmission.Active
        ? SqlRuntimeAdmission.AllowsCursor(cursor) : CurrentOwnedBinding?.AllowsCursor(cursor) ?? true;

    internal sealed class OwnedSessionBinding
    {
        private readonly SqlConnectionStringBuilder _target;
        private readonly string _nonce;

        internal OwnedSessionBinding(string connectionString, string nonce, SqlWriteFeedCursor cursor)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial)
                throw new InvalidOperationException("Exact complete owned startup binding required.");
            _target = ComparableTarget(new SqlConnectionStringBuilder(connectionString));
            _nonce = nonce;
            Cursor = cursor;
        }

        internal SqlWriteFeedCursor Cursor { get; }

        // OpenOwnedFixtureTransport sets exactly these transport options on
        // every physical open. Ignore only those overrides, not endpoint,
        // security options or any other connection-string setting.
        internal static SqlConnectionStringBuilder ComparableTarget(SqlConnectionStringBuilder builder) =>
            new(builder.ConnectionString)
            {
                ConnectTimeout = 5, ConnectRetryCount = 0, Pooling = false, Enlist = false,
                ApplicationName = "GMC S1 owned fixture"
            };

        internal void RequireTarget(SqlConnectionStringBuilder candidate) => RequireTargetMatch(_target, candidate);

        internal static void RequireTargetMatch(SqlConnectionStringBuilder expected, SqlConnectionStringBuilder candidate)
        {
            if (!string.Equals(candidate.DataSource, expected.DataSource, StringComparison.Ordinal) ||
                !string.Equals(candidate.InitialCatalog, expected.InitialCatalog, StringComparison.Ordinal) ||
                !expected.EquivalentTo(ComparableTarget(candidate)))
                throw new InvalidOperationException("Owned shell target cannot be replaced.");
        }

        internal void RequireNonce(string nonce)
        {
            if (!string.Equals(nonce, _nonce, StringComparison.Ordinal))
                throw new InvalidOperationException("Owned shell fixture nonce cannot be replaced.");
        }

        internal void RequireEpoch(Guid epoch) =>
            SqlWorkspaceStartupAdmission.RequireEpoch(Cursor.ProtocolEpoch, epoch);

        // A paged feed can remain partial, but it cannot originate before the
        // admitted complete launch cursor or from a new tracking generation.
        internal bool AllowsCursor(SqlWriteFeedCursor cursor) =>
            cursor.ProtocolEpoch == Cursor.ProtocolEpoch &&
            cursor.TrackingStartVersion == Cursor.TrackingStartVersion &&
            cursor.JournalTableObjectId == Cursor.JournalTableObjectId &&
            cursor.Version >= Cursor.Version;
    }

    public static bool Active => _ownedProfileRoot is not null;
    public static bool IsRetiredLaunch(IEnumerable<string> args) =>
        args.Any(arg => string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "--demo-launch", StringComparison.OrdinalIgnoreCase));

    public static void RequireExplicitLaunch(IEnumerable<string> args, string? localData, string? executable)
    {
        if (IsRetiredLaunch(args)) throw new InvalidOperationException("Старый тестовый запуск отключён.");
        if (string.IsNullOrWhiteSpace(localData) || string.IsNullOrWhiteSpace(executable) ||
            !Path.IsPathFullyQualified(localData) || !Path.IsPathFullyQualified(executable)) return;
        var root = Path.Combine(Path.GetFullPath(localData), "GMC-Smeta-Demo", "CSharp");
        if (IsWithin(root, executable))
            throw new InvalidOperationException("Запуск из прежнего тестового каталога запрещён.");
    }

    // Preserve the installed S-01 directory contract independently of retired launch arguments.
    private static string OwnedShellRoot(string localData) =>
        Path.Combine(localData, "GMC-Smeta-Demo", "CSharp", "owned-s01");

    internal static bool IsOwnedShellInstallation(string localData, string? executable, string? baseDirectory) =>
        Path.IsPathFullyQualified(localData) &&
        (IsWithin(OwnedShellRoot(localData), executable) ||
         IsWithin(OwnedShellRoot(localData), baseDirectory));

    internal static void RequireNotOwnedShellInstallation(string localData, string? executable, string? baseDirectory)
    {
        if (IsOwnedShellInstallation(localData, executable, baseDirectory))
            throw new InvalidOperationException("В тестовой установке S-01 обычный запуск запрещён.");
    }

    internal static string RequireOwnedShellInstallation(string localData, string? executable, string? baseDirectory)
    {
        if (!Path.IsPathFullyQualified(localData) || executable is null || baseDirectory is null)
            throw new InvalidOperationException("An isolated owned S-01 installation is required.");
        // Unlike the denial gate, positive admission requires BOTH paths
        // and must reject symlinks, junctions and alternate path spellings.
        var root = OwnedShellRoot(localData);
        if (!IsUnredirectedProfilePath(root, executable) || !IsUnredirectedProfilePath(root, baseDirectory))
            throw new InvalidOperationException("An isolated owned S-01 installation is required.");
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(executable)), directory, StringComparison.Ordinal) ||
            !File.Exists(executable) || !Directory.Exists(directory))
            throw new InvalidOperationException("The owned executable and assembly must share one installation.");
        return directory;
    }

    public static bool IsWithin(string root, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ||
            string.IsNullOrWhiteSpace(candidate) || !Path.IsPathFullyQualified(candidate)) return false;
        try
        {
            var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
            return path.Equals(parent, comparison) || path.StartsWith(prefix, comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    // Lexical containment alone does not stop NTFS junctions or symlinks.
    // Reject redirects in every existing component, including the profile root
    // and its parents. Missing components may be created by the caller.
    public static string RequireUnredirectedProfilePath(string root, string candidate)
    {
        IsolatedWindowsPaths.Validate(root);
        IsolatedWindowsPaths.Validate(candidate);
        // Path.GetFullPath silently expands 8.3 short aliases component-wise, so
        // the canonical checks below never see them. Compare the raw form: any
        // difference means the OS resolved a short name — reject it outright.
        var raw = candidate.Replace('/', Path.DirectorySeparatorChar);
        if (!string.Equals(Path.GetFullPath(raw), raw, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Альтернативное имя или перенаправление тестового пути запрещено: " + candidate);
        if (!IsWithin(root, candidate))
            throw new InvalidOperationException("Путь находится вне тестового профиля.");
        var full = Path.GetFullPath(raw);
        IsolatedWindowsPaths.RequireExactRootPrefix(root, full);
        IsolatedWindowsPaths.RequireLocalDrive(full);
        for (string? part = full; part is not null; part = Path.GetDirectoryName(part))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(part); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Перенаправление файлов тестового профиля запрещено: " + part);
            IsolatedWindowsPaths.RequireCanonicalComponent(part, (attributes & FileAttributes.Directory) != 0);
        }
        return full;
    }

    public static string ProfilePath(string path) => Active
        ? RequireUnredirectedProfilePath(ProfileRoot, path)
        : path;

    public static bool IsUnredirectedProfilePath(string root, string candidate)
    {
        try { RequireUnredirectedProfilePath(root, candidate); return true; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    public static string EnsureProfileDirectory(string path)
    {
        var safe = ProfilePath(path);
        Directory.CreateDirectory(safe);
        return ProfilePath(safe);
    }

    public static string ProfileRoot => _ownedProfileRoot ?? throw new InvalidOperationException("No isolated profile.");

    // Snapshot the real data roots before ConfigureProcess redirects APPDATA and
    // LOCALAPPDATA. Explicit exports may leave the current isolated profile, but
    // must not write into the original application data or another isolated profile.
    private static readonly Lazy<string[]> OriginalDataRoots = new(() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetEnvironmentVariable("APPDATA"),
        Environment.GetEnvironmentVariable("LOCALAPPDATA")
    }.Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
        .Select(path => Path.GetFullPath(path!))
        .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        .ToArray());

    internal static IReadOnlyList<string> ProtectedExportRoots => OriginalDataRoots.Value;

    public static string ApplicationData => Active
        ? ProfilePath(Path.Combine(ProfileRoot, "profile"))
        : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string LocalData => Active
        ? ProfilePath(Path.Combine(ProfileRoot, "local"))
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    internal static void ConfigureOwnedProcess(SqlWorkspaceStartupAdmission.OwnedStartupLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (OwnedShellActive || !lease.HasRetainedTransport || lease.Cursor.IsPartial)
            throw new InvalidOperationException("Owned shell requires an unused admitted startup transport.");
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var install = RequireOwnedShellInstallation(localData, Environment.ProcessPath, AppContext.BaseDirectory);
        if (!string.Equals(install, lease.InstallDirectory, StringComparison.Ordinal))
            throw new InvalidOperationException("Owned shell installation changed.");
        SqlWorkspaceStartupAdmission.RequireTarget(lease.ConnectionString,
            SqlWorkspaceStartupProtocol.OwnedSchema32, lease.Nonce, lease.Cursor.ProtocolEpoch);
        var root = Path.Combine(localData, "GMC-Smeta-Demo", "CSharp", "owned-s01-profiles");
        _ = ProtectedExportRoots;
        _ownedBinding = new OwnedSessionBinding(lease.ConnectionString, lease.Nonce, lease.Cursor);
        _ownedProfileRoot = RequireUnredirectedProfilePath(root, Path.Combine(root, lease.Nonce));
        ConfigureIsolatedProfile(lease.ConnectionString);
    }

    private static void ConfigureIsolatedProfile(string connectionString)
    {
        // Before the first startup trace or WPF resource is initialized.
        Environment.SetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR", null);
        var profile = ProfileRoot;
        _ = ProtectedExportRoots; // capture before replacing the process environment
        EnsureProfileDirectory(ApplicationData);
        EnsureProfileDirectory(LocalData);
        var temp = EnsureProfileDirectory(Path.Combine(profile, "temp"));
        Environment.SetEnvironmentVariable("TEMP", temp);
        Environment.SetEnvironmentVariable("TMP", temp);
        Environment.SetEnvironmentVariable("APPDATA", ApplicationData);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", LocalData);
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_DATABASE", null);
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", connectionString);
        Environment.SetEnvironmentVariable("GMC_SMETA_HOME", null);
        Environment.SetEnvironmentVariable("GMC_SMETA_LAUNCHER", null);
        Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE", "1");
        Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART", "0");
        foreach (var module in new[] { "PTO", "LETTERS", "PASSPORTS" })
        {
            var path = Path.Combine(profile, "workspace", module);
            EnsureProfileDirectory(path);
            Environment.SetEnvironmentVariable("GMC_SMETA_" + module + "_ROOT", path);
        }
    }

    public static void ValidateConnection(SqlConnectionStringBuilder builder)
    {
        if (OwnedShellActive)
        {
            RequireOwnedProcessTarget(builder);
            return;
        }
        if (builder.InitialCatalog.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Подключение к прежней тестовой базе запрещено.");
    }
}
