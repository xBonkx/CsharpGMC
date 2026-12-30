using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Explicit admin-only, existing OFFICE runtime access maintenance. Never a
// protocol installer, legacy migration, principal/login creation or UI launch.
internal static class RuntimeOfficeAccessSetup
{
    internal sealed record Configuration(string ConnectionString,string Server,string Database,Guid DatabaseGuid,
        string Deployment,string Epoch,int ContractVersion,string ApprovedPrincipal,string ApprovedPrincipalSid,
        string EvidenceDirectory,bool ApproveOfficeClientAccess=false);
    internal sealed record Approved(Configuration Config,string Connection,Guid Epoch,byte[] PrincipalSid);

    // Same exact approved office source as OfficeLauncher and AgreementMigration.
    internal static Approved Validate(Configuration config)
    {
        if(!config.ApproveOfficeClientAccess || config.Server!=@"DIMA\SQLEXPRESS" ||
            config.Database!="GmcSmetaPilot_Cutover_20261125" || config.DatabaseGuid==Guid.Empty ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(config.Deployment) ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(config.Epoch) ||
            !SqlRuntimeSecurity.SupportedContractVersion(config.ContractVersion) ||
            config.ApprovedPrincipal is not {Length:>0 and <=128} name || name.Trim()!=name ||
            name.Any(char.IsControl) ||
            config.ApprovedPrincipalSid is not {Length:>2 and <=172} hex ||
            !hex.StartsWith("0x",StringComparison.Ordinal) || !Path.IsPathFullyQualified(config.EvidenceDirectory))
            throw new InvalidOperationException("Explicit approved office identity, existing mapped Windows principal/SID and evidence directory required.");
        byte[] sid;
        try {sid=Convert.FromHexString(hex[2..]);}
        catch(FormatException){throw new InvalidOperationException("Exact binary Windows principal SID required.");}
        if(sid.Length<8 || sid[0]!=1 || sid.Length!=8+4*sid[1])
            throw new InvalidOperationException("Exact binary Windows principal SID required.");
        var approved=RuntimeLaunchConfig.Connection(config.ConnectionString);
        var target=new SqlConnectionStringBuilder(approved);
        if(!string.Equals(target.DataSource,"tcp:DIMA,1433",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(target.InitialCatalog,config.Database,StringComparison.Ordinal))
            throw new InvalidOperationException("Only the explicitly approved office TLS endpoint and catalog are admitted.");
        target.Pooling=false; target.Enlist=false; target.ConnectRetryCount=0; target.ConnectTimeout=10;
        target.ApplicationName="GMC approved office S-01 access setup";
        return new(config,target.ConnectionString,Guid.ParseExact(config.Epoch,"N"),sid);
    }

    internal static Configuration ReadApproval(JsonElement approval)
    {
        if(approval.ValueKind!=JsonValueKind.Object || approval.EnumerateObject().GroupBy(p=>p.Name,StringComparer.Ordinal).Any(g=>g.Count()!=1))
            throw new InvalidOperationException("Exact non-duplicate office access configuration required.");
        return approval.Deserialize<Configuration>(new JsonSerializerOptions{UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow}) ??
            throw new InvalidOperationException("Missing approved office access configuration.");
    }

    internal sealed record State(bool Exists,bool Member,bool Ready);
    internal static int Run(string path,bool apply,string? exportPath=null)
    {
        using var approval=JsonDocument.Parse(File.ReadAllText(path));
        var config=ReadApproval(approval.RootElement);
        var approved=Validate(config);
        if(apply && exportPath is not null)throw new InvalidOperationException("Office role preparation and launch binding export are separate steps.");
        var launchPath=exportPath is null?null:RuntimeLaunchConfig.ValidateNewPath(exportPath);
        using var conn=new SqlConnection(approved.Connection);conn.Open();
        void Identity(SqlTransaction? tx=null)=>SqlRuntimeInstallTarget.RequireExactAdministrator(conn,tx,
            config.Server,config.Database,config.DatabaseGuid);
        void Installation(SqlTransaction tx)
        {
            Identity(tx);
            if(!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,config.Deployment,approved.Epoch,config.ContractVersion))
                throw new InvalidOperationException("Exact existing office S-01 deployment/epoch/manifest required; no protocol migration performed.");
        }
        State state;
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            Installation(tx); state=ReadState(conn,tx,approved);tx.Commit();
        }
        void Report(State current,string? backup=null)=>
            Console.WriteLine(JsonSerializer.Serialize(new{Status=current.Ready?"OFFICE_CLIENT_ACCESS_READY":"OFFICE_CLIENT_ACCESS_NOT_READY",
                RoleExists=current.Exists,ApprovedPrincipalEnrolled=current.Member,RolePermissionsVerified=current.Ready,
                config.Database,config.Deployment,config.Epoch,config.ContractVersion,Backup=backup,
                RuntimeStartupVerified=false,Scope="DATABASE_METADATA_ONLY"}));
        if(launchPath is not null)
        {
            if(!state.Ready)throw new InvalidOperationException("Approved office role preparation must be confirmed before exporting its launch binding.");
            RuntimeLaunchConfig.WriteNew(launchPath,config.ConnectionString,config.Deployment,approved.Epoch,config.ContractVersion);
            Console.WriteLine("OFFICE_RUNTIME_LAUNCH_CONFIG_CREATED; DATABASE_METADATA_ONLY; runtime startup not verified.");
            return 0;
        }
        if(!apply || state.Ready){Report(state);return state.Ready?0:1;}

