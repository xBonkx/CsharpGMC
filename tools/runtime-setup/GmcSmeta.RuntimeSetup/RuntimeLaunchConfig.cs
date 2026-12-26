using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Read-only provisioning of the existing runtime binding, not an installer or
// a replacement for startup admission. The approved local-test target remains
// SqlRuntimeInstallTarget; this helper does not discover servers/databases.
internal static class RuntimeLaunchConfig
{
    internal static (string Deployment, Guid Epoch, int ContractVersion) ReadInstalled(
        SqlConnection conn, SqlRuntimeInstallTarget target, bool requireExactManifest)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn, tx);
        using var command = new SqlCommand("""
            SELECT r.deployment_id,p.epoch,r.contract_version
            FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
            WHERE r.id=1 AND p.protocol_version=2;
            """, conn, tx) { CommandTimeout = 10 };
        string deployment;
        Guid epoch;
        int version;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidOperationException("No matching installed runtime deployment.");
            deployment = reader.GetString(0);
            epoch = reader.GetGuid(1);
            version = reader.GetInt32(2);
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty ||
                !SqlRuntimeSecurity.SupportedContractVersion(version) || reader.Read())
                throw new InvalidOperationException("Ambiguous installed deployment.");
        }
        if ((requireExactManifest || version == SqlRuntimeSecurity.GuidContractVersion) &&
            !SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn, tx, deployment, epoch, version))
            throw new InvalidOperationException("Exact installed runtime generation/manifest required.");
        tx.Commit(); // closes read-only Snapshot; no DDL, grants, or journal writes
        return (deployment, epoch, version);
    }

    internal static string Connection(string approvedConnection)
    {
        var approved = new SqlConnectionStringBuilder(approvedConnection);
        SqlRuntimeAdmission.LaunchBinding.ValidateTransport(approved);
        if (!approved.IntegratedSecurity || !string.IsNullOrEmpty(approved.UserID) ||
            !string.IsNullOrEmpty(approved.Password) || approved.Authentication != SqlAuthenticationMethod.NotSpecified)
            throw new InvalidOperationException("Only password-free Windows integrated authentication may be exported.");
        // Copy only the exact verified destination/transport, never admin-only
        // connection behavior, authentication overrides, or arbitrary options.
        return new SqlConnectionStringBuilder
        {
            DataSource = approved.DataSource,
            InitialCatalog = approved.InitialCatalog,
            IntegratedSecurity = true,
            Encrypt = approved.Encrypt,
            TrustServerCertificate = false,
            PersistSecurityInfo = false
        }.ConnectionString;
    }

    internal static string ValidateNewPath(string requested)
    {
        // Output is explicitly named on a local disk; no UNC/device paths,
        // alternate data streams, or reparse-point traversal are accepted.
        if (!Path.IsPathFullyQualified(requested) || requested.Length < 3 ||
            !char.IsAsciiLetter(requested[0]) || requested[1] != ':' || requested[2] is not ('\\' or '/') ||
            requested.AsSpan(2).Contains(':'))
            throw new InvalidOperationException("Use an absolute local output path.");
        var path = Path.GetFullPath(requested);
        if (!string.Equals(Path.GetFileName(path), "runtime-launch.json", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new InvalidOperationException("Use runtime-launch.json on a local fixed drive.");
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(path)!); directory is not null; directory = directory.Parent)
        {
            if ((File.GetAttributes(directory.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidOperationException("Output parent must be an existing ordinary directory.");
        }
        try
        {
            _ = File.GetAttributes(path);
            throw new InvalidOperationException("Output already exists; it will not be overwritten.");
        }
        catch (FileNotFoundException) { }
        return path;
    }

    internal static void WriteNew(string path, string connection, string deployment, Guid epoch, int contractVersion)
    {
        path = ValidateNewPath(path);
        connection = Connection(connection);
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty ||
            !SqlRuntimeSecurity.SupportedContractVersion(contractVersion))
            throw new InvalidOperationException("Exact installed runtime binding required.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            ConnectionString = connection,
            Deployment = deployment,
            Epoch = epoch.ToString("N"),
            ContractVersion = contractVersion
        });
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".runtime-launch-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            // Recheck parent/output after preparing the same-directory file;
            // Move without overwrite is the only publication operation.
            ValidateNewPath(path);
            File.Move(temporary, path, overwrite: false);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }
}
