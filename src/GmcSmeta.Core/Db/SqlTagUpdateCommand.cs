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
        long? CreatedId=null);
    internal sealed record DeleteOriginal(SqlWriteFeedCursor Cursor,SqlServerWorkspaceNavigation.TagEntry Row,
        IReadOnlyList<TagObject> Objects);

    internal static Task<Snapshot> CaptureOwnedSchema32Async(string connection,string nonce,
        CancellationToken token=default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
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

    internal static SqlTagUpdateCommand CreateNew(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry draft,Guid operation,Guid session) =>
        new(nonce,cursor,draft,draft,Operation.Create,[],operation,session);

    internal static SqlTagUpdateCommand CreateDelete(string nonce,DeleteOriginal original,
        Guid operation,Guid session) =>
        new(nonce,original.Cursor,original.Row,original.Row,Operation.Delete,original.Objects,operation,session);

    private SqlTagUpdateCommand(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry before,SqlServerWorkspaceNavigation.TagEntry after,
        Operation operation,IReadOnlyList<TagObject> objects,Guid operationId,Guid session)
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
        desired=operation==Operation.Delete ? original :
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
        if(operation==Operation.Create) return;
        var current=ReadTagForWrite(conn,tx,original.Id);
        if (current != original) throw new SqlWriteDependencyException("Тег изменён другим сотрудником.");
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(operation==Operation.Create)
        {
            var created=ApplyTagCreate(conn,tx,desired);
            LogTagLifecycle(conn,tx,created,"create",CreationDetails);
            if(ReadCreatedTagId(conn,tx,CreationDetails)!=created.Id)
                throw new SqlWriteDependencyException("Журнал не подтвердил ID нового тега.");
            var change=intent.Changes.Single();
            return new(intent,[new(change.Target,SqlWriteValue.From(null),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(created with { Id=0,Key="" })))]);
        }
        if(operation==Operation.Delete)
        {
            ApplyTagDelete(conn,tx,original,objects);
            LogTagLifecycle(conn,tx,original,"delete",original.Name);
            // Common DML has proved the exact before/after values and absence of the tag.
            return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        }
        var actual=SqlServerWorkspaceReferenceWrites.ApplyTagUpdate(conn,tx,original,desired);
        if(actual!=original) LogTagUpdate(conn,tx,actual);
        return new(intent,intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,
            SqlWriteValue.From(change.Target.Field switch
            {
                "name"=>actual.Name, "rules"=>actual.Rules, "note"=>actual.Note,
                _=>throw new InvalidOperationException("Unexpected tag field.")
            }))));
    }

    internal Task<Snapshot> CaptureReadbackAsync(string connection,SqlWriteExecutionResult result,
        CancellationToken token=default)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
        {
            var next=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,cursor);
            long? created=operation==Operation.Create ? ReadCreatedTagId(conn,tx,CreationDetails,ct) : null;
            return new Snapshot(next,SqlServerWorkspaceNavigation.ReadTags(conn,tx,ct),created);
        },token);
    }

    internal long? RequireReadback(Snapshot snapshot,SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        var next=snapshot.Cursor;
        if(next.IsPartial || next.ProtocolEpoch!=cursor.ProtocolEpoch ||
            next.TrackingStartVersion!=cursor.TrackingStartVersion ||
            next.JournalTableObjectId!=cursor.JournalTableObjectId || next.Version<cursor.Version)
            throw new SqlWriteDependencyException("Поколение данных справочника изменилось.");
        if(operation==Operation.Delete)
        {
            if(snapshot.Rows.Any(r=>r.Id==original.Id))
                throw new SqlWriteDependencyException("Подтверждённое удаление не видно в справочнике.");
            return null;
        }
        var id=operation==Operation.Create ? snapshot.CreatedId ?? throw new SqlWriteDependencyException("Нет ID нового тега.") : original.Id;
        var row=snapshot.Rows.SingleOrDefault(r=>r.Id==id);
        if(row is null || (operation==Operation.Create ?
            (TagValues.FromDisplayed(row) with { Id=0,Key="" }) != desired :
            TagValues.FromDisplayed(row)!=desired))
            throw new SqlWriteDependencyException("Подтверждённое изменение тега не видно в справочнике.");
        return id;
    }
}
