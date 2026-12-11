using System.Diagnostics;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using GmcSmeta.F61Diagnostics;

/// <summary>Bounded office or explicit home LAN diagnostic, never used by release acceptance.</summary>
internal static class F61NetworkChecks
{
    private sealed record Health(DateTimeOffset Utc, int Active, int Blocked, int Grants, long Runnable, long FreeMb);
    internal static int Run(bool preflightOnly, bool summaryOnly = false, bool priceOnly = false, bool restrictedProbe = false,
        F61NetworkTarget? target = null)
    {
        target ??= F61NetworkTarget.Office;
        var nonce = Guid.NewGuid().ToString("N");
        var database = "GmcSmetaPilot_F61Net_" + nonce[..12];
        var directory = Path.GetFullPath(Path.Combine("outputs", "f61-network-" + nonce[..12]));
        Directory.CreateDirectory(directory);
        var admin = target.Master();
        var cs = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database,
            ApplicationName = "GMC F61 network " + nonce[..12], Pooling = true, MaxPoolSize = 6 }.ConnectionString;
        var health = new List<Health>();
        var waits = new List<object>();
        var children = new List<Process>();
        var created = false; var cleaned = false; var status = "FAIL"; var failure = "";
        var identity = ""; var version = ""; var transport = "";
        var physicalServer = ""; var connectionMs = 0d;
        var sqlLogin = ""; var canObserveServer = false; var canCreateDatabase = false;
        var tlsVerified = false; var canObservePerformance = false; var isolatedHome = false;
        var roundTrips = new List<double>();
        var detailedTrace = Environment.GetEnvironmentVariable("GMC_F61_NET_DETAILED_TRACE") == "1";
        using var master = new SqlConnection(admin.ConnectionString);
        void Exec(SqlConnection c, string text) { using var cmd = new SqlCommand(text, c) { CommandTimeout = 5 }; cmd.ExecuteNonQuery(); }
        Health Inspect()
        {
            using var cmd = new SqlCommand("""
                SELECT (SELECT COUNT(*) FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id=r.session_id WHERE r.session_id<>@@SPID AND s.is_user_process=1),
                (SELECT COUNT(*) FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id=r.session_id WHERE r.session_id<>@@SPID AND s.is_user_process=1 AND r.database_id<>ISNULL(DB_ID(@db),-1) AND (r.blocking_session_id<>0 OR r.wait_type='RESOURCE_SEMAPHORE')),
                (SELECT COUNT(*) FROM sys.dm_exec_query_memory_grants WHERE grant_time IS NULL),
                (SELECT SUM(CONVERT(bigint,runnable_tasks_count)) FROM sys.dm_os_schedulers WHERE status='VISIBLE ONLINE'),
                (SELECT available_physical_memory_kb/1024 FROM sys.dm_os_sys_memory)
                """, master) { CommandTimeout = 5 };
            cmd.Parameters.AddWithValue("@db", database);
            using var r = cmd.ExecuteReader(); r.Read();
            var h = new Health(DateTimeOffset.UtcNow, r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4));
            health.Add(h); return h;
        }
        static bool Safe(Health h) => h.Active <= 4 && h.Blocked == 0 && h.Grants == 0 && h.Runnable <= 1 && h.FreeMb >= 2048;
        void ObserveWaits()
        {
            // Only own tagged sessions. No business SQL, parameters, names, plans or data.
            using var cmd = new SqlCommand("""
                SELECT s.session_id,w.wait_type,w.waiting_tasks_count,w.wait_time_ms
                FROM sys.dm_exec_sessions s JOIN sys.dm_exec_session_wait_stats w ON w.session_id=s.session_id
                WHERE s.database_id=DB_ID(@db) AND w.wait_time_ms>0
                """, master) { CommandTimeout = 5 };
            cmd.Parameters.AddWithValue("@db", database);
            using var r = cmd.ExecuteReader();
            while (r.Read()) waits.Add(new { Utc = DateTimeOffset.UtcNow, Session = r.GetInt16(0), Wait = r.GetString(1), Count = r.GetInt64(2), Ms = r.GetInt64(3) });
        }
        try
        {
            var connectStarted = Stopwatch.GetTimestamp();
            master.Open(); connectionMs = Stopwatch.GetElapsedTime(connectStarted).TotalMilliseconds;
            using (var cmd = new SqlCommand("SELECT CONVERT(nvarchar(128),@@SERVERNAME),CONVERT(nvarchar(128),SERVERPROPERTY('ProductVersion')),CONVERT(nvarchar(32),CONNECTIONPROPERTY('net_transport')),CONVERT(nvarchar(128),SERVERPROPERTY('ComputerNamePhysicalNetBIOS'))", master) { CommandTimeout = 5 })
            using (var r = cmd.ExecuteReader())
            { r.Read(); identity = r.GetString(0); version = r.GetString(1); transport = r.GetString(2); physicalServer = r.GetString(3); }
            if (!target.MatchesServer(identity, physicalServer, transport))
                throw new InvalidOperationException("Pinned TCP server mismatch");
            using (var tls = new SqlCommand("SELECT encrypt_option FROM sys.dm_exec_connections WHERE session_id=@@SPID", master) { CommandTimeout = 5 })
                tlsVerified = string.Equals(Convert.ToString(tls.ExecuteScalar()), "TRUE", StringComparison.OrdinalIgnoreCase);
            if (!tlsVerified) throw new InvalidOperationException("Encrypted connection required");
            if (target.Home) {
                // Server DMV permissions cannot be limited to a database. Home
                // automation is admitted only on an otherwise isolated instance.
                using var isolation = new SqlCommand("""
                    SELECT IS_SRVROLEMEMBER('sysadmin'),
                    HAS_PERMS_BY_NAME(NULL,NULL,'CONTROL SERVER'),
                    CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),
                    (SELECT COUNT(*) FROM sys.databases WHERE database_id>4),
                    HAS_PERMS_BY_NAME(NULL,NULL,'VIEW SERVER PERFORMANCE STATE'),
                    HAS_PERMS_BY_NAME(NULL,NULL,'VIEW ANY DATABASE')
                    """, master) { CommandTimeout = 5 };
                using var r = isolation.ExecuteReader(); r.Read();
                canObservePerformance = !r.IsDBNull(4) && r.GetInt32(4) == 1;
                isolatedHome = r.GetInt32(0) == 0 && r.GetInt32(1) == 0 &&
                    (r.IsDBNull(2) ? "" : r.GetString(2)) == target.Instance && r.GetInt32(3) == 0 && r.GetInt32(5) == 1;
                if (!isolatedHome) throw new InvalidOperationException("Home requires a non-administrator login and isolated SQL instance without foreign catalogs");
                if (int.Parse(version.Split('.')[0]) >= 16 && !canObservePerformance)
                    throw new InvalidOperationException("MISSING_VIEW_SERVER_PERFORMANCE_STATE");
            }
            // Addressed negative test: reduce only this nonpooled master session
            // to guest. No login, role, grant or server configuration changes.
            if (restrictedProbe) {
                if (!preflightOnly) throw new InvalidOperationException("Restricted probe must be read-only");
                Exec(master, "EXECUTE AS USER=N'guest'");
            }
            for (var i = 0; i < 5; i++) {
                using var ping = new SqlCommand("SELECT 1", master) { CommandTimeout = 5 };
                var started = Stopwatch.GetTimestamp(); ping.ExecuteScalar();
                roundTrips.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                Thread.Sleep(50);
            }
            using (var permissions = new SqlCommand("SELECT ORIGINAL_LOGIN(),HAS_PERMS_BY_NAME(NULL,NULL,'VIEW SERVER STATE'),HAS_PERMS_BY_NAME(NULL,NULL,'CREATE ANY DATABASE')", master) { CommandTimeout = 5 })
            using (var r = permissions.ExecuteReader()) {
                r.Read(); sqlLogin = r.GetString(0); canObserveServer = !r.IsDBNull(1) && r.GetInt32(1) == 1;
                canCreateDatabase = !r.IsDBNull(2) && r.GetInt32(2) == 1;
            }
            if (!canObserveServer) {
                failure = "MISSING_VIEW_SERVER_STATE";
                status = preflightOnly ? "PROBE_ONLY_NO_SERVER_STATE" : "BLOCKED_PERMISSIONS";
                return target.Home ? 1 : preflightOnly ? 0 : 1;
            }
            if (target.Home && !canCreateDatabase) { failure = "MISSING_CREATE_ANY_DATABASE"; status = "BLOCKED_PERMISSIONS"; return 1; }
            for (var i = 0; i < 3; i++) { if (!Safe(Inspect())) throw new InvalidOperationException("Shared server busy; no workload admitted"); Thread.Sleep(1000); }
            if (preflightOnly) { status = "PREFLIGHT_ONLY"; return 0; }
            if (!canCreateDatabase) { failure = "MISSING_CREATE_ANY_DATABASE"; status = "BLOCKED_PERMISSIONS"; return 1; }
            // Coordinate only diagnostic runs across client/server machines.
            // This named application lock never participates in business writers.
            Exec(master, "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'GMC_F61_BOUNDED_DIAGNOSTIC',@LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=0; IF @r<0 THROW 51039,'Another diagnostic is active',1;");
            // Fixed capacity, no alteration of server settings or existing databases.
            // Default model paths are retained; MAXSIZE limits this fixture's growth.
            Exec(master, $"CREATE DATABASE [{database}]"); created = true;
            using var seed = new SqlConnection(cs); seed.Open();
            using (var files = new SqlCommand("SELECT name,type FROM sys.database_files", seed) { CommandTimeout = 5 })
            {
                var names = new List<(string Name, byte Type)>();
                using (var r = files.ExecuteReader()) while (r.Read()) names.Add((r.GetString(0), r.GetByte(1)));
                foreach (var f in names) {
                    var name = f.Name.Replace("'", "''");
                    Exec(master, $"ALTER DATABASE [{database}] MODIFY FILE(NAME=N'{name}', MAXSIZE={(f.Type == 1 ? 64 : 128)}MB, FILEGROWTH=8MB)");
                }
            }
            Exec(master, $"ALTER DATABASE [{database}] SET RECOVERY SIMPLE");
            Exec(seed, "ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP=1");
            Exec(seed, PilotSchema.Ddl);
            using (var mark = new SqlCommand("INSERT dbo.__pilot_provenance(token,database_name,server_name) VALUES(@token,DB_NAME(),@@SERVERNAME)", seed) { CommandTimeout = 5 })
            { mark.Parameters.AddWithValue("@token", nonce); mark.ExecuteNonQuery(); }
            string Rev() => SqlServerDatabase.Revision(seed);
            var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("Synthetic F61 network"), Rev());
            var docs = new int[2]; var rows = new long[2];
            for (var i = 0; i < 2; i++)
            {
                if (!Safe(Inspect())) throw new InvalidOperationException("Shared server budget exceeded during seed");
                docs[i] = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj, new("kp", "Synthetic " + i, "11.12.2026", "Synthetic " + i, null, null), Rev()));
                var sy = SqlServerDatabase.AddSection(cs, docs[i], "Synthetic rows", false, null, Rev()).SystemId!.Value;
                Exec(seed, $";WITH n AS(SELECT TOP(2501) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b) INSERT dbo.positions(system_id,name,qty,price,[order]) SELECT {sy},N'Row '+CONVERT(nvarchar(16),i),2,17.5,i FROM n OPTION(MAXDOP 1)");
                using var first = new SqlCommand($"SELECT MIN(id) FROM dbo.positions WHERE system_id={sy}", seed) { CommandTimeout = 5 };
                rows[i] = Convert.ToInt64(first.ExecuteScalar());
            }
            if (priceOnly)
            {
                F61NetworkPriceChecks.Run(cs, docs[0], rows[0], directory, () => {
                    ObserveWaits();
                    if (!Safe(Inspect())) throw new InvalidOperationException("Shared server budget exceeded during addressed regression");
                });
                status = "PASS";
            }
            else
            {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
            if (root is null) throw new InvalidOperationException("Repository missing");
            foreach (var role in new[] { "a", "b" })
            {
                var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(root.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", "--f61-network-client", "-Log", "f61-network-" + nonce[..12] + "-" + role + ".log", "-TimeoutSeconds", "240" }) start.ArgumentList.Add(arg);
                if (File.Exists(Path.Combine(root.FullName, "f61-portable.json"))) {
                    start.ArgumentList.Add("-ExecutablePath");
                    start.ArgumentList.Add(Path.Combine(root.FullName, "app/GmcSmeta.App.Checks.exe"));
                }
                start.Environment["GMC_F61_NET_CS"] = cs;
                if (target.Home) start.Environment["GMC_F61_NET_HOME_HOST"] = target.Host;
                else start.Environment.Remove("GMC_F61_NET_HOME_HOST");
                if (target.Home) start.Environment["GMC_F61_NET_HOME_PORT"] = target.Port.ToString();
                else start.Environment.Remove("GMC_F61_NET_HOME_PORT");
                start.Environment.Remove("GMC_F61_NET_PASSWORD");
                start.Environment["GMC_F61_NET_NONCE"] = nonce;
                start.Environment["GMC_F61_NET_OUT"] = directory;
                start.Environment["GMC_F61_NET_ROLE"] = role;
                start.Environment["GMC_F61_NET_DOCS"] = string.Join(",", docs);
                start.Environment["GMC_F61_NET_ROWS"] = string.Join(",", rows);
                if (detailedTrace) start.Environment["GMC_SMETA_STARTUP_TRACE_DIR"] = Path.Combine(directory, "trace-" + role);
                else start.Environment.Remove("GMC_SMETA_STARTUP_TRACE_DIR");
                if (summaryOnly) start.Environment["GMC_F61_NET_TAB"] = "Summary";
                else start.Environment.Remove("GMC_F61_NET_TAB");
                children.Add(Process.Start(start)!);
            }
            var watch = Stopwatch.StartNew(); var stopped = false; var busySamples = 0;
            while (children.Any(p => !p.HasExited))
            {
                var h = Inspect();
                busySamples = h.Active > 4 || h.Runnable > 1 ? busySamples + 1 : 0;
                // A short two-client burst may have two runnable requests. Stop
                // sustained CPU pressure after three samples; memory/foreign
                // blocking limits remain immediate. No limit changes on server.
                if (children.Any(p => p.HasExited && p.ExitCode != 0) || h.Blocked > 0 || h.Grants > 0 || h.FreeMb < 2048 || busySamples >= 3 || watch.Elapsed.TotalSeconds > 180) {
                    stopped = true; File.WriteAllText(Path.Combine(directory, "STOP"), "Shared resource/deadline guard");
                }
                ObserveWaits(); Thread.Sleep(1000);
            }
            foreach (var p in children) if (p.ExitCode != 0) throw new InvalidOperationException("WPF client failed; see private client evidence");
            if (stopped) throw new InvalidOperationException("Shared resource/deadline guard stopped admission");
            using var verify = new SqlCommand("SELECT COUNT(*) FROM dbo.positions", seed) { CommandTimeout = 5 };
            if (Convert.ToInt32(verify.ExecuteScalar()) != 5002) throw new InvalidOperationException("Fixture row count changed");
            for (var i = 0; i < 2; i++)
            {
                using var sums = new SqlCommand("SELECT SUM(CONVERT(decimal(18,4),p.qty)*CONVERT(decimal(18,4),p.price))," +
                    "SUM(CASE WHEN p.qty<>2 OR p.price<>CASE WHEN p.id=@first AND @docIndex=0 THEN 102 ELSE 17.5 END " +
                    "OR ISNULL(p.purchase_price,-1)<>CASE WHEN p.id=@first THEN CASE WHEN @docIndex=0 THEN 401 ELSE 102 END " +
                    "WHEN p.id=@first+1 AND @docIndex=0 THEN 102 ELSE -1 END THEN 1 ELSE 0 END) " +
                    "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc", seed) { CommandTimeout = 5 };
                sums.Parameters.AddWithValue("@doc", docs[i]); sums.Parameters.AddWithValue("@first", rows[i]); sums.Parameters.AddWithValue("@docIndex", i);
                using var r = sums.ExecuteReader(); r.Read();
                if (r.GetDecimal(0) != (i == 0 ? 87704m : 87535m) || r.GetInt32(1) != 0)
                    throw new InvalidOperationException("Final full dataset or exact total mismatch");
            }
            status = "PASS";
            }
        }
        catch (Exception ex) { failure = ex.GetType().Name + (ex is SqlException se ? ":" + se.Number : ""); Console.Error.WriteLine("Network diagnostic stopped: " + failure); }
        finally
        {
            File.WriteAllText(Path.Combine(directory, "STOP"), "Runner finished; no further admission");
            // Never drop or force-disconnect a database while owned writers may still be committing.
            foreach (var p in children) { if (!p.HasExited) p.WaitForExit(); p.Dispose(); }
            try
            {
                if (created && master.State == System.Data.ConnectionState.Open)
                {
                    using var owner = new SqlConnection(new SqlConnectionStringBuilder(cs) { Pooling = false }.ConnectionString); owner.Open();
                    using var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", owner) { CommandTimeout = 5 };
                    guard.Parameters.AddWithValue("@token", nonce);
                    if (Convert.ToInt32(guard.ExecuteScalar()) != 1) throw new InvalidOperationException("Ownership not proven; preserve fixture");
                    owner.Close(); SqlConnection.ClearPool(owner);
                    // Closed child processes and this process's exact pool only; never ClearAllPools.
                    using (var pool = new SqlConnection(cs)) SqlConnection.ClearPool(pool);
                    using (var pool = new SqlConnection(new SqlConnectionStringBuilder(cs) { ApplicationName = "GMC-Smeta C# Pilot", ConnectTimeout = 5 }.ConnectionString)) SqlConnection.ClearPool(pool);
                    Exec(master, $"DROP DATABASE [{database}]"); cleaned = true;
                }
            }
            catch (Exception ex) { status = "FAIL"; failure += ";cleanup:" + ex.GetType().Name + (ex is SqlException se ? ":" + se.Number : ""); }
            File.WriteAllText(Path.Combine(directory, "evidence.json"), JsonSerializer.Serialize(new {
                Status = status, Failure = failure, Database = database, Created = created, Cleaned = cleaned,
                Tabs = priceOnly ? new[] { "SQL_PRICE_REGRESSION" } : summaryOnly ? new[] { "Summary" } : new[] { "Materials", "Summary" },
                WpfProcesses = priceOnly || preflightOnly ? 0 : 2,
                Server = identity, Version = version, Transport = transport,
                Profile = target.Profile, ExpectedServer = target.Identity, PhysicalServer = physicalServer,
                Topology = string.Equals(Environment.MachineName, physicalServer, StringComparison.OrdinalIgnoreCase)
                    ? (target.Home ? "SERVER_LOCAL_TCP_HOME_SQL" : "SERVER_LOCAL_TCP_SHARED_SQL")
                    : (target.Home ? "CLIENT_PC_TCP_HOME_SQL" : "CLIENT_PC_TCP_SHARED_SQL"),
                ClientMachine = Environment.MachineName, ConnectionMs = connectionMs, RoundTripMs = roundTrips,
                SqlLogin = sqlLogin, CanObserveServer = canObserveServer, CanCreateDatabase = canCreateDatabase,
                TlsVerified = tlsVerified, CanObservePerformance = canObservePerformance, IsolatedHome = isolatedHome,
                Endpoint = target.Endpoint, Instance = target.Instance,
                RestrictedSessionProbe = restrictedProbe,
                DetailedTrace = detailedTrace,
                MaxClients = 2, RowsPerDocument = 2501, DataMaxMb = 128, LogMaxMb = 64, DatabaseMaxDop = 1,
                Isolation = "Separate synthetic catalog; shared Express CPU/memory/IO; no hard resource isolation",
                Health = health, OwnSessionWaitSnapshots = waits,
                WaitLimit = "Cumulative snapshots for own sessions only, sampled once/second; short-lived sessions may be missed; not global wait attribution",
                Coverage = priceOnly ? "Addressed SQL API regression only, no WPF. No physical COMMIT break." :
                    preflightOnly ? "Master/DMV preflight only; no fixture or WPF workload." :
                    "Two isolated WPF desktops; see client JSON. No production data, cache flushing, server setting changes, physical input or physical COMMIT break."
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Network diagnostic: {status}; created={created}; cleaned={cleaned}; evidence={directory}");
        }
        return status == "PASS" && cleaned ? 0 : 1;
    }
}
