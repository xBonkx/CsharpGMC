using Microsoft.Data.SqlClient;

namespace GmcSmeta.F61Diagnostics;

// Diagnostic-only targets. No application settings or caller-supplied catalogs.
internal sealed record F61NetworkTarget(string Host, string Instance, int Port, bool Home)
{
    internal static F61NetworkTarget Office { get; } = new("DIMA", "SQLEXPRESS", 1433, false);

    internal static F61NetworkTarget ForHome(string host, int port = 14333)
    {
        host = host.Trim().ToUpperInvariant();
        if (host.Length is < 1 or > 15 ||
            !host.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            !char.IsAsciiLetterOrDigit(host[0]) || !char.IsAsciiLetterOrDigit(host[^1]) ||
            !host.Any(char.IsAsciiLetter) || host is "DIMA" or "SERV" or "LOCALHOST")
            throw new ArgumentException("Home F61 requires a non-office Windows computer name.");
        if (port is not (1433 or 14333)) throw new ArgumentException("Unsupported home SQL port.");
        return new(host, port == 1433 ? "" : "GMCF61", port, true);
    }

    internal string Endpoint => $"tcp:{Host},{Port}";
    internal string Identity => Instance.Length == 0 ? Host : Host + "\\" + Instance;
    internal string Profile => Home ? "HOME_DEDICATED_SQL" : "OFFICE_SHARED_SQL";

    internal bool MatchesServer(string identity, string physicalHost, string transport) =>
        string.Equals(identity, Identity, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(physicalHost, Host, StringComparison.OrdinalIgnoreCase) &&
        transport == "TCP";

    internal SqlConnectionStringBuilder Master()
    {
        var b = new SqlConnectionStringBuilder {
            DataSource = Endpoint, InitialCatalog = "master", IntegratedSecurity = true,
            Encrypt = true, TrustServerCertificate = false, ConnectTimeout = 5, Pooling = false,
            ApplicationName = "GMC F61 network observer"
        };
        if (Home && Environment.GetEnvironmentVariable("GMC_F61_NET_PASSWORD") is { Length: > 0 } password) {
            b.IntegratedSecurity = false; b.UserID = "gmc_f61_runner"; b.Password = password;
        }
        return b;
    }

    internal bool MatchesFixture(SqlConnectionStringBuilder b, string nonce) =>
        nonce.Length == 32 && nonce.All(Uri.IsHexDigit) &&
        b.InitialCatalog == "GmcSmetaPilot_F61Net_" + nonce[..12] &&
        string.Equals(b.DataSource, Endpoint, StringComparison.OrdinalIgnoreCase) &&
        (b.IntegratedSecurity && string.IsNullOrEmpty(b.UserID) && string.IsNullOrEmpty(b.Password) ||
            Home && !b.IntegratedSecurity && b.UserID == "gmc_f61_runner" && b.Password.Length > 0) &&
        b.Encrypt.ToString() == "True" && !b.TrustServerCertificate &&
        string.IsNullOrEmpty(b.HostNameInCertificate) && string.IsNullOrEmpty(b.ServerCertificate) &&
        string.IsNullOrEmpty(b.AttachDBFilename) && string.IsNullOrEmpty(b.FailoverPartner);
}
