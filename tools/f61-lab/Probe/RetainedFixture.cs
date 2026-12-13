using System.Data.Common;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class Probe
{
    static int RetainedFixture(DirectoryInfo root, string action, string? output)
    {
        var writeFixture=Environment.GetEnvironmentVariable("GMC_RETAINED_WRITE_FIXTURE")=="1";
        var statePath = Path.Combine(root.FullName, "Manual", writeFixture ? "retained-write-fixture.json" : "retained-fixture.json");
        var cs = Environment.GetEnvironmentVariable("GMC_RETAINED_MASTER") ?? throw new Exception("Retained master context missing");
        var sql = Assembly.Load("Microsoft.Data.SqlClient");
        DbConnection Connect(string database)
        {
            var builder = Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnectionStringBuilder")!, cs)!;
            builder.GetType().GetProperty("InitialCatalog")!.SetValue(builder, database);
            var connection = (DbConnection)Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnection")!, Get(builder,"ConnectionString"))!;
            try { connection.Open(); return connection; } catch { connection.Dispose(); throw; }
        }
        object? Scalar(DbConnection c, string text)
        {
            using var cmd = c.CreateCommand(); cmd.CommandText=text; cmd.CommandTimeout=30; return cmd.ExecuteScalar();
        }
        void Execute(DbConnection c, string text)
        {
            using var cmd=c.CreateCommand(); cmd.CommandText=text; cmd.CommandTimeout=60; cmd.ExecuteNonQuery();
        }
        using var master=Connect("master");
        using (var identity=master.CreateCommand())
        {
            identity.CommandText="SELECT CONVERT(nvarchar(128),@@SERVERNAME),CONVERT(nvarchar(32),CONNECTIONPROPERTY('net_transport')),IS_SRVROLEMEMBER('sysadmin'),(SELECT encrypt_option FROM sys.dm_exec_connections WHERE session_id=@@SPID)";
            using var rd=identity.ExecuteReader();
            if (!rd.Read() || rd.GetString(0)!="WIN-PJILKU9M5U1\\GMCF61" || rd.GetString(1)!="TCP" || Convert.ToInt32(rd.GetValue(2))!=0 || rd.GetString(3)!="TRUE")
                throw new Exception("Retained target identity/TCP/TLS/login rejected");
        }
        Console.WriteLine("RETAINED strict TLS/IP/certificate-name identity verified; hosts untouched");
        Execute(master,"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'GMC_F61_BOUNDED_DIAGNOSTIC',@LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=0; IF @r<0 THROW 51039,'Another diagnostic active',1;");
        Dictionary<string,object?> state;
        if (File.Exists(statePath))
        {
            var doc=JsonDocument.Parse(File.ReadAllText(statePath));
            if(writeFixture && doc.RootElement.TryGetProperty("Dirty",out var dirty) && dirty.GetBoolean() && action is not ("snapshot" or "hold" or "restore-diagnostic"))
                throw new Exception("Prior write diagnostic not restored; preserve fixture and investigate, no automatic rerun");
            state=doc.RootElement.EnumerateObject().ToDictionary(p=>p.Name,p=>(object?)p.Value.Clone());
            if (!doc.RootElement.GetProperty("Created").GetBoolean() || !doc.RootElement.GetProperty("Seeded").GetBoolean())
                throw new Exception("Retained setup incomplete; preserve database and review, no automatic repair/removal");
        }
        else
        {
            if (action!="setup") throw new Exception("Create retained fixture explicitly with setup first");
            var nonce=Guid.NewGuid().ToString("N"); var database="GmcSmetaPilot_E2E_"+nonce[..12];
            state=new() { ["Database"]=database,["Nonce"]=nonce,["Server"]="WIN-PJILKU9M5U1\\GMCF61",
                ["Created"]=false,["Seeded"]=false,["Cleaned"]=false,["Retained"]=true,["CanonicalFormulas"]=true,["Pids"]=Array.Empty<int>() };
            if(writeFixture){state["Role"]="Write";state["Dirty"]=false;}
            void Save()=>File.WriteAllText(statePath,JsonSerializer.Serialize(state,new JsonSerializerOptions{WriteIndented=true}));
            Save();
            Execute(master,"CREATE DATABASE ["+database+"]"); state["Created"]=true;Save();
            using var seed=Connect(database);
            using (var files=seed.CreateCommand())
            {
                files.CommandText="SELECT name,type FROM sys.database_files";
                var limits=new List<(string,int)>();
                using(var rd=files.ExecuteReader()) while(rd.Read()) limits.Add((rd.GetString(0),Convert.ToInt32(rd.GetValue(1))==1?64:128));
                foreach(var (name,limit) in limits) Execute(master,"ALTER DATABASE ["+database+"] MODIFY FILE(NAME=N'"+name.Replace("'","''")+"',MAXSIZE="+limit+"MB,FILEGROWTH=8MB)");
            }
            Execute(master,"ALTER DATABASE ["+database+"] SET RECOVERY SIMPLE");
            Execute(seed,"ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP=1");
            var schema=File.ReadAllText(Path.Combine(root.FullName,"Manual","PilotSchema.sql"));
            var seedSql=File.ReadAllText(Path.Combine(root.FullName,"Manual","RetainedSeed.sql"));
            if(Regex.IsMatch(schema+seedSql,@"\bDROP\s+DATABASE\b",RegexOptions.IgnoreCase)) throw new Exception("Unexpected database deletion SQL rejected");
            Execute(seed,schema);
            Execute(seed,"INSERT dbo.__pilot_provenance(token,database_name,server_name) VALUES(N'"+nonce+"',DB_NAME(),@@SERVERNAME)");
            Execute(seed,seedSql);
            state["Seeded"]=true;Save();
            Console.WriteLine("RETAINED fixture created once: "+database);
        }
        string Text(string key)=>state[key] is JsonElement e?e.GetString()!:Convert.ToString(state[key])!;
        var db=Text("Database");var token=Text("Nonce");
        if(!Regex.IsMatch(token,"^[0-9a-f]{32}$") || db!="GmcSmetaPilot_E2E_"+token[..12] || Text("Server")!="WIN-PJILKU9M5U1\\GMCF61")
            throw new Exception("Retained metadata rejected");
        using var owned=Connect(db);
        if(Convert.ToInt32(Scalar(owned,"SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=N'"+token+"' AND database_name=DB_NAME() AND server_name=@@SERVERNAME"))!=1)
            throw new Exception("Retained ownership not proven");
        if(action=="restore-diagnostic")
        {
            if(!writeFixture || output is null)throw new Exception("Explicit owned diagnostic recovery required");
            RestoreOwnedDiagnostic(root,owned,sql,cs,db,statePath,output);
        }
        else if(action=="hold")
        {
            if(!writeFixture || output is null || !Path.GetFullPath(output).StartsWith(root.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("Scoped write-lock directory required");
            using var tx=owned.BeginTransaction();
            try
            {
                using(var cmd=owned.CreateCommand()){cmd.Transaction=tx;cmd.CommandText="SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'";cmd.ExecuteScalar();}
                File.WriteAllText(Path.Combine(output,"lock-ready"),"ready");var watch=System.Diagnostics.Stopwatch.StartNew();
                while(!File.Exists(Path.Combine(output,"release-lock")))
                {if(watch.Elapsed.TotalSeconds>150)throw new TimeoutException("Owned diagnostic lock release timed out");Thread.Sleep(20);}
            }
            finally{tx.Rollback();}
        }
        else if(action=="snapshot")
        {
            if(output is null || !Path.GetFullPath(output).StartsWith(root.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new Exception("Snapshot output must be in the laboratory");
            var core=Assembly.Load("GmcSmeta.Core");
            var method=core.GetType("GmcSmeta.Core.Db.SqlServerUndo")!.GetMethods(All).Single(m=>m.Name=="Snapshot");
            var args=method.GetParameters().Select(p=>p.HasDefaultValue?p.DefaultValue:null).ToArray();
            var document=Environment.GetEnvironmentVariable("GMC_RETAINED_SNAPSHOT_DOCUMENT")=="2"?2:1;
            args[0]=owned;args[1]=null;args[2]=document;
            var snapshot=method.Invoke(null,args)!;
            File.WriteAllText(output,(string)Get(snapshot,"Canonical")!);
        }
        else if(action!="setup" && action!="validate") throw new Exception("Unsupported retained action");
        Console.WriteLine("RETAINED ownership verified; database preserved; no hosts operations");
        return 0;
    }
}
