using System.Data;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    // One foreground directory ADD needs the same native name normalization as
    // SavePerson. SQL collation cannot prove PeopleRules.PersonKey absence.
    // These bounded reads run only on the creation transaction, not grid edits.
    internal const int MaxPersonCreateDirectory = 4096;
    internal const int MaxPersonCreateHistory = 10000;
    internal const int MaxPersonCreateNote = 16000;

    // Same native access history proof for both directory insertions.
    private const string DirectoryCreateHistoryShape = """
        (SELECT COUNT(*) FROM sys.columns WHERE object_id=@a AND user_type_id=system_type_id AND
          is_computed=0 AND is_hidden=0 AND generated_always_type=0 AND is_nullable=0 AND
          ((name IN(N'id',N'object_id') AND system_type_id=TYPE_ID(N'bigint') AND max_length=8) OR
           (name=N'kind' AND system_type_id=TYPE_ID(N'nvarchar')) OR
           (name=N'data' AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=-1)))=4
        """;

    internal static bool ReviewedPersonCreateShape(SqlConnection conn, SqlTransaction tx,bool activeShapeProven=false) =>
        ReviewedPersonDirectoryShape(conn,tx,activeShapeProven,"INSERT",generated:true);

    internal static bool ReviewedPersonReorderShape(SqlConnection conn,SqlTransaction tx) =>
        ReviewedPersonDirectoryShape(conn,tx,activeShapeProven:false,"UPDATE",generated:false);

    private static bool ReviewedPersonDirectoryShape(SqlConnection conn,SqlTransaction tx,bool activeShapeProven,string permission,bool generated)
    {
        if (!activeShapeProven && !ReviewedPersonActiveShape(conn, tx)) return false;
        using var cmd = Command(conn, tx, """
            DECLARE @p int=OBJECT_ID(N'dbo.people',N'U'), @a int=OBJECT_ID(N'dbo.access_lists',N'U');
            SELECT CASE WHEN @p IS NOT NULL AND @a IS NOT NULL
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=@p)=10
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=@p
                  AND user_type_id=system_type_id AND is_computed=0 AND is_hidden=0 AND generated_always_type=0
                  AND ((name=N'id' AND is_identity=1)
                    OR (name IN(N'fio',N'fio_gen') AND (max_length>=510 OR max_length=-1) AND is_identity=0)
                    OR (name IN(N'post',N'post_gen') AND (max_length>=256 OR max_length=-1) AND is_identity=0)
                    OR (name=N'birth' AND (max_length>=64 OR max_length=-1) AND is_identity=0)
                    OR (name=N'note' AND max_length=-1 AND is_identity=0)
                    OR (name IN(N'active',N'sort_order') AND is_identity=0)
                    OR (name=N'created_at' AND system_type_id IN(TYPE_ID(N'datetime2'),TYPE_ID(N'datetime'))
                        AND is_identity=0 AND is_nullable=0)))=10
              AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=@p OR referenced_object_id=@p)
              AND
            """ + DirectoryCreateHistoryShape + """

              AND HAS_PERMS_BY_NAME(N'dbo.people',N'OBJECT',@permission)=1
              AND HAS_PERMS_BY_NAME(N'dbo.people',N'OBJECT',N'SELECT')=1
              AND HAS_PERMS_BY_NAME(N'dbo.access_lists',N'OBJECT',N'SELECT')=1
            """ + (generated ? " AND " + SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate : "") + " THEN 1 ELSE 0 END;",
            ("@permission",permission));
        return Equals(cmd.ExecuteScalar(), 1);
    }

    internal static PeoplePerson ConfirmNewPersonDraft(PeoplePerson draft)
    {
        if (draft.Id != 0 || !draft.Active || draft.SortOrder != 0 ||
            draft.Note is null or { Length: > MaxPersonCreateNote } ||
            draft.FioGen is null || draft.PostGen is null || draft.Post is null || draft.Birth is null)
            throw new ArgumentException("Введите данные нового сотрудника.");
        var person = NormalizePerson(draft);
        // Reject malformed native text; the receipt must not hash replacement
        // characters and later claim to have retained the user's actual fields.
        var strict = new UTF8Encoding(false, true);
        foreach (var value in new[] { person.Fio, person.Post, person.Birth, person.Note, person.FioGen, person.PostGen })
            _ = strict.GetByteCount(value);
        return person;
    }

    internal static Dictionary<long,string> LockPersonCreateKeys(SqlConnection conn, SqlTransaction tx) =>
        LockDirectoryCreateKeys(conn,tx,person:true);

    internal sealed record CarCreationPeer(PeopleCar Car,DateTime CreatedAt);
    internal sealed record CarCreationKeys(Dictionary<long,string> Keys,Dictionary<long,CarCreationPeer> Peers);

    internal static CarCreationKeys LockCarCreateKeys(SqlConnection conn, SqlTransaction tx)
    {
        var peers=new Dictionary<long,CarCreationPeer>();
        var keys=LockDirectoryCreateKeys(conn,tx,person:false,peers);
        return new(keys,peers);
    }

    // Both .NET canonical identity rules exceed SQL collation semantics. Read
    // only a bounded, held directory key projection, including inactive rows.
    private static Dictionary<long,string> LockDirectoryCreateKeys(SqlConnection conn, SqlTransaction tx,bool person,
        Dictionary<long,CarCreationPeer>? carPeers=null)
    {
        var table=person ? "people" : "cars";
        var field=person ? "fio" : "plate";
        var width=person ? 510 : 64;
        // Only car creation needs the complete existing native peer image.
        // Capture it in the same held key-range read, not a second query.
        var carColumns=carPeers is null ? "" :
            $",CASE WHEN DATALENGTH(model)<=256 THEN model END,CASE WHEN DATALENGTH(note)<={MaxPersonCreateNote*2} THEN note END,active,sort_order,created_at";
        using var cmd = Command(conn, tx, $"""
            SELECT TOP({MaxPersonCreateDirectory+1}) id,
                CASE WHEN DATALENGTH({field})<={width} THEN {field} END{carColumns}
                FROM dbo.{table} WITH(UPDLOCK,HOLDLOCK) ORDER BY id;
            """);
        var keys = new Dictionary<long,string>();
        var budget=new SqlFeedProjectionBudget();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = SqlInteger.ReadInt64(r, 0);
            if (id <= 0 || r.IsDBNull(1) || keys.Count == MaxPersonCreateDirectory ||
                !keys.TryAdd(id, r.GetString(1))) throw DirectoryCreateChanged(person);
            if(carPeers is not null)
            {
                if(r.IsDBNull(2)||r.IsDBNull(3)||r.IsDBNull(4)||r.IsDBNull(5)||r.IsDBNull(6))
                    throw CarCreateChanged();
                budget.Charge(r,1); budget.Charge(r,2); budget.Charge(r,3);
                var car=new PeopleCar(id,r.GetString(2),r.GetString(1),r.GetString(3),SqlFlag.Read(r,4),SqlInteger.ReadInt32(r,5));
                if(!carPeers.TryAdd(id,new(car,r.GetDateTime(6)))) throw CarCreateChanged();
            }
        }
        if (r.NextResult()) throw DirectoryCreateChanged(person);
        return keys;
    }

    internal static void RequireUniqueNewPerson(IReadOnlyDictionary<long,string> keys, PeoplePerson desired,
        long? generated=null, IReadOnlyDictionary<long,string>? before=null) =>
        RequireUniqueDirectoryKey(keys,desired.Fio,person:true,generated,before);

    internal static void RequireUniqueNewCar(IReadOnlyDictionary<long,string> keys, PeopleCar desired,
        long? generated=null, IReadOnlyDictionary<long,string>? before=null) =>
        RequireUniqueDirectoryKey(keys,desired.Plate,person:false,generated,before);

    private static void RequireUniqueDirectoryKey(IReadOnlyDictionary<long,string> keys,string desired,bool person,
        long? generated,IReadOnlyDictionary<long,string>? before)
    {
        string Canonical(string text) => person ? PeopleRules.PersonKey(text) : PeopleRules.PlateKey(text);
        var key=Canonical(desired);
        // Legacy cars without a plate are allowed when model is provided;
        // blank plate is not a unique identifier, unlike employee names.
        var unique=person || key.Length!=0;
        if (generated is null)
        {
            if (keys.Count>=MaxPersonCreateDirectory) throw DirectoryCreateChanged(person);
            if (unique && keys.Values.Any(value => Canonical(value)==key))
                throw new SqlWriteDependencyException(person ? "Сотрудник с таким ФИО уже существует." : "Автомобиль с таким госномером уже существует.");
            return;
        }
        if (before is null || generated<=0 || before.ContainsKey(generated.Value) ||
            keys.Count != before.Count+1 || !keys.TryGetValue(generated.Value,out var actual) ||
            actual!=desired || (unique && keys.Any(p=>p.Key!=generated && Canonical(p.Value)==key)) ||
            before.Any(p=>!keys.TryGetValue(p.Key,out var retained)||retained!=p.Value))
            throw DirectoryCreateChanged(person);
    }

    internal static void RequireCarCreationPeers(CarCreationKeys before,CarCreationKeys terminal,long generated)
    {
        if(terminal.Peers.Count!=before.Peers.Count+1 || !terminal.Peers.ContainsKey(generated) ||
            before.Peers.Any(p=>!terminal.Peers.TryGetValue(p.Key,out var actual)||actual!=p.Value))
            throw CarCreateChanged();
    }

    private static SqlWriteDependencyException DirectoryCreateChanged(bool person) => person ? PersonCreateChanged() : CarCreateChanged();

    internal static DateTime VerifyCreatedPerson(SqlConnection conn, SqlTransaction tx, PeoplePerson desired)
    {
        VerifySavedPerson(conn, tx, desired);
        return VerifyCreatedDirectoryTime(conn,tx,desired.Id,person:true);
    }

    internal static DateTime VerifyCreatedCar(SqlConnection conn, SqlTransaction tx, PeopleCar desired)
    {
        VerifySavedCar(conn,tx,desired);
        return VerifyCreatedDirectoryTime(conn,tx,desired.Id,person:false);
    }

    private static DateTime VerifyCreatedDirectoryTime(SqlConnection conn,SqlTransaction tx,long id,bool person)
    {
        var table=person ? "people" : "cars";
        using var cmd = Command(conn, tx, $"SELECT created_at FROM dbo.{table} WITH(HOLDLOCK) WHERE id=@id;", ("@id",id));
        using var r=cmd.ExecuteReader();
        if(!r.Read() || r.IsDBNull(0)) throw DirectoryCreateChanged(person);
        var time=r.GetDateTime(0);
        if(r.Read() || r.NextResult()) throw DirectoryCreateChanged(person);
        return time;
    }

    internal sealed record DirectoryHistoryProof(string Digest, IReadOnlySet<long> Referenced);

    // Every legacy/current list carries its own immutable Person IDs. Do not
    // reuse a reseeded identity which already appears in history. Unknown or
    // ambiguous JSON refuses creation, not "no references". Never modify it.
    internal static IReadOnlyList<long> PersonHistoryReferences(string kind,string data) =>
        DirectoryHistoryReferences(kind,data,person:true).People;

    internal static IReadOnlyList<long> CarHistoryReferences(string kind,string data) =>
        DirectoryHistoryReferences(kind,data,person:false).Cars;

    internal static IReadOnlyList<long> PersonDeleteHistoryReferences(string kind,string data)=>
        DirectoryHistoryReferences(kind,data,person:true,strictDelete:true).People;

    internal static IReadOnlyList<long> CarDeleteHistoryReferences(string kind,string data)=>
        DirectoryHistoryReferences(kind,data,person:false,strictDelete:true).Cars;

    private static (IReadOnlyList<long> People,IReadOnlyList<long> Cars) DirectoryHistoryReferences(string kind,string data,bool person,bool strictDelete=false)
    {
        if (kind=="list")
        {
            var selection=AccessListHistoryPreview.ReadSelection(data,requireReviewedDeleteShape:strictDelete);
            return (selection.People,selection.Cars);
        }
        if (kind!="order") throw DirectoryCreateChanged(person);
        using var json=JsonDocument.Parse(data);
        if (json.RootElement.ValueKind!=JsonValueKind.Object) throw DirectoryCreateChanged(person);
        if(strictDelete)AccessDirectoryDeleteHistoryShape.RequireOrder(json.RootElement);
        long? selectedPerson=null;
        var legacyScalar=false;
        var peopleEmpty=false;
        var carsEmpty=false;
        foreach (var property in json.RootElement.EnumerateObject())
        {
            // Old native order snapshots may retain the two empty selection
            // arrays alongside the scalar person_id. They carry no directory
            // references; prove their exact spelling, array type, emptiness
            // and uniqueness rather than treating unknown aliases as empty.
            if (property.Name.Equals("people",StringComparison.OrdinalIgnoreCase))
            {
                if (peopleEmpty || property.Name!="people" || property.Value.ValueKind!=JsonValueKind.Array ||
                    property.Value.GetArrayLength()!=0) throw DirectoryCreateChanged(person);
                peopleEmpty=true;
                continue;
            }
            if (property.Name.Equals("cars",StringComparison.OrdinalIgnoreCase))
            {
                if (carsEmpty || property.Name!="cars" || property.Value.ValueKind!=JsonValueKind.Array ||
                    property.Value.GetArrayLength()!=0) throw DirectoryCreateChanged(person);
                carsEmpty=true;
                continue;
            }
            if (property.Name.Equals("CarId",StringComparison.OrdinalIgnoreCase) ||
                property.Name.Equals("car_id",StringComparison.OrdinalIgnoreCase))
                throw DirectoryCreateChanged(person);
            if (!property.Name.Equals("PersonId",StringComparison.OrdinalIgnoreCase) &&
                !property.Name.Equals("person_id",StringComparison.OrdinalIgnoreCase)) continue;
            if (selectedPerson.HasValue || property.Value.ValueKind!=JsonValueKind.Number ||
                !property.Value.TryGetInt64(out var id) || id<=0) throw DirectoryCreateChanged(person);
            selectedPerson=id;
            legacyScalar=property.Name=="person_id";
        }
        if (selectedPerson is not long selected || (peopleEmpty || carsEmpty) && !legacyScalar)
            throw DirectoryCreateChanged(person);
        // Orders are issued only for a person and cannot refer to a car.
        return ([selected],[]);
    }

    internal static DirectoryHistoryProof LockPersonCreateHistory(SqlConnection conn, SqlTransaction tx) =>
        LockDirectoryCreateHistory(conn,tx,person:true);

    internal static DirectoryHistoryProof LockCarCreateHistory(SqlConnection conn, SqlTransaction tx) =>
        LockDirectoryCreateHistory(conn,tx,person:false);

    private static DirectoryHistoryProof LockDirectoryCreateHistory(SqlConnection conn, SqlTransaction tx,bool person) =>
        ReadDirectoryHistory(conn,tx,person,hold:true,strictDelete:false,default).For(person);

    // Both optional Delete buttons can share one immutable history image.
    internal sealed record DirectoryHistoryPair(string Digest,IReadOnlySet<long> People,IReadOnlySet<long> Cars)
    {
        internal DirectoryHistoryProof For(bool person)=>new(Digest,person?People:Cars);
    }

    internal static DirectoryHistoryPair ReadDirectoryDeleteHistory(SqlConnection conn,SqlTransaction tx,bool person,CancellationToken token=default)=>
        ReadDirectoryHistory(conn,tx,person,hold:false,strictDelete:true,token);

    internal static DirectoryHistoryProof LockDirectoryDeleteHistory(SqlConnection conn,SqlTransaction tx,bool person)=>
        ReadDirectoryHistory(conn,tx,person,hold:true,strictDelete:true,default).For(person);

    private static DirectoryHistoryPair ReadDirectoryHistory(SqlConnection conn,SqlTransaction tx,bool person,bool hold,bool strictDelete,CancellationToken token)
    {
        var hint=hold?"WITH(HOLDLOCK)":"";
        // Delete additionally proves the complete native history metadata.
        var metadata=strictDelete?",created_at,CASE WHEN DATALENGTH([user])<=256 THEN [user] END,CASE WHEN DATALENGTH([file])<=2000000 THEN [file] END":"";
        using var cmd = Command(conn, tx, $"""
            SELECT TOP({MaxPersonCreateHistory+1}) id,object_id,kind,
                CASE WHEN DATALENGTH([data])<=2000000 THEN [data] END{metadata}
            FROM dbo.access_lists {hint} ORDER BY id;
            """);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        var budget = new SqlFeedProjectionBudget();
        var people = new HashSet<long>();var cars = new HashSet<long>();
        var count=0; long previous=0;
        var digest=SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var id=SqlInteger.ReadInt64(r,0);
                var owner=SqlInteger.ReadInt64(r,1);
                if (++count>MaxPersonCreateHistory || id<=previous || owner<=0 || r.IsDBNull(2) || r.IsDBNull(3))
                    throw DirectoryCreateChanged(person);
                previous=id;
                budget.Charge(r,2); budget.Charge(r,3);
                var kind=r.GetString(2); var payload=r.GetString(3);
                var references=DirectoryHistoryReferences(kind,payload,person,strictDelete);
                if(strictDelete||person)people.UnionWith(references.People);
                if(strictDelete||!person)cars.UnionWith(references.Cars);
                writer.Write(id); writer.Write(owner);
                SqlWriteBinaryCodec.Text(writer,kind); SqlWriteBinaryCodec.Text(writer,payload);
                if(strictDelete)
                {
                    if(r.IsDBNull(4)||r.IsDBNull(5)||r.IsDBNull(6))throw DirectoryCreateChanged(person);
                    budget.Charge(r,5);budget.Charge(r,6);
                    writer.Write(r.GetDateTime(4).ToBinary());SqlWriteBinaryCodec.Text(writer,r.GetString(5));SqlWriteBinaryCodec.Text(writer,r.GetString(6));
                }
            }
            if(r.NextResult()) throw DirectoryCreateChanged(person);
        });
        return new(digest,people,cars);
    }

    internal static SqlWriteDependencyException PersonCreateChanged() =>
        new("Состав справочника или история допусков не подтверждены. Сотрудник не добавлен.");
}
