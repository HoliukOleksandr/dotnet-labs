using Orders.Api.Middleware;
using Orders.Bll.Mapping;
using Orders.Bll.Services;
using Orders.Dal;
using Orders.Dal.Abstractions;
using Orders.Api.Grpc;
using Platform.ServiceDefaults;
using Orders.Api.Metrics;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddRedisClient("cache");
builder.Services.AddStackExchangeRedisCache(o => o.Configuration = builder.Configuration.GetConnectionString("cache"));
builder.Services.AddMemoryCache(o => o.SizeLimit = 10_000);
builder.Services.AddHealthChecks().AddCheck<Orders.Api.HealthChecks.RedisHealthCheck>("redis", failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, tags: ["ready"], timeout: TimeSpan.FromSeconds(3));
builder.Services.AddHealthChecks().AddSqlServer(connectionString: builder.Configuration.GetConnectionString("OrdersDb")!, name: "sqlserver", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

// Рядок підключення з appsettings.json; перевизначається змінною оточення ConnectionStrings__OrdersDb
// (саме так його передає .NET Aspire AppHost).
var connectionString = builder.Configuration.GetConnectionString("OrdersDb")
    ?? throw new InvalidOperationException("Connection string 'OrdersDb' is missing");

builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console());

// DI: Unit of Work — Scoped (один екземпляр і одне з'єднання на HTTP-запит), сервіси — Scoped
builder.Services.AddScoped<IUnitOfWork>(_ => new UnitOfWork(connectionString));
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<IProductService, ProductService>();

// AutoMapper: профілі зберігаються в BLL. Ключ (Community) реєструється на automapper.io; без нього працює з попередженням у лозі.
builder.Services.AddAutoMapper(cfg =>
{
    cfg.LicenseKey = builder.Configuration["AutoMapper:LicenseKey"];
    cfg.AddProfile<OrderProfile>();
    cfg.AddProfile<CustomerProfile>();
    cfg.AddProfile<ProductProfile>();
});

builder.Services.AddControllers();
builder.Services.AddSingleton<BusinessMetrics>();
builder.Services.AddGrpc(o => o.Interceptors.Add<GrpcLoggingInterceptor>());
builder.Services.AddGrpcHealthChecks();

// Помилки: ProblemDetails + глобальний обробник доменних винятків
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<DomainExceptionHandler>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();
app.UseMiddleware<Platform.ServiceDefaults.CorrelationIdMiddleware>();

app.UseExceptionHandler();
app.UseSerilogRequestLogging();

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();
app.MapGrpcService<OrderGrpcService>();
app.MapGrpcHealthChecksService();
app.MapDefaultEndpoints();

app.Run();

public partial class Program;
