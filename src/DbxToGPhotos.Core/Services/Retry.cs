using System.Net;
using Serilog;

namespace DbxToGPhotos.Core.Services;

/// <summary>Signals a transient failure that should be retried, optionally after a server-specified delay.</summary>
public sealed class TransientException(string message, TimeSpan? retryAfter = null, Exception? inner = null, bool isRateLimit = false)
    : Exception(message, inner)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool IsRateLimit { get; } = isRateLimit;
}

/// <summary>Exponential backoff with jitter for network calls.</summary>
public static class Retry
{
    public static int MaxAttempts { get; set; } = 6;
    public static TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    public static async Task<T> RunAsync<T>(string operation, Func<Task<T>> action, CancellationToken ct, ILogger? log = null)
    {
        var rateLimitHits = 0;
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsTransient(ex, ct))
            {
                var delay = ComputeDelay(attempt, ex);
                if (ex is TransientException { IsRateLimit: true }) rateLimitHits++;
                log?.Warning("{Operation} failed (attempt {Attempt}/{Max}): {Error}. Retrying in {Delay:0.0}s",
                    operation, attempt, MaxAttempts, ex.Message, delay.TotalSeconds);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (TransientException ex) when (ex.IsRateLimit && rateLimitHits >= MaxAttempts - 2)
            {
                throw new QuotaExceededException($"{operation}: rate limit persisted after {attempt} attempts ({ex.Message}).");
            }
        }
    }

    public static Task RunAsync(string operation, Func<Task> action, CancellationToken ct, ILogger? log = null) =>
        RunAsync<bool>(operation, async () => { await action().ConfigureAwait(false); return true; }, ct, log);

    private static bool IsTransient(Exception ex, CancellationToken ct) => ex switch
    {
        TransientException => true,
        HttpRequestException => true,
        IOException => true,
        TaskCanceledException => !ct.IsCancellationRequested, // HttpClient timeout
        Dropbox.Api.RateLimitException => true,
        Dropbox.Api.HttpException h => h.StatusCode >= 500 || h.StatusCode == 429,
        _ => false,
    };

    private static TimeSpan ComputeDelay(int attempt, Exception ex)
    {
        TimeSpan? serverDelay = ex switch
        {
            TransientException t => t.RetryAfter,
            Dropbox.Api.RateLimitException r => TimeSpan.FromSeconds(Math.Max(1, r.RetryAfter)),
            _ => null,
        };
        var backoff = TimeSpan.FromMilliseconds(BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
        var jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
        var delay = (serverDelay ?? backoff) + jitter;
        return delay > TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : delay;
    }

    public static bool IsTransientStatus(HttpStatusCode code) =>
        code == HttpStatusCode.TooManyRequests || code == HttpStatusCode.RequestTimeout || (int)code >= 500;
}
