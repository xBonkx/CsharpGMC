using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlMaterialSupplierCreateCommand
{
    // A free name may denote an existing supplier by native collation. Pin
    // either its exact ID/spelling or its absence before all workbook effects.
    // Undo/Redo always uses the historic physical identity, never the name.
    private Func<SqlSummaryWorkbookSupplierDirectoryProof?,SqlServerSuppliers.Identity> PrepareSupplierChoice(
        SqlConnection conn, SqlTransaction tx, bool workbook, SqlServerSuppliers.Identity? known)
    {
        if (known is {} exact) return earlier => earlier is null ? exact : throw InvalidLink();
        if (!workbook) return earlier => earlier is null
            ? SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!) : throw InvalidLink();
        var found = SqlServerSuppliers.FindScoped(conn, tx, requestedName!);
        if (found is {} existing) CheckFirstSpelling(existing);
        return earlier =>
        {
            // Every child pinned its own original key before any DML. Only
            // a previously staged exact same-name child receipt may advance
            // the absent key to its own newly created physical supplier ID.
            if(earlier is not null && !MatchesEarlierDirectoryProof(earlier,found))throw InvalidLink();
            return SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!, matchOriginal: true,
                expected: earlier?.Supplier ?? found);
        };
    }

    private string? RequestedWorkbookDirectoryName => previous is null && !delete && !procurementAssignment &&
        (IsOwnedSummaryCreation || IsOwnedSummaryReassignment) ? requestedName : null;

    internal bool MatchesEarlierDirectoryProof(SqlSummaryWorkbookSupplierDirectoryProof earlier,SqlServerSuppliers.Identity? found)
    {
        if(RequestedWorkbookDirectoryName is not {} name || !string.Equals(name,earlier.RequestedName,StringComparison.Ordinal) ||
            earlier.OperationId!=Intent.OperationId || earlier.Session!=Intent.ClientSessionId || earlier.Epoch!=Intent.ProtocolEpoch ||
            earlier.Nonce!=FixtureNonce || earlier.PositionId<=0 || earlier.PositionId==original.PositionId ||
            rows.Any(row=>row.PositionId==earlier.PositionId) || createTargets.Any(row=>row.PositionId==earlier.PositionId) ||
            earlier.Fingerprint==Intent.RequestFingerprint || earlier.Fingerprint is not {Length:64} ||
            !earlier.Fingerprint.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F') || earlier.Supplier.Id<=0)
            return false;
        // A previously absent native key can only become the exact spelling
        // that this same typed-name request inserted. Existing keys retain the
        // original native collation result, including its exact stored name.
        return found is {} exact ? exact==earlier.Supplier :
            string.Equals(name,earlier.Supplier.Name,StringComparison.Ordinal);
    }

    private bool UsesBatchProof => IsSummaryMixed || createTargets.Length > 1;

    // Apply is one-shot. A locked preimage must not be replayed or moved
    // between commands/connections, even inside another writer transaction.
    private sealed class SupplierPrepared(SqlMaterialSupplierCreateCommand owner,
        SqlConnection connection, SqlTransaction transaction, Func<SqlSummaryWorkbookSupplierDirectoryProof?,SqlSummaryWorkbookPart.Staged> run)
        : SqlSummaryWorkbookPart.Prepared
    {
        private Func<SqlSummaryWorkbookSupplierDirectoryProof?,SqlSummaryWorkbookPart.Staged>? pending = run;

        internal SqlSummaryWorkbookPart.Staged Take(SqlMaterialSupplierCreateCommand command, SqlConnection conn, SqlTransaction tx,
            SqlSummaryWorkbookSupplierDirectoryProof? earlier=null)
        {
            if (!ReferenceEquals(owner, command) || !ReferenceEquals(connection, conn) ||
                !ReferenceEquals(transaction, tx) || !ReferenceEquals(tx.Connection, conn))
                throw new SqlWriteDependencyException("Supplier preparation belongs to another transaction.");
            var effect = Interlocked.Exchange(ref pending, null) ??
                throw new SqlWriteDependencyException("Supplier preparation was already consumed.");
            return effect(earlier);
        }
    }

    private static SqlSummaryWorkbookPart.Staged SupplierTerminal(SqlConnection connection, SqlTransaction transaction,
        SqlWriteReceipt receipt, Action verify) => new(receipt, (conn, tx) =>
    {
        if (!ReferenceEquals(connection, conn) || !ReferenceEquals(transaction, tx) || !ReferenceEquals(tx.Connection, conn))
            throw new SqlWriteDependencyException("Supplier terminal check belongs to another transaction.");
        verify();
    });

    internal SqlSummaryWorkbookPart AsWorkbookPart()
    {
        if ((!IsOwnedSummaryCreation && !IsOwnedSummaryReassignment) || original.Locked ||
            original.OrdinaryRootForm is not ("" or "kp") || original.ParentId is not null ||
            rows.Any(r => r.MaterialCompanyId is not null || r.LegalOwner is not null || r.LegalBase is not null ||
                r.NativeParentId is not null || r.LegalOutOfKp == true))
            throw new SqlWriteDependencyException("Only a witnessed ordinary Summary supplier assignment can be staged.");
        return new WorkbookSupplier(this);
    }

    // Same native envelope as standalone, including position-ordered generated
    // procurement IDs, touches and generated/reused supplier identity. It binds
    // the inner intent/owner; the enclosing operation authenticates its storage.
    internal CreatedProof[] DecodeWorkbookArtifact(byte[] payload, SqlWriteGeneratedIds.RequestIdentity history)
    {
        var proofs = UsesBatchProof ? DecodeBatchProof(payload, history) : [DecodeProof(payload, history)];
        if (proofs.Any(p => p.Supplier.Id <= 0 || p.Supplier != proofs[0].Supplier) ||
            (IsOwnedSummaryReassignment ? proofs.Length != 1 || proofs[0].Id != rows[0].ProcurementId ||
                proofs[0].UpdatedAt != default || proofs[0].UpdatedBy.Length != 0
                : proofs.Select(p => p.Id).Intersect(rows.Select(row => row.ProcurementId)).Any()))
            throw new InvalidDataException("Generated supplier proof does not match the selected procurements.");
        return proofs;
    }

    // The overlap is deliberately restricted to the one native first
    // procurement paired with its exact displayed identity replacement.
    // Reassignment/fact/linked documents and multi-row absence keep their
    // original independent writer and cannot enter this exception.
    private bool SingleWorkbookLink => IsOwnedSummaryCreation && !IsSummaryMixed &&
        rows.Length==0 && createTargets.Length==0 && materialGroup is null && summaryFacts is null &&
        original.ParentId is null && !original.Locked && original.OrdinaryRootForm is ("" or "kp");

    private static bool CatalogMatches(long? plan,long? actual) =>
        plan==0 ? actual is >0 : actual==plan && actual is not <=0;

    // Only the grouped identity writer can admit the PreserveIdentity flag
    // after proving an actual numeric effect. Keep its exact unchanged native
    // name/unit/catalog (including NULL), never a generated-catalog sentinel.
    private static bool MatchesLinkedIdentityPlan(SqlMaterialSupplierAbsence before,long? beforeCatalog,
        string name,string unit,long? afterCatalog,bool preserveIdentity) =>
        preserveIdentity
            ? before.Name==name && before.Unit==unit && beforeCatalog==afterCatalog
            : before.Name!=name || before.Unit!=unit;

    private static SqlMaterialSupplierAbsence Renamed(SqlSummaryWorkbookSupplierLink link) =>
        link.Before with {Name=link.AfterName,Unit=link.AfterUnit};

    private bool MatchesSupplierLink(SqlSummaryWorkbookSupplierLink link,bool removing,long? resolvedCurrentCatalog)
    {
        if(!SingleWorkbookLink || delete!=removing || link.Before.ParentId is not null || link.Before.Locked ||
            link.BeforeCatalogId is <=0 || link.AfterCatalogId is <0 ||
            !MatchesLinkedIdentityPlan(link.Before,link.BeforeCatalogId,link.AfterName,link.AfterUnit,link.AfterCatalogId,link.PreserveIdentity) ||
            string.IsNullOrEmpty(link.AfterName) || link.AfterUnit is null ||
            EstimateStatistics.IsWorkName(link.AfterName) || EstimateStatistics.IsWorkName(link.Before.Name))
            return false;
        return removing
            ? previous is not null && original==Renamed(link) && summaryCatalogId==resolvedCurrentCatalog &&
                CatalogMatches(link.AfterCatalogId,resolvedCurrentCatalog)
            : original==link.Before && summaryCatalogId==link.BeforeCatalogId && resolvedCurrentCatalog==link.BeforeCatalogId;
    }

    private SqlSummaryWorkbookCreatedProcurement LinkProof(CreatedProof proof,SqlWriteGeneratedIds.RequestIdentity history)
    {
        if(!SingleWorkbookLink || history.ProtocolEpoch!=original.ProtocolEpoch || proof.Id<=0 || proof.Supplier.Id<=0)
            throw InvalidLink();
        return new(original.PositionId,proof.Id,proof.Supplier.Id,history.OperationId,
            history.ClientSessionId,original.ProtocolEpoch,history.RequestFingerprint);
    }

    private static SqlWriteDependencyException InvalidLink() =>
        new("The first procurement is not the exact own Summary identity transition.");

    private sealed class LinkedSupplierPrepared(SqlMaterialSupplierCreateCommand owner,
        SqlConnection connection,SqlTransaction transaction,SqlSummaryWorkbookSupplierLink link,
        SqlSummaryWorkbookCreatedProcurement? priorOwn,long? preCatalog,SingleSupplierStage single) : SqlSummaryWorkbookPart.Prepared
    {
        private SingleSupplierStage? pending=single;

        internal SqlSummaryWorkbookLinkedStaged Take(SqlMaterialSupplierCreateCommand command,SqlConnection conn,SqlTransaction tx,
            SqlSummaryWorkbookSupplierLink requested,bool removing,SqlSummaryWorkbookTransitionNative current)
        {
            if(!ReferenceEquals(owner,command) || !ReferenceEquals(connection,conn) || !ReferenceEquals(transaction,tx) ||
                !ReferenceEquals(tx.Connection,conn) || requested!=link ||
                !owner.MatchesSupplierLink(link,removing,preCatalog) ||
                !CatalogMatches(link.AfterCatalogId,current.CatalogId) ||
                current.OwnProcurement!=priorOwn || removing && current.CatalogId!=preCatalog)
                throw InvalidLink();

            var stage=Interlocked.Exchange(ref pending,null)??throw InvalidLink();
            // Forward: identity DML already happened; the absence must remain
            // under the exact renamed native position/catalog. Inverse: still
            // the renamed position and full owned postimage, before its delete.
            var live=new NativeSupplierRoot(Renamed(link),current.CatalogId);
            stage.RequireOriginalState(live);
            var (receipt,proof)=stage.Write(current.DirectoryProof);
            var own=owner.LinkProof(proof,new(owner.Intent));
            return new(receipt,(c,t,terminal)=>
            {
                if(!ReferenceEquals(c,conn) || !ReferenceEquals(t,tx) || !ReferenceEquals(tx.Connection,conn) ||
                    terminal.DirectoryProof is not null || terminal.OwnProcurement!=own || terminal.CatalogId!=current.CatalogId)
                    throw InvalidLink();
                var expected=removing?new NativeSupplierRoot(link.Before,link.BeforeCatalogId):live;
                if(!owner.ReadNative(conn,tx,removing?null:proof,default,proof.Supplier,root:expected))
                    throw InvalidLink();
            });
        }
    }

    private SqlSummaryWorkbookPart.Prepared PrepareLinkedSupplier(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
        SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookTransitionNative preimage)
    {
        if(preimage.DirectoryProof is not null || !MatchesSupplierLink(link,removing,preimage.CatalogId))throw InvalidLink();
        var prior=PrepareSupplierHistory(conn,tx,workbook:true,priorArtifact:priorArtifact)?.Single();
        var priorOwn=removing && prior is not null && previous is {} history ? LinkProof(prior,history) : null;
        if(removing && priorOwn is null || preimage.OwnProcurement!=priorOwn)throw InvalidLink();
        // Full existing native reader validates old absence or exact created
        // procurement (including all untouched fields and touch) before ANY DML.
        var single=PrepareSingleSupplier(conn,tx,Intent,workbook:true,prior);
        return new LinkedSupplierPrepared(this,conn,tx,link,priorOwn,preimage.CatalogId,single);
    }

    private SqlMaterialSupplierCreateCommand TransitionInverse(Guid session,SqlWriteExecutionResult result,Guid operation,
        SqlSummaryWorkbookSupplierLink link,long? actualAfterCatalog)
    {
        if(!MatchesSupplierLink(link,delete,summaryCatalogId) || !CatalogMatches(link.AfterCatalogId,actualAfterCatalog) ||
            delete && summaryCatalogId!=actualAfterCatalog)throw InvalidLink();
        var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        if(operation==Intent.OperationId || receipt.GeneratedIdentity is not {} artifact)throw InvalidLink();
        _=LinkProof(DecodeWorkbookArtifact(artifact,new(Intent)).Single(),new(Intent));
        // Undo is a new intent about the ACTUAL current post-rename identity,
        // not an old-name dependency that conflicts with the identity inverse.
        // Redo restores the original before-rename native expectation.
        var native=delete?link.Before:Renamed(link);
        var catalog=delete?link.BeforeCatalogId:actualAfterCatalog;
        return new(FixtureNonce,native,selected,requestedName,operation,session,new(Intent),!delete,
            summaryLeaves:true,summaryFirstName:summaryFirstName,summaryCatalogId:catalog,exactFirstName:exactFirstName);
    }

    private sealed class WorkbookSupplier(SqlMaterialSupplierCreateCommand command) : SqlSummaryWorkbookPart, ISqlSummaryWorkbookLinkedSupplierPart, ISqlSummaryWorkbookRetainedSupplierPart, ISqlSummaryWorkbookDirectoryPart
    {
        internal override SqlSummaryWorkbookPartKind PartKind => SqlSummaryWorkbookPartKind.Supplier;
        internal override ISqlWriteAdapter NativeAdapter => command;
        internal override SqlWriteIntent Intent => command.Intent;
        internal override string Nonce => command.FixtureNonce;
        internal override long ContractId => command.original.ContractId;
        internal override IReadOnlyCollection<long> PositionIds { get; } = Array.AsReadOnly(
            command.rows.Select(r => r.PositionId).Concat(command.createTargets.Select(r => r.PositionId))
                .Append(command.original.PositionId).Distinct().Order().ToArray());
        internal override SqlWriteScopePlan Scope => command.PrepareScope(Intent);
        internal override int ArtifactBytes => command.UsesBatchProof ? command.BatchProofBytes : command.ProofBytes;

        internal override Prepared ValidatePreimage(SqlConnection conn, SqlTransaction tx, byte[]? priorArtifact) =>
            command.retainedWorkbookCurrent is not null ? throw InvalidLink() :
                command.PrepareSupplier(conn, tx, Intent, workbook: true, priorArtifact: priorArtifact);

        internal override Staged ApplyStaged(SqlConnection conn, SqlTransaction tx, Prepared prepared) =>
            prepared is SupplierPrepared exact ? exact.Take(command, conn, tx) :
                throw new SqlWriteDependencyException("Supplier preparation is missing.");

        internal override SqlSummaryWorkbookPart CreateInverse(Guid session, SqlWriteExecutionResult confirmedPart, Guid operation)
        {
            if(command.retainedWorkbookCurrent is not null)throw InvalidLink();
            var receipt = SqlWriteReceipt.RequireConfirmed(session, Intent, confirmedPart);
            command.DecodeWorkbookArtifact(RequireReceipt(receipt), new(Intent));
            return command.CreateInverse(session, confirmedPart, operation).AsWorkbookPart();
        }

        internal override IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadConfirmedReceiptValues(
            SqlConnection conn, SqlTransaction tx, SqlWriteReceipt childReceipt, CancellationToken token)
        {
            if(command.retainedWorkbookCurrent is not null)throw InvalidLink();
            var payload = RequireReceipt(childReceipt);
            return command.ReadReceiptValues(conn, tx, ContractId, token, null, childReceipt, out _, out _, payload);
        }

        public bool MatchesSupplierLink(SqlSummaryWorkbookSupplierLink link,bool removing,long? resolvedCurrentCatalog) =>
            command.MatchesSupplierLink(link,removing,resolvedCurrentCatalog);

        public SqlSummaryWorkbookCreatedProcurement ResolveCreatedProcurement(SqlWriteReceipt own) =>
            command.LinkProof(command.DecodeWorkbookArtifact(RequireReceipt(own),new(Intent)).Single(),new(Intent));

        public SqlSummaryWorkbookCreatedProcurement ResolvePriorCreatedProcurement(byte[] priorArtifact) =>
            command.previous is {} history
                ? command.LinkProof(command.DecodeWorkbookArtifact(priorArtifact,history).Single(),history)
                : throw InvalidLink();

        public SqlSummaryWorkbookPart CreateTransitionInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation,
            SqlSummaryWorkbookSupplierLink link,long? resolvedAfterCatalog) =>
            command.TransitionInverse(session,confirmedPart,operation,link,resolvedAfterCatalog).AsWorkbookPart();

        public Prepared ValidateLinkedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
            SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookTransitionNative preimage) =>
            command.PrepareLinkedSupplier(conn,tx,priorArtifact,link,removing,preimage);

        public SqlSummaryWorkbookLinkedStaged ApplyLinked(SqlConnection conn,SqlTransaction tx,Prepared prepared,
            SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookTransitionNative current) =>
            prepared is LinkedSupplierPrepared exact ? exact.Take(command,conn,tx,link,removing,current) : throw InvalidLink();

        public IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadLinkedReceiptValues(SqlConnection conn,SqlTransaction tx,
            SqlWriteReceipt childReceipt,SqlSummaryWorkbookSupplierLink link,bool removing,
            SqlSummaryWorkbookTransitionNative terminal,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(terminal.DirectoryProof is not null || !command.MatchesSupplierLink(link,removing,command.summaryCatalogId) ||
                !CatalogMatches(link.AfterCatalogId,terminal.CatalogId) || removing && terminal.CatalogId!=command.summaryCatalogId)
                throw InvalidLink();
            var proof=command.DecodeWorkbookArtifact(RequireReceipt(childReceipt),new(Intent)).Single();
            if(terminal.OwnProcurement!=command.LinkProof(proof,new(Intent)))throw InvalidLink();
            var root=new NativeSupplierRoot(removing?link.Before:Renamed(link),removing?link.BeforeCatalogId:terminal.CatalogId);
            if(!command.ReadNative(conn,tx,removing?null:proof,token,proof.Supplier,root:root))return null;
            return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
        }

        public bool MatchesRetainedLink(SqlSummaryWorkbookRetainedLink link,bool reversing,long? currentCatalog,
            SqlSummaryWorkbookRetainedProcurement current)=>command.MatchesRetainedLink(link,reversing,currentCatalog,current);

        public SqlSummaryWorkbookRetainedProof ResolveRetainedProcurement(SqlSummaryWorkbookRetainedLink link,SqlWriteReceipt own) =>
            command.RetainedArtifact(link,command.DecodeRetainedArtifact(RequireReceipt(own),new(Intent)),new(Intent),command.delete);

        public SqlSummaryWorkbookRetainedProof ResolvePriorRetainedProcurement(SqlSummaryWorkbookRetainedLink link,byte[] priorArtifact) =>
            command.previous is {} history
                ? command.RetainedArtifact(link,command.DecodeRetainedArtifact(priorArtifact,history),history,!command.delete)
                : throw InvalidLink();

        public SqlSummaryWorkbookPart CreateRetainedTransitionInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation,
            SqlSummaryWorkbookRetainedLink link,long? resolvedAfterCatalog)=>
            command.RetainedTransitionInverse(session,confirmedPart,operation,link,resolvedAfterCatalog).AsWorkbookPart();

        public Prepared ValidateRetainedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
            SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative preimage) =>
            command.PrepareRetainedSupplier(conn,tx,priorArtifact,link,reversing,preimage);

        public SqlSummaryWorkbookRetainedStaged ApplyRetained(SqlConnection conn,SqlTransaction tx,Prepared prepared,
            SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative current)=>
            prepared is RetainedSupplierPrepared exact?exact.Take(command,conn,tx,link,reversing,current):throw InvalidLink();

        public IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadRetainedReceiptValues(SqlConnection conn,SqlTransaction tx,
            SqlWriteReceipt childReceipt,SqlSummaryWorkbookRetainedLink link,bool reversing,
            SqlSummaryWorkbookRetainedNative terminal,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(terminal.DirectoryProof is not null || !command.RetainedWorkbookLink ||
                !command.MatchesRetainedLink(link,reversing,(long?)command.rows[0].Identity.CatalogId.Value,command.retainedWorkbookCurrent!) ||
                !CatalogMatches(link.AfterCatalogId,terminal.CatalogId) ||
                reversing && !command.rows[0].Identity.CatalogId.MatchesNative(terminal.CatalogId))
                throw InvalidLink();
            var proof=command.DecodeRetainedArtifact(RequireReceipt(childReceipt),new(Intent));
            var own=command.RetainedArtifact(link,proof,new(Intent),reversing);
            if(terminal.Current!=own.Current || terminal.OwnSupplierProof!=own ||
                ReadWorkbookRetainedProcurement(conn,tx,command.original.PositionId,token)!=terminal.Current)
                throw InvalidLink();
            var row=command.RebaseRetainedRow(link,!reversing,terminal.CatalogId);
            command.RequireSummaryLeaf(conn,tx,token);
            command.RequireDirectoryForRetained(conn,tx,proof.Supplier);
            if(!command.MatchesReassignment(conn,tx,[own.Current.Supplier],out _,[row]))return null;
            return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
        }

        public string? RequestedDirectoryName=>command.RequestedWorkbookDirectoryName;

        public SqlSummaryWorkbookSupplierDirectoryProof? ResolveDirectoryProof(SqlWriteReceipt own)
        {
            if(RequestedDirectoryName is not {} name)return null;
            var bytes=RequireReceipt(own);
            var supplier=command.retainedWorkbookCurrent is null
                ? command.DecodeWorkbookArtifact(bytes,new(Intent))[0].Supplier
                : command.DecodeRetainedArtifact(bytes,new(Intent)).Supplier;
            if(supplier.Id<=0)throw InvalidLink();
            return new(name,supplier,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch!.Value,
                Nonce,Intent.RequestFingerprint,PositionIds.Min());
        }

        public Staged ApplyStagedWithDirectory(SqlConnection conn,SqlTransaction tx,Prepared prepared,
            SqlSummaryWorkbookSupplierDirectoryProof? earlier) =>
            command.retainedWorkbookCurrent is null && prepared is SupplierPrepared exact ? exact.Take(command,conn,tx,earlier) : throw InvalidLink();

        private byte[] RequireReceipt(SqlWriteReceipt receipt)
        {
            if (receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
                receipt.RequestFingerprint != Intent.RequestFingerprint || receipt.GeneratedIdentity is not {} bytes ||
                bytes.Length != ArtifactBytes ||
                !receipt.Changes.SequenceEqual(Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))
                throw new InvalidDataException("Exact confirmed workbook supplier receipt is required.");
            return bytes;
        }
    }
}
