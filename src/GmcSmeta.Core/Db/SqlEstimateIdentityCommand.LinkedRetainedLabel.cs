using System.Data;
using System.Security.Cryptography;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row=GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private readonly LinkedRetainedLabelWitness? linkedRetainedLabel;
    internal bool IsLinkedRetainedCatalogText=>linkedRetainedLabel is not null;
    // Pure lexical restriction, not a native writer witness. Same normalized key
    // must not change work/area role, and empty/no-op labels are not new writes.
    internal static bool TryLinkedRetainedText(Row row,string field,string input,out SqlWriteChange? change)
    {
        change=null;
        if(field is not ("name" or "unit")||row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null,Catalog.Value:long bound,Name.Value:string oldName}||
            bound<=0||string.IsNullOrWhiteSpace(oldName)||SqlServerDatabase.ValidateCellInput(field,input,out _,out var trimmed,out _) is not null||
            string.IsNullOrWhiteSpace(trimmed))return false;
        var oldUnit=row.Unit.Value as string;
        var name=field=="name"?trimmed:oldName;var unit=field=="unit"?trimmed:oldUnit;
        var before=field=="name"?row.Name:row.Unit;var after=SqlWriteValue.From(trimmed);
        var key=Catalog.Key(oldName,oldUnit);
        if(before.Equals(after)||key.Length>600||key!=Catalog.Key(name,unit)||
            EstimateStatistics.IsWorkName(oldName)||EstimateStatistics.IsWorkName(name)||
            Area.AutoArea(oldName,oldUnit).Value is not null||Area.AutoArea(name,unit).Value is not null)return false;
        change=new(Target(row.Id,field),before,after);return true;
    }

    // The full canonical parent graph, exact current parent identity and native
    // copied-pair closure are captured together. The normal label writer still
    // owns its ordinary root/catalog/membership locks and ordinary DML.
    internal static SqlEstimateIdentityCommand? TryCreateLinkedRetainedLabel(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal opening,SqlFinancialGraphOriginal fresh,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        long root,long copy,string field,string input,SqlWriteChange expected,Guid operation,Guid session,CancellationToken token)
    {
        if(!opening.EstimateCells||opening.Owner!=fresh.Identity||opening.Nonce!=fresh.FixtureNonce||
            opening.Owner is not {Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:"" or "kp",AnnexNumber:""}||
            !SupportsEstimateTextBurst(opening,root,field)||!SupportsCostTabRootText(opening,root,field)||opening.HasChildren(root)||
            !opening.Rows.TryGetValue(root,out var row)||!TryLinkedRetainedText(row,field,input,out var change)||change!=expected||
            !fresh.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx)||!checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)||
            fresh.Graph.LinkedTopology(token).Incoming(root) is not [var nativeCopy]||nativeCopy!=copy)return null;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var actual=SqlEstimateIdentityOriginal.Capture(conn,tx,opening.Nonce,opening.Owner,token,estimateCells:true);
        if(!actual.Rows.TryGetValue(root,out var found)||found!=row||actual.HasChildren(root)||
            LinkedRestCopyWitness.Capture(conn,tx,fresh,checkpoint,[root],token) is not [var pair]||pair.Copy!=copy||
            !pair.IsNativeFor(fresh,checkpoint.Cursor,root)||!pair.MatchesIdentity(row)||ReadLinkedCopyCatalog(conn,tx,copy,token) is not {} copyCatalog)return null;
        var next=field=="name"?row with {Name=change!.Desired}:row with {Unit=change!.Desired};
        var proof=new LinkedRetainedLabelWitness(pair,opening.Owner,opening.Nonce,field,row,next,copyCatalog);
        if(!proof.CheckBoundKey(conn,tx,row,token))return null;
        return CreateCore(opening,field,[root],input,operation,session,null,costTabRootText:false,linkedRetainedLabel:proof);
    }
    private static SqlWriteValue? ReadLinkedCopyCatalog(SqlConnection conn,SqlTransaction tx,long copy,CancellationToken token)
    {
        if(tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))return null;
        using var cmd=new SqlCommand("SELECT catalog_item_id FROM dbo.positions"+(tx.IsolationLevel==IsolationLevel.ReadCommitted?" WITH(HOLDLOCK,FORCESEEK)":"")+" WHERE id=@copy;",conn,tx);
        cmd.Parameters.Add("@copy",SqlDbType.BigInt).Value=copy;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read())return null;
        var value=SqlWriteValue.From(reader.IsDBNull(0)?null:SqlInteger.ReadInt64(reader,0));
        return reader.Read()||reader.NextResult()?null:value;
    }
    private sealed class LinkedRetainedLabelWitness(LinkedRestCopyWitness pair,SqlSectionIdentity owner,string nonce,string field,
        Row opening,Row changed,SqlWriteValue copyCatalog)
    {
        internal long Bound=>(long)opening.Catalog.Value!;
        internal long Root=>pair.Root;
        internal long Copy=>pair.Copy;
        internal Row Opening=>opening;
        internal Row Changed=>changed;
        internal bool Matches(SqlEstimateIdentityOriginal identity,string memberField,Row before,Row after)=>
            identity.EstimateCells&&identity.Owner==owner&&identity.Nonce==nonce&&memberField==field&&
            (before==opening&&after==changed||before==changed&&after==opening)&&before.Id==pair.Root&&after.Id==pair.Root&&
            before.Catalog.MatchesNative(Bound)&&after.Catalog.MatchesNative(Bound);
        private IEnumerable<SqlWriteExpectation> Dependencies()=>pair.RetainedLabelDependencies(field)
            .Append(new(new(SqlWriteEntity.Position,pair.Copy,"catalog_item_id"),copyCatalog));
        internal string Digest()
        {
            using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,leaveOpen:true))
            {
                SqlWriteBinaryCodec.Text(writer,field);
                foreach(var e in Dependencies().OrderBy(e=>e.Target,SqlWriteTarget.CanonicalOrder))
                {SqlWriteBinaryCodec.Target(writer,e.Target);SqlWriteBinaryCodec.Scalar(writer,e.Expected);}
            }
            return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
        }
        internal IEnumerable<SqlWriteScopeRequest> Scopes()=>pair.SharedScopes()
            .Concat(Dependencies().Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Append(new(new(SqlWriteEntity.CatalogItem,Bound,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared))
            .Concat(copyCatalog.Value is long id&&id>0?[new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)]:[]);
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,Row expected,CancellationToken token)
        {
            if(expected!=opening&&expected!=changed||!CheckBoundKey(conn,tx,expected,token)||!pair.CheckRetainedLabelNative(conn,tx,field,field=="name"?expected.Name:expected.Unit,token)||
                ReadLinkedCopyCatalog(conn,tx,pair.Copy,token) is not {} current||!current.Equals(copyCatalog))
                throw new SqlWriteDependencyException("Linked retained spelling root/copy proof changed.");
        }
        internal bool CheckBoundKey(SqlConnection conn,SqlTransaction tx,Row expected,CancellationToken token)
        {
            var name=expected.Name.Value as string??"";var unit=expected.Unit.Value as string??"";var key=Catalog.Key(name,unit);
            if(string.IsNullOrWhiteSpace(name)||key.Length>600)return false;
            if(tx.IsolationLevel==IsolationLevel.ReadCommitted)
            {
                // The exact existing resolver cannot reach INSERT with requiredId present.
                // This covers inverse Restore too, which normally skips assignment checks.
                var native=new Dictionary<long,SqlWriteValue>();
                return SqlServerDatabase.ResolveCellCatalog(conn,tx,key,name,unit,owned:true,resolvedKeys:native,requiredId:Bound)==Bound&&
                    native.TryGetValue(Bound,out var value)&&value.MatchesNative(key);
            }
            if(tx.IsolationLevel!=IsolationLevel.Snapshot)return false;
            using var cmd=new SqlCommand("SELECT id,[key] FROM dbo.catalog_items WHERE [key]=@key;",conn,tx);
            cmd.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=key;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            return reader.Read()&&SqlInteger.ReadInt64(reader,0)==Bound&&reader.GetString(1)==key&&!reader.Read()&&!reader.NextResult();
        }
    }
    // Reuse ordinary generated identity receipt. Typed forward AND inverse
    // retain the same positive ID, not merely a newly observed matching key.
    internal bool MatchesLinkedRetainedCatalogArtifact(SqlWriteReceipt receipt)
    {
        if(linkedRetainedLabel is not {} proof||receipt.GeneratedIdentity is not {} payload||
            receipt.OperationId!=Intent.OperationId||receipt.ClientSessionId!=Intent.ClientSessionId||receipt.RequestFingerprint!=Intent.RequestFingerprint||
            !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return false;
        try{return DecodeProof(payload,new(Intent)) is {} map&&map.Count==1&&map.TryGetValue(proof.Root,out var delta)&&delta.Before==proof.Bound&&delta.After==proof.Bound;}
        catch(InvalidDataException){return false;}
    }
    internal bool MatchesLinkedRetainedCatalogIntent(SqlEstimateIdentityOriginal current)
    {
        if(linkedRetainedLabel is not {} proof||current.Owner!=original.Owner||current.Nonce!=original.Nonce||
            !current.Rows.TryGetValue(proof.Root,out var row)||!row.Catalog.MatchesNative(proof.Bound))return false;
        return Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_retained_catalog"),SqlWriteValue.From(proof.Bound)))&&
            Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_retained_pair"),SqlWriteValue.From(proof.Digest())));
    }
}
