using Azure.Monitor.OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SolaxHub.Health;

namespace SolaxHub.Extensions;

internal static class ObservabilityExtensions
{
    public static IServiceCollection AddSolaxHubObservability(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration["OpenTelemetry:ApplicationInsights:ConnectionString"];
        var azureMonitorEnabled = string.IsNullOrWhiteSpace(connectionString) is false;

        services
            .AddOpenTelemetry()
            .ConfigureResource(builder => builder.AddService(nameof(SolaxHub)))
            .WithTracing(tracing =>
            {
                // Not the health check: a trace every 30 seconds that says nothing.
                tracing.AddAspNetCoreInstrumentation(options =>
                    options.Filter = context => context.Request.Path != HealthEndpoint.Path);
                if (azureMonitorEnabled)
                {
                    tracing.AddAzureMonitorTraceExporter(options => options.ConnectionString = connectionString);
                }
            })
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation();
                if (azureMonitorEnabled)
                {
                    metrics.AddAzureMonitorMetricExporter(options => options.ConnectionString = connectionString);
                }
            });

        return services;
    }

    public static ILoggingBuilder AddSolaxHubLogging(this ILoggingBuilder builder, IConfiguration configuration)
    {
        var connectionString = configuration["OpenTelemetry:ApplicationInsights:ConnectionString"];

        builder.AddOpenTelemetry(options =>
        {
            options.IncludeScopes = true;
            options.ParseStateValues = true;
            if (string.IsNullOrWhiteSpace(connectionString) is false)
            {
                options.AddAzureMonitorLogExporter(exporterOptions => exporterOptions.ConnectionString = connectionString);
            }
        });

        return builder;
    }
}
