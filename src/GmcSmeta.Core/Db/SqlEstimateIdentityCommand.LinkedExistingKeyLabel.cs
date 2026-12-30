using System.Data;
using System.Security.Cryptography;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row=GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private readonly LinkedExistingKeyLabelWitness? linkedExistingKeyLabel;
    internal bool IsLinkedExistingKeyText=>linkedExistingKeyLabel is not null;
    internal long? ExistingKeyCatalogBefore=>linkedExistingKeyLabel is {} proof?proof.CatalogFor(before[selected[0]]):null;
    internal long? ExistingKeyCatalogAfter=>linkedExistingKeyLabel is {} proof?proof.CatalogFor(after[selected[0]]):null;
    // Target id is acquired from a fresh native Snapshot; never from an editor
    // or a guessed normalized-key match. Only a genuine forward resolver uses it.
    private long? RequiredExistingKeyForwardCatalogId=>previous is null?ExistingKeyCatalogAfter:null;

    // Pure admission shape only, never a proof that the new key exists.
    // Same-key name/unit remains the retained route. Distinct unit keys may
    // bind an existing catalog item only; this lexical shape is not SQL authority.
    internal static bool TryLinkedExistingKeyText(Row row,string field,string input,out SqlWriteChange? change)
    {
        change=null;
        if(field is not ("name" or "unit")||row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null,Catalog.Value:long bound,Name.Value:string oldName}||
            bound<=0||string.IsNullOrWhiteSpace(oldName)||SqlServerDatabase.ValidateCellInput(field,input,out _,out var trimmed,out _) is not null||
            string.IsNullOrWhiteSpace(trimmed))return false;
        var oldUnit=row.Unit.Value as string;
        if(field=="unit"&&(string.IsNullOrWhiteSpace(oldUnit)||trimmed.Length>32))return false;
        var name=field=="name"?trimmed:oldName;var unit=field=="unit"?trimmed:oldUnit;
        var oldKey=Catalog.Key(oldName,oldUnit);var newKey=Catalog.Key(name,unit);
        if(oldKey.Length>600||newKey.Length>600||oldKey==newKey||
            EstimateStatistics.IsWorkName(oldName)||EstimateStatistics.IsWorkName(name)||
            Area.AutoArea(oldName,oldUnit).Value is not null||Area.AutoArea(name,unit).Value is not null)return false;
        var desired=SqlWriteValue.From(trimmed);var expected=field=="name"?row.Name:row.Unit;
        if(expected.Equals(desired))return false;
        change=new(Target(row.Id,field),expected,desired);return true;
    }

    internal static SqlEstimateIdentityCommand? TryCreateLinkedExistingKeyLabel(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal opening,SqlFinancialGraphOriginal fresh,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        long root,long copy,string field,string input,SqlWriteChange expected,Guid operation,Guid session,CancellationToken token)
    {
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
        var changed=field=="name"?row with {Name=change!.Desired}:row with {Unit=change!.Desired};
        var oldKey=Catalog.Key(row.Name.Value as string,row.Unit.Value as string);
        var newKey=Catalog.Key(changed.Name.Value as string,changed.Unit.Value as string);
        if(row.Catalog.Value is not long oldId||ReadLinkedExistingCatalogKey(conn,tx,oldKey,token)!=oldId||
            ReadLinkedExistingCatalogKey(conn,tx,newKey,token) is not long newId||newId==oldId)return null;
        var proof=new LinkedExistingKeyLabelWitness(pair,opening.Owner,opening.Nonce,field,row,changed,oldId,newId,copyCatalog);
        return CreateCore(opening,field,[root],input,operation,session,null,costTabRootText:false,linkedExistingKeyLabel:proof);
    }
    private static long? ReadLinkedExistingCatalogKey(SqlConnection conn,SqlTransaction tx,string key,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        using var cmd=new SqlCommand("SELECT id,[key] FROM dbo.catalog_items WHERE [key]=@key;",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=key;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read())return null;
        var id=SqlInteger.ReadInt64(reader,0);
        return id>0&&reader.GetString(1)==key&&!reader.Read()&&!reader.NextResult()?id:null;
    }

    private sealed class LinkedExistingKeyLabelWitness(LinkedRestCopyWitness pair,SqlSectionIdentity owner,string nonce,string labelField,
        Row opening,Row changed,long oldId,long newId,SqlWriteValue copyCatalog)
    {
        internal long Root=>pair.Root;
        internal long Copy=>pair.Copy;
        internal long OldId=>oldId;
        internal long NewId=>newId;
        // Unlike the actual receipt map, CreateCore's immutable after row keeps
        // the original catalog field. The row orientation determines which actual
        // bound id the native reader must see (forward, inverse, redo).
        internal long CatalogFor(Row row)=>row==opening?oldId:row==changed?newId:throw Invalid();
        internal bool Matches(SqlEstimateIdentityOriginal identity,string memberField,Row before,Row after)=>
            identity.EstimateCells&&identity.Owner==owner&&identity.Nonce==nonce&&memberField==labelField&&labelField is ("name" or "unit")&&
            oldId>0&&newId>0&&oldId!=newId&&(before==opening&&after==changed||before==changed&&after==opening)&&
            before.Id==pair.Root&&after.Id==pair.Root&&before.Catalog.MatchesNative(oldId)&&after.Catalog.MatchesNative(oldId);
        internal bool MatchesCatalogs(Row from,Row to,CatalogDelta delta,bool beforeDml=false,bool inverse=false)=>
            delta.Before==CatalogFor(from)&&delta.After==(beforeDml&&!inverse?CatalogFor(from):CatalogFor(to));
        private IEnumerable<SqlWriteExpectation> Dependencies()=>pair.RetainedLabelDependencies(labelField)
            .Append(new(new(SqlWriteEntity.Position,pair.Copy,"catalog_item_id"),copyCatalog));
        private static string Key(Row row)=>Catalog.Key(row.Name.Value as string,row.Unit.Value as string);
        internal string Digest()
        {
            using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,leaveOpen:true))
            {
                SqlWriteBinaryCodec.Text(writer,labelField=="name"?"linked-existing-key-name-v1":"linked-existing-key-unit-v1");
                SqlWriteBinaryCodec.Text(writer,Key(opening));SqlWriteBinaryCodec.Text(writer,Key(changed));
                foreach(var e in Dependencies().OrderBy(e=>e.Target,SqlWriteTarget.CanonicalOrder))
                {SqlWriteBinaryCodec.Target(writer,e.Target);SqlWriteBinaryCodec.Scalar(writer,e.Expected);}
            }
            return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
        }
        internal IEnumerable<SqlWriteScopeRequest> Scopes()=>pair.SharedScopes()
            .Concat(Dependencies().Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Append(new(new(SqlWriteEntity.CatalogItem,oldId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared))
            .Append(new(new(SqlWriteEntity.CatalogItem,newId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared))
            .Concat(copyCatalog.Value is long id&&id>0?[new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)]:[]);
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,Row expected,long? actualCatalog,CancellationToken token)
        {
            if(expected!=opening&&expected!=changed||actualCatalog!=CatalogFor(expected)||!CheckBothKeys(conn,tx,token)||
                !pair.CheckRetainedLabelNative(conn,tx,labelField,labelField=="name"?expected.Name:expected.Unit,token)||
                ReadLinkedCopyCatalog(conn,tx,pair.Copy,token) is not {} current||!current.Equals(copyCatalog))throw Invalid();
        }
        private bool CheckBothKeys(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            // Fixed ordinal key order in both directions. RequiredId rejects a
            // missing or different binding before the normal resolver's INSERT.
            foreach(var (row,id,key) in new[]{(opening,oldId,Key(opening)),(changed,newId,Key(changed))}.OrderBy(e=>e.Item3,StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if(tx.IsolationLevel==IsolationLevel.ReadCommitted)
                {
                    var native=new Dictionary<long,SqlWriteValue>();
                    if(SqlServerDatabase.ResolveCellCatalog(conn,tx,key,row.Name.Value as string??"",row.Unit.Value as string??"",
                        owned:true,resolvedKeys:native,requiredId:id)!=id||!native.TryGetValue(id,out var actual)||!actual.MatchesNative(key))return false;
                }
                else if(tx.IsolationLevel!=IsolationLevel.Snapshot||ReadLinkedExistingCatalogKey(conn,tx,key,token)!=id)return false;
            }
            return true;
        }
        private static SqlWriteDependencyException Invalid()=>new("Linked existing-key name/catalog root/copy proof changed.");
    }
    internal bool MatchesLinkedExistingKeyArtifact(SqlWriteReceipt receipt)
    {
        if(linkedExistingKeyLabel is not {} proof||receipt.GeneratedIdentity is not {} payload||
            receipt.OperationId!=Intent.OperationId||receipt.ClientSessionId!=Intent.ClientSessionId||receipt.RequestFingerprint!=Intent.RequestFingerprint||
            !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return false;
        try{return DecodeProof(payload,new(Intent)) is {} map&&map.Count==1&&map.TryGetValue(proof.Root,out var delta)&&
            proof.MatchesCatalogs(before[proof.Root],after[proof.Root],delta);}
        catch(InvalidDataException){return false;}
    }
    internal bool MatchesLinkedExistingKeyIntent(SqlEstimateIdentityOriginal current)
    {
        if(linkedExistingKeyLabel is not {} proof||current.Owner!=original.Owner||current.Nonce!=original.Nonce||
            !current.Rows.TryGetValue(proof.Root,out var row)||!row.Catalog.MatchesNative(proof.CatalogFor(after[proof.Root])))return false;
        return Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_existing_old_catalog"),SqlWriteValue.From(proof.OldId)))&&
            Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_existing_new_catalog"),SqlWriteValue.From(proof.NewId)))&&
            Intent.Expectations.Contains(new(Target(proof.Root,"estimate_linked_existing_pair"),SqlWriteValue.From(proof.Digest())));
    }
}
