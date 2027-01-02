using System.IO;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;

namespace GmcSmeta.App;

/// <summary>Explicit non-UI admission probe for an existing owned LocalDB fixture. Never opens a legacy workspace.</summary>
internal static class OwnedWorkspaceStartupProbe
{
    internal static int Run(string[] args)
    {
        if (!SqlWorkspaceStartupAdmission.TryParseOwnedProbe(args, out var nonce, out var epoch))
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
            // Exercise the real navigation projection rather than an admission-only
            // callback. The result is detached and no window or legacy connection opens.
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (IsolatedProfile.IsOwnedShellInstallation(localData, Environment.ProcessPath, AppContext.BaseDirectory))
            {
                // Exercise shell composition in a real isolated install without
                // starting WPF. A mixed installation cannot fall back to probing.
                _ = SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForShellAsync(connectionString, nonce!, epoch, timeout.Token)
                    .GetAwaiter().GetResult();
            }
            else
            {
                SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForProbeAsync(connectionString, nonce!, epoch, timeout.Token)
                    .GetAwaiter().GetResult();
            }
            Console.WriteLine("PASS owned_schema32_startup_admission");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or
            ArgumentException or Microsoft.Data.SqlClient.SqlException or OperationCanceledException)
        {
            // Connection strings and fixture identities must not leak on rejected probes.
            Console.Error.WriteLine("Owned S-01 startup admission rejected: " + ex.GetType().Name);
            return 1;
        }
    }
}
