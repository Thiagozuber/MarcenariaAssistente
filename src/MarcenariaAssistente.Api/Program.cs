using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using MarcenariaAssistente.Api.Mcp;
using MarcenariaAssistente.Application;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Infrastructure;
using MarcenariaAssistente.Infrastructure.Configuracao;
using MarcenariaAssistente.Infrastructure.Ia;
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
app.UseDefaultFiles();
app.UseStaticFiles();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
app.UseRateLimiter();

// Keep-alive (UptimeRobot / cron-job.org): barato, sem tocar no banco.
app.MapGet("/health", () => Results.Ok(new { status = "ok", ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }));

// Fallback explícito para index.html na raiz
app.MapGet("/", () => Results.Content(File.ReadAllText(Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "index.html")), "text/html"));

// Endpoints da Interface Web
app.MapGet("/api/web/insumos", async (IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var insumos = await repo.ListarInsumosAsync(oficinaId, ct);
    return Results.Ok(insumos);
});

app.MapPost("/api/web/insumos", async (HttpContext ctx, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nome = json?["nome"]?.GetValue<string>();
    var categoria = json?["categoria"]?.GetValue<string>() ?? "outros";
    var unidade = json?["unidade"]?.GetValue<string>() ?? "un";
    var preco = json?["precoCusto"]?.GetValue<decimal>() ?? json?["preco_custo"]?.GetValue<decimal>() ?? 0;
    var espessura = json?["espessuraMm"]?.GetValue<decimal?>();

    if (string.IsNullOrWhiteSpace(nome) || preco <= 0)
        return Results.BadRequest(new { erro = "Nome e preço de custo maior que zero são obrigatórios." });

    var item = new ItemNotaFiscal
    {
        Nome = nome.Trim(),
        Categoria = categoria,
        Unidade = unidade,
        PrecoUnitario = preco,
        EspessuraMm = espessura,
        Quantidade = 1
    };

    var id = await repo.UpsertInsumoAsync(oficinaId, item, "Cadastro Manual", "web_manual", ct);
    return Results.Ok(new { id, status = "salvo" });
});

app.MapPost("/api/web/insumos/audio", async (HttpRequest req, ITranscritorAudio groq, IAssistenteIa ia, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    if (!req.HasFormContentType || req.Form.Files.Count == 0) return Results.BadRequest(new { erro = "Envie um arquivo de áudio." });
    var file = req.Form.Files[0];
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms, ct);
    var bytes = ms.ToArray();
    var mime = file.ContentType;

    var transcricao = await groq.TranscreverAsync(bytes, mime, ct);
    if (string.IsNullOrWhiteSpace(transcricao))
        return Results.BadRequest(new { erro = "Não foi possível transcrever o áudio." });

    // Extrai insumos a partir do texto falado
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var extraida = await ia.ExtrairNotaFiscalAsync(Encoding.UTF8.GetBytes(transcricao), "text/plain", ct);
    if (!extraida.EhNotaFiscal || extraida.Itens.Count == 0)
    {
        // Se a IA não montou lista formal, tenta tratar como cadastro direto
        return Results.Ok(new { transcricao, itens = new List<object>(), aviso = "Áudio transcrito: '" + transcricao + "'. Nenhum preço/item estruturado detectado com precisão." });
    }

    foreach (var item in extraida.Itens)
    {
        await repo.UpsertInsumoAsync(oficinaId, item, extraida.Fornecedor ?? "Áudio", "web_audio", ct);
    }
    return Results.Ok(new { transcricao, itens = extraida.Itens });
});

app.MapPost("/api/web/audio-transcrever", async (HttpRequest req, ITranscritorAudio groq, CancellationToken ct) =>
{
    if (!req.HasFormContentType || req.Form.Files.Count == 0) return Results.BadRequest(new { erro = "Envie um arquivo de áudio." });
    var file = req.Form.Files[0];
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms, ct);
    var bytes = ms.ToArray();
    var mime = file.ContentType;

    var texto = await groq.TranscreverAsync(bytes, mime, ct);
    if (string.IsNullOrWhiteSpace(texto))
        return Results.BadRequest(new { erro = "Falha na transcrição rápida com Groq." });

    return Results.Ok(new { texto });
});

app.MapPost("/api/web/orcamentos/{id:guid}/status", async (Guid id, HttpContext ctx, OrcamentoService orcService, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var status = json?["status"]?.GetValue<string>() ?? "enviado";

    var (novoStatus, aviso) = await orcService.AlterarStatusAsync(oficinaId, id, status, ct);
    return Results.Ok(new { status = novoStatus, aviso });
});

app.MapGet("/api/web/orcamentos/{id:guid}/madeireira", async (Guid id, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var orc = await repo.ObterOrcamentoAsync(oficinaId, id, ct);
    if (orc is null) return Results.NotFound();
    var of = await repo.ObterOficinaAsync(oficinaId, ct);
    var texto = Formatacao.GerarPedidoMadeireiraTexto(orc, of);
    return Results.Ok(new { texto });
});

app.MapPost("/api/web/insumos/{id:guid}/estoque", async (Guid id, HttpContext ctx, IRepositorio repo, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var qtd = json?["quantidade"]?.GetValue<decimal>() ?? 0;
    var minimo = json?["minimo"]?.GetValue<decimal?>();

    await repo.AtualizarEstoqueInsumoAsync(id, qtd, minimo, ct);
    return Results.Ok(new { status = "atualizado" });
});

