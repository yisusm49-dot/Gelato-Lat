using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Gelato.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Gelato.Tests;

/// <summary>
/// Exercises addon request pacing, cooldowns and cancellation with fake HTTP responses.
/// </summary>
public sealed class ProviderCancellationFacts
{
    private delegate Task<HttpResponseMessage> Respond(
        HttpRequestMessage request,
        CancellationToken ct
    );

    private sealed class FakeHandler(Respond respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => respond(request, cancellationToken);
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal(nameof(AddonRequestHandler), name);
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private static GelatoStremioProvider NewProvider(Respond streams) =>
        NewProvider(
            "https://addon.test/config",
            (request, ct) =>
            {
                // No manifest: the provider goes on without one, as it does after a failed read.
                if (request.RequestUri!.AbsolutePath.EndsWith("/manifest.json", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                return streams(request, ct);
            }
        );

    private static GelatoStremioProvider NewProvider(string url, Respond respond, int intervalMs = 0)
    {
        var handler = new AddonRequestHandler(() => intervalMs)
        {
            InnerHandler = new FakeHandler(respond),
        };
        return new GelatoStremioProvider(
            url,
            new FakeFactory(handler),
            NullLogger<GelatoStremioProvider>.Instance
        );
    }

    private static StremioUri Movie() => new(StremioMediaType.Movie, "tt0000001");

    [Fact]
    public async Task ServerErrorRetryAfter_AnHourLong_IsEndedByTheCallersToken()
    {
        var provider = NewProvider(
            (request, ct) =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
                return Task.FromResult(resp);
            }
        );
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetStreamsAsync(Movie(), cts.Token)
        );

        // Neither the 3600 s asked for nor the 30 s cap is waited: the token ends the wait.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"waited {watch.Elapsed}");
    }

    [Fact]
    public async Task CancellationDuringSend_PropagatesOperationCanceled()
    {
        var provider = NewProvider(
            async (request, ct) =>
            {
                // The addon never answers: only the caller's token can end the request.
                await Task.Delay(Timeout.Infinite, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        );
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetStreamsAsync(Movie(), cts.Token)
        );
    }

    [Theory]
    [InlineData(3600, 1, 30)]
    [InlineData(2, 1, 2)]
    public void ServerErrorRetryAfter_IsCappedAt30Seconds(
        int retryAfterSec,
        int attempt,
        int expectedSec
    ) =>
        Assert.Equal(
            TimeSpan.FromSeconds(expectedSec),
            GelatoStremioProvider.RetryDelay(TimeSpan.FromSeconds(retryAfterSec), attempt)
        );

    [Fact]
    public void NoRetryAfter_BacksOffByAttempt() =>
        Assert.Equal(TimeSpan.FromMilliseconds(1000), GelatoStremioProvider.RetryDelay(null, 2));

    [Theory]
    [InlineData("delta")]
    [InlineData("date")]
    [InlineData("missing")]
    public async Task TooManyRequests_SharesCooldownAcrossAddonProfiles(string header)
    {
        var origin = $"https://{Guid.NewGuid():N}.test";
        var sends = 0;
        Task<HttpResponseMessage> Reply(HttpRequestMessage _, CancellationToken __)
        {
            sends++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = header switch
            {
                "delta" => new RetryConditionHeaderValue(TimeSpan.FromHours(1)),
                "date" => new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddHours(1)),
                _ => null,
            };
            return Task.FromResult(response);
        }

        var importer = NewProvider($"{origin}/first", Reply);
        var browser = NewProvider($"{origin}/second", Reply);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var initial = await Assert.ThrowsAsync<HttpRequestException>(() =>
            importer.GetCatalogMetasAsync("popular", "movie", cancellationToken: timeout.Token)
        );
        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() =>
            browser.GetMetaAsync("tt0000001", StremioMediaType.Movie)
        );

        Assert.Equal(HttpStatusCode.TooManyRequests, initial.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal(1, sends);

        var other = NewProvider("https://unrelated-addon.test/config", (_, _) => Json("{}"));
        Assert.Empty(await other.GetCatalogMetasAsync("popular", "movie"));
    }

    [Fact]
    public async Task AvailabilityRateLimit_DoesNotBlockMetaRequests()
    {
        var origin = $"https://{Guid.NewGuid():N}.test";
        using var availability = new HttpClient(
            new AddonRequestHandler(() => 0, AvailabilityClient.RequestScope)
            {
                InnerHandler = new FakeHandler(
                    (_, _) =>
                    {
                        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
                        return Task.FromResult(response);
                    }
                ),
            }
        );
        var limited = await availability.GetAsync($"{origin}/config/availability.json");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        var metas = 0;
        var browser = NewProvider(
            $"{origin}/config",
            (_, _) =>
            {
                metas++;
                return Json("{}");
            }
        );
        await browser.GetMetaAsync("tt0000001", StremioMediaType.Movie);
        Assert.Equal(1, metas);
    }

    [Fact]
    public async Task CatalogCancellation_StopsARequestWaitingForItsTurn()
    {
        var origin = $"https://{Guid.NewGuid():N}.test";
        var sends = 0;
        Task<HttpResponseMessage> Reply(HttpRequestMessage _, CancellationToken __)
        {
            sends++;
            return Json("{}");
        }

        var importer = NewProvider($"{origin}/first", Reply, intervalMs: 30_000);
        var browser = NewProvider($"{origin}/second", Reply, intervalMs: 30_000);
        await importer.GetCatalogMetasAsync("popular", "movie");

        using var cancellation = new CancellationTokenSource();
        var waiting = browser.GetCatalogMetasAsync(
            "popular",
            "movie",
            cancellationToken: cancellation.Token
        );
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData("stream", false)]
    [InlineData("subtitles", true)]
    public async Task SubtitleEndpoint_IsUsedWhenTheManifestAdvertisesIt(string resource, bool expected)
    {
        var subtitleRequests = 0;
        var provider = NewProvider(
            "https://subtitles-addon.test/config",
            (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/manifest.json", StringComparison.Ordinal))
                    return Json($$"""{"resources":["{{resource}}"]}""");

                subtitleRequests++;
                Assert.EndsWith("/subtitles/movie/tt0000001.json", path);
                return Json("""{"subtitles":[]}""");
            }
        );

        Assert.Empty(await provider.GetSubtitlesAsync("tt0000001", StremioMediaType.Movie));
        Assert.Equal(expected ? 1 : 0, subtitleRequests);
    }

    private static Task<HttpResponseMessage> Json(string body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
}
