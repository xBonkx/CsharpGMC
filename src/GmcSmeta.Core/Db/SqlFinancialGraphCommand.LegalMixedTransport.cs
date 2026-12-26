using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private sealed class DirectMixedTransport
    {
        internal SqlTotalsArticleCommand Command {get;}
        internal SqlTotalsArticleCommand.StageTransportPostimage Before {get;}
        internal SqlTotalsArticleCommand.StageTransportPostimage After {get;}
        internal SqlWriteChange Amount=>Command.Intent.Changes.Single(c=>c.Target.Field=="transport_amount");
        internal SqlStageTargetCommand.ParentArticleOriginal? ParentBefore {get;}
        internal SqlStageTargetCommand.ParentArticleOriginal? ParentAfter {get;}
        internal IReadOnlyList<SqlWriteChange> Shares {get;}
        internal IEnumerable<SqlWriteChange> GraphChanges=>Shares.Prepend(Amount);

        internal DirectMixedTransport(SqlTotalsArticleCommand command,SqlTotalsArticleCommand.StageTransportPostimage before,
            SqlStageTargetCommand.ParentArticleOriginal? parentBefore=null,SqlStageTargetCommand.ParentArticleOriginal? parentAfter=null,
            IReadOnlyList<SqlWriteChange>? shares=null)
        {
            Command=command;Before=before;After=command.ProjectLegalMixedTransport(before);
            ParentBefore=parentBefore;ParentAfter=parentAfter;Shares=shares??Array.Empty<SqlWriteChange>();
        }

        internal bool CanCompose(SqlFinancialGraphOriginal basis,SqlLinkedFinancialGraph.Snapshot expected,Guid operation,Guid session)=>
            Command.OwnsLegalMixedTransport(basis,Before) && Command.Intent.OperationId==operation && Command.Intent.ClientSessionId==session &&
            basis.Graph.Cells.TryGetValue(Amount.Target,out var old) && old.Equals(Amount.Expected) &&
            expected.Cells.TryGetValue(Amount.Target,out var next) && next.Equals(Amount.Desired) &&
            (ParentBefore is null?ParentAfter is null && Shares.Count==0 && !Before.Articles.StageGroup:
                ParentAfter is not null && Before.Articles.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount) &&
                SqlTotalsArticleCommand.SameLegalMixedHeader(Before.Articles,ParentBefore.Articles) &&
                SqlTotalsArticleCommand.SameLegalMixedHeader(After.Articles,ParentAfter.Articles) &&
                SqlStageTargetCommand.MatchesMixedParentGraph(ParentBefore,basis.Graph) &&
                SqlStageTargetCommand.MatchesMixedParentGraph(ParentAfter,expected) &&
                Shares.All(c=>basis.Graph.Cells.TryGetValue(c.Target,out var prior) && prior.Equals(c.Expected) &&
                    expected.Cells.TryGetValue(c.Target,out var after) && after.Equals(c.Desired)));

        internal IEnumerable<SqlWriteScopeRequest> ScopeRequests=>ParentBefore is {} parent?
            SqlStageTargetCommand.ParentArticleScopeRequests(parent,Command):Command.PrepareScope(Command.Intent).Requests;

        internal IEnumerable<SqlWriteExpectation> Dependencies(long owner)
        {
            yield return new(new(SqlWriteEntity.Contract,owner,"legal_mixed_transport_header"),
                SqlWriteValue.From(SqlTotalsArticleCommand.LegalMixedTransportDigest(Before)));
            yield return new(new(SqlWriteEntity.Contract,owner,"legal_mixed_transport_intent"),
                SqlWriteValue.From(Command.Intent.RequestFingerprint));
            if(ParentBefore is {} parent)yield return new(new(SqlWriteEntity.Contract,owner,"stage_parent_article_snapshot"),
                SqlWriteValue.From(parent.Digest));
        }

        private static void CheckParent(SqlConnection conn,SqlTransaction tx,SqlStageTargetCommand.ParentArticleOriginal? expected,
            SqlTotalsArticleOriginal header,CancellationToken token=default)
        {
            if(expected is null)return;
            var actual=SqlStageTargetCommand.ReadParentArticleOriginal(conn,tx,header.ContractId,
                SqlTotalsArticle.TransportAmount,token,header);
            if(!SqlStageTargetCommand.SameMixedParentTransport(expected,actual))throw InvalidMixed();
        }

        internal void CheckBefore(SqlConnection conn,SqlTransaction tx)=>
            CheckParent(conn,tx,ParentBefore,Command.RequireLegalMixedTransportCurrent(conn,tx,Before));

        internal void Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent outer)
        {
            var receipt=Command.ApplyLegalMixedTransport(conn,tx,Before,After);
            if(receipt.Changes.Any(c=>!outer.Changes.Any(o=>o.Target==c.Target && o.Expected.Equals(c.Before) && o.Desired.Equals(c.After))))
                throw InvalidMixed();
        }

        internal void ApplyShares(SqlConnection conn,SqlTransaction tx)
        {
            if(ParentBefore is not null)
                SqlStageTargetCommand.WriteMixedParentTransportShares(conn,tx,Before.Articles.ContractId,Shares);
        }

        internal void CheckAfter(SqlConnection conn,SqlTransaction tx)=>
            CheckParent(conn,tx,ParentAfter,Command.RequireLegalMixedTransportCurrent(conn,tx,After));

        internal bool MatchesReadback(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            try
            {
                var current=SqlTotalsArticleCommand.CaptureLegalMixedTransportHeader(conn,tx,After.Articles,token);
                if(!SqlTotalsArticleCommand.SameLegalMixedTransportHeader(After,current))return false;
                CheckParent(conn,tx,ParentAfter,current.Articles,token);
                return true;
            }
            catch(SqlWriteDependencyException){return false;}
        }

        internal DirectMixedTransport Reverse(Guid session,SqlWriteExecutionResult result,Guid operation)
        {
            // The caller has already checked the exact confirmed outer receipt.
            // Every child field must be present in that receipt, not a separately
            // acknowledged or replayed operation.
            var targets=Command.Intent.Changes.Select(c=>c.Target).ToHashSet();
            var receipt=new SqlWriteReceipt(Command.Intent,result.Receipt!.Changes.Where(c=>targets.Contains(c.Target)));
            var child=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt,result.AlreadyRecorded);
            if(ParentBefore is null)return new(Command.CreateInverse(session,child,operation),After);
            var inverse=SqlWriteUndoStep.FromConfirmed(session,Command.Intent,child).CreateInverse(operation,Command.Kind);
            var part=Command.CreateStageTransportInverse(After.Articles,inverse);
            var shares=Shares.Select(c=>
            {
                var actual=result.Receipt.Changes.Single(r=>r.Target==c.Target);
                if(!actual.Before.Equals(c.Expected) || !actual.After.Equals(c.Desired))throw InvalidMixed();
                return new SqlWriteChange(actual.Target,actual.After,actual.Before);
            }).ToArray();
            return new(part,After,ParentAfter,ParentBefore,shares);
        }
    }
}
