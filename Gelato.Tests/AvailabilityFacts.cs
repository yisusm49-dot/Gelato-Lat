using System.Net;
using System.Net.Http.Headers;
using Gelato.LatAdd;
using Gelato.Services;
using Xunit;

namespace Gelato.Tests;

public sealed class AvailabilityFacts : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            return send(request);
        }
    }

    private static readonly Uri Url = new("https://example.invalid/synthetic/availability.json");
    private const string Body = """
        {"available":[{"id":"tmdb:55","imdbId":"tt0055","regular":true,"fourK":true},
        {"id":"other","tmdbId":"44","season":0,"episode":3,"regular":true,"fourK":false},
        {"id":"third","tmdbId":11,"regular":false,"fourK":true}]}
        """;
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly Clock _clock = new();
    private int _calls;

    private AvailabilityClient Client(Func<HttpRequestMessage, HttpResponseMessage> send) =>
        new(new HttpClient(new Fake(req =>
        {
            Interlocked.Increment(ref _calls);
            return send(req);
        })), _dir, _clock);

    private static HttpResponseMessage Ok(string body = Body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body),
            Headers = { ETag = EntityTagHeaderValue.Parse("W/\"first\"") },
        };

    [Fact]
    public async Task ConcurrentReadsAndRestartShareBudgetAndWeakTag()
    {
        using (var client = Client(_ => Ok()))
        {
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.ReadAsync(Url, default)));
            Assert.Equal(1, _calls);
        }
        using var next = Client(req =>
        {
            Assert.Equal("W/\"first\"", req.Headers.IfNoneMatch.ToString());
            return new(HttpStatusCode.NotModified);
        });
        _clock.Now = _clock.Now.AddMinutes(59);
        await next.ReadAsync(Url, default);
        Assert.Equal(1, _calls);
        _clock.Now = _clock.Now.AddMinutes(1);
        var snapshot = await next.ReadAsync(Url, default);
        Assert.Equal(2, _calls);
        Assert.False(snapshot.Stale);
        Assert.Equal(3, snapshot.Available!.Length);
        Assert.DoesNotContain("synthetic", File.ReadAllText(Directory.GetFiles(_dir).Single()));
    }

    [Fact]
    public async Task AliasMatchIsScopedToTheEpisodeAndLibrary()
    {
        using var client = Client(_ => Ok());
        var rows = (await client.ReadAsync(Url, default)).Available!;
        var libs = new QualityLibraries(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var plan = QualityPlan.Create(libs, rows, [
            new(libs.Movies, "tt0055"), new(libs.Series, "tmdb:44", 0, 3), new(libs.Movies4K, "tmdb:11")
        ], []);
        Assert.Equal(new LibrarySlot(libs.Movies4K, "tmdb:55"), Assert.Single(plan.Add));
    }

    [Theory]
    [InlineData(404, "")]
    [InlineData(503, "")]
    [InlineData(200, "{")]
    [InlineData(200, "{\"available\":[{\"id\":\"x\",\"regular\":true}]}")]
    public async Task FailureKeepsLastGoodWithoutFanout(int status, string body)
    {
        using var client = Client(req =>
        {
            Assert.Equal(Url, req.RequestUri);
            return _calls == 1 ? Ok() : new((HttpStatusCode)status) { Content = new StringContent(body) };
        });
        await client.ReadAsync(Url, default);
        _clock.Now = _clock.Now.AddHours(1);
        var old = await client.ReadAsync(Url, default);
        Assert.True(old.Stale);
        Assert.Equal(3, old.Available!.Length);
        await client.ReadAsync(Url, default);
        Assert.Equal(2, _calls);
    }

    [Fact]
    public async Task LongerRetryAfterIsHonoredAcrossRestart()
    {
        using (var client = Client(_ => new(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(2)) },
        }))
            await client.ReadAsync(Url, default);
        using var next = Client(_ => Ok());
        _clock.Now = _clock.Now.AddMinutes(119);
        Assert.Null((await next.ReadAsync(Url, default)).Available);
        Assert.Equal(1, _calls);
        _clock.Now = _clock.Now.AddMinutes(1);
        Assert.NotNull((await next.ReadAsync(Url, default)).Available);
    }

    [Fact]
    public async Task SeparateTokensAndChangedPermissionsCannotReuseOldFourK()
    {
        using var client = Client(req => _calls == 1 ? Ok() :
            _calls == 2 ? new(HttpStatusCode.Forbidden) : Ok("""{"available":[]}"""));
        await client.ReadAsync(Url, default);
        Assert.Null((await client.ReadAsync(new Uri(Url, "/other/availability.json"), default)).Available);
        _clock.Now = _clock.Now.AddHours(1);
        Assert.Empty((await client.ReadAsync(Url, default)).Available!);
        Assert.Equal(3, _calls);
    }

    public void Dispose() => Directory.Delete(_dir, true);
}
