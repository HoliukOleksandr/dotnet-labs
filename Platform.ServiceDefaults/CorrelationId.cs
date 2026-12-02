using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serilog.Context;

namespace Platform.ServiceDefaults;

/// <summary>
/// Наскрізний CorrelationId (GUID, який створює й передає сам застосунок; відрізняється від TraceId OpenTelemetry).
/// Створюється один раз на вході в систему (зазвичай у Gateway), далі передається заголовком X-Correlation-Id.
/// </summary>
public class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var generated = false;
        if (!context.Request.Headers.TryGetValue(HeaderName, out var value) || string.IsNullOrWhiteSpace(value))
        {
            value = Guid.NewGuid().ToString();
            context.Request.Headers[HeaderName] = value;        // далі його побачать YARP і HttpClient
            generated = true;
        }

        var correlationId = value.ToString();

        // OnStarting: заголовок додається в момент початку відповіді, тож зберігається й для відповідей з помилками
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        Activity.Current?.SetTag("correlation.id", correlationId);   // пошук за CorrelationId у вкладці Traces

        using (LogContext.PushProperty("CorrelationId", correlationId))
        {
            if (generated)
                logger.LogInformation("Generated new CorrelationId {CorrelationId}", correlationId);

            logger.LogInformation("Request started {Method} {Path}",
                context.Request.Method, context.Request.Path);
            await next(context);
            logger.LogInformation("Request finished with {StatusCode}", context.Response.StatusCode);
        }
    }
}

/// <summary>Додає CorrelationId поточного запиту у вихідні HTTP-запити до інших сервісів.</summary>
public class CorrelationIdHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var id = accessor.HttpContext?.Request.Headers[CorrelationIdMiddleware.HeaderName].ToString();
        if (!string.IsNullOrEmpty(id))
            request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, id);
        return base.SendAsync(request, ct);
    }
}