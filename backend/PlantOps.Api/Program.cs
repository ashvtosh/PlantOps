using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using System.Threading.RateLimiting;
using System.Text.Json.Serialization;
using PlantOps.Api.Data;
using PlantOps.Api.Health;
using PlantOps.Api.Security;
using PlantOps.Api.Services;
using PlantOps.Api.Observability;

if (args.Contains("--healthcheck"))
{
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        using var response = await client.GetAsync("http://127.0.0.1:8080/health/ready");
        Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException) { Environment.ExitCode = 1; }
    catch (OperationCanceledException) { Environment.ExitCode = 1; }
    return;
}

var builder = WebApplication.CreateBuilder(args);

if (args.Contains("--initialize-azure-database"))
{
    await AzureDatabaseInitializer.InitializeAsync(builder.Environment.ContentRootPath);
    return;
}

if (args.Contains("--initialize-local-database") || args.Contains("--initialize-compose-database"))
{
    if (!builder.Environment.IsDevelopment())
    {
        throw new InvalidOperationException("Local database setup is only available in Development.");
    }
    var composeSetup = args.Contains("--initialize-compose-database");
    if (composeSetup && (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true"
        || Environment.GetEnvironmentVariable("PLANTOPS_COMPOSE_SETUP") != "true"))
        throw new InvalidOperationException("Compose initialization requires the explicit container setup job.");
    await LocalDatabaseInitializer.InitializeAsync(builder.Environment.ContentRootPath, composeSetup);
    return;
}

if (builder.Environment.IsDevelopment())
{
    builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
        .AddEnvironmentVariables().AddCommandLine(args);
}

var connectionString = builder.Configuration.GetConnectionString("PlantOps");
PlantOpsTelemetry.AddMonitoring(builder.Services, builder.Configuration);
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("Database configuration is missing. Run scripts/initialize-persistence.ps1 for local setup, or supply ConnectionStrings__PlantOps.");
}
builder.Services.AddDbContext<PlantOpsDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(3)));

// Add services to the container.

builder.Services.AddIdentityCore<ApplicationUser>(IdentityConfiguration.Configure)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<PlantOpsDbContext>()
    .AddSignInManager();
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "PlantOps.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    options.AddPolicy(RolePolicies.Operator, policy => policy.RequireRole(AppRoles.Operator, AppRoles.Supervisor));
    options.AddPolicy(RolePolicies.Supervisor, policy => policy.RequireRole(AppRoles.Supervisor));
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "PlantOps.Csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
});
var keyPath = builder.Configuration["DataProtection:KeyPath"]
    ?? (builder.Environment.IsDevelopment()
        ? Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", ".local", "data-protection"))
        : Path.Combine(builder.Environment.ContentRootPath, ".keys"));
builder.Services.AddDataProtection().SetApplicationName("PlantOps")
    .PersistKeysToFileSystem(new DirectoryInfo(keyPath));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        }));
});
builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()))
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IReadingGenerator, ReadingGenerator>();
builder.Services.AddScoped<MachineQueryService>();
builder.Services.AddScoped<IAlertRepository, AlertRepository>();
builder.Services.AddScoped<IAlertDetector, ThresholdAlertDetector>();
builder.Services.AddScoped<AlertQueryService>();
builder.Services.AddScoped<AlertAcknowledgementService>();
builder.Services.AddScoped<MaintenanceWorkflowService>();
builder.Services.AddScoped<MaintenanceQueryService>();
builder.Services.AddScoped<AlertClosureService>();
builder.Services.AddSingleton<PlantOperationGate>();
builder.Services.AddOptions<SimulatorOptions>().BindConfiguration("Simulator")
    .Validate(options => options.IntervalSeconds is >= 2 and <= 60 && options.RetentionHours is >= 1 and <= 168,
        "Simulator interval must be 2-60 seconds and retention 1-168 hours.").ValidateOnStart();
builder.Services.AddSingleton<SimulatorService>();
builder.Services.AddHostedService<SimulatorWorker>();
builder.Services.AddOptions<WebhookOptions>().BindConfiguration("Notifications")
    .Validate(options => options.IsValid(builder.Environment.IsDevelopment()), "Webhook configuration is invalid; use HTTPS or an explicitly enabled Development loopback receiver.").ValidateOnStart();
builder.Services.AddHttpClient<IWebhookTransport, HttpWebhookTransport>((services, client) =>
    client.Timeout = TimeSpan.FromSeconds(services.GetRequiredService<Microsoft.Extensions.Options.IOptions<WebhookOptions>>().Value.TimeoutSeconds))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
    .RemoveAllLoggers();
builder.Services.AddSingleton<NotificationDispatcher>();
builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddHealthChecks().AddCheck<DatabaseReadinessCheck>("database", tags: ["ready"]);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<WorkflowExceptionHandler>();

var app = builder.Build();

if (args.Contains("--test-webhook"))
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Webhook connectivity testing is Development-only.");
    var webhook = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<WebhookOptions>>().Value;
    if (!webhook.Enabled) throw new InvalidOperationException("Configure and enable the local test receiver first.");
    var eventId = Guid.NewGuid();
    var machine = new PlantOps.Api.Domain.Machine { Code = "DEMO-WEBHOOK", Name = "Synthetic webhook connectivity test" };
    var alert = new PlantOps.Api.Domain.Alert { Metric = PlantOps.Api.Domain.TelemetryMetric.Temperature, Severity = PlantOps.Api.Domain.AlertSeverity.Warning, ObservedValue = 85, ThresholdValue = 80, Message = "Synthetic connectivity test; no real equipment or user data." };
    var result = await app.Services.GetRequiredService<IWebhookTransport>().SendAsync(eventId, WebhookPayload.Create(eventId, alert, machine, test: true), CancellationToken.None);
    Console.WriteLine(result.Success ? "Webhook connectivity test accepted by the receiver." : "Webhook connectivity test failed: " + result.Error);
    Console.WriteLine("Test event ID: " + eventId);
    Environment.ExitCode = result.Success ? 0 : 1;
    return;
}

// Configure the HTTP request pipeline.

app.UseExceptionHandler();

// Local development uses HTTP without requiring a trusted development certificate.
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

var hasFrontend = File.Exists(Path.Combine(app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot"), "index.html"));
if (hasFrontend)
{
    app.UseDefaultFiles();
    app.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl =
            context.File.Name == "index.html" ? "no-store" :
            context.Context.Request.Path.StartsWithSegments("/assets") ? "public,max-age=31536000,immutable" : "public,max-age=3600"
    });
}

// Route after static files so the SPA fallback does not intercept real JS/CSS assets.
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();

if (hasFrontend)
{
    app.MapFallback("/{*path}", (HttpContext context) =>
    {
        if (Path.HasExtension(context.Request.Path.Value) || context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/health"))
            return Results.NotFound();
        context.Response.Headers.CacheControl = "no-store";
        return Results.File(Path.Combine(app.Environment.WebRootPath!, "index.html"), "text/html");
    }).AllowAnonymous();
}

app.Run();
