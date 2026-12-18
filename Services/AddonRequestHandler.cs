using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace Gelato.Services;

/// <summary>Paces addon API calls from this Jellyfin process and shares the addon's 429 cooldown.</summary>
/// <param name="readIntervalMs">Minimum gap between request starts at one origin.</param>
/// <param name="scope">Requests in different scopes keep separate pacing and cooldowns, so a
/// separately rate-limited endpoint (availability.json) cannot block meta and stream calls.</param>
internal sealed class AddonRequestHandler(Func<int> readIntervalMs, string scope = "addon")
    : DelegatingHandler
{
    // Addon profiles and HttpClient handler lifetimes share one budget at the same origin and scope.
    private static readonly ConcurrentDictionary<
        (string Scope, string Scheme, string Host, int Port),
        OriginBudget
    >
        Budgets = new();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        var uri = request.RequestUri!;
        var budget = Budgets.GetOrAdd((scope, uri.Scheme, uri.IdnHost, uri.Port), static _ => new());
        budget.ThrowIfCoolingDown();
        await budget.Starts.WaitAsync(cancellationToken).ConfigureAwait(false);

        Task<HttpResponseMessage> sending;
        try
        {
            var intervalMs = Math.Clamp(readIntervalMs(), 0, 30_000);
            if (budget.LastStart is { } previous)
            {
                var remaining = previous + intervalMs - Environment.TickCount64;
                if (remaining > 0)
                    await Task.Delay((int)remaining, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            budget.ThrowIfCoolingDown();
            budget.LastStart = Environment.TickCount64;
            sending = base.SendAsync(request, cancellationToken);
        }
        finally
        {
            budget.Starts.Release();
        }

        var response = await sending.ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            budget.CoolDown(response.Headers.RetryAfter);
        return response;
    }

    private sealed class OriginBudget
    {
        private static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(30);
        private readonly object _cooldownLock = new();
        private long _cooldownUntil;

        public SemaphoreSlim Starts { get; } = new(1, 1);
        public long? LastStart { get; set; }

        public void ThrowIfCoolingDown()
        {
            if (Environment.TickCount64 < Volatile.Read(ref _cooldownUntil))
            {
                throw new HttpRequestException(
                    "The addon is rate limiting requests.",
                    null,
                    HttpStatusCode.TooManyRequests
                );
            }
        }

        public void CoolDown(RetryConditionHeaderValue? retryAfter)
        {
            var delay = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow;
            var cooldown = delay is { } requested && requested > TimeSpan.Zero
                ? requested
                : DefaultCooldown;
            var until = Environment.TickCount64 + (long)Math.Ceiling(cooldown.TotalMilliseconds);
            lock (_cooldownLock)
                Volatile.Write(ref _cooldownUntil, Math.Max(_cooldownUntil, until));
        }
    }
}
