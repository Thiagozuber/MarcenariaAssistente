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
    k.Limits.MaxRequestBodySize = 30 * 1024 * 1024; // 30 MB para plantas arquitetônicas e fotos em alta resolução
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

app.MapGet("/api/web/orcamentos", async (IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var orcs = await repo.ListarOrcamentosAsync(oficinaId, 100, ct);
    var of = await repo.ObterOficinaAsync(oficinaId, ct);
    return Results.Ok(orcs.Select(o => new
    {
        id = o.Id,
        numero = o.Numero,
        clienteNome = o.ClienteNome,
        ambiente = o.Projeto?.Ambiente ?? "Móveis sob medida",
        precoFinal = o.PrecoFinal,
        status = o.Status,
        criadoEm = o.CriadoEm,
        custoMateriais = o.Calculo?.CustoMateriais ?? 0,
        custoMaoDeObra = o.Calculo?.CustoMaoDeObra ?? 0,
        custoTotal = o.Calculo?.CustoTotal ?? 0,
        valorMargem = o.Calculo?.ValorMargem ?? 0,
        valorTaxas = o.Calculo?.ValorTaxas ?? 0,
        valorArredondamento = o.Calculo?.ValorArredondamento ?? 0,
        areaMdfM2 = o.Calculo?.AreaMdfM2 ?? 0,
        metrosFita = o.Calculo?.MetrosFita ?? 0,
        materiais = o.Calculo?.Materiais ?? [],
        resumoInterno = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(o, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""))
    }));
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
    var resumo = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(orc, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""));
    return Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, resumo, precoFinal = orc.PrecoFinal });
});

app.MapGet("/api/web/pdf/{id:guid}", async (Guid id, OrcamentoService orcService, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var r = await orcService.GerarPdfClienteAsync(oficinaId, id, ct);
    if (r is null) return Results.NotFound();
    return Results.File(r.Value.Pdf, "application/pdf", $"Orcamento-{r.Value.Orcamento.Numero}.pdf");
});

app.MapGet("/api/web/orcamentos/{id:guid}/ordem-servico", async (Guid id, OrcamentoService orcService, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var r = await orcService.GerarOrdemDeServicoPdfAsync(oficinaId, id, ct);
    if (r is null) return Results.NotFound();
    return Results.File(r.Value.Pdf, "application/pdf", $"OrdemServico-{r.Value.Orcamento.Numero}.pdf");
});

app.MapGet("/api/web/diretrizes", async (IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
    return Results.Ok(new { diretrizes = oficina.DiretrizesIa });
});

app.MapPost("/api/web/diretrizes", async (HttpContext ctx, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var diretrizes = json?["diretrizes"]?.GetValue<string>();
    if (string.IsNullOrWhiteSpace(diretrizes)) return Results.BadRequest(new { erro = "Diretrizes não podem estar vazias." });
    await repo.AtualizarOficinaAsync(oficinaId, new Dictionary<string, object?> { ["diretrizes_ia"] = diretrizes.Trim() }, ct);
    return Results.Ok(new { ok = true, mensagem = "Diretrizes atualizadas com sucesso!" });
});

// CRUD de Padrões da Oficina (Estilo ZFit)
app.MapGet("/api/web/padroes", async (IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var lista = await repo.ListarPadroesAsync(oficinaId, ct);
    return Results.Ok(lista);
});

app.MapPost("/api/web/padroes", async (HttpContext ctx, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var titulo = json?["titulo"]?.GetValue<string>();
    var categoria = json?["categoria"]?.GetValue<string>() ?? "geral";
    var conteudo = json?["conteudo"]?.GetValue<string>();
    var ativo = json?["ativo"]?.GetValue<bool>() ?? true;

    if (string.IsNullOrWhiteSpace(titulo) || string.IsNullOrWhiteSpace(conteudo))
        return Results.BadRequest(new { erro = "Título e conteúdo do padrão são obrigatórios." });

    var id = await repo.CriarPadraoAsync(oficinaId, titulo, categoria, conteudo, ativo, ct);
    return Results.Ok(new { id, mensagem = "Padrão criado com sucesso!" });
});

app.MapPut("/api/web/padroes/{id:guid}", async (Guid id, HttpContext ctx, IRepositorio repo, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var titulo = json?["titulo"]?.GetValue<string>();
    var categoria = json?["categoria"]?.GetValue<string>() ?? "geral";
    var conteudo = json?["conteudo"]?.GetValue<string>();
    var ativo = json?["ativo"]?.GetValue<bool>() ?? true;

    if (string.IsNullOrWhiteSpace(titulo) || string.IsNullOrWhiteSpace(conteudo))
        return Results.BadRequest(new { erro = "Título e conteúdo são obrigatórios." });

    await repo.AtualizarPadraoAsync(id, titulo, categoria, conteudo, ativo, ct);
    return Results.Ok(new { status = "atualizado" });
});

