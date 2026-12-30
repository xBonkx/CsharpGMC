using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

// Release evidence only: two explicitly named, separately restored test copies
// of one verified backup. No database discovery, migration, business DML or DDL.
internal static class ReleaseFinanceParity
{
    private sealed record DbIdentity(string Server,Guid DatabaseGuid,string Database);
    private sealed record Difference(string Side,string Kind,string Id,string Field,object? Before=null,object? After=null);
    private sealed record TableLine(string Key,decimal? Cost,decimal? Sell);
    private sealed record TableAmounts(IReadOnlyList<TableLine> Lines,int NoCost,bool VatTop,decimal VatRate,decimal Vat,decimal Total,decimal DiscountPercent);
    private sealed record SingleAmounts(decimal Period,decimal Year,decimal Start,decimal Vat,decimal Total,bool GrossCumulative);
    private sealed class Capture
    {
        internal Dictionary<string,Dictionary<long,string>> Raw { get; }=new();
        internal Dictionary<int,ContractTotals> Estimate { get; }=new();
        internal Dictionary<int,ContractTotals> Summary { get; }=new();
        internal Dictionary<int,TableAmounts> Totals { get; }=new();
        internal Dictionary<long,SingleAmounts> SingleKs3 { get; }=new();
        internal Dictionary<(long,string),KsGroupReport> GroupKs3 { get; }=new();
        internal MigrationFinanceSnapshot? Finance { get; set; }
    }

    internal static int SelfCheck()
    {
        var errors=new List<Difference>();
        Compare("money",new Dictionary<int,decimal>{{1,10m},{2,10m}},new Dictionary<int,decimal>{{1,10.0001m},{3,10m}},errors);
        if(errors.Count!=3 || !errors.Any(e=>e.Id=="2"&&e.Field=="Missing S01 ID") ||
            !errors.Any(e=>e.Id=="3"&&e.Field=="Missing legacy ID") || !errors.Any(e=>e.Id=="1"))
            throw new InvalidOperationException("Exact comparison or census differs.");
        errors.Clear();
        CompareOne("check","money","7",new {Total=100m,Vat=20m},new {Total=100m,Vat=20.01m},errors);
        if(errors is not [{Field:"Vat",Id:"7"}]) throw new InvalidOperationException("Equal total hid a component mismatch.");
        using var table=new DataTable();table.Columns.Add("value",typeof(double));
        table.Rows.Add(2.675d);table.Rows.Add(Math.BitIncrement(2.675d));table.Rows.Add(DBNull.Value);table.Rows.Add(0d);
        using var reader=table.CreateDataReader();var hashes=new HashSet<string>();
        while(reader.Read()) hashes.Add(NativeRowHash(reader));
        if(hashes.Count!=4) throw new InvalidOperationException("Native FLOAT or NULL evidence collapsed.");
        Console.WriteLine("PASS financial parity comparator census, sub-cent, field and exact native witness.");return 0;
    }

