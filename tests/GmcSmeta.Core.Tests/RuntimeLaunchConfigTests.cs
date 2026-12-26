using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class RuntimeLaunchConfigTests
{
    private const string Approved = "Server=localhost;Database=GmcSmetaPilot_Export;Integrated Security=true;Encrypt=true;TrustServerCertificate=false";
    private const string Deployment = "a123456789ab4def8123456789abcdef";
    private static readonly Guid Epoch = Guid.Parse("b1234567-89ab-4def-8123-456789abcdef");

    [Fact]
    public void ExportConnectionUsesVerifiedDestinationWithoutCredentialsOrAdminOptions()
    {
        var connection = new SqlConnectionStringBuilder(RuntimeLaunchConfig.Connection(Approved + ";Application Name=Admin only;Pooling=false;Persist Security Info=true"));
        Assert.Equal("localhost", connection.DataSource);
        Assert.Equal("GmcSmetaPilot_Export", connection.InitialCatalog);
        Assert.True(connection.IntegratedSecurity);
        Assert.False(connection.TrustServerCertificate);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, connection.Encrypt);
        Assert.False(connection.PersistSecurityInfo);
        Assert.Empty(connection.Password);
        Assert.Empty(connection.UserID);
        Assert.DoesNotContain("Admin only", connection.ConnectionString);
    }

    [Theory]
    [InlineData(";TrustServerCertificate=true")]
    [InlineData(";Encrypt=false")]
    [InlineData(";Integrated Security=false;User ID=someone;Password=secret")]
    [InlineData(";User ID=someone;Password=secret")]
    public void UnsafeConnectionRefusesBeforeAnySqlConnection(string append) =>
        Assert.Throws<InvalidOperationException>(() => RuntimeLaunchConfig.Connection(Approved + append));

    [Theory]
    [InlineData("runtime-launch.json")]
    [InlineData("\\\\server\\share\\runtime-launch.json")]
    [InlineData("C:\\folder\\runtime-launch.json:stream")]
    public void UnsafeOutputPathRefusesBeforeSql(string path) =>
        Assert.Throws<InvalidOperationException>(() => RuntimeLaunchConfig.ValidateNewPath(path));

    [Fact]
    public void AtomicNewFilePinsBindingAndNeverOverwrites()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Provisioning is Windows-only; on other systems the same API must refuse a Windows path.
            Assert.Throws<InvalidOperationException>(() => RuntimeLaunchConfig.ValidateNewPath("C:\\runtime-launch.json"));
            return;
        }
        var root = Path.Combine(Path.GetTempPath(), "gmc-launch-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "runtime-launch.json");
        try
        {
            Assert.Equal(path, RuntimeLaunchConfig.ValidateNewPath(path));
            Assert.Throws<InvalidOperationException>(() => RuntimeLaunchConfig.WriteNew(path, Approved, Deployment, Guid.Empty, 1));
            Assert.False(File.Exists(path));
            RuntimeLaunchConfig.WriteNew(path, Approved, Deployment, Epoch, 1);
            var original = File.ReadAllText(path);
            using var json = JsonDocument.Parse(original);
            Assert.Equal(Deployment, json.RootElement.GetProperty("Deployment").GetString());
            Assert.Equal(Epoch.ToString("N"), json.RootElement.GetProperty("Epoch").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("ContractVersion").GetInt32());
            Assert.Equal(RuntimeLaunchConfig.Connection(Approved), json.RootElement.GetProperty("ConnectionString").GetString());
            Assert.Throws<InvalidOperationException>(() => RuntimeLaunchConfig.WriteNew(path, Approved, Deployment, Guid.NewGuid(), 2));
            Assert.Equal(original, File.ReadAllText(path));
            Assert.Single(Directory.EnumerateFiles(root));
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(root);
        }
    }
}
