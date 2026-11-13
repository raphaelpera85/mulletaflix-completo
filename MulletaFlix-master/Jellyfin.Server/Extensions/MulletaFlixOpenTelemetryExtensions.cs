using System;
using System.Diagnostics;
using MulletaFlix.Api.Middleware;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Emby.Server.Implementations.ScheduledTasks;
using MulletaFlix.Server.Implementations.Nebula;
using MulletaFlix.Server.Implementations.FullSystemBackup;
using MulletaFlix.Server.Implementations.Trickplay;
using Jellyfin.Server.Implementations.Nebula;
using Jellyfin.Server.Implementations.Database;
using MediaBrowser.Providers.Plugins.MidiaStorageOnline.ScheduledTasks;
using MediaBrowser.Providers.Lyric;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace MulletaFlix.Server.Extensions;

internal static class MulletaFlixOpenTelemetryExtensions
{
    internal readonly record struct OtlpSignalConfiguration(bool TracesEnabled, bool MetricsEnabled);

    internal static OtlpSignalConfiguration ConfigureOpenTelemetry(
        IServiceCollection services,
        Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var signals = ResolveSignals(getEnvironmentVariable);
        if (!signals.TracesEnabled && !signals.MetricsEnabled)
        {
            return signals;
        }

        var builder = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("MulletaFlix.Server"));

        if (signals.TracesEnabled)
        {
            builder.WithTracing(tracing => tracing
                .AddSource(NebulaHttpStreamServer.ActivitySourceName)
                .AddSource(NebulaUploadEngine.ActivitySourceName)
                .AddSource(NebulaDownloaderEngine.ActivitySourceName)
                .AddSource(NebulaTelegramPool.ActivitySourceName)
                .AddSource(NebulaMongoContext.ActivitySourceName)
                .AddSource(NebulaPlaybackSessionMonitor.ActivitySourceName)
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.RecordException = false;
                    options.EnrichWithHttpRequest = static (activity, _) => RemoveSensitiveRequestTags(activity);
                })
                .AddOtlpExporter());
        }

        if (signals.MetricsEnabled)
        {
            services.AddTelemetryHealthCheckPublisher(options => options.LogOnlyUnhealthy = true);
            builder.WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddMeter("Microsoft.Extensions.Diagnostics.HealthChecks")
                .AddMeter(NebulaUploadEngine.MeterName)
                .AddMeter(NebulaDownloaderEngine.MeterName)
                .AddMeter(NotificationsLibraryNotifier.MeterName)
                .AddMeter(TrickplayManager.MeterName)
                .AddMeter(RateLimitMiddleware.MeterName)
                .AddMeter(BackupService.MeterName)
                .AddMeter(NebulaSupabaseSyncService.MeterName)
                .AddMeter(NebulaMetadataExportService.MeterName)
                .AddMeter(NebulaFtpManager.MeterName)
                .AddMeter(StrmProbeMetrics.MeterName)
                .AddMeter(UnidentifiedMediaCleanupMetrics.MeterName)
                .AddMeter(MediaSegmentExtractionMetrics.MeterName)
                .AddMeter(MidiaStorageOnlineSyncMetrics.MeterName)
                .AddMeter(LyricScheduledTaskMetrics.MeterName)
                .AddMeter(SubtitleScheduledTaskMetrics.MeterName)
                .AddMeter(DramaFindsMatchMetrics.MeterName)
                .AddMeter(GoodShortMatchMetrics.MeterName)
                .AddMeter(ShortMaxMatchMetrics.MeterName)
                .AddMeter(DramaBoxMatchMetrics.MeterName)
                .AddMeter(Emby.Server.Implementations.ScheduledTasks.DeviceCleanupMetrics.MeterName)
                .AddMeter(TranscodeCleanupMetrics.MeterName)
                .AddMeter(CacheCleanupMetrics.MeterName)
                .AddMeter(ActivityLogCleanupMetrics.MeterName)
                .AddMeter(UserDataCleanupMetrics.MeterName)
                .AddMeter(LicenseExpirationMetrics.MeterName)
                .AddMeter(LogCleanupMetrics.MeterName)
            .AddMeter(ChapterImagesMetrics.MeterName)
                .AddMeter(OptimizeDatabaseMetrics.MeterName)
                .AddMeter(DatabaseTelemetryMetrics.MeterName)
            .AddMeter(PluginUpdateMetrics.MeterName)
                .AddMeter(MulletaFlix.Api.Jobs.MulletaFlixJobQueue.MeterName)
                .AddOtlpExporter());
        }

        return signals;
    }

    internal static OtlpSignalConfiguration ResolveSignals(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var sharedEndpoint = HasValue(getEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"));
        var tracesEndpoint = sharedEndpoint || HasValue(getEnvironmentVariable("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"));
        var metricsEndpoint = sharedEndpoint || HasValue(getEnvironmentVariable("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"));
        return new OtlpSignalConfiguration(tracesEndpoint, metricsEndpoint);
    }

    internal static void RemoveSensitiveRequestTags(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);

        activity.SetTag("url.path", null);
        activity.SetTag("url.query", null);
        activity.SetTag("url.full", null);
        activity.SetTag("user_agent.original", null);
    }

    private static bool HasValue(string? value)
    {
        return !string.IsNullOrWhiteSpace(value);
    }
}
