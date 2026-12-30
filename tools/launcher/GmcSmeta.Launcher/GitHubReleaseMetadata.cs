using System.Net;
using System.Text.Json;

namespace GmcSmeta.Launcher;

internal sealed record ReleaseAsset(string Name, string ApiUrl, string BrowserUrl, long Size);

internal sealed record ReleaseInfo(string Tag, string Version, IReadOnlyList<ReleaseAsset> Assets);

// Real release metadata path, independent of WPF and installed files.
internal static class GitHubReleaseMetadata
{
    internal static ReleaseInfo? TryGetLatest(HttpClient http, string repository,
        Func<HttpMethod, string, string, HttpRequestMessage> createRequest, TimeSpan timeout,
        string? etag, out string? responseEtag, out bool notModified, out string? error,
        CancellationToken cancellation = default)
    {
        error = null;
        responseEtag = null;
        notModified = false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(timeout);
            deadline.Token.ThrowIfCancellationRequested();
            using var document = GetJson(http, createRequest, $"https://api.github.com/repos/{repository}/releases/latest",
                etag, out var candidateEtag, out var candidateNotModified, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (candidateNotModified)
            {
                responseEtag = candidateEtag;
                notModified = true;
                return null;
            }
            if (document is null) throw new InvalidOperationException("GitHub не вернул сведения о выпуске.");
            var root = document.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() ?? "" : "";
            if (tag.Length == 0)
            {
                error = "в ответе GitHub нет tag_name";
                return null;
            }

            if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean())
            {
                error = "последний релиз — черновик";
                return null;
            }

            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                    var api = item.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
                    var browser = item.TryGetProperty("browser_download_url", out var browserElement)
                        ? browserElement.GetString() : null;
                    var size = item.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var parsed)
                        ? parsed : 0L;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(api))
                        assets.Add(new ReleaseAsset(name, api, browser ?? api, size));
                }
            }

            var release = new ReleaseInfo(tag, AppVersion.Normalize(tag), assets);
            deadline.Token.ThrowIfCancellationRequested();
            responseEtag = candidateEtag;
            return release;
        }
        catch (HttpRequestException ex)
        {
            error = Describe(ex);
            return null;
        }
        catch (OperationCanceledException)
        {
            error = cancellation.IsCancellationRequested
                ? "проверка обновлений отменена"
                : "истекло время ожидания ответа GitHub";
            return null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException)
        {
            // A malformed payload or interrupted stream is an update-check failure,
            // not a reason to crash the installed application's startup path.
            error = "неожиданный или неполный ответ GitHub: " + ex.GetType().Name;
            return null;
        }
    }

    private static JsonDocument? GetJson(HttpClient http,
        Func<HttpMethod, string, string, HttpRequestMessage> createRequest,
        string url, string? etag,
        out string? responseEtag, out bool notModified, CancellationToken cancellation)
    {
        responseEtag = null;
        notModified = false;
        using var request = createRequest(HttpMethod.Get, url, "application/vnd.github+json");
        var conditional = ReleaseCheckCache.ParseETag(etag);
        if (conditional is not null) request.Headers.IfNoneMatch.Add(conditional);
        using var response = http.Send(request, HttpCompletionOption.ResponseContentRead, cancellation);
        // A transport may complete concurrently with cancellation; a late 304 is not success.
        cancellation.ThrowIfCancellationRequested();
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            if (conditional is null) throw new HttpRequestException("GitHub вернул 304 без условного запроса.");
            notModified = true;
            responseEtag = response.Headers.ETag?.ToString() ?? conditional.ToString();
            return null;
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new HttpRequestException("GitHub отклонил токен (401). Проверьте срок действия токена.");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new HttpRequestException("GitHub ограничил доступ (403): исчерпан лимит запросов или у токена нет прав на репозиторий.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new HttpRequestException(
                "репозиторий или релиз не найден (404). Репозиторий закрытый — нужен токен GitHub с доступом к нему.");
        response.EnsureSuccessStatusCode();
        responseEtag = response.Headers.ETag?.ToString();
        using var stream = response.Content.ReadAsStream(cancellation);
        return JsonDocument.Parse(stream);
    }

    private static string Describe(HttpRequestException ex)
    {
        if (ex.StatusCode is not null) return ex.Message;
        return ex.Message + " Проверьте подключение к интернету и доступ к github.com.";
    }
}