    internal static int Run(string evidence)
    {
        var differences=new List<Difference>();
        var sides=new Dictionary<string,object>();
        // CreateNew avoids overwriting earlier evidence even on error. Keep it local.
        using var output=new FileStream(Path.GetFullPath(evidence),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var backup=Environment.GetEnvironmentVariable("GMC_FINANCE_PARITY_BACKUP_SHA256")??"";
        var mode=Environment.GetEnvironmentVariable("GMC_FINANCE_PARITY_S01_MODE")??"";
        try
        {
            if(!Regex.IsMatch(backup,"\\A[0-9a-fA-F]{64}\\z")) throw new InvalidOperationException("Verified source backup SHA256 required.");
            if(mode is not ("runtime" or "fixture" or "qa-runtime")) throw new InvalidOperationException("Explicit S01 runtime, separately pinned QA runtime, or synthetic fixture mode required.");
            var nonce=Environment.GetEnvironmentVariable("GMC_FINANCE_PARITY_DEPLOYMENT")??"";
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
                !Guid.TryParse(Environment.GetEnvironmentVariable("GMC_FINANCE_PARITY_EPOCH"),out var epoch) || epoch==Guid.Empty)
                throw new InvalidOperationException("Explicit S01 runtime or fixture identity required.");
            var runtimeVersion=0;
            if(mode!="fixture" && (!int.TryParse(Environment.GetEnvironmentVariable("GMC_FINANCE_PARITY_RUNTIME_VERSION"),out runtimeVersion) ||
                !SqlRuntimeSecurity.SupportedContractVersion(runtimeVersion))) throw new InvalidOperationException("Explicit runtime contract version required.");
            var legacy=Target("GMC_FINANCE_PARITY_LEGACY_CS");
            var owned=Target("GMC_FINANCE_PARITY_S01_CS",mode=="fixture"?nonce:null);
            if(!legacy.InitialCatalog.StartsWith("GmcSmetaPilot_ReleaseCheck_",StringComparison.Ordinal) ||
                !legacy.InitialCatalog.EndsWith("_Base",StringComparison.Ordinal) ||
                mode!="fixture" && owned.InitialCatalog != legacy.InitialCatalog[..^5]+"_S01")
                throw new InvalidOperationException("A fresh ReleaseCheck_*_Base plus explicit isolated S01 copy is required.");
            if(!int.TryParse(Environment.GetEnvironmentVariable("GMC_FINANCE_PARITY_LEGACY_SCHEMA"),out var legacySchema) || legacySchema is not (31 or 32))
                throw new InvalidOperationException("Explicit restored legacy schema 31/32 required.");
            Capture before;
            DbIdentity baseIdentity,s01Identity;
            using(var conn=new SqlConnection(legacy.ConnectionString))
            {
                conn.Open();
                using(var guard=new SqlCommand("SELECT CONVERT(nvarchar(32),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))",conn))
                    if(!Equals(guard.ExecuteScalar(),"READ_ONLY")) throw new InvalidOperationException("The historical Base must remain read-only.");
                SqlWriteClientAdmission.RequireLegacyWorkspace(conn);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                baseIdentity=RequireNativeIdentity(conn,tx,legacy.InitialCatalog,"GMC_FINANCE_PARITY_LEGACY");
                before=Read(conn,tx,legacySchema,"legacy",null,null,differences);
                tx.Commit();
                if(RequireNativeIdentity(conn,null,legacy.InitialCatalog,"GMC_FINANCE_PARITY_LEGACY")!=baseIdentity)
                    throw new InvalidOperationException("Historical restored database identity changed.");
            }
            sides.Add("legacy",new{Identity=baseIdentity,Counts=Counts(before)});
            if(mode!="fixture") SqlRuntimeAdmission.BeginLaunch(owned.ConnectionString,nonce,epoch,runtimeVersion);
            var candidate=SqlFeedSnapshot.RunOwnedSchema32OnWorker(owned.ConnectionString,nonce,(conn,tx,ct)=>
            {
                var identity=RequireNativeIdentity(conn,tx,owned.InitialCatalog,"GMC_FINANCE_PARITY_S01");
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                SqlWorkspaceStartupAdmission.RequireEpoch(epoch,checkpoint.Cursor.ProtocolEpoch);
                if(checkpoint.Cursor.IsPartial || checkpoint.HistoryLost) throw new InvalidOperationException("Incomplete S01 finance checkpoint.");
                return (Identity:identity,Capture:Read(conn,tx,32,"s01",nonce,checkpoint,differences));
            },default);
            s01Identity=candidate.Identity;var after=candidate.Capture;
            sides.Add("s01",new{Identity=s01Identity,Counts=Counts(after)});
            if(before.Finance is not {} a || after.Finance is not {} b) throw new InvalidOperationException("Incomplete finance capture.");
            Compare("contract",a.Contracts,b.Contracts,differences);
            Compare("KS2",a.Acts,b.Acts,differences);
            Compare("KS3 group",before.GroupKs3,after.GroupKs3,differences);
            Compare("KS3 single",before.SingleKs3,after.SingleKs3,differences);
            Compare("estimate",before.Estimate,after.Estimate,differences);
            Compare("summary",before.Summary,after.Summary,differences);
            Compare("totals",before.Totals,after.Totals,differences);
            foreach(var table in before.Raw.Keys.Union(after.Raw.Keys))
                Compare("native "+table,before.Raw.GetValueOrDefault(table)??new(),after.Raw.GetValueOrDefault(table)??new(),differences);
            CompareHistorical(backup,baseIdentity,legacySchema,after,differences);
        }
        catch(Exception ex)
        {
            // No connection strings, SQL/provider messages, names or private
            // document content in console/error diagnostics.
            differences.Add(new("comparison","capture","0",ex.GetType().Name));
        }
        var report=new { Status=differences.Count==0?"PASS":"FAIL",HistoricalCommit,BackupSha256=backup,S01Mode=mode,OrdinaryRuntimeVerified=mode=="runtime"&&differences.Count==0,
            SourceAssembly=typeof(ReleaseFinanceParity).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
                .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().SingleOrDefault()?.InformationalVersion,
            Scope=mode switch
            {
                "fixture"=>"Synthetic nonce-owned LocalDB S01 reader parity only; ordinary production runtime/TLS, live WPF and release acceptance NOT proved. Exact historical/source/owned values, no tolerance.",
                "qa-runtime"=>"Separately pinned isolated QA runtime comparison. This code does not change or bypass runtime admission; ordinary production TLS/runtime, live WPF and release acceptance are NOT proved.",
                _=>"Ordinary S01 runtime read-only comparison; exact historical/source/owned values, no tolerance. Live WPF and release acceptance separate."
            },
            Sides=sides,DifferenceCount=differences.Count,Differences=differences };
        JsonSerializer.Serialize(output,report,new JsonSerializerOptions{WriteIndented=true});
        Console.WriteLine($"{report.Status} financial parity: {differences.Count} mismatches or failed checks.");
        return differences.Count==0?0:1;
    }

