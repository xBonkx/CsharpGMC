using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlMixedCellWriteCommand
{
    private sealed record SummaryPrior(SqlWriteGeneratedIds.RequestIdentity Owner,byte[] Envelope,byte[]?[] Parts);
    private readonly SqlSummaryWorkbookPart[]? stagedWorkbook;
    private readonly SummaryPrior? stagedPrior;
    internal bool UsesStagedSummaryWorkbook=>stagedWorkbook is not null;

    internal static SqlMixedCellWriteCommand CreateStagedSummaryWorkbook(string nonce,Guid operation,Guid session,Guid group,
        IEnumerable<SqlSummaryWorkbookPart> parts)=>new(nonce,operation,session,group,parts,null);

    private SqlMixedCellWriteCommand(string nonce,Guid operation,Guid session,Guid group,
        IEnumerable<SqlSummaryWorkbookPart> source,SummaryPrior? prior)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || operation==Guid.Empty || session==Guid.Empty || group==Guid.Empty)
            throw InvalidStaged();
        var staged=source.Take(5).OrderBy(p=>p.PartKind).ToArray();
        if(staged.Length is <2 or >4 || staged.Select(p=>p.PartKind).Distinct().Count()!=staged.Length ||
            staged.Any(p=>p.Nonce!=nonce || p.Intent.OperationId!=operation || p.Intent.ClientSessionId!=session ||
                p.ArtifactBytes<0 || p.ArtifactBytes>SqlWriteBinaryCodec.MaxPayloadBytes || !StagedKindAllowed(p.PartKind,p.Intent.Kind) ||
                !StagedAdapterMatches(p,nonce)))
            throw InvalidStaged();
        var contract=staged[0].ContractId;var epoch=staged[0].Intent.ProtocolEpoch;
        if(contract<=0 || epoch is null || epoch==Guid.Empty ||
            prior is not null && (prior.Parts.Length!=staged.Length || prior.Owner.ClientSessionId!=session ||
                prior.Owner.ProtocolEpoch!=epoch || prior.Owner.OperationId==operation) ||
            staged.Any(p=>p.ContractId!=contract || p.Intent.ProtocolEpoch!=epoch ||
                p.Intent.Expectations.Any(e=>e.Target.Entity==SqlWriteEntity.Contract && e.Target.Id!=contract)))
            throw InvalidStaged();
        // Native leaf/family envelope must not overlap. The reviewed header
        // part has no roots. No part may touch contract owner/state/structure.
        var roots=new HashSet<long>();
        foreach(var part in staged)
        {
            var ids=part.PositionIds.ToHashSet();
            if(ids.Count!=part.PositionIds.Count || (part.PartKind==SqlSummaryWorkbookPartKind.Transport?ids.Count!=0:ids.Count==0) ||
                ids.Any(id=>id<=0 || !roots.Add(id)) || part.Intent.Changes.Any(c=>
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
                if(conflictPlans[i].ConflictsWith(conflictPlans[j]))throw InvalidStaged();
        var history=prior is null?Array.Empty<SqlWriteExpectation>():
            new[] {new SqlWriteExpectation(new(SqlWriteEntity.Contract,contract,"summary_workbook_history_operation"),SqlWriteValue.From(prior.Owner.OperationId.ToString("N"))),
                new(new(SqlWriteEntity.Contract,contract,"summary_workbook_history_fingerprint"),SqlWriteValue.From(prior.Owner.RequestFingerprint)),
                new(new(SqlWriteEntity.Contract,contract,"summary_workbook_history_artifact"),SqlWriteValue.From(Convert.ToHexString(SHA256.HashData(prior.Envelope))))};
        Intent=new(operation,session,FixtureKind,staged.SelectMany(p=>p.Intent.Changes),
            staged.SelectMany(p=>p.Intent.Expectations).Concat(history),group,epoch);
        FixtureNonce=nonce;summaryContractId=contract;orderContractId=null;parts=[];
        stagedWorkbook=staged;stagedPrior=prior;
        scope=new(plans.SelectMany(p=>p.Requests).Concat(history.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))));
        RequiredKinds=Array.AsReadOnly(staged.Select(p=>p.Intent.Kind).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        _=EnvelopeSize(staged);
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
            var artifact=new byte[part.ArtifactBytes];reader.BaseStream.ReadExactly(artifact);artifacts[i]=artifact;
        }
        if(reader.BaseStream.Position!=reader.BaseStream.Length)throw InvalidStaged();
        return artifacts;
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
        var originals=staged.Select((p,i)=>p.ValidatePreimage(conn,tx,stagedPrior?.Parts[i])).ToArray();
        var effects=staged.Select((p,i)=>p.ApplyStaged(conn,tx,originals[i])).ToArray();
        var children=effects.Select(x=>x.Receipt).ToArray();
        var envelope=EncodeStagedEnvelope(children);
        var receipt=new SqlWriteReceipt(intent,children.SelectMany(x=>x.Changes)){GeneratedIdentity=envelope};
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        foreach(var part in effects)part.VerifyTerminal(conn,tx);
        RequireEnvelope(conn,tx,new(intent),envelope,default);
        return receipt;
    }

    private SqlMixedCellWriteCommand CreateStagedSummaryInverse(Guid session,SqlWriteExecutionResult result,Guid operation)
    {
        var staged=stagedWorkbook??throw InvalidStaged();
        var confirmed=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        if(operation==Intent.OperationId)throw InvalidStaged();
        _=SqlWriteUndoStep.FromConfirmed(session,Intent,result);
        var artifacts=DecodeStagedEnvelope(confirmed);
        var byTarget=confirmed.Changes.ToDictionary(c=>c.Target);
        var inverses=staged.Select((p,i)=>p.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,
            ChildReceipt(p,confirmed,artifacts[i],byTarget)),operation)).ToArray();
        var inverse=new SqlMixedCellWriteCommand(FixtureNonce!,operation,session,Intent.AtomicGroupId!.Value,inverses,
            new(new(Intent),confirmed.GeneratedIdentity!.ToArray(),artifacts));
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
        for(var i=0;i<staged.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var child=ChildReceipt(staged[i],outer,artifacts[i],byTarget);
            var actual=staged[i].ReadConfirmedReceiptValues(conn,tx,child,token)??throw InvalidStaged();
            foreach(var change in child.Changes)
                if(!actual.TryGetValue(change.Target,out var value) || !change.After.Equals(value) || !values.TryAdd(change.Target,value))
                    throw InvalidStaged();
        }
        return values;
    }

    private static SqlWriteDependencyException InvalidStaged()=>new("Исходные области, части или квитанция смешанной Сводной не подтверждены.");
}
