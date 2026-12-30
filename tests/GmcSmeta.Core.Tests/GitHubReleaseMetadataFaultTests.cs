using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class GitHubReleaseMetadataFaultTests
{
    private sealed class ControlledTransport(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token)
            => respond(request, token);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(respond(request, token));
    }

    private static ReleaseInfo? Read(HttpClient client, string? etag,
        out string? responseEtag, out bool unchanged, out string? error, TimeSpan? timeout = null,
        CancellationToken cancellation = default)
        => GitHubReleaseMetadata.TryGetLatest(client, "test/fixture",
            (method, url, accept) => new HttpRequestMessage(method, url),
            timeout ?? TimeSpan.FromSeconds(2), etag, out responseEtag, out unchanged, out error, cancellation);

    [Fact]
    public void FreshCacheStillDiscoversReleasePublishedImmediatelyAfterPreviousCheck()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var key = new ReleaseCheckKey("test/fixture", "1.27.0", "fx", "app.exe", "now", "1.27.0", "fx", false);
        try
        {
            ReleaseCheckCache.Save(path, key, "\"old-release\"", DateTimeOffset.UtcNow);
            var cached = ReleaseCheckCache.Load(path, key)!;
            var calls = 0;
            using var client = new HttpClient(new ControlledTransport((request, _) =>
            {
                calls++;
                Assert.Equal("\"old-release\"", Assert.Single(request.Headers.IfNoneMatch).ToString());
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"tag_name":"v1.28.0","draft":false,"assets":[]}"""),
                    Headers = { ETag = new EntityTagHeaderValue("\"new-release\"") }
                };
            }));
            var next = Read(client, cached.ETag, out var responseEtag, out var unchanged, out var error);
            Assert.Equal("\"new-release\"", responseEtag);
            Assert.Equal(1, calls);
            Assert.Equal("1.28.0", next!.Version);
            Assert.False(unchanged);
            Assert.Null(error);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OfflineThenFreshResponseRecoversWithoutFakeNotModified()
    {
        int calls = 0;
        using var client = new HttpClient(new ControlledTransport((request, token) =>
        {
            Assert.Equal("https://api.github.com/repos/test/fixture/releases/latest", request.RequestUri!.AbsoluteUri);
            if (++calls == 1) throw new HttpRequestException("controlled offline");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"tag_name":"v1.2.3","draft":false,"assets":[]}""")
            };
        }));
        Assert.Null(Read(client, null, out _, out var unchanged, out var error));
        Assert.False(unchanged);
        Assert.NotNull(error);
        var fresh = Read(client, null, out _, out unchanged, out error);
        Assert.NotNull(fresh);
        Assert.Equal("1.2.3", fresh!.Version);
        Assert.False(unchanged);
        Assert.Null(error);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void SilentPeerObservesActualDeadline()
    {
        using var client = new HttpClient(new ControlledTransport((request, token) =>
        {
            Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Deadline not observed");
        })) { Timeout = Timeout.InfiniteTimeSpan };
        Assert.Null(Read(client, null, out _, out var unchanged, out var error, TimeSpan.FromMilliseconds(20)));
        Assert.False(unchanged);
        Assert.Contains("истекло время", error);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(503)]
    public void FailedHttpStatusCannotProduceRelease(int status)
    {
        using var client = new HttpClient(new ControlledTransport((_, _) =>
            new HttpResponseMessage((HttpStatusCode)status)));
        Assert.Null(Read(client, null, out _, out var unchanged, out var error));
        Assert.False(unchanged);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{broken")]
    [InlineData("[]")]
    [InlineData("{\"tag_name\":42}")]
    [InlineData("{\"tag_name\":\"v1.2.3\",\"draft\":\"false\"}")]
    public void InvalidJsonOrShapeFailsClosed(string body)
    {
        using var client = new HttpClient(new ControlledTransport((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }));
        Assert.Null(Read(client, null, out _, out var unchanged, out var error));
        Assert.False(unchanged);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData(304)]
    [InlineData(200)]
    public void LateResponseAfterDeadlineCannotPublishMetadata(int status)
    {
        var calls = 0;
        using var client = new HttpClient(new ControlledTransport((_, token) =>
        {
            Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
            calls++;
            // Deliberately model a transport that returns a response despite cancellation.
            var response = new HttpResponseMessage((HttpStatusCode)status);
            response.Headers.ETag = new EntityTagHeaderValue("\"late\"");
            if (status == 200)
                response.Content = new StringContent("""{"tag_name":"v1.2.3","draft":false,"assets":[]}""");
            return response;
        })) { Timeout = Timeout.InfiniteTimeSpan };
        var release = Read(client, "\"prior\"", out var etag, out var unchanged, out var error,
            TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, calls);
        Assert.True(release is null && etag is null && !unchanged && error is not null,
            $"Late result escaped deadline: release={release?.Version}, etag={etag}, unchanged={unchanged}, error={error}");
        Assert.Contains("истекло время", error);
    }

    [Fact]
    public void CancelledConditionalResponseCannotPublishMetadata()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        using var client = new HttpClient(new ControlledTransport((_, token) =>
        {
            calls++;
            cancellation.Cancel();
            Assert.True(token.IsCancellationRequested);
            return new HttpResponseMessage(HttpStatusCode.NotModified)
            {
                Headers = { ETag = new EntityTagHeaderValue("\"late\"") }
            };
        }));
        Assert.Null(Read(client, "\"old\"", out var etag, out var unchanged, out var error,
            cancellation: cancellation.Token));
        Assert.Null(etag);
        Assert.False(unchanged);
        Assert.Contains("отменена", error);
        Assert.Null(Read(client, "\"old\"", out etag, out unchanged, out error,
            cancellation: cancellation.Token));
        Assert.Equal(1, calls); // Already cancelled: no second network call.
        Assert.Null(etag);
        Assert.False(unchanged);
        Assert.Contains("отменена", error);
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{}")]
    [InlineData("{\"tag_name\":\"v1.2.3\",\"draft\":true}")]
    public void FailedMetadataDoesNotPublishResponseEtag(string body)
    {
        using var client = new HttpClient(new ControlledTransport((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body),
                Headers = { ETag = new EntityTagHeaderValue("\"unvalidated\"") }
            }));
        Assert.Null(Read(client, "\"old\"", out var etag, out var unchanged, out var error));
        Assert.Null(etag);
        Assert.False(unchanged);
        Assert.NotNull(error);
    }

    [Fact]
    public void Conditional304NeedsValidRequestEtag()
    {
        using var client = new HttpClient(new ControlledTransport((request, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NotModified);
            if (request.Headers.IfNoneMatch.Count > 0)
                response.Headers.ETag = new EntityTagHeaderValue("\"next\"");
            return response;
        }));
        Assert.Null(Read(client, null, out _, out var unchanged, out var error));
        Assert.False(unchanged);
        Assert.NotNull(error);
        Assert.Null(Read(client, "\"prior\"", out var etag, out unchanged, out error));
        Assert.True(unchanged);
        Assert.Equal("\"next\"", etag);
        Assert.Null(error);
    }
}
