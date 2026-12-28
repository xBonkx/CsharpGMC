using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal sealed class SqlEmptyObjectTrashCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind="fixture32_empty_object_to_trash";
        internal sealed record Basis(SqlWriteFeedCursor Cursor,long Id,string Name,
            SqlServerTrash.SavedFolderMode Mode,string Digest);
        internal Basis Source { get; }
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind=>FixtureKind;

        internal SqlEmptyObjectTrashCommand(string nonce,Basis source,Guid op,Guid session)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || source.Id<=0 || source.Cursor.IsPartial ||
                source.Cursor.ProtocolEpoch==Guid.Empty || string.IsNullOrWhiteSpace(source.Name) ||
                string.IsNullOrEmpty(source.Digest) || op==Guid.Empty || session==Guid.Empty)
                throw new ArgumentException("Expected exact owned empty folder.");
            FixtureNonce=nonce;Source=source;
            Intent=new(op,session,Kind,[new(new(SqlWriteEntity.Object,source.Id,"exists"),SqlWriteValue.From(true),SqlWriteValue.From(false))],
                [new(new(SqlWriteEntity.Object,source.Id,"trash_snapshot"),SqlWriteValue.From(SqlActSignatureCommand.Digest(source)))],
                protocolEpoch:source.Cursor.ProtocolEpoch);
        }

        internal static bool CanOffer(IReadOnlySet<string> kinds)=>kinds.Contains(FixtureKind) &&
            kinds.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind);

        internal static Task<Basis> CaptureAsync(string connection,string nonce,SqlWriteFeedCursor shown,long id,CancellationToken token=default)=>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
                if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || !CanOffer(checkpoint.EnabledKinds) ||
                    !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,ct)) throw Unavailable();
                return Capture(conn,tx,checkpoint.Cursor,id,false,ct).Source;
            },token);

        private static (Basis Source,Dictionary<string,object?> Dump,SqlServerTrash.EmptyFolderRestoreProof Header) Capture(SqlConnection conn,SqlTransaction tx,
            SqlWriteFeedCursor cursor,long id,bool locked,CancellationToken token)
        {
            SqlEmptyFolderTrashRanges.Require(conn,tx,token);
            SqlEmptyFolderTrashRanges.RequireState(conn,tx,id,locked,present:true,token);
            var dump=SqlServerTrash.CaptureEmptyObject(conn,tx,id,out var name,out var mode,out var digest,out var header);
            return (new(cursor,id,name,mode,digest),dump,header);
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            return new(new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Object,Source.Id,role),SqlWriteLockMode.Exclusive)));
        }
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireExact(intent);
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
            throw new InvalidOperationException("The selected empty-folder move requires a generated receipt.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireExact(intent);
            if(!ReferenceEquals(conn,tx.Connection) || tx.IsolationLevel!=IsolationLevel.ReadCommitted) throw Unavailable();
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,FixtureNonce);
            SqlWriteProtocolAdmission.RequireEpoch(conn,tx,intent);
            SqlServerTrash.RequireLifecyclePair(conn,tx,true,Kind,SqlStandaloneTrashRestoreCommand.FixtureKind,default);
            var id=Source.Id;
            var current=Capture(conn,tx,Source.Cursor,id,true,default);
            if(current.Source!=Source) throw Changed();
            var trash=SqlServerTrash.KeepCapturedEmptyObject(conn,tx,current.Dump,this);
            void StillSource()
            {
                SqlEmptyFolderTrashRanges.RequireState(conn,tx,id,true,present:true,default);
                SqlServerTrash.RequireCapturedEmptyHeader(conn,tx,id,current.Header);
                SqlServerTrash.RequireNoExternalFolderRefs(conn,tx,id);
            }
            StillSource();
            Source.Mode.RequireCurrent(conn,tx,id);
            if(Source.Mode.Exists)
            {
                ClearEmptyObjectMode(conn,tx,id,requireExisting:true);
                RequireEmptyObjectModeCleared(conn,tx,id);
                StillSource();
            }
            RequireSingleDeletion(conn,tx,"objects",id,requireNativeCount:true);
            var audit=Log(conn,tx,"object",id,"delete",FormattableString.Invariant($"{Source.Name} | S1:{intent.OperationId:N}:trash:{trash}"),
                null,id,captureExact:true) ?? throw Changed();
            var change=intent.Changes.Single();
            var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)])
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[trash])};
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,trash,forWrite:true,allowObject:true);
            using var raw=SqlServerTrash.OpenConfirmedEmptyObject(conn,tx,record,FixtureNonce,Source.Cursor.ProtocolEpoch,true,default,intent);
            using var verify=new SqlCommand("""
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@audit AND ts=@at;
                """,conn,tx);
            verify.Parameters.Add("@audit",SqlDbType.BigInt).Value=audit.AuditId;
            verify.Parameters.Add("@at",SqlDbType.DateTime2).Scale=7;
            verify.Parameters["@at"].Value=audit.Timestamp;
            using var reader=verify.ExecuteReader();
            RequireExactWorkspaceAudit(reader,audit);
            return receipt;
        }

        internal long ReadConfirmedEntry(SqlConnection conn,SqlTransaction tx,Guid session,
            SqlWriteExecutionResult result,SqlWriteFeedCursor cursor,CancellationToken token)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
            if(!cursor.IsCompletedContinuationOf(Source.Cursor) || receipt.GeneratedIdentity is null) throw Changed();
            var stored=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token);
            if(stored is null || !stored.AsSpan().SequenceEqual(receipt.GeneratedIdentity)) throw Changed();
            var id=SqlWriteGeneratedIds.Decode(stored,Intent,FixtureNonce,1).Single();
            using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,id,token:token,allowObject:true);
            using var raw=SqlServerTrash.OpenConfirmedEmptyObject(conn,tx,record,FixtureNonce,cursor.ProtocolEpoch,false,token,Intent);
            return id;
        }
        private void RequireExact(SqlWriteIntent i)
        {
            if(!ReferenceEquals(i,Intent))throw new ArgumentException("Exact empty-folder request required.");
        }
        private static SqlWriteDependencyException Unavailable()=>new("Перенос пустых папок и восстановление не подтверждены.");
        private static SqlWriteDependencyException Changed()=>new("Папка или исходная квитанция изменилась. Обновите список.");
    }
}
