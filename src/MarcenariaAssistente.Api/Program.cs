using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using MarcenariaAssistente.Api.Mcp;
using MarcenariaAssistente.Infrastructure;
using MarcenariaAssistente.Infrastructure.Configuracao;
using MarcenariaAssistente.Infrastructure.Telegram;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Render injeta PORT; localmente usa launchSettings.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } porta)
    builder.WebHost.UseUrls($"http://0.0.0.0:{porta}");

builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 1 * 1024 * 1024; // updates do Telegram e chamadas MCP são pequenos
});

if (!builder.Environment.IsDevelopment())
    builder.Logging.ClearProviders().AddJsonConsole(o => o.UseUtcTimestamp = true); // stdout -> painel do Render

var telegramHabilitado = builder.Configuration.GetValue("Telegram:Habilitado", true);
builder.Services.AddMarcenariaInfra(builder.Configuration, telegramHabilitado);
builder.Services.AddProblemDetails();

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear(); // atrás do proxy do Render
    o.KnownProxies.Clear();
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        ctx.Request.Path.StartsWithSegments("/health")
            ? RateLimitPartition.GetNoLimiter("health")
            : RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

var mcpKey = builder.Configuration["Mcp:ApiKey"];
var mcpHabilitado = !string.IsNullOrWhiteSpace(mcpKey) && builder.Configuration.GetValue<Guid?>("Oficina:Id") is not null;
if (mcpHabilitado)
    builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<FerramentasMarcenaria>();

var app = builder.Build();

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
app.UseRateLimiter();

// Keep-alive (UptimeRobot / cron-job.org): barato, sem tocar no banco.
app.MapGet("/health", () => Results.Ok(new { status = "ok", ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }));

if (telegramHabilitado)
{
    app.MapPost(TelegramInicializador.RotaWebhook, (HttpRequest req, TgUpdate update, FilaTelegram fila, IOptions<TelegramOptions> opt) =>
    {
        var recebido = req.Headers["X-Telegram-Bot-Api-Secret-Token"].ToString();
        if (!IguaisTempoConstante(recebido, opt.Value.WebhookSecret)) return Results.Unauthorized();
        fila.Enfileirar(update);
        return Results.Ok();
    });
}

if (mcpHabilitado)
{
    // MCP protegido por Bearer token (comparação em tempo constante).
    app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/mcp"), mcp => mcp.Use(async (ctx, next) =>
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        var token = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : "";
        if (!IguaisTempoConstante(token, mcpKey!)) { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return; }
        await next();
    }));
    app.MapMcp("/mcp");
}

app.Run();

static bool IguaisTempoConstante(string a, string b) =>
    !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

public partial class Program;
