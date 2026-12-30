using System.Data;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only exact SQL differential on an explicitly identified restored local
// test database. Same Snapshot for both SQL shapes, no changes to any business
// row, session settings, cache or journal. Never print data or transport values.
internal static class RuntimeIndependentMaterialPriceParityChecks
{
    private const int Document=20066;
    private static void Need(bool condition,string message)
    { if(!condition) throw new InvalidOperationException("MATERIAL_PRICE_PARITY: "+message); }

    internal static int Run()
    {
        try
        {
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing explicit parity selector");
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_COST_DOCUMENT")=="20066","exact Twin disposable fixture required");
            using var manifest=JsonDocument.Parse(File.ReadAllText(Env("GMC_INPUT_MATERIAL_PRICE_PARITY_MANIFEST")));
            string Get(string name)=>manifest.RootElement.GetProperty(name).GetString()??throw new InvalidOperationException("Manifest identity missing");
            string database=Get("Database"),deployment=Env("GMC_COST_DEPLOYMENT");
            Guid guid=Guid.Parse(Get("DatabaseGuid")),epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            Need(Regex.IsMatch(database,@"\AGmcSmetaPilot_(Test|TxMeasure)_[A-Za-z0-9_]+\z")&&guid!=Guid.Empty&&epoch!=Guid.Empty&&
                Regex.IsMatch(deployment,@"\A[0-9a-f]{32}\z")&&Guid.ParseExact(deployment,"N")!=Guid.Empty,"exact manifest generation required");
            var target=new SqlRuntimeInstallTarget(Get("ConnectionString"),Get("Server"),database,guid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(target.ConnectionString,deployment,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==Document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest&&!d.Locked),"exact ordinary Twin owner required");
            return SqlFeedSnapshot.RunOwnedSchema32Async(target.ConnectionString,lease.Nonce,(conn,tx,ct)=>
            {
                target.RequireIdentity(conn,tx);
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==epoch,"complete reviewed cursor required");
                var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,Document,ct,renameAndOrder:true);
                Need(owner.CompanyId==2&&owner.ProtocolEpoch==epoch&&SqlNoteWriteBaseline.IsIndependentNumericOwner(owner),"exact unsigned company owner required");
                long Journal()=>Scalar("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;");
                long Scalar(string query){using var cmd=new SqlCommand(query,conn,tx);return Convert.ToInt64(cmd.ExecuteScalar());}
                long Reads()=>Scalar("SELECT logical_reads FROM sys.dm_exec_sessions WHERE session_id=@@SPID;");
                long journal=Journal();
                var ids=new List<long>();
                using(var cmd=new SqlCommand("SELECT TOP(2501) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;",conn,tx))
                {
                    cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;
                    using var r=cmd.ExecuteReader();while(r.Read())ids.Add(Convert.ToInt64(r.GetValue(0)));
                    Need(!r.NextResult(),"extra selection result");
                }
                Need(ids.Count is >256 and <=2500&&ids.Distinct().Count()==ids.Count,"bounded actual native membership required");
                long foreign=Scalar("SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id<>20066 ORDER BY p.id;");
                Need(foreign>0&&!ids.Contains(foreign),"foreign negative check required");
                int matched=0,columns=0,packets=0,foreignRows=0;
                long oldReads=0,newReads=0;double oldMs=0,newMs=0;
                foreach(var chunk in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                    Compare(chunk,false);
                // Must enter the large map branch with an exact foreign key
                // under the approved owner, duplicate IDs at different ordinals.
                Compare(ids.Take(65).Append(ids[0]).Append(foreign).ToArray(),true);
                foreach(var chunk in ids.Chunk(SqlPlainPositionRead.EstimatePaletteLargePacket))
                    if(chunk.Length>SqlNoteWriteBaseline.MaxRefreshPositions)ComparePacket(chunk);
                ComparePacket(ids.Take(SqlNoteWriteBaseline.MaxRefreshPositions).Append(foreign).ToArray());
                var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                Need(after.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor)&&!after.HistoryLost&&Journal()==journal,"checkpoint/journal changed during read-only comparison");
                Need(matched>0&&columns==16&&foreignRows==0,"nonempty exact native differential and foreign absence required");
                Console.WriteLine($"PASS MATERIAL_PRICE_PARITY doc={Document} native_rows={ids.Count} compared_eligible={matched} columns={columns} packets={packets} foreign_rows={foreignRows} old_ms={oldMs:F3} new_ms={newMs:F3} old_logical_reads={oldReads} new_logical_reads={newReads} journal_unchanged=True checkpoint_unchanged=True snapshot=True");
                return 0;

                void Compare(long[] selection,bool negative)
                {
                    var a=Read(selection,false);var b=Read(selection,selection.Length>64);
                    Need(a.Columns.SequenceEqual(b.Columns)&&a.Rows.Count==b.Rows.Count,"provider type/column or row-count mismatch");
                    for(int i=0;i<a.Rows.Count;i++)
                        for(int j=0;j<a.Columns.Length;j++)Need(Same(a.Rows[i][j],b.Rows[i][j]),"exact native value mismatch");
                    if(negative)foreignRows+=b.Rows.Count(r=>Equals(r[10],selection.Length-1));
                    columns=a.Columns.Length;matched+=a.Rows.Count;packets++;
                    oldReads+=a.Reads;newReads+=b.Reads;oldMs+=a.Milliseconds;newMs+=b.Milliseconds;
                }
                void ComparePacket(long[] selection)
                {
                    var packet=Read(selection,true,json:true);
                    int offset=0,index=0;
                    double referenceMs=0;
                    foreach(var chunk in selection.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                    {
                        var reference=Read(chunk,chunk.Length>64);
                        referenceMs+=reference.Milliseconds;
                        Need(reference.Columns.SequenceEqual(packet.Columns),"packet column mismatch");
                        foreach(var expected in reference.Rows)
                        {
                            Need(index<packet.Rows.Count,"packet lost eligible row");
                            var actual=packet.Rows[index++];
                            for(int j=0;j<expected.Length;j++)
                                Need(Same(j==10 ? (int)expected[j]+offset : expected[j],actual[j]),"packet value mismatch");
                            Need(selection[(int)actual[10]]!=foreign,"foreign price in packet");
                        }
                        offset+=chunk.Length;
                    }
                    Need(index==packet.Rows.Count,"extra packet rows");
                    Console.WriteLine($"MATERIAL_PRICE_PACKET targets={selection.Length} eligible={index} reference_ms={referenceMs:F2} packet_ms={packet.Milliseconds:F2}");
                }
                Image Read(long[] selection,bool optimized,bool json=false)
                {
                    var before=Reads();var sw=Stopwatch.StartNew();
                    using var cmd=new SqlCommand{Connection=conn,Transaction=tx,CommandTimeout=120};
                    var keys=selection.Select(id=>(ContractId:(long)Document,PositionId:id)).ToArray();
                    if(json)
                    {
                        cmd.CommandText=SqlPlainPositionRead.CompanyMaterialPricePacketSql();
                        SqlPlainPositionRead.BindCompanyMaterialPricePacket(cmd,keys);
                    }
                    else cmd.CommandText=SqlPlainPositionRead.IndependentMaterialPriceReadSql(true,optimized)
                        .Replace("{{targets}}",SqlPlainPositionRead.BindTargets(cmd,keys,null),StringComparison.Ordinal)
                        .Replace("{{maskColumn}}","",StringComparison.Ordinal);
                    SqlPlainPositionRead.BindCompanyWorkOwner(cmd,owner);
                    var rows=new List<object[]>();Column[] types;
                    using(var r=cmd.ExecuteReader())
                    {
                        Need(r.FieldCount==16,"native column count");
                        types=Enumerable.Range(0,r.FieldCount).Select(i=>new Column(r.GetDataTypeName(i),r.GetFieldType(i))).ToArray();
                        int prior=-1;
                        while(r.Read())
                        {
                            var row=new object[r.FieldCount];r.GetValues(row);int ordinal=(int)row[10];
                            Need(ordinal>prior&&ordinal<selection.Length,"invalid result ordinal");prior=ordinal;rows.Add(row);
                        }
                        Need(!r.NextResult(),"unexpected result set");
                    }
                    sw.Stop();return new Image(types,rows,sw.Elapsed.TotalMilliseconds,Reads()-before);
                }
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex){Console.WriteLine("FAIL MATERIAL_PRICE_PARITY error="+ex.GetType().Name);return 1;}
    }
    private sealed record Column(string SqlType,Type ProviderType);
    private sealed record Image(Column[] Columns,List<object[]> Rows,double Milliseconds,long Reads);
    private static bool Same(object a,object b)=>a switch
    {
        double d=>b is double other&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(other),
        float f=>b is float other&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(other),
        byte[] bytes=>b is byte[] other&&bytes.AsSpan().SequenceEqual(other),
        _=>a.GetType()==b.GetType()&&Equals(a,b)
    };
}
