using System.IO;
using System.Data;
using System.Diagnostics;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Explicit test only. Compare the captured pre-optimization SQL, optimized
// whole-owner SQL, and the real bounded keyed projection in ONE Snapshot.
// Never seed, mutate, or output a native business value.
internal static class RuntimeEstimateOpeningProjectionEquivalenceChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_PosPairPendingLarge_20261225";
    private static readonly Guid DatabaseGuid=Guid.Parse("e28a415f-ab1b-4cb2-82e8-097be64a3002");
    private const int Document=30072, CandidateCount=2547;
    private const string OldContract="NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)";
    private const string NewContract="NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id) AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)";
    private const string OldPosition="NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)";
    private const string NewPosition="NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)";

    internal static int Run(string connection,string nonce,int document)
    {
        var builder=new SqlConnectionStringBuilder(connection);
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==DatabaseGuid &&
            builder.InitialCatalog==Database && document==Document,"Exact read-only comparison fixture required.");
        var epoch=Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
        {
            using(var target=new SqlCommand("SELECT CASE WHEN DB_NAME()=@database AND EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid) THEN 1 ELSE 0 END",conn,tx))
            {
                target.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=Database;
                target.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=DatabaseGuid;
                Need(Equals(target.ExecuteScalar(),1),"Exact fixture GUID mismatch inside Snapshot.");
            }
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            Need(!checkpoint.Cursor.IsPartial && !checkpoint.HistoryLost && checkpoint.Cursor.ProtocolEpoch==epoch &&
                checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind),"Exact complete owned checkpoint required.");
            var dto=EstimateReader.ReadSqlDocumentAsync(conn,document,token,tx,includeDiscount:true,
                captureNativeSectionOrders:true,withMetadata:true).GetAwaiter().GetResult().Document;
            Need(dto.ContractId==document && !dto.Locked && !dto.MoneyFromStages && dto.Form is "" or "kp","Exact ordinary unsigned KP required.");
            var ids=dto.Rows.Where(r=>!r.IsSystem && !r.IsSub && !r.OutOfKp && r.Id>0).Select(r=>(long)r.Id).ToArray();
            Need(ids.Length==CandidateCount && ids.Distinct().Count()==CandidateCount,"Exact large opening candidates required.");
            var reviewed=SqlPlainPositionRead.PrepareReviewTargets(conn,tx,nonce,ids.Select(id=>((long)document,id)).ToArray(),token,null);
            Need(ids.SequenceEqual(reviewed.Select(r=>r.PositionId)),"Exact reviewed opening candidate set differs.");
            var sorted=ids.Order().ToArray();
            // The frozen ninth provider template is independent of changes to the
            // production builder. Keep the older combined-edge oracle as well.
            using var fixture=typeof(RuntimeEstimateOpeningProjectionEquivalenceChecks).Assembly
                .GetManifestResourceStream("EstimateOpeningProjection.2b60c23.sql") ?? throw new InvalidDataException("Pinned estimate projection fixture required.");
            using var fixtureReader=new StreamReader(fixture);
            var ninthSql=fixtureReader.ReadToEnd().Trim();
            var newSql=SqlPlainPositionRead.EstimateOpeningProjectionSql;
            Need(ninthSql.Split(NewContract,StringSplitOptions.None).Length==2 && ninthSql.Split(NewPosition,StringSplitOptions.None).Length==2 &&
                !ninthSql.Contains(OldContract) && !ninthSql.Contains(OldPosition),"Expected ninth split projection oracle.");
            var oldSql=ninthSql.Replace(NewContract,OldContract,StringComparison.Ordinal).Replace(NewPosition,OldPosition,StringComparison.Ordinal);
            var watch=Stopwatch.StartNew();var before=ReadRaw(oldSql);double oldMs=watch.Elapsed.TotalMilliseconds;
            watch.Restart();var ninth=ReadRaw(ninthSql);double ninthMs=watch.Elapsed.TotalMilliseconds;
            watch.Restart();var after=ReadRaw(newSql);double newMs=watch.Elapsed.TotalMilliseconds;
            Need(before.Count==CandidateCount && ninth.Count==CandidateCount && after.Count==CandidateCount,"Whole-owner eligibility differs from exact full candidate set.");
            for(int i=0;i<before.Count;i++) Need(before[i].SequenceEqual(ninth[i]) && ninth[i].SequenceEqual(after[i]),"Raw old/ninth/new native ordinal differs.");

            // The one-key probe forces the key-table sentinel branch. Neither
            // that branch nor the full key-set path can hide extra/absent rows.
            var overflowBefore=ReadRaw(ninthSql,1);
            var overflowAfter=ReadRaw(newSql,1);
            Need(overflowBefore.Count==1 && overflowAfter.Count==1 &&
                overflowBefore[0].SequenceEqual(overflowAfter[0]),"Overflow fallback differs from original projection.");

            var whole=new ProjectionCapture();var wholeBudget=new SqlFeedProjectionBudget();
            watch.Restart();Need(SqlPositionFeedProjection.TryReadEstimateOpening(conn,tx,document,ids,epoch,wholeBudget,token,whole.Add),"Production whole-owner proof refused.");
            double wholeMs=watch.Elapsed.TotalMilliseconds;
            var keyed=new ProjectionCapture();var keyedBudget=new SqlFeedProjectionBudget();
            watch.Restart();
            foreach(var chunk in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                keyed.Add(SqlPositionFeedProjection.Read(conn,tx,document,chunk.Select(id=>(id,SqlPositionFeedProjection.EstimateDraftFields)).ToArray(),
                    token,keyedBudget,schema32Fixture:true,includeEstimateFields:true,ownedRoots:OwnedRootProjection.Estimate));
            double keyedMs=watch.Elapsed.TotalMilliseconds;
            Need(whole.Notes.Count==CandidateCount && wholeBudget.Bytes==keyedBudget.Bytes && whole.Same(keyed),"Whole and keyed decoded identity, text or numeric proof differs.");
            Console.WriteLine($"ESTIMATE_OPEN_WHOLE_EQUIVALENCE rows={CandidateCount} raw_columns=25 raw_cells={CandidateCount*25} numeric={whole.Numbers.Count} text={whole.Text.Count} same_snapshot=true same_raw=true same_keyed=true overflow_fallback=true old_ms={oldMs:F1} ninth_ms={ninthMs:F1} new_ms={newMs:F1} whole_ms={wholeMs:F1} keyed_ms={keyedMs:F1}");
            return 0;

            List<SqlWriteValue[]> ReadRaw(string sql,int? limit=null)
            {
                using var command=new SqlCommand(sql,conn,tx);
                command.Parameters.Add("@contract",SqlDbType.BigInt).Value=(long)document;
                command.Parameters.Add("@mask",SqlDbType.Int).Value=(int)SqlPositionFeedProjection.EstimateDraftFields;
                command.Parameters.Add("@rootLimit",SqlDbType.Int).Value=limit??CandidateCount+1;
                using var cancel=SqlReadCancellation.Register(command,token);
                using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
                Need(reader.FieldCount==25,"Wrong raw opening projection shape.");
                var rows=new List<SqlWriteValue[]>(CandidateCount);
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    Need(rows.Count<sorted.Length && reader.GetGuid(0)==epoch && SqlInteger.ReadInt64(reader,10)==sorted[rows.Count],"Raw ordered native owner/candidate mismatch.");
                    SqlPlainPositionRead.VerifyOwnedRootRow(reader,sorted[rows.Count],SqlPositionFeedProjection.EstimateDraftFields,OwnedRootProjection.Estimate,false);
                    rows.Add(Enumerable.Range(0,reader.FieldCount).Select(i=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray());
                }
                Need(!reader.NextResult(),"Unexpected raw opening result.");return rows;
            }
        },default).GetAwaiter().GetResult();
    }

    private sealed class ProjectionCapture
    {
        internal readonly Dictionary<long,SqlNoteWriteBaseline> Notes=new();
        internal readonly Dictionary<(long,string),SqlNoteWriteBaseline> Text=new();
        internal readonly Dictionary<(long,SqlPositionNumericField),SqlPurchasePriceOriginal> Numbers=new();
        internal void Add(SqlPositionFeedProjection.Result block)
        {
            Need(block.ProjectedRows==block.Notes.Count,"Opening decoded row count differs.");
            foreach(var n in block.Notes)Notes.Add(n.PositionId,n);
            foreach(var n in block.AdditionalText)Text.Add((n.PositionId,n.Field),n);
            foreach(var n in block.Numbers)Numbers.Add((n.PositionId,n.Field),n);
        }
        private static bool Exact(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>
            SqlPlainPositionRead.SameIdentity(a,b) && a.Schema32Fixture==b.Schema32Fixture && a.ComponentNumeric==b.ComponentNumeric &&
            a.EstimateScalarOnly==b.EstimateScalarOnly && Equals(a.NoteOwner,b.NoteOwner) && a.ParentId==b.ParentId &&
            a.StageSourceId==b.StageSourceId && a.Field==b.Field && a.Name.Equals(b.Name) && a.Unit.Equals(b.Unit) &&
            a.ContractName==b.ContractName && a.SystemName==b.SystemName && a.OriginalNote.Equals(b.OriginalNote);
        internal bool Same(ProjectionCapture b)=>Notes.Count==b.Notes.Count && Text.Count==b.Text.Count && Numbers.Count==b.Numbers.Count &&
            Notes.All(p=>b.Notes.TryGetValue(p.Key,out var value)&&Exact(p.Value,value)) &&
            Text.All(p=>b.Text.TryGetValue(p.Key,out var value)&&Exact(p.Value,value)) &&
            Numbers.All(p=>b.Numbers.TryGetValue(p.Key,out var v)&&Exact(p.Value.Identity,v.Identity)&&
                p.Value.Price.Equals(v.Price)&&p.Value.Formulas.Equals(v.Formulas)&&Equals(p.Value.MarkupCost,v.MarkupCost));
    }
    private static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
