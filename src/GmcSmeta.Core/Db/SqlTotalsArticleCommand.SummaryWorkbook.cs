using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlTotalsArticleCommand
{
    // Only the ordinary standalone transport workbook can participate in
    // this disjoint multi-domain transaction. Existing legal/stage/group
    // transport (including shared allocations) retains its own protected writer.
    internal SqlSummaryWorkbookPart AsWorkbookTransportPart()
    {
        if(FixtureNonce is null || stageTransportPart || parentArticlePart || Predecessor is not null ||
            original is not {Schema32Fixture:true,LegalOwner:null,StageGroup:false,LegalHasActs:false,
                StageHasTarget:false,StageGroupAllocated:false,Locked.Value:false,TransportNote:not null} ||
            original.Form.Value is not ("" or "kp") || Intent.Changes.Count!=3 ||
            !Intent.Changes.Any(c=>c.Target==original.Target(SqlTotalsArticle.TransportCost)) ||
            !Intent.Changes.Any(c=>c.Target==original.Target(SqlTotalsArticle.TransportAmount)) ||
            !Intent.Changes.Any(c=>c.Target==original.TransportNoteTarget) ||
            Intent.Expectations.Any(e=>e.Target==original.TransportSupplierBasisTarget))
            throw InvalidWorkbookTransport();
        return new WorkbookTransportPart(this);
    }

    private static SqlWriteDependencyException InvalidWorkbookTransport()=>
        new("Не подтверждён независимый транспорт КП для общей загрузки Excel.");

    private sealed class WorkbookTransportPart(SqlTotalsArticleCommand command):SqlSummaryWorkbookPart
    {
        internal override SqlSummaryWorkbookPartKind PartKind=>SqlSummaryWorkbookPartKind.Transport;
        internal override ISqlWriteAdapter NativeAdapter=>command;
        internal override SqlWriteIntent Intent=>command.Intent;
        internal override string Nonce=>command.FixtureNonce!;
        internal override long ContractId=>command.original.ContractId;
        internal override IReadOnlyCollection<long> PositionIds=>Array.Empty<long>();
        internal override SqlWriteScopePlan Scope=>command.scope;
        internal override int ArtifactBytes=>0;

        private sealed class Before(WorkbookTransportPart owner,StageTransportPostimage original):Prepared
        {
            internal WorkbookTransportPart Owner=>owner;
            internal StageTransportPostimage Original=>original;
        }

        private void RequireOwner(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
        {
            // The original article reader proves the exact standalone header;
            // this pre-existing structural identity additionally refuses any
            // acts or foreign relationships. It is rechecked at the terminal.
            var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,ContractId,token);
            if(identity is not {Kind:"kp",CompanyId:null,AgreementId:null,BaseContractId:null,StageOf:null,
                AnnexNumber:"",Locked:false,Schema32Fixture:true} ||
                identity.ObjectId!=command.original.ObjectId || identity.ProtocolEpoch!=command.original.ProtocolEpoch ||
                !command.original.Form.MatchesNative(identity.Form)) throw InvalidWorkbookTransport();
        }

        private static bool SameHeader(SqlTotalsArticleOriginal expected,SqlTotalsArticleOriginal actual)=>
            expected.SameMixedHeader(actual) && expected.SameTransportEvidence(actual) &&
            expected.SameStageEditability(actual);

        internal override Prepared ValidatePreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact)
        {
            if(priorArtifact is not null) throw InvalidWorkbookTransport();
            RequireOwner(conn,tx);
            var before=command.ReadTransportPostimage(conn,tx,default);
            if(!SameHeader(command.original,before.Articles)) throw InvalidWorkbookTransport();
            // Check every frozen original before any DML. No child receipt
            // exists yet; only the real calculator writer may produce one.
            foreach(var change in Intent.Changes)
            {
                var value=change.Target==before.Articles.TransportNoteTarget?before.Articles.TransportNote:
                    before.Articles.Value(SqlTotalsArticlePolicy.Articles.Single(a=>before.Articles.Target(a)==change.Target));
                if(value is null || !value.Equals(change.Expected)) throw InvalidWorkbookTransport();
            }
            return new Before(this,before);
        }

        internal override Staged ApplyStaged(SqlConnection conn,SqlTransaction tx,Prepared prepared)
        {
            if(prepared is not Before before || !ReferenceEquals(before.Owner,this)) throw InvalidWorkbookTransport();
            RequireOwner(conn,tx);
            command.RequireTransportPostimage(conn,tx,before.Original);
            // The ordinary native writer, exactly the standalone transaction
            // path; it does not journal, COMMIT or submit a second operation.
            var receipt=command.ApplyCore(conn,tx,Intent,out _);
            var expected=new StageTransportPostimage(before.Original.Articles.Advance(receipt),before.Original.Discount);
            command.RequireTransportPostimage(conn,tx,expected);
            return new(receipt,(connection,transaction)=>
            {
                RequireOwner(connection,transaction);
                command.RequireTransportPostimage(connection,transaction,expected);
            });
        }

        internal override SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation)=>
            command.CreateInverse(session,confirmedPart,operation).AsWorkbookTransportPart();

        internal override IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadConfirmedReceiptValues(
            SqlConnection conn,SqlTransaction tx,SqlWriteReceipt childReceipt,CancellationToken token)
        {
            if(childReceipt.OperationId!=Intent.OperationId || childReceipt.ClientSessionId!=Intent.ClientSessionId ||
                childReceipt.RequestFingerprint!=Intent.RequestFingerprint || childReceipt.GeneratedIdentity is not null) return null;
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            try
            {
                var checkedReceipt=new SqlWriteReceipt(Intent,childReceipt.Changes);
                RequireOwner(conn,tx,token);
                var actual=command.ReadTransportPostimage(conn,tx,token).Articles;
                if(!SameHeader(command.original.Advance(checkedReceipt),actual))return null;
                return checkedReceipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
            }
            catch(SqlWriteDependencyException) { return null; }
            catch(InvalidOperationException) { return null; }
        }
    }
}
