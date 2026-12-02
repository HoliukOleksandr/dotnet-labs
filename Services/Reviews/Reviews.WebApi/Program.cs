using Reviews.Application;
using Reviews.Application.Mapping;
using Reviews.Infrastructure;
using Reviews.WebApi.Middleware;
using Serilog;
using Serilog.Context;
using Platform.ServiceDefaults;
using Reviews.WebApi.Grpc;
using Reviews.WebApi.HealthChecks;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddRedisClient("cache");
builder.Services.AddStackExchangeRedisCache(o => o.Configuration = builder.Configuration.GetConnectionString("cache"));
builder.Services.AddMemoryCache(o => o.SizeLimit = 10_000);
builder.Services.AddHealthChecks().AddCheck<RedisHealthCheck>("redis", failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}"));

// кожен шар надає власний метод розширення
builder.Services
    .AddApplication(builder.Configuration)          // MediatR, Behaviors, валідатори
    .AddInfrastructure(builder.Configuration);      // MongoDB, репозиторії, індекси, сідінг, health check

builder.Services.AddAutoMapper(cfg =>
{
    cfg.LicenseKey = builder.Configuration["LuckyPenny:LicenseKey"];
    cfg.AddMaps(typeof(ReviewProfile).Assembly);
});

builder.Services.AddControllers();
builder.Services.AddGrpc(o => o.Interceptors.Add<GrpcLoggingInterceptor>());
builder.Services.AddGrpcHealthChecks();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();
app.UseMiddleware<Platform.ServiceDefaults.CorrelationIdMiddleware>();

app.UseExceptionHandler();
app.Use(async (ctx, next) =>
{
    using (LogContext.PushProperty("CorrelationId", ctx.TraceIdentifier))
    {
        await next();
    }
});
app.UseSerilogRequestLogging();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapDefaultEndpoints();
app.MapControllers();
app.MapGrpcService<ReviewGrpcService>();
app.MapGrpcHealthChecksService();

app.Run();

public partial class Program;
