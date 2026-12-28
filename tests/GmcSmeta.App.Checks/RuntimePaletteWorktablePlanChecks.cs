using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Pure read-only plan attribution against current unchanged JSON1024 palette SQL.
// This diagnostic neither changes the query nor saves plans/parameters.
internal static partial class RuntimePaletteWorktablePlanChecks
{
    internal const string Flag="GMC_INPUT_PALETTE_WORKTABLE_PLAN";
    internal const string ManifestFlag="GMC_INPUT_PALETTE_WORKTABLE_MANIFEST";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_TxMeasure_20261229LinkedQty30C",Deployment="3de243d88da6482582f56fc6ef4ce775";
    private static readonly Guid GuidPin=new("716e0606-0bd5-4e77-be84-1bc10392533d"),
        Epoch=new("bd85cd03-780b-4627-89b5-6f39e73d26df"),PriorSession=new("20770e25-e32c-439c-b0a7-716960d34182");
    private const string PriorMarkerSha256="D34E4F255C27AC0004F040C0DF3262BA3970EEB800B246283CE6F33B2F546A69";
    private const int PaletteFields=29,OrdinalColumn=10,NoteColumn=28,Packet=SqlPlainPositionRead.EstimatePaletteLargePacket;
    private static string DirectoryPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
    private static string PriorMarker=>Path.Combine(DirectoryPath,GuidPin.ToString("N")+".linkedqty30.consumed");
    private static string Marker(int doc)=>Path.Combine(DirectoryPath,GuidPin.ToString("N")+$".palette-worktable-plan-doc{doc}.readonly.consumed");
    private static readonly (int Doc,string MarkerSha,string LogSha)[] PriorReads=
    [
        (13,"F4449DA613ECAB5595BC8AC19561696359F4033DD192E214DA14131354BCC0D7","CBBF1BEFA4533AB987F2FACB39AFB6636B708CDC2940FB7A3951BEE9CEECE51F"),
        (27,"E0D39F5D39A9420D0FE4E488154D3BDAA43F1C17281AFDD512BF794F35CC38FE","2DC1A667AD1E0D7474A27389AAFE9FD4D6000678A5695376EE292788476B55E3")
    ];
    private static void RequirePriorReads()
    {
        foreach(var prior in PriorReads)
        {
            string marker=Path.Combine(DirectoryPath,GuidPin.ToString("N")+$".palette-tail-doc{prior.Doc}.readonly.consumed");
            string log=Path.Combine(DirectoryPath,$"linkedQty30C-palette-tail-doc{prior.Doc}-runtime.log");
            Need(File.Exists(marker)&&File.Exists(log)&&Hash(File.ReadAllBytes(marker))==prior.MarkerSha&&
                Hash(File.ReadAllBytes(log))==prior.LogSha,"previous independently completed read-only evidence changed");
        }
    }
    private static void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("PALETTE_WORKTABLE_PLAN "+cause);}
    private static string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));

    internal static void ValidateSelector()
    {
        if(Environment.GetEnvironmentVariable(Flag) is not null||Environment.GetEnvironmentVariable(ManifestFlag) is not null)
            Require(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT"),CultureInfo.InvariantCulture));
    }

    private static void Require(string connection,int document)
    {
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Flag,ManifestFlag,"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID"};
        var cs=new SqlConnectionStringBuilder(connection);
        var path=Path.GetFullPath(Env(ManifestFlag));var expected=Path.Combine(DirectoryPath,"linkedQty30C-palette-worktable-plan-readonly-manifest.json");
        Need(RunRequested&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&cs.DataSource=="localhost"&&cs.InitialCatalog==Database&&
            cs.IntegratedSecurity&&!cs.TrustServerCertificate&&document is 13 or 27&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==GuidPin&&Env("GMC_COST_DEPLOYMENT")==Deployment&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==Epoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!="")&&string.Equals(path,expected,StringComparison.OrdinalIgnoreCase)&&
            File.Exists(PriorMarker)&&!File.Exists(Marker(document)),"exact reviewed independent read-only selector");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));var m=manifest.RootElement;
        string M(string field)=>m.GetProperty(field).GetString()??"";
        var priorBytes=File.ReadAllBytes(PriorMarker);
        using var prior=JsonDocument.Parse(priorBytes);var p=prior.RootElement;
        Need(M("Mode")=="palette-worktable-plan-readonly"&&M("Database")==Database&&M("DataSource")=="localhost"&&
            Guid.Parse(M("DatabaseGuid"))==GuidPin&&Guid.Parse(M("Epoch"))==Epoch&&M("Deployment")==Deployment&&
            Guid.Parse(M("PriorWriteSession"))==PriorSession&&m.GetProperty("PriorJournal").GetInt32()==60&&
            m.GetProperty("Documents").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual([13,27])&&
            m.GetProperty("PriorTracking").GetInt64()==60&&m.GetProperty("PriorReadProofs").EnumerateArray().Select(x=>(x.GetProperty("Document").GetInt32(),x.GetProperty("MarkerSha256").GetString()!,x.GetProperty("LogSha256").GetString()!)).SequenceEqual(PriorReads)&&M("PriorWriteMarkerSha256")==PriorMarkerSha256&&Hash(priorBytes)==PriorMarkerSha256&&Guid.Parse(p.GetProperty("guid").GetString()!)==GuidPin&&
            Guid.Parse(p.GetProperty("epoch").GetString()!)==Epoch&&p.GetProperty("deployment").GetString()==Deployment&&
            Guid.Parse(p.GetProperty("session").GetString()!)==PriorSession&&p.GetProperty("mode").GetString()=="linked-rest-qty30-held"&&
            p.GetProperty("document").GetInt32()==13&&p.GetProperty("ids").GetArrayLength()==30,
            "prior consumed write marker is exact and unchanged");
        RequirePriorReads();
    }

    private sealed class OwnerProof
    {
        private readonly SqlConnection conn;private readonly SqlTransaction tx;private readonly SqlWriteFeedCursor cursor;
        private readonly SqlSectionIdentity owner;private readonly HashSet<long> ids;
        private OwnerProof(SqlConnection c,SqlTransaction t,SqlWriteFeedCursor f,SqlSectionIdentity o,IReadOnlyList<long> actual)
        {(conn,tx,cursor,owner,ids)=(c,t,f,o,actual.ToHashSet());}
        internal static OwnerProof Capture(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,SqlSectionIdentity owner,
            IReadOnlyList<long> actual,CancellationToken token)
        {
            Need(tx.IsolationLevel==IsolationLevel.Snapshot&&ReferenceEquals(tx.Connection,conn)&&!cursor.IsPartial&&
                cursor.ProtocolEpoch==Epoch&&owner is {Schema32Fixture:true,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                owner.ProtocolEpoch==cursor.ProtocolEpoch&&actual.Count>=Packet&&actual.All(id=>id>0)&&actual.Distinct().Count()==actual.Count,
                "same Snapshot ordinary company owner and exact displayed IDs required");
            // This actual native reader includes StructuralLegalIdentityFrom
            // and the identical owner-only tail. Do not infer proof from the DTO,
            // CompanyRootExclusion, cheap metadata, or another transaction.
            var confirmed=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,owner.ContractId,token,renameAndOrder:true);
            Need(confirmed==owner,"exact native owner-tail proof missing");
            return new(conn,tx,cursor,confirmed,actual);
        }

        internal bool CanRead(SqlConnection c,SqlTransaction t,SqlWriteFeedCursor f,SqlSectionIdentity actual,
            IReadOnlyList<(long ContractId,long PositionId)> targets)=>
            ReferenceEquals(conn,c)&&ReferenceEquals(tx,t)&&ReferenceEquals(t.Connection,c)&&t.IsolationLevel==IsolationLevel.Snapshot&&
            ReferenceEquals(cursor,f)&&!f.IsPartial&&f.ProtocolEpoch==owner.ProtocolEpoch&&actual==owner&&targets.Count is >0 and <=Packet&&
            targets.All(x=>x.ContractId==owner.ContractId&&ids.Contains(x.PositionId))&&targets.Select(x=>x.PositionId).Distinct().Count()==targets.Count;

        internal string Sql(SqlConnection c,SqlTransaction t,SqlWriteFeedCursor f,SqlSectionIdentity actual,
            IReadOnlyList<(long ContractId,long PositionId)> targets)
        {
            Need(CanRead(c,t,f,actual,targets),"exact same native Snapshot owner required");
            return SqlPlainPositionRead.EstimatePaletteSql(SqlPlainPositionRead.EstimatePaletteJsonSource);
        }
    }

    private sealed record Journal(long Count,long Applied,int Unique,int Clients,long Tracking,string Digest);
    private static Journal ReadJournal(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        using var cmd=new SqlCommand("""
            SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),
                COUNT(DISTINCT client_session_id),CHANGE_TRACKING_CURRENT_VERSION() FROM dbo.gmc_write_operations;
            SELECT operation_id,client_session_id,outcome,CONVERT(varchar(64),request_hash,2),receipt_version,
                DATALENGTH(receipt),CONVERT(varchar(64),HASHBYTES('SHA2_256',receipt),2),
                DATALENGTH(notification),CONVERT(varchar(64),HASHBYTES('SHA2_256',notification),2),created_at
                FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);
        using var reader=cmd.ExecuteReader();
        Need(reader.Read(),"native read-only journal");long count=reader.GetInt64(0),applied=reader.GetInt64(1);
        int unique=reader.GetInt32(2),clients=reader.GetInt32(3);long tracking=reader.GetInt64(4);
        Need(count==60&&applied==60&&unique==60&&clients==1&&tracking==60&&!reader.Read()&&reader.NextResult(),"exact original 60 applied own receipts required");
        int seen=0;
        var digest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();Need(reader.GetGuid(1)==PriorSession,"prior native write session changed");
                w.Write(true);for(int i=0;i<reader.FieldCount;i++)SqlNativeValueWitness.WriteEvidence(w,reader,i,token);seen++;
            }
            w.Write(false);
        });
        Need(seen==60&&!reader.NextResult(),"exact prior journal size");
        return new(count,applied,unique,clients,tracking,digest);
    }

    private sealed record Column(string Name,string NativeType,Type ProviderType);
    private sealed record Row(int Ordinal,long Id,string Raw,SqlNoteWriteBaseline Color,SqlNoteWriteBaseline? Note);
    private sealed record Image(Column[] Columns,List<Row> Rows,long BudgetBytes,int Packets);
    private static bool SameField(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>
        SqlPlainPositionRead.SameIdentity(a,b)&&a.OriginalNote.Equals(b.OriginalNote)&&a.ContractName==b.ContractName&&a.SystemName==b.SystemName;
    private static bool SameRow(Row a,Row b)=>a.Ordinal==b.Ordinal&&a.Id==b.Id&&a.Raw==b.Raw&&SameField(a.Color,b.Color)&&
        (a.Note is null?b.Note is null:b.Note is not null&&SameField(a.Note,b.Note));


    private sealed record Metric(bool Known,long Reads,long Lob,long WorktableReads,long WorktableScans,
        long Cpu,long Elapsed,long CompileCpu,long CompileElapsed,double Client,int Unknown);
    private static Metric NativeStatistics(IReadOnlyList<string> messages,double elapsed)
    {
        const string ruIo="^Таблица \"([^\"]+)\"\\. Сканирований: (\\d+), логических операций чтения: (\\d+), физических операций чтения: (\\d+),.*?, логических операций чтения LOB: (\\d+), физических операций чтения LOB: (\\d+),.*\\.$";
        const string enIo="^Table '([^']+)'\\. Scan count (\\d+), logical reads (\\d+), physical reads (\\d+),.*?, lob logical reads (\\d+), lob physical reads (\\d+),.*\\.$";
        const string ruExecution=@"^\s*Время работы SQL Server:\s*Время ЦП = (\d+) мс, затраченное время = (\d+) мс\.\s*$";
        const string enExecution=@"^\s*SQL Server Execution Times:\s*CPU time\s*=\s*(\d+)\s*ms,\s*elapsed time\s*=\s*(\d+)\s*ms\.\s*$";
        const string ruCompile=@"^\s*Время синтаксического анализа и компиляции SQL Server:\s*время ЦП = (\d+) мс, истекшее время = (\d+) мс\.\s*$";
        const string enCompile=@"^\s*SQL Server parse and compile time:\s*CPU time\s*=\s*(\d+)\s*ms,\s*elapsed time\s*=\s*(\d+)\s*ms\.\s*$";
        const RegexOptions options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        static long Number(Match m,int index)=>long.Parse(m.Groups[index].Value,CultureInfo.InvariantCulture);
        long reads=0,lob=0,wreads=0,wscans=0,cpu=0,server=0,compileCpu=0,compileServer=0;
        int tables=0,executions=0,compilations=0,unknown=0;
        foreach(var message in messages)
        {
            var m=Regex.Match(message,ruIo,options);
            if(!m.Success)m=Regex.Match(message,enIo,options);
            if(m.Success)
            {
                tables++;reads=checked(reads+Number(m,3));lob=checked(lob+Number(m,5));
                if(m.Groups[1].Value=="Worktable"){wreads=checked(wreads+Number(m,3));wscans=checked(wscans+Number(m,2));}
                continue;
            }
            m=Regex.Match(message,ruExecution,options);if(!m.Success)m=Regex.Match(message,enExecution,options);
            if(m.Success){executions++;cpu=checked(cpu+Number(m,1));server=checked(server+Number(m,2));continue;}
            m=Regex.Match(message,ruCompile,options);if(!m.Success)m=Regex.Match(message,enCompile,options);
            if(m.Success){compilations++;compileCpu=checked(compileCpu+Number(m,1));compileServer=checked(compileServer+Number(m,2));continue;}
            unknown++;
        }
        bool known=tables>0&&executions==1&&compilations<=1&&unknown==0;
        return new(known,reads,lob,wreads,wscans,cpu,server,compileCpu,compileServer,elapsed,unknown);
    }

    private const string ShowplanNs="http://schemas.microsoft.com/sqlserver/2004/07/showplan";
    private static readonly string[] CounterNames=
    ["ActualRows","ActualRowsRead","ActualExecutions","ActualRebinds","ActualRewinds","ActualLogicalReads",
     "ActualPhysicalReads","ActualReadAheads","ActualLobLogicalReads","ActualCPUms","ActualElapsedms"];
    private sealed class PlanNode(int id,int? parent,string physical,string logical)
    {
        internal readonly int Id=id;internal readonly int? Parent=parent;
        internal readonly string Physical=physical,Logical=logical;
        internal int? Primary;internal bool ExplicitInternalWorktable;internal int UnrecognizedCounters;
        internal readonly List<Dictionary<string,long>> Threads=[];
        internal long? Counter(string name)
        {
            if(Threads.Count==0||Threads.Any(t=>!t.ContainsKey(name)))return null;
            return name=="ActualElapsedms"?Threads.Max(t=>t[name]):Threads.Sum(t=>t[name]);
        }
    }
    private sealed record Plan(IReadOnlyList<PlanNode> Nodes,string Status)
    {
        internal bool Available=>Status=="native";
        internal static Plan Unknown(string status)=>new([],status);
        internal bool HasActualCounters=>Available&&Nodes.Any(n=>n.Counter("ActualExecutions") is >0);
    }
    private static string Operator(string? value)
    {
        Need(value is {Length:>0 and <=96}&&Regex.IsMatch(value,@"^[A-Za-z0-9][A-Za-z0-9() /_\-]*$",
            RegexOptions.CultureInvariant),"unexpected operator label");
        return value!;
    }
    private static int NonnegativeInt(string? raw)
    {
        Need(int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out int result)&&result>=0,"unexpected plan node id");
        return result;
    }
    private static XmlReaderSettings XmlSettings()=>new()
    {
        DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,IgnoreComments=true,IgnoreWhitespace=true,
        MaxCharactersInDocument=16L*1024*1024,MaxCharactersFromEntities=0,CloseInput=true
    };
    private static Plan ParsePlan(XmlReader xml,CancellationToken token)
    {
        var nodes=new List<PlanNode>();var stack=new Stack<(int Depth,PlanNode Node)>();
        var ids=new HashSet<int>();int statements=0,roots=0,events=0;bool sawRoot=false;
        while(xml.Read())
        {
            token.ThrowIfCancellationRequested();
            Need(++events<=250_000&&xml.Depth<=256,"bounded plan diagnostic");
            if(xml.NodeType==XmlNodeType.Element)
            {
                if(!sawRoot)
                {
                    Need(xml.LocalName=="ShowPlanXML"&&xml.NamespaceURI==ShowplanNs,"actual SQL Server ShowPlan XML required");
                    sawRoot=true;
                }
                if(xml.NamespaceURI!=ShowplanNs)continue;
                if(xml.LocalName=="StmtSimple")statements++;
                if(xml.LocalName=="RelOp")
                {
                    int id=NonnegativeInt(xml.GetAttribute("NodeId"));
                    Need(ids.Add(id)&&nodes.Count<512&&!xml.IsEmptyElement,"exact bounded one-statement plan");
                    int? parent=stack.Count==0?null:stack.Peek().Node.Id;if(parent is null)roots++;
                    var n=new PlanNode(id,parent,Operator(xml.GetAttribute("PhysicalOp")),Operator(xml.GetAttribute("LogicalOp")));
                    nodes.Add(n);stack.Push((xml.Depth,n));continue;
                }
                if(stack.Count==0)continue;
                var node=stack.Peek().Node;
                if(xml.LocalName=="RunTimeCountersPerThread")
                {
                    Need(node.Threads.Count<128,"bounded worker counters");
                    var counters=new Dictionary<string,long>(StringComparer.Ordinal);
                    foreach(var name in CounterNames)
                    {
                        var raw=xml.GetAttribute(name);
                        if(raw is null)continue;
                        if(long.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out var number)&&number>=0)counters.Add(name,number);
                        else node.UnrecognizedCounters++;
                    }
                    node.Threads.Add(counters);
                }
                else if(xml.LocalName=="Spool"&&xml.GetAttribute("PrimaryNodeId") is {} primary)
                    node.Primary=NonnegativeInt(primary);
                else if(xml.LocalName=="Object")
                {
                    // Only an explicit internal worktable marker can support a strict
                    // attribution. Do not retain any business object/table/index names.
                    string? table=xml.GetAttribute("Table"),db=xml.GetAttribute("Database"),schema=xml.GetAttribute("Schema");
                    if((table is "[Worktable]" or "Worktable") && (db is null or "[tempdb]" or "tempdb") &&
                        (schema is null or "[dbo]" or "dbo"))node.ExplicitInternalWorktable=true;
                }
            }
            else if(xml.NodeType==XmlNodeType.EndElement && xml.NamespaceURI==ShowplanNs && xml.LocalName=="RelOp")
            {
                Need(stack.Count>0&&stack.Peek().Depth==xml.Depth,"plan hierarchy");
                stack.Pop();
            }
        }
        Need(sawRoot&&statements==1&&roots==1&&stack.Count==0&&nodes.Count>0&&
            nodes.All(n=>n.Primary is null||ids.Contains(n.Primary.Value)),"exact one native statement plan");
        return new(nodes,"native");
    }
    private static Plan ReadPlanResult(SqlDataReader reader,CancellationToken token)
    {
        if(reader.FieldCount!=1||!reader.Read()||reader.IsDBNull(0))
        {
            while(reader.Read())token.ThrowIfCancellationRequested();
            return Plan.Unknown("missing_or_unexpected_shape");
        }
        Plan plan;
        try
        {
            string nativeType=reader.GetDataTypeName(0);
            if(string.Equals(nativeType,"xml",StringComparison.OrdinalIgnoreCase))
            {
                using var source=reader.GetXmlReader(0);
                using var xml=XmlReader.Create(source,XmlSettings());plan=ParsePlan(xml,token);
            }
            else if(reader.GetFieldType(0)==typeof(string)&&reader.GetName(0).Contains("XML Showplan",StringComparison.OrdinalIgnoreCase))
            {
                using var source=reader.GetTextReader(0);
                using var xml=XmlReader.Create(source,XmlSettings());plan=ParsePlan(xml,token);
            }
            else plan=Plan.Unknown("unexpected_native_plan_type");
        }
        catch(XmlException){plan=Plan.Unknown("xml_not_attributable");}
        catch(InvalidOperationException){plan=Plan.Unknown("plan_shape_or_counter_not_attributable");}
        catch(ArgumentException){plan=Plan.Unknown("plan_shape_or_counter_not_attributable");}
        catch(OverflowException){plan=Plan.Unknown("plan_counter_overflow");}
        // No raw SQL text, plan, parameter values or raw parse failures leave the process.
        if(reader.Read()){while(reader.Read())token.ThrowIfCancellationRequested();return Plan.Unknown("additional_plan_rows");}
        return plan;
    }
    private static string N(long? value)=>value?.ToString(CultureInfo.InvariantCulture)??"missing";
    private static bool PrintPlan(int doc,string scenario,int packet,Metric plain,Metric measured,Plan plan)
    {
        bool stable=plain.Known&&measured.Known&&plain.WorktableReads==57_126&&plain.WorktableScans==7_349&&
            measured.WorktableReads==plain.WorktableReads&&measured.WorktableScans==plain.WorktableScans;
        var marked=plan.Nodes.Where(n=>n.ExplicitInternalWorktable).ToArray();
        bool attributed=stable&&plan.HasActualCounters&&marked.Length>0&&marked.All(n=>n.Counter("ActualLogicalReads") is >0)&&
            marked.Sum(n=>n.Counter("ActualLogicalReads")!.Value)==measured.WorktableReads;
        string why=attributed?"exact_explicit_internal_worktable_counters":!stable?"worktable_io_changed_or_unavailable":
            !plan.Available?plan.Status:!plan.HasActualCounters?"no_actual_counters":"no_exact_explicit_worktable_counter_proof";
        Console.WriteLine(FormattableString.Invariant($"PALETTE_PLAN_PACKET doc={doc} mask={scenario} packet={packet} plain_worktable_reads={(plain.Known?plain.WorktableReads:-1)} plain_worktable_scans={(plain.Known?plain.WorktableScans:-1)} plan_worktable_reads={(measured.Known?measured.WorktableReads:-1)} plan_worktable_scans={(measured.Known?measured.WorktableScans:-1)} plain_reads={(plain.Known?plain.Reads:-1)} plan_reads={(measured.Known?measured.Reads:-1)} plain_lob={(plain.Known?plain.Lob:-1)} plan_lob={(measured.Known?measured.Lob:-1)} plain_client_ms={plain.Client:F3} plan_client_ms={measured.Client:F3} plan_nodes={plan.Nodes.Count} stable_native_worktable={stable} attribution={(attributed?"proved":"unknown")} reason={why} unknown_statistics={plain.Unknown+measured.Unknown}"));
        foreach(var node in plan.Nodes)
        {
            string values=string.Join(" ",CounterNames.Select(name=>name+"="+N(node.Counter(name))));
            Console.WriteLine($"PALETTE_PLAN_NODE doc={doc} mask={scenario} packet={packet} node={node.Id} parent={node.Parent?.ToString(CultureInfo.InvariantCulture)??"none"} primary={node.Primary?.ToString(CultureInfo.InvariantCulture)??"none"} physical={JsonSerializer.Serialize(node.Physical)} logical={JsonSerializer.Serialize(node.Logical)} threads={node.Threads.Count} unrecognized_counters={node.UnrecognizedCounters} {values}");
        }
        return attributed;
    }
    internal static int Run(string connection,string nonce,int document)
    {
        Require(connection,document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned read-only lease");
        Journal? firstJournal=null;SqlWriteFeedCursor? firstCursor=null;IReadOnlySet<string>? firstKinds=null;
        int result;
        try
        {
        result=SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
        {
            using(var target=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND @@SERVERNAME=@server AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                target.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=Database;
                target.Parameters.Add("@server",SqlDbType.NVarChar,128).Value=Environment.MachineName;
                target.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=GuidPin;
                target.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=Deployment;
                target.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=Epoch;
                Need(target.ExecuteScalar() is true,"exact native restored C target");
            }
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);var before=ReadJournal(conn,tx,token);
            Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==Epoch&&checkpoint.Cursor.Version==before.Tracking&&
                checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind),"restored C complete read-only checkpoint");
            (firstJournal,firstCursor,firstKinds)=(before,checkpoint.Cursor,checkpoint.EnabledKinds);
            var (dto,metadata)=EstimateReader.ReadSqlDocumentAsync(conn,document,token,tx,includeDiscount:true,captureNativeSectionOrders:true,withMetadata:true).GetAwaiter().GetResult();
            var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,document,token,renameAndOrder:true);
            Need(metadata is {Kind:"kp",CompanyId:2,IsStage:false,StageRest:false,Locked:false,BaseContractId:null}&&
                metadata.Id==document&&dto.ContractId==document&&!dto.Locked&&owner.ContractId==document&&owner.ObjectId==metadata.ObjectId,
                "actual displayed unsigned company owner");
            var ids=dto.Rows.Where(r=>!r.IsSystem&&!r.OutOfKp&&r.Id>0).Select(r=>(long)r.Id).Distinct().ToArray();
            int expected=document==13?2698:2323;
            Need(ids.Length==expected&&dto.NativePositionOrders?.Count==expected&&ids.All(id=>id<=int.MaxValue&&dto.NativePositionOrders.ContainsKey((int)id)),
                "actual full native displayed target selector");
            var proof=OwnerProof.Capture(conn,tx,checkpoint.Cursor,owner,ids,token);
            using(var marker=new FileStream(Marker(document),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(marker,new{mode="read-only-worktable-plan",document,guid=GuidPin,epoch=Epoch,priorJournal=60,tracking=before.Tracking,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            Console.WriteLine($"PALETTE_PLAN_OWNER doc={document} company=2 targets={ids.Length} same_snapshot=True journal=60 ct=60 current_query_unchanged=True");
            var all=ids.ToHashSet();var mixed=ids.Where((_,i)=>i%3!=0).ToHashSet();
            // The previous two native read-only comparisons fixed these budget
            // values and exact target counts. Do not silently adopt new data.
            long allBudget=document==13?551616:439350,mixedBudget=document==13?543726:434490;
            int proved=0,unknown=0,planRows=0;
            using(var enable=new SqlCommand("SET STATISTICS IO ON; SET STATISTICS TIME ON;",conn,tx))enable.ExecuteNonQuery();
            try
            {
                Compare("all",all,allBudget);
                Compare("mixed",mixed,mixedBudget);
            }
            finally
            {
                // Both options are per-connection only. No raw plan or
                // parameter values are saved; neither SQL query is rewritten.
                using var disable=new SqlCommand("SET STATISTICS XML OFF; SET STATISTICS IO OFF; SET STATISTICS TIME OFF;",conn,tx);
                disable.ExecuteNonQuery();
            }
            var after=ReadJournal(conn,tx,token);var afterCheckpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            Need(after==before&&afterCheckpoint.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor)&&!afterCheckpoint.HistoryLost&&
                afterCheckpoint.EnabledKinds.SetEquals(checkpoint.EnabledKinds),"read-only journal/CT/epoch changed");
            Need(proved+unknown==6&&planRows==2*expected,"complete native plan diagnostic packet count");
            Console.WriteLine($"PALETTE_PLAN_RESULT doc={document} rows_validated={planRows} raw_cells={planRows*PaletteFields} packets=6 attribution_proved={proved} attribution_unknown={unknown} no_product_query_change=True");
            return 0;

            void Compare(string scenario,IReadOnlySet<long> masks,long expectedBudget)
            {
                Need(masks.Count==(scenario=="all"?expected:expected-((expected+2)/3)),"exact previous mask order");
                var baseline=Side(scenario,masks,false);
                // Only native logical/actual operator evidence, not timings,
                // is used to attribute Worktable. Plan instrumentation can
                // perturb elapsed time and is never a speed test.
                var measured=Side(scenario,masks,true);
                Need(baseline.Image.Columns.SequenceEqual(measured.Image.Columns)&&baseline.Image.Rows.Count==expected&&
                    measured.Image.Rows.Count==expected&&baseline.Image.Rows.Zip(measured.Image.Rows,SameRow).All(equal=>equal)&&
                    baseline.Image.BudgetBytes==expectedBudget&&measured.Image.BudgetBytes==expectedBudget&&
                    baseline.Image.Packets==3&&measured.Image.Packets==3&&baseline.Metrics.Count==3&&measured.Metrics.Count==3&&
                    measured.Plans.Count==3,"typed native rows/order/masks/NULL/decoder/budget parity");
                for(int i=0;i<3;i++)
                {
                    if(PrintPlan(document,scenario,i+1,baseline.Metrics[i],measured.Metrics[i],measured.Plans[i]))proved++;else unknown++;
                }
                planRows+=expected;
                Console.WriteLine($"PALETTE_PLAN_CASE doc={document} mask={scenario} rows={expected} native_packets=3 exact_read_parity=True budget={expectedBudget}");
            }

            (Image Image,List<Metric> Metrics,List<Plan> Plans) Side(string scenario,IReadOnlySet<long> missing,bool wantPlan)
            {
                var rows=new List<Row>(ids.Length);var metrics=new List<Metric>();var plans=new List<Plan>();
                var budget=new SqlFeedProjectionBudget();Column[]? shape=null;int offset=0,packets=0;
                if(wantPlan)
                {
                    using var on=new SqlCommand("SET STATISTICS XML ON;",conn,tx);on.ExecuteNonQuery();
                }
                try
                {
                    foreach(var chunk in ids.Chunk(Packet))
                    {
                        token.ThrowIfCancellationRequested();SqlWriteClientAdmission.RequireScopedPilot(conn);
                        Need(SqlPlainPositionRead.EstimatePaletteUsesJson(Packet,chunk.Length),"exact current production JSON packet");
                        var targets=chunk.Select(id=>((long)document,id)).ToArray();var masks=chunk.Select(id=>missing.Contains(id)?1:0).ToArray();
                        using var command=new SqlCommand(proof.Sql(conn,tx,checkpoint.Cursor,owner,targets),conn,tx){CommandTimeout=30};
                        SqlPlainPositionRead.BindEstimatePaletteJson(command,targets,masks);
                        var messages=new List<string>();
                        void Message(object sender,SqlInfoMessageEventArgs args){foreach(SqlError e in args.Errors)messages.Add(e.Message);}
                        conn.InfoMessage+=Message;
                        var watch=Stopwatch.StartNew();int previous=-1,returned=0;
                        try
                        {
                            using var cancellation=SqlReadCancellation.Register(command,token);
                            using(var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token))
                            {
                                Need(reader.FieldCount==PaletteFields,"native paired field shape changed");
                                var columns=Enumerable.Range(0,PaletteFields).Select(i=>new Column(reader.GetName(i),reader.GetDataTypeName(i),reader.GetFieldType(i))).ToArray();
                                if(shape is null)shape=columns;else Need(shape.SequenceEqual(columns),"packet field types");
                                while(reader.Read())
                                {
                                    token.ThrowIfCancellationRequested();
                                    int local=reader.GetInt32(OrdinalColumn);Need(local>previous&&local<chunk.Length,"native ordered ordinal");
                                    previous=local;long id=chunk[local];int ordinal=offset+local;bool wantNote=masks[local]==1;
                                    Need(reader.GetGuid(0)==Epoch&&(wantNote||reader.IsDBNull(NoteColumn)),"native epoch/mask");
                                    string raw=SqlWriteFingerprint.ComputeEvidence(writer=>
                                    {
                                        writer.Write(id);writer.Write(ordinal);writer.Write(wantNote);
                                        for(int i=0;i<PaletteFields;i++)SqlNativeValueWitness.WriteEvidence(writer,reader,i,token);
                                    });
                                    var pair=SqlPlainPositionRead.DecodeEstimatePaletteRow(reader,document,id,budget,wantNote);
                                    Need(pair.Color.ProtocolEpoch==Epoch&&pair.Color.PositionId==id&&pair.Color.Field=="cost_color"&&pair.Color.NoteOwner==owner&&
                                        (wantNote?pair.Note is {Field:"note"}&&pair.Note.PositionId==id&&pair.Note.NoteOwner==owner:pair.Note is null),"canonical decoded pair");
                                    rows.Add(new(ordinal,id,raw,pair.Color,pair.Note));returned++;
                                }
                                Need(returned==chunk.Length,"every exact requested native row must be returned");
                                if(wantPlan)
                                {
                                    bool hasPlan=reader.NextResult();
                                    Plan plan=hasPlan?ReadPlanResult(reader,token):Plan.Unknown("native_plan_result_absent");
                                    if(hasPlan&&reader.NextResult())
                                    {
                                        do{while(reader.Read())token.ThrowIfCancellationRequested();}while(reader.NextResult());
                                        plan=Plan.Unknown("extra_native_plan_results");
                                    }
                                    plans.Add(plan);
                                }
                                else Need(!reader.NextResult(),"unexpected native result");
                            }
                        }
                        catch(SqlException ex) when(wantPlan)
                        {throw new InvalidOperationException("PALETTE_WORKTABLE_PLAN native plan query unavailable, SQL error "+ex.Number.ToString(CultureInfo.InvariantCulture));}
                        finally{conn.InfoMessage-=Message;}
                        metrics.Add(NativeStatistics(messages,watch.Elapsed.TotalMilliseconds));offset+=chunk.Length;packets++;
                    }
                }
                finally
                {
                    if(wantPlan){using var off=new SqlCommand("SET STATISTICS XML OFF;",conn,tx);off.ExecuteNonQuery();}
                }
                return (new(shape??throw new InvalidDataException("missing native shape"),rows,budget.Bytes,packets),metrics,plans);
            }
        },default).GetAwaiter().GetResult();
        }
        finally
        {
            // Independent real Snapshot terminal proof even if the plan shape
            // was unavailable. Never replay a consumed read-only harness.
            if(firstJournal is not null&&firstCursor is not null&&firstKinds is not null)
            {
                var terminal=SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
                {
                    var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
                    var journal=ReadJournal(conn,tx,token);
                    return (Journal:journal,Cursor:cp.Cursor,Kinds:cp.EnabledKinds,cp.HistoryLost);
                },default).GetAwaiter().GetResult();
                Need(!terminal.HistoryLost&&terminal.Journal==firstJournal&&terminal.Cursor.IsSameCompletedCheckpoint(firstCursor)&&
                    terminal.Kinds.SetEquals(firstKinds),"independent postflight journal/CT/epoch changed");
                Need(Hash(File.ReadAllBytes(PriorMarker))==PriorMarkerSha256,"prior consumed write marker changed");
                RequirePriorReads();
                Console.WriteLine($"PALETTE_PLAN_POSTFLIGHT doc={document} journal=60 ct=60 unchanged=True independent_snapshot=True prior_markers_unchanged=True");
            }
        }
        Console.WriteLine($"PASS PALETTE_WORKTABLE_PLAN doc={document} native_rows={2*(document==13?2698:2323)} exact_current_query=True no_raw_plan_or_parameters_saved=True");
        return result;
    }
}
