using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using BillBox.ReceiptScan.Models;
using Microsoft.Extensions.Logging;

namespace BillBox.ReceiptScan.Extraction;

public sealed record ChainResult(ExtractedReceipt Receipt, string Provider, IReadOnlyList<ProviderAttempt> Attempts);

public sealed class AllProvidersFailedException(IReadOnlyList<ProviderAttempt> attempts)
    : Exception("No vision provider could read the receipt: " +
                string.Join("; ", attempts.Select(a => $"{a.Provider}: {a.Error}")))
{
    public IReadOnlyList<ProviderAttempt> Attempts { get; } = attempts;
}

/// <summary>
/// Tries providers in order. A provider that fails (HTTP error, timeout, unparseable JSON)
/// is skipped; one that returns 429 is put on cooldown so the next requests go straight
/// to the next provider — handy with free-tier keys.
/// </summary>
public sealed class VisionProviderChain(
    IReadOnlyList<IVisionProvider> providers,
    ReceiptScanOptions options,
    ILogger<VisionProviderChain> logger,
    TimeProvider? clock = null)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _cooldownUntil = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public IReadOnlyList<string> ProviderNames => providers.Select(p => p.Name).ToList();

    /// <summary>Names to skip so that only <paramref name="only"/> is tried (null = skip nothing extra).</summary>
    public HashSet<string> SkipAllExcept(string? only, IEnumerable<string>? alsoSkip = null)
    {
        var skip = new HashSet<string>(alsoSkip ?? Enumerable.Empty<string>());
        if (only is not null) foreach (var n in ProviderNames.Where(n => n != only)) skip.Add(n);
        return skip;
    }

    public async Task<ChainResult> ExtractAsync(VisionRequest request, IReadOnlySet<string>? skip, CancellationToken ct)
    {
        var (receipt, provider, attempts) = await RunAsync(request, ReceiptJson.Parse, skip, ct);
        return new ChainResult(receipt, provider, attempts);
    }

    /// <summary>Same fallback/cooldown logic for any prompt; <paramref name="parse"/> throws on an unusable reply.</summary>
    public async Task<(T Value, string Provider, IReadOnlyList<ProviderAttempt> Attempts)> RunAsync<T>(
        VisionRequest request, Func<string, T> parse, IReadOnlySet<string>? skip, CancellationToken ct)
    {
        var attempts = new List<ProviderAttempt>();

        foreach (var provider in providers)
        {
            if (skip?.Contains(provider.Name) == true) continue;

            if (_cooldownUntil.TryGetValue(provider.Name, out var until) && until > _clock.GetUtcNow())
            {
                attempts.Add(new(provider.Name, false, $"rate-limited until {until:HH:mm:ss}Z", 0));
                continue;
            }

            var sw = Stopwatch.StartNew();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.PerProviderTimeoutSeconds));
            try
            {
                var reply = await provider.CompleteAsync(request, timeout.Token);
                T value;
                try { value = parse(reply); }
                catch (System.Text.Json.JsonException ex)
                {
                    // Say what came back, so a bad reply can be diagnosed from the log or the UI.
                    var head = reply.Length <= 160 ? reply : reply[..160] + "…";
                    throw new System.Text.Json.JsonException($"{ex.Message} Reply ({reply.Length} chars) began: {head.ReplaceLineEndings(" ")}");
                }
                attempts.Add(new(provider.Name, true, null, sw.ElapsedMilliseconds));
                return (value, provider.Name, attempts);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ProviderHttpException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var wait = ex.RetryAfter ?? TimeSpan.FromSeconds(options.RateLimitCooldownSeconds);
                _cooldownUntil[provider.Name] = _clock.GetUtcNow() + wait;
                attempts.Add(new(provider.Name, false, $"429 rate limited ({wait.TotalSeconds:0}s cooldown)", sw.ElapsedMilliseconds));
                logger.LogWarning("Receipt provider {Provider} rate-limited; cooling down {Seconds}s", provider.Name, wait.TotalSeconds);
            }
            catch (OperationCanceledException)
            {
                attempts.Add(new(provider.Name, false, $"timed out after {options.PerProviderTimeoutSeconds}s", sw.ElapsedMilliseconds));
                logger.LogWarning("Receipt provider {Provider} timed out", provider.Name);
            }
            catch (Exception ex)
            {
                attempts.Add(new(provider.Name, false, ex.Message, sw.ElapsedMilliseconds));
                logger.LogWarning(ex, "Receipt provider {Provider} failed", provider.Name);
            }
        }

        throw new AllProvidersFailedException(attempts);
    }
}
