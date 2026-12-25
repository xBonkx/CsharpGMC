using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using static GmcSmeta.Core.Db.SqlServerWorkspaceReferenceWrites;

namespace GmcSmeta.Core.Db;

/// <summary>Exact tag lifecycle in the isolated reviewed schema32 route.
/// Reference counts are presentation data; deletion freezes the actual object IDs/forms.</summary>
internal sealed class SqlTagUpdateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_tag_update";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private enum Operation { Update, Create, Delete }
    private readonly Operation operation;
    private readonly TagValues original, desired;
    private readonly TagObject[] objects;
    private readonly SqlWriteScopePlan scope;
    private readonly SqlWriteFeedCursor cursor;
    private string CreationDetails => desired.Name + SqlActLifecycleCommand.CreationMarker(Intent.OperationId);

    internal sealed record Snapshot(SqlWriteFeedCursor Cursor,IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry> Rows,
        byte[]? CreationIdentity=null);
    internal sealed record DeleteOriginal(SqlWriteFeedCursor Cursor,SqlServerWorkspaceNavigation.TagEntry Row,
        IReadOnlyList<TagObject> Objects);

    internal static Task<Snapshot> CaptureOwnedSchema32Async(string connection,string nonce,
        CancellationToken token=default, SqlWriteFeedCursor? displayed=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            return new Snapshot(cursor,SqlServerWorkspaceNavigation.ReadTags(conn,tx,ct));
        },token);

    internal static Task<DeleteOriginal> CaptureDeleteOwnedSchema32Async(string connection,string nonce,
        SqlWriteFeedCursor displayedCursor,SqlServerWorkspaceNavigation.TagEntry displayed,
        CancellationToken token=default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayedCursor);
            var row=ReadTagForWrite(conn,tx,displayed.Id,false,ct);
            if(row!=TagValues.FromDisplayed(displayed))
                throw new SqlWriteDependencyException("Тег изменился. Обновите список.");
            if(displayed.Objects < 0 || displayed.Objects >= SqlWriteBinaryCodec.MaxItems)
                throw new SqlWriteDependencyException("Состав объектов превышает допустимый размер атомарного удаления.");
            RequireNoTagDocuments(conn,tx,row.Key,false,ct);
            var objects=ReadTagObjects(conn,tx,row.Key,false,ct,checked((int)displayed.Objects));
            return new DeleteOriginal(cursor,displayed,Array.AsReadOnly(objects));
        },token);

    internal static SqlTagUpdateCommand Create(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry original,SqlServerWorkspaceNavigation.TagEntry desired,
        Guid operation,Guid session) => new(nonce,cursor,original,desired,Operation.Update,[],operation,session);

    internal bool IsNoteOnly { get; }

    internal static SqlTagUpdateCommand CreateNote(string nonce, SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry original, string note, Guid operation, Guid session) =>
        new(nonce, cursor, original, original with { Note = note }, Operation.Update, [], operation, session, noteOnly: true);

    internal SqlTagUpdateCommand CreateNoteInverse(Guid session, SqlWriteExecutionResult result, Snapshot displayed,
        Guid newOperation)
    {
        if (!IsNoteOnly || newOperation == Intent.OperationId)
            throw new InvalidOperationException("Нужна новая команда отмены своей правки примечания.");
        SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        var proof = AssessReadback(displayed, result);
        if (!proof.Matches || proof.SelectedId != original.Id)
            throw new SqlWriteDependencyException("Реквизиты тега изменились. Своя правка не отменена.");
        return CreateNote(FixtureNonce, displayed.Cursor, displayed.Rows.Single(r => r.Id == original.Id),
            original.Note!, newOperation, session);
    }

    internal static SqlTagUpdateCommand CreateNew(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry draft,Guid operation,Guid session) =>
        new(nonce,cursor,draft,draft,Operation.Create,[],operation,session);

    internal static SqlTagUpdateCommand CreateDelete(string nonce,DeleteOriginal original,
        Guid operation,Guid session) =>
        new(nonce,original.Cursor,original.Row,original.Row,Operation.Delete,original.Objects,operation,session);

    private SqlTagUpdateCommand(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry before,SqlServerWorkspaceNavigation.TagEntry after,
        Operation operation,IReadOnlyList<TagObject> objects,Guid operationId,Guid session,bool noteOnly=false)
    {
        if (!Guid.TryParseExact(nonce,"N",out _) || cursor.IsPartial ||
            before.Id!=after.Id || before.Key!=after.Key ||
            (operation==Operation.Create ? before.Id!=0 || before.Key!="" :
                before.Id<=0 || string.IsNullOrWhiteSpace(before.Key) || before.Key.Length>32))
            throw new ArgumentException("Точный исходный тег S-01 обязателен.");
        this.cursor=cursor;
        this.operation=operation;
        FixtureNonce=nonce;
        original=TagValues.FromDisplayed(before);
        IsNoteOnly=noteOnly;
        if(noteOnly && (operation!=Operation.Update || before.Note is null or { Length:>16000 } ||
            after.Note is null or { Length:>16000 } || before.Note==after.Note))
            throw new ArgumentException("Ожидается изменение примечания (до 16000 символов).");
        desired=operation==Operation.Delete ? original : noteOnly ? original with {Note=after.Note} :
            original with { Name=after.Name.Trim(),Rules=WorkspaceReferencePolicy.PrepareTag(after),Note=after.Note };
        this.objects=objects.OrderBy(o=>o.Id).ToArray();
        if(operation==Operation.Delete && (before.Documents!=0 || this.objects.LongLength!=before.Objects ||
            this.objects.Length>=SqlWriteBinaryCodec.MaxItems || this.objects.Any(o=>o.Id<=0 || o.Form.Length>32) ||
            this.objects.Select(o=>o.Id).Distinct().Count()!=this.objects.Length))
            throw new ArgumentException("Точный подтверждённый состав объектов обязателен.");
        SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Tag,operation==Operation.Create ? 1 : original.Id,field);
        SqlWriteValue Value(object? v)=>SqlWriteValue.From(v);
        var changes=operation switch
        {
            Operation.Create => new[] { new SqlWriteChange(Target("create"),Value(null),Value(SqlActSignatureCommand.Digest(desired))) },
            Operation.Delete => new[] { new SqlWriteChange(Target("delete"),Value(SqlActSignatureCommand.Digest(original)),Value(null)) }
                .Concat(this.objects.Select(o=>new SqlWriteChange(new(SqlWriteEntity.Object,o.Id,"form"),Value(o.Form),Value("")))).ToArray(),
            _ => new[] { new SqlWriteChange(Target("name"),Value(original.Name),Value(desired.Name)),
                new(Target("rules"),Value(original.Rules),Value(desired.Rules)),
                new(Target("note"),Value(original.Note),Value(desired.Note)) }
        };
        Intent=new(operationId,session,Kind,changes,
            operation==Operation.Update ? [new(Target("key"),Value(original.Key))] : null,
            protocolEpoch:cursor.ProtocolEpoch);
        var requests=new List<SqlWriteScopeRequest>();
        if(operation!=Operation.Create)
            requests.Add(new(new(SqlWriteEntity.Tag,original.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive));
        if(operation!=Operation.Update)
            requests.Add(new(new(SqlWriteEntity.Tag,1,SqlWriteScopeRole.CatalogKey,"tags"),
                operation==Operation.Create ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared));
        foreach(var o in this.objects)
        {
            requests.Add(new(new(SqlWriteEntity.Object,o.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Shared));
            requests.Add(new(new(SqlWriteEntity.Object,o.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
        }
        scope=new(requests.Concat(Intent.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(Intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint!=Intent.RequestFingerprint)
            throw new ArgumentException("Exact tag edit intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    { RequireIntent(intent); return scope; }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(operation==Operation.Create)
        {
            using var requireSlot=new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql,conn,tx);
            requireSlot.ExecuteNonQuery();
            return;
        }
        var current=ReadTagForWrite(conn,tx,original.Id);
        if (current != original) throw new SqlWriteDependencyException("Тег изменён другим сотрудником.");
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, record: false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, record: true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
    {
        RequireIntent(intent);
        // Record is provisional. The existing final native reads must run after
        // both the business audit and receipt INSERT, under the same held locks.
        if(operation==Operation.Create)
        {
            var created=ApplyTagCreate(conn,tx,desired);
            LogTagLifecycle(conn,tx,created,"create",CreationDetails);
            var change=intent.Changes.Single();
            var createdReceipt=new SqlWriteReceipt(intent,[new(change.Target,SqlWriteValue.From(null),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(created with { Id=0,Key="" })))])
            { GeneratedIdentity=new SqlTagCreationIdentity(created.Id,created.Key).Encode(intent,FixtureNonce) };
            if (record)
                SqlWriteReceiptStore.Record(conn, tx, intent, createdReceipt);
            if(ReadCreatedTagId(conn,tx,CreationDetails)!=created.Id || ReadTagForWrite(conn,tx,created.Id)!=created)
                throw new SqlWriteDependencyException("Не подтверждены журнал и точный новый тег.");
            return createdReceipt;
        }
        if(operation==Operation.Delete)
        {
            ApplyTagDelete(conn,tx,original,objects);
            LogTagLifecycle(conn,tx,original,"delete",original.Name);
            var deletedReceipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            if (record)
                SqlWriteReceiptStore.Record(conn, tx, intent, deletedReceipt);
            RequireDeletedTagPostimage(conn,tx);
            return deletedReceipt;
        }
        var actual=SqlServerWorkspaceReferenceWrites.ApplyTagUpdate(conn,tx,original,desired);
        if(actual!=original)
            LogTagUpdate(conn,tx,actual);
        var updatedReceipt=new SqlWriteReceipt(intent,intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,
            SqlWriteValue.From(change.Target.Field switch
            {
                "name"=>actual.Name, "rules"=>actual.Rules, "note"=>actual.Note,
                _=>throw new InvalidOperationException("Unexpected tag field.")
            }))));
        if (record)
            SqlWriteReceiptStore.Record(conn, tx, intent, updatedReceipt);
        // Even a no-op intent inserts a receipt. Reuse the same PK read;
        // only the no-op has no prior terminal SELECT to move here.
        if (record || actual != original)
        {
            RequireUnchangedSignedTagRules(conn, tx, original, desired);
            actual=ReadTagForWrite(conn,tx,original.Id);
            if(actual!=desired)
                throw new SqlWriteDependencyException("Не подтверждены точные сохранённые значения тега.");
        }
        return updatedReceipt;
    }

    // The scoped schema requires compatibility >=130. Carry the exact bounded
    // object IDs, not a count or a second lookup by the old tag key.
    private void RequireDeletedTagPostimage(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.tags WHERE id=@id OR [key]=@key)
                OR EXISTS(SELECT 1 FROM dbo.contracts WHERE form=@key)
                OR EXISTS(SELECT 1 FROM dbo.objects WHERE form=@key)
                OR EXISTS(SELECT 1 FROM OPENJSON(@objects) WITH (id bigint '$') x
                    LEFT JOIN dbo.objects o ON o.id=x.id
                    WHERE o.id IS NULL OR o.form IS NULL OR DATALENGTH(o.form)<>0)
                THEN 0 ELSE 1 END;
            """,conn,tx);
        cmd.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=original.Id;
        cmd.Parameters.Add("@key",System.Data.SqlDbType.NVarChar,32).Value=original.Key;
        cmd.Parameters.Add("@objects",System.Data.SqlDbType.NVarChar,-1).Value=
            System.Text.Json.JsonSerializer.Serialize(objects.Select(o=>o.Id));
        if(SqlInteger.RequireInt64(cmd.ExecuteScalar())!=1)
            throw new SqlWriteDependencyException("Не подтверждено полное снятие тега.");
    }

    internal Task<Snapshot> CaptureReadbackAsync(string connection,SqlWriteExecutionResult result,
        CancellationToken token=default)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
        {
            // The original COMMIT is already proved by its receipt. Capture
            // an independent current snapshot even if journal history changed.
            var next=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var identity=operation==Operation.Create && next.IsCompletedContinuationOf(cursor)
                ? SqlTagCreationIdentity.Read(conn,tx,Intent,ct) : null;
            return new Snapshot(next,SqlServerWorkspaceNavigation.ReadTags(conn,tx,ct),identity);
        },token);
    }

    internal (bool Matches,long? SelectedId) AssessReadback(Snapshot snapshot,SqlWriteExecutionResult result)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        if(!snapshot.Cursor.IsCompletedContinuationOf(cursor)) return (false,null);
        if(operation==Operation.Delete)
            return (!snapshot.Rows.Any(r=>r.Id==original.Id),null);
        var expected=desired;
        if(operation==Operation.Create)
        {
            if(snapshot.CreationIdentity is not { } payload ||
                receipt.GeneratedIdentity is { } emitted && !emitted.AsSpan().SequenceEqual(payload) ||
                SqlTagCreationIdentity.Decode(payload,Intent,FixtureNonce) is not { } identity)
                return (false,null);
            expected=desired with { Id=identity.Id,Key=identity.Key };
        }
        var matches=snapshot.Rows.Where(r=>r.Id==expected.Id).Take(2).ToArray();
        if(matches.Length!=1 || TagValues.FromDisplayed(matches[0])!=expected)
            return (false,null);
        return (true,expected.Id);
    }
}
