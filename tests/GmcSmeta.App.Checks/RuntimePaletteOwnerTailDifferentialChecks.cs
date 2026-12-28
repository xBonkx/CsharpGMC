using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Pure differential on the already fully restored LinkedQty30 C (J60).
// Never invokes WPF or a writer. Candidate is test-only: XML/typed JSON,
// position eligibility, owner shape, columns, mask, decoder and budget
// are unchanged; ONLY the identical already proved owner-only tail is omitted.
internal static class RuntimePaletteOwnerTailDifferentialChecks
{
    internal const string Flag="GMC_INPUT_PALETTE_OWNER_TAIL_DIFFERENTIAL";
    internal const string ManifestFlag="GMC_INPUT_PALETTE_OWNER_TAIL_MANIFEST";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_TxMeasure_20261229LinkedQty30C",Deployment="3de243d88da6482582f56fc6ef4ce775";
    private static readonly Guid GuidPin=new("716e0606-0bd5-4e77-be84-1bc10392533d"),
        Epoch=new("bd85cd03-780b-4627-89b5-6f39e73d26df"),PriorSession=new("20770e25-e32c-439c-b0a7-716960d34182");
    private const string PriorMarkerSha256="D34E4F255C27AC0004F040C0DF3262BA3970EEB800B246283CE6F33B2F546A69";
    private const int PaletteFields=29,OrdinalColumn=10,NoteColumn=28,Packet=SqlPlainPositionRead.EstimatePaletteLargePacket;
    private static string DirectoryPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
    private static string PriorMarker=>Path.Combine(DirectoryPath,GuidPin.ToString("N")+".linkedqty30.consumed");
    private static string Marker(int doc)=>Path.Combine(DirectoryPath,GuidPin.ToString("N")+$".palette-tail-doc{doc}.readonly.consumed");
    private static void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("PALETTE_OWNER_TAIL "+cause);}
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
        var path=Path.GetFullPath(Env(ManifestFlag));var expected=Path.Combine(DirectoryPath,"linkedQty30C-palette-tail-readonly-manifest.json");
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
        Need(M("Mode")=="palette-owner-tail-readonly"&&M("Database")==Database&&M("DataSource")=="localhost"&&
            Guid.Parse(M("DatabaseGuid"))==GuidPin&&Guid.Parse(M("Epoch"))==Epoch&&M("Deployment")==Deployment&&
            Guid.Parse(M("PriorWriteSession"))==PriorSession&&m.GetProperty("PriorJournal").GetInt32()==60&&
            m.GetProperty("Documents").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual([13,27])&&
            M("PriorWriteMarkerSha256")==PriorMarkerSha256&&Hash(priorBytes)==PriorMarkerSha256&&Guid.Parse(p.GetProperty("guid").GetString()!)==GuidPin&&
            Guid.Parse(p.GetProperty("epoch").GetString()!)==Epoch&&p.GetProperty("deployment").GetString()==Deployment&&
            Guid.Parse(p.GetProperty("session").GetString()!)==PriorSession&&p.GetProperty("mode").GetString()=="linked-rest-qty30-held"&&
            p.GetProperty("document").GetInt32()==13&&p.GetProperty("ids").GetArrayLength()==30,
            "prior consumed write marker is exact and unchanged");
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
            IReadOnlyList<(long ContractId,long PositionId)> targets,bool omit)
        {
            Need(CanRead(c,t,f,actual,targets),"candidate query refused without exact owner-tail proof");
            var baseline=SqlPlainPositionRead.EstimatePaletteSql(SqlPlainPositionRead.EstimatePaletteJsonSource);
            if(!omit)return baseline;
            // Keep the private production tail authoritative and compare its
            // exact bytes. This is diagnostic only; no source/SQL template edit.
            var tField=typeof(SqlSectionOrderOriginal).GetField("OwnedIdentityTail",BindingFlags.Static|BindingFlags.NonPublic);
            var tail=tField?.GetRawConstantValue() as string;
            Need(tail is {Length:>0}&&SqlSectionOrderOriginal.OwnedIdentityFrom.Contains(tail,StringComparison.Ordinal)&&
                SqlSectionOrderOriginal.RenameOrderIdentitySql.Contains(tail,StringComparison.Ordinal),"exact shared owner tail drift");
            int start=baseline.IndexOf(tail!,StringComparison.Ordinal);
            Need(start>=0&&start==baseline.LastIndexOf(tail!,StringComparison.Ordinal),"exactly one identical owner-only tail required");
            return baseline.Remove(start,tail!.Length);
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
        Need(count==60&&applied==60&&unique==60&&clients==1&&!reader.Read()&&reader.NextResult(),"exact original 60 applied own receipts required");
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
    private sealed record Metric(long Reads,long LobReads,long Cpu,long Server,double Client,int IoMessages,int TimeMessages);
    private sealed record Image(Column[] Columns,List<Row> Rows,long BudgetBytes,List<Metric> Metrics);
    private static bool SameField(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>
        SqlPlainPositionRead.SameIdentity(a,b)&&a.OriginalNote.Equals(b.OriginalNote)&&a.ContractName==b.ContractName&&a.SystemName==b.SystemName;
    private static bool SameRow(Row a,Row b)=>a.Ordinal==b.Ordinal&&a.Id==b.Id&&a.Raw==b.Raw&&SameField(a.Color,b.Color)&&
        (a.Note is null?b.Note is null:b.Note is not null&&SameField(a.Note,b.Note));

    private static Metric SqlMetric(List<string> messages,double elapsed)
    {
        string native=string.Join("\n",messages);
        var io=Regex.Matches(native,@"(?<!lob )\blogical reads\s+(\d+)",RegexOptions.IgnoreCase);
        var lob=Regex.Matches(native,@"\blob logical reads\s+(\d+)",RegexOptions.IgnoreCase);
        var time=Regex.Matches(native,@"SQL Server Execution Times:\s*CPU time\s*=\s*(\d+)\s*ms,\s*elapsed time\s*=\s*(\d+)\s*ms",
            RegexOptions.IgnoreCase);
        long Sum(MatchCollection m,int group)=>m.Cast<Match>().Sum(x=>long.Parse(x.Groups[group].Value,CultureInfo.InvariantCulture));
        // Never invent SQL measurements when the provider/language didn't
        // supply recognizable STATISTICS messages. Client wall time remains.
        return new(io.Count>0?Sum(io,1):-1,io.Count>0?Sum(lob,1):-1,time.Count>0?Sum(time,1):-1,time.Count>0?Sum(time,2):-1,
            elapsed,io.Count,time.Count);
    }

    internal static int Run(string connection,string nonce,int document)
    {
        Require(connection,document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned read-only lease");
        var initial = SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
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
            var one=new[]{((long)document,ids[0])};var otherDoc=document==13?27:13;
            var otherOwner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,otherDoc,token,renameAndOrder:true);
            long foreign,missing;
            using(var q=new SqlCommand("""
                SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@other ORDER BY p.id;
                SELECT MAX(CONVERT(bigint,id))+1 FROM dbo.positions;
                """,conn,tx))
            {
                q.Parameters.Add("@other",SqlDbType.BigInt).Value=otherDoc;
                using var reader=q.ExecuteReader();
                Need(reader.Read(),"actual foreign target");foreign=Convert.ToInt64(reader.GetValue(0),CultureInfo.InvariantCulture);
                Need(!reader.Read()&&reader.NextResult()&&reader.Read(),"actual missing control");
                missing=reader.GetInt64(0);Need(!reader.Read()&&!reader.NextResult()&&!ids.Contains(foreign)&&!ids.Contains(missing),"distinct target controls");
            }
            var oldCursor=new SqlWriteFeedCursor(Epoch,Math.Max(checkpoint.Cursor.TrackingStartVersion,checkpoint.Cursor.Version-1),
                checkpoint.Cursor.TrackingStartVersion,checkpoint.Cursor.JournalTableObjectId);
            Need(checkpoint.Cursor.Version>checkpoint.Cursor.TrackingStartVersion&&oldCursor.Version<checkpoint.Cursor.Version&&
                proof.CanRead(conn,tx,checkpoint.Cursor,owner,one),"actual stale cursor and positive owner");
            void NoGrant(SqlConnection c,SqlTransaction t,SqlWriteFeedCursor floor,SqlSectionIdentity o,
                IReadOnlyList<(long,long)> targets)
            {
                Need(!proof.CanRead(c,t,floor,o,targets),"negative control granted native read");
                try{_=proof.Sql(c,t,floor,o,targets,true);}
                catch(InvalidOperationException ex) when(ex.Message=="PALETTE_OWNER_TAIL candidate query refused without exact owner-tail proof"){return;}
                throw new InvalidOperationException("PALETTE_OWNER_TAIL negative control generated candidate SQL");
            }
            NoGrant(conn,tx,checkpoint.Cursor,otherOwner,one);
            NoGrant(conn,tx,checkpoint.Cursor,owner,new[]{((long)otherDoc,foreign)});
            NoGrant(conn,tx,checkpoint.Cursor,owner,new[]{((long)document,foreign)});
            NoGrant(conn,tx,checkpoint.Cursor,owner,new[]{((long)document,missing)});
            NoGrant(conn,tx,oldCursor,owner,one);
            NoGrant(conn,tx,checkpoint.Cursor,owner,new[]{one[0],one[0]});
            using(var otherConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var otherTx=otherConn.BeginTransaction(IsolationLevel.Snapshot))
            {NoGrant(otherConn,otherTx,checkpoint.Cursor,owner,one);otherTx.Rollback();}
            using(var marker=new FileStream(Marker(document),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(marker,new{mode="read-only-owner-tail",document,guid=GuidPin,epoch=Epoch,priorJournal=60,tracking=before.Tracking,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            var baseSql=proof.Sql(conn,tx,checkpoint.Cursor,owner,one,false);var cutSql=proof.Sql(conn,tx,checkpoint.Cursor,owner,one,true);
            Console.WriteLine($"PALETTE_TAIL_OWNER doc={document} company=2 targets={ids.Length} baseline_chars={baseSql.Length} candidate_chars={cutSql.Length} journal=60 ct={before.Tracking} same_snapshot=True negative_proofs=7 candidate_query_not_granted=True actual_other_snapshot_refused=True");
            using(var enable=new SqlCommand("SET STATISTICS IO ON; SET STATISTICS TIME ON;",conn,tx))enable.ExecuteNonQuery();
            try
            {
                var all=ids.ToHashSet();var mixed=ids.Where((_,i)=>i%3!=0).ToHashSet();
                Compare("all",all,candidateFirst:document==27);
                Compare("mixed",mixed,candidateFirst:document==13);
            }
            finally{using var disable=new SqlCommand("SET STATISTICS IO OFF; SET STATISTICS TIME OFF;",conn,tx);disable.ExecuteNonQuery();}
            var after=ReadJournal(conn,tx,token);var afterCheckpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            Need(after==before&&afterCheckpoint.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor)&&!afterCheckpoint.HistoryLost&&
                afterCheckpoint.EnabledKinds.SetEquals(checkpoint.EnabledKinds),"read-only journal/CT/epoch changed");
            // The postflight below uses a new real Snapshot, not only the
            // original transaction view; it must see the exact same journal.
            return (Journal:before,Cursor:checkpoint.Cursor,Kinds:checkpoint.EnabledKinds);

            void Compare(string scenario,IReadOnlySet<long> masks,bool candidateFirst)
            {
                Image baseline,candidate;
                if(candidateFirst){candidate=Side(scenario,masks,true);baseline=Side(scenario,masks,false);}
                else{baseline=Side(scenario,masks,false);candidate=Side(scenario,masks,true);}
                Need(baseline.Columns.SequenceEqual(candidate.Columns)&&baseline.Rows.Count==expected&&candidate.Rows.Count==expected&&
                    baseline.Rows.Zip(candidate.Rows,SameRow).All(equal=>equal)&&baseline.BudgetBytes==candidate.BudgetBytes&&
                    baseline.Metrics.Count==3&&candidate.Metrics.Count==3,"typed native rows/order/masks/NULL/decoder/budget parity");
                bool metrics=baseline.Metrics.Concat(candidate.Metrics).All(m=>m.Reads>=0&&m.Cpu>=0&&m.Server>=0);
                Console.WriteLine(FormattableString.Invariant($"PALETTE_TAIL_CASE doc={document} scenario={scenario} rows={expected} raw_cells={expected*PaletteFields} requested_notes={masks.Count} budget={candidate.BudgetBytes} raw_parity=True native_metrics={metrics} reads_old={baseline.Metrics.Sum(m=>m.Reads)} reads_new={candidate.Metrics.Sum(m=>m.Reads)} lob_old={baseline.Metrics.Sum(m=>m.LobReads)} lob_new={candidate.Metrics.Sum(m=>m.LobReads)} cpu_old={baseline.Metrics.Sum(m=>m.Cpu)} cpu_new={candidate.Metrics.Sum(m=>m.Cpu)} server_ms_old={baseline.Metrics.Sum(m=>m.Server)} server_ms_new={candidate.Metrics.Sum(m=>m.Server)} client_ms_old={baseline.Metrics.Sum(m=>m.Client):F2} client_ms_new={candidate.Metrics.Sum(m=>m.Client):F2}"));
            }

            Image Side(string scenario,IReadOnlySet<long> missing,bool omit)
            {
                var rows=new List<Row>(ids.Length);var metrics=new List<Metric>();var budget=new SqlFeedProjectionBudget();Column[]? shape=null;
                int offset=0;
                foreach(var chunk in ids.Chunk(Packet))
                {
                    token.ThrowIfCancellationRequested();
                    SqlWriteClientAdmission.RequireScopedPilot(conn);
                    Need(SqlPlainPositionRead.EstimatePaletteUsesJson(Packet,chunk.Length),"exact current production JSON packet");
                    var targets=chunk.Select(id=>((long)document,id)).ToArray();var masks=chunk.Select(id=>missing.Contains(id)?1:0).ToArray();
                    using var command=new SqlCommand(proof.Sql(conn,tx,checkpoint.Cursor,owner,targets,omit),conn,tx){CommandTimeout=30};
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
                            Need(!reader.NextResult(),"extra native result");
                        }
                    }
                    finally{conn.InfoMessage-=Message;}
                    var metric=SqlMetric(messages,watch.Elapsed.TotalMilliseconds);metrics.Add(metric);
                    Console.WriteLine(FormattableString.Invariant($"PALETTE_TAIL_PACKET doc={document} scenario={scenario} side={(omit?"same_owner_tail_omitted":"current_json1024")} rows={returned} reads={metric.Reads} lob_reads={metric.LobReads} cpu_ms={metric.Cpu} server_ms={metric.Server} client_ms={metric.Client:F3} io_messages={metric.IoMessages} time_messages={metric.TimeMessages}"));
                    if(metric.Reads<0||metric.Cpu<0||metric.Server<0)Console.WriteLine("PALETTE_TAIL_NATIVE_STATISTICS_UNPARSED "+JsonSerializer.Serialize(messages));
                    offset+=chunk.Length;
                }
                return new(shape??throw new InvalidDataException("missing native shape"),rows,budget.Bytes,metrics);
            }
        },default).GetAwaiter().GetResult();
        var terminal=SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
        {
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            var journal=ReadJournal(conn,tx,token);
            return (Journal:journal,Cursor:cp.Cursor,Kinds:cp.EnabledKinds,cp.HistoryLost);
        },default).GetAwaiter().GetResult();
        Need(!terminal.HistoryLost&&terminal.Journal==initial.Journal&&terminal.Cursor.IsSameCompletedCheckpoint(initial.Cursor)&&
            terminal.Kinds.SetEquals(initial.Kinds),"independent postflight journal/CT/epoch changed");
        Need(Hash(File.ReadAllBytes(PriorMarker))==PriorMarkerSha256,"prior consumed write marker changed");
        Console.WriteLine($"PASS PALETTE_TAIL_DIFFERENTIAL doc={document} raw_columns={PaletteFields} all_and_mixed_rows={2*(document==13?2698:2323)} journal_before_after=60 ct_unchanged=True independent_postflight=True no_write_or_product_activation=True");
        return 0;
    }
}
