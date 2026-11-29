using PbiOps.Server.Hosting;
using System.Reflection;
using System.Text.Json.Serialization;
using PbiOps.Core.Fleet;
using PbiOps.Data;
using PbiOps.PowerBi;
using PbiOps.PowerBi.Http;
using PbiOps.Server;
using PbiOps.Server.Alerts;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Server.Changes;
using PbiOps.Server.Mcp;
using PbiOps.Server.Webhooks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddFleetData();

// Registered before anything else that starts with the host, so the database exists and is
// up to date before the session keys are read from it.
// The build writes the OpenAPI document by starting this app without a database.
var isWritingOpenApiDocument = Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
if (!isWritingOpenApiDocument)
{
    builder.Services.AddHostedService<DatabaseInitializer>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<SyncService>());
    builder.Services.AddHostedService(provider => provider.GetRequiredService<PlanService>());
    builder.Services.AddHostedService<WebhookService>();
    builder.Services.AddHostedService<AlertService>();
}

// The mail server, for alerts sent by email.
builder.Services.AddSingleton(new SmtpOptions(
    builder.Configuration["Email:Smtp:Host"],
    builder.Configuration.GetValue("Email:Smtp:Port", 587),
    builder.Configuration["Email:Smtp:Username"],
    builder.Configuration["Email:Smtp:Password"],
    builder.Configuration["Email:Smtp:From"],
    builder.Configuration["Email:Smtp:Security"] ?? "StartTls"));
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();

// Where events are delivered to, and how often the sender looks for what is due.
var webhookOptions = new WebhookOptions(
    builder.Configuration.GetValue("Webhooks:AllowHttp", false),
    builder.Configuration.GetValue("Webhooks:AllowLoopback", false),
    TimeSpan.FromMilliseconds(Math.Clamp(builder.Configuration.GetValue("Webhooks:PollMilliseconds", 5000), 50, 60_000)));
builder.Services.AddSingleton(webhookOptions);
builder.Services.AddSingleton(WebhookTransport.Create(webhookOptions));
builder.Services.AddScoped<WebhookSender>();

// Alerts: messages to Teams or by email when something goes wrong. PublicUrl lets them link to the page that shows more.
builder.Services.AddSingleton(new AlertOptions(
    AlertOptions.ParsePublicUrl(builder.Configuration["PublicUrl"]),
    TimeSpan.FromMilliseconds(Math.Clamp(builder.Configuration.GetValue("Alerts:PollMilliseconds", 5000), 50, 60_000))));
builder.Services.AddScoped<AlertSender>();

builder.Services.AddFleetHealth();
var metricsOptions = PbiOps.Server.Hosting.MetricsOptions.Read(builder.Configuration);
builder.Services.AddSingleton(metricsOptions);
builder.Services.AddSingleton<PbiOps.Server.Hosting.FleetMetrics>();
builder.Services.AddSingleton<SyncService>();
builder.Services.AddSingleton<PlanService>();
builder.Services.AddSingleton(WriteOptions.Read(builder.Configuration));
builder.Services.AddSingleton<RealWrites>();
builder.Services.AddSingleton<RightsService>();
builder.Services.AddScoped<ReleaseReviewService>();
builder.Services.AddScoped<PlanStarter>();
builder.Services.AddSingleton<PbiOps.Core.Changes.IFleetWriterFactory, FleetWriterFactory>();
builder.Services.AddSingleton<PbiOps.Core.Hosting.IHostActionsFactory, HostActionsFactory>();
builder.Services.AddFleetAuth(builder.Configuration);
// The Azure CLI sign-in can be turned off where it must never be used: PowerBi__AzureCli__Enabled=false.
builder.Services.AddSingleton(builder.Configuration.GetValue("PowerBi:AzureCli:Enabled", true)
    ? new AzureCliSignIn()
    : AzureCliSignIn.Disabled);
