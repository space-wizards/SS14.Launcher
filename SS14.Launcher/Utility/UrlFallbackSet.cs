using System;
using System.Collections.Immutable;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace SS14.Launcher.Utility;

public sealed class UrlFallbackSet
{
    public static readonly TimeSpan AttemptDelay = TimeSpan.FromSeconds(3);

    public readonly ImmutableArray<string> Urls;
    public readonly UrlFallbackSetStats Stats;

    public UrlFallbackSet(ImmutableArray<string> urls, UrlFallbackSetStats? stats = null)
    {
        if (urls.Length == 0)
            throw new ArgumentException("Urls must not be empty.", nameof(urls));

        Urls = urls;

        if (stats != null)
        {
            if (stats.Count != urls.Length)
                throw new ArgumentException("Stats has wrong length!");
            Stats = stats;
        }
        else
        {
            Stats = new UrlFallbackSetStats(urls.Length);
        }
    }

    public async Task<T?> GetFromJsonAsync<T>(HttpClient client, CancellationToken cancel = default) where T : notnull
    {
        var msg = await GetAsync(client, cancel).ConfigureAwait(false);
        msg.EnsureSuccessStatusCode();

        return await msg.Content.ReadFromJsonAsync<T>(cancel).ConfigureAwait(false);
    }

    public async Task<byte[]> GetByteArrayAsync(HttpClient client, CancellationToken cancel = default)
    {
        var msg = await GetAsync(client, cancel).ConfigureAwait(false);
        msg.EnsureSuccessStatusCode();

        return await msg.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
    }

    public async Task<string> GetStringAsync(HttpClient client, CancellationToken cancel = default)
    {
        var msg = await GetAsync(client, cancel).ConfigureAwait(false);
        msg.EnsureSuccessStatusCode();

        return await msg.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
    }

    public async Task<HttpResponseMessage> GetAsync(HttpClient httpClient, CancellationToken cancel = default)
    {
        return await SendAsync(httpClient, url => new HttpRequestMessage(HttpMethod.Get, url), cancel)
            .ConfigureAwait(false);
    }

    public async Task<HttpResponseMessage> PostAsync(HttpClient httpClient, HttpContent content,
        CancellationToken cancel = default)
    {
        return await SendAsync(httpClient, url => new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = content
        }, cancel);
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpClient httpClient,
        Func<string, HttpRequestMessage> builder,
        CancellationToken cancel = default)
    {
        // Lead with the preferred route, so people stuck on the fallback don't sit through the primary timing out on every single request.
        var order = GetAttemptOrder();

        var (response, attempt) = await HappyEyeballsHttp.ParallelTask(
            Urls.Length,
            (i, token) => AttemptConnection(httpClient, builder(Urls[order[i]]), token),
            AttemptDelay,
            cancel).ConfigureAwait(false);

        var index = order[attempt];
        Stats.AddSuccessfulRequest(index);

        Log.Verbose("Successfully connected to {Url}", Urls[index]);

        return response;
    }

    private static async Task<HttpResponseMessage> AttemptConnection(
        HttpClient httpClient,
        HttpRequestMessage message,
        CancellationToken cancel)
    {
        // if (new Random().Next(2) == 0)
        // {
        //     Log.Error("Dropped the URL: {Message}", message);
        //     throw new InvalidOperationException("OOPS");
        // }

        var response = await httpClient.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            cancel
        ).ConfigureAwait(false);

        try
        {
            // Headers showing up means nothing when someone's throttling the connection to a crawl,
            // so only call it a win once the whole body is here. These should be small fetches anyways...
            await response.Content.LoadIntoBufferAsync(cancel).ConfigureAwait(false);
        }
        catch
        {
            response.Dispose();
            throw;
        }

        return response;
    }

    private int[] GetAttemptOrder()
    {
        // Preferred one first, the rest stay around as backup in their usual order.
        var preferred = Stats.PreferredIndex;
        return [preferred, ..Enumerable.Range(0, Urls.Length).Where(i => i != preferred)];
    }

    public string GetPreferredUrl()
    {
        return Urls[Stats.PreferredIndex];
    }

    public static UrlFallbackSet operator +(UrlFallbackSet set, string s)
    {
        return new UrlFallbackSet([..set.Urls.Select(x => x + s)], set.Stats);
    }

    public static UrlFallbackSet FromSingle(Uri url)
    {
        return FromSingle(url.ToString());
    }

    public static UrlFallbackSet FromSingle(string url)
    {
        return new UrlFallbackSet([url]);
    }
}

/// <summary>
/// Which route a group of <see cref="UrlFallbackSet"/>s should lead with. Share one between sets that sit
/// behind the same thing getting blocked, so one of them falling over moves all of them.
/// </summary>
public sealed class UrlFallbackSetStats(int countUrls)
{
    public readonly int Count = countUrls;

    private int _preferredIndex;

    // Only ever moves forward. If anything past the primary had to step in,
    // the primary's burnt for the rest of the session.
    public int PreferredIndex => Volatile.Read(ref _preferredIndex);

    public bool IsOnFallback => PreferredIndex > 0;

    /// <summary>Raised from whatever thread did the request, so marshal it yourself.</summary>
    public event Action? PreferredIndexChanged;

    public void AddSuccessfulRequest(int idx)
    {
        int current;
        do
        {
            current = Volatile.Read(ref _preferredIndex);
            if (idx <= current)
                return;
        } while (Interlocked.CompareExchange(ref _preferredIndex, idx, current) != current);

        Log.Warning("Route #{Old} looks dead, everything's on route #{New} now", current, idx);
        PreferredIndexChanged?.Invoke();
    }
}

public static class UrlFallbackSetHttpClientExtensions
{
    public static async Task<HttpResponseMessage> PostAsJsonAsync<TValue>(
        this HttpClient httpClient,
        UrlFallbackSet fallbackSet,
        TValue value,
        CancellationToken cancel = default)
    {
        var content = JsonContent.Create(value);
        return await fallbackSet.PostAsync(httpClient, content, cancel).ConfigureAwait(false);
    }
}
