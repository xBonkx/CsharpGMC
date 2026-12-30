using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace GmcSmeta.RuntimeLaunch;

/// <summary>Explicit, per-installation S-01 selection. Never discovers SQL or
/// changes an installation or database. The application still owns admission.</summary>
internal sealed class OfficeRuntimeLaunchProfile
{
    internal const string ConfigName = "runtime-launch.json";
    internal const int MaxConfigBytes = 16 * 1024;
    internal const string ApprovedResource = "GmcSmeta.OfficeRuntimeBinding.json";
    private const string InvalidConfig = "Некорректная настройка S-01 runtime-launch.json. Обратитесь к администратору; обычный режим не запущен.";
    private readonly string _connectionString, _deployment, _epoch;
    private readonly int _contractVersion;

    private OfficeRuntimeLaunchProfile(string connectionString, string deployment, string epoch, int contractVersion)
    {
        _connectionString = connectionString;
        _deployment = deployment;
        _epoch = epoch;
        _contractVersion = contractVersion;
    }

    internal static OfficeRuntimeLaunchProfile? Read(string installationRoot)
    {
        try
        {
            RequireOrdinaryDirectory(installationRoot);
            var path = Path.Combine(installationRoot, ConfigName);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException)
            {
                // A dangling link or unusual directory entry is not absence.
                if (Directory.EnumerateFileSystemEntries(installationRoot, ConfigName).Any())
                    throw new InvalidOperationException(InvalidConfig);
                // Only genuine absence selects the administrator-approved
                // resource compiled into this exact release. Invalid local
                // configuration never gets silently replaced by the default.
                return ReadEmbedded();
            }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidOperationException(InvalidConfig);
            return ReadFile(path, approvedDefault: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(InvalidConfig);
        }
    }