    private static SqlConnectionStringBuilder Target(string variable,string? fixtureNonce=null)
    {
        var b=new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(variable)??throw new InvalidOperationException("Explicit isolated SQL target required."));
        if(fixtureNonce is null) SqlMigrationPlan.RequireRehearsalSource(b.InitialCatalog);
        if(b.InitialCatalog.Contains("Cutover",StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(b.DataSource) ||
            !string.IsNullOrEmpty(b.AttachDBFilename) || !string.IsNullOrEmpty(b.FailoverPartner) || b.MultipleActiveResultSets)
            throw new InvalidOperationException("Only one explicit restored test SQL catalog is allowed.");
        b.Pooling=false; b.Enlist=false; b.ConnectRetryCount=0; b.ConnectTimeout=5;
        b.ApplicationName="GMC release finance comparison read-only";
        if(fixtureNonce is not null) SqlWriteClientAdmission.RequireOwnedFixtureTarget(b.ConnectionString,fixtureNonce);
        return b;
    }

    private static DbIdentity RequireNativeIdentity(SqlConnection conn,SqlTransaction? tx,string database,string prefix)
    {
        var expectedServer=Environment.GetEnvironmentVariable(prefix+"_SERVER");
        if(string.IsNullOrWhiteSpace(expectedServer) || !Guid.TryParse(Environment.GetEnvironmentVariable(prefix+"_DATABASE_GUID"),out var expectedGuid) || expectedGuid==Guid.Empty)
            throw new InvalidOperationException("Explicit native restored database identity required.");
        using var cmd=new SqlCommand("SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),database_guid,DB_NAME() FROM sys.database_recovery_status WHERE database_id=DB_ID()",conn,tx);
        using var r=cmd.ExecuteReader();
        if(!r.Read() || r.IsDBNull(0)||r.IsDBNull(1)||r.IsDBNull(2)) throw new InvalidOperationException("Native database identity unavailable.");
        var actual=new DbIdentity(r.GetString(0),r.GetGuid(1),r.GetString(2));
        if(r.Read()||actual.Server!=expectedServer||actual.DatabaseGuid!=expectedGuid||actual.Database!=database)
            throw new InvalidOperationException("Native restored database identity mismatch.");
        return actual;
    }

    private static object Counts(Capture c)=>new { Contracts=c.Finance?.Contracts.Count,Acts=c.Finance?.Acts.Count,
        SignedActs=c.Finance?.Acts.Values.Count(a=>a.Signed),Groups=c.GroupKs3.Count,SingleKs3=c.SingleKs3.Count,Estimate=c.Estimate.Count,Summary=c.Summary.Count,Totals=c.Totals.Count,
        Raw=c.Raw.ToDictionary(p=>p.Key,p=>p.Value.Count) };

