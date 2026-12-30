using System.Data;
using System.Diagnostics;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static class RuntimeCompanyMaterialDirectParityChecks
{
    const string Database="GmcSmetaPilot_Test_Dot_SummarySameSrcSnapshot_20261229A";
    const string Wire="Server=localhost;Initial Catalog="+Database+";Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=10";
    static readonly Guid GuidPin=Guid.Parse("5fa4bc35-ec0e-4738-b7ea-2f3315f01185"),Epoch=Guid.Parse("360c9671-c169-46f9-9eb4-11e62483bb81");
    const string Deployment="9cd3c95c4cd04c14b5f13bf76c5a60dc";
    static void Need(bool b,string cause){if(!b)throw new InvalidOperationException(cause);}
    static bool Equal(object a,object b)=>a switch{double d=>b is double other&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(other),byte[] bytes=>b is byte[] other&&bytes.AsSpan().SequenceEqual(other),_=>a.GetType()==b.GetType()&&Equals(a,b)};
    sealed record Image(string[] Columns,List<object[]> Rows,double Ms);
    internal static int Run()
    {
        try
        {
            Need(Environment.MachineName=="WIN-PJILKU9M5U1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES","exact owned copy required");
            var target=new SqlRuntimeInstallTarget(Wire,"WIN-PJILKU9M5U1",Database,GuidPin);
            using(var check=new SqlConnection(Wire)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(Wire,Deployment,Epoch,default).GetAwaiter().GetResult();
            return SqlFeedSnapshot.RunOwnedSchema32Async(Wire,lease.Nonce,(conn,tx,ct)=>
            {
                target.RequireIdentity(conn,tx);var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==Epoch,"complete exact checkpoint");
                long Scalar(string query){using var cmd=new SqlCommand(query,conn,tx);return Convert.ToInt64(cmd.ExecuteScalar());}
                long j=Scalar("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;"),rows=0;int pairs=0;double oldMs=0,newMs=0;
                Need(j==12,"exact reviewed journal required");
                foreach(var doc in new[]{20066,13,27})
                {
                    var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,doc,ct,renameAndOrder:true);
                    Need(owner.CompanyId==2&&owner.ProtocolEpoch==Epoch&&SqlNoteWriteBaseline.IsIndependentNumericOwner(owner),"exact company owner");
                    var selection=new List<(long ContractId,long PositionId)>();
                    using(var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;",conn,tx))
                    {cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;using var r=cmd.ExecuteReader();while(r.Read())selection.Add((doc,Convert.ToInt64(r.GetValue(0))));}
                    var foreign=Scalar("SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id<>"+doc+" ORDER BY p.id;");
                    selection.Insert(200,(doc,foreign));Need(selection.Count>1024&&selection.Distinct().Count()==selection.Count,"full actual selection with foreign witness");
                    foreach(var chunk in selection.Chunk(SqlPlainPositionRead.EstimatePaletteLargePacket).Where(c=>c.Length>SqlNoteWriteBaseline.MaxRefreshPositions))
                    {
                        Image Read(bool direct)
                        {
                            var watch=Stopwatch.StartNew();using var cmd=new SqlCommand(direct?SqlPlainPositionRead.CompanyMaterialPriceDirectPacketSql():SqlPlainPositionRead.CompanyMaterialPricePacketSql(),conn,tx);
                            SqlPlainPositionRead.BindCompanyMaterialPricePacket(cmd,chunk);SqlPlainPositionRead.BindCompanyWorkOwner(cmd,owner);
                            using var r=cmd.ExecuteReader();Need(r.FieldCount==16,"exact native columns");
                            var columns=Enumerable.Range(0,r.FieldCount).Select(i=>r.GetName(i)+":"+r.GetDataTypeName(i)+":"+r.GetFieldType(i).FullName).ToArray();
                            var image=new List<object[]>();int prior=-1;
                            while(r.Read()){ct.ThrowIfCancellationRequested();var row=new object[r.FieldCount];r.GetValues(row);var ordinal=(int)row[10];Need(ordinal>prior&&ordinal<chunk.Length&&chunk[ordinal].PositionId!=foreign,"unexpected/foreign ordinal");prior=ordinal;image.Add(row);}
                            Need(!r.NextResult(),"extra result");return new(columns,image,watch.Elapsed.TotalMilliseconds);
                        }
                        for(int repeat=0;repeat<3;repeat++)
                        {
                            Image old,candidate;if(repeat%2==0){old=Read(false);candidate=Read(true);}else{candidate=Read(true);old=Read(false);}
                            Need(old.Columns.SequenceEqual(candidate.Columns)&&old.Rows.Count==candidate.Rows.Count&&old.Rows.Zip(candidate.Rows).All(p=>p.First.Zip(p.Second).All(v=>Equal(v.First,v.Second))),"native provider image differs");
                            pairs++;rows+=old.Rows.Count;oldMs+=old.Ms;newMs+=candidate.Ms;
                            Console.WriteLine($"GROUP_PRICE doc={doc} keys={chunk.Length} rows={old.Rows.Count} map_ms={old.Ms:F3} direct_ms={candidate.Ms:F3}");
                        }
                    }
                }
                Need(Scalar("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==j,"native journal changed");
                Console.WriteLine($"PASS GROUP_PRICE exact rows={rows} pairs={pairs} map_ms={oldMs:F3} direct_ms={newMs:F3} J={j} unchanged");return 0;
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
