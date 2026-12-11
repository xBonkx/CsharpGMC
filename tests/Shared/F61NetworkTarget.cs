using Microsoft.Data.SqlClient;

namespace GmcSmeta.F61Diagnostics;

// Diagnostic-only targets. No application settings or caller-supplied catalogs.
internal sealed record F61NetworkTarget(string Host, string Instance, int Port, bool Home)
{
    internal static F61NetworkTarget Office { get; } = new("DIMA", "SQLEXPRESS", 1433, false);

    internal static F61NetworkTarget ForHome(string host)
    {
        host = host.Trim().ToUpperInvariant();
        if (host.Length is < 1 or > 15 ||
            !host.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            !char.IsAsciiLetterOrDigit(host[0]) || !char.IsAsciiLetterOrDigit(host[^1]) ||
            !host.Any(char.IsAsciiLetter) || host is "DIMA" or "SERV" or "LOCALHOST")
            throw new ArgumentException("Home F61 requires a non-office Windows computer name.");
        return new(host, "GMCF61", 14333, true);
    }

    internal string Endpoint => $"tcp:{Host},{Port}";
    internal string Identity => Host + "\\" + Instance;
    internal string Profile => Home ? "HOME_DEDICATED_SQL" : "OFFICE_SHARED_SQL";

    internal bool MatchesServer(string identity, string physicalHost, string transport) =>
        string.Equals(identity, Identity, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(physicalHost, Host, StringComparison.OrdinalIgnoreCase) &&
        transport == "TCP";

    internal SqlConnectionStringBuilder Master() => new()
    {
        DataSource = Endpoint, InitialCatalog = "master", IntegratedSecurity = true,
        Encrypt = true, TrustServerCertificate = false, ConnectTimeout = 5, Pooling = false,
        ApplicationName = "GMC F61 network observer"
    };

    internal bool MatchesFixture(SqlConnectionStringBuilder b, string nonce) =>
        nonce.Length == 32 && nonce.All(Uri.IsHexDigit) &&
        b.InitialCatalog == "GmcSmetaPilot_F61Net_" + nonce[..12] &&
        string.Equals(b.DataSource, Endpoint, StringComparison.OrdinalIgnoreCase) &&
        b.IntegratedSecurity && b.Encrypt.ToString() == "True" && !b.TrustServerCertificate &&
        string.IsNullOrEmpty(b.UserID) && string.IsNullOrEmpty(b.Password) &&
        string.IsNullOrEmpty(b.AttachDBFilename) && string.IsNullOrEmpty(b.FailoverPartner);
}
