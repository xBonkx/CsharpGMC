using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// One physical deletion mechanism for the two distinct durable kinds. Linked
// entries use the existing independent active toggle; never silently turn
// a deletion receipt into a soft-deactivation operation. No inverse.
internal abstract class SqlDirectoryDeleteCommand : ISqlWriteAdapter
{
    internal string FixtureNonce {get;}
    internal SqlWriteIntent Intent {get;}
    internal SqlWriteFeedCursor Cursor {get;}
    internal bool IsPerson {get;}
    internal long TargetId {get;}
    private SqlWriteEntity Entity=>IsPerson?SqlWriteEntity.Person:SqlWriteEntity.Car;
    public string Kind=>Intent.Kind;
    private readonly object original;
    private readonly DateTime createdAt;

    protected SqlDirectoryDeleteCommand(string nonce,SqlCarActiveCommand.Snapshot basis,bool person,long id,Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(basis);
        IsPerson=person;TargetId=id;
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||basis.Cursor.IsPartial||id<=0||
            (person?basis.PersonDeletion:basis.CarDeletion) is not { } admission||!admission.Eligible.TryGetValue(id,out var time)||
            admission.History.Referenced.Contains(id))throw Changed();
        if(person)
            original=basis.People.SingleOrDefault(p=>p.Id==id) is { } employee ? employee with {Selected=false} : throw Changed();
        else
            original=basis.Cars.SingleOrDefault(c=>c.Id==id) is { } car ? car with {Selected=false} : throw Changed();
        createdAt=time;FixtureNonce=nonce;Cursor=basis.Cursor;
        var target=new SqlWriteTarget(Entity,id,person?SqlPersonDeleteCommand.DeleteField:SqlCarDeleteCommand.DeleteField);
        Intent=new(operation,session,person?SqlPersonDeleteCommand.FixtureKind:SqlCarDeleteCommand.FixtureKind,
            [new(target,SqlWriteValue.From(NativeIdentity(original,createdAt)),SqlWriteValue.From(null))],protocolEpoch:Cursor.ProtocolEpoch);
    }

    private SqlWriteDependencyException Changed()=>SqlServerPeopleAccess.DirectoryDeleteChanged(IsPerson);

    // Reuse the exact UTF-16 rank-operation identity instead of a second
    // directory text fingerprint. The native creation timestamp distinguishes a
    // physically reused ID even when all visible fields happened to match.
    internal static string NativeIdentity(object original,DateTime created)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        var row=original switch
        {
            PeoplePerson p=>SqlDirectoryReorderCommand.Project(p),
            PeopleCar c=>SqlDirectoryReorderCommand.Project(c),
            _=>throw new ArgumentException("Exact directory row required.",nameof(original))
        };
        writer.Write(row.Id);writer.Write(row.Rank);writer.Write(row.Active);
        SqlWriteBinaryCodec.Text(writer,row.Identity);writer.Write(created.ToBinary());
    });

    protected static bool HasShape(SqlWriteIntent intent,bool person)=>
        intent.Kind==(person?SqlPersonDeleteCommand.FixtureKind:SqlCarDeleteCommand.FixtureKind)&&intent.ProtocolEpoch.HasValue&&intent.AtomicGroupId is null&&intent.Changes.Count==1&&intent.Expectations.Count==1&&
        intent.Changes.Single() is { } change&&change.Target.Entity==(person?SqlWriteEntity.Person:SqlWriteEntity.Car)&&
        change.Target.Field==(person?SqlPersonDeleteCommand.DeleteField:SqlCarDeleteCommand.DeleteField)&&
        change.Expected.Value is string {Length:64} digest&&digest.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F')&&change.Desired.Value is null&&
        intent.Expectations.Single()==new SqlWriteExpectation(change.Target,change.Expected);

    internal static bool OwnsIntent(ISqlWriteAdapter adapter,SqlWriteIntent intent,string? nonce)=>
        adapter is SqlDirectoryDeleteCommand deletion&&ReferenceEquals(deletion.Intent,intent)&&deletion.FixtureNonce==nonce&&
        (intent.Kind==SqlPersonDeleteCommand.FixtureKind&&deletion is SqlPersonDeleteCommand&&HasShape(intent,true)||
         intent.Kind==SqlCarDeleteCommand.FixtureKind&&deletion is SqlCarDeleteCommand&&HasShape(intent,false));

    private void RequireIntent(SqlWriteIntent intent)
    {if(!ReferenceEquals(intent,Intent)||!HasShape(intent,IsPerson))throw Changed();}

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Same identity/active locks shared by real list issuance and active
        // toggles, plus the native row/range proof against legacy/writer CAS.
        return new([new(new(Entity,TargetId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(new(Entity,TargetId,SqlCarActiveCommand.ActiveField),SqlWriteLockMode.Exclusive)]);
    }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {RequireIntent(intent);if(!(IsPerson?SqlServerPeopleAccess.ReviewedPersonDeleteShape(conn,tx):SqlServerPeopleAccess.ReviewedCarDeleteShape(conn,tx)))throw Changed();}

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Directory deletion requires its durable receipt.");

    internal void RequireNativeOriginal(object row,DateTime time)
    {
        if(!Equals(row,original)||time.ToBinary()!=createdAt.ToBinary()||
            Intent.Changes.Single().Expected.Value is not string digest||NativeIdentity(row,time)!=digest)
            throw Changed();
    }

    internal void RequireUnreferenced(SqlServerPeopleAccess.DirectoryHistoryProof history)
    {
        if(history.Referenced.Contains(TargetId))throw new SqlWriteDependencyException(IsPerson?
            "\u0421\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a \u0441\u0432\u044f\u0437\u0430\u043d \u0441 \u0438\u0441\u0442\u043e\u0440\u0438\u0435\u0439. \u0418\u0441\u043f\u043e\u043b\u044c\u0437\u0443\u0439\u0442\u0435 \u00ab\u041d\u0435 \u0440\u0430\u0431\u043e\u0442\u0430\u0435\u0442\u00bb.":
            "\u0410\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u044c \u0441\u0432\u044f\u0437\u0430\u043d \u0441 \u0438\u0441\u0442\u043e\u0440\u0438\u0435\u0439. \u0418\u0441\u043f\u043e\u043b\u044c\u0437\u0443\u0439\u0442\u0435 \u00ab\u041d\u0435 \u0440\u0430\u0431\u043e\u0442\u0430\u0435\u0442\u00bb.");
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var native=SqlServerPeopleAccess.ReadDirectoryDeleteOriginalForUpdate(conn,tx,IsPerson,TargetId);
        RequireNativeOriginal(native.Row,native.Created);
        var history=SqlServerPeopleAccess.LockDirectoryDeleteHistory(conn,tx,IsPerson);
        RequireUnreferenced(history);
        SqlServerPeopleAccess.DeleteUnreferencedDirectoryCore(conn,tx,IsPerson,TargetId);
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        // Exact native absence and full historical rows including metadata,
        // after the terminal journal INSERT, in the same held transaction.
        SqlServerPeopleAccess.VerifyDirectoryMutation(conn,tx,IsPerson,[TargetId],removed:new HashSet<long>{TargetId});
        var terminal=SqlServerPeopleAccess.LockDirectoryDeleteHistory(conn,tx,IsPerson);
        RequireUnreferenced(terminal);
        if(terminal.Digest!=history.Digest||!history.Referenced.SetEquals(terminal.Referenced))throw Changed();
        return receipt;
    }

    internal sealed record Readback(SqlCarActiveCommand.Snapshot Snapshot,bool Matches);
    internal Task<Readback> CaptureReadbackAsync(string cs,SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,Cursor);
            var snapshot=SqlCarActiveCommand.ReadSnapshot(conn,tx,cursor,true,ct);
            // Confirmed earlier receipt remains readable if the optional
            // button is subsequently disabled. Verify absence independently.
            var history=(IsPerson?snapshot.PersonDeletion:snapshot.CarDeletion)?.History;
            if(history is null)
            {
                if(!(IsPerson?SqlServerPeopleAccess.ReviewedPersonDeleteReadbackShape(conn,tx):SqlServerPeopleAccess.ReviewedCarDeleteReadbackShape(conn,tx)))throw Changed();
                history=snapshot.DeletionHistory?.For(IsPerson)??SqlServerPeopleAccess.ReadDirectoryDeleteHistory(conn,tx,IsPerson,ct).For(IsPerson);
            }
            return new Readback(snapshot,Matches(snapshot,history));
        },CancellationToken.None);
    }

    internal bool Matches(SqlCarActiveCommand.Snapshot snapshot,SqlServerPeopleAccess.DirectoryHistoryProof history)=>
        snapshot.Cursor.IsCompletedContinuationOf(Cursor)&&(IsPerson?snapshot.People.All(p=>p.Id!=TargetId):snapshot.Cars.All(c=>c.Id!=TargetId))&&
        !history.Referenced.Contains(TargetId);
}

// Keep the admitted person kind and type exactly as before. Both wrappers
// use the one implementation; registry approval remains independently scoped.
internal sealed class SqlPersonDeleteCommand : SqlDirectoryDeleteCommand
{
    internal const string FixtureKind="fixture32_person_delete",DeleteField="person_deletion";
    internal long PersonId=>TargetId;
    internal SqlPersonDeleteCommand(string nonce,SqlCarActiveCommand.Snapshot basis,long id,Guid operation,Guid session):
        base(nonce,basis,true,id,operation,session) { }
    internal static bool HasExactIntentShape(SqlWriteIntent intent)=>HasShape(intent,true);
}

internal sealed class SqlCarDeleteCommand : SqlDirectoryDeleteCommand
{
    internal const string FixtureKind="fixture32_car_delete",DeleteField="car_deletion";
    internal SqlCarDeleteCommand(string nonce,SqlCarActiveCommand.Snapshot basis,long id,Guid operation,Guid session):
        base(nonce,basis,false,id,operation,session) { }
    internal static bool HasExactIntentShape(SqlWriteIntent intent)=>HasShape(intent,false);
}
