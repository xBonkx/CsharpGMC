using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlMixedCellWriteCommand
{
    private sealed record SummaryPrior(SqlWriteGeneratedIds.RequestIdentity Owner,byte[] Envelope,byte[]?[] Parts,string[] ChildFingerprints);
    private sealed record SummaryLinkState(SqlSummaryWorkbookSupplierLink Link,bool Removing,long? ResolvedCurrentCatalog);
    private readonly SummaryLinkState? stagedLink;
    private sealed record RetainedState(SqlSummaryWorkbookRetainedLink Link,bool Reversing,
        SqlSummaryWorkbookRetainedProcurement Current,long? CurrentCatalog);
    private readonly RetainedState? stagedRetained;
    private readonly int linkedIdentityIndex=-1;
    private readonly int linkedSupplierIndex=-1;
    private readonly SqlSummaryWorkbookPart[]? stagedWorkbook;
    private readonly SummaryPrior? stagedPrior;
    internal bool UsesStagedSummaryWorkbook=>stagedWorkbook is not null;

    internal static SqlMixedCellWriteCommand CreateStagedSummaryWorkbook(string nonce,Guid operation,Guid session,Guid group,
        IEnumerable<SqlSummaryWorkbookPart> parts,SqlSummaryWorkbookSupplierLink? link=null)=>
        new(nonce,operation,session,group,parts,null,link is null?null:new(link,false,link.BeforeCatalogId));

    private SqlMixedCellWriteCommand(string nonce,Guid operation,Guid session,Guid group,
        IEnumerable<SqlSummaryWorkbookPart> source,SummaryPrior? prior,SummaryLinkState? transition=null,RetainedState? retained=null)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || operation==Guid.Empty || session==Guid.Empty || group==Guid.Empty)
            throw InvalidStaged();
        // A part is ordered by its closed domain and first immutable root,
        // never the user's selection order nor the order of SQL OUTPUT IDs.
        // Multiple supplier/financial parts are permitted only on distinct roots.
        var staged=source.Take(MaxCells+2).OrderBy(p=>p.PartKind).ThenBy(p=>p.PositionIds.Count==0?0:p.PositionIds.Min())
            .ThenBy(p=>p.NativeAdapter is SqlPurchasePriceKeyCommand number?(int)number.Field:-1).ToArray();
        if(staged.Length is <1 or >MaxCells+1 || staged.Length==1 && staged[0].PartKind!=SqlSummaryWorkbookPartKind.Financial && staged[0] is not ISqlSummaryWorkbookRetainedIdentityPart ||
            staged.Count(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity)>1 ||
            staged.Count(p=>p.PartKind==SqlSummaryWorkbookPartKind.Transport)>1 ||
            staged.Any(p=>p.Nonce!=nonce || p.Intent.OperationId!=operation || p.Intent.ClientSessionId!=session ||
                p.ArtifactBytes<0 || p.ArtifactBytes>SqlWriteBinaryCodec.MaxPayloadBytes || !StagedKindAllowed(p.PartKind,p.Intent.Kind) ||
                !StagedAdapterMatches(p,nonce)))
            throw InvalidStaged();
        var contract=staged[0].ContractId;var epoch=staged[0].Intent.ProtocolEpoch;
        if(contract<=0 || epoch is null || epoch==Guid.Empty ||
            prior is not null && (prior.Parts.Length!=staged.Length || prior.ChildFingerprints.Length!=staged.Length || prior.Owner.ClientSessionId!=session ||
                prior.Owner.ProtocolEpoch!=epoch || prior.Owner.OperationId==operation) ||
            staged.Any(p=>p.ContractId!=contract || p.Intent.ProtocolEpoch!=epoch ||
                p.Intent.Expectations.Any(e=>e.Target.Entity==SqlWriteEntity.Contract && e.Target.Id!=contract)))
            throw InvalidStaged();
        stagedLink=transition;
        if(transition is {} linkState)
        {
            var link=linkState.Link;var root=link.Before.PositionId;
            linkedIdentityIndex=Array.FindIndex(staged,p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity && p.PositionIds.SequenceEqual([root]));
            linkedSupplierIndex=Array.FindIndex(staged,p=>p.PartKind==SqlSummaryWorkbookPartKind.Supplier && p.PositionIds.SequenceEqual([root]));
            if(link.Before.ContractId!=contract || link.Before.ProtocolEpoch!=epoch || root<=0 || link.Before.ParentId is not null ||
                link.Before.Locked || linkedIdentityIndex<0 || linkedSupplierIndex<0 || linkState.Removing && prior is null ||
                staged[linkedIdentityIndex] is not ISqlSummaryWorkbookLinkedIdentityPart identity || !identity.MatchesSupplierLink(link,linkState.Removing) ||
                staged[linkedSupplierIndex] is not ISqlSummaryWorkbookLinkedSupplierPart supplier ||
                !supplier.MatchesSupplierLink(link,linkState.Removing,linkState.ResolvedCurrentCatalog))throw InvalidStaged();
        }
        if(staged.FirstOrDefault(p=>p is ISqlSummaryWorkbookRetainedIdentityPart) is {} retainedPart &&
            retainedPart is ISqlSummaryWorkbookRetainedIdentityPart retainedIdentity)
        {
            if(stagedLink is not null)throw InvalidStaged();
            var link=retainedIdentity.RetainedLink;var root=link.Before.PositionId;
            stagedRetained=retained??new(link,retainedIdentity.IsReversing,link.Before,link.BeforeCatalogId);
            var state=stagedRetained;
            if(state.Link!=link || state.Reversing!=retainedIdentity.IsReversing || root<=0 || link.Before.ProcurementId<=0 ||
                link.IdentityBefore.ContractId!=contract || link.IdentityBefore.ProtocolEpoch!=epoch ||
                link.IdentityBefore.PositionId!=root || link.IdentityBefore.ParentId is not null || link.IdentityBefore.Locked ||
                link.BeforeIdentity.Id!=root || !retainedPart.PositionIds.SequenceEqual([root]) ||
                !retainedIdentity.MatchesRetainedLink(link,state.Reversing) ||
                state.Current.PositionId!=root || state.Current.ProcurementId!=link.Before.ProcurementId ||
                state.Current.NativeDigest!=link.Before.NativeDigest)throw InvalidStaged();
            linkedIdentityIndex=Array.IndexOf(staged,retainedPart);
            linkedSupplierIndex=Array.FindIndex(staged,p=>p.PartKind==SqlSummaryWorkbookPartKind.Supplier && p.PositionIds.SequenceEqual([root]));
            if(linkedSupplierIndex>=0 && (staged[linkedSupplierIndex] is not ISqlSummaryWorkbookRetainedSupplierPart supplier ||
                !supplier.MatchesRetainedLink(link,state.Reversing,state.CurrentCatalog,state.Current)))throw InvalidStaged();
        }
        else if(retained is not null)throw InvalidStaged();
        long? connectedRoot=stagedLink?.Link.Before.PositionId??stagedRetained?.Link.Before.PositionId;
        // Native leaf/family envelope must not overlap. The reviewed header
        // part has no roots. No part may touch contract owner/state/structure.
        var roots=new HashSet<long>();
        var firstPartByRoot=new Dictionary<long,SqlSummaryWorkbookPart>();
        for(var partIndex=0;partIndex<staged.Length;partIndex++)
        {
            var part=staged[partIndex];
            var ids=part.PositionIds.ToHashSet();
            if(ids.Count!=part.PositionIds.Count || (part.PartKind==SqlSummaryWorkbookPartKind.Transport?ids.Count!=0:ids.Count==0) ||
                ids.Any(id=>id<=0 || !AdmitRoot(id,part,partIndex)) || part.Intent.Changes.Any(c=>
                    c.Target.Entity switch
                    {
                        SqlWriteEntity.Position=>part.PartKind==SqlSummaryWorkbookPartKind.Transport || !ids.Contains(c.Target.Id) ||
                            c.Target.Field is "system_id" or "parent_id" or "stage_src" or "out_of_kp" or "order" or "source_row",
                        SqlWriteEntity.Procurement=>part.PartKind!=SqlSummaryWorkbookPartKind.Supplier,
                        SqlWriteEntity.Contract=>part.PartKind!=SqlSummaryWorkbookPartKind.Transport || c.Target.Id!=contract ||
                            c.Target.Field is not ("transport_cost" or "transport_amount" or "transport_note"),
                        _=>true
                    }))throw InvalidStaged();
        }
        if(roots.Count>MaxCells)throw InvalidStaged();
        bool AdmitRoot(long id,SqlSummaryWorkbookPart part,int index)
        {
            if(roots.Add(id)){firstPartByRoot.Add(id,part);return true;}
            return connectedRoot==id && index==linkedSupplierIndex ||
                IndependentWorkPair(firstPartByRoot[id],part);
        }
        // These are protective ancestor fences of the same immutable ordinary
        // owner. Coalesce only conflict testing, retaining the strongest
        // original mode in the actual combined lock plan. No field or formula
        // read/write dependency is removed.
        var common=new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership}
            .Select(role=>new SqlWriteScopeKey(SqlWriteEntity.Contract,contract,role)).ToHashSet();
        var plans=staged.Select(p=>p.Scope).ToArray();
        var conflictPlans=plans.Select(p=>new SqlWriteScopePlan(p.Requests.Where(r=>!common.Contains(r.Key)))).ToArray();
        for(var i=0;i<plans.Length;i++)
            for(var j=0;j<i;j++)
                if(conflictPlans[i].ConflictsWith(conflictPlans[j]) &&
                    !(connectedRoot is long root && i==linkedSupplierIndex && j==linkedIdentityIndex &&
                        LinkedPairScopesCompatible(conflictPlans[i],conflictPlans[j],root)))throw InvalidStaged();
        var history=prior is null?Array.Empty<SqlWriteExpectation>():
            new[] {new SqlWriteExpectation(new(SqlWriteEntity.Contract,contract,"summary_workbook_history_operation"),SqlWriteValue.From(prior.Owner.OperationId.ToString("N"))),
                new(new(SqlWriteEntity.Contract,contract,"summary_workbook_history_fingerprint"),SqlWriteValue.From(prior.Owner.RequestFingerprint)),
                new(new(SqlWriteEntity.Contract,contract,"summary_workbook_history_artifact"),SqlWriteValue.From(Convert.ToHexString(SHA256.HashData(prior.Envelope))))};
        if(stagedLink is {} linkedEvidence)
            history=history.Append(new(new(SqlWriteEntity.Contract,contract,"summary_workbook_supplier_link"),SqlWriteValue.From(
                SqlActSignatureCommand.Digest(new {linkedEvidence.Link,linkedEvidence.Removing,linkedEvidence.ResolvedCurrentCatalog,
                    Identity=staged[linkedIdentityIndex].Intent.RequestFingerprint,Supplier=staged[linkedSupplierIndex].Intent.RequestFingerprint})))).ToArray();
        if(stagedRetained is {} retainedEvidence)
            history=history.Append(new(new(SqlWriteEntity.Contract,contract,"summary_workbook_retained_procurement"),SqlWriteValue.From(
                SqlActSignatureCommand.Digest(new {retainedEvidence.Link,retainedEvidence.Reversing,retainedEvidence.Current,retainedEvidence.CurrentCatalog,
                    Identity=staged[linkedIdentityIndex].Intent.RequestFingerprint,
                    Supplier=linkedSupplierIndex<0?null:staged[linkedSupplierIndex].Intent.RequestFingerprint})))).ToArray();
        Intent=new(operation,session,FixtureKind,staged.SelectMany(p=>p.Intent.Changes),
            staged.SelectMany(p=>p.Intent.Expectations).Concat(history),group,epoch);
        FixtureNonce=nonce;summaryContractId=contract;orderContractId=null;parts=[];
        stagedWorkbook=staged;stagedPrior=prior;
        scope=new(plans.SelectMany(p=>p.Requests).Concat(history.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))));
        RequiredKinds=Array.AsReadOnly(staged.Select(p=>p.Intent.Kind).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        _=EnvelopeSize(staged);
    }

    private static bool IndependentWorkPair(SqlSummaryWorkbookPart a,SqlSummaryWorkbookPart b)=>
        a.PartKind==SqlSummaryWorkbookPartKind.Financial && b.PartKind==SqlSummaryWorkbookPartKind.Financial &&
        a.NativeAdapter is SqlPurchasePriceKeyCommand first && b.NativeAdapter is SqlPurchasePriceKeyCommand second &&
        first.Field!=second.Field && first.Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        second.Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        !first.HasMarkupCostDependency && !second.HasMarkupCostDependency &&
        // Actual field/dependency scopes must remain independent. No extra
        // coalescing for work pairs, including same physical row.
        !a.Scope.ConflictsWith(b.Scope);

    private static bool LinkedPairScopesCompatible(SqlWriteScopePlan first,SqlWriteScopePlan second,long root)
    {
        // Only the exact linked root's identity/membership and the three
        // native identity fields may overlap in this one proven transition.
        var permitted=new[]{SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Identity}
            .Select(role=>new SqlWriteScopeKey(SqlWriteEntity.Position,root,role))
            .Concat(new[]{"name","unit","catalog_item_id"}.Select(field=>new SqlWriteScopeKey(SqlWriteEntity.Position,root,SqlWriteScopeRole.Field,field))).ToHashSet();
        return !new SqlWriteScopePlan(first.Requests.Where(r=>!permitted.Contains(r.Key)))
            .ConflictsWith(new SqlWriteScopePlan(second.Requests.Where(r=>!permitted.Contains(r.Key))));
    }

    private static bool StagedKindAllowed(SqlSummaryWorkbookPartKind part,string kind)=>part switch
    {
        SqlSummaryWorkbookPartKind.Identity=>kind==SqlSchema32NoteCommand.CommandKind,
        SqlSummaryWorkbookPartKind.Supplier=>kind is SqlProcurementFieldCommand.FixtureKind or SqlMaterialSupplierCreateCommand.FixtureKind,
        SqlSummaryWorkbookPartKind.Financial=>kind==SqlPurchasePriceKeyCommand.FixtureKind,
        SqlSummaryWorkbookPartKind.Transport=>kind==SqlTotalsArticleCommand.FixtureKind,
        _=>false
    };

    private static bool StagedAdapterMatches(SqlSummaryWorkbookPart part,string nonce)
    {
        var native=part.NativeAdapter;
        var intent=native switch
        {
            SqlEstimateIdentityCommand identity when part.PartKind==SqlSummaryWorkbookPartKind.Identity && identity.IsExcelReplacementHistory=>identity.Intent,
            SqlMaterialSupplierCreateCommand supplier when part.PartKind==SqlSummaryWorkbookPartKind.Supplier=>supplier.Intent,
            SqlProcurementFieldCommand supplier when part.PartKind==SqlSummaryWorkbookPartKind.Supplier && supplier.IsOwnedSummarySupplier=>supplier.Intent,
            SqlPurchasePriceKeyCommand number when part.PartKind==SqlSummaryWorkbookPartKind.Financial=>number.Intent,
            SqlTotalsArticleCommand transport when part.PartKind==SqlSummaryWorkbookPartKind.Transport=>transport.Intent,
            _=>null
        };
        return ReferenceEquals(intent,part.Intent) && native.Kind==part.Intent.Kind &&
            SqlWriteProtocolAdmission.RequireFixtureNonce(part.Intent.Kind,native)==nonce &&
            native.PrepareScope(part.Intent).Requests.SequenceEqual(part.Scope.Requests);
    }

    internal bool OwnsStagedSummaryAdmission(SqlWriteIntent intent,string? nonce,IReadOnlyList<string>? kinds)=>
        UsesStagedSummaryWorkbook && ReferenceEquals(Intent,intent) && nonce==FixtureNonce && kinds is not null &&
        RequiredKinds.SequenceEqual(kinds,StringComparer.Ordinal);

    private static int EnvelopeSize(SqlSummaryWorkbookPart[] staged)
    {
        // Outer version, operation, session, epoch, fingerprint, nonce and
        // count; each ordered part includes its domain, child digest and size.
        var bytes=checked(SqlWriteBinaryCodec.JournalHeaderSize(true)+16+staged.Sum(p=>checked(1+32+sizeof(int)+p.ArtifactBytes)));
        SqlWriteGeneratedIds.RequirePayloadSize(bytes);return bytes;
    }

    private byte[] EncodeStagedEnvelope(SqlWriteReceipt[] children)
    {
        var staged=stagedWorkbook??throw InvalidStaged();
        if(children.Length!=staged.Length)throw InvalidStaged();
        var expected=EnvelopeSize(staged);
        using var buffer=new MemoryStream(expected);
        using var writer=new BinaryWriter(buffer);
        SqlWriteBinaryCodec.WriteJournalIdentity(writer,1,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,Intent.RequestFingerprint);
        SqlWriteBinaryCodec.WriteGuid(writer,Guid.ParseExact(FixtureNonce!,"N"));writer.Write(staged.Length);
        for(var i=0;i<staged.Length;i++)
        {
            var part=staged[i];var receipt=children[i];
            if(receipt.OperationId!=part.Intent.OperationId || receipt.ClientSessionId!=part.Intent.ClientSessionId ||
                receipt.RequestFingerprint!=part.Intent.RequestFingerprint ||
                (receipt.GeneratedIdentity?.Length??0)!=part.ArtifactBytes)throw InvalidStaged();
            writer.Write((byte)part.PartKind);writer.Write(Convert.FromHexString(part.Intent.RequestFingerprint));
            writer.Write(part.ArtifactBytes);if(receipt.GeneratedIdentity is {} artifact)writer.Write(artifact);
        }
        writer.Flush();if(buffer.Length!=expected)throw InvalidStaged();return buffer.ToArray();
    }

    private byte[]?[] DecodeStagedEnvelope(SqlWriteReceipt outer)
    {
        var staged=stagedWorkbook??throw InvalidStaged();
        var bytes=outer.GeneratedIdentity??throw InvalidStaged();
        if(outer.OperationId!=Intent.OperationId || outer.ClientSessionId!=Intent.ClientSessionId || outer.RequestFingerprint!=Intent.RequestFingerprint ||
            bytes.Length!=EnvelopeSize(staged))throw InvalidStaged();
        using var reader=new BinaryReader(new MemoryStream(bytes,writable:false));
        if(!SqlWriteBinaryCodec.MatchesJournalIdentity(reader,1,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,Intent.RequestFingerprint) ||
            SqlWriteBinaryCodec.ReadGuid(reader)!=Guid.ParseExact(FixtureNonce!,"N") ||
            SqlWriteBinaryCodec.ReadJournalCount(reader,1+32+sizeof(int),staged.Length)!=staged.Length)throw InvalidStaged();
        var artifacts=new byte[]?[staged.Length];
        for(var i=0;i<staged.Length;i++)
        {
            var part=staged[i];
            if(reader.ReadByte()!=(byte)part.PartKind || !reader.ReadBytes(32).SequenceEqual(Convert.FromHexString(part.Intent.RequestFingerprint)) ||
                reader.ReadInt32()!=part.ArtifactBytes)throw InvalidStaged();
            if(part.ArtifactBytes==0)continue;
            var artifact=new byte[part.ArtifactBytes];reader.BaseStream.ReadExactly(artifact);
            // Every generated native child uses the established protected
            // generated-ID header. Validate its own operation fingerprint,
            // not just the fingerprint in the outer index.
            using var childReader=new BinaryReader(new MemoryStream(artifact,writable:false));
            if(!SqlWriteBinaryCodec.MatchesJournalIdentity(childReader,1,part.Intent.OperationId,part.Intent.ClientSessionId,
                part.Intent.ProtocolEpoch,part.Intent.RequestFingerprint) ||
                SqlWriteBinaryCodec.ReadGuid(childReader)!=Guid.ParseExact(FixtureNonce!,"N"))throw InvalidStaged();
            artifacts[i]=artifact;
        }
        if(reader.BaseStream.Position!=reader.BaseStream.Length)throw InvalidStaged();
        return artifacts;
    }

    internal SqlWriteReceipt HydrateRecordedStagedSummary(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt plain)
    {
        var staged=stagedWorkbook??throw InvalidStaged();
        if(plain.OperationId!=Intent.OperationId || plain.ClientSessionId!=Intent.ClientSessionId ||
            plain.RequestFingerprint!=Intent.RequestFingerprint)throw InvalidStaged();
        var envelope=SqlWriteGeneratedIds.ReadPayload(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),EnvelopeSize(staged),default)
            ??throw InvalidStaged();
        var receipt=new SqlWriteReceipt(Intent,plain.Changes){GeneratedIdentity=envelope};
        var artifacts=DecodeStagedEnvelope(receipt);
        // Link receipts also carry cross-domain generated identity. Prove
        // their typed pairing without reading mutable business rows; a
        // later peer edit must not erase the already confirmed own COMMIT.
        if(stagedLink is not null || stagedRetained is not null)
        {
            var byTarget=receipt.Changes.ToDictionary(c=>c.Target);
            var children=staged.Select((p,i)=>ChildReceipt(p,receipt,artifacts[i],byTarget)).ToArray();
            if(stagedLink is not null)_=ResolveTerminalLink(staged,children);
            if(stagedRetained is not null)_=ResolveRetainedTerminal(staged,children);
        }
        return receipt;
    }

    private static SqlWriteReceipt ChildReceipt(SqlSummaryWorkbookPart part,SqlWriteReceipt outer,byte[]? artifact,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteAppliedChange> byTarget)=>
        new(part.Intent,part.Intent.Changes.Select(c=>byTarget[c.Target])){GeneratedIdentity=artifact};

    private static void RequireEnvelope(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity owner,
        byte[] expected,CancellationToken token)
    {
        var stored=SqlWriteGeneratedIds.ReadPayload(conn,tx,owner,expected.Length,token);
        if(stored is null || !stored.AsSpan().SequenceEqual(expected))throw InvalidStaged();
    }

    internal SqlWriteReceipt ApplyAndRecordStagedSummary(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(stagedWorkbook is not {} staged || tx.IsolationLevel!=System.Data.IsolationLevel.ReadCommitted)throw InvalidStaged();
        try{return ApplyStagedCore(conn,tx,intent,staged);}
        catch(SqlWriteConflictException conflict){throw new SqlWriteConflictException(conflict.Conflict with {Isolated=false});}
    }

    private SqlWriteReceipt ApplyStagedCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,SqlSummaryWorkbookPart[] staged)
    {
        if(stagedPrior is {} prior)RequireEnvelope(conn,tx,prior.Owner,prior.Envelope,default);
        // No DML before every native preimage and prior generated proof has
        // passed. Prepared witnesses live only in this executor transaction.
        var effects=stagedLink is {} linked?ApplyLinkedParts(conn,tx,staged,linked):
            stagedRetained is {} retained && linkedSupplierIndex>=0?ApplyRetainedParts(conn,tx,staged,retained):
            ApplyIndependentParts(conn,tx,staged);
        var children=effects.Select(x=>x.Receipt).ToArray();
        var envelope=EncodeStagedEnvelope(children);
        var receipt=new SqlWriteReceipt(intent,children.SelectMany(x=>x.Changes)){GeneratedIdentity=envelope};
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        foreach(var part in effects)part.VerifyTerminal(conn,tx);
        RequireEnvelope(conn,tx,new(intent),envelope,default);
        return receipt;
    }

    private SqlSummaryWorkbookPart.Staged[] ApplyIndependentParts(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart[] staged)
    {
        var originals=staged.Select((p,i)=>p.ValidatePreimage(conn,tx,stagedPrior?.Parts[i])).ToArray();
        return staged.Select((p,i)=>p.ApplyStaged(conn,tx,originals[i])).ToArray();
    }

    private SqlSummaryWorkbookPart.Staged[] ApplyLinkedParts(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart[] staged,SummaryLinkState linked)
    {
        var identity=(ISqlSummaryWorkbookLinkedIdentityPart)staged[linkedIdentityIndex];
        var supplier=(ISqlSummaryWorkbookLinkedSupplierPart)staged[linkedSupplierIndex];
        var link=linked.Link;
        SqlSummaryWorkbookCreatedProcurement? beforeProcurement=null;
        long? beforeCatalog=link.BeforeCatalogId;
        if(linked.Removing)
        {
            var prior=stagedPrior??throw InvalidStaged();
            beforeCatalog=identity.ResolvePriorSupplierCatalog(link,true,prior.Parts[linkedIdentityIndex]??throw InvalidStaged());
            RequireRenamedCatalog(link,beforeCatalog);
            if(beforeCatalog!=linked.ResolvedCurrentCatalog)throw InvalidStaged();
            beforeProcurement=supplier.ResolvePriorCreatedProcurement(prior.Parts[linkedSupplierIndex]??throw InvalidStaged());
            RequireCreatedProcurement(link,beforeProcurement,prior.Owner.OperationId,prior.Owner.ClientSessionId,
                prior.Owner.ProtocolEpoch,prior.ChildFingerprints[linkedSupplierIndex]);
        }
        var preimage=new SqlSummaryWorkbookTransitionNative(beforeCatalog,beforeProcurement);
        var originals=staged.Select((p,i)=>i==linkedIdentityIndex?
            identity.ValidateLinkedPreimage(conn,tx,stagedPrior?.Parts[i],link,linked.Removing,beforeProcurement):
            i==linkedSupplierIndex?supplier.ValidateLinkedPreimage(conn,tx,stagedPrior?.Parts[i],link,linked.Removing,preimage):
                p.ValidatePreimage(conn,tx,stagedPrior?.Parts[i])).ToArray();
        // Both BEFORE proofs above must be complete before either native
        // change. On inverse the supplier's own generated procurement is
        // deleted first, so the identity writer sees the original absence.
        SqlSummaryWorkbookLinkedStaged identityEffect,supplierEffect;
        long? afterCatalog;
        if(linked.Removing)
        {
            supplierEffect=supplier.ApplyLinked(conn,tx,originals[linkedSupplierIndex],link,true,preimage);
            identityEffect=identity.ApplyLinked(conn,tx,originals[linkedIdentityIndex],link,true);
            afterCatalog=identity.ResolveSupplierCatalog(link,true,identityEffect.Receipt);
            if(afterCatalog!=beforeCatalog)throw InvalidStaged();
        }
        else
        {
            identityEffect=identity.ApplyLinked(conn,tx,originals[linkedIdentityIndex],link,false);
            afterCatalog=identity.ResolveSupplierCatalog(link,false,identityEffect.Receipt);
            RequireRenamedCatalog(link,afterCatalog);
            supplierEffect=supplier.ApplyLinked(conn,tx,originals[linkedSupplierIndex],link,false,new(afterCatalog,null));
        }
        var own=supplier.ResolveCreatedProcurement(supplierEffect.Receipt);
        RequireCreatedProcurement(link,own,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,
            staged[linkedSupplierIndex].Intent.RequestFingerprint);
        var terminal=new SqlSummaryWorkbookTransitionNative(afterCatalog,own);
        return staged.Select((p,i)=>i==linkedIdentityIndex?
            new SqlSummaryWorkbookPart.Staged(identityEffect.Receipt,(c,t)=>identityEffect.VerifyTerminal(c,t,terminal)):
            i==linkedSupplierIndex?new SqlSummaryWorkbookPart.Staged(supplierEffect.Receipt,(c,t)=>supplierEffect.VerifyTerminal(c,t,terminal)):
                p.ApplyStaged(conn,tx,originals[i])).ToArray();
    }

    private static void RequireRenamedCatalog(SqlSummaryWorkbookSupplierLink link,long? actual)
    {
        if(actual is not >0 || link.AfterCatalogId is >0 && actual!=link.AfterCatalogId)throw InvalidStaged();
    }

    private static void RequireCreatedProcurement(SqlSummaryWorkbookSupplierLink link,SqlSummaryWorkbookCreatedProcurement proof,
        Guid op,Guid session,Guid? epoch,string fingerprint)
    {
        if(proof.PositionId!=link.Before.PositionId || proof.ProcurementId<=0 || proof.SupplierId<=0 ||
            proof.OperationId!=op || proof.Session!=session || proof.Epoch!=epoch || proof.Fingerprint!=fingerprint)throw InvalidStaged();
    }

    private SqlSummaryWorkbookTransitionNative ResolveTerminalLink(SqlSummaryWorkbookPart[] staged,SqlWriteReceipt[] children)
    {
        var linked=stagedLink??throw InvalidStaged();var link=linked.Link;
        var identity=(ISqlSummaryWorkbookLinkedIdentityPart)staged[linkedIdentityIndex];
        var supplier=(ISqlSummaryWorkbookLinkedSupplierPart)staged[linkedSupplierIndex];
        var catalog=identity.ResolveSupplierCatalog(link,linked.Removing,children[linkedIdentityIndex]);
        RequireRenamedCatalog(link,catalog);
        var own=supplier.ResolveCreatedProcurement(children[linkedSupplierIndex]);
        RequireCreatedProcurement(link,own,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,staged[linkedSupplierIndex].Intent.RequestFingerprint);
        return new(catalog,own);
    }

    private SqlSummaryWorkbookPart.Staged[] ApplyRetainedParts(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart[] staged,RetainedState retained)
    {
        var identity=(ISqlSummaryWorkbookRetainedIdentityPart)staged[linkedIdentityIndex];
        var supplier=(ISqlSummaryWorkbookRetainedSupplierPart)staged[linkedSupplierIndex];
        var link=retained.Link;
        SqlSummaryWorkbookRetainedProof? oldProof=null;long? renamed=null;
        if(stagedPrior is {} prior)
        {
            renamed=identity.ResolvePriorRetainedCatalog(link,retained.Reversing,prior.Parts[linkedIdentityIndex]??throw InvalidStaged());
            RequireRetainedCatalog(link,renamed);
            oldProof=supplier.ResolvePriorRetainedProcurement(link,prior.Parts[linkedSupplierIndex]??throw InvalidStaged());
            RequireRetainedProof(link,oldProof,prior.Owner.OperationId,prior.Owner.ClientSessionId,prior.Owner.ProtocolEpoch,
                prior.ChildFingerprints[linkedSupplierIndex]);
            if(oldProof.Current!=retained.Current || retained.Reversing && renamed!=retained.CurrentCatalog)throw InvalidStaged();
        }
        else if(retained.Reversing || retained.Current!=link.Before)throw InvalidStaged();
        var supplierPre=new SqlSummaryWorkbookRetainedNative(retained.CurrentCatalog,retained.Current,oldProof);
        var identityPre=new SqlSummaryWorkbookRetainedNative(renamed??retained.CurrentCatalog,retained.Current,oldProof);
        var originals=staged.Select((p,i)=>i==linkedIdentityIndex?
            identity.ValidateRetainedPreimage(conn,tx,stagedPrior?.Parts[i],link,retained.Reversing,identityPre):
            i==linkedSupplierIndex?supplier.ValidateRetainedPreimage(conn,tx,stagedPrior?.Parts[i],link,retained.Reversing,supplierPre):
                p.ValidatePreimage(conn,tx,stagedPrior?.Parts[i])).ToArray();
        SqlSummaryWorkbookRetainedStaged identityEffect,supplierEffect;
        SqlSummaryWorkbookRetainedProof current;
        long? afterCatalog;
        if(retained.Reversing)
        {
            supplierEffect=supplier.ApplyRetained(conn,tx,originals[linkedSupplierIndex],link,true,supplierPre with {CatalogId=renamed});
            current=supplier.ResolveRetainedProcurement(link,supplierEffect.Receipt);
            RequireRetainedProof(link,current,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,staged[linkedSupplierIndex].Intent.RequestFingerprint);
            identityEffect=identity.ApplyRetained(conn,tx,originals[linkedIdentityIndex],link,true,new(renamed,current.Current,current));
            afterCatalog=identity.ResolveRetainedCatalog(link,true,identityEffect.Receipt);
            if(afterCatalog!=renamed)throw InvalidStaged();
        }
        else
        {
            identityEffect=identity.ApplyRetained(conn,tx,originals[linkedIdentityIndex],link,false,identityPre);
            afterCatalog=identity.ResolveRetainedCatalog(link,false,identityEffect.Receipt);
            RequireRetainedCatalog(link,afterCatalog);
            supplierEffect=supplier.ApplyRetained(conn,tx,originals[linkedSupplierIndex],link,false,new(afterCatalog,retained.Current,oldProof));
            current=supplier.ResolveRetainedProcurement(link,supplierEffect.Receipt);
            RequireRetainedProof(link,current,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,staged[linkedSupplierIndex].Intent.RequestFingerprint);
        }
        var terminal=new SqlSummaryWorkbookRetainedNative(afterCatalog,current.Current,current);
        return staged.Select((p,i)=>i==linkedIdentityIndex?
            new SqlSummaryWorkbookPart.Staged(identityEffect.Receipt,(c,t)=>identityEffect.VerifyTerminal(c,t,terminal)):
            i==linkedSupplierIndex?new SqlSummaryWorkbookPart.Staged(supplierEffect.Receipt,(c,t)=>supplierEffect.VerifyTerminal(c,t,terminal)):
                p.ApplyStaged(conn,tx,originals[i])).ToArray();
    }

    private static void RequireRetainedCatalog(SqlSummaryWorkbookRetainedLink link,long? actual)
    {
        if(actual is not >0 || link.AfterCatalogId is >0 && actual!=link.AfterCatalogId)throw InvalidStaged();
    }

    private static void RequireRetainedProof(SqlSummaryWorkbookRetainedLink link,SqlSummaryWorkbookRetainedProof proof,
        Guid op,Guid session,Guid? epoch,string fingerprint)
    {
        if(proof.Current.PositionId!=link.Before.PositionId || proof.Current.ProcurementId!=link.Before.ProcurementId ||
            proof.Current.NativeDigest!=link.Before.NativeDigest || proof.OperationId!=op || proof.Session!=session ||
            proof.Epoch!=epoch || proof.Fingerprint!=fingerprint)throw InvalidStaged();
    }

    private SqlSummaryWorkbookRetainedNative ResolveRetainedTerminal(SqlSummaryWorkbookPart[] staged,SqlWriteReceipt[] children)
    {
        var retained=stagedRetained??throw InvalidStaged();var link=retained.Link;
        var identity=(ISqlSummaryWorkbookRetainedIdentityPart)staged[linkedIdentityIndex];
        var catalog=identity.ResolveRetainedCatalog(link,retained.Reversing,children[linkedIdentityIndex]);
        RequireRetainedCatalog(link,catalog);
        if(linkedSupplierIndex<0)return new(catalog,retained.Current,null);
        var supplier=(ISqlSummaryWorkbookRetainedSupplierPart)staged[linkedSupplierIndex];
        var proof=supplier.ResolveRetainedProcurement(link,children[linkedSupplierIndex]);
        RequireRetainedProof(link,proof,Intent.OperationId,Intent.ClientSessionId,Intent.ProtocolEpoch,staged[linkedSupplierIndex].Intent.RequestFingerprint);
        return new(catalog,proof.Current,proof);
    }

    private SqlMixedCellWriteCommand CreateStagedSummaryInverse(Guid session,SqlWriteExecutionResult result,Guid operation)
    {
        var staged=stagedWorkbook??throw InvalidStaged();
        var confirmed=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        if(operation==Intent.OperationId)throw InvalidStaged();
        _=SqlWriteUndoStep.FromConfirmed(session,Intent,result);
        var artifacts=DecodeStagedEnvelope(confirmed);
        var byTarget=confirmed.Changes.ToDictionary(c=>c.Target);
        var children=staged.Select((p,i)=>ChildReceipt(p,confirmed,artifacts[i],byTarget)).ToArray();
        var terminal=stagedLink is null?null:ResolveTerminalLink(staged,children);
        var retainedTerminal=stagedRetained is null?null:ResolveRetainedTerminal(staged,children);
        var inverses=staged.Select((p,i)=>
        {
            var childResult=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,children[i]);
            return stagedLink is {} linked && i==linkedSupplierIndex?
                ((ISqlSummaryWorkbookLinkedSupplierPart)p).CreateTransitionInverse(session,childResult,operation,linked.Link,terminal!.CatalogId):
                stagedRetained is {} retained && i==linkedSupplierIndex?
                    ((ISqlSummaryWorkbookRetainedSupplierPart)p).CreateRetainedTransitionInverse(session,childResult,operation,retained.Link,retainedTerminal!.CatalogId):
                    p.CreateInverse(session,childResult,operation);
        }).ToArray();
        if(inverses.Where((p,i)=>p.PartKind!=staged[i].PartKind ||
            !p.PositionIds.Order().SequenceEqual(staged[i].PositionIds.Order()) ||
            !p.Intent.Changes.SequenceEqual(staged[i].Intent.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)))).Any())
            throw InvalidStaged();
        var inverse=new SqlMixedCellWriteCommand(FixtureNonce!,operation,session,Intent.AtomicGroupId!.Value,inverses,
            new(new(Intent),confirmed.GeneratedIdentity!.ToArray(),artifacts,staged.Select(p=>p.Intent.RequestFingerprint).ToArray()),
            stagedLink is {} linkedState?new(linkedState.Link,!linkedState.Removing,linkedState.Removing?linkedState.Link.BeforeCatalogId:terminal!.CatalogId):null,
            stagedRetained is {} retainedState?new(retainedState.Link,!retainedState.Reversing,retainedTerminal!.Current,
                retainedState.Reversing?retainedState.Link.BeforeCatalogId:retainedTerminal.CatalogId):null);
        // Some exact native generated-ID history parts require extra immutable
        // prior-proof dependencies; all logical changes still must be the precise inverse.
        if(!inverse.Intent.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected))))
            throw InvalidStaged();
        return inverse;
    }

    private IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadStagedSummaryReceipt(SqlConnection conn,SqlTransaction tx,
        SqlWriteReceipt outer,CancellationToken token)
    {
        var staged=stagedWorkbook??throw InvalidStaged();
        var artifacts=DecodeStagedEnvelope(outer);
        RequireEnvelope(conn,tx,new(Intent),outer.GeneratedIdentity!,token);
        var byTarget=outer.Changes.ToDictionary(c=>c.Target);
        var values=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var children=staged.Select((p,i)=>ChildReceipt(p,outer,artifacts[i],byTarget)).ToArray();
        var terminal=stagedLink is null?null:ResolveTerminalLink(staged,children);
        var retainedTerminal=stagedRetained is null?null:ResolveRetainedTerminal(staged,children);
        for(var i=0;i<staged.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var child=children[i];
            var actual=(stagedLink is {} linked && i==linkedIdentityIndex?
                ((ISqlSummaryWorkbookLinkedIdentityPart)staged[i]).ReadLinkedReceiptValues(conn,tx,child,linked.Link,linked.Removing,terminal!,token):
                stagedLink is {} supplierLink && i==linkedSupplierIndex?
                    ((ISqlSummaryWorkbookLinkedSupplierPart)staged[i]).ReadLinkedReceiptValues(conn,tx,child,supplierLink.Link,supplierLink.Removing,terminal!,token):
                    stagedRetained is {} retained && linkedSupplierIndex>=0 && i==linkedIdentityIndex?
                        ((ISqlSummaryWorkbookRetainedIdentityPart)staged[i]).ReadRetainedReceiptValues(conn,tx,child,retained.Link,retained.Reversing,retainedTerminal!,token):
                        stagedRetained is {} retainedSupplier && i==linkedSupplierIndex?
                            ((ISqlSummaryWorkbookRetainedSupplierPart)staged[i]).ReadRetainedReceiptValues(conn,tx,child,retainedSupplier.Link,retainedSupplier.Reversing,retainedTerminal!,token):
                            staged[i].ReadConfirmedReceiptValues(conn,tx,child,token))??throw InvalidStaged();
            foreach(var change in child.Changes)
                if(!actual.TryGetValue(change.Target,out var value) || !change.After.Equals(value) || !values.TryAdd(change.Target,value))
                    throw InvalidStaged();
        }
        return values;
    }

    private static SqlWriteDependencyException InvalidStaged()=>new("Исходные области, части или квитанция смешанной Сводной не подтверждены.");
}
