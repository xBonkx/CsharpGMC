using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// New physical car only. No selection in a particular object's access
// list, no implicit import or reactivation, no Undo invented for legacy Add.
internal sealed class SqlCarCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_car_create";
    internal const string CreationField="car_creation";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    internal SqlWriteFeedCursor Cursor { get; }
    public string Kind=>FixtureKind;
    private readonly PeopleCar desired;

    internal SqlCarCreateCommand(string nonce,SqlCarActiveCommand.Snapshot basis,
        PeopleCar draft,Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(draft);
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            basis.Cursor.IsPartial || !basis.CarCreateReady)
            throw SqlServerPeopleAccess.CarCreateChanged();
        desired=SqlServerPeopleAccess.ConfirmNewCarDraft(draft);
        // The displayed active list is only an early check; the write locks
        // all canonical plates (including inactive cars) before INSERT.
        SqlServerPeopleAccess.RequireUniqueNewCar(basis.Cars.ToDictionary(p=>p.Id,p=>p.Plate),desired);
        FixtureNonce=nonce; Cursor=basis.Cursor;
        var digest=CarIdentity(desired); // exact native fields; Active is always true
        var target=new SqlWriteTarget(SqlWriteEntity.Car,1,CreationField);
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(null),SqlWriteValue.From(digest))],
            protocolEpoch:Cursor.ProtocolEpoch);
    }

    // Only the exact new kind/one creation subject/absence/digest may extend
    // the existing Car durable gate. No general Car field admission.
    internal static bool HasExactIntentShape(SqlWriteIntent intent) =>
        intent.Kind==FixtureKind && intent.ProtocolEpoch.HasValue && intent.AtomicGroupId is null && intent.Changes.Count==1 &&
        intent.Expectations.Count==1 && intent.Changes.Single() is { } change &&
        change.Target==new SqlWriteTarget(SqlWriteEntity.Car,1,CreationField) &&
        change.Expected.Value is null && change.Desired.Value is string { Length:64 } digest &&
        digest.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F') &&
        intent.Expectations.Single()==new SqlWriteExpectation(change.Target,change.Expected);

    internal static string CarIdentity(PeopleCar row) => SqlServerPeopleAccess.OrderStateDigest("car-creation-identity",
        row.Model,row.Plate,row.Note,row.Active ? "1" : "0",row.SortOrder.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(intent,Intent) || !HasExactIntentShape(intent))
            throw SqlServerPeopleAccess.CarCreateChanged();
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Creation serialization is separate from the active/identity locks
        // on existing physical cars. SQL allocates the real new ID.
        return new([new(new(SqlWriteEntity.Car,1,SqlWriteScopeRole.CatalogKey,CreationField),SqlWriteLockMode.Exclusive)]);
    }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (!SqlServerPeopleAccess.ReviewedCarCreateShape(conn,tx))
            throw SqlServerPeopleAccess.CarCreateChanged();
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        throw new InvalidOperationException("Car creation requires its durable receipt.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var before=SqlServerPeopleAccess.LockCarCreateKeys(conn,tx);
        SqlServerPeopleAccess.RequireUniqueNewCar(before.Keys,desired);
        var history=SqlServerPeopleAccess.LockCarCreateHistory(conn,tx);
        var id=SqlServerPeopleAccess.InsertCarCore(conn,tx,desired);
        if (before.Keys.ContainsKey(id) || history.Referenced.Contains(id))
            throw SqlServerPeopleAccess.CarCreateChanged(); // historical dangling/reseeded identity
        var created=desired with { Id=id };
        var createdAt=SqlServerPeopleAccess.VerifyCreatedCar(conn,tx,created);
        var change=intent.Changes.Single();
        var generated=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[id]);
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)])
            {GeneratedIdentity=generated};
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        // Provisional journal: compare exact native row, key range, historical
        // references and protected generated identity AFTER its terminal INSERT.
        if (SqlServerPeopleAccess.VerifyCreatedCar(conn,tx,created)!=createdAt ||
            DecodeConfirmedId(ReadIdentity(conn,tx,default),generated)!=id)
            throw SqlServerPeopleAccess.CarCreateChanged();
        var terminalKeys=SqlServerPeopleAccess.LockCarCreateKeys(conn,tx);
        SqlServerPeopleAccess.RequireUniqueNewCar(terminalKeys.Keys,desired,id,before.Keys);
        SqlServerPeopleAccess.RequireCarCreationPeers(before,terminalKeys,id);
        var terminal=SqlServerPeopleAccess.LockCarCreateHistory(conn,tx);
        if (terminal.Digest!=history.Digest || terminal.Referenced.Contains(id))
            throw SqlServerPeopleAccess.CarCreateChanged();
        return receipt;
    }

    internal long DecodeConfirmedId(byte[]? stored,byte[]? acknowledged)
    {
        if (stored is null || acknowledged is not null && !stored.AsSpan().SequenceEqual(acknowledged))
            throw new InvalidDataException("Exact generated car ID missing.");
        return SqlWriteGeneratedIds.Decode(stored,Intent,FixtureNonce,1).Single();
    }

    private byte[]? ReadIdentity(SqlConnection conn,SqlTransaction tx,CancellationToken token) =>
        SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token);

    internal sealed record Readback(SqlCarActiveCommand.Snapshot Snapshot,long Id,bool Matches);

    internal Task<Readback> CaptureReadbackAsync(string connection,SqlWriteExecutionResult result)
    {
        var ack=SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,Cursor);
            var id=DecodeConfirmedId(ReadIdentity(conn,tx,ct),ack.GeneratedIdentity);
            var snapshot=SqlCarActiveCommand.ReadSnapshot(conn,tx,cursor,showInactive:true,ct);
            return new Readback(snapshot,id,Matches(snapshot,id));
        },default);
    }

    internal bool Matches(SqlCarActiveCommand.Snapshot snapshot,long id) =>
        id>0 && snapshot.Cursor.IsCompletedContinuationOf(Cursor) &&
        snapshot.Cars.Count(p=>p.Id==id)==1 &&
        snapshot.Cars.Single(p=>p.Id==id) == (desired with { Id=id }) &&
        (PeopleRules.PlateKey(desired.Plate).Length==0 ||
         snapshot.Cars.Count(p=>PeopleRules.PlateKey(p.Plate)==PeopleRules.PlateKey(desired.Plate))==1);
}