        // An unknown previous COMMIT never launches an automatic retry. A
        // read-only status check above can verify readiness without mutation.
        Directory.CreateDirectory(config.EvidenceDirectory);
        var evidence=Path.Combine(config.EvidenceDirectory,"office-access-"+config.Deployment+".attempt.json");
        var stamp=Guid.NewGuid().ToString("N");
        using(var file=new FileStream(evidence,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
        {
            JsonSerializer.Serialize(file,new{config.Server,config.Database,config.DatabaseGuid,
                config.Deployment,config.Epoch,config.ContractVersion,config.ApprovedPrincipal,config.ApprovedPrincipalSid,BackupStamp=stamp});
            file.Flush(flushToDisk:true);
        }
        var backupPath=RuntimeDatabaseBackup.Create(conn,config.Database,()=>Identity(),stamp);
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            state=ProvisionApproved(conn,tx,approved);
            try{tx.Commit();}
            catch
            {
                Console.Error.WriteLine("UNKNOWN_COMMIT_REQUIRES_INSPECTION; use --office-client-access-status; do not retry.");
                Console.Error.WriteLine($"Verified backup: {backupPath}");
                throw;
            }
        }
        Report(state,backupPath); return 0;
    }

    internal static void RequireUninstalledAccessTarget(SqlConnection conn,SqlTransaction tx,Approved approved)
    {
        if(ReadState(conn,tx,approved).Exists)
            throw new InvalidOperationException("Existing office access role requires separate inspection; no implicit adoption.");
        // The observed office editing account has only direct reader/writer
        // memberships, ordinary CONNECT and no administrative role. Actual
        // inherited Windows token acceptance is a separate live check.
        using var q=new SqlCommand("""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM sys.database_principals p JOIN sys.server_principals sp ON sp.sid=p.sid
                WHERE p.sid=@sid AND CONVERT(varbinary(256),p.name)=CONVERT(varbinary(256),@name)
                  AND p.type='U' AND sp.type='U' AND sp.is_disabled=0
                  AND NOT EXISTS(SELECT 1 FROM sys.server_role_members sm WHERE sm.member_principal_id=sp.principal_id)
                  AND NOT EXISTS(SELECT 1 FROM sys.server_permissions pe WHERE pe.grantee_principal_id=sp.principal_id
                      AND (pe.state<>'G' OR pe.permission_name<>N'CONNECT SQL'))
                  AND (SELECT COUNT(*) FROM sys.database_role_members rm JOIN sys.database_principals rp ON rp.principal_id=rm.role_principal_id
                       WHERE rm.member_principal_id=p.principal_id AND rp.name IN(N'db_datareader',N'db_datawriter'))=2
                  AND NOT EXISTS(SELECT 1 FROM sys.database_role_members rm JOIN sys.database_principals rp ON rp.principal_id=rm.role_principal_id
                       WHERE rm.member_principal_id=p.principal_id AND rp.name NOT IN(N'db_datareader',N'db_datawriter'))
                  AND NOT EXISTS(SELECT 1 FROM sys.database_permissions pe WHERE pe.grantee_principal_id=p.principal_id
                       AND (pe.state<>'G' OR pe.permission_name NOT IN(N'CONNECT',N'SELECT',N'INSERT',N'UPDATE',N'DELETE',N'VIEW DEFINITION')))
                  AND NOT EXISTS(SELECT 1 FROM sys.schemas s WHERE s.principal_id=p.principal_id)
                  AND NOT EXISTS(SELECT 1 FROM sys.objects o WHERE o.principal_id=p.principal_id)
                  AND NOT EXISTS(SELECT 1 FROM sys.databases d WHERE d.database_id=DB_ID() AND d.owner_sid=p.sid))
              THEN 1 ELSE 0 END;
            """,conn,tx){CommandTimeout=10};
        q.Parameters.Add("@sid",SqlDbType.VarBinary,85).Value=approved.PrincipalSid;
        q.Parameters.Add("@name",SqlDbType.NVarChar,128).Value=approved.Config.ApprovedPrincipal;
        if(!Equals(q.ExecuteScalar(),1))
            throw new InvalidOperationException("Exact ordinary mapped office account direct-role/permission evidence changed.");
    }

