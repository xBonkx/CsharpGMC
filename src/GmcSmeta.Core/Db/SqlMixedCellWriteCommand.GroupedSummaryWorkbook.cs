using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlMixedCellWriteCommand
{
    private static IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> InitialGroupState(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links)
        =>links.ToDictionary(p=>p.Key,p=>p.Value switch
        {
            {Missing:{ } first,Retained:null}=>new SqlSummaryWorkbookRootNative(first.BeforeCatalogId,null,null,null),
            {Missing:null,Retained:{ } retained}=>new(retained.BeforeCatalogId,null,retained.Before,null),
            _=>throw InvalidStaged()
        });

    private static IReadOnlyDictionary<int,long> ValidateGroupedPairs(SqlSummaryWorkbookPart[] staged,int identityIndex,
        GroupedState group,long contract,Guid epoch)
    {
        var owned=staged[identityIndex].PositionIds.ToHashSet();
        var result=new Dictionary<int,long>();
        var byRoot=staged.Select((p,i)=>(p,i)).Where(x=>x.p.PartKind==SqlSummaryWorkbookPartKind.Supplier && x.p.PositionIds.Count==1)
            .ToDictionary(x=>x.p.PositionIds.Single(),x=>x.i);
        foreach(var (root,link) in group.Links)
        {
            var current=group.Current[root];
            if(root<=0 || !owned.Contains(root))throw InvalidStaged();
            if(link is {Missing:{} missing,Retained:null})
            {
                var before=missing.Before;
                if(before.PositionId!=root || before.ContractId!=contract || before.ProtocolEpoch!=epoch ||
                    before.ParentId is not null || before.Locked || current.Retained is not null || current.RetainedReceipt is not null ||
                    !byRoot.TryGetValue(root,out var i) || staged[i] is not ISqlSummaryWorkbookLinkedSupplierPart supplier ||
                    !supplier.MatchesSupplierLink(missing,group.Reversing,current.CatalogId) ||
                    group.Reversing && current.Created is null)throw InvalidStaged();
                result.Add(i,root);
            }
            else if(link is {Missing:null,Retained:{} retained})
            {
                var before=retained.IdentityBefore;
                if(before.PositionId!=root || before.ContractId!=contract || before.ProtocolEpoch!=epoch ||
                    before.ParentId is not null || before.Locked || retained.BeforeIdentity.Id!=root ||
                    current.Created is not null || current.Retained is not {} native ||
                    native.PositionId!=root || native.ProcurementId!=retained.Before.ProcurementId ||
                    native.NativeDigest!=retained.Before.NativeDigest)throw InvalidStaged();
                if(byRoot.TryGetValue(root,out var i))
                {
                    if(staged[i] is not ISqlSummaryWorkbookRetainedSupplierPart supplier ||
                        !supplier.MatchesRetainedLink(retained,group.Reversing,current.CatalogId,native))throw InvalidStaged();
                    result.Add(i,root);
                }
                else if(current.RetainedReceipt is not null || native!=retained.Before)throw InvalidStaged();
            }
            else throw InvalidStaged();
        }
        return result;
    }

    private static SqlSummaryWorkbookTransitionNative MissingNative(SqlSummaryWorkbookRootNative value)=>
        new(value.CatalogId,value.Created);
    private static SqlSummaryWorkbookRetainedNative RetainedNative(SqlSummaryWorkbookRootNative value)=>
        new(value.CatalogId,value.Retained??throw InvalidStaged(),value.RetainedReceipt);

    private SqlSummaryWorkbookPart.Staged[] ApplyGroupedParts(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart[] staged,GroupedState group)
    {
        var identity=(ISqlSummaryWorkbookGroupedIdentityPart)staged[groupedIdentityIndex];
        var suppliers=groupedSupplierRoots??throw InvalidStaged();
        var priorCatalog=stagedPrior is {} prior
            ?identity.ResolvePriorRootCatalogs(group.Links,group.Reversing,prior.Parts[groupedIdentityIndex]??throw InvalidStaged())
            :null;
        if(priorCatalog is not null && !priorCatalog.Keys.ToHashSet().SetEquals(group.Links.Keys))throw InvalidStaged();
        if(group.Reversing && priorCatalog is null)throw InvalidStaged();

        var supplierPre=group.Current.ToDictionary(p=>p.Key,p=>p.Value);
        var identityPre=group.Current.ToDictionary(p=>p.Key,p=>p.Value);
        var currentProofs=group.Current.ToDictionary(p=>p.Key,p=>p.Value);
        foreach(var (index,root) in suppliers)
        {
            var link=group.Links[root];var current=group.Current[root];
            if(link.Missing is {} missing)
            {
                SqlSummaryWorkbookCreatedProcurement? proof=null;
                if(group.Reversing)
                {
                    var history=stagedPrior??throw InvalidStaged();
                    proof=((ISqlSummaryWorkbookLinkedSupplierPart)staged[index]).ResolvePriorCreatedProcurement(history.Parts[index]??throw InvalidStaged());
                    RequireCreatedProcurement(missing,proof,history.Owner.OperationId,history.Owner.ClientSessionId,history.Owner.ProtocolEpoch,history.ChildFingerprints[index]);
                    if(current.Created!=proof)throw InvalidStaged();
                }
                supplierPre[root]=current with {Created=proof};
                identityPre[root]=supplierPre[root];
            }
            else if(link.Retained is {} retained)
            {
                SqlSummaryWorkbookRetainedProof? proof=null;
                if(stagedPrior is {} history)
                {
                    proof=((ISqlSummaryWorkbookRetainedSupplierPart)staged[index]).ResolvePriorRetainedProcurement(retained,history.Parts[index]??throw InvalidStaged());
                    RequireRetainedProof(retained,proof,history.Owner.OperationId,history.Owner.ClientSessionId,history.Owner.ProtocolEpoch,history.ChildFingerprints[index]);
                    if(current.RetainedReceipt!=proof || current.Retained!=proof.Current)throw InvalidStaged();
                }
                else if(current.Retained!=retained.Before || current.RetainedReceipt is not null)throw InvalidStaged();
                identityPre[root]=supplierPre[root]=current with {RetainedReceipt=proof};
            }
            else throw InvalidStaged();
        }
        if(priorCatalog is not null)
            foreach(var (root,catalog) in priorCatalog)
            {
                RequireGroupCatalog(group.Links[root],catalog);
                if(group.Reversing && supplierPre[root].CatalogId!=catalog)throw InvalidStaged();
                identityPre[root]=identityPre[root] with {CatalogId=catalog};
            }

        // Every private native phase sees its exact preimage before any
        // mutation. Inverse supplier proof is read from the immutable outer
        // artifact, never recovered by a fresh row lookup.
        var originals=staged.Select((part,i)=>
        {
            var artifact=stagedPrior?.Parts[i];
            if(i==groupedIdentityIndex)return identity.ValidateGroupedPreimage(conn,tx,artifact,group.Links,group.Reversing,identityPre);
            if(!suppliers.TryGetValue(i,out var root))return part.ValidatePreimage(conn,tx,artifact);
            var link=group.Links[root];
            return link.Missing is {} missing?((ISqlSummaryWorkbookLinkedSupplierPart)part).ValidateLinkedPreimage(conn,tx,artifact,missing,group.Reversing,MissingNative(supplierPre[root])):
                ((ISqlSummaryWorkbookRetainedSupplierPart)part).ValidateRetainedPreimage(conn,tx,artifact,link.Retained!,group.Reversing,RetainedNative(supplierPre[root]));
        }).ToArray();

        var directory=new StagedDirectoryTracker(Intent,FixtureNonce!);
        var linkedStages=new Dictionary<int,SqlSummaryWorkbookGroupedStaged>();
        void ApplySupplier(int index,long root,long? afterCatalog)
        {
            var part=staged[index];var link=group.Links[root];var current=supplierPre[root] with {CatalogId=afterCatalog};
            if(link.Missing is {} missing)
            {
                var supplier=(ISqlSummaryWorkbookLinkedSupplierPart)part;
                var native=supplier.ApplyLinked(conn,tx,originals[index],missing,group.Reversing,
                    MissingNative(current) with {DirectoryProof=directory.Prior(part)});
                directory.Accept(part,native.Receipt);
                var proof=supplier.ResolveCreatedProcurement(native.Receipt);
                RequireCreatedProcurement(missing,proof,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,part.Intent.RequestFingerprint);
                currentProofs[root]=current with {Created=proof};
                linkedStages.Add(index,new(native.Receipt,(c,t,terminal)=>native.VerifyTerminal(c,t,MissingNative(terminal[root]))));
            }
            else
            {
                var retained=link.Retained??throw InvalidStaged();var supplier=(ISqlSummaryWorkbookRetainedSupplierPart)part;
                var native=supplier.ApplyRetained(conn,tx,originals[index],retained,group.Reversing,
                    RetainedNative(current) with {DirectoryProof=directory.Prior(part)});
                directory.Accept(part,native.Receipt);
                var proof=supplier.ResolveRetainedProcurement(retained,native.Receipt);
                RequireRetainedProof(retained,proof,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,part.Intent.RequestFingerprint);
                currentProofs[root]=current with {Retained=proof.Current,RetainedReceipt=proof};
                linkedStages.Add(index,new(native.Receipt,(c,t,terminal)=>native.VerifyTerminal(c,t,RetainedNative(terminal[root]))));
            }
        }

        if(group.Reversing)
            foreach(var (i,root) in suppliers.OrderBy(p=>p.Key))ApplySupplier(i,root,priorCatalog![root]);
        var atIdentity=group.Reversing?identityPre.ToDictionary(p=>p.Key,p=>
            currentProofs[p.Key] with {CatalogId=p.Value.CatalogId}):identityPre;
        var identityEffect=identity.ApplyGrouped(conn,tx,originals[groupedIdentityIndex],group.Links,group.Reversing,atIdentity);
        linkedStages.Add(groupedIdentityIndex,identityEffect);
        var catalogs=identity.ResolveRootCatalogs(group.Links,group.Reversing,identityEffect.Receipt);
        if(!catalogs.Keys.ToHashSet().SetEquals(group.Links.Keys))throw InvalidStaged();
        foreach(var (root,catalog) in catalogs)
        {
            RequireGroupCatalog(group.Links[root],catalog);
            if(group.Reversing && priorCatalog![root]!=catalog)throw InvalidStaged();
            currentProofs[root]=currentProofs[root] with {CatalogId=catalog};
        }
        if(!group.Reversing)
            foreach(var (i,root) in suppliers.OrderBy(p=>p.Key))ApplySupplier(i,root,catalogs[root]);

        // The final maps are sealed before any terminal callback is exposed.
        var terminal=new System.Collections.ObjectModel.ReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>(currentProofs);
        return staged.Select((part,i)=>linkedStages.TryGetValue(i,out var linked)?
            new SqlSummaryWorkbookPart.Staged(linked.Receipt,(c,t)=>linked.VerifyTerminal(c,t,terminal)):
            directory.Apply(conn,tx,part,originals[i])).ToArray();
    }

    private static void RequireGroupCatalog(SqlSummaryWorkbookRootLink link,long? actual)
    {
        if(link.Missing is {} missing)
        {
            if(missing.PreserveIdentity)
            {
                if(missing.Before.Name!=missing.AfterName || missing.Before.Unit!=missing.AfterUnit ||
                    missing.BeforeCatalogId!=missing.AfterCatalogId || actual!=missing.BeforeCatalogId)throw InvalidStaged();
            }
            else RequireRenamedCatalog(missing,actual);
        }
        else if(link.Retained is {} retained)
        {
            if(retained.PreserveIdentity)
            {
                if(retained.IdentityBefore.Name!=retained.AfterName || retained.IdentityBefore.Unit!=retained.AfterUnit ||
                    retained.BeforeCatalogId!=retained.AfterCatalogId || actual!=retained.BeforeCatalogId)throw InvalidStaged();
            }
            else RequireRetainedCatalog(retained,actual);
        }
        else throw InvalidStaged();
    }

    private IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> ResolveGroupedTerminal(SqlSummaryWorkbookPart[] staged,SqlWriteReceipt[] children)
    {
        var group=stagedGrouped??throw InvalidStaged();
        var suppliers=groupedSupplierRoots??throw InvalidStaged();
        var identity=(ISqlSummaryWorkbookGroupedIdentityPart)staged[groupedIdentityIndex];
        var catalogs=identity.ResolveRootCatalogs(group.Links,group.Reversing,children[groupedIdentityIndex]);
        if(!catalogs.Keys.ToHashSet().SetEquals(group.Links.Keys))throw InvalidStaged();
        var result=group.Current.ToDictionary(p=>p.Key,p=>p.Value with {CatalogId=catalogs[p.Key]});
        foreach(var (root,catalog) in catalogs)RequireGroupCatalog(group.Links[root],catalog);
        foreach(var (index,root) in suppliers)
        {
            var link=group.Links[root];var part=staged[index];
            if(link.Missing is {} missing)
            {
                var proof=((ISqlSummaryWorkbookLinkedSupplierPart)part).ResolveCreatedProcurement(children[index]);
                RequireCreatedProcurement(missing,proof,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,part.Intent.RequestFingerprint);
                result[root]=result[root] with {Created=proof};
            }
            else if(link.Retained is {} retained)
            {
                var proof=((ISqlSummaryWorkbookRetainedSupplierPart)part).ResolveRetainedProcurement(retained,children[index]);
                RequireRetainedProof(retained,proof,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,part.Intent.RequestFingerprint);
                result[root]=result[root] with {Retained=proof.Current,RetainedReceipt=proof};
            }
            else throw InvalidStaged();
        }
        return result;
    }

    private static long? BeforeCatalog(SqlSummaryWorkbookRootLink link)=>
        link.Missing is {} missing?missing.BeforeCatalogId:link.Retained is {} retained?retained.BeforeCatalogId:throw InvalidStaged();
}