    private static Capture Read(SqlConnection conn,SqlTransaction tx,int version,string side,string? nonce,
        SqlFeedSnapshot.OwnedProjectionCheckpoint? checkpoint,List<Difference> errors)
    {
        if(nonce is null || SqlRuntimeAdmission.Active) SqlMigrationPlan.RequireRehearsalSource(conn.Database);
        else SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var c=new Capture();
        void Fail(int id,string phase,Exception ex)=>errors.Add(new(side,phase,id.ToString(CultureInfo.InvariantCulture),ex.GetType().Name));
        // Native financial inputs, including signed historical act headers and
        // each exact persisted act line. No decimal/display conversion of FLOAT.
        var queries=new Dictionary<string,string>
        {
            ["contracts"]="SELECT id,object_id,kind,form,number,[date],company_id,base_contract_id,stage_of,stage_no,stage_rest,stage_sum,vat_rate,discount_percent,smr_mode,smr_amount,smr_percent,transport_amount,pnr_amount,transport_cost,pnr_cost,consumables_cost,other_cost,reserve_cost,locked FROM dbo.contracts ORDER BY id",
            ["systems"]="SELECT id,contract_id,parent_id,[order],smr_amount,stage_sys_src FROM dbo.systems ORDER BY id",
            ["positions"]="SELECT id,system_id,parent_id,[order],stage_src,name,unit,qty,price,work_price,purchase_price,work_cost,work_sell,out_of_kp,area_manual,formulas,extra_json FROM dbo.positions ORDER BY id",
            ["tags"]="SELECT id,[key],rules FROM dbo.tags ORDER BY id",
            ["acts"]="SELECT id,contract_id,number,[date],period_from,period_to,signed,smr_amount,smr_by_system,transport_amount,pnr_amount,rows_exact,gross_adjustment_cents,discount_percent,discount_override,manual_total_cents,section_amounts_json,ds_no,ds_date,ds_extra FROM dbo.acts ORDER BY id",
            ["act_lines"]="SELECT id,act_id,position_id,qty,price,work_price,qty_formula FROM dbo.act_lines ORDER BY id",
            ["procurement"]="SELECT id,position_id,supplier_id,cost_price,source FROM dbo.procurement ORDER BY id"
        };
        foreach(var (table,sql) in queries)
        {
            try
            {
                var rows=new Dictionary<long,string>(); using var cmd=new SqlCommand(sql,conn,tx){CommandTimeout=120};
                using var r=cmd.ExecuteReader();
                while(r.Read())
                {
                    var id=SqlInteger.ReadInt64(r,0);
                    if(id<=0||!rows.TryAdd(id,NativeRowHash(r))) throw new InvalidOperationException("Duplicate or invalid native identity.");
                }
                c.Raw.Add(table,rows);
            }
            catch(Exception ex) { Fail(0,"Native "+table,ex); }
        }
        c.Finance=MigrationFinanceSnapshot.ReadInSnapshot(conn,tx,version,nonce,(id,local,scope)=>
        {
            var prepared=scope is null?null:new KsGroupReport.Prepared(scope);
            foreach(var act in local)
            {
                SingleAmounts amounts;
                // The old displayed KS3 route requires a legal document scope.
                // A pure local fallback would invent a report the user could not open.
                if(prepared is null)
                {
                    errors.Add(new(side,"KS3 single",act.Id.ToString(CultureInfo.InvariantCulture),"No admitted legal report scope"));
                    continue;
                }
                var report=prepared.Single(act.Id);
                amounts=new(report.PeriodNet,report.YearNet,report.SinceStartNet,report.PeriodVat,report.PeriodGross,report.GrossCumulative);
                c.SingleKs3.Add(act.Id,amounts);
            }
        },(id,group)=>c.GroupKs3.Add((id,group.Key),group),Fail);
        var finance=c.Finance;
        CheckCensus("contracts",finance.Contracts.Keys.Select(id=>(long)id));
        CheckCensus("acts",finance.Acts.Keys);
        CheckCensus("acts",c.SingleKs3.Keys,"KS3 single census");
        if(c.Raw.TryGetValue("positions",out var positions) && finance.Contracts.Values.Sum(t=>(long)t.Positions)!=positions.Count)
            errors.Add(new(side,"positions","0","Count",positions.Count,finance.Contracts.Values.Sum(t=>(long)t.Positions)));
        if(finance.Contracts.Count==0) errors.Add(new(side,"contract","0","Empty corpus"));
        foreach(var (id,canonical) in finance.Contracts.OrderBy(p=>p.Key))
        {
            try
            {
                var estimate=EstimateReader.LoadSqlAsync(conn,id,default,tx,includeDiscount:true,captureNativeSectionOrders:checkpoint is not null).GetAwaiter().GetResult();
                c.Estimate.Add(id,estimate.Totals);
                CompareOne(side,"estimate vs contract",id.ToString(CultureInfo.InvariantCulture),canonical,estimate.Totals,errors);
            }
            catch(Exception ex){Fail(id,"Estimate",ex);}
            try
            {
                var summary=SqlServerCostSummary.Summary(conn,id,out var totals,out var rules,transaction:tx,rehearsalSchema:version);
                if(totals is null||totals.Id!=id) throw new InvalidOperationException("Missing summary document totals.");
                c.Summary.Add(id,totals);
                CompareOne(side,"summary vs contract",id.ToString(CultureInfo.InvariantCulture),canonical,totals,errors);
                var table=checkpoint is null ? SqlServerCostTotals.BuildTotals(conn,id,summary,totals,rules,default,tx):
                    SqlServerCostTotals.ReadOwnedTotals(conn,tx,id,checkpoint,default,nonce!).Totals;
                c.Totals.Add(id,new(table.Lines.Select(l=>new TableLine(l.Key,l.Cost,l.Sell)).ToArray(),table.NoCost,table.VatTop,table.VatRate,table.Vat,table.Total,table.DiscountPercent));
                if(table.Total!=canonical.Total)
                    errors.Add(new(side,"totals vs contract",id.ToString(CultureInfo.InvariantCulture),"Total",canonical.Total,table.Total));
            }
            catch(Exception ex){Fail(id,"Summary/Totals",ex);}
        }
        CheckCensus("contracts",c.Estimate.Keys.Select(id=>(long)id),"Estimate census");
        CheckCensus("contracts",c.Summary.Keys.Select(id=>(long)id),"Summary census");
        CheckCensus("contracts",c.Totals.Keys.Select(id=>(long)id),"Totals census");
        return c;

        void CheckCensus(string table,IEnumerable<long> actual,string? phase=null)
        {
            if(!c.Raw.TryGetValue(table,out var raw)) return; // already failed capture
            var ids=actual.ToHashSet();
            foreach(var id in raw.Keys.Except(ids)) errors.Add(new(side,phase??table,id.ToString(CultureInfo.InvariantCulture),"Missing reader ID"));
            foreach(var id in ids.Except(raw.Keys)) errors.Add(new(side,phase??table,id.ToString(CultureInfo.InvariantCulture),"Unexpected reader ID"));
        }
    }

