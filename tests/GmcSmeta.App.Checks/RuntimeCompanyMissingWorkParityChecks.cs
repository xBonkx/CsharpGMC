using System.Data;
using System.Diagnostics;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only native Snapshot parity for the new Summary missing-work packet.
internal static class RuntimeCompanyMissingWorkParityChecks
{
    const string Database="GmcSmetaPilot_Test_Dot_SummarySameSrcSnapshot_20261229A";
    const string Wire="Server=localhost;Initial Catalog="+Database+";Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=10";
    const string Deployment="9cd3c95c4cd04c14b5f13bf76c5a60dc";
    static readonly Guid GuidPin=Guid.Parse("5fa4bc35-ec0e-4738-b7ea-2f3315f01185"), Epoch=Guid.Parse("360c9671-c169-46f9-9eb4-11e62483bb81");
    static void Need(bool b,string cause){if(!b)throw new InvalidOperationException(cause);}
    static bool Same(SqlPurchasePriceOriginal a,SqlPurchasePriceOriginal b)=>a.Field==b.Field&&a.Price.Equals(b.Price)&&
        a.FormulaEvidence.Equals(b.FormulaEvidence)&&a.Formulas.Equals(b.Formulas)&&Equals(a.MarkupCost,b.MarkupCost)&&
        SqlPlainPositionRead.SameIdentity(a.Identity,b.Identity)&&a.Identity.ContractName==b.Identity.ContractName&&a.Identity.SystemName==b.Identity.SystemName&&
        a.Identity.OriginalNote.Equals(b.Identity.OriginalNote)&&a.Identity.NumericOwner==b.Identity.NumericOwner;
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
                target.RequireIdentity(conn,tx);
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==Epoch,"complete exact checkpoint");
                long Scalar(string query){using var cmd=new SqlCommand(query,conn,tx);return Convert.ToInt64(cmd.ExecuteScalar());}
                long journal=Scalar("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;"), matches=0;
                Need(journal==12,"exact reviewed journal required");
                double oldSum=0,newSum=0;
                foreach(int doc in new[]{20066,13,27})
                {
                    var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,doc,ct,renameAndOrder:true);
                    Need(owner.CompanyId==2&&owner.ProtocolEpoch==Epoch&&SqlNoteWriteBaseline.IsIndependentNumericOwner(owner),"exact company owner");
                    var selection=new List<(long ContractId,long PositionId)>();
                    using(var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;",conn,tx))
                    {
                        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;using var r=cmd.ExecuteReader();while(r.Read())selection.Add((doc,Convert.ToInt64(r.GetValue(0))));
                    }
                    var foreign=Scalar("SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id<>"+doc+" ORDER BY p.id;");
                    selection.Insert(200,(doc,foreign));Need(selection.Count>1024&&selection.Distinct().Count()==selection.Count,"large actual owner with foreign witness required");
                    SqlPurchasePriceOriginal[] Read(bool candidate)
                    {
                        var budget=new SqlFeedProjectionBudget();var watch=Stopwatch.StartNew();
                        var result=candidate?selection.Chunk(SqlPlainPositionRead.EstimatePaletteLargePacket).SelectMany(chunk=>SqlPlainPositionRead.ReadCompanyMissingWork(conn,tx,chunk,budget,ct,owner)).ToArray():
                            selection.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(chunk=>SqlPlainPositionRead.ReadSummarySupplierWork(conn,tx,chunk,ct,budget,allowIneligible:true,independentWork:true,numericOwner:owner)).ToArray();
                        if(candidate)newSum+=watch.Elapsed.TotalMilliseconds;else oldSum+=watch.Elapsed.TotalMilliseconds;
                        Console.WriteLine($"MISSING_WORK doc={doc} route={(candidate?"packet":"old")} keys={selection.Count} originals={result.Length} ms={watch.Elapsed.TotalMilliseconds:F3}");
                        Need(result.All(r=>r.PositionId!=foreign),"foreign row admitted");return result;
                    }
                    for(int i=0;i<3;i++)
                    {
                        SqlPurchasePriceOriginal[] old,next;
                        if(i%2==0){old=Read(false);next=Read(true);}else{next=Read(true);old=Read(false);}
                        Need(old.Length==next.Length&&old.Zip(next).All(p=>Same(p.First,p.Second)),"native originals or order differ");matches+=old.Length;
                    }
                }
                Need(Scalar("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==journal,"native journal changed");
                Console.WriteLine($"PASS MISSING_WORK native matched originals={matches} pairs=9 old_ms={oldSum:F3} new_ms={newSum:F3} J={journal} unchanged");return 0;
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
