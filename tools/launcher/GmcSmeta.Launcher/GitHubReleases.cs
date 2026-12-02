using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using GmcSmeta.Core;

namespace GmcSmeta.Launcher;

/// <summary>Токен доступа к закрытому репозиторию: переменная среды, файл или git credential manager.</summary>
internal static class GitHubAuth
{
    public static string? Resolve(out string source)
    {
        source = "";
        StartupTrace.Mark("launcher_auth_noninteractive");
        foreach (var name in new[] { "GMC_SMETA_TOKEN", "GITHUB_TOKEN", "GH_TOKEN" })
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                source = "переменная " + name;
                return value.Trim();
            }
        }

        try
        {
            var file = AppPaths.TokenFile;
            if (File.Exists(file))
            {
                var value = File.ReadAllText(file).Trim();
                if (value.Length > 0)
                {
                    source = "файл " + file;
                    return value;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        string? fromGit;
        using (StartupTrace.MeasureElapsed("launcher_auth_gcm"))
            fromGit = FromGitCredentialManager();
        if (fromGit is not null)
        {
            source = "git credential manager";
            return fromGit;
        }
        return null;
    }

    private static string? FromGitCredentialManager()
    {
        try
        {
            var start = new ProcessStartInfo("git", "credential fill")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            // Не показывать окно входа GitHub: если пароля нет в хранилище — просто пропустить.
            start.Environment["GCM_INTERACTIVE"] = "never";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var process = Process.Start(start);
            if (process is null) return null;
            process.StandardInput.Write("protocol=https\nhost=github.com\n\n");
            process.StandardInput.Close();
            // Drain both pipes concurrently: ReadToEnd before WaitForExit defeated the timeout.
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                StartupTrace.Mark("launcher_auth_gcm_timeout");
                try { process.Kill(true); } catch { }
                return null;
            }
            if (!Task.WaitAll(new Task[] { outputTask, errorTask }, 1000))
            {
                StartupTrace.Mark("launcher_auth_gcm_pipe_timeout");
                return null;
            }
            var output = outputTask.GetAwaiter().GetResult();
            var error = errorTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0 || error.Length > 0) return null;
            foreach (var line in output.Split('\n'))
            {
                var trimmed = line.TrimEnd('\r');
                if (trimmed.StartsWith("password=", StringComparison.Ordinal))
                {
                    var value = trimmed["password=".Length..].Trim();
                    return value.Length > 0 ? value : null;
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or AggregateException)
        {
            return null;
        }
    }
}

/// <summary>Чтение GitHub Releases через REST API и скачивание вложений.</summary>
internal sealed class GitHubReleases : IDisposable
{
    public const string DefaultRepository = "xBonkx/CsharpGMC";
    public const string ChecksumAsset = "SHA256SUMS.txt";

    private readonly string _repository;
    private readonly string? _token;
    private readonly ConsoleUi _ui;
    private readonly HttpClient _http;

    public GitHubReleases(string repository, string? token, ConsoleUi ui)
    {
        _repository = repository;
        _token = token;
        _ui = ui;
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GMC-Smeta-Launcher", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    public bool HasToken => !string.IsNullOrWhiteSpace(_token);

    public ReleaseInfo? TryGetLatest(string? etag, out string? responseEtag, out bool notModified, out string? error)
        => GitHubReleaseMetadata.TryGetLatest(_http, _repository, CreateRequest,
            TimeSpan.FromSeconds(30), etag, out responseEtag, out notModified, out error, _ui.Cancellation);

    public string? TryGetChecksums(ReleaseInfo release)
    {
        var asset = release.Assets.FirstOrDefault(a =>
            string.Equals(a.Name, ChecksumAsset, StringComparison.OrdinalIgnoreCase));
        if (asset is null) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_ui.Cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var request = CreateRequest(HttpMethod.Get, asset.ApiUrl, "application/octet-stream");
            using var response = _http.Send(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var reader = new StreamReader(response.Content.ReadAsStream(timeout.Token), Encoding.UTF8);
            return reader.ReadToEndAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            _ui.Warn("Не удалось получить контрольные суммы: " + ex.Message);
            return null;
        }
    }

    public static string? FindChecksum(string? sums, string assetName)
    {
        if (string.IsNullOrWhiteSpace(sums)) return null;
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var space = line.IndexOf(' ');
            if (space <= 0) continue;
            var hash = line[..space].Trim();
            var name = line[(space + 1)..].Trim().TrimStart('*');
            if (string.Equals(name, assetName, StringComparison.OrdinalIgnoreCase) && hash.Length == 64 && hash.All(Uri.IsHexDigit))
                return hash;
        }
        return null;
    }

    /// <summary>Скачивает вложение и, если известна, сверяет SHA-256. Возвращает фактический хеш.</summary>
    public string Download(ReleaseAsset asset, string destination, string? expectedSha256, bool resume = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // Only a package with a published size and trusted hash can be resumed.
        resume = resume && asset.Size > 0 && PackageIntegrity.IsHash(expectedSha256);
        _ui.Cancellation.ThrowIfCancellationRequested();
        if (resume && File.Exists(destination) &&
            (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Кэш загрузки не может быть перенаправленным файлом.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_ui.Cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(60));
        using var target = new FileStream(destination, resume ? FileMode.OpenOrCreate : FileMode.CreateNew,
            resume ? FileAccess.ReadWrite : FileAccess.Write, FileShare.None);
        long offset = resume ? target.Length : 0;
        if (offset >= asset.Size && offset > 0)
        {
            if (offset == asset.Size)
            {
                target.Position = 0;
                var cachedHash = Convert.ToHexString(SHA256.HashData(target));
                if (string.Equals(cachedHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    Report(offset, offset);
                    return cachedHash;
                }
            }
            target.SetLength(0);
            target.Position = 0;
            offset = 0;
        }

        HttpResponseMessage SendAsset(long from)
        {
            using var request = CreateRequest(HttpMethod.Get, asset.ApiUrl, "application/octet-stream");
            if (from > 0) request.Headers.Range = new RangeHeaderValue(from, null);
            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            headerTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var headers = StartupTrace.MeasureElapsed("launcher_asset_http_headers");
            return _http.Send(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token);
        }

        HttpResponseMessage OpenAsset()
        {
            var result = SendAsset(offset);
            if (offset == 0) return result;
            var range = result.Content.Headers.ContentRange;
            bool validRange = result.StatusCode == HttpStatusCode.PartialContent &&
                range is not null && range.Unit == "bytes" && range.From == offset &&
                range.To == asset.Size - 1 && range.Length == asset.Size &&
                (result.Content.Headers.ContentLength is null ||
                 result.Content.Headers.ContentLength == asset.Size - offset);
            if (validRange) return result;
            if (result.StatusCode != HttpStatusCode.OK &&
                result.StatusCode != HttpStatusCode.PartialContent &&
                result.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
                return result; // Keep the prefix on transient HTTP failures.
            // A server/proxy that ignores Range can still serve the entire file.
            target.SetLength(0);
            target.Position = 0;
            offset = 0;
            if (result.StatusCode == HttpStatusCode.OK) return result;
            result.Dispose();
            return SendAsset(0);
        }

        using var response = OpenAsset();
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException(
                "вложение не найдено или нет доступа. Для закрытого репозитория нужен токен GitHub.");
        response.EnsureSuccessStatusCode();
        if (offset == 0 && response.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException("GitHub вернул неполное вложение вместо полного файла.");
        var total = offset > 0 ? asset.Size : response.Content.Headers.ContentLength ?? asset.Size;
        if (asset.Size > 0 && total != asset.Size)
            throw new InvalidOperationException("Размер вложения не совпадает с опубликованным.");
        using var source = response.Content.ReadAsStream(timeout.Token);
        var lastReport = 0L;
        var started = Stopwatch.StartNew();
        string actual;
        try
        {
            target.Position = offset;
            using var transfer = StartupTrace.MeasureElapsed("launcher_asset_transfer_with_hash");
            actual = ReleaseDownloadTransfer.CopyVerified(source, target, total, expectedSha256,
                timeout.Token, TimeSpan.FromSeconds(15), done =>
                {
                    if (started.ElapsedMilliseconds - lastReport > 250 || done == total || done == offset)
                    {
                        lastReport = started.ElapsedMilliseconds;
                        Report(done, total);
                    }
                }, resumeOffset: offset);
            transfer?.Dispose();
            using (StartupTrace.MeasureElapsed("launcher_asset_flush"))
                target.Flush(flushToDisk: true);
        }
        catch (OperationCanceledException ex)
        {
            StartupTrace.Mark("launcher_asset_transfer_timeout");
            throw new IOException("Скачивание остановлено. Повторите запуск.", ex);
        }
        catch (InvalidOperationException) when (resume && target.Length >= asset.Size)
        {
            // A full file that failed validation must never be reused.
            target.SetLength(0);
            throw;
        }
        Console.WriteLine();

        if (string.IsNullOrWhiteSpace(expectedSha256))
            _ui.Warn("Контрольная сумма для «" + asset.Name + "» не найдена — SHA-256 не сверена с опубликованным значением.");
        return actual;
    }

    private void Report(long done, long total)
    {
        var text = total > 0
            ? $"{done / 1048576.0:0.0} / {total / 1048576.0:0.0} МБ ({done * 100 / total}%)"
            : $"{done / 1048576.0:0.0} МБ";
        _ui.DownloadProgress(text, total > 0 ? Math.Min(100, done * 100.0 / total) : null);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url, string accept)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            throw new HttpRequestException("Недопустимый адрес GitHub API.");
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        if (!string.IsNullOrWhiteSpace(_token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }

    public void Dispose() => _http.Dispose();

}
