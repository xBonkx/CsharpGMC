namespace GmcSmeta.Core.Tests;

public sealed class SqlConnectionOwnershipSourceTests
{
    [Theory]
    [InlineData("public static SqlConnection Open(", "conn.Open();")]
    [InlineData("public static async Task<SqlConnection> OpenAsync(", "await conn.OpenAsync(token)")]
    public void TransportAndValidationShareDisposalBoundary(string marker, string open)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerDatabase.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var method = source[start..source.IndexOf("\n    }", start, StringComparison.Ordinal)];
        var create = method.IndexOf("var conn = new SqlConnection(", StringComparison.Ordinal);
        var guarded = method.IndexOf("try", create, StringComparison.Ordinal);
        var transport = method.IndexOf(open, guarded, StringComparison.Ordinal);
        var validation = method.IndexOf("VerifyDatabase", transport, StringComparison.Ordinal);
        var success = method.IndexOf("return conn;", validation, StringComparison.Ordinal);
        var failure = method.IndexOf("catch", success, StringComparison.Ordinal);
        var dispose = method.IndexOf("conn.Dispose();", failure, StringComparison.Ordinal);
        var rethrow = method.IndexOf("throw;", dispose, StringComparison.Ordinal);
        Assert.True(create >= 0 && guarded > create && transport > guarded && validation > transport &&
            success > validation && failure > success && dispose > failure && rethrow > dispose);
    }
}