    private static OfficeRuntimeLaunchProfile ReadFile(string path, bool approvedDefault)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidOperationException(InvalidConfig);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var profile = ReadStream(stream, approvedDefault);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidOperationException(InvalidConfig);
        return profile;
    }

    // Used by the release build preflight; no SQL or credential discovery.
    internal static void RequireApprovedFile(string path) => _ = ReadFile(path, approvedDefault: true);

    private static OfficeRuntimeLaunchProfile? ReadEmbedded()
    {
        using var stream = typeof(OfficeRuntimeLaunchProfile).Assembly.GetManifestResourceStream(ApprovedResource);
        // Ordinary development and isolated test binaries contain no binding.
        return stream is null ? null : ReadStream(stream, approvedDefault: true);
    }

    internal static OfficeRuntimeLaunchProfile ReadApprovedBytes(byte[] bytes) => Parse(bytes, approvedDefault: true);

    private static OfficeRuntimeLaunchProfile ReadStream(Stream stream, bool approvedDefault)
    {
        if (stream.Length is <= 0 or > MaxConfigBytes) throw new InvalidOperationException(InvalidConfig);
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidOperationException(InvalidConfig);
        return Parse(bytes, approvedDefault);
    }

    private static OfficeRuntimeLaunchProfile Parse(byte[] bytes, bool approvedDefault)
    {
        try
        {
            if (bytes.Length is <= 0 or > MaxConfigBytes) throw new InvalidOperationException(InvalidConfig);
            // Admin files written by Windows PowerShell may contain a UTF-8 BOM.
            ReadOnlyMemory<byte> json = bytes;
            if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException(InvalidConfig);
            var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Name is not ("ConnectionString" or "Deployment" or "Epoch" or "ContractVersion") ||
                    !properties.TryAdd(property.Name, property.Value))
                    throw new InvalidOperationException(InvalidConfig);
            string Text(string name) => properties.TryGetValue(name, out var item) &&
                item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } value
                    ? value : throw new InvalidOperationException(InvalidConfig);
            var connection = Text("ConnectionString");
            var deployment = Text("Deployment");
            var epoch = Text("Epoch");
            var contractVersion = 1;
            if (properties.TryGetValue("ContractVersion", out var version))
            {
                if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out contractVersion))
                    throw new InvalidOperationException(InvalidConfig);
            }
            else if (approvedDefault) throw new InvalidOperationException(InvalidConfig);
            if (!CanonicalPin(deployment) || !CanonicalPin(epoch) || contractVersion is not (1 or 2))
                throw new InvalidOperationException(InvalidConfig);
            RequireExplicitWindowsTls(connection, approvedDefault);
            return new OfficeRuntimeLaunchProfile(connection, deployment, epoch, contractVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException)
        {
            // SQL target, connection string and JSON values never enter a dialog or log.
            throw new InvalidOperationException(InvalidConfig);
        }
    }

    private static bool CanonicalPin(string value) => value.Length == 32 &&
        Guid.TryParseExact(value, "N", out var parsed) && parsed != Guid.Empty &&
        string.Equals(value, parsed.ToString("N"), StringComparison.Ordinal);

    // Explicit Windows/TLS profile only. No SQL login/password in the local file.
    // The application's native SQL client checks the complete transport,
    // protocol, owner, deployment and epoch before opening the workspace.
    private static void RequireExplicitWindowsTls(string connection, bool approvedDefault)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connection };
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Value(params string[] aliases)
        {
            string? found = null;
            foreach (var key in aliases)
                if (builder.TryGetValue(key, out var raw))
                {
                    if (found is not null) throw new InvalidOperationException(InvalidConfig);
                    found = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture)?.Trim() ?? "";
                    used.Add(key);
                }
            return found ?? "";
        }
        static bool Is(string value, params string[] choices) => choices.Contains(value, StringComparer.OrdinalIgnoreCase);
        var server = Value("Data Source", "Server", "Address", "Addr", "Network Address");
        var database = Value("Initial Catalog", "Database");
        // The default is only the existing approved Office endpoint/catalog,
        // never a copied pilot, guessed server or arbitrary package target.
        if (approvedDefault &&
            (!string.Equals(server, "tcp:DIMA,1433", StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(database, "GmcSmetaPilot_Cutover_20261125", StringComparison.Ordinal)))
            throw new InvalidOperationException(InvalidConfig);
        if (string.IsNullOrWhiteSpace(server) || server.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(database) || Is(database, "master", "model", "msdb", "tempdb") ||
            database.StartsWith("GmcSmetaPilot_SqlConcur_", StringComparison.OrdinalIgnoreCase) ||
            !Is(Value("Integrated Security", "Trusted_Connection"), "true", "yes", "sspi") ||
            !Is(Value("Encrypt"), "true", "yes", "mandatory", "strict") ||
            !Is(Value("TrustServerCertificate", "Trust Server Certificate"), "false", "no") ||
            !Is(Value("MultipleActiveResultSets", "Multiple Active Result Sets"), "", "false", "no") ||
            !Is(Value("Persist Security Info", "PersistSecurityInfo"), "", "false", "no") ||
            !Is(Value("ApplicationIntent", "Application Intent"), "", "ReadWrite"))
            throw new InvalidOperationException(InvalidConfig);
        // Existing runtime configuration may disable pooling/enlist and specify timeouts.
        if (!approvedDefault)
        {
            _ = Value("Pooling"); _ = Value("Enlist");
            _ = Value("ConnectRetryCount", "Connect Retry Count");
            _ = Value("ConnectRetryInterval", "Connect Retry Interval");
            _ = Value("Connect Timeout", "Connection Timeout", "Timeout");
            _ = Value("Application Name", "App");
        }
        if (used.Count != builder.Count) throw new InvalidOperationException(InvalidConfig);
    }

    internal const string RequiredFile = "s01-office-runtime-required.txt";
    internal const string RequiredMarker = "GMC-S01-OFFICE-RUNTIME-REQUIRED-1";
    internal static void RequireOrdinaryDirectory(string directory)
    {
        var attributes = File.GetAttributes(directory);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new InvalidOperationException(InvalidConfig);
    }

    // Strict bridge for the exact envelope emitted by the previous ordinary
    // updater. Other command lines (including standalone --open) are not an
    // Office launch binding; the guarded runtime admission still runs first.
    internal static bool IsOfficeTransitionArguments(string[] args)
    {
        if (args.Length == 0) return true;
        if (args.Length is not (3 or 5) || args[0] != "--restart-after" ||
            !Int32.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            pid <= 0 || pid.ToString(CultureInfo.InvariantCulture) != args[1] ||
            !Int64.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks <= 0 || ticks > DateTime.MaxValue.Ticks || ticks.ToString(CultureInfo.InvariantCulture) != args[2])
            return false;
        return args.Length == 3 || (args[3] == "--open" &&
            Int32.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
            id > 0 && id.ToString(CultureInfo.InvariantCulture) == args[4]);
    }

    internal string[] Arguments =>
        [_contractVersion == 2 ? "--s01-runtime-guid" : "--s01-runtime", _deployment, _epoch];

    internal void ApplyEnvironment(Action<string, string?> set)
    {
        set("GMC_SMETA_SQL_CONNECTION", _connectionString);
        set("GMC_S01_STRICT_META_REV", null);
        set("GMC_SMETA_DEMO", null);
        set("GMC_SMETA_STARTUP_TRACE_DIR", null);
        set("GMC_SMETA_TEST_DIAGNOSTICS_DIR", null);
        set("GMC_SMETA_TEST_DIAGNOSTICS_SHA", null);
        set("GMC_SMETA_AUTO_RESTART", "0");
    }
}
