using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlMaterialSupplierCreateCommand
{
    internal static SqlMaterialSupplierCreateCommand ReassignSummaryForWorkbook(string nonce,SqlProcurementFieldOriginal row,
        SqlSummaryWorkbookRetainedProcurement retained,SqlSupplierChoice? choice,string proposedName,Guid operation,Guid session)
    {
        return PrepareRetainedWorkbookAssignment(nonce,row,retained,choice,RequireName(proposedName),operation,session,clear:false);
    }

    internal static SqlMaterialSupplierCreateCommand ClearSummaryForWorkbook(string nonce,SqlProcurementFieldOriginal row,
        SqlSummaryWorkbookRetainedProcurement retained,Guid operation,Guid session) =>
        PrepareRetainedWorkbookAssignment(nonce,row,retained,null,null,operation,session,clear:true);

    private static SqlMaterialSupplierCreateCommand PrepareRetainedWorkbookAssignment(string nonce,SqlProcurementFieldOriginal row,
        SqlSummaryWorkbookRetainedProcurement retained,SqlSupplierChoice? choice,string? name,Guid operation,Guid session,bool clear)
    {
        if(clear && retained.Supplier is null || !CanReassign([row]) || row.MaterialCompanyId is not null || row.LegalOutOfKp==true ||
            row.LegalOwner is not null || row.LegalBase is not null || row.Companion?.Value is not "buy" ||
            row.Identity.ParentId is not null || retained.PositionId!=row.PositionId || retained.ProcurementId!=row.ProcurementId ||
            retained.Supplier!=OldSupplier(row) || !ValidRetained(retained) ||
            choice is not null && (choice.ProtocolEpoch!=row.ProtocolEpoch || choice.Id<=0 || choice.Name!=name))
            throw InvalidLink();
        var identity=row.Identity;
        var owner=new SqlMaterialSupplierAbsence(row.ContractId,row.PositionId,row.ProtocolEpoch,identity.SystemId,identity.ObjectId,
            null,(string)identity.Name.Value!,(string)identity.Unit.Value!,row.DocumentLocked,row.DocumentLockedBy,row.DocumentLockedAt)
            {OrdinaryRootForm=(string)identity.Form.Value!};
        RequireOriginal(nonce,owner);
        var anchor=clear?retained.Supplier:choice is null?null:new SqlServerSuppliers.Identity(choice.Id,choice.Name);
        return new(nonce,owner,anchor,choice is null && !clear?name:null,operation,session,null,false,targets:[row],
            summaryLeaves:true,retainedWorkbookCurrent:retained,retainedClear:clear);
    }

    private static bool ValidRetained(SqlSummaryWorkbookRetainedProcurement retained) =>
        retained.PositionId>0 && retained.ProcurementId>0 &&
        (retained.Supplier is not {} supplier || supplier.Id>0 && !string.IsNullOrEmpty(supplier.Name)) &&
        retained.NativeDigest is {Length:64} && retained.NativeDigest.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static string RetainedWitnessDigest(SqlSummaryWorkbookRetainedProcurement retained) =>
        SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            SqlWriteBinaryCodec.Text(writer,"summary-retained-workbook-proof-v1");
            writer.Write(retained.PositionId);writer.Write(retained.ProcurementId);
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(retained.Supplier?.Id));
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(retained.Supplier?.Name));
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(retained.UpdatedAt));
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(retained.UpdatedBy));
            SqlWriteBinaryCodec.Text(writer,retained.NativeDigest);
        });

    private bool RetainedWorkbookLink => retainedWorkbookCurrent is not null && IsOwnedSummaryReassignment &&
        rows.Length==1 && createTargets.Length==0 && materialGroup is null && summaryFacts is null &&
        original.ParentId is null && !original.Locked && original.OrdinaryRootForm is ("" or "kp");

    private static SqlMaterialSupplierAbsence RetainedRenamed(SqlSummaryWorkbookRetainedLink link) =>
        link.IdentityBefore with {Name=link.AfterName,Unit=link.AfterUnit};

    private static bool SameRetained(SqlSummaryWorkbookRetainedProcurement frozen,SqlSummaryWorkbookRetainedProcurement current) =>
        ValidRetained(current) && frozen.PositionId==current.PositionId && frozen.ProcurementId==current.ProcurementId &&
        frozen.NativeDigest==current.NativeDigest;

    private bool MatchesRetainedLink(SqlSummaryWorkbookRetainedLink link,bool reversing,long? currentCatalog,
        SqlSummaryWorkbookRetainedProcurement current)
    {
        var before=link.BeforeIdentity;
        var old=link.IdentityBefore;
        if(!RetainedWorkbookLink || delete!=reversing || retainedWorkbookCurrent!=current ||
            !SameRetained(link.Before,current) || link.Before.Supplier!=OldSupplier(rows[0]) ||
            link.Before.PositionId!=old.PositionId || link.Before.ProcurementId!=rows[0].ProcurementId ||
            old.ParentId is not null || old.Locked || old.OrdinaryRootForm is not ("" or "kp") ||
            link.BeforeCatalogId is <=0 || link.AfterCatalogId is <0 ||
            !MatchesLinkedIdentityPlan(old,link.BeforeCatalogId,link.AfterName,link.AfterUnit,link.AfterCatalogId,link.PreserveIdentity) ||
            string.IsNullOrEmpty(link.AfterName) || link.AfterUnit is null ||
            GmcSmeta.Core.Domain.EstimateStatistics.IsWorkName(old.Name) || GmcSmeta.Core.Domain.EstimateStatistics.IsWorkName(link.AfterName) ||
            before.Id!=old.PositionId || before.System!=old.SystemId || before.Parent is not null || before.StageSource is not null ||
            before.SourceOwner is not null || before.Outside==true ||
            !before.Name.MatchesNative(old.Name) || !before.Unit.MatchesNative(old.Unit) || !before.Catalog.MatchesNative(link.BeforeCatalogId) ||
            (long?)rows[0].Identity.CatalogId.Value!=currentCatalog)
            return false;
        if(reversing)
            return previous is not null && original==RetainedRenamed(link) && CatalogMatches(link.AfterCatalogId,currentCatalog) &&
                (retainedClear ? current.Supplier is null && link.Before.Supplier==selected :
                    current.Supplier is not null && (selected is null || current.Supplier==selected));
        return original==old && currentCatalog==link.BeforeCatalogId && current.Supplier==link.Before.Supplier &&
            (previous is not null || current==link.Before);
    }

    private SqlProcurementFieldOriginal RebaseRetainedRow(SqlSummaryWorkbookRetainedLink link,bool toRenamed,long? actualAfterCatalog)
    {
        if(!RetainedWorkbookLink || !CatalogMatches(link.AfterCatalogId,actualAfterCatalog))throw InvalidLink();
        var row=rows[0];
        var old=link.BeforeIdentity;
        var renamed=old with {Name=SqlWriteValue.From(link.AfterName),Unit=SqlWriteValue.From(link.AfterUnit),Catalog=SqlWriteValue.From(actualAfterCatalog)};
        var before=delete?renamed:old;
        var target=toRenamed?renamed:old;
        var identity=row.Identity.WithConfirmedRootIdentity(before,target);
        // Keep the original supplier assignment for the exact inverse, as
        // well as all other old row ownership and source dependencies.
        return new(identity,row.ProcurementId,row.Field,row.Value,row.Companion,row.SupplierName,row.LegalOwner,
            row.NativeParentId,row.LegalOutOfKp,row.LegalBase,materialSupplier:true,documentLocked:row.DocumentLocked,
            documentLockedBy:row.DocumentLockedBy,documentLockedAt:row.DocumentLockedAt){MaterialCompanyId=row.MaterialCompanyId};
    }

    private CreatedProof DecodeRetainedArtifact(byte[] artifact,SqlWriteGeneratedIds.RequestIdentity history)
    {
        if(!RetainedWorkbookLink || history.ProtocolEpoch!=original.ProtocolEpoch)throw InvalidLink();
        var proof=DecodeProof(artifact,history);
        if(proof.Id!=rows[0].ProcurementId || proof.Supplier.Id<=0 || proof.UpdatedAt==default || retainedClear && proof.Supplier!=selected)
            throw new InvalidDataException("Retained supplier assignment has no exact physical postimage.");
        return proof;
    }

    private SqlSummaryWorkbookRetainedProof RetainedArtifact(SqlSummaryWorkbookRetainedLink link,CreatedProof proof,
        SqlWriteGeneratedIds.RequestIdentity history,bool reversing)
    {
        if(!RetainedWorkbookLink || !SameRetained(link.Before,retainedWorkbookCurrent!) || proof.Id!=link.Before.ProcurementId ||
            link.Before.Supplier!=OldSupplier(rows[0]) || history.ProtocolEpoch!=original.ProtocolEpoch)
            throw InvalidLink();
        var current=link.Before with {Supplier=reversing?link.Before.Supplier:retainedClear?null:proof.Supplier,
            UpdatedAt=proof.UpdatedAt,UpdatedBy=proof.UpdatedBy};
        return new(current,history.OperationId,history.ClientSessionId,original.ProtocolEpoch,history.RequestFingerprint);
    }

    private SqlMaterialSupplierCreateCommand RetainedTransitionInverse(Guid session,SqlWriteExecutionResult result,Guid operation,
        SqlSummaryWorkbookRetainedLink link,long? actualAfterCatalog)
    {
        if(!RetainedWorkbookLink || !MatchesRetainedLink(link,delete,(long?)rows[0].Identity.CatalogId.Value,retainedWorkbookCurrent!) ||
            !CatalogMatches(link.AfterCatalogId,actualAfterCatalog) || delete && !rows[0].Identity.CatalogId.MatchesNative(actualAfterCatalog))
            throw InvalidLink();
        var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        if(operation==Intent.OperationId || receipt.GeneratedIdentity is not {} artifact)throw InvalidLink();
        var proof=DecodeRetainedArtifact(artifact,new(Intent));
        var current=RetainedArtifact(link,proof,new(Intent),delete).Current;
        var native=delete?link.IdentityBefore:RetainedRenamed(link);
        var rebased=RebaseRetainedRow(link,!delete,actualAfterCatalog);
        return new(FixtureNonce,native,selected,requestedName,operation,session,new(Intent),!delete,
            targets:[rebased],summaryLeaves:true,retainedWorkbookCurrent:current,retainedClear:retainedClear);
    }

    private sealed class RetainedSupplierPrepared(SqlMaterialSupplierCreateCommand owner,SqlConnection connection,SqlTransaction transaction,
        SqlSummaryWorkbookRetainedLink link,SqlSummaryWorkbookRetainedNative preimage,ReassignmentStage prepared)
        : SqlSummaryWorkbookPart.Prepared
    {
        private ReassignmentStage? pending=prepared;

        internal SqlSummaryWorkbookRetainedStaged Take(SqlMaterialSupplierCreateCommand command,SqlConnection conn,SqlTransaction tx,
            SqlSummaryWorkbookRetainedLink requested,bool reversing,SqlSummaryWorkbookRetainedNative current)
        {
            if(!ReferenceEquals(owner,command) || !ReferenceEquals(connection,conn) || !ReferenceEquals(transaction,tx) ||
                !ReferenceEquals(tx.Connection,conn) || requested!=link ||
                !owner.MatchesRetainedLink(link,reversing,preimage.CatalogId,preimage.Current) ||
                !CatalogMatches(link.AfterCatalogId,current.CatalogId) || current.Current!=preimage.Current ||
                current.OwnSupplierProof!=preimage.OwnSupplierProof || reversing && current.CatalogId!=preimage.CatalogId ||
                ReadWorkbookRetainedProcurement(conn,tx,owner.original.PositionId,default)!=preimage.Current)
                throw InvalidLink();
            var stage=Interlocked.Exchange(ref pending,null)??throw InvalidLink();
            var renamed=owner.RebaseRetainedRow(link,true,current.CatalogId);
            stage.RequireOriginalState([renamed]);
            var (supplier,to)=stage.Write(current.DirectoryProof);
            var actual=ReadWorkbookRetainedProcurement(conn,tx,owner.original.PositionId,default);
            if(actual is null || !SameRetained(link.Before,actual) || actual.Supplier!=to.Single() ||
                actual.Supplier==preimage.Current.Supplier || actual.UpdatedAt is not {} at || at==default || actual.UpdatedBy is not {} by)
                throw InvalidLink();
            var proof=new CreatedProof(actual.ProcurementId,at,by,supplier);
            var intent=owner.Intent;
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=owner.EncodeProof(intent,proof)};
            var exact=owner.RetainedArtifact(link,proof,new(intent),reversing);
            if(exact.Current!=actual)throw InvalidLink();
            return new(receipt,(c,t,terminal)=>
            {
                if(!ReferenceEquals(conn,c) || !ReferenceEquals(tx,t) || !ReferenceEquals(tx.Connection,conn) ||
                    terminal.DirectoryProof is not null || terminal.CatalogId!=current.CatalogId || terminal.Current!=actual || terminal.OwnSupplierProof!=exact ||
                    ReadWorkbookRetainedProcurement(conn,tx,owner.original.PositionId,default)!=actual)
                    throw InvalidLink();
                var terminalRow=owner.RebaseRetainedRow(link,!reversing,current.CatalogId);
                owner.RequireSummaryLeaf(conn,tx,default);
                owner.RequireDirectoryForRetained(conn,tx,supplier);
                if(!owner.MatchesReassignment(conn,tx,to,out _,[terminalRow]))throw InvalidLink();
            });
        }
    }

    private void RequireDirectoryForRetained(SqlConnection conn,SqlTransaction tx,SqlServerSuppliers.Identity supplier) =>
        RequireDirectory(conn,tx,rows.Select(OldSupplier).ToArray(),supplier);

    private SqlSummaryWorkbookPart.Prepared PrepareRetainedSupplier(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
        SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative preimage)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=System.Data.IsolationLevel.ReadCommitted ||
            preimage.DirectoryProof is not null || !MatchesRetainedLink(link,reversing,preimage.CatalogId,preimage.Current) ||
            previous.HasValue!=(priorArtifact is not null))throw InvalidLink();
        var prior=previous is {} history?DecodeRetainedArtifact(priorArtifact!,history):null;
        var expected=prior is not null && previous is {} identity?RetainedArtifact(link,prior,identity,!reversing):null;
        if(preimage.OwnSupplierProof!=expected || expected is not null && expected.Current!=preimage.Current ||
            ReadWorkbookRetainedProcurement(conn,tx,original.PositionId,default)!=preimage.Current)
            throw InvalidLink();
        var stage=PrepareReassignmentEffects(conn,tx,rows[0],workbook:true,prior);
        return new RetainedSupplierPrepared(this,conn,tx,link,preimage,stage);
    }
}
