using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Names from the shared supplier directory; no financial rows are read.</summary>
public static class SqlServerSuppliers
{
    public static IReadOnlyList<string> ReadNames(string connectionString)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        using var command = new SqlCommand("SELECT DISTINCT name FROM dbo.suppliers WHERE LTRIM(RTRIM(name))<>N'' ORDER BY name", conn);
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add(reader.GetString(0).Trim());
        return names;
    }
}
