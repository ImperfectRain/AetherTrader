using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AetherTrader.Models;

namespace AetherTrader.Services;

public sealed class UniversalisClient : IDisposable
{
    private static readonly TimeSpan AggregateCacheDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan HistoryCacheDuration = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan ListingCacheDuration = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ReferenceCacheDuration = TimeSpan.FromHours(6);
    private static readonly TimeSpan RequestSpacing = TimeSpan.FromMilliseconds(90);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, CachedResponse> cache = [];
    private readonly SemaphoreSlim requestGate = new(1, 1);
    private DateTimeOffset nextRequestAt = DateTimeOffset.MinValue;
    private readonly HttpClient httpClient = new()
    {
        BaseAddress = new Uri("https://universalis.app/api/v2/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    public UniversalisClient()
    {
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("AetherTrader/0.0.1");
    }

    public Task<IReadOnlyList<uint>> GetMarketableItemsAsync(CancellationToken cancellationToken)
    {
        return GetCachedJsonAsync<IReadOnlyList<uint>>("marketable", ReferenceCacheDuration, cancellationToken);
    }

    public Task<IReadOnlyList<UniversalisWorld>> GetWorldsAsync(CancellationToken cancellationToken)
    {
        return GetCachedJsonAsync<IReadOnlyList<UniversalisWorld>>("worlds", ReferenceCacheDuration, cancellationToken);
    }

    public Task<IReadOnlyList<UniversalisDataCenter>> GetDataCentersAsync(CancellationToken cancellationToken)
    {
        return GetCachedJsonAsync<IReadOnlyList<UniversalisDataCenter>>("data-centers", ReferenceCacheDuration, cancellationToken);
    }

    public Task<AggregatedMarketResponse> GetAggregatedAsync(string scope, IReadOnlyCollection<uint> itemIds, CancellationToken cancellationToken)
    {
        var ids = string.Join(',', itemIds);
        var route = $"aggregated/{Uri.EscapeDataString(scope)}/{ids}";
        return GetCachedJsonAsync<AggregatedMarketResponse>(route, AggregateCacheDuration, cancellationToken);
    }

    public Task<SaleHistoryResponse> GetHistoryAsync(string scope, uint itemId, int entriesToReturn, CancellationToken cancellationToken)
    {
        var route = $"history/{Uri.EscapeDataString(scope)}/{itemId}?entriesToReturn={entriesToReturn}";
        return GetCachedJsonAsync<SaleHistoryResponse>(route, HistoryCacheDuration, cancellationToken);
    }

    public Task<CurrentMarketResponse> GetCurrentListingsAsync(string scope, uint itemId, int listingCount, CancellationToken cancellationToken)
    {
        var route = $"{Uri.EscapeDataString(scope)}/{itemId}?listings={listingCount}&entries=0";
        return GetCachedJsonAsync<CurrentMarketResponse>(route, ListingCacheDuration, cancellationToken);
    }

    public void Dispose()
    {
        httpClient.Dispose();
    }

    private async Task<T> GetCachedJsonAsync<T>(string route, TimeSpan cacheDuration, CancellationToken cancellationToken)
        where T : class
    {
        lock (cache)
        {
            if (cache.TryGetValue(route, out var cached) &&
                cached.ExpiresAt > DateTimeOffset.UtcNow &&
                cached.Value is T typedValue)
            {
                return typedValue;
            }
        }

        var value = await SendWithRateLimitRetryAsync<T>(route, cancellationToken);

        lock (cache)
        {
            cache[route] = new CachedResponse(value, DateTimeOffset.UtcNow.Add(cacheDuration));
        }

        return value;
    }

    private async Task<T> SendWithRateLimitRetryAsync<T>(string route, CancellationToken cancellationToken)
        where T : class
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await requestGate.WaitAsync(cancellationToken);
            HttpResponseMessage? response = null;
            try
            {
                var wait = nextRequestAt - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, cancellationToken);
                }

                response = await httpClient.GetAsync(route, cancellationToken);
                nextRequestAt = DateTimeOffset.UtcNow.Add(RequestSpacing);
            }
            finally
            {
                requestGate.Release();
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 3)
                {
                    var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                    await Task.Delay(retryAfter, cancellationToken);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
                if (value is null)
                {
                    throw new InvalidOperationException($"Universalis returned an empty JSON payload for {route}.");
                }

                return value;
            }
        }

        throw new InvalidOperationException($"Universalis kept rate limiting {route}.");
    }

    private sealed record CachedResponse(object Value, DateTimeOffset ExpiresAt);
}
