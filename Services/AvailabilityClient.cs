using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gelato.LatAdd;

namespace Gelato.Services;

/// <summary>One hourly request per configured endpoint, including failures and 304s.</summary>
internal sealed class AvailabilityClient(HttpClient http, string directory, TimeProvider clock)
    : IDisposable
{
    internal const string RequestScope = "availability";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal sealed record Snapshot(
        DateTimeOffset NextCheck,
        DateTimeOffset? Verified = null,
        string? ETag = null,
        Availability[]? Available = null,
        bool Stale = true
    );

    private sealed record Feed(Availability[] Available);

    public async Task<Snapshot> ReadAsync(Uri endpoint, CancellationToken ct)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0)
            throw new InvalidOperationException("Expected an HTTPS addon.");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri)));
        var path = Path.Combine(directory, key + ".json");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(directory);
            var now = clock.GetUtcNow();
            var prior = File.Exists(path)
                ? JsonSerializer.Deserialize<Snapshot>(await File.ReadAllBytesAsync(path, ct), Json)
                    ?? throw new InvalidDataException("Invalid availability cache.")
                : new Snapshot(now);
            if (prior.NextCheck > now)
                return prior;

            // Reserve before sending so cancellation or a restart cannot produce a request burst.
            var pending = prior with { NextCheck = now.AddHours(1), Stale = true };
            Save(path, pending);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            if (prior.ETag != null && prior.Available != null)
                request.Headers.IfNoneMatch.ParseAdd(prior.ETag);
            Snapshot result;
            try
            {
                using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
                now = clock.GetUtcNow();
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var retry = response.Headers.RetryAfter;
                    var until = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.FromHours(1));
                    result = pending with { NextCheck = until > now.AddHours(1) ? until : now.AddHours(1) };
                }
                else if (response.StatusCode == HttpStatusCode.NotModified && prior.Available != null)
                    result = prior with { Verified = now, NextCheck = now.AddHours(1), Stale = false };
                else if (response.StatusCode == HttpStatusCode.OK)
                {
                    var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    var rows = JsonSerializer.Deserialize<Feed>(bytes, Json)?.Available;
                    if (rows == null || rows.Any(row => row == null || string.IsNullOrWhiteSpace(row.Id)
                        || row.Season.HasValue != row.Episode.HasValue || row.Season < 0 || row.Episode < 0))
                        return pending;
                    result = new(now.AddHours(1), now, response.Headers.ETag?.ToString(), rows, false);
                }
                else if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    result = new(now.AddHours(1));
                else
                    return pending;
            }
            catch (Exception ex) when (ex is JsonException or HttpRequestException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                return pending;
            }
            Save(path, result);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void Save(string path, Snapshot snapshot)
    {
        var temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(snapshot, Json));
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public void Dispose()
    {
        http.Dispose();
        _gate.Dispose();
    }
}
