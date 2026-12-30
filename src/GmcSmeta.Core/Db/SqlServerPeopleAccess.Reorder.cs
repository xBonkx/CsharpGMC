using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    internal sealed record DirectoryOrderWrite(long Id,int Rank,int? Original);

    // Shared legacy/scoped physical UPDATE. The legacy caller supplies every
    // loaded rank; the scoped caller supplies only changed ranks with a CAS
    // original. One statement and exact count, in its existing transaction.
    internal static void ApplyDirectoryOrderCore(SqlConnection conn,SqlTransaction tx,bool person,
        IReadOnlyList<DirectoryOrderWrite> writes)
    {
        if(writes.Count==0)return;
        if(writes.Any(row=>row.Id<=0||row.Rank<=0)||writes.Select(row=>row.Id).Distinct().Count()!=writes.Count||
            writes.Select(row=>row.Rank).Distinct().Count()!=writes.Count)
            throw new ArgumentException("Exact distinct physical directory ranks required.");
        var table=person?"people":"cars";
        var json=JsonSerializer.Serialize(writes.Select(row=>new {id=row.Id,rank=row.Rank,original=row.Original}));
        using var cmd=Command(conn,tx,$"""
            UPDATE actual SET sort_order=wanted.[rank]
            FROM dbo.{table} actual JOIN OPENJSON(@expected)
                WITH(id bigint 'strict $.id',[rank] int 'strict $.rank',[original] int '$.original') wanted
              ON actual.id=wanted.id
            WHERE wanted.[original] IS NULL OR actual.sort_order=wanted.[original];
            """);
        cmd.Parameters.Add("@expected",SqlDbType.NVarChar,-1).Value=json;
        if(SqlDmlCount.Execute(cmd)!=writes.Count)throw DirectoryReorderChanged();
    }

    internal static bool ReviewedDirectoryReorderShape(SqlConnection conn,SqlTransaction tx,bool person) =>
        person?ReviewedPersonReorderShape(conn,tx):ReviewedCarReorderShape(conn,tx);

    internal sealed record DirectoryReorderFrame(SqlDirectoryReorderCommand.Row[] Rows,IReadOnlyDictionary<long,DateTime> CreatedAt);

    // Full native image of the one affected directory, bounded and held. SQL
    // orders ties just as ReadDirectory; the very same domain sort rules
    // order both projected snapshots and this transaction-local proof.
    internal static DirectoryReorderFrame LockDirectoryReorderFrame(SqlConnection conn,SqlTransaction tx,bool person)
    {
        var fields=person ? "id,CASE WHEN DATALENGTH(fio)<=510 THEN fio END,CASE WHEN DATALENGTH(post)<=256 THEN post END,"+
            "CASE WHEN DATALENGTH(birth)<=64 THEN birth END,CASE WHEN DATALENGTH(note)<=32000 THEN note END,"+
            "CASE WHEN DATALENGTH(fio_gen)<=510 THEN fio_gen END,CASE WHEN DATALENGTH(post_gen)<=256 THEN post_gen END,active,sort_order" :
            "id,CASE WHEN DATALENGTH(model)<=256 THEN model END,CASE WHEN DATALENGTH(plate)<=64 THEN plate END,"+
            "CASE WHEN DATALENGTH(note)<=32000 THEN note END,active,sort_order";
        var table=person?"people":"cars";
        var people=new List<PeoplePerson>();var cars=new List<PeopleCar>();
        var created=new Dictionary<long,DateTime>();var budget=new SqlFeedProjectionBudget();
        using var cmd=Command(conn,tx,$"""
            SELECT TOP({SqlDirectoryReorderCommand.MaxRows+1}) {fields},created_at
            FROM dbo.{table} WITH(UPDLOCK,HOLDLOCK) ORDER BY sort_order,id;
            """);
        using var reader=cmd.ExecuteReader();
        var textCount=person?6:3;var timeIndex=person?9:6;
        while(reader.Read())
        {
            if(created.Count==SqlDirectoryReorderCommand.MaxRows || Enumerable.Range(0,timeIndex+1).Any(reader.IsDBNull))
                throw DirectoryReorderChanged();
            for(var i=1;i<=textCount;i++)budget.Charge(reader,i);
            var id=SqlInteger.ReadInt64(reader,0);
            if(id<=0||!created.TryAdd(id,reader.GetDateTime(timeIndex)))throw DirectoryReorderChanged();
            if(person)people.Add(ReadPerson(reader));else cars.Add(ReadCar(reader));
        }
        if(reader.NextResult())throw DirectoryReorderChanged();
        var rows=person?PeopleRules.SortPeople(people).Select(SqlDirectoryReorderCommand.Project).ToArray():
            PeopleRules.SortCars(cars).Select(SqlDirectoryReorderCommand.Project).ToArray();
        return new(rows,created);
    }

    internal static SqlWriteDependencyException DirectoryReorderChanged()=>
        new("\u041f\u043e\u0440\u044f\u0434\u043e\u043a \u0438\u043b\u0438 \u0441\u043e\u0441\u0442\u0430\u0432 \u0441\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a\u0430 \u0438\u0437\u043c\u0435\u043d\u0438\u043b\u0441\u044f. \u041e\u0431\u043d\u043e\u0432\u0438\u0442\u0435 \u0441\u043f\u0438\u0441\u043e\u043a.");
}
