using System.Data.Common;
using System.IO;
using System.Text.Json;

namespace GmcSmeta.RuntimeLaunch;

/// <summary>Explicit, per-installation S-01 selection. Never discovers SQL or
/// changes an installation or database. The application still owns admission.</summary>
internal sealed class OfficeRuntimeLaunchProfile
{
    internal const string ConfigName = "runtime-launch.json";
    private const int MaxConfigBytes = 16 * 1024;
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
                return null;
            }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidOperationException(InvalidConfig);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaxConfigBytes) throw new InvalidOperationException(InvalidConfig);
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 ||
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidOperationException(InvalidConfig);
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
            if (properties.TryGetValue("ContractVersion", out var version) &&
                (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out contractVersion)))
                throw new InvalidOperationException(InvalidConfig);
            if (!CanonicalPin(deployment) || !CanonicalPin(epoch) || contractVersion is not (1 or 2))
                throw new InvalidOperationException(InvalidConfig);
            RequireExplicitWindowsTls(connection);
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
    private static void RequireExplicitWindowsTls(string connection)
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
        _ = Value("Pooling"); _ = Value("Enlist");
        _ = Value("ConnectRetryCount", "Connect Retry Count");
        _ = Value("ConnectRetryInterval", "Connect Retry Interval");
        _ = Value("Connect Timeout", "Connection Timeout", "Timeout");
        _ = Value("Application Name", "App");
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
