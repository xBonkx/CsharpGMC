using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using static GmcSmeta.Core.Db.SqlServerWorkspaceReferenceWrites;

namespace GmcSmeta.Core.Db;

/// <summary>Exact existing-tag edit in the isolated reviewed schema32 route.
/// Reference counts are presentation data, never substituted for row originals.</summary>
internal sealed class SqlTagUpdateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_tag_update";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly TagValues original, desired;
    private readonly SqlWriteScopePlan scope;
    private readonly SqlWriteFeedCursor cursor;

    internal sealed record Snapshot(SqlWriteFeedCursor Cursor,IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry> Rows);
    internal static Task<Snapshot> CaptureOwnedSchema32Async(string connection,string nonce,
        CancellationToken token=default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            return new Snapshot(cursor,SqlServerWorkspaceNavigation.ReadTags(conn,tx,ct));
        },token);

    internal static SqlTagUpdateCommand Create(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry original,SqlServerWorkspaceNavigation.TagEntry desired,
        Guid operation,Guid session) => new(nonce,cursor,original,desired,operation,session);

    private SqlTagUpdateCommand(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.TagEntry before,SqlServerWorkspaceNavigation.TagEntry after,
        Guid operation,Guid session)
    {
        if (!Guid.TryParseExact(nonce,"N",out _) || cursor.IsPartial || before.Id<=0 ||
            before.Id!=after.Id || before.Key!=after.Key || string.IsNullOrWhiteSpace(before.Key) ||
            before.Key.Length>32)
            throw new ArgumentException("Точный исходный тег S-01 обязателен.");
        this.cursor=cursor;
        FixtureNonce=nonce;
        original=TagValues.FromDisplayed(before);
        var rules=WorkspaceReferencePolicy.PrepareTag(after);
        desired=original with { Name=after.Name.Trim(),Rules=rules,Note=after.Note };
        SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Tag,original.Id,field);
        Intent=new(operation,session,Kind,
            [new(Target("name"),SqlWriteValue.From(original.Name),SqlWriteValue.From(desired.Name)),
             new(Target("rules"),SqlWriteValue.From(original.Rules),SqlWriteValue.From(desired.Rules)),
             new(Target("note"),SqlWriteValue.From(original.Note),SqlWriteValue.From(desired.Note))],
            [new(Target("key"),SqlWriteValue.From(original.Key))],protocolEpoch:cursor.ProtocolEpoch);
        scope=new(new[]
        {
            new SqlWriteScopeRequest(new(SqlWriteEntity.Tag,original.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)
        }.Concat(Intent.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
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
        var current=ReadTagForWrite(conn,tx,original.Id);
        if (current != original) throw new SqlWriteDependencyException("Тег изменён другим сотрудником.");
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var actual=ApplyTagUpdate(conn,tx,original,desired);
        if(actual!=original) LogTagUpdate(conn,tx,actual);
        return new(intent,intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,
            SqlWriteValue.From(change.Target.Field switch
            {
                "name"=>actual.Name, "rules"=>actual.Rules, "note"=>actual.Note,
                _=>throw new InvalidOperationException("Unexpected tag field.")
            }))));
    }

    internal void RequireReadback(Snapshot snapshot,SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        var next=snapshot.Cursor;
        if(next.IsPartial || next.ProtocolEpoch!=cursor.ProtocolEpoch ||
            next.TrackingStartVersion!=cursor.TrackingStartVersion ||
            next.JournalTableObjectId!=cursor.JournalTableObjectId || next.Version<cursor.Version)
            throw new SqlWriteDependencyException("Поколение данных справочника изменилось.");
        var row=snapshot.Rows.SingleOrDefault(r=>r.Id==original.Id);
        if(row is null || TagValues.FromDisplayed(row)!=desired)
            throw new SqlWriteDependencyException("Подтверждённое изменение тега не видно в справочнике.");
    }
}
