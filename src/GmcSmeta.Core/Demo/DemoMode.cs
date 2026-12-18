using System.Data;
using GmcSmeta.Core.Db;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Demo;

/// <summary>Temporary native SQL Server test mode, not a second storage backend.</summary>
public static class DemoMode
{
    public const string Prefix = "GmcSmetaPilot_Test_Agreement_Demo_";
    // Local default instance only. The demo build runs on the same PC as the
    // generated test databases; SQL Server Express is not required.
    public const string LocalServer = @"lpc:.";
    public const string Marker = "gmc_demo_ready";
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

    public static bool Active => _ownedProfileRoot is not null || IsRequested(Environment.GetCommandLineArgs().Skip(1));
    public static bool SmokeTest => IsSmokeRequested(Environment.GetCommandLineArgs().Skip(1));
    public static bool IsSmokeRequested(IEnumerable<string> args)
    {
        var items = args.ToArray();
        return IsRequested(items) && items.Contains("--smoke-test");
    }

    // Best-effort diagnostics in the isolated local DEMO profile; never change
    // the result of a database guard or try an office path if logging fails.
    public static void ResetSmokeReport()
    {
        if (!SmokeTest) return;
        try { File.Delete(ProfilePath(Path.Combine(ProfileRoot, "smoke-error.txt"))); }
        catch { /* diagnostic only */ }
    }

