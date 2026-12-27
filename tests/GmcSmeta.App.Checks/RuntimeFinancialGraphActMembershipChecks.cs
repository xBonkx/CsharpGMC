using System.Data;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only candidate. Nothing here changes the live financial graph or admits a writer.
internal static class RuntimeFinancialGraphActMembershipChecks
{
    internal const string Flag="GMC_INPUT_FINANCIAL_GRAPH_ACT_DIFFERENTIAL";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A",Deployment="f760f0006bf9444e812ea1c1b722ccd9";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private static string AttemptPath(int document)=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalqa-financial-graph-act-differential-a",$"doc{document}.consumed");
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("GRAPH_ACT_NATIVE_DIFFERENTIAL: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&guid==DatabaseGuid&&
            deployment==Deployment&&epoch==Epoch&&document is 13 or 27&&!File.Exists(AttemptPath(document)),"exact untouched authorized read-only fixture; one diagnostic per document");
    }

    // The test changes only these two exact canonical statements. If the real
    // graph changes, do not silently compare against an obsolete query.
    private const string CanonicalActs="SELECT a.id,a.contract_id,a.signed,a.smr_amount FROM dbo.acts a WHERE a.contract_id IN (SELECT id FROM @owners) OR EXISTS (SELECT 1 FROM dbo.act_lines l JOIN dbo.positions p ON p.id=l.position_id JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id WHERE l.act_id=a.id) ORDER BY a.id;";
    private const string CanonicalLines="SELECT l.id,l.act_id,l.position_id,l.price,l.qty,l.work_price FROM dbo.act_lines l WHERE l.act_id IN (SELECT id FROM dbo.acts WHERE contract_id IN (SELECT id FROM @owners)) OR EXISTS (SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id WHERE p.id=l.position_id) ORDER BY l.id;";
    // One bounded, private relation of line IDs whose *positions* belong to
    // the same canonical owners. Its nullable act_id is not an existence proof
    // of an act. UNION on IDs deduplicates direct + position-linked membership.
    // A foreign act contributes just its owned-position lines, not its siblings.
    // Overflow stops the diagnostic; production has not been changed.
    private const string CandidateActsAndLines="""
        DECLARE @ownedPositionActLines TABLE(id bigint NOT NULL PRIMARY KEY,act_id bigint NULL);
        INSERT @ownedPositionActLines(id,act_id)
        SELECT TOP (50001) l.id,l.act_id FROM dbo.act_lines l
        JOIN dbo.positions p ON p.id=l.position_id JOIN dbo.systems s ON s.id=p.system_id
        JOIN @owners o ON o.id=s.contract_id;
        IF @@ROWCOUNT>=50001 THROW 51000,'Test graph membership exceeds bounded diagnostic',1;
        SELECT a.id,a.contract_id,a.signed,a.smr_amount FROM dbo.acts a JOIN
            (SELECT direct.id FROM dbo.acts direct JOIN @owners o ON o.id=direct.contract_id
             UNION SELECT linked.act_id FROM @ownedPositionActLines linked) ids ON ids.id=a.id
        ORDER BY a.id;
        SELECT l.id,l.act_id,l.position_id,l.price,l.qty,l.work_price FROM dbo.act_lines l JOIN
            (SELECT direct.id FROM dbo.act_lines direct JOIN dbo.acts a ON a.id=direct.act_id
             JOIN @owners o ON o.id=a.contract_id
             UNION SELECT linked.id FROM @ownedPositionActLines linked) ids ON ids.id=l.id
        ORDER BY l.id;
        """;
    private static string Normalize(string sql)=>Regex.Replace(sql,"\\s+"," ").Trim();
    private static (string Original,string Candidate,string Acts,string Lines) ExactPackets()
    {
        var original=SqlFinancialGraphOriginal.EstimateCellSnapshotBasisSql;
        int a=original.IndexOf("SELECT a.id,a.contract_id,a.signed,a.smr_amount FROM dbo.acts a",StringComparison.Ordinal);
        int l=original.IndexOf("SELECT l.id,l.act_id,l.position_id,l.price,l.qty,l.work_price",StringComparison.Ordinal);
        Need(a>0&&l>a,"native graph act result sets missing");
        int aEnd=original.IndexOf(';',a)+1,lEnd=original.IndexOf(';',l)+1;
        Need(aEnd>a&&aEnd<=l&&lEnd>l&&string.IsNullOrWhiteSpace(original[aEnd..l]),"unexpected graph act result layout");
        var acts=original[a..aEnd];var lines=original[l..lEnd];
        Need(Normalize(acts)==CanonicalActs&&Normalize(lines)==CanonicalLines,"canonical financial graph changed; re-review diagnostic");
        var candidate=original[..a]+CandidateActsAndLines+original[lEnd..];
        Need(candidate.StartsWith(original[..a],StringComparison.Ordinal)&&candidate.EndsWith(original[lEnd..],StringComparison.Ordinal)&&
            original.Contains("DECLARE @smallGraphPositions TABLE",StringComparison.Ordinal),"identity/positions/objects/tags prefix or suffix changed");
        return (original,candidate,acts,lines);
    }
    private static long Journal(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);
        return (long)cmd.ExecuteScalar()!;
    }
    private sealed record GraphSide(SqlSectionIdentity Identity,SqlLinkedFinancialGraph.Snapshot Graph);
    private static readonly SqlWriteEntity[] EntityOrder=[SqlWriteEntity.Contract,SqlWriteEntity.System,SqlWriteEntity.Position,
        SqlWriteEntity.Act,SqlWriteEntity.ActLine,SqlWriteEntity.Object,SqlWriteEntity.Tag];

    internal static int Run(string connection,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(connection).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"canonical owned lease required");
        var packets=ExactPackets();int expectedPhysical=document==13?5962:2323;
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
            SqlWriteClientAdmission.RequireScopedPilot(conn);
            Need(ReferenceEquals(tx.Connection,conn)&&tx.IsolationLevel==IsolationLevel.Snapshot,"exact native Snapshot required");
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==Epoch&&checkpoint.Cursor.Version==0&&
                checkpoint.EnabledKinds.Count>0&&Journal(conn,tx)==0,"fresh complete native cursor required");
            var path=AttemptPath(document);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using(var marker=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
            {
                marker.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} read-only doc={document} checkpoint=0 physical={expectedPhysical}"));marker.Flush(true);
            }
            GraphSide old,candidate;
            // Opposite read order in the two real documents; no cache flush or sleep.
            if(document==13){old=ReadSide(packets.Original,"canonical");candidate=ReadSide(packets.Candidate,"membership");}
            else{candidate=ReadSide(packets.Candidate,"membership");old=ReadSide(packets.Original,"canonical");}
            var expected=old.Graph;var actual=candidate.Graph;
            Need(old.Identity==candidate.Identity&&actual.OwnerId==expected.OwnerId&&actual.OwnerId==document&&
                actual.HasCompleteNativeSnapshot&&expected.HasCompleteNativeSnapshot&&actual.HasLinkedWarmTerms==expected.HasLinkedWarmTerms&&
                actual.HasOtherContract==expected.HasOtherContract&&actual.IsOrdinaryReadIn(tx)==expected.IsOrdinaryReadIn(tx)&&
                actual.IsLeafStageReadIn(tx)==expected.IsLeafStageReadIn(tx),"native identity/provenance changed");
            Need(SqlLinkedFinancialGraph.Same(expected,actual)&&expected.Cells.Keys.SequenceEqual(actual.Cells.Keys)&&
                expected.Cells.Count==actual.Cells.Count&&Enumerable.Range(0,EntityOrder.Length).All(i=>expected.NativeCellCount(i)==actual.NativeCellCount(i)),
                "full native financial graph membership/order/typed values changed");
            var counts=EntityOrder.Select(entity=>actual.Cells.Keys.Where(k=>k.Entity==entity).Select(k=>k.Id).Distinct().Count()).ToArray();
            Need(counts[2]==expectedPhysical&&actual.NativeCellCount(2)==13*expectedPhysical&&actual.HasOtherContract==(document==13),"wrong complete physical graph");
            long ByteCharge(SqlLinkedFinancialGraph.Snapshot g)=>g.Cells.Sum(kv=>(long)SqlWriteBinaryCodec.TargetSize(kv.Key)+SqlWriteBinaryCodec.ScalarSize(kv.Value));
            Need(ByteCharge(expected)==ByteCharge(actual),"native graph payload bound changed");
            CheckMembershipControls(conn,tx,packets.Acts,packets.Lines,token);
            var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            Need(after.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor)&&!after.HistoryLost&&after.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal(conn,tx)==0,
                "exact native checkpoint changed during read-only comparison");
            Console.WriteLine($"PASS GRAPH_ACT_NATIVE_DIFFERENTIAL doc={document} native_rows={string.Join(',',counts)} raw_cells={actual.Cells.Count} budget_bytes={ByteCharge(actual)} same_order=True same_native=True same_owner=True same_shape=True controls=True cursor_unchanged=True journal=0 no_live_activation=True");
            return 0;

            GraphSide ReadSide(string sql,string side)
            {
                token.ThrowIfCancellationRequested();
                using var cmd=new SqlCommand(sql,conn,tx);cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=document;
                Console.WriteLine($"GRAPH_ACT_NATIVE_QUERY_BEGIN doc={document} side={side} utc={DateTime.UtcNow:O}");
                var watch=Stopwatch.StartNew();
                using var cancellation=SqlReadCancellation.Register(cmd,token);
                using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
                var decoded=SqlFinancialGraphOriginal.DecodeSnapshotBasis(reader,document,tx,token,estimateCells:true);
                watch.Stop();
                Need(decoded.Identity is { Kind:"kp",CompanyId:2,StageOf:null,Locked:false,Schema32Fixture:true }&&decoded.Identity.ContractId==document&&
                    decoded.Identity.ProtocolEpoch==Epoch&&decoded.Graph.HasCompleteNativeSnapshot,"exact native unsigned company graph not decoded");
                Console.WriteLine($"GRAPH_ACT_NATIVE_QUERY_END doc={document} side={side} elapsed_ms={watch.Elapsed.TotalMilliseconds:F3} utc={DateTime.UtcNow:O} cells={decoded.Graph.Cells.Count}");
                return new(decoded.Identity,decoded.Graph);
            }
        },CancellationToken.None).GetAwaiter().GetResult();
    }

    // Pure table variables only. This control never inserts into business
    // tables. It intentionally includes impossible-in-a-current-FK-schema
    // dangling/NULL relationships to distinguish the SQL membership rules.
    private const string ControlSetup="""
        DECLARE @owners TABLE(id bigint NOT NULL PRIMARY KEY);
        INSERT @owners VALUES(10),(11);
        DECLARE @controlSystems TABLE(id bigint NOT NULL PRIMARY KEY,contract_id bigint NULL);
        INSERT @controlSystems VALUES(1,10),(2,11),(3,20),(4,NULL);
        DECLARE @controlPositions TABLE(id bigint NOT NULL PRIMARY KEY,system_id bigint NULL);
        INSERT @controlPositions VALUES(101,1),(102,2),(103,3),(104,999),(105,4);
        DECLARE @controlActs TABLE(id bigint NOT NULL PRIMARY KEY,contract_id bigint NULL,signed bit NULL,smr_amount float NULL);
        INSERT @controlActs VALUES(201,10,1,6.25),(202,11,0,NULL),(203,20,1,0),(204,20,0,2.5),(205,20,1,0),
            (206,NULL,NULL,NULL),(207,10,0,0),(208,20,1,0);
        DECLARE @controlLines TABLE(id bigint NOT NULL PRIMARY KEY,act_id bigint NULL,position_id bigint NULL,price float NULL,qty float NULL,work_price float NULL);
        INSERT @controlLines VALUES(301,201,103,10,1,NULL),(302,202,999,NULL,2,0),(303,203,101,12.5,NULL,1),
            (304,203,103,1,1,1),(305,204,102,0,0,NULL),(306,204,102,3,2,2),(307,205,103,9,9,9),
            (308,999,101,4,0,2),(309,NULL,102,NULL,NULL,NULL),(310,201,NULL,0,5,0),(311,NULL,NULL,0,0,0),
            (312,206,101,5,1,0),(313,208,104,4,4,4),(314,999,104,4,4,4),(315,201,101,2,3,4),(316,208,105,1,1,1);
        """;
    private static string Controls(string query)=>query.Replace("dbo.act_lines","@controlLines",StringComparison.Ordinal)
        .Replace("dbo.acts","@controlActs",StringComparison.Ordinal).Replace("dbo.positions","@controlPositions",StringComparison.Ordinal)
        .Replace("dbo.systems","@controlSystems",StringComparison.Ordinal);
    private sealed record ControlRow(long Id,SqlWriteValue[] Values);
    private sealed record RawControl(string[] Columns,string[] Types,ControlRow[] Rows);
    private static void CheckMembershipControls(SqlConnection conn,SqlTransaction tx,string acts,string lines,CancellationToken token)
    {
        using var cmd=new SqlCommand(ControlSetup+"\n"+Controls(acts)+"\n"+Controls(lines)+"\n"+Controls(CandidateActsAndLines),conn,tx);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        RawControl Read()
        {
            var columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
            var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetDataTypeName).ToArray();
            var rows=new List<ControlRow>();
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                rows.Add(new(reader.GetInt64(0),Enumerable.Range(0,reader.FieldCount).Select(i=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray()));
            }
            return new(columns,types,rows.ToArray());
        }
        var oldActs=Read();Need(reader.NextResult(),"control old lines missing");var oldLines=Read();Need(reader.NextResult(),"control candidate acts missing");
        var newActs=Read();Need(reader.NextResult(),"control candidate lines missing");var newLines=Read();Need(!reader.NextResult(),"extra control result set");
        bool Same(RawControl a,RawControl b)=>a.Columns.SequenceEqual(b.Columns)&&a.Types.SequenceEqual(b.Types)&&a.Rows.Length==b.Rows.Length&&
            a.Rows.Zip(b.Rows,(x,y)=>x.Id==y.Id&&x.Values.SequenceEqual(y.Values)).All(equal=>equal);
        Need(Same(oldActs,newActs)&&Same(oldLines,newLines)&&newActs.Rows.Select(r=>r.Id).SequenceEqual(new long[]{201,202,203,204,206,207})&&
            newLines.Rows.Select(r=>r.Id).SequenceEqual(new long[]{301,302,303,305,306,308,309,310,312,315}),
            "foreign/direct/NULL/dangling/dedup membership controls failed");
        Console.WriteLine("GRAPH_ACT_MEMBERSHIP_CONTROLS acts=6 lines=10 foreign_sibling_excluded=True direct_foreign_line=True dangling_act_line=True null_act_line=True null_position_direct=True owner_child=True duplicate_union_once=True exact_native=True");
    }
}
