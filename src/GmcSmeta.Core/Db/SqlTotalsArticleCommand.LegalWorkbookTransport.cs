using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlTotalsArticleCommand
{
    internal SqlSummaryWorkbookPart AsLegalWorkbookTransportPart(SqlSummaryWorkbookLegalTransportLink link)
    {
        if(!ReferenceEquals(link.NativeTransport,this) || !CanUseDirectLegalWorkbookTransport(link.Owner,link.Before))
            throw InvalidWorkbookTransport();
        return new LegalWorkbookTransportPart(link);
    }

    private sealed class LegalWorkbookTransportPart(SqlSummaryWorkbookLegalTransportLink link):SqlSummaryWorkbookPart,
        ISqlSummaryWorkbookLegalTransportPart
    {
        private SqlTotalsArticleCommand Command=>link.NativeTransport;
        public SqlSummaryWorkbookLegalTransportLink LegalTransportLink=>link;
        internal override SqlSummaryWorkbookPartKind PartKind=>SqlSummaryWorkbookPartKind.Transport;
        internal override ISqlWriteAdapter NativeAdapter=>Command;
        internal override SqlWriteIntent Intent=>Command.Intent;
        internal override string Nonce=>link.Nonce;
        internal override long ContractId=>link.Owner.ContractId;
        internal override IReadOnlyCollection<long> PositionIds=>Array.Empty<long>();
        internal override SqlWriteScopePlan Scope=>Command.PrepareScope(Intent);
        internal override int ArtifactBytes=>0;

        private sealed class LegalPrepared(LegalWorkbookTransportPart owner):Prepared
        {
            internal LegalWorkbookTransportPart Owner=>owner;
        }

        private void RequireOwner(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
        {
            if(!link.Matches(this) || SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,ContractId,token)!=link.Owner)
                throw InvalidWorkbookTransport();
        }

        internal override Prepared ValidatePreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact)
        {
            if(priorArtifact is not null)throw InvalidWorkbookTransport();
            RequireOwner(conn,tx);
            Command.RequireLegalMixedTransportCurrent(conn,tx,link.Before);
            // The independently staged identity part checks the complete
            // original unmasked legal terms before DML under the same union scope.
            return new LegalPrepared(this);
        }

        internal override Staged ApplyStaged(SqlConnection conn,SqlTransaction tx,Prepared prepared)
        {
            if(prepared is not LegalPrepared state || !ReferenceEquals(state.Owner,this))throw InvalidWorkbookTransport();
            RequireOwner(conn,tx);
            var receipt=Command.ApplyLegalMixedTransport(conn,tx,link.Before,link.After);
            return new(receipt,(c,t)=>
            {
                RequireOwner(c,t);
                Command.RequireLegalMixedTransportCurrent(c,t,link.After);
                // The exact identity terminal reader uses the shared
                // MaskedPeerDigest and only the proven transport amount overlay.
            });
        }

        internal override SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation)
        {
            var reversed=link.Reverse(session,confirmedPart,operation);
            return reversed.NativeTransport.AsLegalWorkbookTransportPart(reversed);
        }

        internal override IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadConfirmedReceiptValues(
            SqlConnection conn,SqlTransaction tx,SqlWriteReceipt childReceipt,CancellationToken token)
        {
            if(childReceipt.OperationId!=Intent.OperationId || childReceipt.ClientSessionId!=Intent.ClientSessionId ||
                childReceipt.RequestFingerprint!=Intent.RequestFingerprint || childReceipt.GeneratedIdentity is not null)return null;
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            try
            {
                var receipt=new SqlWriteReceipt(Intent,childReceipt.Changes);
                RequireOwner(conn,tx,token);
                return Command.MatchesLegalMixedTransportReadback(conn,tx,link.After,token)?
                    receipt.Changes.ToDictionary(c=>c.Target,c=>c.After):null;
            }
            catch(SqlWriteDependencyException){return null;}
            catch(InvalidOperationException){return null;}
        }
    }
}