    private static string NativeRowHash(DbDataReader reader)
    {
        using var bytes=new MemoryStream(); using var writer=new BinaryWriter(bytes,Encoding.UTF8,true);
        for(int i=0;i<reader.FieldCount;i++)
        {
            switch(reader.GetValue(i))
            {
                case DBNull: writer.Write((byte)0); break;
                case double d: writer.Write((byte)1); writer.Write(BitConverter.DoubleToInt64Bits(d)); break;
                case float f: writer.Write((byte)2); writer.Write(BitConverter.SingleToInt32Bits(f)); break;
                case string s: writer.Write((byte)3); writer.Write(s); break;
                case byte or short or int or long:writer.Write((byte)4); writer.Write(Convert.ToInt64(reader.GetValue(i),CultureInfo.InvariantCulture)); break;
                case bool flag:writer.Write((byte)5); writer.Write(flag); break;
                case DateTime date:writer.Write((byte)6); writer.Write(date.Ticks); break;
                case decimal n:writer.Write((byte)7); writer.Write(n.ToString("G29",CultureInfo.InvariantCulture)); break;
                default:throw new InvalidOperationException("Unexpected native finance field type.");
            }
        }
        writer.Flush(); return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0,checked((int)bytes.Length))));
    }

    // The operator-confirmed previous installed binary was built from this
    // exact commit. The auxiliary exporter compiles only the old native readers.
    private const string HistoricalCommit="de5d310102675f7aa84c996e02b3e62c5703fc5a";
    private static void CompareHistorical(string backup,DbIdentity database,int schema,Capture current,List<Difference> errors)
    {
        var path=Environment.GetEnvironmentVariable("GMC_FINANCE_PARITY_HISTORICAL_JSON");
        if(string.IsNullOrWhiteSpace(path)) { errors.Add(new("historical","capture","0","Previous compiled source evidence missing")); return; }
        using var file=JsonDocument.Parse(File.ReadAllText(path)); var root=file.RootElement;
        if(root.GetProperty("Status").GetString()!="PASS" || root.GetProperty("SourceCommit").GetString()!=HistoricalCommit ||
            !string.Equals(root.GetProperty("BackupSha256").GetString(),backup,StringComparison.OrdinalIgnoreCase) ||
            root.GetProperty("Database").GetString()!=database.Database || root.GetProperty("Schema").GetInt32()!=schema ||
            root.GetProperty("Server").GetString()!=database.Server ||root.GetProperty("DatabaseGuid").GetGuid()!=database.DatabaseGuid ||
            root.GetProperty("CoreAssembly").GetString()!="1.35.31+"+HistoricalCommit ||
            !Regex.IsMatch(root.GetProperty("CoreSha256").GetString()??"","\\A[0-9a-fA-F]{64}\\z"))
        { errors.Add(new("historical","capture","0","Previous source/backup/clone/schema differs")); return; }
        var f=current.Finance!;
        Compare("historical contract",root.GetProperty("Contracts").EnumerateArray().ToDictionary(x=>x.GetProperty("Id").GetInt32()),
            f.Contracts.ToDictionary(p=>p.Key,p=>JsonSerializer.SerializeToElement(p.Value)),errors);
        Compare("historical KS2",root.GetProperty("Acts").EnumerateArray().ToDictionary(x=>x.GetProperty("Id").GetInt64()),
            f.Acts.ToDictionary(p=>p.Key,p=>JsonSerializer.SerializeToElement(p.Value)),errors);
        Compare("historical KS3 group",root.GetProperty("Groups").EnumerateArray().ToDictionary(
            x=>(x.GetProperty("DocumentId").GetInt64(),x.GetProperty("Key").GetString()!),x=>x.GetProperty("Amounts")),
            f.Groups.ToDictionary(p=>p.Key,p=>JsonSerializer.SerializeToElement(p.Value)),errors);
        Compare("historical KS3 single",root.GetProperty("Singles").EnumerateArray().ToDictionary(x=>x.GetProperty("ActId").GetInt64(),x=>x.GetProperty("Amounts")),
            current.SingleKs3.ToDictionary(p=>p.Key,p=>JsonSerializer.SerializeToElement(p.Value)),errors);
    }

    private static void Compare<TKey,T>(string kind,IReadOnlyDictionary<TKey,T> a,IReadOnlyDictionary<TKey,T> b,List<Difference> errors) where TKey:notnull
    {
        foreach(var key in a.Keys.Union(b.Keys))
        {
            var id=key.ToString()??"?";
            if(!a.TryGetValue(key,out var first)){errors.Add(new("comparison",kind,id,"Missing legacy ID"));continue;}
            if(!b.TryGetValue(key,out var second)){errors.Add(new("comparison",kind,id,"Missing S01 ID"));continue;}
            CompareOne("comparison",kind,id,first,second,errors);
        }
    }
    private static void CompareOne<T>(string side,string kind,string id,T before,T after,List<Difference> errors)
    {
        var a=JsonSerializer.SerializeToElement(before);var b=JsonSerializer.SerializeToElement(after);
        if(JsonElement.DeepEquals(a,b)) return;
        if(a.ValueKind==JsonValueKind.Object && b.ValueKind==JsonValueKind.Object)
        {
            foreach(var p in a.EnumerateObject())
                if(!b.TryGetProperty(p.Name,out var next)||!JsonElement.DeepEquals(p.Value,next))
                    errors.Add(new(side,kind,id,p.Name,Safe(p.Value),Safe(next)));
            foreach(var p in b.EnumerateObject()) if(!a.TryGetProperty(p.Name,out _)) errors.Add(new(side,kind,id,p.Name));
        }
        else errors.Add(new(side,kind,id,"Value"));
        static object? Safe(JsonElement value)=>value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False ? value : null;
    }
}
