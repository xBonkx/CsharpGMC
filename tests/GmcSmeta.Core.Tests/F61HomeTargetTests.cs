using GmcSmeta.F61Diagnostics;

namespace GmcSmeta.Core.Tests;

public sealed class F61HomeTargetTests
{
    [Fact]
    public void Home1433PinsDefaultInstanceAndCertificateName()
    {
        var target = F61NetworkTarget.ForHome("HOME-PC", 1433);
        Assert.Equal("tcp:HOME-PC,1433", target.Endpoint);
        Assert.True(target.MatchesServer("HOME-PC", "HOME-PC", "TCP"));
        Assert.False(target.MatchesServer(@"HOME-PC\GMCF61", "HOME-PC", "TCP"));
        Assert.Throws<ArgumentException>(() => F61NetworkTarget.ForHome("HOME-PC", 1444));
        var b = target.Master();
        var nonce = new string('a',32);
        b.InitialCatalog = "GmcSmetaPilot_F61Net_" + nonce[..12];
        b.IntegratedSecurity = false; b.UserID = "gmc_f61_runner"; b.Password = "synthetic-test";
        Assert.True(target.MatchesFixture(b, nonce));
        b.UserID = "sa";
        Assert.False(target.MatchesFixture(b, nonce));
        b.UserID = "gmc_f61_runner"; b.HostNameInCertificate = "OTHER";
        Assert.False(target.MatchesFixture(b, nonce));
    }

    [Theory]
    [InlineData("DIMA")]
    [InlineData("serv")]
    [InlineData("localhost")]
    [InlineData("192.168.1.46")]
    [InlineData("tcp:HOME,14333")]
    [InlineData("HOME;TrustServerCertificate=true")]
    [InlineData("HOME\\SQLEXPRESS")]
    [InlineData("")]
    [InlineData("-HOME")]
    public void HomeRejectsOfficeAndConnectionSyntax(string host) =>
        Assert.Throws<ArgumentException>(() => F61NetworkTarget.ForHome(host));

    [Fact]
    public void HomeChecksPhysicalSqlInstanceAndTcp()
    {
        var target = F61NetworkTarget.ForHome(" home-pc ");
        Assert.Equal("tcp:HOME-PC,14333", target.Endpoint);
        Assert.True(target.MatchesServer(@"HOME-PC\GMCF61", "HOME-PC", "TCP"));
        Assert.False(target.MatchesServer(@"DIMA\SQLEXPRESS", "DIMA", "TCP"));
        Assert.False(target.MatchesServer(@"HOME-PC\GMCF61", "DIMA", "TCP"));
        Assert.False(target.MatchesServer(@"HOME-PC\SQLEXPRESS", "HOME-PC", "TCP"));
        Assert.False(target.MatchesServer(@"HOME-PC\GMCF61", "HOME-PC", "Shared memory"));
        Assert.Equal("tcp:DIMA,1433", F61NetworkTarget.Office.Endpoint);
    }

    [Fact]
    public void ClientRejectsAnyCatalogExceptItsExactNonceAndRetainsTls()
    {
        var target = F61NetworkTarget.ForHome("HOME-PC");
        var nonce = Guid.NewGuid().ToString("N");
        var b = target.Master();
        Assert.Equal("master", b.InitialCatalog);
        b.InitialCatalog = "GmcSmetaPilot_F61Net_" + nonce[..12];
        Assert.True(target.MatchesFixture(b, nonce));
        b.InitialCatalog = "GmcSmetaPilot_Cutover_20261125";
        Assert.False(target.MatchesFixture(b, nonce));
        b.InitialCatalog = "GmcSmetaPilot_F61Net_" + nonce[..12];
        b.TrustServerCertificate = true;
        Assert.False(target.MatchesFixture(b, nonce));
        b.TrustServerCertificate = false;
        b.DataSource = "tcp:DIMA,1433";
        Assert.False(target.MatchesFixture(b, nonce));
    }
}
