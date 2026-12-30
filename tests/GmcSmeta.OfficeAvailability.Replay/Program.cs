using System.Data;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Test-only replay of the real compiled office transaction helpers. This is
// NOT --office-protocol-apply acceptance: that command requires the actual
// approved production identity and immutable office finance/parity evidence.
// Do not modify that production guard, impersonate its source, or replay a consumed fixture. E is retired; F has its independently proven local dbo owner.
internal static class Program
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\office-availability-fixture-3012f";
    private const string Server="WIN-03810OJ4GLM",Database="GmcSmetaPilot_Test_Dot_OfficeAvailability_20261230F";
    private static readonly Guid DatabaseId=Guid.Parse("389d1933-d218-4038-9a1e-2ff136f46c51");
    private static readonly Guid SourceFamily=Guid.Parse("08a212a1-d988-486c-8e18-78ff07663fab"),
        SourceBackupSet=Guid.Parse("7c0f33e0-34d7-4971-80b7-46d1c2e54bc7");
    private const string SourceSha="77037B2893060389DDC8CAEB0C584305150EB3DEBB5D7835DB281369E6EC6EFA",
        SourceBackup=@"C:\Program Files\Microsoft SQL Server\MSSQL17.MSSQLSERVER\MSSQL\Backup\GmcSmetaPilot_Test_Dot_EmptyObjectTrash_20261229AN_before_s01_ef1935e1eafc4361b8b9e87344248a41.bak";
    private const string RevHash="0B984AB6D80923274049C4A38E4DD6DDDFB5177D4792C387E82A38EF79298014";
    private const string OwnerRawFingerprint="B929A28325E063F98F79E562E58A67F53CB3624A4EB93B3B7A84200D879271E8";
    private const int ContractVersion=1;
    private const BindingFlags Static=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    private const BindingFlags Instance=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static readonly Assembly Core=typeof(SqlWriteIntent).Assembly;
    private static Type CoreType(string type)=>Core.GetType("GmcSmeta.Core.Db."+type,throwOnError:true)!;
    private static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    private static object? Invoke(MethodInfo method,object? owner,object?[] args)
    {
        try{return method.Invoke(owner,args);}
        catch(TargetInvocationException ex) when(ex.InnerException is not null)
        {ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
    }
    private static object? Call(Type type,string name,params object?[] args)=>
        Invoke(type.GetMethods(Static).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length),null,args);
    private static object? Member(object owner,string name)=>owner.GetType().GetProperty(name,Instance)!.GetValue(owner);
    private static string FileSha(string path){using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f));}
    private static void SaveNew(string path,object value)
    {using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);JsonSerializer.Serialize(stream,value,value.GetType());stream.Flush(true);}
    private static object? Scalar(SqlConnection conn,SqlTransaction? tx,string sql)
    {using var cmd=new SqlCommand(sql,conn,tx);return cmd.ExecuteScalar();}
    private static void Execute(SqlConnection conn,SqlTransaction? tx,string sql)
    {using var cmd=new SqlCommand(sql,conn,tx);cmd.ExecuteNonQuery();}
    private static void PinnedNative(SqlConnection conn,SqlTransaction? tx,bool installed)
    {
        Need(Equals(Scalar(conn,tx,$"""
            SELECT CASE WHEN CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))=N'{Server}'
              AND CONVERT(int,SERVERPROPERTY('IsLocalDB'))=0 AND DB_NAME()=N'{Database}'
              AND EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID()
                AND database_guid='{DatabaseId:D}' AND family_guid='{SourceFamily:D}')
              AND CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT value FROM dbo.meta WHERE [key]=N'rev'))),2)=N'{RevHash}'
              AND EXISTS(SELECT 1 FROM sys.databases d JOIN sys.database_principals dp ON dp.principal_id=1
                WHERE d.database_id=DB_ID() AND d.owner_sid=dp.sid AND dp.sid=SUSER_SID(ORIGINAL_LOGIN())
                AND SUSER_SNAME(dp.sid)=ORIGINAL_LOGIN())
              AND (SELECT COUNT_BIG(*) FROM dbo.positions)=20979 AND (SELECT COUNT_BIG(*) FROM dbo.contracts)=53
              AND (SELECT COUNT_BIG(*) FROM dbo.acts)=55 AND (SELECT COUNT_BIG(*) FROM dbo.access_lists)=13
              AND (SELECT COUNT_BIG(*) FROM dbo.shipment_lines)=0 AND (SELECT COUNT_BIG(*) FROM dbo.movements)=2
              THEN 1 ELSE 0 END;
            """),1),"isolated native F identity or immutable baseline differs");
        if(installed)
            Need(Equals(Scalar(conn,tx,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;"),0L),"J0 not preserved");
        else
            Need(Equals(Scalar(conn,tx,"SELECT CASE WHEN OBJECT_ID(N'dbo.gmc_write_runtime') IS NULL AND OBJECT_ID(N'dbo.gmc_write_operations') IS NULL THEN 1 ELSE 0 END;"),1),
                "pristine runtime required; do not retry");
    }

    private static async Task VerifyRejectedActualOfficeCli(string runtimeDll,string cs,string commit,string deployment,Guid epoch)
    {
        // The negative manifest intentionally cannot pass the unchanged
        // production-target guard. Invalid placeholder artifacts are never read.
        var invalid=Path.Combine(Root,"negative-office-target.json");
        var artifact=new{Path=Path.Combine(Root,"ABSENT_NOT_OFFICE_APPROVAL"),Sha256=new string('0',64)};
        SaveNew(invalid,new{ConnectionString=cs,Server,Database,DatabaseGuid=DatabaseId,
            AdministratorLogin=@"WIN-03810OJ4GLM\NOT_OFFICE",ApprovedPrincipal="NOT_OFFICE",ApprovedPrincipalSid="",
            Deployment=deployment,Epoch=epoch.ToString("N"),ContractVersion,InstallerCommit=commit,CandidateSourceCommit=commit,
            InitialQaSourceCommit=commit,EvidenceDirectory=Root,BackupPath=SourceBackup,RollbackBackupPath="NOT_OFFICE",
            RestoreManifest=artifact,BaseFingerprint=artifact,FinanceParity=artifact,FinalRunPlan=artifact,FinalSummary=artifact,
            FinalSourcePin=artifact,FinalBuildEvidence=artifact,HistoricalEvidence=artifact,FamilyEvidence=artifact,
            QaTargetApproval=artifact,QaInstallation=artifact,InstallPostproof=artifact,OriginalQaBuildEvidence=artifact,
            OriginalQaParity=artifact,InstalledStoragePrepPatch=artifact,ApproveOfficeProtocolApply=true,
            ConfirmAllLegacyClientsClosedAndWillNotResume=true,ApproveGuestAcceptancePending=true});
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        start.ArgumentList.Add(runtimeDll);start.ArgumentList.Add("--office-protocol-apply");start.ArgumentList.Add(invalid);
        using var child=Process.Start(start)??throw new InvalidOperationException("could not start actual negative CLI");
        var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try{await child.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){if(!child.HasExited)child.Kill(entireProcessTree:true);throw;}
        var combined=(await output)+"\n"+(await error);
        File.WriteAllText(Path.Combine(Root,"negative-office-cli.log"),combined);
        Need(child.ExitCode!=0&&combined.Contains("Separate owner cutover approval, old clients retired, pending real guest acceptance and exact production binding required.",StringComparison.Ordinal)
            &&!File.Exists(Path.Combine(Root,"office-protocol-apply-attempt.json")),"actual wrong-target office CLI was not conclusively refused before SQL");
    }

    private static Delegate CanonicalLegacy(Type fingerprint)
    {
        var column=fingerprint.GetNestedType("Column",BindingFlags.NonPublic)!;
        var legacy=CoreType("SqlRuntimeSchemaPreparation").GetMethod("LegacyCanonicalLength",Static)!;
        var key=Expression.Parameter(typeof(string));var sql=Expression.Parameter(typeof(string));var col=Expression.Parameter(column);
        Expression Field(string name)=>Expression.Property(col,name);
        var body=Expression.Call(legacy,key,sql,Field("Type"),Field("MaxLength"),Field("Precision"),Field("Scale"),Field("Nullable"));
        return Expression.Lambda(typeof(Func<,,,>).MakeGenericType(typeof(string),typeof(string),column,typeof(int?)),body,key,sql,col).Compile();
    }

    internal static async Task<int> Main(string[] args)
    {
        try
        {
            Need(args is [_,_,_] && Environment.GetEnvironmentVariable("GMC_OFFICE_AVAILABILITY_TEST_ONLY")=="YES" &&
                Environment.MachineName==Server && Path.GetFullPath(args[0])==Path.Combine(Root,"approved-target.json") &&
                !File.Exists(Path.Combine(Root,"replay-attempt.json")),"exact private one-shot test F approval required");
            var commit=args[1];var runtimeDll=Path.GetFullPath(args[2]);
            Need(commit.Length==40&&commit.All(char.IsAsciiHexDigit)&&Path.GetFileName(runtimeDll)=="GmcSmeta.RuntimeSetup.dll","exact built candidate source pin required");
            var runtime=Assembly.LoadFrom(runtimeDll);
            foreach(var assembly in new[]{runtime,Core})
                Need(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.EndsWith("+"+commit,StringComparison.OrdinalIgnoreCase)==true,
                    "compiled RuntimeSetup/Core source differs from the common candidate");
            using var approval=JsonDocument.Parse(File.ReadAllText(args[0]));
            using var restore=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"restore-proof.json")));
            using var ownerProof=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"owner-normalization-proof.json")));
            var o=ownerProof.RootElement;
            Need(o.GetProperty("Database").GetString()==Database&&o.GetProperty("DatabaseGuid").GetGuid()==DatabaseId&&
                o.GetProperty("BeforeRawFingerprint").GetString()==OwnerRawFingerprint&&
                o.GetProperty("AfterRawFingerprint").GetString()==OwnerRawFingerprint&&
                o.GetProperty("Tables").GetInt32()==40&&o.GetProperty("ExactRowsIncludingMetaMarker").GetInt32()==72712&&
                o.GetProperty("OwnerSidMatchesDboAndAuthenticatedLocalPrincipal").GetBoolean()&&
                o.GetProperty("NoRuntimeInstall").GetBoolean()&&o.GetProperty("Pristine").GetBoolean()&&
                FileSha(Path.Combine(Root,"owner-before-native-sha256.log"))==OwnerRawFingerprint&&
                FileSha(Path.Combine(Root,"owner-after-native-sha256.log"))==OwnerRawFingerprint,
                "F disposable owner proof or unchanged full native baseline differs");
            var a=approval.RootElement;var r=restore.RootElement;
            Need(a.GetProperty("Database").GetString()==Database&&a.GetProperty("Server").GetString()==Server&&
                a.GetProperty("DatabaseGuid").GetGuid()==DatabaseId&&a.GetProperty("PrepareLegacyStorage").GetBoolean()&&
                r.GetProperty("DatabaseGuid").GetGuid()==DatabaseId&&r.GetProperty("BackupSetGuid").GetGuid()==SourceBackupSet&&
                r.GetProperty("FamilyGuid").GetGuid()==SourceFamily&&r.GetProperty("BackupSha256").GetString()==SourceSha&&
                r.GetProperty("Pristine").GetBoolean()&&FileSha(SourceBackup)==SourceSha,"fresh F backup binding differs");
            var cs=a.GetProperty("ConnectionString").GetString()!;
            var targetType=CoreType("SqlRuntimeInstallTarget");
            var target=Activator.CreateInstance(targetType,Instance,null,[cs,Server,Database,DatabaseId],null)!;
            var requireIdentity=targetType.GetMethod("RequireIdentity",Instance)!;
            using var conn=new SqlConnection((string)Member(target,"ConnectionString")!);conn.Open();
            void Identity(SqlTransaction? tx=null)=>Invoke(requireIdentity,target,[conn,tx]);
            Identity();PinnedNative(conn,null,installed:false);
            var deployment=Guid.NewGuid().ToString("N");var epoch=Guid.NewGuid();
            // The one-shot marker is durable before invoking any option, DDL,
            // role module or journal-capable reusable helper.
            SaveNew(Path.Combine(Root,"replay-attempt.json"),new{Database,DatabaseId,commit,RuntimeSha=FileSha(runtimeDll),
                CoreSha=FileSha(Core.Location),deployment,epoch,StartedUtc=DateTime.UtcNow});
            await VerifyRejectedActualOfficeCli(runtimeDll,cs,commit,deployment,epoch);
            Identity();PinnedNative(conn,null,installed:false);
            var installer=CoreType("SqlRuntimeInstaller");
            var fingerprint=runtime.GetType("MigrationFingerprint",throwOnError:true)!;
            var office=runtime.GetType("RuntimeOfficeProtocolApply",throwOnError:true)!;
            var access=runtime.GetType("RuntimeClientAccessSetup",throwOnError:true)!;
            var launch=runtime.GetType("RuntimeLaunchConfig",throwOnError:true)!;
            var backup=runtime.GetType("RuntimeDatabaseBackup",throwOnError:true)!;
            var canonical=CoreType("SqlRuntimeSchemaPreparation").GetField("CanonicalStorage",Static)!.GetValue(null);
            var legacy=CanonicalLegacy(fingerprint);
            var allowed=((string[])installer.GetField("AddedTables",Static)!.GetValue(null)!).Select(t=>"[dbo].["+t+"]").ToHashSet(StringComparer.Ordinal);

            // Verified rollback backup before snapshot/options/DDL.
            Call(installer,"RequireIdle",conn,null);Call(installer,"RequirePristine",conn,null);
            var rollback=(string)Call(backup,"Create",conn,Database,(Action)(()=>Identity()),deployment)!;
            SaveNew(Path.Combine(Root,"rollback-backup-proof.json"),new{rollback,Database,DatabaseId,sha=FileSha(rollback)});
            object originals,before,decisions;bool undoSchema;
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                Identity(tx);PinnedNative(conn,tx,false);
                originals=Call(fingerprint,"Describe",conn,tx)!;
                before=Call(fingerprint,"Read",conn,originals,false,tx,null,canonical,legacy)!;
                SaveNew(Path.Combine(Root,"canonical-originals.json"),before);
                tx.Commit(); // read-only native baseline
            }
            Call(installer,"PrepareOptions",conn,target);
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                Identity(tx);PinnedNative(conn,tx,false);
                Call(installer,"Install",conn,tx,target,deployment,epoch,true,ContractVersion);
                undoSchema=(bool)Call(office,"PrepareReviewedOldKinds",conn,tx,target,deployment,epoch)!;
                decisions=Call(office,"PrepareReviewedAvailability",conn,tx,target,deployment,epoch,ContractVersion)!;
                Call(office,"RequireReviewedOldKinds",conn,tx);
                Call(office,"RequireReviewedAvailability",conn,tx,target,deployment,epoch,ContractVersion,decisions);
                // The exact reviewed generic client-access module (no server
                // account, no production principal). A fixture-only WITHOUT
                // LOGIN principal permits an effective-role probe later.
                Call(access,"Install",conn,tx,target,deployment,epoch);
                Execute(conn,tx,"CREATE USER gmc_s01_qa_availability_f WITHOUT LOGIN; ALTER ROLE gmc_s01_client ADD MEMBER gmc_s01_qa_availability_f;");
                Call(fingerprint,"RequireSame",before,Call(fingerprint,"Read",conn,originals,false,tx,allowed,canonical,legacy),
                    "fixture original values before office metadata COMMIT");
                Identity(tx);PinnedNative(conn,tx,true);
                SaveNew(Path.Combine(Root,"precommit-availability.json"),new{decisions,undoSchema,Database,DatabaseId,deployment,epoch});
                SaveNew(Path.Combine(Root,"commit-attempt.json"),new{Database,DatabaseId,deployment,epoch});
                tx.Commit(); // sole metadata installation commit; no replay on unknown result
            }
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                Identity(tx);PinnedNative(conn,tx,true);
                Call(office,"RequireReviewedOldKinds",conn,tx);
                Call(office,"RequireReviewedAvailability",conn,tx,target,deployment,epoch,ContractVersion,decisions);
                Call(fingerprint,"RequireSame",before,Call(fingerprint,"Read",conn,originals,false,tx,allowed,canonical,legacy),
                    "fixture original values after office metadata COMMIT");
                tx.Commit();
            }

            SaveNew(Path.Combine(Root,"committed-metadata-proof.json"),new{Status="METADATA_VERIFIED",decisions,undoSchema,
                Database,DatabaseId,deployment,epoch,JournalRows=0,OriginalValuesVerified=true,ProductionOfficeNotApplied=true});
            var installed=Call(launch,"ReadInstalled",conn,target,true)!;
            var generation=installed.GetType();
            Need(Equals(generation.GetField("Item1")!.GetValue(installed),deployment)&&Equals(generation.GetField("Item2")!.GetValue(installed),epoch)&&
                Equals(generation.GetField("Item3")!.GetValue(installed),ContractVersion),"ordinary launch binding differs");
            Call(launch,"WriteNew",Path.Combine(Root,"runtime-launch.json"),cs,deployment,epoch,ContractVersion);
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                Identity(tx);PinnedNative(conn,tx,true);
                Call(office,"RequireReviewedAvailability",conn,tx,target,deployment,epoch,ContractVersion,decisions);
                Call(fingerprint,"RequireSame",before,Call(fingerprint,"Read",conn,originals,false,tx,allowed,canonical,legacy),
                    "fixture original values after ordinary launch binding export");
                tx.Commit();
            }
            SaveNew(Path.Combine(Root,"launch-export-proof.json"),new{Database,DatabaseId,deployment,epoch,ContractVersion,
                NativeOriginalsVerified=true,JournalRows=0,ActualOfficeAppNotOpened=true});
            // Do not open the actual office application. Test-only role
            // impersonation is NOT acceptance of a real mapped Windows login.
            SaveNew(Path.Combine(Root,"role-probe-attempt.json"),new{Database,DatabaseId,deployment,epoch});
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                Execute(conn,tx,"EXECUTE AS USER=N'gmc_s01_qa_availability_f';");
                try
                {
                    using var grant=new SqlCommand("EXEC dbo.gmc_s01_ensure_access @nonce,@epoch,@version;",conn,tx);
                    grant.Parameters.Add("@nonce",SqlDbType.NVarChar,32).Value=deployment;
                    grant.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=epoch;
                    grant.Parameters.Add("@version",SqlDbType.Int).Value=ContractVersion;
                    grant.ExecuteNonQuery();
                    Need(Equals(Scalar(conn,tx,"SELECT CASE WHEN IS_ROLEMEMBER(N'gmc_s01_client')=1 AND ISNULL(IS_ROLEMEMBER(N'db_owner'),0)=0 AND HAS_PERMS_BY_NAME(N'dbo.gmc_write_adapters',N'OBJECT',N'SELECT')=1 AND ISNULL(HAS_PERMS_BY_NAME(N'dbo.gmc_write_adapters',N'OBJECT',N'UPDATE'),0)=0 AND ISNULL(HAS_PERMS_BY_NAME(N'dbo.positions',N'OBJECT',N'ALTER'),0)=0 THEN 1 ELSE 0 END;"),1),
                        "fixture client role metadata/read-only registry or no-ALTER proof failed");
                }
                finally{Execute(conn,tx,"REVERT;");}
                tx.Commit(); // separate normal exact client-role grant, no business writing
            }
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                Identity(tx);PinnedNative(conn,tx,true);
                var actual=(IReadOnlySet<string>)Call(CoreType("SqlFeedSnapshot"),"ReadEnabledSchema32Kinds",conn,tx,CancellationToken.None)!;
                IReadOnlySet<string> role;
                Execute(conn,tx,"EXECUTE AS USER=N'gmc_s01_qa_availability_f';");
                try{role=(IReadOnlySet<string>)Call(CoreType("SqlFeedSnapshot"),"ReadEnabledSchema32Kinds",conn,tx,CancellationToken.None)!;}
                finally{Execute(conn,tx,"REVERT;");}
                Need(role.SetEquals(actual),"effective non-admin capability inventory differs");
                Call(office,"RequireReviewedOldKinds",conn,tx);
                Call(office,"RequireReviewedAvailability",conn,tx,target,deployment,epoch,ContractVersion,decisions);
                Call(fingerprint,"RequireSame",before,Call(fingerprint,"Read",conn,originals,false,tx,allowed,canonical,legacy),
                    "fixture original values after launch export and client-role metadata read");
                tx.Commit();
            }
            SaveNew(Path.Combine(Root,"replay-result.json"),new{Status="PASS_DISPOSABLE_METADATA_REPLAY_ONLY",decisions,undoSchema,Database,DatabaseId,deployment,epoch,
                JournalRows=0,OriginalValuesVerified=true,ActualOfficeCliWrongTargetRefused=true,RoleImpersonationVerified=true,
                ValidLocalFixtureOwnerVerified=true,ActualWindowsGuestNotTested=true,ProductionOfficeNotApplied=true});
            Console.WriteLine("PASS disposable F metadata replay, exact original values/J0, four per-kind decisions, old 11, launch export, effective role. Actual office CLI refused wrong target; no production/guest release acceptance.");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.WriteLine("QA F STOP: never retry a consumed fixture or assume COMMIT outcome.");return 1;}
    }
}