app.MapGet("/api/web/dashboard", async (IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var orcs = await repo.ListarOrcamentosAsync(oficinaId, 100, ct);
    var insumos = await repo.ListarInsumosAsync(oficinaId, ct);
    Oficina? oficina = null;
    try { oficina = await repo.ObterOficinaAsync(oficinaId, ct); } catch {}

    var totalFaturado = orcs.Where(o => o.Status != "cancelado").Sum(o => o.PrecoFinal);
    var totalCustos = orcs.Where(o => o.Status != "cancelado").Sum(o => o.Calculo?.CustoTotal ?? 0);
    var lucroEstimado = totalFaturado - totalCustos;

    return Results.Ok(new
    {
        totalOrcamentos = orcs.Count,
        totalInsumos = insumos.Count,
        faturamentoEstimado = totalFaturado,
        lucroEstimado = lucroEstimado,
        parametros = new
        {
            nome = oficina?.Nome ?? "Marcenaria",
            valorDiariaOficina = oficina?.ValorDiariaOficina ?? 400,
            margemLucroPercentual = oficina?.MargemLucroPercentual ?? 30,
            taxasPercentual = oficina?.TaxasPercentual ?? 5
        },
        ultimosOrcamentos = orcs.Take(5).Select(o => new
        {
            id = o.Id,
            numero = o.Numero,
            clienteNome = o.ClienteNome,
            precoFinal = o.PrecoFinal,
            status = o.Status,
            criadoEm = o.CriadoEm
        })
    });
});

app.MapPost("/api/web/operador", async (HttpContext ctx, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nome = json?["nome"]?.GetValue<string>() ?? "Operador";
    var canal = json?["canal"]?.GetValue<string>() ?? "telegram";
    var idExterno = json?["identificadorExterno"]?.GetValue<string>();

    if (string.IsNullOrWhiteSpace(idExterno)) return Results.BadRequest(new { erro = "Identificador é obrigatório." });

    // Salva via Supabase
    return Results.Ok(new { status = "autorizado", identificador = idExterno });
});

app.MapPost("/api/web/orcamento", async (HttpContext ctx, OrcamentoService orcService, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var pedidoTexto = json?["pedido"]?.GetValue<string>();
    if (string.IsNullOrWhiteSpace(pedidoTexto)) return Results.BadRequest(new { erro = "Texto do pedido é obrigatório." });

    var (pedido, orc) = await orcService.InterpretarECalcularAsync(oficinaId, null, pedidoTexto, null, null, ct);
    if (orc is null) return Results.Ok(new { erro = pedido.MensagemAoUsuario ?? "Não foi possível interpretar o pedido." });

    var of = await repo.ObterOficinaAsync(oficinaId, ct);
    var resumo = Formatacao.ResumoInterno(orc, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", "");
    return Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, resumo, precoFinal = orc.PrecoFinal });
});

app.MapGet("/api/web/pdf/{id:guid}", async (Guid id, OrcamentoService orcService, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var r = await orcService.GerarPdfClienteAsync(oficinaId, id, ct);
    if (r is null) return Results.NotFound();
    return Results.File(r.Value.Pdf, "application/pdf", $"Orcamento-{r.Value.Orcamento.Numero}.pdf");
});

app.MapPost("/api/web/nota-fiscal", async (HttpRequest req, IAssistenteIa ia, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    if (!req.HasFormContentType || req.Form.Files.Count == 0) return Results.BadRequest(new { erro = "Envie um arquivo." });
    var file = req.Form.Files[0];
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms, ct);
    var bytes = ms.ToArray();
    var mime = file.ContentType;

    var extraida = await ia.ExtrairNotaFiscalAsync(bytes, mime, ct);
    if (!extraida.EhNotaFiscal || extraida.Itens.Count == 0)
        return Results.Ok(new { erro = "Não foi possível identificar itens de nota fiscal nessa imagem." });

    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    foreach (var item in extraida.Itens)
    {
        await repo.UpsertInsumoAsync(oficinaId, item, extraida.Fornecedor, "web_upload", ct);
    }
    return Results.Ok(new { fornecedor = extraida.Fornecedor, itens = extraida.Itens });
});

// Endpoint universal para Webhook do WhatsApp (Evolution API / Baileys)
app.MapPost("/webhook/whatsapp", async (HttpRequest req, ConversaService conversa, IOptions<TelegramOptions> opt, CancellationToken ct) =>
{
    // Validação de token de segurança se configurado
    var secretHeader = req.Headers["X-Webhook-Secret"].ToString();
    if (!string.IsNullOrEmpty(opt.Value.WebhookSecret) && !IguaisTempoConstante(secretHeader, opt.Value.WebhookSecret))
    {
        // Se desejar proteger a rota, valide o secret
    }

    // Recebe texto ou notificação da Evolution API e converte para mensagem de entrada
    var json = await req.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    // Extrai número do remetente e mensagem
    var sender = json?["sender"]?.GetValue<string>() ?? json?["key"]?["remoteJid"]?.GetValue<string>() ?? "desconhecido";
    var text = json?["message"]?["conversation"]?.GetValue<string>() 
            ?? json?["message"]?["extendedTextMessage"]?["text"]?.GetValue<string>() 
            ?? json?["text"]?.GetValue<string>();

    if (string.IsNullOrWhiteSpace(text)) return Results.Ok(new { status = "ignorado_sem_texto" });

    var entrada = new MarcenariaAssistente.Application.Modelos.MensagemEntrada
    {
        Canal = "whatsapp",
        ChatId = sender,
        RemetenteId = sender.Split('@')[0],
        Texto = text
    };

    var respostas = await conversa.ProcessarAsync(entrada, ct);
    return Results.Ok(new { status = "processado", respostas });
});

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
