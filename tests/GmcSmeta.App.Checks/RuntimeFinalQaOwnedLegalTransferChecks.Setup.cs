using System.Data;
using System.IO;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using ApplicationCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlKpApplicationCommand;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaOwnedLegalTransferChecks
{
    // Use the ordinary accepted typed routes, not UI gestures, for one-time
    // setup. Each physical generated ID is decoded from its durable receipt.
    internal static int Prepare(string manifest)
    {
        try
        {
            Need(!File.Exists(SetupAttempt)&&!File.Exists(SetupProofPath)&&!File.Exists(WpfAttempt),"setup already attempted");
            var pin=ReadPin(manifest);
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                pin.Connection,pin.Deployment,pin.Epoch,default,pin.ContractVersion));
            using var rev=SqlStrictMetaRevGuard.BeginOwned(pin.Connection,pin.Deployment);
            var baseline=ReadGraph(pin);
            RequireGraph(ExpectedOriginals(),baseline.Tables);Need(baseline.Journal.Length==0,"setup requires J0");
            var source=lease.Objects.Single(x=>x.Id==Source);
            var destination=lease.Objects.Single(x=>x.Id==Destination);
            Need(!source.Archived&&!destination.Archived&&!lease.Documents.Any(d=>d.ObjectId==Source||d.ObjectId==Destination),
                "two natural clean endpoints required");
            var own=Guid.NewGuid();var journal=baseline.Journal;
            Mark(SetupAttempt,new{Database,DatabaseId,pin.Deployment,pin.Epoch,Session=own,Source,Destination,StartedUtc=DateTime.UtcNow});

            SqlWriteExecutionResult Submit(int step,ISqlWriteAdapter adapter,SqlWriteIntent intent)
            {
                Need(step==journal.Length+1&&intent.ClientSessionId==own&&intent.ProtocolEpoch==pin.Epoch,"setup step or owner mismatch");
                var prepared=SqlWriteExecutor.Prepare(intent,adapter);
                Mark(SetupStep(step),new{Database,DatabaseId,pin.Deployment,pin.Epoch,
                    Step=step,Kind=intent.Kind,Operation=intent.OperationId,Session=own,Fingerprint=intent.RequestFingerprint});
                var result=SqlWriteExecutor.ExecutePrepared(pin.Connection,prepared);
                var ack=SqlWriteReceipt.RequireConfirmed(own,intent,result);
                Need(!result.AlreadyRecorded,"setup operation unexpectedly replayed");
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment))
                using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    RequireIdentity(conn,tx,pin);var current=ReadJournal(conn,tx);
                    RequireJournal(journal,current,1);
                    var row=current.Single(j=>j.Operation==intent.OperationId);
                    var stored=SqlWriteReceipt.RequireConfirmed(own,intent,Confirmed(row,intent,pin));
                    Need(stored.Changes.SequenceEqual(ack.Changes)&&
                        (stored.GeneratedIdentity is null?ack.GeneratedIdentity is null:ack.GeneratedIdentity is not null&&stored.GeneratedIdentity.SequenceEqual(ack.GeneratedIdentity)),
                        "native receipt differs from own acknowledgement");
                    journal=current;tx.Commit();
                }
                Console.WriteLine($"{LogPrefix}_SETUP J{step} kind={intent.Kind} operation={intent.OperationId:D} exact_receipt=true");
                return result;
            }

            // J1: actual legal-card command for the exact empty source object.
            var legalBasis=Await(SqlOwnedEmptyAgreementCreate.CaptureAsync(pin.Connection,pin.Deployment,Source));
            Need(legalBasis.ObjectId==Source&&legalBasis.Name==source.Name&&legalBasis.Form==""&&legalBasis.RequiresProtectedIdentity,
                "empty legal card basis or generated slot differs");
            var organization=Await(SqlFeedSnapshot.RunOwnedSchema32Async(pin.Connection,pin.Deployment,(conn,tx,ct)=>
                SqlServerAgreements.Companies(conn,tx,ct,lockCompany:Company).Single(),default));
            Need(organization.Id==Company,"selected native company differs");
            var legalPrint=new SqlServerKsRequisites.Values(Source,source.Name,"S-01 QA transfer customer","","","","","","","","","","","");
            var legalData=SqlServerAgreements.Validate(new(0,Source,LegalNumber,Day,Company,"S-01 QA transfer subject","","",
                organization.FullName,organization.Position,organization.Signer,legalPrint));
            var createLegal=new SqlOwnedEmptyAgreementCreate(pin.Deployment,legalBasis,legalData,Guid.NewGuid(),own);
            var legalResult=Submit(1,createLegal,createLegal.Intent);
            var legal=Await(createLegal.ReadConfirmedIdAsync(pin.Connection,own,legalResult));
            var legalCard=Await(createLegal.ReadConfirmedCardAsync(pin.Connection,own,legalResult,lease.Cursor));
            var selected=legalCard.SelectedLegal??throw new InvalidOperationException("Confirmed legal card not selected");
            Need(legal>0&&selected.Id==legal&&selected.ObjectId==Source&&selected.CompanyId==Company&&
                selected.Number==LegalNumber&&legalCard.LegalCards.Count==1&&legalCard.Documents.Count==0&&legalCard.ScopedCursor is {IsPartial:false},
                "confirmed generated legal card did not reopen");
            Need(SqlWriteGeneratedIds.Decode(journal.Single(j=>j.Operation==createLegal.Intent.OperationId).Generated!,
                createLegal.Intent,pin.Deployment,1).Single()==legal,"legal generated ID is not durable");

            // J2: ordinary empty KP; no invented MAIN insertion or extra folder.
            var kpBasis=Await(SqlEmptyKpCreateCommand.CaptureAsync(pin.Connection,pin.Deployment,Source,legalCard.ScopedCursor!));
            Need(kpBasis.ObjectId==Source&&kpBasis.Members.Count==0&&kpBasis.Agreement is null&&kpBasis.Form==""&&
                kpBasis.Companies.Any(c=>c.Id==Company),"empty ordinary KP native basis differs");
            var kp=new SqlEmptyKpCreateCommand(pin.Deployment,kpBasis,
                new SqlServerWorkspace.NewContractData("kp",KpNumber,Day,MainName,Company,null),Guid.NewGuid(),own);
            var kpResult=Submit(2,kp,kp.Intent);
            var published=Await(kp.ReadConfirmedAsync(pin.Connection,own,kpResult));var main=checked((int)published.Id);
            Need(!published.Superseded&&main>0&&SqlWriteGeneratedIds.Decode(journal.Single(j=>j.Operation==kp.Intent.OperationId).Generated!,
                kp.Intent,pin.Deployment,1).Single()==main&&published.Cursor.IsCompletedContinuationOf(kpBasis.Cursor),"KP physical receipt/readback differs");
            var kpOffer=Await(SqlFeedSnapshot.RunOwnedSchema32Async(pin.Connection,pin.Deployment,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,published.Cursor);
                var doc=Workspace.ReadDocumentMetadata(conn,main,ct,tx)??throw new InvalidOperationException("Created KP missing");
                Need(doc is {Kind:"kp",CompanyId:Company,Locked:false,BaseContractId:null,LegalIdentity.AgreementId:null}&&
                    doc.ObjectId==Source&&doc.Positions==0&&cursor.IsCompletedContinuationOf(published.Cursor),"created KP is not exact ordinary unlinked row");
                return (Cursor:cursor,Form:ApplicationCommand.CaptureFormInSnapshot(conn,tx,pin.Epoch,doc,ct));
            },default));
            Need(kpOffer.Form.Cards.Count==1&&kpOffer.Form.BasisByCard.Count==1&&kpOffer.Form.BasisByCard.ContainsKey(legal),
                "created legal card is not the unique explicitly selected conversion target");

            // J3: same physical KP converts to MAIN via the existing selected
            // legal-card adapter. This is not a new identity allocation.
            var info=kpOffer.Form.Info;
            var conversionInput=new ContractProperties("main",selected.Number,selected.Date,info.Name,Company,null,
                Convert.ToDecimal(info.VatRate),info.Note,info.Form){AgreementId=legal,AnnexNumber=""};
            var convert=new ApplicationCommand(pin.Deployment,kpOffer.Form.BasisByCard[legal],conversionInput,Guid.NewGuid(),own);
            var converted=Submit(3,convert,convert.Intent);
            Need(journal.Single(j=>j.Operation==convert.Intent.OperationId).Generated is null,"conversion invented a generated ID");
            var parent=Await(SqlFeedSnapshot.RunOwnedSchema32Async(pin.Connection,pin.Deployment,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,kpOffer.Cursor);
                Need(convert.MatchesPublished(conn,tx,converted,ct)&&cursor.IsCompletedContinuationOf(kpOffer.Cursor),
                    "ordinary KP conversion terminal readback differs");
                var doc=Workspace.ReadDocumentMetadata(conn,main,ct,tx)??throw new InvalidOperationException("Converted MAIN missing");
                Need(SqlEmptyDopCreateCommand.SupportsParent(doc)&&doc.Id==main&&doc.ObjectId==Source&&doc.LegalIdentity?.AgreementId==legal&&
                    doc.CompanyId==Company&&doc.Positions==0,"converted exact ordinary MAIN not eligible");
                return (Cursor:cursor,Document:doc);
            },default));

            // J4: existing first direct empty additional agreement command.
            var dopBasis=Await(SqlEmptyDopCreateCommand.CaptureAsync(pin.Connection,pin.Deployment,parent.Document,parent.Cursor));
            Need(dopBasis.Folder.Members.Count==1&&dopBasis.Folder.Members[0].Id==main&&dopBasis.LegalMembers.SequenceEqual(new long[]{main})&&
                dopBasis.Card.Target.Id==legal&&dopBasis.Card.Company.Id==Company,"first DS parent/legal members differ");
            var firstDop=new SqlEmptyDopCreateCommand(pin.Deployment,dopBasis,
                new SqlServerWorkspace.NewContractData("dop",DateMode?"S01-QA-DATE-DOP-D15EA7C531AD":"S01-QA-TRANSFER-DOP-67DF41AB899C",Day,DopName,Company,main),Guid.NewGuid(),own);
            var dopResult=Submit(4,firstDop,firstDop.Intent);
            var dopPublished=Await(firstDop.ReadConfirmedAsync(pin.Connection,own,dopResult));var dop=checked((int)dopPublished.Id);
            Need(!dopPublished.Superseded&&dop>0&&dop!=main&&SqlWriteGeneratedIds.Decode(journal.Single(j=>j.Operation==firstDop.Intent.OperationId).Generated!,
                firstDop.Intent,pin.Deployment,1).Single()==dop&&dopPublished.Cursor.IsCompletedContinuationOf(parent.Cursor),"DS native receipt/readback differs");
            RequireEndpoints(pin,legal,main,dop);
            var originalGraph=ReadGraph(pin,legal,[main,dop],baseline.AuditMax);RequireGraph(baseline.Tables,originalGraph.Tables);
            RequireJournal(journal,originalGraph.Journal,0);
            var j4=ReadGraph(pin);RequireJournal(journal,j4.Journal,0);
            Need(j4.Tables["[dbo].[agreements]"].Rows==baseline.Tables["[dbo].[agreements]"].Rows+1&&
                j4.Tables["[dbo].[contracts]"].Rows==baseline.Tables["[dbo].[contracts]"].Rows+2&&
                j4.Tables["[dbo].[change_log]"].Rows==baseline.Tables["[dbo].[change_log]"].Rows+4,
                "unexpected extra typed setup business or audit rows");
            RequireSetupAudit(pin,baseline.AuditMax,legal,main,dop);
            // Capture the exact clean transfer basis using the production
            // guarded route before permitting the separate actual WPF phase.
            if(DateMode)
            {
                var card=Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(pin.Connection,pin.Deployment,Source,legal,displayed:j4.Cursor));
                var date=Await(SqlServerWorkspace.PrepareAgreementDateEditorAsync(pin.Connection,pin.Deployment,Source,card,j4.Cursor));
                Need(date is not null&&date.Basis.AgreementId==legal&&date.Basis.MainId==main&&date.Basis.DopId==dop&&
                    date.Basis.Date==SqlServerAgreements.Date(Day),"clean native legal DATE basis unavailable");
            }
            else
            {
                var transfer=Await(SqlServerWorkspace.CaptureOwnedTransferAsync(pin.Connection,pin.Deployment,main,Source,Destination,j4.Cursor));
                Need(transfer.SourceLegalId==legal&&transfer.Documents.Select(x=>x.Id).SequenceEqual(new long[]{main,dop}),"clean legal transfer basis unavailable");
            }
            var foreign=ReadGraph(pin,DateMode?legal:null,[main,dop],j4.AuditMax);
            Need(!File.Exists(rev.ReportPath),"forbidden global meta.rev");
            Mark(SetupProofPath,new SetupProof(DatabaseId,pin.Deployment,pin.Epoch,pin.ContractVersion,legal,main,dop,
                j4.Tables,j4.AuditMax,journal,foreign.Tables,ReadFields(pin,"contracts",main),
                ReadFields(pin,"contracts",dop),ReadFields(pin,"agreements",legal)));
            Console.WriteLine($"{LogPrefix}_SETUP_PASS J4 source={Source} legal={legal} main={main} dop={dop} destination={Destination} no_wpf=true original_39_tables_exact=true meta_independent_postflight_required=true typed_receipts=4");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }

    private static void RequireSetupAudit(Pin pin,long auditMax,long legal,int main,int dop)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);RequireIdentity(conn,tx,pin);
        using var q=new SqlCommand("SELECT entity,entity_id,action,contract_id,object_id FROM dbo.change_log WHERE id>@last ORDER BY id;",conn,tx);
        q.Parameters.AddWithValue("@last",auditMax);
        using var r=q.ExecuteReader();
        foreach(var (entity,id,action,contract) in new (string,long,string,long?)[]
            {("agreement",legal,"create",null),("contract",main,"create",main),("contract",main,"update",main),("contract",dop,"create",dop)})
        {
            Need(r.Read()&&r.GetString(0)==entity&&SqlInteger.ReadInt64(r,1)==id&&r.GetString(2)==action&&
                (contract is long c?!r.IsDBNull(3)&&SqlInteger.ReadInt64(r,3)==c:r.IsDBNull(3))&&SqlInteger.ReadInt64(r,4)==Source,
                "typed setup audit row mismatch");
        }
        Need(!r.Read()&&!r.NextResult(),"unexpected other setup audit");r.Close();tx.Commit();
    }
}
