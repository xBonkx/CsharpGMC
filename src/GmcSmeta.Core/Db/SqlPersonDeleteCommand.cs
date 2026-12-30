using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// A physical deletion only for one positively unreferenced employee. Linked
// employees use the existing independent active toggle; never silently turn
// this receipt into a different soft-deactivation operation. No inverse.
internal sealed class SqlPersonDeleteCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_person_delete",DeleteField="person_deletion";
    internal string FixtureNonce {get;}
    internal SqlWriteIntent Intent {get;}
    internal SqlWriteFeedCursor Cursor {get;}
    internal long PersonId=>original.Id;
    public string Kind=>FixtureKind;
    private readonly PeoplePerson original;
    private readonly DateTime createdAt;

    internal SqlPersonDeleteCommand(string nonce,SqlCarActiveCommand.Snapshot basis,long id,Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(basis);
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||basis.Cursor.IsPartial||id<=0||
            basis.PersonDeletion is not { } admission||!admission.Eligible.TryGetValue(id,out var time)||
            admission.History.Referenced.Contains(id)||basis.People.SingleOrDefault(p=>p.Id==id) is not { } person)
            throw SqlServerPeopleAccess.PersonDeleteChanged();
        createdAt=time;FixtureNonce=nonce;Cursor=basis.Cursor;original=person with {Selected=false};
        var target=new SqlWriteTarget(SqlWriteEntity.Person,id,DeleteField);
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(NativeIdentity(original,createdAt)),SqlWriteValue.From(null))],protocolEpoch:Cursor.ProtocolEpoch);
    }

    // Reuse the exact UTF-16 rank-operation identity instead of a second
    // person text fingerprint. The native creation timestamp distinguishes a
    // physically reused ID even when all visible fields happened to match.
    internal static string NativeIdentity(PeoplePerson p,DateTime created)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        var row=SqlDirectoryReorderCommand.Project(p);
        writer.Write(row.Id);writer.Write(row.Rank);writer.Write(row.Active);
        SqlWriteBinaryCodec.Text(writer,row.Identity);writer.Write(created.ToBinary());
    });

    internal static bool HasExactIntentShape(SqlWriteIntent intent)=>
        intent.Kind==FixtureKind&&intent.ProtocolEpoch.HasValue&&intent.AtomicGroupId is null&&intent.Changes.Count==1&&intent.Expectations.Count==1&&
        intent.Changes.Single() is { } change&&change.Target.Entity==SqlWriteEntity.Person&&change.Target.Field==DeleteField&&
        change.Expected.Value is string {Length:64} digest&&digest.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F')&&change.Desired.Value is null&&
        intent.Expectations.Single()==new SqlWriteExpectation(change.Target,change.Expected);

    private void RequireIntent(SqlWriteIntent intent)
    {if(!ReferenceEquals(intent,Intent)||!HasExactIntentShape(intent))throw SqlServerPeopleAccess.PersonDeleteChanged();}

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Same identity/active locks shared by real list issuance and active
        // toggles, plus the native row/range proof against legacy/writer CAS.
        return new([new(new(SqlWriteEntity.Person,PersonId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Person,PersonId,SqlCarActiveCommand.ActiveField),SqlWriteLockMode.Exclusive)]);
    }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {RequireIntent(intent);if(!SqlServerPeopleAccess.ReviewedPersonDeleteShape(conn,tx))throw SqlServerPeopleAccess.PersonDeleteChanged();}

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Employee deletion requires its durable receipt.");

    internal void RequireNativeOriginal(PeoplePerson person,DateTime time)
    {
        if(person!=original||time.ToBinary()!=createdAt.ToBinary()||
            Intent.Changes.Single().Expected.Value is not string digest||NativeIdentity(person,time)!=digest)
            throw SqlServerPeopleAccess.PersonDeleteChanged();
    }

    internal void RequireUnreferenced(SqlServerPeopleAccess.DirectoryHistoryProof history)
    {
        if(history.Referenced.Contains(PersonId))throw new SqlWriteDependencyException(
            "\u0421\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a \u0441\u0432\u044f\u0437\u0430\u043d \u0441 \u0438\u0441\u0442\u043e\u0440\u0438\u0435\u0439. \u0418\u0441\u043f\u043e\u043b\u044c\u0437\u0443\u0439\u0442\u0435 \u00ab\u041d\u0435 \u0440\u0430\u0431\u043e\u0442\u0430\u0435\u0442\u00bb.");
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var rows=SqlServerPeopleAccess.ReadPeopleActiveForUpdate(conn,tx,[PersonId]);
        if(rows.Count!=1||!rows.TryGetValue(PersonId,out var row))throw SqlServerPeopleAccess.PersonDeleteChanged();
        RequireNativeOriginal(row,SqlServerPeopleAccess.ReadPersonDeleteTimeForUpdate(conn,tx,PersonId));
        var history=SqlServerPeopleAccess.LockPersonDeleteHistory(conn,tx);
        RequireUnreferenced(history);
        SqlServerPeopleAccess.DeleteUnreferencedPersonCore(conn,tx,PersonId);
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        // Exact native absence and full historical rows including metadata,
        // after the terminal journal INSERT, in the same held transaction.
        SqlServerPeopleAccess.VerifyDirectoryMutation(conn,tx,person:true,[PersonId],removed:new HashSet<long>{PersonId});
        var terminal=SqlServerPeopleAccess.LockPersonDeleteHistory(conn,tx);
        RequireUnreferenced(terminal);
        if(terminal.Digest!=history.Digest||!history.Referenced.SetEquals(terminal.Referenced))throw SqlServerPeopleAccess.PersonDeleteChanged();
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
            var history=snapshot.PersonDeletion?.History;
            if(history is null)
            {
                if(!SqlServerPeopleAccess.ReviewedPersonDeleteReadbackShape(conn,tx))throw SqlServerPeopleAccess.PersonDeleteChanged();
                history=SqlServerPeopleAccess.ReadPersonDeleteHistory(conn,tx,ct);
            }
            return new Readback(snapshot,Matches(snapshot,history));
        },CancellationToken.None);
    }

    internal bool Matches(SqlCarActiveCommand.Snapshot snapshot,SqlServerPeopleAccess.DirectoryHistoryProof history)=>
        snapshot.Cursor.IsCompletedContinuationOf(Cursor)&&snapshot.People.All(p=>p.Id!=PersonId)&&!history.Referenced.Contains(PersonId);
}
