using System.Data;
using System.IO;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Exactly two disjoint compile-time approved copies. Both scenarios/phases are one-shot and leave a
// durable local attempt marker before any possible submission. Unknown
// outcomes are never replayed. No test-fixture nonce or direct business DML.
internal static partial class RuntimeFinalQaOwnedLegalTransferChecks
{
    private const string TransferRoot=@"D:\GMC-S01-Dot-Cache-20261226\legal-transfer-fixture-97c2806743e2",
        DateRoot=@"D:\GMC-S01-Dot-Cache-20261226\legal-date-fixture-d15ea7c531ad",
        Server="WIN-03810OJ4GLM", Day="30.12.2026", ChangedDate="15.01.2027";
    private static bool DateMode;
    private static string Root=>DateMode?DateRoot:TransferRoot;
    private static string Database=>DateMode?"GmcSmetaPilot_Test_Dot_LegalDate_d15ea7c531ad":"GmcSmetaPilot_Test_Dot_LegalTransfer_97c2806743e2";
    private static string LegalNumber=>DateMode?"S01-QA-LEGAL-DATE-D15EA7C531AD":"S01-QA-LEGAL-TRANSFER-97C2806743E2";
    private static string MainName=>DateMode?"S-01 QA Legal DATE MAIN D15EA7C531AD":"S-01 QA Legal Transfer MAIN 97C2806743E2";
    private static string DopName=>DateMode?"S-01 QA Legal DATE DOP D15EA7C531AD":"S-01 QA Legal Transfer DOP 97C2806743E2";
    private static string KpNumber=>DateMode?"S01-QA-DATE-KP-D15EA7C531AD":"S01-QA-TRANSFER-KP-97C2806743E2";
    private static string FixtureName=>DateMode?"legal-date":"legal-transfer";
    private static string LogPrefix=>DateMode?"LEGAL_DATE":"LEGAL_TRANSFER";
    private static Guid DatabaseId=>DateMode?Guid.Parse("727ab93e-d9b5-4e66-87ef-b2cb0d1b242f"):Guid.Parse("ed857865-1ad6-485a-aaec-ee8a1e2e02ed");
    private static void SelectDateFixture(string manifest)
    {
        Need(!DateMode&&Path.GetFullPath(manifest)==Path.Combine(DateRoot,"approved-target.json"),"only the exact new DATE fixture is admitted");
        DateMode=true;
    }
    internal static int PrepareDate(string manifest){SelectDateFixture(manifest);return Prepare(manifest);}
    private const int Source=10017,Destination=10018;
    private const long Company=1;
    private const string BackupSha="77037B2893060389DDC8CAEB0C584305150EB3DEBB5D7835DB281369E6EC6EFA";
    private static string SetupAttempt=>Path.Combine(Root,$"typed-{FixtureName}-setup-attempt.json");
    private static string SetupProofPath=>Path.Combine(Root,$"typed-{FixtureName}-setup-proof.json");
    private static string SetupStep(int step)=>Path.Combine(Root,$"typed-{FixtureName}-step-{step}.json");
    private static string WpfAttempt=>Path.Combine(Root,$"wpf-{FixtureName}-attempt.json");
    private sealed record Pin(string Connection,string Deployment,Guid Epoch,int ContractVersion);
    private sealed record Digest(long Rows,string Hash);
    private sealed record Journal(Guid Operation,Guid Session,byte[] Fingerprint,int Version,byte Outcome,byte[] Receipt,byte[]? Generated);
    private sealed record Graph(Dictionary<string,Digest> Tables,long AuditMax,Journal[] Journal,SqlWriteFeedCursor Cursor);
    private sealed record SetupProof(Guid DatabaseGuid,string Deployment,Guid Epoch,int ContractVersion,
        long Legal,int Main,int Dop,Dictionary<string,Digest> TablesAtJ4,long AuditMaxAtJ4,Journal[] Prior,
        Dictionary<string,Digest> Foreign,Dictionary<string,string> MainFields,
        Dictionary<string,string> DopFields,Dictionary<string,string> LegalFields);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException(LogPrefix+"_QA: "+why+"; inspect, never replay");}
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??"";
    private static JsonDocument ReadJson(string path)=>JsonDocument.Parse(File.ReadAllText(path));
    private static string Text(JsonElement node,string key)=>node.GetProperty(key).GetString()??"";
    private static void Mark(string path,object value)
    {
        using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(f,value);f.Flush(flushToDisk:true);
    }

    private static Pin ReadPin(string manifestPath)
    {
        Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var approved)&&approved==DatabaseId&&
            Environment.MachineName==Server&&Path.GetFullPath(manifestPath)==Path.Combine(Root,"approved-target.json"),
            "exact isolated fresh approved target required");
        using var manifest=ReadJson(manifestPath);var m=manifest.RootElement;
        var cs=Text(m,"ConnectionString");
        Need(Text(m,"Database")==Database&&Guid.Parse(Text(m,"DatabaseGuid"))==DatabaseId&&Text(m,"Server")==Server&&
            Text(m,"EvidenceDirectory")==Path.Combine(Root,"runtime-evidence"),"wrong fixture manifest");
        using var restore=ReadJson(Path.Combine(Root,"restore-proof.json"));var r=restore.RootElement;
        Need(Text(r,"Database")==Database&&Guid.Parse(Text(r,"DatabaseGuid"))==DatabaseId&&Text(r,"BackupSha256")==BackupSha&&
            Guid.Parse(Text(r,"FamilyGuid"))==Guid.Parse("08a212a1-d988-486c-8e18-78ff07663fab")&&
            Guid.Parse(Text(r,"BackupSetGuid"))==Guid.Parse("7c0f33e0-34d7-4971-80b7-46d1c2e54bc7")&&
            r.GetProperty("Pristine").GetBoolean()&&r.GetProperty("NoReplace").GetBoolean(),"restore proof differs");
        using var installed=ReadJson(Path.Combine(Root,"runtime-evidence","installation-status.json"));var i=installed.RootElement;
        var deployment=Text(i,"Deployment");var epoch=Guid.Parse(Text(i,"Epoch"));var version=i.GetProperty("ContractVersion").GetInt32();
        Need(Text(i,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(i,"Database")==Database&&
            Guid.Parse(Text(i,"DatabaseGuid"))==DatabaseId&&Text(i,"Server")==Server&&
            i.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean()&&SqlRuntimeSecurity.SupportedContractVersion(version)&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment)&&deployment==Env("GMC_COST_DEPLOYMENT")&&
            epoch!=Guid.Empty&&epoch==Guid.Parse(Env("GMC_COST_EPOCH")),"wrong exact installed runtime");
        var target=new SqlRuntimeInstallTarget(cs,Server,Database,DatabaseId);
        using(var sql=new SqlConnection(target.ConnectionString)){sql.Open();target.RequireIdentity(sql);}
        if(DateMode)
        {
            var date=SqlRuntimeOptionalAdapterStatus.ReadAgreementDate(target,deployment,epoch);
            Need(date.Capability.Status=="READY"&&date.NativeDateAndRangesVerified,"official DATE range/adapter readiness not confirmed");
        }
        else
        {
            var readiness=SqlRuntimeOptionalAdapterStatus.ReadOwnedLegalTransfer(target,deployment,epoch);
            Need(readiness.Capability.Status=="READY"&&readiness.GeneratedIdentitySlotVerified&&readiness.NativeMembershipAndRangesVerified,
                "official legal range/adapter readiness not confirmed");
        }
        return new(cs,deployment,epoch,version);
    }

    private static Dictionary<string,Digest> ExpectedOriginals()
    {
        using var evidence=ReadJson(Path.Combine(Root,"canonical-whole-graph-preflight.json"));
        var e=evidence.RootElement;
        Need(Guid.Parse(Text(e,"DatabaseGuid"))==DatabaseId&&Text(e,"SourceBackupSha256")==BackupSha&&
            e.GetProperty("TableCount").GetInt32()==40&&e.GetProperty("Matched").GetInt32()==40&&
            e.GetProperty("Rows").GetDecimal()==72711m&&e.GetProperty("RuntimeAbsent").GetBoolean()&&
            e.GetProperty("JournalAbsent").GetBoolean(),"wrong independent canonical restore graph");
        var all=e.GetProperty("CanonicalHashes").Deserialize<Dictionary<string,Digest>>()
            ?? throw new InvalidDataException("Missing canonical graph");
        Need(all.Count==40&&all.Remove("[dbo].[meta]"),"missing independent metadata proof");
        return all;
    }

    private static void RequireIdentity(SqlConnection conn,SqlTransaction tx,Pin pin)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,pin.Deployment);
        using var q=new SqlCommand("""
            SELECT CASE WHEN DB_NAME()=@db AND CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))=@server
              AND CONVERT(int,SERVERPROPERTY('IsLocalDB'))=0
              AND EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
              AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch AND contract_version=@version)
              THEN 1 ELSE 0 END;
            """,conn,tx) {CommandTimeout=8};
        q.Parameters.AddWithValue("@db",Database);q.Parameters.AddWithValue("@server",Server);
        q.Parameters.AddWithValue("@guid",DatabaseId);q.Parameters.AddWithValue("@deployment",pin.Deployment);
        q.Parameters.AddWithValue("@epoch",pin.Epoch);q.Parameters.AddWithValue("@version",pin.ContractVersion);
        Need(Equals(q.ExecuteScalar(),1),"wrong pinned database or runtime generation");
    }

    private sealed record Column(string Name,int KeyOrder);
    private static string Id(string n)=>"["+n.Replace("]","]]") + "]";
    // Same length-framed raw native binary values as MigrationFingerprint.
    // After standard installation the reviewed canonical storage is physical.
    // Only the three explicitly addressed tables may filter out generated rows.
    private static Graph ReadGraph(Pin pin,long? excludedLegal=null,long[]? excludedDocuments=null,long? auditThrough=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);RequireIdentity(conn,tx,pin);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(!cursor.IsPartial&&cursor.ProtocolEpoch==pin.Epoch,"partial or wrong graph cursor");
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(kinds.Contains(SqlOwnedEmptyAgreementCreate.FixtureKind)&&kinds.Contains(SqlEmptyKpCreateCommand.FixtureKind)&&
            kinds.Contains(SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind)&&kinds.Contains(SqlEmptyDopCreateCommand.FixtureKind)&&
            kinds.Contains(DateMode?SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind:SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind),"required exact typed adapter absent");
        var schema=new Dictionary<string,List<Column>>(StringComparer.Ordinal);
        using(var q=new SqlCommand("""
            SELECT SCHEMA_NAME(t.schema_id),t.name,c.name,COALESCE(k.key_ordinal,0)
            FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
            LEFT JOIN sys.indexes pk ON pk.object_id=t.object_id AND pk.is_primary_key=1
            LEFT JOIN sys.index_columns k ON k.object_id=pk.object_id AND k.index_id=pk.index_id AND k.column_id=c.column_id
            WHERE t.is_ms_shipped=0 ORDER BY t.schema_id,t.name,c.column_id;
            """,conn,tx))
        using(var r=q.ExecuteReader())
        {
            while(r.Read())
            {
                Need(r.GetString(0)=="dbo","unexpected non-dbo table");
                var table=r.GetString(1);
                if(SqlRuntimeInstaller.AddedTables.Contains(table,StringComparer.Ordinal))continue;
                var key="[dbo]."+Id(table);
                if(!schema.TryGetValue(key,out var columns))schema.Add(key,columns=[]);
                columns.Add(new(r.GetString(2),Convert.ToInt32(r.GetValue(3))));
            }
            Need(!r.NextResult(),"unexpected native schema result");
        }
        // The global meta.rev is intentionally forbidden inside the strict runner. Its native
        // canonical equality is checked independently by the isolated-copy SQL postflight.
        Need(schema.Remove("[dbo].[meta]")&&schema.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(ExpectedOriginals().Keys),"original business table set changed");
        Need(excludedDocuments is null||(excludedDocuments.Length is 1 or 2)&&excludedDocuments.Distinct().Count()==excludedDocuments.Length,
            "unexpected document exclusion");
        var tables=new Dictionary<string,Digest>(StringComparer.Ordinal);
        foreach(var (table,cols) in schema)
        {
            var order=cols.Where(c=>c.KeyOrder>0).OrderBy(c=>c.KeyOrder).ToArray();
            Need(order.Length>0,"missing native primary key");
            var where="";
            using var q=new SqlCommand{Connection=conn,Transaction=tx,CommandTimeout=60};
            if(table=="[dbo].[agreements]"&&excludedLegal is long legal)
            {
                where=" WHERE id<>@legal";q.Parameters.AddWithValue("@legal",legal);
            }
            if(table=="[dbo].[contracts]"&&excludedDocuments is {Length:>0} docs)
            {
                var names=docs.Select((_,n)=>"@doc"+n).ToArray();
                where=" WHERE id NOT IN("+string.Join(",",names)+")";
                for(int n=0;n<docs.Length;n++)q.Parameters.AddWithValue(names[n],docs[n]);
            }
            if(table=="[dbo].[change_log]"&&auditThrough is long max)
            {
                where=" WHERE id<=@max";q.Parameters.AddWithValue("@max",max);
            }
            q.CommandText="SELECT "+string.Join(",",cols.Select(c=>"CONVERT(varbinary(max),"+Id(c.Name)+")"))+
                " FROM "+table+where+" ORDER BY "+string.Join(",",order.Select(c=>Id(c.Name)));
            using var r=q.ExecuteReader(CommandBehavior.SequentialAccess);using var hash=new MigrationValueHash();long rows=0;
            while(r.Read()){for(int c=0;c<cols.Count;c++)hash.Append(r.IsDBNull(c)?null:r.GetFieldValue<byte[]>(c));rows++;}
            Need(!r.NextResult(),"unexpected native values");tables.Add(table,new(rows,hash.Finish()));
        }
        long audit;
        using(var q=new SqlCommand("SELECT COALESCE(MAX(id),0) FROM dbo.change_log;",conn,tx))
            audit=SqlInteger.RequireInt64(q.ExecuteScalar());
        var journal=ReadJournal(conn,tx);
        tx.Commit();return new(tables,audit,journal,cursor);
    }

    private static Journal[] ReadJournal(SqlConnection conn,SqlTransaction tx)
    {
        using var q=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);
        using var r=q.ExecuteReader();var list=new List<Journal>();
        while(r.Read())
        {
            Need(!r.IsDBNull(5)&&r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1,"non-confirmed journal artifact");
            list.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r[2],r.GetInt32(3),r.GetByte(4),(byte[])r[5],r.IsDBNull(6)?null:(byte[])r[6]));
        }
        Need(!r.NextResult(),"unexpected journal result");return list.ToArray();
    }
    private static bool Same(Journal a,Journal b)=>a.Operation==b.Operation&&a.Session==b.Session&&a.Version==b.Version&&
        a.Outcome==b.Outcome&&a.Fingerprint.SequenceEqual(b.Fingerprint)&&a.Receipt.SequenceEqual(b.Receipt)&&
        (a.Generated is null?b.Generated is null:b.Generated is not null&&a.Generated.SequenceEqual(b.Generated));
    private static void RequireGraph(IReadOnlyDictionary<string,Digest> expected,IReadOnlyDictionary<string,Digest> actual)
    {
        Need(expected.Count==actual.Count&&expected.All(x=>actual.TryGetValue(x.Key,out var value)&&value==x.Value),
            "native business graph differs: "+string.Join(",",expected.Where(x=>!actual.TryGetValue(x.Key,out var value)||value!=x.Value).Select(x=>x.Key)));
    }
    private static void RequireJournal(Journal[] prior,Journal[] current,int additions)
    {
        Need(current.Length==prior.Length+additions&&current.Select(x=>x.Operation).Distinct().Count()==current.Length&&
            prior.All(a=>current.Count(b=>Same(a,b))==1),"prior durable receipt or exact journal count changed");
    }
    private static SqlWriteExecutionResult Confirmed(Journal row,SqlWriteIntent intent,Pin pin)
    {
        Need(row.Operation==intent.OperationId&&row.Session==intent.ClientSessionId&&intent.ProtocolEpoch==pin.Epoch&&
            row.Fingerprint.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&row.Version==SqlWriteReceiptCodec.Version&&row.Outcome==1,
            "wrong exact durable operation");
        var decoded=SqlWriteReceiptCodec.Decode(row.Receipt,intent);
        return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,decoded.Changes){GeneratedIdentity=row.Generated});
    }

    private static Dictionary<string,string> ReadFields(Pin pin,string table,long id)
    {
        Need((table is "agreements" or "contracts")&&id>0,"wrong physical field projection");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);RequireIdentity(conn,tx,pin);
        var cols=new List<string>();
        using(var schema=new SqlCommand("SELECT name FROM sys.columns WHERE object_id=OBJECT_ID(@table,N'U') ORDER BY column_id;",conn,tx))
        {
            schema.Parameters.AddWithValue("@table","dbo."+table);
            using var r=schema.ExecuteReader();while(r.Read())cols.Add(r.GetString(0));
        }
        Need(cols.Count>0,"native row shape absent");
        using var q=new SqlCommand("SELECT "+string.Join(",",cols.Select(c=>"CONVERT(varbinary(max),"+Id(c)+")"))+" FROM dbo."+Id(table)+" WHERE id=@id;",conn,tx);
        q.Parameters.AddWithValue("@id",id);
        using var row=q.ExecuteReader();Need(row.Read(),"exact row absent");
        var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int n=0;n<cols.Count;n++){using var h=new MigrationValueHash();h.Append(row.IsDBNull(n)?null:row.GetFieldValue<byte[]>(n));fields.Add(cols[n],h.Finish());}
        Need(!row.Read()&&!row.NextResult(),"ambiguous native row");row.Close();tx.Commit();return fields;
    }

    private static void RequireFields(Dictionary<string,string> before,Dictionary<string,string> after,params string[] changed)
    {
        Need(before.Count==after.Count&&before.Where(x=>!changed.Contains(x.Key,StringComparer.Ordinal)).All(x=>after.TryGetValue(x.Key,out var h)&&h==x.Value),
            "native row fields outside addressed operation changed");
    }

    private static void RequireEndpoints(Pin pin,long legal,int main,int dop,long? movedLegal=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);RequireIdentity(conn,tx,pin);
        var owner=movedLegal.HasValue?Destination:Source;var expectedLegal=movedLegal??legal;
        using var q=new SqlCommand("""
            SELECT
              (SELECT COUNT(*) FROM dbo.objects WHERE id IN(@source,@destination) AND archived=0 AND DATALENGTH(form)=0 AND DATALENGTH(site_full)=0),
              (SELECT COUNT(*) FROM dbo.agreements WHERE object_id=@source AND id=@old AND archived=0),
              (SELECT COUNT(*) FROM dbo.agreements WHERE object_id=@destination AND id=@new AND archived=0),
              (SELECT COUNT(*) FROM dbo.agreements WHERE object_id IN(@source,@destination)),
              (SELECT COUNT(*) FROM dbo.contracts WHERE object_id IN(@source,@destination)),
              (SELECT COUNT(*) FROM dbo.contracts WHERE id=@main AND object_id=@owner AND agreement_id=@legal AND kind=N'main'
                AND company_id=@company AND locked=0 AND stage_of IS NULL AND stage_no IS NULL AND stage_rest=0 AND base_contract_id IS NULL AND [order]=1),
              (SELECT COUNT(*) FROM dbo.contracts WHERE id=@dop AND object_id=@owner AND agreement_id=@legal AND kind=N'dop'
                AND company_id=@company AND locked=0 AND stage_of IS NULL AND stage_no IS NULL AND stage_rest=0 AND base_contract_id=@main AND [order]=2),
              (SELECT COUNT(*) FROM dbo.contracts WHERE agreement_id IN(@old,@new)),
              (SELECT COUNT(*) FROM dbo.systems WHERE contract_id IN(@main,@dop)),
              (SELECT COUNT(*) FROM dbo.acts WHERE contract_id IN(@main,@dop)),
              (SELECT COUNT(*) FROM dbo.attachments WHERE contract_id IN(@main,@dop)),
              (SELECT COUNT(*) FROM dbo.agreement_migration_links WHERE document_id IN(@main,@dop) OR agreement_id IN(@old,@new)),
              (SELECT COUNT(*) FROM dbo.agreement_files WHERE agreement_id IN(@old,@new)),
              (SELECT COUNT(*) FROM dbo.contracts WHERE base_contract_id=@dop OR stage_of IN(@main,@dop)),
              (SELECT COUNT(*) FROM dbo.access_lists WHERE object_id IN(@source,@destination)),
              (SELECT COUNT(*) FROM dbo.shipments WHERE object_id IN(@source,@destination));
            """,conn,tx);
        foreach(var (name,value) in new (string,long)[]{("@source",Source),("@destination",Destination),("@old",legal),
            ("@new",movedLegal??0),("@main",main),("@dop",dop),("@owner",owner),("@legal",expectedLegal),("@company",Company)})
            q.Parameters.AddWithValue(name,value);
        using var r=q.ExecuteReader();Need(r.Read(),"missing independent endpoint graph");
        var values=Enumerable.Range(0,r.FieldCount).Select(n=>SqlInteger.ReadInt64(r,n)).ToArray();
        Need(values.SequenceEqual(new long[]{2,1,movedLegal.HasValue?1:0,movedLegal.HasValue?2:1,2,1,1,2,0,0,0,0,0,0,0,0})&&
            !r.Read()&&!r.NextResult(),"exact clean MAIN/direct DS owner, legal, references or order differs");
        r.Close();tx.Commit();
    }

    private static void RequireTransferAudit(Pin pin,long baseline,int main,int dop)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);RequireIdentity(conn,tx,pin);
        using var q=new SqlCommand("SELECT entity,entity_id,action,contract_id,object_id FROM dbo.change_log WHERE id>@last ORDER BY id;",conn,tx);
        q.Parameters.AddWithValue("@last",baseline);
        using var r=q.ExecuteReader();var ids=new List<long>();
        while(r.Read())
        {
            var id=SqlInteger.ReadInt64(r,1);
            Need(r.GetString(0)=="contract"&&r.GetString(2)=="move"&&SqlInteger.ReadInt64(r,3)==id&&
                SqlInteger.ReadInt64(r,4)==Destination,"wrong or extra native transfer audit");
            ids.Add(id);
        }
        Need(ids.SequenceEqual(new long[]{main,dop})&&!r.NextResult(),"exact two transfer audit entries required");
        r.Close();tx.Commit();
    }
}