    public static void ReportSmokeFailure(string phase, Exception? error = null)
    {
        if (!SmokeTest) return;
        try
        {
            var root = ProfileRoot;
            EnsureProfileDirectory(root);
            File.AppendAllText(ProfilePath(Path.Combine(root, "smoke-error.txt")),
                $"{DateTime.UtcNow:O} {phase}" +
                (error is null ? "" : $" · {error.GetType().Name}: {error.Message}") +
                Environment.NewLine);
        }
        catch { /* diagnostic only */ }
    }
    public static bool IsRequested(IEnumerable<string> args) =>
        args.Any(arg => string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "--demo-launch", StringComparison.OrdinalIgnoreCase));

    public static string DatabaseFromArgs(IEnumerable<string> args)
    {
        var items = args.ToArray();
        if (items.Length is not (2 or 3) || items[0] != "--demo" ||
            (items.Length == 3 && items[2] != "--smoke-test") ||
            !Regex.IsMatch(items[1], @"\A" + Prefix + @"[0-9a-f]{12}\z", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Запуск: --demo GmcSmetaPilot_Test_Agreement_Demo_<идентификатор>.");
        return items[1];
    }

    // A versioned EXE in the dedicated test installation is never an office
    // entry point, even when Explorer supplies inherited office SQL settings.
    public static void RequireExplicitLaunch(IEnumerable<string> args, string? localData, string? executable)
    {
        var items = args.ToArray();
        if (IsRequested(items))
        {
            DatabaseFromArgs(items);
            return;
        }
        if (string.IsNullOrWhiteSpace(localData) || string.IsNullOrWhiteSpace(executable) ||
            !Path.IsPathFullyQualified(localData) || !Path.IsPathFullyQualified(executable)) return;
        var root = Path.Combine(Path.GetFullPath(localData), "GMC-Smeta-Demo", "CSharp");
        if (IsWithin(root, executable))
            throw new InvalidOperationException("Откройте тестовую программу отдельным ярлыком --demo.");
    }

    // Keep owned S-01 clients under the installed test tree, never the
    // normal DEMO database profile or a path inherited from the launcher.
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
        DemoWindowsPaths.Validate(root);
        DemoWindowsPaths.Validate(candidate);
        // Path.GetFullPath silently expands 8.3 short aliases component-wise, so
        // the canonical checks below never see them. Compare the raw form: any
        // difference means the OS resolved a short name — reject it outright.
        var raw = candidate.Replace('/', Path.DirectorySeparatorChar);
        if (!string.Equals(Path.GetFullPath(raw), raw, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Альтернативное имя или перенаправление тестового пути запрещено: " + candidate);
        if (!IsWithin(root, candidate))
            throw new InvalidOperationException("Путь находится вне тестового профиля.");
        var full = Path.GetFullPath(raw);
        DemoWindowsPaths.RequireExactRootPrefix(root, full);
        DemoWindowsPaths.RequireLocalDrive(full);
        for (string? part = full; part is not null; part = Path.GetDirectoryName(part))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(part); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Перенаправление файлов тестового профиля запрещено: " + part);
            DemoWindowsPaths.RequireCanonicalComponent(part, (attributes & FileAttributes.Directory) != 0);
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

    private static string CurrentDatabase => DatabaseFromArgs(Environment.GetCommandLineArgs().Skip(1));

    // Capture the real Windows root once, before overriding process environment.
    private static readonly Lazy<string> DemoProfileRoot = new(() => ResolveProfileRoot(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), CurrentDatabase));

    public static string ProfileRoot => _ownedProfileRoot ?? DemoProfileRoot.Value;

    // Snapshot the real data roots before ConfigureProcess redirects APPDATA and
    // LOCALAPPDATA. Explicit exports may leave the current DEMO profile, but
    // must not write into the original application data or another DEMO profile.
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

    public static string ResolveProfileRoot(string localData, string database)
    {
        DatabaseFromArgs(["--demo", database]);
        if (string.IsNullOrWhiteSpace(localData) || !Path.IsPathFullyQualified(localData) ||
            localData.StartsWith(@"\\", StringComparison.Ordinal) || localData.StartsWith("//", StringComparison.Ordinal))
            throw new InvalidOperationException("Не найден локальный профиль Windows для тестового режима.");
        return Path.Combine(Path.GetFullPath(localData), "GMC-Smeta-Demo", "CSharp", database);
    }

    public static string ApplicationData => Active
        ? ProfilePath(Path.Combine(ProfileRoot, "profile"))
        : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string LocalData => Active
        ? ProfilePath(Path.Combine(ProfileRoot, "local"))
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string CreateConnectionString(string database)
    {
        DatabaseFromArgs(["--demo", database]);
        return new SqlConnectionStringBuilder
        {
            DataSource = LocalServer,
            InitialCatalog = database,
            IntegratedSecurity = true,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = true, // local Shared Memory only, never the office TLS profile
            ConnectTimeout = 5,
            ApplicationName = "GMC-Smeta C# DEMO"
        }.ConnectionString;
    }

    public static void ConfigureProcess(string[] args)
    {
        var database = DatabaseFromArgs(args);
        ConfigureIsolatedProfile(CreateConnectionString(database));
    }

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

    public static void ValidateConnection(SqlConnectionStringBuilder builder,
        IEnumerable<string> args)
    {
        if (OwnedShellActive)
        {
            RequireOwnedProcessTarget(builder);
            return;
        }
        var items = args.ToArray();
        if (!IsRequested(items))
        {
            if (builder.InitialCatalog.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Откройте тестовую базу отдельным ярлыком --demo.");
            return;
        }
        var database = DatabaseFromArgs(items);
        if (!string.Equals(builder.InitialCatalog, database, StringComparison.Ordinal) ||
            !string.Equals(builder.DataSource, LocalServer, StringComparison.OrdinalIgnoreCase) ||
            !builder.IntegratedSecurity || !string.IsNullOrEmpty(builder.AttachDBFilename) ||
            !string.IsNullOrEmpty(builder.FailoverPartner))
            throw new InvalidOperationException("Тестовый запуск привязан к своей локальной базе.");
    }

    private const string IdentitySql = """
        SELECT DB_NAME(),
          CONVERT(nvarchar(128),SERVERPROPERTY('ComputerNamePhysicalNetBIOS')),
          CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),
          CONVERT(nvarchar(128),CONNECTIONPROPERTY('net_transport')),
          (SELECT CONVERT(nvarchar(128),[value]) FROM dbo.meta WHERE [key]=N'gmc_demo_ready'),
          (SELECT CONVERT(nvarchar(32),[value]) FROM dbo.meta WHERE [key]=N'schema_version')
        """;

    public static void ValidateIdentity(IDataRecord row, string database, string machine)
    {
        string Text(int index) => row.IsDBNull(index) ? "" : Convert.ToString(row.GetValue(index)) ?? "";
        var instance = Text(2);
        // The local default instance reports NULL/empty; named local installs
        // report their instance name. The endpoint itself is pinned to lpc:.
        var defaultInstance = string.IsNullOrWhiteSpace(instance) ||
            instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase);
        if (Text(0) != database || !Text(1).Equals(machine, StringComparison.OrdinalIgnoreCase) ||
            !defaultInstance ||
            !Text(3).Equals("Shared memory", StringComparison.OrdinalIgnoreCase) ||
            Text(4) != database || Text(5) != "32")
            throw new InvalidOperationException("Тестовая база, локальный сервер, метка готовности или схема 32 не подтверждены.");
    }

    public static void VerifyDatabase(SqlConnection connection)
    {
        if (OwnedShellActive) throw new InvalidOperationException("Legacy DEMO admission is not owned admission.");
        if (!Active) return;
        using var cmd = new SqlCommand(IdentitySql, connection);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Не удалось проверить тестовую базу.");
        ValidateIdentity(reader, CurrentDatabase, Environment.MachineName);
    }

    public static async Task VerifyDatabaseAsync(SqlConnection connection, CancellationToken token)
    {
        if (OwnedShellActive) throw new InvalidOperationException("Legacy DEMO admission is not owned admission.");
        if (!Active) return;
        using var cmd = new SqlCommand(IdentitySql, connection);
        using var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("Не удалось проверить тестовую базу.");
        ValidateIdentity(reader, CurrentDatabase, Environment.MachineName);
    }
}
