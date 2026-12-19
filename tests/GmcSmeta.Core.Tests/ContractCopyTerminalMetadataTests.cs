using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

public sealed class ContractCopyTerminalMetadataTests
{
    private static readonly string[] Fields = ["num", "basis", "name", "unit", "note", "area_manual", "cost_note", "cost_color"];

    [Theory]
    [InlineData("", "", false)]
    [InlineData("num", "s", true)]
    [InlineData("basis", "d", true)]
    [InlineData("name", "sd", true)]
    [InlineData("unit", "d", true)]
    [InlineData("note", "d", true)]
    [InlineData("area_manual", "sd", true)]
    [InlineData("cost_note", "d", true)]
    [InlineData("cost_color", "s", true)]
    public void TerminalProofRejectsNativeDriftOnEitherRow(string field, string side, bool refused)
    {
        var proof = TerminalSql();
        var comparison = Regex.Match(proof,
            @"(?s)SELECT DATALENGTH\(k\.num_native\).*?CONVERT\(varbinary\(max\),d\.cost_color\)");
        Assert.True(comparison.Success, "Terminal metadata must be compared to immutable pre-trigger output on both rows.");
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"WITH k({string.Join(',', Fields.Select(f => f + "_native"))}) AS (SELECT {Parameters("k", Fields.Length)})," +
            $"s({string.Join(',', Fields)}) AS (SELECT {Parameters("s", Fields.Length)})," +
            $"d({string.Join(',', Fields)}) AS (SELECT {Parameters("d", Fields.Length)}) " +
            $"SELECT EXISTS({BlobProjection(comparison.Value)}) FROM k CROSS JOIN s CROSS JOIN d;";
        for (var index = 0; index < Fields.Length; index++)
        {
            var name = Fields[index];
            object original = name switch
            {
                "note" => DBNull.Value,
                "area_manual" => BitConverter.GetBytes(0d),
                _ => Bytes("X")
            };
            object drift = name switch
            {
                "note" => Array.Empty<byte>(),
                "area_manual" => BitConverter.GetBytes(double.BitIncrement(0d)),
                "unit" => Bytes("X\0"),
                _ => Bytes("X ")
            };
            cmd.Parameters.AddWithValue($"@k{index}", original);
            cmd.Parameters.AddWithValue($"@s{index}", field == name && side.Contains('s') ? drift : original);
            cmd.Parameters.AddWithValue($"@d{index}", field == name && side.Contains('d') ? drift : original);
        }
        Assert.Equal(refused ? 1L : 0L, (long)cmd.ExecuteScalar()!);
    }

    [Theory]
    [InlineData(false, null, null, null, false)]
    [InlineData(false, "", "", "", false)]
    [InlineData(false, null, null, "", true)]
    [InlineData(false, "", "", null, true)]
    [InlineData(false, "{}", "{}", "{}\0", true)]
    [InlineData(false, null, "{}", "{}", true)] // both drifted to the same value
    [InlineData(true, "{src:1}", "{src:1}", "{dst:9}", false)]
    [InlineData(true, "{src:1}", "{src:8}", "{dst:9}", true)]
    [InlineData(true, "{src:1}", "{src:1}", "{dst:8}", true)]
    [InlineData(true, "{src:1}", "{src:1}", "{dst:9}\0", true)]
    public void TerminalAreaMetadataPreservesOrdinaryBytesAndOnlyTheExactRemap(bool remapped,
        string? nativeSource, string? actualSource, string? actualTarget, bool refused)
    {
        var proof = TerminalSql();
        var target = Regex.Match(proof,
            @"(?s)SELECT DATALENGTH\(k\.dst_extra\),k\.dst_extra\s+EXCEPT SELECT DATALENGTH\(d\.extra_json\),CONVERT\(varbinary\(max\),d\.extra_json\)");
        var source = Regex.Match(proof,
            @"(?s)SELECT DATALENGTH\(CASE WHEN k\.dst_extra_remapped=1.*?CONVERT\(varbinary\(max\),s\.extra_json\)");
        Assert.True(target.Success && source.Success, "Area metadata must prove exact target AND exact native source, including unchanged values.");
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "WITH k(dst_extra_remapped,src_extra,dst_extra) AS (SELECT @remapped,@src,@dst)," +
            "s(extra_json) AS (SELECT @actualSrc),d(extra_json) AS (SELECT @actualDst) " +
            $"SELECT EXISTS({BlobProjection(target.Value)}) OR EXISTS({BlobProjection(source.Value)}) FROM k CROSS JOIN s CROSS JOIN d;";
        cmd.Parameters.AddWithValue("@remapped", remapped);
        cmd.Parameters.AddWithValue("@src", remapped ? BytesOrNull(nativeSource) : DBNull.Value);
        cmd.Parameters.AddWithValue("@dst", BytesOrNull(remapped ? "{dst:9}" : nativeSource));
        cmd.Parameters.AddWithValue("@actualSrc", BytesOrNull(actualSource));
        cmd.Parameters.AddWithValue("@actualDst", BytesOrNull(actualTarget));
        Assert.Equal(refused ? 1L : 0L, (long)cmd.ExecuteScalar()!);
    }

    private static string TerminalSql()
    {
        var path = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db", "SqlPositionCopy.cs");
        return File.ReadAllText(path).Split("internal static void VerifyContractMap(")[1]
            .Split("private static void CopyCore(")[0];
    }

    // Only the native byte conversion is pre-applied. The correlated SELECT /
    // EXCEPT expression (including the length and NULL semantics) is product SQL.
    private static string BlobProjection(string sql) =>
        Regex.Replace(sql.Replace("DATALENGTH(", "length("), @"CONVERT\(varbinary\(max\),([sd]\.\w+)\)", "$1");

    private static string Parameters(string alias, int count) =>
        string.Join(',', Enumerable.Range(0, count).Select(i => $"@{alias}{i}"));

    private static byte[] Bytes(string value) => Encoding.Unicode.GetBytes(value);
    private static object BytesOrNull(string? value) => value is null ? DBNull.Value : Bytes(value);
}
