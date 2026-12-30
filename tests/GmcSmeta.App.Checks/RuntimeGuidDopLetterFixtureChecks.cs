using System.Data;
using System.IO;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Letter=GmcSmeta.App.Checks.RuntimeGuidLetterCreateUiChecks;

namespace GmcSmeta.App.Checks;

// Native fixture preparation only: reuse the already accepted first-empty-DS
// typed writer exactly once. No direct INSERT, assumed identity, legacy save,
// WPF, or automatic retry. Phase B separately drives real document letters UI.
internal static class RuntimeGuidDopLetterFixtureChecks
{
    internal const string Root=@"D:\GMC-S01-Dot-Cache-20261226\letter-create-dop-fixture-3012-v4";
    internal const string Database="GmcSmetaPilot_Test_Dot_LetterCreateDop_20261230V4";
    internal static readonly Guid DatabaseId=Guid.Parse("30e96906-3c2d-4fdc-8c23-2563af9be6b4");
    private const int Owner=20020,Parent=30074,Peer=30075,Legal=12,Company=1;
    private const string Number="S01-QA-LETTER-DOP-V4",Date="30.12.2026",Name="S-01 QA FirstDraft DOP V4";
    internal static bool LetterRequested=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_DOP_LETTER")=="1";
    private static string Attempt=>Path.Combine(Root,"typed-dop-attempt.json");
    private static string ProofPath=>Path.Combine(Root,"typed-dop-baseline.json");
    private sealed record Pin(string Connection,string Deployment,Guid Epoch);
    private sealed record Audit(long Count,string Hash,long OwnCreated);
    private sealed record Baseline(int Document,string Deployment,Guid Epoch,Letter.Journal Receipt,string[] Fixed,string[] Aux,string NativeDopDigest,Audit Audit);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("LETTER_DOP_FIXTURE: "+why);}
    private static string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
    private static JsonDocument ReadResult(string file)=>JsonDocument.Parse(File.ReadLines(file).Single(s=>s.TrimStart().StartsWith("{",StringComparison.Ordinal)));
    private static string Text(JsonElement e,string n)=>e.GetProperty(n).GetString()??"";
    private static Pin ReadPin(string connection)
    {
        Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId&&Environment.MachineName=="WIN-03810OJ4GLM","exact disposable V4 approval required");
        using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"approved-target.json")));
        var c=config.RootElement;
        Need(Text(c,"Database")==Database&&Guid.Parse(Text(c,"DatabaseGuid"))==DatabaseId&&Text(c,"Server")==Environment.MachineName&&
            Text(c,"ConnectionString")==connection,"wrong approved V4 target");
        using var install=ReadResult(Path.Combine(Root,"install-result.log"));
        var i=install.RootElement;var deployment=Text(i,"Deployment");var epoch=Guid.Parse(Text(i,"Epoch"));
        Need(Text(i,"Database")==Database&&Guid.Parse(Text(i,"DatabaseGuid"))==DatabaseId&&Text(i,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&
            i.GetProperty("ContractVersion").GetInt32()==SqlRuntimeSecurity.GuidContractVersion&&i.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean()&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment)&&deployment==Env("GMC_COST_DEPLOYMENT")&&
            epoch!=Guid.Empty&&epoch==Guid.Parse(Env("GMC_COST_EPOCH")),"wrong exact V4 installed generation");
        // Both explicit optional activations must be recorded before fixture writes or letter UI.
        foreach(var (file,operation) in new[]{("dop-activation-result.log","--enable-empty-dop"),("activation-result.log","--enable-letter-draft-create")})
        {
            using var result=ReadResult(Path.Combine(Root,file));var a=result.RootElement;
            Need(Text(a,"Database")==Database&&Text(a,"Operation")==operation&&
                (Text(a,"Status")=="ADAPTER_ENABLED" || operation=="--enable-empty-dop"&&Text(a,"Status")=="ADAPTER_ALREADY_ENABLED"),
                "missing first confirmed optional activation "+operation);
        }
        var target=new SqlRuntimeInstallTarget(connection,Environment.MachineName,Database,DatabaseId);
        using var check=new SqlConnection(target.ConnectionString);check.Open();target.RequireIdentity(check);
        return new(connection,deployment,epoch);
    }

    private static void NeedDonors(Letter.Native n,int journal)
    {
        Need(n.Fixed.SequenceEqual(Letter.Fixed)&&n.Letters==1&&n.History==1&&n.Files==3&&
            n.Releases==0&&n.Sending==0&&n.Journal.Length==journal,"original donors/letter graph mismatch");
    }

    // Independent exact native root/relationships and genuinely empty child sets,
    // plus signatures on untouched linked peers. An extra DS or stage is refused.
    private static string CheckDop(string cs,string deployment,int id)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT c.kind,c.object_id,c.base_contract_id,c.agreement_id,c.company_id,c.[order],c.name,c.number,c.[date],
                c.vat_rate,c.locked,c.stage_of,c.stage_no,c.stage_rest,c.annex_number,
                (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=c.id),
                (SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=c.id),
                (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE base_contract_id=@parent OR stage_of=@parent),
                (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE agreement_id=@legal AND object_id=@owner),
                (SELECT COUNT_BIG(*) FROM dbo.contracts),
                CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.contracts WHERE id=@id FOR JSON PATH,INCLUDE_NULL_VALUES)),2)
            FROM dbo.contracts c WHERE c.id=@id;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@id",(long)id);cmd.Parameters.AddWithValue("@parent",(long)Parent);
        cmd.Parameters.AddWithValue("@legal",(long)Legal);cmd.Parameters.AddWithValue("@owner",(long)Owner);
        using var r=cmd.ExecuteReader();
        long L(int i)=>Convert.ToInt64(r.GetValue(i),CultureInfo.InvariantCulture);
        Need(r.Read()&&r.GetString(0)=="dop"&&L(1)==Owner&&L(2)==Parent&&L(3)==Legal&&L(4)==Company&&L(5)==3&&
            r.GetString(6)==Name&&r.GetString(7)==Number&&r.GetString(8)==Date&&r.GetDouble(9)==5d&&!r.GetBoolean(10)&&
            r.IsDBNull(11)&&r.IsDBNull(12)&&!r.GetBoolean(13)&&r.GetString(14)==""&&L(15)==0&&L(16)==0&&L(17)==1&&L(18)==3&&L(19)==54,
            "actual new empty DOP owner/header/membership differs");
        var digest=r.GetString(20);Need(!r.Read()&&!r.NextResult(),"ambiguous native DOP root");r.Close();tx.Commit();return digest;
    }

    // These are controls outside the new document itself. They remain byte-exact,
    // while the only expected audit change is one existing typed create entry.
    private static string[] Aux(string cs,string deployment)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.objects ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.companies ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.tags ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.systems ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.positions ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.acts ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.act_lines ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.agreement_files ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.agreement_migration_links ORDER BY document_id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.procurement ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              (SELECT COUNT_BIG(*) FROM dbo.objects),
              (SELECT COUNT_BIG(*) FROM dbo.companies),
              (SELECT COUNT_BIG(*) FROM dbo.tags),
              (SELECT COUNT_BIG(*) FROM dbo.systems),
              (SELECT COUNT_BIG(*) FROM dbo.positions),
              (SELECT COUNT_BIG(*) FROM dbo.acts),
              (SELECT COUNT_BIG(*) FROM dbo.act_lines),
              (SELECT COUNT_BIG(*) FROM dbo.agreement_files),
              (SELECT COUNT_BIG(*) FROM dbo.agreement_migration_links),
              (SELECT COUNT_BIG(*) FROM dbo.procurement);
            """,conn,tx);
        using var r=cmd.ExecuteReader();Need(r.Read(),"missing auxiliary projection");
        // Scalar FOR JSON can be SQL NULL on an empty set. Pin both the
        // exact canonical empty bytes and the native count; a nonempty
        // table must never be treated as an empty projection.
        var empty=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes("[]")));
        var result=Enumerable.Range(0,10).Select(i=>
        {
            var hash=r.GetString(i);var count=r.GetInt64(10+i);
            Need(count>=0&&hash.Length==64&&(count==0)==(hash==empty),"aux hash/count mismatch");
            return hash+":"+count.ToString(CultureInfo.InvariantCulture);
        }).ToArray();
        Need(!r.Read()&&!r.NextResult(),"unexpected auxiliary projection");r.Close();tx.Commit();return result;
    }

    private static Audit ReadAudit(string cs,string deployment,int? exclude)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.change_log),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.change_log
                WHERE @id IS NULL OR contract_id IS NULL OR contract_id<>@id ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@id AND entity_id=@id AND object_id=@owner
                AND entity=N'contract' AND action=N'create');
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=(object?)exclude??DBNull.Value;
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=Owner;
        using var r=cmd.ExecuteReader();Need(r.Read(),"missing audit snapshot");
        var audit=new Audit(r.GetInt64(0),r.GetString(1),r.GetInt64(2));
        Need(!r.Read()&&!r.NextResult(),"unexpected audit snapshot");r.Close();tx.Commit();return audit;
    }

    internal static int Prepare()
    {
        try
        {
            Need(!LetterRequested&&!File.Exists(Attempt)&&!File.Exists(ProofPath),"never replay typed DOP preparation");
            var pin=ReadPin(Env("GMC_SMETA_SQL_CONNECTION"));
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(pin.Connection,pin.Deployment,pin.Epoch,
                default,SqlRuntimeSecurity.GuidContractVersion).GetAwaiter().GetResult();
            Need(SqlRuntimeAdmission.GuidReaderReady&&lease.Cursor.ProtocolEpoch==pin.Epoch,"unadmitted GUID startup");
            var parent=lease.Documents.Single(d=>d.Id==Parent);
            var folder=lease.Objects.Single(o=>o.Id==Owner);
            Need(SqlEmptyDopCreateCommand.SupportsParent(parent)&&parent.ObjectId==Owner&&parent.CompanyId==Company&&
                parent.LegalIdentity?.AgreementId==Legal&&parent.Positions==6&&!folder.Archived&&
                !lease.Documents.Any(d=>d.BaseContractId==Parent||d.StageOf==Parent),"exact previous accepted parent changed");
            var basis=SqlEmptyDopCreateCommand.CaptureAsync(pin.Connection,pin.Deployment,parent,lease.Cursor).GetAwaiter().GetResult();
            Need(basis.Folder.Members.SequenceEqual([new SqlEmptyKpCreateCommand.Member(Parent,1,Company),new(Peer,2,Company)])&&
                basis.Card.Target.Id==Legal&&basis.Card.Company.Id==Company&&basis.Card.Company.VatRate==5m&&
                basis.LegalMembers.SequenceEqual(new long[]{Parent,Peer}),"expected first DOP membership differs");
            NeedDonors(Letter.Read(pin.Connection,pin.Deployment,null),0);
            var aux=Aux(pin.Connection,pin.Deployment);
            var auditBefore=ReadAudit(pin.Connection,pin.Deployment,null);
            var input=new SqlServerWorkspace.NewContractData("dop",Number,Date,Name,Company,Parent);
            var session=Guid.NewGuid();var operation=Guid.NewGuid();
            var cmd=new SqlEmptyDopCreateCommand(pin.Deployment,basis,input,operation,session);
            var prepared=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
            using(var mark=new FileStream(Attempt,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(mark,new{Database,DatabaseId,pin.Deployment,pin.Epoch,Operation=operation,Session=session});
            // Only a positively confirmed result advances the test. A non-ACK
            // case leaves the attempt marker and no phase-B proof; inspect only.
            var result=SqlWriteExecutor.ExecutePrepared(pin.Connection,prepared);
            _=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,result);
            var published=cmd.ReadConfirmedAsync(pin.Connection,session,result).GetAwaiter().GetResult();
            Need(!published.Superseded&&published.Id>0&&published.Id<=int.MaxValue&&
                published.Cursor.IsCompletedContinuationOf(lease.Cursor),"confirmed typed DOP cannot be published");
            var id=checked((int)published.Id);
            var fixedNative=Letter.Read(pin.Connection,pin.Deployment,null,id);
            NeedDonors(fixedNative,1);
            var journal=fixedNative.Journal.Single();
            Need(journal.Operation==operation&&journal.Session==session,"wrong native setup receipt");
            _=Letter.Receipt(journal,cmd.Intent,pin.Deployment,id);
            var digest=CheckDop(pin.Connection,pin.Deployment,id);
            var all=Letter.Read(pin.Connection,pin.Deployment,null);
            var auditAfter=ReadAudit(pin.Connection,pin.Deployment,id);
            Need(auditAfter.Count==auditBefore.Count+1&&auditAfter.Hash==auditBefore.Hash&&auditAfter.OwnCreated==1,
                "exact typed DOP audit append differs");
            var wholeAudit=ReadAudit(pin.Connection,pin.Deployment,null);
            Need(all.Fixed.Take(5).SequenceEqual(Letter.Fixed.Take(5))&&all.Journal.Length==1&&
                Letter.SameJournal(all.Journal[0],journal)&&Aux(pin.Connection,pin.Deployment).SequenceEqual(aux),
                "typed setup changed protected originals");
            using(var proof=new FileStream(ProofPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(proof,new Baseline(id,pin.Deployment,pin.Epoch,journal,all.Fixed,aux,digest,wholeAudit));
            Console.WriteLine($"LETTER_DOP_FIXTURE_RESULT J1 exact_typed=true document={id} parent={Parent} legal={Legal} owner={Owner} generated_receipt=true old_graph_exact=true no_wpf=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }

    // Called before the letter startup lease; do not make SQL writes here.
    // The following live startup and NativeExact verify this retained receipt
    // and fixed owner image against native SQL again before opening a menu.
    internal static Letter.Scenario LoadScenario(string cs)
    {
        Need(LetterRequested&&File.Exists(Attempt)&&File.Exists(ProofPath),"exact prior typed DOP receipt required");
        var pin=ReadPin(cs);
        var proof=JsonSerializer.Deserialize<Baseline>(File.ReadAllText(ProofPath))??throw new InvalidDataException("missing V4 proof");
        using var attempt=JsonDocument.Parse(File.ReadAllText(Attempt));var a=attempt.RootElement;
        Need(Text(a,"Database")==Database&&Guid.Parse(Text(a,"DatabaseId"))==DatabaseId&&Text(a,"Deployment")==pin.Deployment&&
            Guid.Parse(Text(a,"Epoch"))==pin.Epoch&&Guid.Parse(Text(a,"Operation"))==proof.Receipt.Operation&&
            Guid.Parse(Text(a,"Session"))==proof.Receipt.Session,"typed preparation marker and receipt differ");
        Need(proof.Deployment==pin.Deployment&&proof.Epoch==pin.Epoch&&proof.Document>0&&
            proof.Receipt.Version==SqlWriteReceiptCodec.Version&&proof.Receipt.Outcome==1&&proof.Fixed.Length==6&&
            proof.Fixed.Take(5).SequenceEqual(Letter.Fixed.Take(5))&&proof.Aux.Length==10,"wrong typed V4 proof");
        var identity=new SqlWriteGeneratedIds.RequestIdentity(proof.Receipt.Operation,proof.Receipt.Session,pin.Epoch,
            Convert.ToHexString(proof.Receipt.Fingerprint));
        Need(SqlWriteGeneratedIds.Decode(proof.Receipt.Generated,identity,pin.Deployment,1).Single()==proof.Document,
            "proof generated DOP ID differs");
        return new(Database,DatabaseId,pin.Deployment,pin.Epoch,Owner,proof.Document,Legal,"dop",Parent,
            Path.Combine(Root,"isolated-wpf-profile"),"S-01 QA FirstDraft DOP V4 letter",proof.Fixed,[proof.Receipt]);
    }

    internal static void RequireAuxiliaryUnchanged(string cs,Letter.Scenario scenario)
    {
        Need(scenario.Kind=="dop"&&scenario.DatabaseId==DatabaseId&&scenario.Prior.Length==1,"wrong DOP-only check");
        var proof=JsonSerializer.Deserialize<Baseline>(File.ReadAllText(ProofPath))??throw new InvalidDataException("missing V4 proof");
        Need(proof.Document==scenario.Document&&proof.Deployment==scenario.Deployment&&proof.Epoch==scenario.Epoch&&
            Letter.SameJournal(proof.Receipt,scenario.Prior[0])&&
            CheckDop(cs,scenario.Deployment,scenario.Document)==proof.NativeDopDigest&&
            Aux(cs,scenario.Deployment).SequenceEqual(proof.Aux)&&
            ReadAudit(cs,scenario.Deployment,null)==proof.Audit,"native DOP root/peer graph changed");
    }
}
