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

    internal static bool ReviewedPersonCreateShape(SqlConnection conn, SqlTransaction tx,bool activeShapeProven=false)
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
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=@a AND user_type_id=system_type_id AND
                    is_computed=0 AND is_hidden=0 AND generated_always_type=0 AND is_nullable=0 AND
                    ((name IN(N'id',N'object_id') AND system_type_id=TYPE_ID(N'bigint') AND max_length=8) OR
                     (name=N'kind' AND system_type_id=TYPE_ID(N'nvarchar')) OR
                     (name=N'data' AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=-1)))=4
              AND HAS_PERMS_BY_NAME(N'dbo.people',N'OBJECT',N'INSERT')=1
              AND HAS_PERMS_BY_NAME(N'dbo.people',N'OBJECT',N'SELECT')=1
              AND HAS_PERMS_BY_NAME(N'dbo.access_lists',N'OBJECT',N'SELECT')=1
              AND
            """ + " " + SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate + " THEN 1 ELSE 0 END;");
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

    internal static Dictionary<long,string> LockPersonCreateKeys(SqlConnection conn, SqlTransaction tx)
    {
        // Full normalized-key absence cannot currently use an SQL seek: the
        // existing .NET canonical key also handles whitespace, case and Ё/Е.
        // Lock only this small directory for the explicit creation, including
        // its absent key range, rather than a document or the global revision.
        using var cmd = Command(conn, tx, $"""
            SELECT TOP({MaxPersonCreateDirectory+1}) id,
                CASE WHEN DATALENGTH(fio)<=510 THEN fio END
                FROM dbo.people WITH(UPDLOCK,HOLDLOCK) ORDER BY id;
            """);
        var keys = new Dictionary<long,string>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = SqlInteger.ReadInt64(r, 0);
            if (id <= 0 || r.IsDBNull(1) || keys.Count == MaxPersonCreateDirectory ||
                !keys.TryAdd(id, r.GetString(1))) throw PersonCreateChanged();
        }
        if (r.NextResult()) throw PersonCreateChanged();
        return keys;
    }

    internal static void RequireUniqueNewPerson(IReadOnlyDictionary<long,string> keys, PeoplePerson desired,
        long? generated=null, IReadOnlyDictionary<long,string>? before=null)
    {
        var key = PeopleRules.PersonKey(desired.Fio);
        if (generated is null)
        {
            if (keys.Count>=MaxPersonCreateDirectory) throw PersonCreateChanged();
            if (keys.Values.Any(fio => PeopleRules.PersonKey(fio) == key))
                throw new SqlWriteDependencyException("Сотрудник с таким ФИО уже существует.");
            return;
        }
        if (before is null || generated<=0 || before.ContainsKey(generated.Value) ||
            keys.Count != before.Count+1 || !keys.TryGetValue(generated.Value, out var actual) ||
            actual != desired.Fio ||
            keys.Any(p => p.Key != generated && PeopleRules.PersonKey(p.Value) == key) ||
            before.Any(p => !keys.TryGetValue(p.Key, out var retained) || retained != p.Value))
            throw PersonCreateChanged();
    }

    internal static DateTime VerifyCreatedPerson(SqlConnection conn, SqlTransaction tx, PeoplePerson desired)
    {
        VerifySavedPerson(conn, tx, desired);
        using var cmd = Command(conn, tx, "SELECT created_at FROM dbo.people WITH(HOLDLOCK) WHERE id=@id;", ("@id",desired.Id));
        using var r = cmd.ExecuteReader();
        if (!r.Read() || r.IsDBNull(0)) throw PersonCreateChanged();
        var time = r.GetDateTime(0);
        if (r.Read() || r.NextResult()) throw PersonCreateChanged();
        return time;
    }

    internal sealed record PersonHistoryProof(string Digest, IReadOnlySet<long> Referenced);

    // Every legacy/current list carries its own immutable Person IDs. Do not
    // reuse a reseeded identity which already appears in history. Unknown or
    // ambiguous JSON refuses creation, not "no references". Never modify it.
    internal static IReadOnlyList<long> PersonHistoryReferences(string kind,string data)
    {
        if (kind=="list") return AccessListHistoryPreview.ReadSelection(data).People;
        if (kind!="order") throw PersonCreateChanged();
        using var json=JsonDocument.Parse(data);
        if (json.RootElement.ValueKind!=JsonValueKind.Object) throw PersonCreateChanged();
        long? person=null;
        foreach (var property in json.RootElement.EnumerateObject())
        {
            if (property.Name.Equals("people",StringComparison.OrdinalIgnoreCase)) throw PersonCreateChanged();
            if (!property.Name.Equals("PersonId",StringComparison.OrdinalIgnoreCase) &&
                !property.Name.Equals("person_id",StringComparison.OrdinalIgnoreCase)) continue;
            if (person.HasValue || property.Value.ValueKind!=JsonValueKind.Number ||
                !property.Value.TryGetInt64(out var id) || id<=0) throw PersonCreateChanged();
            person=id;
        }
        return person is long selected ? [selected] : throw PersonCreateChanged();
    }

    internal static PersonHistoryProof LockPersonCreateHistory(SqlConnection conn, SqlTransaction tx)
    {
        using var cmd = Command(conn, tx, $"""
            SELECT TOP({MaxPersonCreateHistory+1}) id,object_id,kind,
                CASE WHEN DATALENGTH([data])<=2000000 THEN [data] END
            FROM dbo.access_lists WITH(HOLDLOCK) ORDER BY id;
            """);
        using var r = cmd.ExecuteReader();
        var budget = new SqlFeedProjectionBudget();
        var ids = new HashSet<long>();
        var count=0; long previous=0;
        var digest=SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            while (r.Read())
            {
                var id=SqlInteger.ReadInt64(r,0);
                var owner=SqlInteger.ReadInt64(r,1);
                if (++count>MaxPersonCreateHistory || id<=previous || owner<=0 || r.IsDBNull(2) || r.IsDBNull(3))
                    throw PersonCreateChanged();
                previous=id;
                budget.Charge(r,2); budget.Charge(r,3);
                var kind=r.GetString(2); var payload=r.GetString(3);
                foreach(var person in PersonHistoryReferences(kind,payload)) ids.Add(person);
                writer.Write(id); writer.Write(owner);
                SqlWriteBinaryCodec.Text(writer,kind); SqlWriteBinaryCodec.Text(writer,payload);
            }
            if(r.NextResult()) throw PersonCreateChanged();
        });
        return new(digest,ids);
    }

    internal static SqlWriteDependencyException PersonCreateChanged() =>
        new("Состав справочника или история допусков не подтверждены. Сотрудник не добавлен.");
}