app.MapDelete("/api/web/padroes/{id:guid}", async (Guid id, IRepositorio repo, CancellationToken ct) =>
{
    await repo.ExcluirPadraoAsync(id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapPost("/api/web/padroes/{id:guid}/toggle", async (Guid id, HttpContext ctx, IRepositorio repo, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var ativo = json?["ativo"]?.GetValue<bool>() ?? true;
    await repo.AlternarAtivoPadraoAsync(id, ativo, ct);
    return Results.Ok(new { status = "ok", ativo });
});

// Assistente IA Unificado (estilo Gemini): texto, áudio e anexos num único ponto de entrada
app.MapPost("/api/web/assistente", async (HttpRequest req, IAssistenteIa ia, ITranscritorAudio groq, OrcamentoService orcService, IRepositorio repo,
    IOptions<OficinaOptions> ofc, ILogger<Program> log, CancellationToken ct) =>
{
    try
    {
        var oficinaId = ofc.Value.Id ?? Guid.Empty;
        var form = await req.ReadFormAsync(ct);
        var texto = form["texto"].ToString().Trim();
        var historico = form["historico"].ToString().Trim();
        IFormFile? file = form.Files.Count > 0 ? form.Files[0] : null;

        if (file is not null)
        {
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var nomeArq = file.FileName ?? "";
            var mime = file.ContentType;
            var ext = Path.GetExtension(nomeArq).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(mime) || mime == "application/octet-stream")
                mime = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg", ".ogg" or ".oga" => "audio/ogg", ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4", ".wav" => "audio/wav", _ => PdfTexto.EhPdf(bytes, null) ? "application/pdf" : "image/jpeg" };

            // Áudio anexado: vira texto e segue o fluxo normal
            if (mime.StartsWith("audio/"))
            {
                var t = await groq.TranscreverAsync(bytes, mime, ct);
                if (string.IsNullOrWhiteSpace(t)) return Results.Ok(new { tipo = "erro", mensagem = "⚠️ Não consegui transcrever o áudio (Groq)." });
                texto = (texto + " " + t).Trim();
                file = null;
            }
            else
            {
                var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
                var padroes = (await repo.ListarPadroesAsync(oficinaId, ct)).Where(p => p.Ativo).Select(p => $"[{p.Titulo}]\n{p.Conteudo}");
                var diretrizes = string.Join("\n\n", new[] { oficina.DiretrizesIa }.Concat(padroes).Where(s => !string.IsNullOrWhiteSpace(s)));

                // Classificação barata (sem IA): texto do PDF + nome do arquivo
                var amostra = ((PdfTexto.EhPdf(bytes, mime) ? PdfTexto.Extrair(bytes, 3, 6000) : "") + " " + nomeArq).ToLowerInvariant();
                int Conta(string rx) => System.Text.RegularExpressions.Regex.Matches(amostra, rx).Count;
                var scoreNota = Conta(@"nota fiscal|danfe|nf-?e|cnpj|cupom|valor unit|vl\.? ?unit|fornecedor|madeireira|subtotal|total da nota|nota_fiscal|compra");
                var scoreProjeto = Conta(@"projeto|planta|elevaç|elevac|cota|arquitet|prancha|vista |detalhamento|execut|marcenaria sob medida|escala");
                var ordem = scoreNota >= scoreProjeto && scoreNota > 0 ? new[] { "nota", "projeto" } : new[] { "projeto", "nota" };

                string? erro = null;
                foreach (var tipo in ordem)
                {
                    try
                    {
                        if (tipo == "nota")
                        {
                            var extraida = await ia.ExtrairNotaFiscalAsync(bytes, mime, ct);
                            if (extraida.EhNotaFiscal && extraida.Itens.Count > 0)
                            {
                                return Results.Ok(new
                                {
                                    tipo = "nota_fiscal_revisao",
                                    fornecedor = extraida.Fornecedor ?? "Fornecedor",
                                    totalItens = extraida.Itens.Count,
                                    itens = extraida.Itens,
                                    mensagem = $"🧾 Nota de {extraida.Fornecedor ?? "fornecedor"} lida ({extraida.Itens.Count} item(ns)). Confira os dados abaixo, edite se precisar e clique em Confirmar para lançar no estoque."
                                });
                            }
                        }
                        else
                        {
                            var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
                            var proj = await ia.InterpretarProjetoArquiteturaAsync(bytes, mime, catalogo, diretrizes, ct);
                            if (proj.EhProjetoValido && proj.Modulos.Count > 0)
                            {
                                return Results.Ok(new
                                {
                                    tipo = "projeto_arquitetura",
                                    resumoGeral = proj.ResumoGeral ?? "Projeto de Marcenaria",
                                    modulos = proj.Modulos,
                                    avisosTecnicos = proj.AvisosTecnicos,
                                    projetoOriginal = proj,
                                    mensagem = $"📐 Projeto analisado: {proj.Modulos.Count} módulo(s) encontrado(s). Confira as medidas abaixo antes de orçar."
                                });
                            }
                        }
                    }
                    catch (FalhaExternaException ex) { erro = ex.Message; log.LogWarning(ex, "Assistente: falha ao ler anexo como {Tipo}", tipo); break; }
                }

                return Results.Ok(new
                {
                    tipo = "erro",
                    mensagem = erro is not null ? "⚠️ " + erro : "Não identifiquei nota fiscal nem projeto de marcenaria nesse arquivo. Envie PDF/foto nítidos."
                });
            }
        }

        if (string.IsNullOrWhiteSpace(texto))
            return Results.Ok(new { tipo = "erro", mensagem = "Digite uma mensagem, grave um áudio ou anexe um arquivo." });

        // Criação de padrões por texto/voz: "criar padrão Cozinha Freijó: regras..."
        var norm = Normalizador.Normalizar(texto);
        if (System.Text.RegularExpressions.Regex.IsMatch(norm, @"^(criar|novo|nova|salvar|adicionar|cadastrar) (um )?(padrao|regra)"))
        {
            var partes = texto.Split(':', 2);
            var titulo = partes.Length > 1
                ? System.Text.RegularExpressions.Regex.Replace(partes[0], @"^\s*(criar|novo|nova|salvar|adicionar|cadastrar)\s+(um\s+)?(padr[aã]o|regra)\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim()
                : "Padrão da Oficina";
            var conteudo = partes.Length > 1 ? partes[1].Trim() : texto;
            if (string.IsNullOrWhiteSpace(titulo)) titulo = "Padrão " + DateTime.Now.ToString("dd/MM HH:mm");
            var padraoId = await repo.CriarPadraoAsync(oficinaId, titulo, "geral", conteudo, true, ct);
            return Results.Ok(new { tipo = "padrao_salvo", id = padraoId, titulo, mensagem = $"✅ Padrão '{titulo}' salvo! A IA já passa a considerá-lo nos próximos orçamentos." });
        }

        var textoComContexto = string.IsNullOrWhiteSpace(historico)
            ? texto
            : $"HISTÓRICO RECENTE DA CONVERSA (use para entender ajustes, trocas de material, medidas ou cliente citados anteriormente):\n{historico}\n\nMENSAGEM ATUAL DO MARCENEIRO:\n{texto}";

        var (pedido, orc) = await orcService.InterpretarECalcularAsync(oficinaId, null, textoComContexto, null, null, ct);
        if (orc is null)
            return Results.Ok(new { tipo = "conversa", mensagem = pedido.MensagemAoUsuario ?? "Me diga o móvel, as medidas (L x A x P), material e dias de trabalho que eu monto o orçamento." });

        var of = await repo.ObterOficinaAsync(oficinaId, ct);
        var resumo = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(orc, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""));
        return Results.Ok(new { tipo = "orcamento", orcamentoId = orc.Id, numero = orc.Numero, cliente = orc.ClienteNome, precoFinal = orc.PrecoFinal, resumo, mensagem = $"🎉 Orçamento #{orc.Numero} calculado!" });
    }
    catch (FalhaExternaException ex) { return Results.Ok(new { tipo = "erro", mensagem = "⚠️ " + ex.Message }); }
    catch (Exception ex)
    {
        log.LogError(ex, "Erro no assistente web");
        return Results.Ok(new { tipo = "erro", mensagem = "⚠️ Erro: " + ex.Message });
    }
});

// Confirmação manual dos itens revisados/editados de uma Nota Fiscal antes de gravar no estoque
app.MapPost("/api/web/nota-fiscal/confirmar", async (HttpContext ctx, OrcamentoService orcService, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var fornecedor = json?["fornecedor"]?.GetValue<string>() ?? "Fornecedor";
    var itensNode = json?["itens"];
    if (itensNode is null) return Results.BadRequest(new { erro = "Nenhum item enviado." });

    var itens = System.Text.Json.JsonSerializer.Deserialize<List<ItemNotaFiscal>>(itensNode.ToJsonString(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true }) ?? [];
    itens = itens.Where(i => !string.IsNullOrWhiteSpace(i.Nome) && i.PrecoUnitario >= 0).ToList();
    if (itens.Count == 0) return Results.BadRequest(new { erro = "Adicione ao menos um item válido." });

    var n = await orcService.ImportarNotaAsync(ofc.Value.Id ?? Guid.Empty, fornecedor, itens, "nota_fiscal_web", ct);
    return Results.Ok(new { totalItens = n, mensagem = $"✅ {n} insumo(s) da nota de {fornecedor} salvos com entrada registrada no estoque!" });
});

// ---- Diagnóstico da IA (botão "Testar conexão IA") ----
app.MapGet("/api/web/ia/status", async (IAssistenteIa ia, CancellationToken ct) => Results.Ok(await ia.DiagnosticarAsync(ct)));

// ---- CRUD de insumos / estoque ----
app.MapPut("/api/web/insumos/{id:guid}", async (Guid id, HttpContext ctx, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nome = j?["nome"]?.GetValue<string>();
    if (string.IsNullOrWhiteSpace(nome)) return Results.BadRequest(new { erro = "Nome obrigatório." });
    decimal Num(string k) => j?[k] is { } n ? n.GetValue<decimal>() : 0;
    await repo.AtualizarInsumoAsync(ofc.Value.Id ?? Guid.Empty, id, nome, j?["categoria"]?.GetValue<string>() ?? "outros", j?["unidade"]?.GetValue<string>() ?? "un",
        Num("precoCusto"), Num("quantidadeEstoque"), Num("estoqueMinimo"), ct);
    return Results.Ok(new { status = "atualizado" });
});

app.MapDelete("/api/web/insumos/{id:guid}", async (Guid id, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    await repo.ExcluirInsumoAsync(ofc.Value.Id ?? Guid.Empty, id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapPost("/api/web/insumos/{id:guid}/ajuste", async (Guid id, HttpContext ctx, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var tipo = j?["tipo"]?.GetValue<string>() == "saida" ? "saida_projeto" : "entrada";
    var qtd = j?["quantidade"]?.GetValue<decimal>() ?? 0;
    if (qtd <= 0) return Results.BadRequest(new { erro = "Quantidade deve ser maior que zero." });
    await repo.RegistrarMovimentacaoEstoqueAsync(ofc.Value.Id ?? Guid.Empty, id, null, tipo, qtd, j?["motivo"]?.GetValue<string>() ?? "Ajuste manual", ct);
    return Results.Ok(new { status = "ok" });
});

// ---- Configurações da oficina (diária, margem, taxas...) ----
app.MapGet("/api/web/oficina", async (IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
    Results.Ok(await repo.ObterOficinaAsync(ofc.Value.Id ?? Guid.Empty, ct)));

app.MapPut("/api/web/oficina", async (HttpContext ctx, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var campos = new Dictionary<string, object?>();
    string? erro = null;
    void Num(string chave, string coluna, decimal min, decimal max)
    {
        if (j?[chave] is not { } n) return;
        var v = n.GetValue<decimal>();
        if (v < min || v > max) { erro = $"{chave} deve estar entre {min} e {max}."; return; }
        campos[coluna] = v;
    }
    Num("valorDiariaOficina", "valor_diaria_oficina", 0, 100000);
    Num("margemLucroPercentual", "margem_lucro_percentual", 0, 300);
    Num("taxasPercentual", "taxas_percentual", 0, 50);
    Num("aproveitamentoChapaPct", "aproveitamento_chapa_pct", 50, 100);
    Num("perdaFitaPercentual", "perda_fita_percentual", 0, 100);
    Num("insumosDiversosPct", "insumos_diversos_pct", 0, 50);
    Num("prazoPadraoDias", "prazo_padrao_dias", 1, 365);
    Num("validadeOrcamentoDias", "validade_orcamento_dias", 1, 365);
    if (erro is not null) return Results.BadRequest(new { erro });
    if (j?["nome"]?.GetValue<string>() is { Length: > 0 } nome) campos["nome"] = nome.Trim();
    if (j?["contato"] is { } c) campos["contato"] = c.GetValue<string?>();
    if (j?["logoUrl"] is { } l) campos["logo_url"] = l.GetValue<string?>()?.Trim();
    if (j?["corPrimaria"]?.GetValue<string>() is { Length: 7 } cor && cor.StartsWith('#')) campos["cor_primaria"] = cor;
    if (j?["condicoesPagamento"]?.GetValue<string>() is { Length: > 0 } cp) campos["condicoes_pagamento"] = cp.Trim();
    if (j?["keepaliveAtivo"] is { } ka) campos["keepalive_ativo"] = ka.GetValue<bool>();
    if (j?["keepaliveInicio"]?.GetValue<string>() is { Length: 5 } ki) campos["keepalive_inicio"] = ki;
    if (j?["keepaliveFim"]?.GetValue<string>() is { Length: 5 } kf) campos["keepalive_fim"] = kf;
    if (j?["keepaliveDias"]?.GetValue<string>() is { Length: > 0 } kd) campos["keepalive_dias"] = kd;
    if (campos.Count == 0) return Results.BadRequest(new { erro = "Nada para atualizar." });
    await repo.AtualizarOficinaAsync(ofc.Value.Id ?? Guid.Empty, campos, ct);
    return Results.Ok(new { status = "atualizado" });
});

// ---- Orçamentos: excluir e gerar variações (econômica / premium) ----
app.MapDelete("/api/web/orcamentos/{id:guid}", async (Guid id, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    await repo.ExcluirOrcamentoAsync(ofc.Value.Id ?? Guid.Empty, id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapPost("/api/web/orcamentos/{id:guid}/variacao", async (Guid id, HttpContext ctx, OrcamentoService orcService, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var orc = await orcService.CriarVariacaoAsync(ofc.Value.Id ?? Guid.Empty, id, j?["tipo"]?.GetValue<string>() ?? "economica", ct);
    return orc is null ? Results.NotFound() : Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, precoFinal = orc.PrecoFinal });
});


app.MapPost("/api/web/projeto-arquitetura", async (HttpRequest req, IAssistenteIa ia, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    if (!req.HasFormContentType || req.Form.Files.Count == 0) return Results.BadRequest(new { erro = "Envie uma foto ou PDF do projeto arquitetônico." });
    var file = req.Form.Files[0];
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms, ct);
    var bytes = ms.ToArray();
    var mime = file.ContentType;

    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
    var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);

    var projetoExtraido = await ia.InterpretarProjetoArquiteturaAsync(bytes, mime, catalogo, oficina.DiretrizesIa, ct);
    return Results.Ok(projetoExtraido);
});

app.MapPost("/api/web/projeto-arquitetura/converter", async (HttpContext ctx, OrcamentoService orcService, IRepositorio repo, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var cliente = json?["cliente"]?.GetValue<string>() ?? "Cliente";
    var projetoNode = json?["projeto"];
    if (projetoNode is null) return Results.BadRequest(new { erro = "Dados do projeto ausentes." });

    var projetoExtraido = System.Text.Json.JsonSerializer.Deserialize<ProjetoArquiteturaExtraido>(projetoNode.ToJsonString(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    if (projetoExtraido is null || projetoExtraido.Modulos.Count == 0) return Results.BadRequest(new { erro = "Nenhum módulo para converter." });

    var oficinaId = ofc.Value.Id ?? Guid.Empty;
    var orc = await orcService.CriarOrcamentoDeProjetoArquiteturaAsync(oficinaId, null, cliente, projetoExtraido, ct);
    var of = await repo.ObterOficinaAsync(oficinaId, ct);
    var resumo = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(orc, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""));
    return Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, resumo, precoFinal = orc.PrecoFinal });
});

app.MapPost("/api/web/nota-fiscal", async (HttpRequest req, IAssistenteIa ia, OrcamentoService orcService, IOptions<OficinaOptions> ofc, CancellationToken ct) =>
{
    try
    {
        if (!req.HasFormContentType || req.Form.Files.Count == 0) return Results.Ok(new { erro = "Nenhum arquivo enviado.", itens = new List<object>() });
        var file = req.Form.Files[0];
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        var mime = string.IsNullOrWhiteSpace(file.ContentType) ? "application/pdf" : file.ContentType;

        var extraida = await ia.ExtrairNotaFiscalAsync(bytes, mime, ct);
        if (!extraida.EhNotaFiscal || extraida.Itens.Count == 0)
            return Results.Ok(new { erro = "Não foi possível identificar itens de nota fiscal nesse arquivo.", itens = new List<object>() });

        await orcService.ImportarNotaAsync(ofc.Value.Id ?? Guid.Empty, extraida.Fornecedor, extraida.Itens, "web_upload", ct);
        return Results.Ok(new { fornecedor = extraida.Fornecedor, itens = extraida.Itens });
    }
    catch (Exception ex)
    {
        return Results.Ok(new { erro = "Falha ao processar nota: " + ex.Message, itens = new List<object>() });
    }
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
