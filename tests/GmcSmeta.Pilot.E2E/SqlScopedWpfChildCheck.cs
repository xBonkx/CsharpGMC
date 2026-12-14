using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.SqlClient;

/// <summary>Optional Windows-only child of the owned protocol runner. The
/// child opens only the admitted synthetic fixture; no legacy application.</summary>
internal static class SqlScopedWpfChildCheck
{
    internal static void Run(string executable, string cs, Guid nonce, int contract, long first, long second, bool schema32 = false,
        long[]? procurementRows = null, long? supplierId = null, int? ksContract = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("WPF check requires Windows.");
        var exe = Path.GetFullPath(executable);
        if (!string.Equals(Path.GetFileName(exe), "GmcSmeta.App.Checks.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(exe))
            throw new InvalidOperationException("Explicit built App.Checks executable required.");
        var target = new SqlConnectionStringBuilder(cs);
        if (!target.IntegratedSecurity ||
            target.InitialCatalog != "GmcSmetaPilot_SqlConcur_" + nonce.ToString("N")[..12] ||
            !System.Text.RegularExpressions.Regex.IsMatch(target.DataSource,
                @"\A\(localdb\)\\GmcSqlConcur_[0-9a-f]{8}\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidOperationException("Owned protocol child fixture required.");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("--s1-note-owner-check");
        start.Environment["GMC_S1_WPF_OWNED"] = "1";
        start.Environment["GMC_S1_WPF_SCHEMA"] = schema32 ? "32" : "28";
        start.Environment["GMC_S1_WPF_CS"] = cs;
        start.Environment["GMC_S1_WPF_NONCE"] = nonce.ToString("N");
        start.Environment["GMC_S1_WPF_DOCUMENT"] = contract.ToString(CultureInfo.InvariantCulture);
        start.Environment["GMC_S1_WPF_ROWS"] = first.ToString(CultureInfo.InvariantCulture) + "," + second.ToString(CultureInfo.InvariantCulture);
        if (schema32)
        {
            if (procurementRows is not { Length: 2 } || procurementRows.Any(id => id <= 0) ||
                procurementRows.Distinct().Count() != 2 || supplierId is not > 0)
                throw new InvalidOperationException("Explicit owned procurement and supplier fixture identities required.");
            start.Environment["GMC_S1_WPF_PROC_ROWS"] = string.Join(",",procurementRows.Select(id=>id.ToString(CultureInfo.InvariantCulture)));
            start.Environment["GMC_S1_WPF_SUPPLIER"] = supplierId.Value.ToString(CultureInfo.InvariantCulture);
            if(ksContract is not > 0) throw new InvalidOperationException("Explicit owned KS fixture required.");
            start.Environment["GMC_S1_WPF_KS_DOCUMENT"] = ksContract.Value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            start.Environment.Remove("GMC_S1_WPF_PROC_ROWS");
            start.Environment.Remove("GMC_S1_WPF_SUPPLIER");
            start.Environment.Remove("GMC_S1_WPF_KS_DOCUMENT");
        }
        start.Environment["GMC_SMETA_NO_UPDATE"] = "1";
        using var child = Process.Start(start) ?? throw new InvalidOperationException("WPF child did not start.");
        if (!child.WaitForExit(180_000))
        {
            // Do not kill a possible SQL COMMIT. The fixture is retained by its
            // existing runner; failure requires manual inspection/drain.
            throw new TimeoutException("Owned WPF child did not finish; do not reuse or delete the fixture until it drains.");
        }
        if (child.ExitCode != 0) throw new InvalidOperationException("Owned WPF child check failed.");
    }
}