// A service principal or a managed identity given to the server in its configuration: nothing is stored for these.
builder.Services.AddSingleton(new IdentityOptions(
    Guid.TryParse(builder.Configuration["PowerBi:ServicePrincipal:TenantId"], out var principalTenant)
        && Guid.TryParse(builder.Configuration["PowerBi:ServicePrincipal:ClientId"], out var principalClient)
        && builder.Configuration["PowerBi:ServicePrincipal:ClientSecret"] is { Length: > 0 } principalSecret
        ? new ConfiguredServicePrincipal(principalTenant, principalClient, principalSecret)
        : null,
    builder.Configuration.GetValue("PowerBi:ManagedIdentity:Enabled", false),
    Guid.TryParse(builder.Configuration["PowerBi:ManagedIdentity:ClientId"], out var identityClient) ? identityClient : null));
builder.Services.AddSingleton<IIdentitySignIn, IdentitySignIn>();
builder.Services.AddSingleton<ConnectionSecrets>();
builder.Services.AddSingleton<ConnectionCredentials>();
builder.Services.AddSingleton(new MicrosoftHttpOptions
{
    // Development can record one snapshot of real answers and replay it instead of calling Microsoft again.
    SnapshotMode = builder.Configuration.GetValue("PowerBi:Snapshot:Mode", SnapshotMode.Off),
    SnapshotDirectory = builder.Configuration["PowerBi:Snapshot:Directory"],
});
builder.Services.AddSingleton<IFleetReaderFactory, FleetReaderFactory>();

// The way in for somebody's own AI, signed in to with an API key. Mcp__Enabled=false leaves it out.
var mcpEnabled = McpServices.Enabled(builder.Configuration);
if (mcpEnabled) builder.Services.AddFleetMcp();

// Enums travel as their names, so the API contract reads "ReadOnly", not 0. Numbers are refused.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    // Numbers are numbers: "5" is not accepted for 5, and the API contract says integer, not integer-or-text.
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});

builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "PBI-Ops API";
    document.Info.Version = "v1";
    return Task.CompletedTask;
}));

var app = builder.Build();

// Said once at start, so nobody has to guess what this server may do to Power BI.
app.Logger.LogInformation(
    app.Services.GetRequiredService<RealWrites>().Ceiling switch
    {
        WriteMode.Off => "Writes__Mode is Off: this server only reads Power BI, whatever a connection is set to.",
        WriteMode.ManagedOnly => "Writes__Mode is ManagedOnly: this server changes only workspaces PBI-Ops created, whatever a connection is set to.",
        _ => "This server can change Power BI where a connection's owner allows it, by applying a plan. Start it with Writes__Mode=Off to make it read-only.",
    });

// The built admin UI, when present (container image). In development Vite serves it.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseTenant();
app.UseAuditLog();
app.UseAuthorization();
app.UseViewerGate();
app.UseRateLimiter();

// Every endpoint needs a signed-in operator unless it is marked anonymous here or where it is mapped.
app.MapOpenApi().AllowAnonymous();
app.MapStatusEndpoints();
app.MapTenantEndpoints();
app.MapHealthEndpoints();
app.MapMetricsEndpoint(metricsOptions);
app.MapAuthEndpoints();
app.MapInstallationEndpoints();
app.MapConnectionEndpoints();
app.MapSyncEndpoints();
app.MapRequestEndpoints();
app.MapCustomerEndpoints();
app.MapFleetEndpoints();
app.MapCatalogEndpoints();
app.MapPackEndpoints();
app.MapFleetWideEndpoints();
app.MapFindingsEndpoints();
app.MapPlanEndpoints();
app.MapReleaseEndpoints();
app.MapOperatorEndpoints();
app.MapAuditEndpoints();
app.MapApiKeyEndpoints();
app.MapHostApiEndpoints();
app.MapWebhookEndpoints();
app.MapAlertEndpoints();
app.MapUsageEndpoints();
app.MapSubscriptionEndpoints();
app.MapPromoteEndpoints();
if (mcpEnabled) app.MapFleetMcp();

// Unknown paths open the admin UI, which routes them itself. Unknown API paths stay a plain 404.
app.MapFallback("/api/{**path}", () => Results.NotFound()).AllowAnonymous();
app.MapFallback("/openapi/{**path}", () => Results.NotFound()).AllowAnonymous();
app.MapFallbackToFile("index.html").AllowAnonymous();

await app.RunAsync();

public partial class Program;
