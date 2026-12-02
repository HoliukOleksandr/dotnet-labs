using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Platform.ServiceDefaults;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Microsoft.Extensions.Hosting;

/// <summary>Спільні налаштування для кожного сервісу платформи: Serilog, OpenTelemetry, health checks, service discovery.</summary>
public static class Extensions
{
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        // ---- Serilog: структуроване логування замість стандартного провайдера ----
        builder.Services.AddSerilog((services, cfg) => cfg
                .MinimumLevel.Is(builder.Environment.IsDevelopment() ? LogEventLevel.Debug : LogEventLevel.Information)
                .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
                .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.Extensions.Http.Resilience", LogEventLevel.Warning)
                .ReadFrom.Configuration(builder.Configuration)          // налаштування сервісу (напр. SQL-команди EF) мають пріоритет
                .Enrich.FromLogContext()                                // CorrelationId з LogContext
                .Enrich.WithProperty("ServiceName", builder.Environment.ApplicationName)
                .Enrich.WithEnvironmentName()
                .Enrich.WithMachineName()
                .Enrich.WithThreadId()
                .WriteTo.Console(new CompactJsonFormatter()),
            writeToProviders: true);                                    // -> OpenTelemetry -> Structured logs у Dashboard

        builder.ConfigureOpenTelemetry();
        builder.AddDefaultHealthChecks();

        builder.Services.AddServiceDiscovery();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<CorrelationIdHandler>();

        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();                        // retry, timeout, circuit breaker (детально — Лаб. 07)
            http.AddServiceDiscovery();                                 // http://orders-api -> реальна адреса від Aspire
            http.AddHttpMessageHandler<CorrelationIdHandler>();         // наскрізний CorrelationId
        });

        return builder;
    }

    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(o =>
        {
            o.IncludeFormattedMessage = true;
            o.IncludeScopes = true;
        });

        var appName = builder.Environment.ApplicationName;
        var samplingRatio = builder.Configuration.GetValue("OpenTelemetry:SamplingRatio", 1.0);

        builder.Services.AddOpenTelemetry()
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("Orders.Api", "Catalog.Api", "Reviews.Application", "Catalog.Cache", "Reviews.Cache"))
            .WithTracing(t => t
                // 100 % у Development, налаштовуваний відсоток (OpenTelemetry:SamplingRatio) у Production
                .SetSampler(builder.Environment.IsDevelopment()
                    ? new AlwaysOnSampler()
                    : new ParentBasedSampler(new TraceIdRatioBasedSampler(samplingRatio)))
                .AddSource(appName)                                                  // власні spans (Activity API)
                .AddSource("MongoDB.Driver.Core.Extensions.DiagnosticSources")       // трасування MongoDB
                .AddAspNetCoreInstrumentation()                                      // вхідні HTTP-запити
                .AddHttpClientInstrumentation()                                      // вихідні HTTP-виклики
                .AddSqlClientInstrumentation());                                     // Dapper (Лаб. 02) і EF Core (Лаб. 03)

        // адресу OTLP-ендпоінта (Aspire Dashboard) задає Aspire змінною OTEL_EXPORTER_OTLP_ENDPOINT
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            builder.Services.AddOpenTelemetry().UseOtlpExporter();

        return builder;
    }

    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);
        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        app.MapHealthChecks("/health/ready");
        app.MapHealthChecks("/health");                                              // усі перевірки (включно з БД)
        app.MapHealthChecks("/alive", new HealthCheckOptions                         // лише «процес живий»
        {
            Predicate = r => r.Tags.Contains("live")
        });
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });
        return app;
    }
}