    internal static State ProvisionApproved(SqlConnection conn,SqlTransaction tx,Approved approved)
    {
        var config=approved.Config;
        SqlWriteScopeLocks.AcquireApprovedOfficeAccessProtocol(conn,tx,config.Server,config.Database,config.DatabaseGuid);
        if(!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,config.Deployment,approved.Epoch,config.ContractVersion))
            throw new InvalidOperationException("Exact installed office S-01 manifest required for role provisioning.");
        var state=ReadState(conn,tx,approved);
        if(!state.Exists)RuntimeClientAccessSetup.CreateModule(conn,tx,config.Deployment,approved.Epoch,config.ContractVersion);
        state=ReadState(conn,tx,approved);
        if(!state.Member)
        {
            var identifier="["+config.ApprovedPrincipal.Replace("]","]]",StringComparison.Ordinal)+"]";
            using var enroll=new SqlCommand("ALTER ROLE [gmc_s01_client] ADD MEMBER "+identifier+";",conn,tx);
            enroll.ExecuteNonQuery();
        }
        using(var grant=new SqlCommand(RuntimeClientAccessSetup.GrantExecuteSql+" EXEC dbo.gmc_s01_ensure_access @deployment,@epoch,@version;",conn,tx){CommandTimeout=30})
        {
            grant.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=config.Deployment;
            grant.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=approved.Epoch;
            grant.Parameters.Add("@version",SqlDbType.Int).Value=config.ContractVersion;
            grant.ExecuteNonQuery();
        }
        if(!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,config.Deployment,approved.Epoch,config.ContractVersion))
            throw new InvalidOperationException("Office runtime identity changed during access provisioning.");
        state=ReadState(conn,tx,approved);
        if(!state.Ready)throw new InvalidOperationException("Exact office role/module/approved membership/required grants not verified.");
        return state;
    }

    internal static bool VerifyProvisioned(SqlConnection conn,SqlTransaction tx,Approved approved)=>ReadState(conn,tx,approved).Ready;

    private static State ReadState(SqlConnection conn,SqlTransaction tx,Approved approved)
    {
        var config=approved.Config;
        using var cmd=new SqlCommand("""
            SELECT principal_id FROM sys.database_principals p
            WHERE CONVERT(varbinary(256),p.name)=CONVERT(varbinary(256),@principal)
                AND p.sid=@sid AND p.type IN ('U','G') AND p.authentication_type=3
                AND p.principal_id>4 AND NOT EXISTS(SELECT 1 FROM sys.database_permissions denied
                    WHERE denied.grantee_principal_id=p.principal_id AND denied.state='D')
                AND EXISTS(SELECT 1 FROM sys.server_principals sp
                    WHERE sp.sid=p.sid AND sp.type=p.type AND sp.is_disabled=0);
            """,conn,tx){CommandTimeout=10};
        cmd.Parameters.Add("@principal",SqlDbType.NVarChar,128).Value=config.ApprovedPrincipal;
        cmd.Parameters.Add("@sid",SqlDbType.VarBinary,85).Value=approved.PrincipalSid;
        if(cmd.ExecuteScalar() is not int member)
            throw new InvalidOperationException("Approved mapped Windows database principal/SID absent, disabled or explicitly denied; no account creation or DENY changes.");
        cmd.CommandText="""
            SELECT principal_id,CONVERT(varchar(172),sid,1),type,owning_principal_id,name
            FROM sys.database_principals WHERE name=N'gmc_s01_client';
            """;
        int role;string sid;
        using(var r=cmd.ExecuteReader())
        {
            if(!r.Read())
            {
                r.Close();cmd.CommandText="SELECT OBJECT_ID(N'dbo.gmc_s01_ensure_access');";
                if(cmd.ExecuteScalar() is not DBNull)
                    throw new InvalidOperationException("Existing access procedure without known role; administrative review required.");
                return new(false,false,false);
            }
            role=r.GetInt32(0);sid=r.GetString(1);
            if(r.GetString(2)!="R" || r.IsDBNull(3) || r.GetInt32(3)!=1 || r.GetString(4)!="gmc_s01_client" || r.Read())
                throw new InvalidOperationException("Existing access role is incompatible; administrative review required.");
        }
        cmd.CommandText="""
            SELECT m.definition FROM sys.sql_modules m JOIN sys.objects o ON o.object_id=m.object_id
            WHERE o.object_id=OBJECT_ID(N'dbo.gmc_s01_ensure_access',N'P') AND o.schema_id=SCHEMA_ID(N'dbo')
                AND CONVERT(varbinary(256),o.name)=CONVERT(varbinary(256),N'gmc_s01_ensure_access')
                AND (o.principal_id IS NULL OR o.principal_id=1) AND m.execute_as_principal_id=-2;
            """;
        if(cmd.ExecuteScalar() is not string definition ||
            !string.Equals(definition,RuntimeClientAccessSetup.ModuleSql(config.Deployment,approved.Epoch,config.ContractVersion,sid),StringComparison.Ordinal))
            throw new InvalidOperationException("Existing access procedure differs from the exact reviewed deployment; no replacement.");
        cmd.Parameters.Add("@role",SqlDbType.Int).Value=role;
        cmd.Parameters.Add("@member",SqlDbType.Int).Value=member;
        // Exact role: no other direct member, inheritance of another role,
        // owned securable, unexpected/denied/grant-option permission or
        // extra EXECUTE recipient. Never adopt or silently revoke them.
        cmd.CommandText=$"""
            DECLARE @proc int=OBJECT_ID(N'dbo.gmc_s01_ensure_access',N'P');
            IF EXISTS(SELECT 1 FROM sys.database_role_members WHERE
                (role_principal_id=@role AND member_principal_id<>@member) OR member_principal_id=@role)
                OR EXISTS(SELECT 1 FROM sys.schemas WHERE principal_id=@role)
                OR EXISTS(SELECT 1 FROM sys.objects WHERE principal_id=@role)
                OR EXISTS(SELECT 1 FROM sys.database_principals WHERE owning_principal_id=@role)
                OR EXISTS(SELECT 1 FROM sys.database_permissions WHERE class=1 AND major_id=@proc AND grantee_principal_id<>@role)
                THROW 51006,'Unexpected existing access role dependencies',1;
            WITH allowed AS(
                SELECT CAST(1 AS int) AS class,OBJECT_ID(r.object_name,N'U') AS major_id,r.permission_name
                FROM ({SqlRuntimeClientAccess.RequiredObjects}) r
                UNION ALL SELECT 1,@proc,N'EXECUTE'
                UNION ALL SELECT 0,0,N'VIEW DEFINITION')
            SELECT CASE WHEN EXISTS(SELECT 1 FROM sys.database_permissions p
                    WHERE p.grantee_principal_id=@role AND (p.state<>'G' OR p.minor_id<>0 OR NOT EXISTS(
                        SELECT 1 FROM allowed a WHERE a.class=p.class AND a.major_id=p.major_id AND a.permission_name=p.permission_name)))
                    THEN -1
                WHEN NOT EXISTS(SELECT 1 FROM sys.database_role_members WHERE role_principal_id=@role AND member_principal_id=@member)
                    THEN 0
                WHEN EXISTS(SELECT 1 FROM allowed a WHERE NOT EXISTS(SELECT 1 FROM sys.database_permissions p
                    WHERE p.grantee_principal_id=@role AND p.state='G' AND p.minor_id=0
                      AND p.class=a.class AND p.major_id=a.major_id AND p.permission_name=a.permission_name)) THEN 1 ELSE 2 END;
            """;
        return cmd.ExecuteScalar() switch
        {
            0=>new(true,false,false),1=>new(true,true,false),2=>new(true,true,true),
            _=>throw new InvalidOperationException("Existing role has extra or denied grants; no automatic change.")
        };
    }
}
