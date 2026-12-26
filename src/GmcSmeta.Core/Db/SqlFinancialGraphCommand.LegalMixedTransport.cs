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

        internal DirectMixedTransport(SqlTotalsArticleCommand command,SqlTotalsArticleCommand.StageTransportPostimage before)
        {
            Command=command;Before=before;After=command.ProjectLegalMixedTransport(before);
        }

        internal bool CanCompose(SqlFinancialGraphOriginal basis,SqlLinkedFinancialGraph.Snapshot expected,Guid operation,Guid session)=>
            Command.OwnsLegalMixedTransport(basis,Before) && Command.Intent.OperationId==operation && Command.Intent.ClientSessionId==session &&
            basis.Graph.Cells.TryGetValue(Amount.Target,out var old) && old.Equals(Amount.Expected) &&
            expected.Cells.TryGetValue(Amount.Target,out var next) && next.Equals(Amount.Desired);

        internal IEnumerable<SqlWriteExpectation> Dependencies(long owner)=>
            new[]{new SqlWriteExpectation(new(SqlWriteEntity.Contract,owner,"legal_mixed_transport_header"),
                    SqlWriteValue.From(SqlTotalsArticleCommand.LegalMixedTransportDigest(Before))),
                new SqlWriteExpectation(new(SqlWriteEntity.Contract,owner,"legal_mixed_transport_intent"),
                    SqlWriteValue.From(Command.Intent.RequestFingerprint))};

        internal void CheckBefore(SqlConnection conn,SqlTransaction tx)=>Command.RequireLegalMixedTransportCurrent(conn,tx,Before);

        internal void Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent outer)
        {
            var receipt=Command.ApplyLegalMixedTransport(conn,tx,Before,After);
            if(receipt.Changes.Any(c=>!outer.Changes.Any(o=>o.Target==c.Target && o.Expected.Equals(c.Before) && o.Desired.Equals(c.After))))
                throw InvalidMixed();
        }

        internal void CheckAfter(SqlConnection conn,SqlTransaction tx)=>Command.RequireLegalMixedTransportCurrent(conn,tx,After);

        internal DirectMixedTransport Reverse(Guid session,SqlWriteExecutionResult result,Guid operation)
        {
            // The caller has already checked the exact confirmed outer receipt.
            // Every child field must be present in that receipt, not a separately
            // acknowledged or replayed operation.
            var targets=Command.Intent.Changes.Select(c=>c.Target).ToHashSet();
            var receipt=new SqlWriteReceipt(Command.Intent,result.Receipt!.Changes.Where(c=>targets.Contains(c.Target)));
            var child=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt,result.AlreadyRecorded);
            return new(Command.CreateInverse(session,child,operation),After);
        }
    }
}
