using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Explicit non-UI admission probe for an existing owned LocalDB fixture. Never opens a legacy workspace.</summary>
internal static class OwnedWorkspaceStartupProbe
{
    internal const string Switch = "--s01-owned-startup-check";

    internal static bool IsRequested(string[] args) =>
        args.Any(arg => string.Equals(arg, Switch, StringComparison.OrdinalIgnoreCase));

    internal static int Run(string[] args)
    {
        if (args is not [Switch, var nonce, var epochText] ||
            !Guid.TryParseExact(nonce, "N", out _) ||
            !Guid.TryParseExact(epochText, "N", out var epoch) || epoch == Guid.Empty)
        {
            Console.Error.WriteLine("Expected --s01-owned-startup-check <owned-nonce-N> <protocol-epoch-N>.");
            return 2;
        }

        var connectionString = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("An explicit owned SQL fixture is required.");
            return 2;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            _ = SqlWorkspaceStartupAdmission.ReadOwnedSchema32Async(connectionString, nonce, epoch,
                static (_, _, _, _) => true, timeout.Token).GetAwaiter().GetResult();
            Console.WriteLine("PASS owned_schema32_startup_admission");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
            Microsoft.Data.SqlClient.SqlException or OperationCanceledException)
        {
            // Connection strings and fixture identities must not leak on rejected probes.
            Console.Error.WriteLine("Owned S-01 startup admission rejected: " + ex.GetType().Name);
            return 1;
        }
    }
}
