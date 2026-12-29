using System.Data;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Read-only exact status for office provisioning, including unknown outcomes.
// No automatic retry, reopen, protocol installation or access changes.
internal static class RuntimeOfficeProtocolSetup
{
    internal sealed record Configuration(string ConnectionString,string Server,string Database,Guid DatabaseGuid,
        bool ApproveOfficeProtocolInspection=false,string? Deployment=null,string? Epoch=null,int? ContractVersion=null);
    internal sealed record BuildIdentity(string Commit,string RuntimeSetupSha256,string CoreSha256);

    internal static int RunStatus(string path)
    {
        using var approval=JsonDocument.Parse(File.ReadAllText(path),new JsonDocumentOptions{AllowDuplicateProperties=false});
        var config=approval.RootElement.Deserialize<Configuration>(new JsonSerializerOptions{UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow}) ??
            throw new InvalidOperationException("Missing approved office inspection configuration.");
        if(!config.ApproveOfficeProtocolInspection || SqlRuntimeAdmission.Active || config.Server!=@"DIMA\SQLEXPRESS" ||
            config.Database!=SqlSchemaCompatibility.ApprovedCutoverDatabase || config.DatabaseGuid==Guid.Empty)
            throw new InvalidOperationException("Explicit approved office inspection and exact source identity required.");
        var target=new SqlConnectionStringBuilder(RuntimeLaunchConfig.Connection(config.ConnectionString));
        if(!string.Equals(target.DataSource,SqlSchemaCompatibility.ApprovedCutoverDnsSource,StringComparison.OrdinalIgnoreCase) ||
            target.InitialCatalog!=config.Database)
            throw new InvalidOperationException("Exact approved office TLS endpoint and catalog required.");
        if((config.Deployment is not null || config.Epoch is not null || config.ContractVersion is not null) &&
            (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(config.Deployment) ||
             !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(config.Epoch) ||
             config.ContractVersion is not int version || !SqlRuntimeSecurity.SupportedContractVersion(version)))
            throw new InvalidOperationException("Supply the complete exact installed deployment/epoch/contract or none.");
        target.Pooling=false; target.Enlist=false; target.ConnectRetryCount=0; target.ConnectTimeout=10;
        target.ApplicationName="GMC approved office S-01 status";
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();
        return Status(conn,config);
    }

    internal static BuildIdentity RequireBuild(string? commit)
    {
        if(commit is not {Length:40} || commit.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidOperationException("Exact lower-case installer Git revision required for inspection evidence.");
        string Hash(Assembly assembly)
        {
            var info=assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if(info is null || !info.Split('+','.').Contains(commit,StringComparer.Ordinal) || string.IsNullOrEmpty(assembly.Location))
                throw new InvalidOperationException("Build RuntimeSetup and Core from the explicitly approved revision; exact assembly evidence unavailable.");
            using var stream=File.OpenRead(assembly.Location);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        return new(commit,Hash(typeof(RuntimeOfficeProtocolSetup).Assembly),Hash(typeof(SqlRuntimeInstaller).Assembly));
    }

    internal static string RequireEvidenceDirectory(string? requested)
    {
        if(requested is null || !Path.IsPathFullyQualified(requested) || requested.Length<3 ||
            !char.IsAsciiLetter(requested[0]) || requested[1]!=':' || requested[2] is not ('\\' or '/') || requested.AsSpan(2).Contains(':'))
            throw new InvalidOperationException("Use an existing absolute local office evidence directory.");
        var directory=Path.GetFullPath(requested);
        if(new DriveInfo(Path.GetPathRoot(directory)!).DriveType!=DriveType.Fixed)
            throw new InvalidOperationException("Use a local fixed drive for native inspection evidence.");
        for(var parent=new DirectoryInfo(directory);parent is not null;parent=parent.Parent)
            if((File.GetAttributes(parent.FullName)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new InvalidOperationException("Evidence directory must exist and must not be redirected.");
        return directory;
    }

    private static int Status(SqlConnection conn,Configuration config)
    {
        using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlRuntimeInstallTarget.RequireExactAdministrator(conn,tx,config.Server,config.Database,config.DatabaseGuid);
        using var footprint=new SqlCommand(SqlWriteClientAdmission.ProtocolFootprintSql,conn,tx){CommandTimeout=10};
        var state=footprint.ExecuteScalar();
        bool exact=false;
        string status;
        if(Equals(state,0))
        {
            try{SqlRuntimeInstaller.RequirePristine(conn,tx);status="PRISTINE_FOOTPRINT_ONLY";}
            catch(InvalidOperationException){status="CONFLICTING_FOOTPRINT_REQUIRES_INSPECTION";}
        }
        else if(Equals(state,1) && config.Deployment is { } deployment && config.Epoch is { } epoch && config.ContractVersion is int version)
        {
            try{exact=SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,deployment,Guid.ParseExact(epoch,"N"),version);}
            catch(SqlException ex) when(ex.Number is 207 or 208) { }
            status=exact?"INSTALLED_EXACT_METADATA_ONLY":"PARTIAL_OR_UNVERIFIED_REQUIRES_INSPECTION";
        }
        else status=Equals(state,1)?"PROTOCOL_FOOTPRINT_EXPLICIT_BINDING_REQUIRED":"UNKNOWN_FOOTPRINT_REQUIRES_INSPECTION";
        SqlRuntimeInstallTarget.RequireExactAdministrator(conn,tx,config.Server,config.Database,config.DatabaseGuid);
        using var access=new SqlCommand("SELECT user_access_desc FROM sys.databases WHERE database_id=DB_ID();",conn,tx){CommandTimeout=10};
        var accessMode=access.ExecuteScalar() as string;
        tx.Commit();
        Console.WriteLine(JsonSerializer.Serialize(new{Status=status,AccessMode=accessMode,config.Server,config.Database,config.DatabaseGuid,
            ExactManifest=exact,RuntimeStartupVerified=false,ApplyExecuted=false,ProductionApplyRequiresExplicitApproval=true}));
        return exact?0:1;
    }
}
