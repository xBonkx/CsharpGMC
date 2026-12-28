using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Only the specifically reviewed, freshly restored local synthetic database.
// No archive paths are opened or created. Fixture-only pre-guard seed;
// all postinstall changes use the real typed GUID draft route.
internal static class RuntimeGuidLetterMetadataChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_LetterGuid_20261225";
    private static readonly Guid DatabaseId=Guid.Parse("863d5b11-42e6-49aa-81c6-3eae65362b96");
    private static readonly Guid LetterId=Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9100");
    private static readonly Guid[] Files=[
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9101"),
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9102"),
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9103")];
    private const int Owner=4,Document=4;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("GUID_LETTER_METADATA: "+why);
    }
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)
        ??throw new InvalidOperationException("Missing "+name);
    private static string ExactConnection()=>ExactConnection(Database,DatabaseId);
    private static string ExactConnection(string database,Guid databaseId)
    {
        Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==databaseId,
            "exact disposable copy approval and GUID required");
        string cs=Env("GMC_SMETA_SQL_CONNECTION");
        var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,database,databaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);
        return cs;
    }
    private static string Json(LetterDocument document)=>JsonSerializer.Serialize(document,LettersRules.Json);
    internal static int Seed()=>SeedCore(open:false);
    internal static int SeedOpen()=>SeedCore(open:true);
    internal static int SeedHeader()=>SeedCore(open:false,header:true);
    private static int SeedCore(bool open,bool header=false)
    {
        try
        {
            // The schema32 pre-runtime fixture intentionally cannot use the
            // legacy SqlServerDatabase.Open. Seed only these known synthetic
            // IDs as an installer prerequisite; never change its schema or
            // bypass an installed runtime guard. Verify in the SAME tx.
            bool historyOnly=RuntimeGuidLetterHistoryUiChecks.ReadOnlyMode;
            Need((!open||!header)&&(!historyOnly||header),"one reviewed fixture only");
            string database=historyOnly?RuntimeGuidLetterHistoryUiChecks.ReadOnlyDatabase:header?RuntimeGuidLetterHeaderUIChecks.SelectedDatabase:open?RuntimeGuidLetterOpenReadOnlyChecks.SelectedSeedDatabase:Database;
            Guid databaseId=historyOnly?RuntimeGuidLetterHistoryUiChecks.ReadOnlyDatabaseId:header?RuntimeGuidLetterHeaderUIChecks.SelectedDatabaseId:open?RuntimeGuidLetterOpenReadOnlyChecks.SelectedSeedDatabaseId:DatabaseId;
            string cs=ExactConnection(database,databaseId);
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,database,databaseId);
            using var conn=new SqlConnection(target.ConnectionString);conn.Open();
            using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
            target.RequireIdentity(conn,tx);
            var letter=new LetterDocument{Id=LetterId,ObjectId=Owner,ContractId=Document,Date="25.12.2026",
                NumberAuto=false,Number=historyOnly?"S01-GUID-READONLY-HISTORY-25122026":header?"S01-GUID-HEADER-25122026":open?"S01-GUID-OPEN-25122026":"S01-GUID-METADATA-25122026",
                Subject=historyOnly?"S01 synthetic read-only history current":header?"S01 synthetic header only":open?"S01 synthetic open only":"S01 synthetic metadata only",
                Recipient="S01 QA recipient",Sender="S01 QA sender",Body="S01 QA body",Signer="S01 QA signer"};
            if(historyOnly&&RuntimeGuidLetterHistoryUiChecks.ReadOnlyPreviewMode)letter.Body=RuntimeGuidLetterHistoryUiChecks.ReadOnlyPreviewBody;
            if(historyOnly&&RuntimeGuidLetterHistoryUiChecks.ReadOnlyScanPreviewMode)letter.UseScan=true;
            using(var cmd=new SqlCommand("""
                SELECT CASE WHEN OBJECT_ID(N'dbo.gmc_write_adapters',N'U') IS NULL
                  AND OBJECT_ID(N'dbo.gmc_write_operations',N'U') IS NULL
                  AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letters WITH(TABLOCKX,HOLDLOCK))
                  AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_files WITH(TABLOCKX,HOLDLOCK))
                  AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_history WITH(TABLOCKX,HOLDLOCK))
                  AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_releases WITH(TABLOCKX,HOLDLOCK))
                  AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_sending WITH(TABLOCKX,HOLDLOCK))
                  THEN 1 ELSE 0 END;
                SELECT o.name,a.id,a.number,a.agreement_date,a.customer_full,a.cust_org,
                       c.kind,c.name,c.annex_number,c.number
                FROM dbo.objects o WITH(HOLDLOCK)
                JOIN dbo.contracts c WITH(HOLDLOCK) ON c.object_id=o.id
                JOIN dbo.agreements a WITH(HOLDLOCK) ON a.id=c.agreement_id AND a.object_id=o.id
                WHERE o.id=4 AND o.archived=0 AND c.id=4 AND c.kind=N'main'
                  AND c.stage_of IS NULL AND c.stage_rest=0 AND a.archived=0;
                """,conn,tx))
            using(var r=cmd.ExecuteReader())
            {
                Need(r.Read()&&r.GetInt32(0)==1&&!r.Read()&&r.NextResult()&&r.Read(),
                    "not fresh pre-guard archive or exact active main");
                string Text(int i)=>r.IsDBNull(i)?"":Convert.ToString(r.GetValue(i),System.Globalization.CultureInfo.InvariantCulture)??"";
                letter.Object=Text(0);
                string date=r.IsDBNull(3)?"":r.GetDateTime(3).ToString("dd.MM.yyyy",System.Globalization.CultureInfo.InvariantCulture);
                LetterContext.ApplyAgreementSnapshot(letter,Convert.ToInt64(r.GetValue(1)),Text(2),date,
                    Text(4),Text(5),Text(6),Text(7),Text(8),Text(9),useAgreementRecipient:false);
                Need(letter.AgreementId is >0&&!r.Read()&&!r.NextResult(),"ambiguous active owner");
            }
            // Reuse the pre-runtime checked seed: a company-picker fixture
            // changes only four synthetic display literals of the known id 1.
            // All root/child and company seeds share this one transaction;
            // no running runtime or existing archive can enter this branch.
            if(header && RuntimeGuidLetterHeaderUIChecks.CompanyPicker)
            {
                using var company=new SqlCommand("""
                    IF EXISTS(SELECT 1 FROM dbo.companies WITH(UPDLOCK,HOLDLOCK)
                        WHERE name=N'S01 QA picker company')
                        THROW 51000,'Company picker fixture already seeded',1;
                    UPDATE dbo.companies SET name=N'S01 QA picker company',
                        legal_full=N'S01 synthetic full company for picker',
                        signer_post=N'S01 QA director',signer_name=N'S01 QA signer B' WHERE id=1;
                    IF @@ROWCOUNT<>1 THROW 51000,'Missing exact company picker row',1;
                    SELECT COUNT(*) FROM dbo.companies WHERE id=1 AND name=N'S01 QA picker company'
                        AND legal_full=N'S01 synthetic full company for picker'
                        AND signer_post=N'S01 QA director' AND signer_name=N'S01 QA signer B';
                    """,conn,tx);
                Need(Convert.ToInt32(company.ExecuteScalar())==1,"synthetic company picker postimage mismatch");
            }
            bool scanPreview=header&&RuntimeGuidLetterHeaderUIChecks.ScanPreviewHistory;
            for(int i=0;i<Files.Length;i++)
            {
                var file=new LetterAttachment{Id=Files[i],Title=i==0?"  A  ":i==1?"B":"C",
                    Path="files/"+Files[i].ToString("N")+".pdf",Pages=i+1,
                    Sha256=open?RuntimeGuidLetterOpenReadOnlyChecks.ExpectedHashes[i]:new string("ABC"[i],64),Included=i!=1};
                if(scanPreview&&i<2)
                {
                    file.Kind="Скан письма";file.Pages=1;file.Sha256=RuntimeGuidLetterHeaderUIChecks.ScanPreviewHashes[i];
                    using var held=GmcSmeta.App.LettersArchive.OpenExistingVerifiedAttachment(RuntimeGuidLetterHeaderUIChecks.ScanPreviewArchive,file);
                    // The pinned local synthetic input is a real one-page PDF.
                    using var pdf=PdfSharp.Pdf.IO.PdfReader.Open(held.RequireCurrent(RuntimeGuidLetterHeaderUIChecks.ScanPreviewArchive,file),PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                    Need(pdf.PageCount==1,"synthetic scan PDF page count mismatch");
                }
                if(historyOnly&&(RuntimeGuidLetterHistoryUiChecks.ReadOnlyOpenMode||RuntimeGuidLetterHistoryUiChecks.ReadOnlyScanPreviewMode)&&i<2)
                {
                    bool scan=RuntimeGuidLetterHistoryUiChecks.ReadOnlyScanPreviewMode;
                    string archive=scan?RuntimeGuidLetterHistoryUiChecks.ReadOnlyScanPreviewArchive:RuntimeGuidLetterHistoryUiChecks.ReadOnlyOpenArchive;
                    if(scan)file.Kind="Скан письма";
                    file.Pages=1;file.Sha256=RuntimeGuidLetterHistoryUiChecks.ReadOnlyOpenHashes[i];
                    using var held=GmcSmeta.App.LettersArchive.OpenExistingVerifiedAttachment(archive,file);
                    using var pdf=PdfSharp.Pdf.IO.PdfReader.Open(held.RequireCurrent(archive,file),PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                    Need(pdf.PageCount==1,"synthetic read-only original PDF page count mismatch");
                }
                letter.Files.Add(file);
            }
            LettersRules.Validate(letter);
            string raw=Json(letter);DateTime day=LettersRules.ParseDate(letter.Date);
            int revision=historyOnly?4:1;
            var versionRaw=Enumerable.Range(1,revision).Select(v=>historyOnly?RuntimeGuidLetterHistoryUiChecks.ReadOnlyHistoryRaw(letter,v):raw).ToArray();
            using(var root=new SqlCommand("""
                INSERT dbo.gmc_letters(id,outgoing_number,letter_date,subject,object_name,recipient,status,payload_json,revision)
                VALUES(@id,@number,@date,@subject,@object,@recipient,@status,@json,@revision);
                """,conn,tx))
            {
                root.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=LetterId;
                root.Parameters.Add("@number",SqlDbType.NVarChar,128).Value=letter.Number;
                root.Parameters.Add("@date",SqlDbType.Date).Value=day;
                root.Parameters.Add("@subject",SqlDbType.NVarChar,400).Value=letter.Subject;
                root.Parameters.Add("@object",SqlDbType.NVarChar,400).Value=letter.Object;
                root.Parameters.Add("@recipient",SqlDbType.NVarChar,4000).Value=letter.Recipient;
                root.Parameters.Add("@status",SqlDbType.NVarChar,20).Value=letter.Status;
                root.Parameters.Add("@json",SqlDbType.NVarChar,-1).Value=raw;
                root.Parameters.Add("@revision",SqlDbType.BigInt).Value=(long)revision;
                Need(root.ExecuteNonQuery()==1,"synthetic root insert count");
            }
            var historyIds=new List<long>(revision);
            // Read-only QA history consists of four original pre-runtime
            // synthetic snapshots, not fabricated runtime operation receipts.
            using(var history=new SqlCommand("""
                INSERT dbo.gmc_letter_history(letter_id,revision,payload_json)
                OUTPUT inserted.id VALUES(@id,@revision,@json);
                """,conn,tx))
            {
                history.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=LetterId;
                var historyRevision=history.Parameters.Add("@revision",SqlDbType.BigInt);
                var payload=history.Parameters.Add("@json",SqlDbType.NVarChar,-1);
                for(int i=0;i<revision;i++)
                {
                    historyRevision.Value=(long)i+1;payload.Value=versionRaw[i];
                    var historyId=Convert.ToInt64(history.ExecuteScalar());
                    Need(historyId>0&&!historyIds.Contains(historyId),"synthetic history identity missing");historyIds.Add(historyId);
                }
            }
            for(int i=0;i<letter.Files.Count;i++)
            {
                var file=letter.Files[i];
                using var insert=new SqlCommand("""
                    INSERT dbo.gmc_letter_files(id,letter_id,title,kind,relative_path,pages,sha256,included,position)
                    VALUES(@id,@letter,@title,@kind,@path,@pages,@hash,@included,@position);
                    """,conn,tx);
                insert.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=file.Id;
                insert.Parameters.Add("@letter",SqlDbType.UniqueIdentifier).Value=LetterId;
                insert.Parameters.Add("@title",SqlDbType.NVarChar,255).Value=file.Title;
                insert.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=file.Kind;
                insert.Parameters.Add("@path",SqlDbType.NVarChar,450).Value=file.Path;
                insert.Parameters.Add("@pages",SqlDbType.Int).Value=file.Pages;
                insert.Parameters.Add("@hash",SqlDbType.Char,64).Value=file.Sha256;
                insert.Parameters.Add("@included",SqlDbType.Bit).Value=file.Included;
                insert.Parameters.Add("@position",SqlDbType.Int).Value=i;
                Need(insert.ExecuteNonQuery()==1,"synthetic file insert count");
            }
            using(var verify=new SqlCommand("""
                SELECT id,outgoing_number,letter_date,subject,object_name,recipient,status,payload_json,revision
                FROM dbo.gmc_letters;
                SELECT id,letter_id,revision,payload_json FROM dbo.gmc_letter_history ORDER BY revision,id;
                SELECT id,letter_id,title,kind,relative_path,pages,sha256,included,position
                FROM dbo.gmc_letter_files ORDER BY position,id;
                SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_releases)
                  AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_sending)
                  AND OBJECT_ID(N'dbo.gmc_write_adapters',N'U') IS NULL
                  AND OBJECT_ID(N'dbo.gmc_write_operations',N'U') IS NULL THEN 1 ELSE 0 END;
                """,conn,tx))
            using(var r=verify.ExecuteReader())
            {
                Need(r.Read()&&r.GetGuid(0)==LetterId&&r.GetString(1)==letter.Number&&r.GetDateTime(2)==day&&
                    r.GetString(3)==letter.Subject&&r.GetString(4)==letter.Object&&r.GetString(5)==letter.Recipient&&
                    r.GetString(6)==letter.Status&&r.GetString(7)==raw&&r.GetInt64(8)==revision&&!r.Read()&&r.NextResult(),
                    "synthetic root native postimage mismatch");
                for(int i=0;i<revision;i++)Need(r.Read()&&r.GetInt64(0)==historyIds[i]&&r.GetGuid(1)==LetterId&&r.GetInt64(2)==i+1&&
                    r.GetString(3)==versionRaw[i],"synthetic history postimage mismatch");
                Need(!r.Read()&&r.NextResult(),"unexpected synthetic history rows");
                for(int i=0;i<letter.Files.Count;i++)
                {
                    var file=letter.Files[i];
                    Need(r.Read()&&r.GetGuid(0)==file.Id&&r.GetGuid(1)==LetterId&&r.GetString(2)==file.Title&&
                        r.GetString(3)==file.Kind&&r.GetString(4)==file.Path&&r.GetInt32(5)==file.Pages&&
                        r.GetString(6)==file.Sha256&&r.GetBoolean(7)==file.Included&&r.GetInt32(8)==i,
                        "synthetic native GUID file metadata mismatch");
                }
                Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetInt32(0)==1&&!r.Read()&&!r.NextResult(),
                    "unexpected file/sending/release or runtime data");
            }
            tx.Commit(); // caller must reconcile an unknown COMMIT; never retry
            Console.WriteLine($"GUID_LETTER_SEED letter={LetterId:D} owner={Owner} document={Document} files=3 revision={revision} history={string.Join(',',historyIds)}");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }

    internal static int Run()
    {
        try
        {
            string cs=ExactConnection(),deployment=Env("GMC_COST_DEPLOYMENT");
            var epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default,
                SqlRuntimeSecurity.GuidContractVersion).GetAwaiter().GetResult();
            Need(SqlRuntimeAdmission.GuidReaderReady&&lease.Objects.Any(o=>o.Id==Owner&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==Owner&&d.Kind=="main"&&!d.IsStage&&!d.StageRest),
                "exact active GUID runtime main required");
            SqlServerLetters.DraftBasis ReadCard(SqlWriteFeedCursor floor)
            {
                var headers=SqlServerLetters.ObjectHeadersAsync(cs,lease.Nonce,floor,Owner,default,Document).GetAwaiter().GetResult();
                Need(!headers.More&&headers.Headers.Count==1&&headers.Headers[0].Key?.LetterId==LetterId,"unexpected archive contents");
                var card=SqlServerLetters.ObjectLetterCardAsync(cs,lease.Nonce,headers.Cursor,headers.Headers[0],default).GetAwaiter().GetResult();
                var basis=card.Draft??throw new InvalidOperationException("Actual card is read-only");
                Need(basis.FileMetadataReady&&basis.FileOrderReady&&basis.Key.BoundObject==Owner&&
                    basis.Key.BoundContract==Document&&basis.Cursor.IsCompletedContinuationOf(floor),"native scoped metadata/order proof missing");
                return basis;
            }
            var basis=ReadCard(lease.Cursor);
            var seed=basis.Document();string original=basis.Raw;
            Need(basis.Key.Revision==1&&basis.History.Count==1&&seed.Files.Select(f=>f.Id).SequenceEqual(Files)&&
                seed.Files[0].Title=="  A  "&&seed.Files[0].Included&&!seed.Files[1].Included&&seed.Files[2].Included,
                "fixture was already edited; no replay");
            var session=Guid.NewGuid();var operations=new HashSet<Guid>();

            SqlServerLetters.DraftCommand.Confirmed Submit(SqlServerLetters.DraftCommand command,LetterDocument expected)
            {
                var prior=basis;
                var before=prior.Document();var expectedFiles=new List<(SqlWriteTarget Target,object Before,object After)>();
                for(int i=0;i<before.Files.Count;i++)
                {
                    var file=before.Files[i];int next=expected.Files.FindIndex(f=>f.Id==file.Id);
                    Need(next>=0,"unexpected file deletion");
                    var desired=expected.Files[next];
                    if(file.Title!=desired.Title)expectedFiles.Add((new(SqlWriteEntity.LetterFile,file.Id,"title"),file.Title,desired.Title));
                    if(file.Included!=desired.Included)expectedFiles.Add((new(SqlWriteEntity.LetterFile,file.Id,"included"),file.Included,desired.Included));
                    if(next!=i)expectedFiles.Add((new(SqlWriteEntity.LetterFile,file.Id,"position"),i,next));
                }
                Need(expectedFiles.Count is 1 or 2&&operations.Add(command.Intent.OperationId),"unexpected file intent");
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                var result=SqlWriteExecutor.ExecutePrepared(cs,prepared);
                Need(SqlWriteReceipt.IsConfirmed(session,command.Intent,result)&&result.Receipt is not null,
                    "actual command not confirmed; no retry");
                var receipt=result.Receipt!;
                Need(receipt.Changes.Count==expectedFiles.Count+2&&expectedFiles.All(e=>
                    receipt.Changes.Count(c=>c.Target==e.Target&&c.Before.MatchesNative(e.Before)&&c.After.MatchesNative(e.After))==1),
                    "actual GUID file receipt did not match owned edit");
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
                using(var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn))
                {
                    sql.Parameters.AddWithValue("@op",command.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
                    using var r=sql.ExecuteReader();
                    Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint))&&
                        r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&!r.IsDBNull(4)&&
                        SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),command.Intent).Changes.SequenceEqual(receipt.Changes)&&
                        ((byte[])r.GetValue(4)).SequenceEqual(receipt.GeneratedIdentity!)&&!r.Read(),"actual GUID journal mismatch");
                }
                var confirmed=command.ReadConfirmedAsync(cs,result,session,default).GetAwaiter().GetResult();
                basis=ReadCard(prior.Cursor);
                // Current card reader independently validates raw native
                // attachment columns, exact ordered IDs and history hash.
                Need(confirmed.Basis.SameImage(basis)&&basis.Key.Revision==prior.Key.Revision+1&&
                    basis.History.Count==prior.History.Count+1&&basis.History.Take(prior.History.Count).SequenceEqual(prior.History)&&
                    basis.History[^1].Id==confirmed.HistoryId&&Json(basis.Document())==Json(expected),
                    "native metadata, immutable fields or history mismatch");
                return confirmed;
            }

            foreach(var (label,edit) in new (string,Action<LetterDocument>)[]
            {
                ("rename",d=>d.Files[0].Title="S01 renamed"),
                ("toggle",d=>d.Files[1].Included=!d.Files[1].Included),
                ("down",d=>(d.Files[0],d.Files[1])=(d.Files[1],d.Files[0])),
                ("up",d=>(d.Files[1],d.Files[2])=(d.Files[2],d.Files[1]))
            })
            {
                var old=basis.Document();var desired=basis.Document();edit(desired);
                var cmd=SqlServerLetters.DraftCommand.Create(basis,desired,Guid.NewGuid(),session)
                    ??throw new InvalidOperationException("No actual GUID metadata command");
                var saved=Submit(cmd,desired);
                var undone=Submit(saved.Command.CreateInverse(session,saved,Guid.NewGuid()),old);
                var redone=Submit(undone.Command.CreateInverse(session,undone,Guid.NewGuid()),desired);
                Submit(redone.Command.CreateInverse(session,redone,Guid.NewGuid()),old);
                Need(basis.Raw==original,"own inverse did not restore exact payload");
                Console.WriteLine($"GUID_LETTER_METADATA_NATIVE operation={label} own_forward_undo_redo_restore=True");
            }
            Need(operations.Count==16&&basis.History.Count==17&&basis.Raw==original,"unexpected final receipt/history sequence");
            Console.WriteLine("GUID_LETTER_METADATA_NATIVE_RESULT operations=16 exact_native=True restored=True live_ui_buttons=False");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
