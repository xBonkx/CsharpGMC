using System.Data;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only transport differential, never an editor or new admission route.
// Compare the exact existing paired scalar SELECT and decoder against the
// same SELECT with only a typed, bounded test JSON request source.
internal static class RuntimeEstimatePaletteProjectionChecks
{
    internal const string Flag="GMC_INPUT_ESTIMATE_PALETTE_DIFFERENTIAL";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A",Deployment="f760f0006bf9444e812ea1c1b722ccd9";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const int CandidateLimit=1024,PaletteFields=29,OrdinalColumn=10,NoteColumn=28;
    private const string OldSource="(VALUES {{targets}}) requested(contract_id,position_id,ordinal,mask)";
    private const string CandidateSource="(SELECT @contract AS contract_id,palette.position_id,palette.ordinal,palette.mask FROM OPENJSON(@palette) WITH (position_id bigint 'strict $.position_id',ordinal int 'strict $.ordinal',mask int 'strict $.mask') AS palette) requested";
    private static string AttemptPath(int document)=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalqa-palette-differential-a",$"doc{document}.consumed");
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("PALETTE_NATIVE_DIFFERENTIAL: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&guid==DatabaseGuid&&
            deployment==Deployment&&epoch==Epoch&&document is 13 or 27&&!File.Exists(AttemptPath(document)),"exact untouched authorized read-only fixture; one diagnostic per document");
    }
    private sealed record Column(string Name,string NativeType,Type ProviderType);
    private sealed record Row(int Ordinal,long Id,string Raw,SqlNoteWriteBaseline Color,SqlNoteWriteBaseline? Note);
    private sealed record Image(Column[] Columns,List<Row> Rows,long BudgetBytes,int Packets);
    private static long Journal(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);
        return (long)cmd.ExecuteScalar()!;
    }
    private static bool SameField(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>
        SqlPlainPositionRead.SameIdentity(a,b)&&a.OriginalNote.Equals(b.OriginalNote)&&a.ContractName==b.ContractName&&a.SystemName==b.SystemName;
    private static bool SameRow(Row a,Row b)=>a.Ordinal==b.Ordinal&&a.Id==b.Id&&a.Raw==b.Raw&&SameField(a.Color,b.Color)&&
        (a.Note is null?b.Note is null:b.Note is not null&&SameField(a.Note,b.Note));

    internal static int Run(string connection,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(connection).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"canonical owned lease required");
        int expected=document==13?2698:2323;
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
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
                target.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=DatabaseGuid;
                target.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=Deployment;
                target.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=Epoch;
                Need(target.ExecuteScalar() is true,"native fixture identity mismatch");
            }
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==Epoch&&checkpoint.Cursor.Version==0&&
                checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)&&Journal(conn,tx)==0,"fresh complete native cursor required");
            var (dto,metadata)=EstimateReader.ReadSqlDocumentAsync(conn,document,token,tx,includeDiscount:true,captureNativeSectionOrders:true,withMetadata:true).GetAwaiter().GetResult();
            Need(metadata is {Kind:"kp",CompanyId:2,IsStage:false,StageRest:false,Locked:false,BaseContractId:null}&&metadata.Id==document&&
                dto.ContractId==document&&!dto.Locked,"exact actual unsigned company owner required");
            // Exactly the live full-document color selector. No fabricated
            // business rows, name matching or guessed native IDs.
            var ids=dto.Rows.Where(r=>!r.IsSystem&&!r.OutOfKp&&r.Id>0).Select(r=>(long)r.Id).Distinct().ToArray();
            Need(ids.Length==expected&&dto.NativePositionOrders?.Count==expected&&ids.All(id=>id<=int.MaxValue&&dto.NativePositionOrders.ContainsKey((int)id)),
                "displayed exact native palette membership differs");
            long foreign;
            using(var other=new SqlCommand("SELECT TOP (1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@other ORDER BY p.id;",conn,tx))
            {
                other.Parameters.Add("@other",SqlDbType.BigInt).Value=document==13?27:13;
                foreign=Convert.ToInt64(other.ExecuteScalar());
            }
            Need(foreign>0&&!ids.Contains(foreign),"exact foreign physical negative control missing");
            var path=AttemptPath(document);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using(var marker=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
            {
                marker.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} read-only doc={document} checkpoint=0 rows={expected}"));marker.Flush(true);
            }
            Console.WriteLine($"PALETTE_NATIVE_OWNER doc={document} requested={ids.Length} snapshot=True journal=0");
            var all=ids.ToHashSet();var mixed=ids.Where((_,index)=>index%3!=0).ToHashSet();
            Need(mixed.Count>0&&mixed.Count<all.Count,"mixed masks required");
            Compare("all",ids,all,expected,candidateFirst:document==27);
            Compare("mixed",ids,mixed,expected,candidateFirst:document==13);
            Compare("foreign",[ids[0],foreign,ids[^1]],new HashSet<long>{ids[0],foreign},2,candidateFirst:false);
            var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            Need(after.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor)&&!after.HistoryLost&&after.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal(conn,tx)==0,
                "exact native checkpoint changed during read-only comparison");
            Console.WriteLine($"PASS PALETTE_NATIVE_DIFFERENTIAL doc={document} all_and_mixed_rows={expected*2} foreign_returned=2 raw_columns={PaletteFields} cursor_unchanged=True journal=0 no_live_activation=True");
            return 0;

            void Compare(string scenario,long[] selection,IReadOnlySet<long> missing,int expectedReturned,bool candidateFirst)
            {
                Need(selection.Length>0&&selection.Distinct().Count()==selection.Length&&missing.All(selection.Contains),"exact bounded mask set required");
                Image baseline,candidate;
                if(candidateFirst){candidate=ReadSide(scenario,selection,missing,true);baseline=ReadSide(scenario,selection,missing,false);}
                else{baseline=ReadSide(scenario,selection,missing,false);candidate=ReadSide(scenario,selection,missing,true);}
                Need(baseline.Columns.SequenceEqual(candidate.Columns)&&baseline.Rows.Count==expectedReturned&&candidate.Rows.Count==expectedReturned&&
                    baseline.Rows.Zip(candidate.Rows,SameRow).All(equal=>equal)&&baseline.BudgetBytes==candidate.BudgetBytes,"raw native row/column, mask, decoder or budget parity failed");
                Need(baseline.Packets==(selection.Length+SqlNoteWriteBaseline.MaxRefreshPositions-1)/SqlNoteWriteBaseline.MaxRefreshPositions&&
                    candidate.Packets==(selection.Length+CandidateLimit-1)/CandidateLimit,"exact packet validation failed");
                if(scenario=="foreign")Need(baseline.Rows.Select(r=>r.Id).SequenceEqual(new[]{ids[0],ids[^1]}),"foreign row leaked");
                Console.WriteLine($"PALETTE_NATIVE_CASE doc={document} scenario={scenario} old_packets={baseline.Packets} new_packets={candidate.Packets} rows={candidate.Rows.Count} raw_cells={candidate.Rows.Count*PaletteFields} requested_notes={candidate.Rows.Count(x=>x.Note is not null)} budget_bytes={candidate.BudgetBytes} same_order=True same_raw=True same_decoded=True same_budget=True");
            }

            Image ReadSide(string scenario,long[] selection,IReadOnlySet<long> missing,bool candidate)
            {
                var rows=new List<Row>(selection.Length);var budget=new SqlFeedProjectionBudget();Column[]? shape=null;
                int limit=candidate?CandidateLimit:SqlNoteWriteBaseline.MaxRefreshPositions,offset=0,packets=0;
                string side=candidate?"json1024":"values256";
                foreach(var chunk in selection.Chunk(limit))
                {
                    token.ThrowIfCancellationRequested();
                    Need(chunk.Length is >0 and <=CandidateLimit&&ReferenceEquals(tx.Connection,conn)&&tx.IsolationLevel==IsolationLevel.Snapshot,"exact bounded native Snapshot required");
                    var targets=chunk.Select(id=>((long)document,id)).ToArray();var masks=chunk.Select(id=>missing.Contains(id)?1:0).ToArray();
                    using var command=new SqlCommand{Connection=conn,Transaction=tx,CommandTimeout=30};
                    if(candidate)
                    {
                        command.CommandText=SqlPlainPositionRead.EstimatePaletteSql(CandidateSource);
                        command.Parameters.Add("@contract",SqlDbType.BigInt).Value=document;
                        command.Parameters.Add("@palette",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(chunk.Select((id,i)=>new{position_id=id,ordinal=i,mask=masks[i]}));
                    }
                    else command.CommandText=SqlPlainPositionRead.EstimatePaletteSql(OldSource)
                        .Replace("{{targets}}",SqlPlainPositionRead.BindTargets(command,targets,masks),StringComparison.Ordinal);
                    // Timestamps delimit actual RPC/grant observation; no raw
                    // parameter values, notes or colors leave the process.
                    Console.WriteLine($"PALETTE_NATIVE_QUERY_BEGIN doc={document} scenario={scenario} side={side} packet={packets} targets={chunk.Length} utc={DateTime.UtcNow:O}");
                    var watch=Stopwatch.StartNew();int previous=-1,returned=0;
                    using(var cancellation=SqlReadCancellation.Register(command,token))
                    using(var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token))
                    {
                        Need(reader.FieldCount==PaletteFields,"native paired field shape changed");
                        var columns=Enumerable.Range(0,PaletteFields).Select(i=>new Column(reader.GetName(i),reader.GetDataTypeName(i),reader.GetFieldType(i))).ToArray();
                        if(shape is null)shape=columns;else Need(shape.SequenceEqual(columns),"packet native field types changed");
                        while(reader.Read())
                        {
                            token.ThrowIfCancellationRequested();
                            var local=reader.GetInt32(OrdinalColumn);Need(local>previous&&local<chunk.Length,"ambiguous native requested ordinal");
                            previous=local;long id=chunk[local];int ordinal=offset+local;bool wantNote=masks[local]==1;
                            Need(reader.GetGuid(0)==Epoch&&(wantNote||reader.IsDBNull(NoteColumn)),"paired native epoch/mask differs");
                            string raw=SqlWriteFingerprint.ComputeEvidence(writer=>
                            {
                                writer.Write(id);writer.Write(ordinal);writer.Write(wantNote);
                                for(int i=0;i<PaletteFields;i++)
                                {
                                    // Local packet ordinals differ between 256
                                    // and 1024; require the exact global ordinal.
                                    if(i==OrdinalColumn)writer.Write(ordinal);
                                    else SqlNativeValueWitness.WriteEvidence(writer,reader,i,token);
                                }
                            });
                            var pair=SqlPlainPositionRead.DecodeEstimatePaletteRow(reader,document,id,budget,wantNote);
                            Need(pair.Color.ProtocolEpoch==Epoch&&pair.Color.PositionId==id&&pair.Color.Field=="cost_color"&&
                                pair.Color.NoteOwner?.CompanyId==2&&pair.Color.NoteOwner.ContractId==document&&
                                (wantNote?pair.Note is {Field:"note"}&&pair.Note.PositionId==id:pair.Note is null),"canonical decoded pair/mask differs");
                            rows.Add(new(ordinal,id,raw,pair.Color,pair.Note));returned++;
                        }
                        Need(!reader.NextResult(),"extra native palette result");
                    }
                    Console.WriteLine($"PALETTE_NATIVE_QUERY_END doc={document} scenario={scenario} side={side} packet={packets} rows={returned} elapsed_ms={watch.Elapsed.TotalMilliseconds:F3} utc={DateTime.UtcNow:O}");
                    offset+=chunk.Length;packets++;
                }
                return new(shape??throw new InvalidOperationException("Missing palette result shape"),rows,budget.Bytes,packets);
            }
        },default).GetAwaiter().GetResult();
    }
}
