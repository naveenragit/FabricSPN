using FabricSPN.Bot;
using FabricSPN.Services;
using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Integration.AspNet.Core;
using Microsoft.Bot.Connector.Authentication;

var builder = WebApplication.CreateBuilder(args);

// ══════════════════════════════════════════════════════════════════
// Bot Framework configuration
// ──────────────────────────────────────────────────────────────────
// Bot Framework SDK's ConfigurationBotFrameworkAuthentication reads
// MicrosoftAppId/MicrosoftAppPassword/MicrosoftAppType/MicrosoftAppTenantId
// from the ROOT of IConfiguration, but we keep our settings grouped under
// a "Bot" section in appsettings.json. Mirror them up to the root keys
// so the SDK finds them without us subclassing anything.
// ══════════════════════════════════════════════════════════════════
var botSection = builder.Configuration.GetSection("Bot");
foreach (var key in new[] { "MicrosoftAppId", "MicrosoftAppPassword", "MicrosoftAppType", "MicrosoftAppTenantId" })
{
    var value = botSection[key];
    if (!string.IsNullOrEmpty(value))
    {
        builder.Configuration[key] = value;
    }
}

// ══════════════════════════════════════════════════════════════════
// Application services
// ══════════════════════════════════════════════════════════════════

// Foundry options from appsettings.json
builder.Services.Configure<FoundryOptions>(
    builder.Configuration.GetSection(FoundryOptions.SectionName));

// Token provider — acquires Foundry-scoped tokens using the app's own
// identity (service principal or managed identity). Singleton because
// Azure.Identity credentials are thread-safe and cache tokens internally.
builder.Services.AddSingleton<IFoundryTokenProvider, FoundryTokenProvider>();

// Foundry agent service — calls the v2 Responses API
builder.Services.AddScoped<IFoundryAgentService, FoundryAgentService>();

// ══════════════════════════════════════════════════════════════════
// HttpClientFactory — proper socket management
// ══════════════════════════════════════════════════════════════════
builder.Services.AddHttpClient("FoundryAgent", client =>
{
    client.Timeout = TimeSpan.FromSeconds(180);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});

// ══════════════════════════════════════════════════════════════════
// Controllers + JSON
// ══════════════════════════════════════════════════════════════════
builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.PropertyNamingPolicy =
            System.Text.Json.JsonNamingPolicy.CamelCase;
        opts.JsonSerializerOptions.DefaultIgnoreCondition =
            System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// ══════════════════════════════════════════════════════════════════
// Bot Framework DI — CloudAdapter, auth, and our bot implementation
// ══════════════════════════════════════════════════════════════════
builder.Services.AddSingleton<BotFrameworkAuthentication, ConfigurationBotFrameworkAuthentication>();
builder.Services.AddSingleton<IBotFrameworkHttpAdapter>(sp =>
{
    var auth = sp.GetRequiredService<BotFrameworkAuthentication>();
    var logger = sp.GetRequiredService<ILogger<CloudAdapter>>();
    var adapter = new CloudAdapter(auth, logger);
    adapter.OnTurnError = async (turnContext, exception) =>
    {
        logger.LogError(exception, "Bot OnTurnError");
        await turnContext.SendActivityAsync("Sorry, something went wrong on my side.");
    };
    return adapter;
});
builder.Services.AddTransient<IBot, FabricSpnBot>();

// ══════════════════════════════════════════════════════════════════
// CORS — allow any test client during development
// ══════════════════════════════════════════════════════════════════
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
                      ?? ["http://localhost:3000", "http://localhost:5173"];
        policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod();
    });
});

builder.Logging.AddConsole();
builder.Logging.AddDebug();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseCors();
app.MapControllers();

// Simple health probe — handy for App Service / Container Apps liveness checks.
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();
