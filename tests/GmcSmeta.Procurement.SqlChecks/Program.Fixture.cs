using Microsoft.Data.SqlClient;

internal static partial class Program
{
    private static void PrepareSchema(string connection, string nonce)
    {
        // Reuse the current shared Pilot surface; the previous CI-local subset had
        // no version marker and is no longer admitted by the real client.
        Execute(connection, PilotSchema.Ddl);
        using (var owned = new SqlConnection(connection))
        {
            owned.Open();
            using var provenance = new SqlCommand("INSERT dbo.__pilot_provenance(token,database_name,server_name) VALUES(@token,DB_NAME(),@@SERVERNAME)", owned);
            provenance.Parameters.AddWithValue("@token", nonce); provenance.ExecuteNonQuery();
        }
        string Rev() => Revision(connection);
        var objectId = GmcSmeta.Core.Db.SqlServerWorkspace.CreateObject(connection,
            new GmcSmeta.Core.Domain.ObjectProperties("Объект вентиляция"), Rev());
        var first = GmcSmeta.Core.Db.SqlServerWorkspace.CreateEmptyContract(connection, objectId,
            new("main", "", "", "Тестовый договор", null, null), Rev());
        var other = GmcSmeta.Core.Db.SqlServerWorkspace.CreateEmptyContract(connection, objectId,
            new("main", "", "", "Чужой тестовый договор", null, null), Rev());
        var firstSystem = GmcSmeta.Core.Db.SqlServerDatabase.AddSection(connection, first, "ОВ-1", false, null, Rev());
        var otherSystem = GmcSmeta.Core.Db.SqlServerDatabase.AddSection(connection, other, "Чужая система", false, null, Rev());
        if (objectId != 1 || first != 1 || other != 2 || firstSystem.SystemId != 1 || otherSystem.SystemId != 2)
            throw new InvalidOperationException("Fresh procurement fixture identities differ from the shared scenario.");
        Execute(connection, "INSERT dbo.positions(system_id,name,unit,qty,[order]) VALUES " +
            "(1,N'Воздуховод',N'м²',10,0),(1,N'Отвод',N'шт',5,1),(1,N'Тройник',N'шт',3,2),(2,N'Чужая позиция',N'шт',1,0)");
    }

}
