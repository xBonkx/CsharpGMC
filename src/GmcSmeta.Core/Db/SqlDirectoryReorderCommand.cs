using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// One reviewed physical sort-order operation for both directories. Legacy
// behavior swaps a single selected anchor and its loaded neighbor, then
// assigns 1..n to the loaded partition. Only actual changed native ranks
// are written; excluded inactive rows retain their original values.
internal sealed class SqlDirectoryReorderCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_car_reorder",PersonFixtureKind="fixture32_person_reorder";
    internal const string RankField="sort_order",OrderField="directory_order";
    internal const int MaxRows=SqlServerPeopleAccess.MaxPersonCreateDirectory;
    internal string FixtureNonce {get;}
    internal SqlWriteIntent Intent {get;}
    internal SqlWriteFeedCursor Cursor {get;}
    internal bool IsPerson {get;}
    internal long SelectedId {get;}
    internal bool ShowInactive {get;}
    public string Kind=>Intent.Kind;
    private SqlWriteEntity Entity=>IsPerson?SqlWriteEntity.Person:SqlWriteEntity.Car;
    internal sealed record Row(long Id,int Rank,bool Active,string Identity);
    private readonly Row[] before,after;
    private readonly SqlServerPeopleAccess.DirectoryOrderWrite[] writes;

    internal static Row Project(PeoplePerson p)=>new(p.Id,p.SortOrder,p.Active,
        IdentityDigest("person-order-identity",p.Fio,p.Post,p.Birth,p.Note,p.FioGen,p.PostGen));
    internal static Row Project(PeopleCar c)=>new(c.Id,c.SortOrder,c.Active,
        IdentityDigest("car-order-identity",c.Model,c.Plate,c.Note));

    // The existing journal codec preserves exact UTF-16 units (including
    // historical native text), rather than hashing a replacement character.
    private static string IdentityDigest(string kind,params string[] fields)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        SqlWriteBinaryCodec.Text(writer,kind);
        foreach(var field in fields)SqlWriteBinaryCodec.Text(writer,field);
    });

    private static Row[] Project(SqlCarActiveCommand.Snapshot snapshot,bool person,bool showInactive)=>
        person?snapshot.People.Where(p=>showInactive||p.Active).Select(Project).ToArray():
            snapshot.Cars.Where(c=>showInactive||c.Active).Select(Project).ToArray();

    private static string OrderDigest(Row[] rows,bool showInactive)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        writer.Write(showInactive);writer.Write(rows.Length);
        foreach(var row in rows){writer.Write(row.Id);writer.Write(row.Rank);writer.Write(row.Active);SqlWriteBinaryCodec.Text(writer,row.Identity);}
    });

    internal SqlDirectoryReorderCommand(string nonce,SqlCarActiveCommand.Snapshot basis,bool person,bool showInactive,
        IReadOnlyList<long> displayedOrder,long selected,int delta,Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(basis);
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||basis.Cursor.IsPartial||
            !(person?basis.PersonReorderReady:basis.CarReorderReady))throw SqlServerPeopleAccess.DirectoryReorderChanged();
        FixtureNonce=nonce;Cursor=basis.Cursor;IsPerson=person;SelectedId=selected;ShowInactive=showInactive;
        before=Project(basis,person,showInactive);
        if(before.Length is <2 or >MaxRows || !displayedOrder.SequenceEqual(before.Select(row=>row.Id)))
            throw SqlServerPeopleAccess.DirectoryReorderChanged();
        var order=PeopleEntrySelection.MoveOne(displayedOrder,selected,delta) ?? throw SqlServerPeopleAccess.DirectoryReorderChanged();
        var byId=before.ToDictionary(row=>row.Id);
        after=order.Select((id,i)=>byId[id] with {Rank=i+1}).ToArray();
        writes=after.Where(row=>row.Rank!=byId[row.Id].Rank)
            .Select(row=>new SqlServerPeopleAccess.DirectoryOrderWrite(row.Id,row.Rank,byId[row.Id].Rank)).ToArray();
        if(writes.Length==0)throw SqlServerPeopleAccess.DirectoryReorderChanged();
        var changes=writes.Select(row=>new SqlWriteChange(new(Entity,row.Id,RankField),SqlWriteValue.From(row.Original!.Value),SqlWriteValue.From(row.Rank)));
        var digest=new SqlWriteExpectation(new(Entity,1,OrderField),SqlWriteValue.From(OrderDigest(before,showInactive)));
        Intent=new(operation,session,person?PersonFixtureKind:FixtureKind,changes,[digest],protocolEpoch:Cursor.ProtocolEpoch);
    }

    // Explicit closed native numeric shape for registry admission and durable
    // Person compatibility. No arbitrary Person field or generic reorder kind.
    internal static bool HasExactIntentShape(SqlWriteIntent intent)
    {
        if(intent.Kind is not (FixtureKind or PersonFixtureKind)||intent.ProtocolEpoch is null||intent.AtomicGroupId is not null||
            intent.Changes.Count is <1 or >MaxRows||intent.Expectations.Count!=intent.Changes.Count+1)return false;
        var entity=intent.Kind==PersonFixtureKind?SqlWriteEntity.Person:SqlWriteEntity.Car;
        var ranks=new HashSet<int>();
        var expected=intent.Expectations.ToDictionary(e=>e.Target,e=>e.Expected);
        if(!expected.TryGetValue(new(entity,1,OrderField),out var proof)||proof.Value is not string {Length:64} digest||
            !digest.All(ch=>ch is >= '0' and <= '9' or >= 'A' and <= 'F'))return false;
        return intent.Changes.All(c=>c.Target.Entity==entity&&c.Target.Field==RankField&&c.Expected.Value is int old&&
            c.Desired.Value is int rank&&rank is >0 and <=MaxRows&&old!=rank&&ranks.Add(rank)&&
            expected.TryGetValue(c.Target,out var value)&&value.Equals(c.Expected));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {if(!ReferenceEquals(intent,Intent)||!HasExactIntentShape(intent))throw SqlServerPeopleAccess.DirectoryReorderChanged();}

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Structure operation covers exactly one directory, not another
        // directory or any estimate. Native key/range locks also synchronize
        // with existing active/create writers for this directory only.
        return new([new(new(Entity,1,SqlWriteScopeRole.Structure,OrderField),SqlWriteLockMode.Exclusive)]);
    }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!SqlServerPeopleAccess.ReviewedDirectoryReorderShape(conn,tx,IsPerson))throw SqlServerPeopleAccess.DirectoryReorderChanged();
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Directory reorder requires a durable receipt.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var native=SqlServerPeopleAccess.LockDirectoryReorderFrame(conn,tx,IsPerson);
        RequireDisplayedOriginal(native.Rows);
        var history=IsPerson?SqlServerPeopleAccess.LockPersonCreateHistory(conn,tx):SqlServerPeopleAccess.LockCarCreateHistory(conn,tx);
        SqlServerPeopleAccess.ApplyDirectoryOrderCore(conn,tx,IsPerson,writes);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        var terminal=SqlServerPeopleAccess.LockDirectoryReorderFrame(conn,tx,IsPerson);
        RequireNativeTerminal(native,terminal);
        var historyAfter=IsPerson?SqlServerPeopleAccess.LockPersonCreateHistory(conn,tx):SqlServerPeopleAccess.LockCarCreateHistory(conn,tx);
        if(historyAfter.Digest!=history.Digest||!history.Referenced.SetEquals(historyAfter.Referenced))
            throw SqlServerPeopleAccess.DirectoryReorderChanged();
        return receipt;
    }

    internal void RequireDisplayedOriginal(Row[] native)
    {
        if(!native.Where(row=>ShowInactive||row.Active).SequenceEqual(before))throw SqlServerPeopleAccess.DirectoryReorderChanged();
    }

    internal void RequireNativeTerminal(SqlServerPeopleAccess.DirectoryReorderFrame native,SqlServerPeopleAccess.DirectoryReorderFrame terminal)
    {
        var desired=after.ToDictionary(row=>row.Id,row=>row.Rank);
        if(!native.Rows.Select(row=>desired.TryGetValue(row.Id,out var rank)?row with {Rank=rank}:row).OrderBy(row=>row.Id)
            .SequenceEqual(terminal.Rows.OrderBy(row=>row.Id))||
            native.CreatedAt.Count!=terminal.CreatedAt.Count||native.CreatedAt.Any(row=>!terminal.CreatedAt.TryGetValue(row.Key,out var value)||value!=row.Value)||
            !terminal.Rows.Where(row=>ShowInactive||row.Active).SequenceEqual(after))throw SqlServerPeopleAccess.DirectoryReorderChanged();
    }

    internal Task<SqlCarActiveCommand.Snapshot> CaptureReadbackAsync(string cs,SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        return SqlCarActiveCommand.CaptureOwnedSchema32Async(cs,FixtureNonce,showInactive:true,displayed:Cursor);
    }

    internal bool AssessReadback(SqlCarActiveCommand.Snapshot snapshot,SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        return snapshot.Cursor.IsCompletedContinuationOf(Cursor)&&Project(snapshot,IsPerson,ShowInactive).SequenceEqual(after);
    }
}
