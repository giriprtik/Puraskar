using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Templates;
using BillBox.ReceiptScan.Validation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BillBox.ReceiptScan;

public static class ServiceCollectionExtensions
{
    public const string HttpClientName = "BillBox.ReceiptScan";

    /// <summary>
    /// services.AddReceiptScan(builder.Configuration.GetSection("ReceiptScan"));
    /// Register your own IReceiptDuplicateStore (over your DB, usually AddScoped) BEFORE this call;
    /// the in-memory one is only a default.
    /// </summary>
    public static IServiceCollection AddReceiptScan(this IServiceCollection services, IConfiguration section)
    {
        services.Configure<ReceiptScanOptions>(section);
        services.AddHttpClient(HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(3));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IReceiptDuplicateStore, InMemoryReceiptDuplicateStore>();
        services.TryAddSingleton(sp => new ReceiptValidator(sp.GetRequiredService<TimeProvider>()));

        services.TryAddSingleton(sp =>
        {
            var path = sp.GetRequiredService<IOptions<ReceiptScanOptions>>().Value.TemplatesPath;
            if (!Path.IsPathRooted(path)) path = Path.Combine(AppContext.BaseDirectory, path);
            return TemplateRegistry.LoadFromDirectory(path);
        });

        services.TryAddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<ReceiptScanOptions>>().Value;
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var logger = sp.GetRequiredService<ILogger<VisionProviderChain>>();

            var providers = VisionProviderFactory.Create(opts, () => factory.CreateClient(HttpClientName),
                skipped => logger.LogWarning("Receipt provider skipped — {Reason}", skipped));
            if (providers.Count == 0)
                logger.LogError("No receipt vision providers are configured with keys; every scan will fail.");
            else
                logger.LogInformation("Receipt providers in order: {Providers}", string.Join(" → ", providers.Select(p => p.Name)));

            return new VisionProviderChain(providers, opts, logger, sp.GetRequiredService<TimeProvider>());
        });

        services.TryAddSingleton<Learning.ILearningStore>(sp =>
        {
            var path = sp.GetRequiredService<IOptions<ReceiptScanOptions>>().Value.DataPath;
            if (!Path.IsPathRooted(path)) path = Path.Combine(Directory.GetCurrentDirectory(), path);
            return new Learning.FileLearningStore(path);
        });
        services.TryAddSingleton(sp => new Learning.LearningService(
            sp.GetRequiredService<Learning.ILearningStore>(), sp.GetRequiredService<TemplateRegistry>(), sp.GetRequiredService<TimeProvider>()));

        services.TryAddSingleton<Learning.BenchmarkService>();
        services.TryAddSingleton<Learning.BatchService>();

        // Scoped so a scoped IReceiptDuplicateStore (EF DbContext) can be injected.
        services.TryAddScoped<ReceiptScanService>();
        services.TryAddScoped<ReceiptDigitizer>();
        return services;
    }
}
