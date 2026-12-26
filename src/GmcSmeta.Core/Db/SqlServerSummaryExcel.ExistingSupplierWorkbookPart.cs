using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerSummaryExcel
{
    // Existing native supplier assignment is already a scalar/receipt
    // adapter. Use that exact route, including companion source, rather
    // than create a separate writer for the workbook.
    private sealed class ExistingSupplierWorkbookPart(SqlProcurementFieldCommand command):SqlSummaryWorkbookPart
    {
        private sealed class SupplierPrepared(ExistingSupplierWorkbookPart owner,SqlConnection conn,SqlTransaction tx):Prepared
        {
            private bool used;
            internal bool Take(ExistingSupplierWorkbookPart part,SqlConnection c,SqlTransaction t)
            {
                if(used || !ReferenceEquals(part,owner) || !ReferenceEquals(c,conn) || !ReferenceEquals(t,tx))return false;
                used=true;return true;
            }
        }
        internal override SqlSummaryWorkbookPartKind PartKind=>SqlSummaryWorkbookPartKind.Supplier;
        internal override SqlWriteIntent Intent=>command.Intent;
        internal override ISqlWriteAdapter NativeAdapter=>command;
        internal override string Nonce=>command.FixtureNonce!;
        internal override long ContractId=>command.ContractId;
        internal override IReadOnlyCollection<long> PositionIds=>command.PositionIds.ToArray();
        internal override SqlWriteScopePlan Scope=>command.PrepareScope(Intent);
        internal override int ArtifactBytes=>0;
        internal override Prepared ValidatePreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact)
        {
            if(priorArtifact is not null || !command.IsOwnedSummarySupplier)throw Invalid();
            command.Validate(conn,tx,Intent);
            return new SupplierPrepared(this,conn,tx);
        }
        internal override Staged ApplyStaged(SqlConnection conn,SqlTransaction tx,Prepared prepared)
        {
            if(prepared is not SupplierPrepared original || !original.Take(this,conn,tx))throw Invalid();
            var receipt=command.Apply(conn,tx,Intent);
            return new(receipt,(c,t)=>_ = Read(c,t,receipt,default));
        }
        internal override SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation)=>
            new ExistingSupplierWorkbookPart(command.CreateInverse(session,confirmedPart,operation));
        private IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Read(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt,CancellationToken ct)
        {
            if(receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
                receipt.RequestFingerprint!=Intent.RequestFingerprint || receipt.GeneratedIdentity is not null || !command.IsOwnedSummarySupplier)
                throw Invalid();
            var values=command.ReadRequestReceiptValues(conn,tx,ContractId,ct);
            if(receipt.Changes.Count!=Intent.Changes.Count || receipt.Changes.Any(c=>!values.TryGetValue(c.Target,out var value) || !value.Equals(c.After)))
                throw Invalid();
            return values;
        }
        internal override IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadConfirmedReceiptValues(SqlConnection conn,SqlTransaction tx,
            SqlWriteReceipt childReceipt,CancellationToken token)=>Read(conn,tx,childReceipt,token);
    }

    // Plain work numbers can use the existing logical numeric adapter,
    // preserving its native eligibility and post-write proof. The full
    // linked financial graph remains a separate protected route.
    internal static SqlSummaryWorkbookPart PrepareWorkbookWorkPart(string nonce,long contract,Guid operation,Guid session,Guid group,
        SqlPositionNumericField field,IReadOnlyList<SqlScopedNumericCell> originals,IReadOnlyDictionary<long,string> inputs)
    {
        if(field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) ||
            originals.Count==0 || originals.Any(n=>n.Field!=field || n.ContractId!=contract || n.Identity.EstimateScalarOnly ||
                n.Identity.ComponentNumeric || n.Identity.ParentId is not null || n.Identity.StageSourceId is not null))throw Invalid();
        var command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMixedPart(nonce,originals,operation,session,inputs,group);
        return new WorkbookNumericPart(command,contract);
    }

    private sealed class WorkbookNumericPart(SqlPurchasePriceKeyCommand command,long contract):SqlSummaryWorkbookPart
    {
        private sealed class NumericPrepared(WorkbookNumericPart owner,SqlConnection conn,SqlTransaction tx):Prepared
        {
            private bool used;
            internal bool Take(WorkbookNumericPart part,SqlConnection c,SqlTransaction t)
            {
                if(used || !ReferenceEquals(owner,part) || !ReferenceEquals(conn,c) || !ReferenceEquals(tx,t))return false;
                used=true;return true;
            }
        }
        internal override SqlSummaryWorkbookPartKind PartKind=>SqlSummaryWorkbookPartKind.Financial;
        internal override SqlWriteIntent Intent=>command.Intent;
        internal override ISqlWriteAdapter NativeAdapter=>command;
        internal override string Nonce=>command.FixtureNonce!;
        internal override long ContractId=>contract;
        internal override IReadOnlyCollection<long> PositionIds=>command.PositionIds.ToArray();
        internal override SqlWriteScopePlan Scope=>command.PrepareScope(Intent);
        internal override int ArtifactBytes=>0;
        internal override Prepared ValidatePreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact)
        {
            if(priorArtifact is not null)throw Invalid();
            command.Validate(conn,tx,Intent);
            return new NumericPrepared(this,conn,tx);
        }
        internal override Staged ApplyStaged(SqlConnection conn,SqlTransaction tx,Prepared prepared)
        {
            if(prepared is not NumericPrepared saved || !saved.Take(this,conn,tx))throw Invalid();
            var receipt=command.Apply(conn,tx,Intent);
            return new(receipt,(c,t)=>_=Read(c,t,receipt,default));
        }
        internal override SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation)=>
            new WorkbookNumericPart(command.CreateInverse(session,confirmedPart,operation),contract);
        private IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Read(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(receipt.GeneratedIdentity is not null || receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
                receipt.RequestFingerprint!=Intent.RequestFingerprint)throw Invalid();
            var rows=SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,command.PositionIds.Select(id=>(contract,id)).ToArray(),command.Field);
            var cells=SqlScopedNumericCell.FromProjection(rows,ct).ToDictionary(n=>(n.PositionId,SqlPositionNumericPolicy.Column(n.Field)));
            if(!command.MatchesOwnedReadback(receipt,cells))throw Invalid();
            return receipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
        }
        internal override IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadConfirmedReceiptValues(SqlConnection conn,SqlTransaction tx,
            SqlWriteReceipt childReceipt,CancellationToken token)=>Read(conn,tx,childReceipt,token);
    }
}
