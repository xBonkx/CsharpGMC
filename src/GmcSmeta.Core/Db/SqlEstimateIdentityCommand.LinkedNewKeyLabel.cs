using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row=GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private readonly LinkedNewKeyLabelWitness? linkedNewKeyLabel;
    internal bool IsLinkedNewKeyText=>linkedNewKeyLabel is not null;
    internal long? NewKeyCreatedCatalogId=>linkedNewKeyLabel?.CreatedId;
    internal long? NewKeyCatalogBefore=>linkedNewKeyLabel is {} proof?proof.CatalogFor(before[selected[0]]):null;
    internal long? NewKeyCatalogAfter=>linkedNewKeyLabel is {} proof?proof.CatalogFor(after[selected[0]]):null;
    private bool RequiresNewKeyForwardCatalog=>linkedNewKeyLabel is {CreatedId:null}&&previous is null;

    internal enum LinkedCatalogKeyState { Invalid,Present,Absent }
    internal sealed record LinkedCatalogKeyProbe(LinkedCatalogKeyState State,long? Id=null,string? Name=null,string? Unit=null);
    // Distinguish true zero from invalid raw collation alias / ambiguous id /
    // extra results. Only a named native unique-key seek can certify absence.
    private static LinkedCatalogKeyProbe ProbeLinkedCatalogKey(SqlConnection conn,SqlTransaction tx,string key,CancellationToken token,bool named)
    {
        if(tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)||key.Length>600)return new(LinkedCatalogKeyState.Invalid);
        if(tx.IsolationLevel==IsolationLevel.Snapshot)SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(tx.IsolationLevel==IsolationLevel.ReadCommitted&&!named)return new(LinkedCatalogKeyState.Invalid);
        var hint=named?SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx,pin:tx.IsolationLevel==IsolationLevel.ReadCommitted):"";
        using var cmd=new SqlCommand("SELECT id,[key],name,unit FROM dbo.catalog_items "+hint+" WHERE [key]=@key;",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=key;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeLinkedCatalogKeyProbe(reader,key);
    }
    internal static LinkedCatalogKeyProbe DecodeLinkedCatalogKeyProbe(DbDataReader reader,string key)
    {
        if(reader.FieldCount!=4)return new(LinkedCatalogKeyState.Invalid);
        try
        {
            if(!reader.Read())return reader.NextResult()?new(LinkedCatalogKeyState.Invalid):new(LinkedCatalogKeyState.Absent);
            if(reader.IsDBNull(0)||reader.IsDBNull(1))return new(LinkedCatalogKeyState.Invalid);
            var id=SqlInteger.ReadInt64(reader,0);var raw=reader.GetString(1);
            var name=reader.IsDBNull(2)?null:reader.GetString(2);var unit=reader.IsDBNull(3)?null:reader.GetString(3);
            if(id<=0||raw!=key||reader.Read()||reader.NextResult())return new(LinkedCatalogKeyState.Invalid);
            return new(LinkedCatalogKeyState.Present,id,name,unit);
        }
        catch(Exception ex) when(ex is InvalidDataException or InvalidCastException or OverflowException or ArgumentException)
        {return new(LinkedCatalogKeyState.Invalid);}
    }

    // Classify exactly once in the already required fresh owned Snapshot.
    // Existing positive keeps its existing factory. No failure from that branch
    // is a request to create a catalog item. Only a real zero + index proof may
    // enter the separate new-key factory, with a second same-Snapshot zero check.
    internal static SqlEstimateIdentityCommand? TryCreateLinkedOtherKeyLabel(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal opening,SqlFinancialGraphOriginal fresh,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        long root,long copy,string field,string input,SqlWriteChange expected,Guid operation,Guid session,CancellationToken token)
    {
        if(!opening.EstimateCells||opening.Owner!=fresh.Identity||opening.Nonce!=fresh.FixtureNonce||
            !fresh.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx)||!checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)||
            !opening.Rows.TryGetValue(root,out var row)||!TryLinkedExistingKeyText(row,field,input,out var change)||change!=expected)return null;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var key=field=="name"?Catalog.Key(expected.Desired.Value as string,row.Unit.Value as string):Catalog.Key(row.Name.Value as string,expected.Desired.Value as string);
        var probe=ProbeLinkedCatalogKey(conn,tx,key,token,named:false);
        if(probe.State==LinkedCatalogKeyState.Present)
        {
            var existing=TryCreateLinkedExistingKeyLabel(conn,tx,opening,fresh,checkpoint,root,copy,field,input,expected,operation,session,token);
            if(existing is not null)StartupTrace.Mark("deferred_linked_existing_key_selected");
            return existing;
        }
        if(field!="name"||probe.State!=LinkedCatalogKeyState.Absent||ProbeLinkedCatalogKey(conn,tx,key,token,named:true).State!=LinkedCatalogKeyState.Absent)return null;
        var created=TryCreateLinkedNewKeyLabel(conn,tx,opening,fresh,checkpoint,root,copy,field,input,expected,operation,session,token);
        if(created is not null)StartupTrace.Mark("deferred_linked_new_key_selected");
        return created;
    }

    private static SqlEstimateIdentityCommand? TryCreateLinkedNewKeyLabel(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal opening,SqlFinancialGraphOriginal fresh,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        long root,long copy,string field,string input,SqlWriteChange expected,Guid operation,Guid session,CancellationToken token)
    {
        if(field!="name")return null;
        if(!opening.EstimateCells||opening.Owner!=fresh.Identity||opening.Nonce!=fresh.FixtureNonce||
            opening.Owner is not {Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:"" or "kp",AnnexNumber:""}||
            !SupportsEstimateTextBurst(opening,root,field)||!SupportsCostTabRootText(opening,root,field)||opening.HasChildren(root)||
            !opening.Rows.TryGetValue(root,out var row)||!TryLinkedExistingKeyText(row,field,input,out var change)||change!=expected||
            !fresh.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx)||!checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)||
            fresh.Graph.LinkedTopology(token).Incoming(root) is not [var nativeCopy]||nativeCopy!=copy)return null;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var actual=SqlEstimateIdentityOriginal.Capture(conn,tx,opening.Nonce,opening.Owner,token,estimateCells:true);
        if(!actual.Rows.TryGetValue(root,out var found)||found!=row||actual.HasChildren(root)||
            LinkedRestCopyWitness.Capture(conn,tx,fresh,checkpoint,[root],token) is not [var pair]||pair.Copy!=copy||
            !pair.IsNativeFor(fresh,checkpoint.Cursor,root)||!pair.MatchesIdentity(row)||ReadLinkedCopyCatalog(conn,tx,copy,token) is not {} copyCatalog)return null;
        var changed=row with {Name=change!.Desired};
        var oldKey=Catalog.Key(row.Name.Value as string,row.Unit.Value as string);
        var newKey=Catalog.Key(changed.Name.Value as string,changed.Unit.Value as string);
        if(row.Catalog.Value is not long oldId||oldId<=0||ProbeLinkedCatalogKey(conn,tx,oldKey,token,named:true) is not {State:LinkedCatalogKeyState.Present,Id:long nativeOld}||nativeOld!=oldId||
            ProbeLinkedCatalogKey(conn,tx,newKey,token,named:true).State!=LinkedCatalogKeyState.Absent)return null;
        var proof=new LinkedNewKeyLabelWitness(pair,opening.Owner,opening.Nonce,row,changed,oldId,null,copyCatalog);
        return CreateCore(opening,field,[root],input,operation,session,null,costTabRootText:false,linkedNewKeyLabel:proof);
    }

    private sealed class LinkedNewKeyLabelWitness(LinkedRestCopyWitness pair,SqlSectionIdentity owner,string nonce,
        Row opening,Row changed,long oldId,long? createdId,SqlWriteValue copyCatalog)
    {
        internal long Root=>pair.Root;
        internal long Copy=>pair.Copy;
        internal long OldId=>oldId;
        internal long? CreatedId=>createdId;
        internal string NewKey=>Key(changed);
        // Forward has no generated ID. The ordinary immutable Row stays in its
        // original catalog orientation; the journal map is authoritative.
        internal long? CatalogFor(Row row)=>row==opening?oldId:row==changed?createdId:throw Invalid();
        internal bool Matches(SqlEstimateIdentityOriginal identity,string memberField,Row before,Row after,bool history)=>
            identity.EstimateCells&&identity.Owner==owner&&identity.Nonce==nonce&&memberField=="name"&&oldId>0&&
            (history?createdId is >0&&createdId!=oldId:createdId is null&&before==opening&&after==changed)&&
            (before==opening&&after==changed||before==changed&&after==opening)&&before.Id==pair.Root&&after.Id==pair.Root&&
            before.Catalog.MatchesNative(oldId)&&after.Catalog.MatchesNative(oldId);
        internal bool MatchesCatalogs(Row from,Row to,CatalogDelta delta,bool beforeDml=false,bool inverse=false)
        {
            if(createdId is long known)return known>0&&known!=oldId&&delta.Before==CatalogFor(from)&&delta.After==CatalogFor(to);
            return !inverse&&from==opening&&to==changed&&delta.Before==oldId&&
                (beforeDml?delta.After==oldId:delta.After is >0&&delta.After!=oldId);
        }
        internal LinkedNewKeyLabelWitness WithCreatedId(long id)=>id>0&&id!=oldId&&(createdId is null||createdId==id)
            ?new(pair,owner,nonce,opening,changed,oldId,id,copyCatalog):throw Invalid();
        private IEnumerable<SqlWriteExpectation> Dependencies()=>pair.RetainedLabelDependencies("name")
            .Append(new(new(SqlWriteEntity.Position,pair.Copy,"catalog_item_id"),copyCatalog));
        private static string Key(Row row)=>Catalog.Key(row.Name.Value as string,row.Unit.Value as string);
        internal string Digest()
        {
            using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,leaveOpen:true))
            {
                SqlWriteBinaryCodec.Text(writer,"linked-new-key-name-v1");
                SqlWriteBinaryCodec.Text(writer,Key(opening));SqlWriteBinaryCodec.Text(writer,Key(changed));
                foreach(var e in Dependencies().OrderBy(e=>e.Target,SqlWriteTarget.CanonicalOrder))
                {SqlWriteBinaryCodec.Target(writer,e.Target);SqlWriteBinaryCodec.Scalar(writer,e.Expected);}
            }
            return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
        }
        internal IEnumerable<SqlWriteScopeRequest> Scopes()=>pair.SharedScopes()
            .Concat(Dependencies().Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Append(new(new(SqlWriteEntity.CatalogItem,oldId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared))
            .Concat(createdId is long id?[new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)]:[])
            .Concat(copyCatalog.Value is long copyId&&copyId>0?[new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,copyId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)]:[]);
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,Row expected,long? actualCatalog,CancellationToken token)
        {
            if(expected!=opening&&expected!=changed||expected==opening&&actualCatalog!=oldId||
                expected==changed&&(actualCatalog is not >0||actualCatalog==oldId||createdId.HasValue&&actualCatalog!=createdId)||
                !CheckKeys(conn,tx,expected==changed?actualCatalog:createdId,token)||
                !pair.CheckRetainedLabelNative(conn,tx,"name",expected.Name,token)||
                ReadLinkedCopyCatalog(conn,tx,pair.Copy,token) is not {} current||!current.Equals(copyCatalog))throw Invalid();
        }
        private bool CheckKeys(SqlConnection conn,SqlTransaction tx,long? newBinding,CancellationToken token)
        {
            // Fixed ordinal order in all directions. A null new binding is only
            // the forward before-image; keep the exact UNIQUE key gap locked
            // until the ordinary resolver creates the row and journal commits.
            if(newBinding is <=0||newBinding==oldId)return false;
            foreach(var (row,id,key,isNew) in new[]{(opening,(long?)oldId,Key(opening),false),(changed,newBinding,Key(changed),true)}.OrderBy(e=>e.Item3,StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if(id is null)
                {
                    if(!isNew||tx.IsolationLevel!=IsolationLevel.ReadCommitted||ProbeLinkedCatalogKey(conn,tx,key,token,named:true).State!=LinkedCatalogKeyState.Absent)return false;
                    continue;
                }
                if(tx.IsolationLevel==IsolationLevel.ReadCommitted)
                {
                    var native=new Dictionary<long,SqlWriteValue>();
                    if(SqlServerDatabase.ResolveCellCatalog(conn,tx,key,row.Name.Value as string??"",row.Unit.Value as string??"",
                        owned:true,resolvedKeys:native,requiredId:id)!=id||!native.TryGetValue(id.Value,out var actual)||!actual.MatchesNative(key))return false;
                }
                else if(tx.IsolationLevel!=IsolationLevel.Snapshot)return false;
                var probe=ProbeLinkedCatalogKey(conn,tx,key,token,named:true);
                if(probe.State!=LinkedCatalogKeyState.Present||probe.Id!=id||isNew&&
                    (probe.Name!=(row.Name.Value as string??"")||probe.Unit!=(row.Unit.Value as string??"")))return false;
            }
            return true;
        }
        private static SqlWriteDependencyException Invalid()=>new("Linked new-key name/catalog root/copy proof changed.");
    }

    private CatalogDelta? ReadLinkedNewKeyArtifact(SqlWriteReceipt receipt)
    {
        if(linkedNewKeyLabel is not {} proof||receipt.GeneratedIdentity is not {} payload||
            receipt.OperationId!=Intent.OperationId||receipt.ClientSessionId!=Intent.ClientSessionId||receipt.RequestFingerprint!=Intent.RequestFingerprint||
            !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return null;
        try{return DecodeProof(payload,new(Intent)) is {} map&&map.Count==1&&map.TryGetValue(proof.Root,out var delta)&&
            proof.MatchesCatalogs(before[proof.Root],after[proof.Root],delta)?delta:null;}
        catch(InvalidDataException){return null;}
    }
    internal bool MatchesLinkedNewKeyArtifact(SqlWriteReceipt receipt)=>ReadLinkedNewKeyArtifact(receipt) is not null;
    private LinkedNewKeyLabelWitness? NewKeyInverseWitness(SqlWriteExecutionResult result)
    {
        if(linkedNewKeyLabel is not {} proof)return null;
        if(result.Receipt is not {} receipt||ReadLinkedNewKeyArtifact(receipt) is not {} delta)
            throw new SqlWriteDependencyException("Exact new-key name history catalog required.");
        // Only a genuinely confirmed original allocation supplies the new id.
        // Later history reuses it; no lookup, allocation, or guessed key id.
        var created=proof.CreatedId??delta.After??throw new SqlWriteDependencyException("Missing created catalog identity.");
        return proof.WithCreatedId(created);
    }
    internal bool MatchesLinkedNewKeyIntent(SqlEstimateIdentityOriginal current,SqlWriteReceipt receipt)
    {
        if(linkedNewKeyLabel is not {} proof||current.Owner!=original.Owner||current.Nonce!=original.Nonce||
            ReadLinkedNewKeyArtifact(receipt) is not {} delta||!current.Rows.TryGetValue(proof.Root,out var row)||!row.Catalog.MatchesNative(delta.After))return false;
        return Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_new_key_old_catalog"),SqlWriteValue.From(proof.OldId)))&&
            Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_new_key_name"),SqlWriteValue.From(proof.NewKey)))&&
            Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_new_key_pair"),SqlWriteValue.From(proof.Digest())))&&
            (proof.CreatedId is long known?Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_new_key_created_catalog"),SqlWriteValue.From(known))):
                Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_new_key_absent"),SqlWriteValue.From(true))));
    }
}
