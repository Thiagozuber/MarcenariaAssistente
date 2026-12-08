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
using MarcenariaAssistente.Infrastructure.Supabase;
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

// Middleware de Autenticação/Tenant
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "/";
    // Rotas públicas e webhooks externos (que possuem autenticação própria por header/secret)
    if (path == "/" ||
        path.StartsWith("/health", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/api/auth/esqueci-senha", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/api/auth/redefinir-senha", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/api/auth/cadastrar-teste", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/api/auth/convite/validar", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/api/auth/cadastrar-convite", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase) ||
        path.Equals(TelegramInicializador.RotaWebhook, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/webhook/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/mcp", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    var auth = ctx.RequestServices.GetRequiredService<AuthService>();
    ctx.Request.Cookies.TryGetValue("sessao", out var token);
    var usuario = auth.ValidarToken(token);

    if (usuario is null || usuario.Id == Guid.Empty || usuario.OficinaId == Guid.Empty)
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await ctx.Response.WriteAsJsonAsync(new { erro = "Sessão inválida ou expirada. Faça login novamente." });
        return;
    }

    if (!await auth.UsuarioEstaAtivoAsync(usuario.Id, ctx.RequestAborted))
    {
        ctx.Response.Cookies.Delete("sessao", new CookieOptions { HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/" });
        ctx.Response.Cookies.Delete("csrf_token", new CookieOptions { HttpOnly = false, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/" });
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await ctx.Response.WriteAsJsonAsync(new { erro = "Sua conta foi desativada pelo administrador." });
        return;
    }

    // Proteção CSRF (Double-Submit Cookie) apenas para rotas mutáveis autenticadas por cookie (/api/web/*)
    var ehMutavel = HttpMethods.IsPost(ctx.Request.Method) || HttpMethods.IsPut(ctx.Request.Method) ||
                    HttpMethods.IsPatch(ctx.Request.Method) || HttpMethods.IsDelete(ctx.Request.Method);
    if (ehMutavel && path.StartsWith("/api/web/", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Request.Cookies.TryGetValue("csrf_token", out var csrfCookie);
        var csrfHeader = ctx.Request.Headers["X-CSRF-Token"].ToString();
        if (string.IsNullOrEmpty(csrfCookie) || !IguaisTempoConstante(csrfCookie, csrfHeader))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { erro = "Validação de segurança (CSRF) falhou. Recarregue a página." });
            return;
        }
    }

    ctx.RequestServices.GetRequiredService<TenantContext>().Usuario = usuario;
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
app.UseRateLimiter();

static void EmitirCookiesSessao(HttpContext ctx, AuthService auth, UsuarioSessao sessao)
{
    var token = auth.AssinarToken(sessao);
    var csrf = auth.GerarTokenCsrf();
    ctx.Response.Cookies.Append("sessao", token, new CookieOptions
    {
        HttpOnly = true,
        Secure = ctx.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        Expires = DateTimeOffset.UtcNow.AddDays(7)
    });
    ctx.Response.Cookies.Append("csrf_token", csrf, new CookieOptions
    {
        HttpOnly = false,
        Secure = ctx.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        Expires = DateTimeOffset.UtcNow.AddDays(7)
    });
}

// Endpoints Auth
app.MapPost("/api/auth/login", async (HttpContext ctx, AuthService auth, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var email = json?["email"]?.GetValue<string>() ?? "";
    var senha = json?["senha"]?.GetValue<string>() ?? "";

    var u = await auth.ValidarCredenciaisAsync(email, senha, ct);
    if (u is null) return Results.Unauthorized();

    EmitirCookiesSessao(ctx, auth, u);
    return Results.Ok(new { u.Id, u.OficinaId, u.Nome, u.Email, u.Papel });
});

// Desativa o cadastro livre de teste em Produção (ASPNETCORE_ENVIRONMENT=Production).
if (!app.Environment.IsProduction())
{
    app.MapPost("/api/auth/cadastrar-teste", async (HttpContext ctx, IRepositorio repo, CancellationToken ct) =>
    {
        var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
        var nome = json?["nome"]?.GetValue<string>() ?? "Usuario Teste";
        var email = json?["email"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "";
        var senha = json?["senha"]?.GetValue<string>() ?? "";

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(senha))
            return Results.BadRequest(new { erro = "Email e senha são obrigatórios." });

        var existente = await repo.ObterUsuarioPorEmailAsync(email, ct);
        if (existente is not null)
            return Results.Conflict(new { erro = "Este e-mail já está cadastrado." });

        var hash = BCrypt.Net.BCrypt.HashPassword(senha, workFactor: 11);
        var u = await repo.CriarUsuarioAsync(
            Guid.Parse("a0000000-0000-0000-0000-000000000001"),
            nome, email, hash, "admin_oficina", ct);

        return Results.Ok(new { id = u.Id, status = "usuario criado" });
    });
}
else
{
    app.MapPost("/api/auth/cadastrar-teste", () =>
        Results.Json(new { erro = "Cadastro de teste desativado em produção. Utilize um código de convite enviado pelo administrador." }, statusCode: StatusCodes.Status404NotFound));
}

// Validação pública de código de convite (para pré-preencher o formulário de cadastro via link ?convite=CODIGO)
app.MapGet("/api/auth/convite/validar", async (string? codigo, IRepositorio repo, CancellationToken ct) =>
{
    var codLimpo = codigo?.Trim().ToUpperInvariant() ?? "";
    if (string.IsNullOrWhiteSpace(codLimpo))
        return Results.BadRequest(new { valido = false, erro = "Informe o código de convite." });

    var convite = await repo.ObterConvitePorCodigoAsync(codLimpo, ct);
    if (convite is null)
        return Results.NotFound(new { valido = false, erro = "Código de convite inválido ou não encontrado." });

    if (convite.Status != "pendente")
        return Results.BadRequest(new { valido = false, erro = convite.Status == "usado" ? "Este convite já foi utilizado." : "Este convite foi revogado pelo administrador." });

    if (convite.ExpiraEm <= DateTimeOffset.UtcNow)
        return Results.BadRequest(new { valido = false, erro = "Este convite expirou. Solicite um novo convite ao administrador." });

    string? nomeOficina = null;
    if (convite.TipoDestino == "mesma_oficina" && convite.OficinaId is { } ofId && ofId != Guid.Empty)
    {
        try { nomeOficina = (await repo.ObterOficinaAsync(ofId, ct)).Nome; } catch { /* ignora falha cosmética */ }
    }

    return Results.Ok(new
    {
        valido = true,
        codigo = convite.Codigo,
        nomeDestinatario = convite.NomeDestinatario,
        emailDestinatario = convite.EmailDestinatario,
        papel = convite.Papel,
        tipoDestino = convite.TipoDestino,
        nomeOficina,
        expiraEm = convite.ExpiraEm
    });
});

// Cadastro restrito exclusivamente por código de convite válido (transacional no Postgres via RPC)
app.MapPost("/api/auth/cadastrar-convite", async (HttpContext ctx, IRepositorio repo, AuthService auth, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var codigo = json?["codigo"]?.GetValue<string>()?.Trim().ToUpperInvariant() ?? "";
    var nome = json?["nome"]?.GetValue<string>()?.Trim() ?? "";
    var email = json?["email"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "";
    var senha = json?["senha"]?.GetValue<string>() ?? "";
    var nomeOficinaNova = json?["nomeOficina"]?.GetValue<string>()?.Trim();

    if (string.IsNullOrWhiteSpace(codigo))
        return Results.BadRequest(new { erro = "O código de convite é obrigatório para realizar o cadastro." });

    if (string.IsNullOrWhiteSpace(nome) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(senha))
        return Results.BadRequest(new { erro = "Nome, e-mail e senha são obrigatórios." });

    if (senha.Length < 6)
        return Results.BadRequest(new { erro = "A senha deve ter pelo menos 6 caracteres." });

    try
    {
        var hash = BCrypt.Net.BCrypt.HashPassword(senha, workFactor: 11);
        var sessao = await repo.CadastrarPorConviteAtomicoAsync(codigo, nome, email, hash, nomeOficinaNova, ct);
        EmitirCookiesSessao(ctx, auth, sessao);

        return Results.Ok(new
        {
            status = "cadastrado",
            usuario = new { sessao.Id, sessao.OficinaId, sessao.Nome, sessao.Email, sessao.Papel }
        });
    }
    catch (ChatOperacaoException ex)
    {
        return Results.Json(new { erro = ex.Message }, statusCode: ex.StatusCode);
    }
});

app.MapPost("/api/auth/logout", (HttpContext ctx) =>
{
    if (ctx.Request.Cookies.TryGetValue("sessao", out var sess) && !string.IsNullOrEmpty(sess) &&
        ctx.Request.Cookies.TryGetValue("csrf_token", out var csrfCookie) && !string.IsNullOrEmpty(csrfCookie))
    {
        var csrfHeader = ctx.Request.Headers["X-CSRF-Token"].ToString();
        if (!IguaisTempoConstante(csrfCookie, csrfHeader))
            return Results.Json(new { erro = "Validação de segurança (CSRF) falhou." }, statusCode: StatusCodes.Status403Forbidden);
    }

    ctx.Response.Cookies.Delete("sessao", new CookieOptions
    {
        HttpOnly = true,
        Secure = ctx.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/"
    });
    ctx.Response.Cookies.Delete("csrf_token", new CookieOptions
    {
        HttpOnly = false,
        Secure = ctx.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/"
    });
    return Results.Ok(new { status = "deslogado" });
});

app.MapGet("/api/auth/me", (HttpContext ctx, AuthService auth, TenantContext tenant) =>
{
    if (tenant.Usuario is null) return Results.Unauthorized();
    if (!ctx.Request.Cookies.TryGetValue("csrf_token", out var csrf) || string.IsNullOrWhiteSpace(csrf))
    {
        ctx.Response.Cookies.Append("csrf_token", auth.GerarTokenCsrf(), new CookieOptions
        {
            HttpOnly = false,
            Secure = ctx.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = DateTimeOffset.UtcNow.AddDays(7)
        });
    }
    return Results.Ok(tenant.Usuario);
});

static string GerarTokenResetSenha()
{
    var bytes = RandomNumberGenerator.GetBytes(32);
    return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

static string HashTokenSha256(string token)
{
    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()));
    return Convert.ToHexString(hash);
}

app.MapPost("/api/auth/esqueci-senha", async (HttpContext ctx, IRepositorio repo, ILogger<Program> log, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var email = json?["email"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "";
    if (string.IsNullOrWhiteSpace(email))
        return Results.BadRequest(new { erro = "Informe seu e-mail cadastrado." });

    var usuario = await repo.ObterUsuarioPorEmailAsync(email, ct);
    if (usuario is { Ativo: true })
    {
        var tokenPuro = GerarTokenResetSenha();
        var tokenHash = HashTokenSha256(tokenPuro);
        var expiraEm = DateTimeOffset.UtcNow.AddHours(1);
        await repo.CriarResetSenhaAsync(usuario.Id, usuario.OficinaId, tokenHash, expiraEm, ct);
        log.LogInformation("Token de redefinição de senha gerado para o usuário {UsuarioId} (expira em {ExpiraEm}).", usuario.Id, expiraEm);
    }

    return Results.Ok(new
    {
        mensagem = "Se o e-mail estiver ativo, a solicitação foi registrada. Peça ao administrador da sua oficina para gerar e enviar o link temporário de redefinição no seu WhatsApp."
    });
});

app.MapPost("/api/auth/redefinir-senha", async (HttpContext ctx, IRepositorio repo, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var token = json?["token"]?.GetValue<string>()?.Trim() ?? "";
    var novaSenha = json?["novaSenha"]?.GetValue<string>() ?? "";

    if (string.IsNullOrWhiteSpace(token))
        return Results.BadRequest(new { erro = "Token de redefinição inválido ou ausente." });

    if (novaSenha.Length < 6)
        return Results.BadRequest(new { erro = "A nova senha deve ter pelo menos 6 caracteres." });

    var tokenHash = HashTokenSha256(token);
    var registro = await repo.ObterResetSenhaPorHashAsync(tokenHash, ct);
    if (registro is null || registro.UsadoEm is not null || registro.ExpiraEm <= DateTimeOffset.UtcNow)
        return Results.BadRequest(new { erro = "Link de redefinição inválido ou expirado. Solicite um novo ao administrador." });

    var consumido = await repo.ConsumirResetSenhaAsync(registro.Id, ct);
    if (!consumido)
        return Results.Conflict(new { erro = "Este link já foi utilizado ou expirou." });

    var novoHash = BCrypt.Net.BCrypt.HashPassword(novaSenha, workFactor: 11);
    await repo.AtualizarSenhaAsync(registro.UsuarioId, novoHash, ct);
    return Results.Ok(new { status = "senha_redefinida", mensagem = "Senha atualizada com sucesso! Faça login com sua nova senha." });
});

// Keep-alive (UptimeRobot / cron-job.org): barato, sem tocar no banco.
app.MapGet("/health", () => Results.Ok(new { status = "ok", ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }));

// Fallback explícito para index.html na raiz
app.MapGet("/", () => Results.Content(File.ReadAllText(Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "index.html")), "text/html"));

// Endpoints da Interface Web (USANDO TenantContext)
app.MapGet("/api/web/insumos", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var insumos = await repo.ListarInsumosAsync(tenant.OficinaId, ct);
    return Results.Ok(insumos);
});

app.MapPost("/api/web/insumos", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nome = json?["nome"]?.GetValue<string>();
    var categoria = json?["categoria"]?.GetValue<string>() ?? "outros";
    var unidade = json?["unidade"]?.GetValue<string>() ?? "un";
    var preco = json?["precoCusto"]?.GetValue<decimal>() ?? json?["preco_custo"]?.GetValue<decimal>() ?? 0;
    var espessura = json?["espessuraMm"]?.GetValue<decimal?>();
    var controlarEstoque = json?["controlarEstoque"]?.GetValue<bool>() ?? true;
    var confirmarDuplicado = json?["confirmarDuplicado"]?.GetValue<bool>() ?? false;

    if (string.IsNullOrWhiteSpace(nome) || preco <= 0)
        return Results.BadRequest(new { erro = "Nome e preço de custo maior que zero são obrigatórios." });

    if (!confirmarDuplicado)
    {
        var existentes = await repo.ListarInsumosAsync(tenant.OficinaId, ct);
        var similares = existentes
            .Where(x => Normalizador.EhSimilarInsumo(nome, categoria, x.Nome, x.Categoria))
            .Take(5)
            .Select(s => new { s.Id, s.Nome, s.Categoria, s.Unidade, s.PrecoCusto, s.QuantidadeEstoque })
            .ToList();

        if (similares.Count > 0)
        {
            return Results.Conflict(new
            {
                erro = "Já existe um insumo parecido cadastrado nesta categoria.",
                similares
            });
        }
    }

    var item = new ItemNotaFiscal
    {
        Nome = nome.Trim(),
        Categoria = categoria,
        Unidade = unidade,
        PrecoUnitario = preco,
        EspessuraMm = espessura,
        Quantidade = 1
    };

    var id = await repo.UpsertInsumoAsync(tenant.OficinaId, item, "Cadastro Manual", "web_manual", ct);
    if (!controlarEstoque)
        await repo.AtualizarEstoqueInsumoAsync(tenant.OficinaId, id, 0, null, ct, controlarEstoque: false);

    return Results.Ok(new { id, status = "salvo" });
});

app.MapPost("/api/web/insumos/audio", async (HttpRequest req, ITranscritorAudio groq, IAssistenteIa ia, AssistenteErpService assistenteErp, TenantContext tenant, CancellationToken ct) =>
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

    // 1. Tenta interpretar como fala natural de compra/movimentação de estoque
    var (_, previaMov) = await assistenteErp.PrepararPreviaMovimentacaoEstoqueAsync(tenant.OficinaId, transcricao, ct);
    if (previaMov is not null)
    {
        return Results.Ok(new
        {
            tipo = "estoque_movimentacao_previa",
            transcricao,
            tipoOperacao = previaMov.TipoOperacao,
            fornecedorOuMotivo = previaMov.FornecedorOuMotivo,
            itens = previaMov.Itens,
            avisos = previaMov.Avisos,
            mensagem = $"🎙️ Áudio lido ({previaMov.Itens.Count} item(ns)). Confira antes de confirmar no estoque."
        });
    }

    // 2. Fallback para extração estruturada estilo nota fiscal
    var extraida = await ia.ExtrairNotaFiscalAsync(Encoding.UTF8.GetBytes(transcricao), "text/plain", ct);
    if (!extraida.EhNotaFiscal || extraida.Itens.Count == 0)
    {
        return Results.Ok(new { tipo = "aviso", transcricao, itens = new List<object>(), aviso = "Áudio transcrito: '" + transcricao + "'. Nenhum preço/item estruturado detectado com precisão." });
    }

    return Results.Ok(new
    {
        tipo = "nota_fiscal_revisao",
        transcricao,
        fornecedor = extraida.Fornecedor ?? "Áudio",
        totalItens = extraida.Itens.Count,
        itens = extraida.Itens,
        mensagem = $"🎙️ Áudio lido ({extraida.Itens.Count} item(ns)). Confira os itens antes de confirmar no estoque."
    });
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

app.MapGet("/api/web/orcamentos", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var orcs = await repo.ListarOrcamentosAsync(tenant.OficinaId, 100, ct);
    var of = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
    var clientes = await repo.ListarClientesAsync(tenant.OficinaId, ct);
    var clientesPorId = clientes.ToDictionary(c => c.Id);
    var clientesPorNorm = clientes.GroupBy(c => c.NomeNormalizado).ToDictionary(g => g.Key, g => g.First());

    return Results.Ok(orcs.Select(o =>
    {
        var fin = OrcamentoService.CalcularFechamentoFinanceiro(o, of);
        Cliente? cli = null;
        if (o.ClienteId is { } cid) clientesPorId.TryGetValue(cid, out cli);
        if (cli is null) clientesPorNorm.TryGetValue(Normalizador.Normalizar(o.ClienteNome), out cli);

        return new
        {
            id = o.Id,
            numero = o.Numero,
            clienteId = cli?.Id ?? o.ClienteId,
            clienteNome = o.ClienteNome,
            clienteWhatsapp = cli?.Whatsapp,
            ambiente = o.Projeto?.Ambiente ?? "Móveis sob medida",
            diasTrabalho = fin.DiasTrabalho,
            prazoEntregaDias = o.Projeto?.PrazoEntregaDias ?? of.PrazoPadraoDias,
            condicoesPagamento = !string.IsNullOrWhiteSpace(o.Projeto?.CondicoesPagamento) ? o.Projeto.CondicoesPagamento : of.CondicoesPagamento,
            condicoesPagamentoPropria = o.Projeto?.CondicoesPagamento,
            sinalPercentual = o.Projeto?.SinalPercentual,
            numeroParcelas = o.Projeto?.NumeroParcelas,
            precoFinal = o.PrecoFinal,
            status = o.Status,
            criadoEm = o.CriadoEm,
            custoMateriais = fin.CustoMateriais,
            custoMaoDeObra = fin.CustoMaoDeObra,
            custoTotal = fin.CustoTotal,
            valorMargem = fin.LucroLiquido,
            valorTaxas = fin.ValorTaxas,
            valorArredondamento = o.Calculo?.ValorArredondamento ?? 0,
            areaMdfM2 = o.Calculo?.AreaMdfM2 ?? 0,
            metrosFita = o.Calculo?.MetrosFita ?? 0,
            materiais = o.Calculo?.Materiais ?? [],
            resumoInterno = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(o, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""))
        };
    }));
});

app.MapPost("/api/web/orcamentos/{id:guid}/status", async (Guid id, HttpContext ctx, OrcamentoService orcService, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var status = json?["status"]?.GetValue<string>() ?? "enviado";
    var forcarSemSaldo = json?["forcarSemSaldo"]?.GetValue<bool>() ?? false;

    try
    {
        var res = await orcService.AlterarStatusAsync(tenant.OficinaId, id, status, ct, forcarSemSaldo);
        if (!res.Ok && res.Codigo == "SALDO_INSUFICIENTE")
        {
            return Results.Conflict(new
            {
                erro = "Saldo insuficiente no estoque para aprovar este orçamento.",
                codigo = "SALDO_INSUFICIENTE",
                faltantes = res.Faltantes
            });
        }
        return Results.Ok(new { status = res.Status, estoqueBaixado = res.EstoqueBaixado, aviso = res.Aviso });
    }
    catch (InvalidOperationException ex)
    {
        return Results.NotFound(new { erro = ex.Message });
    }
});

app.MapGet("/api/web/orcamentos/{id:guid}/madeireira", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var orc = await repo.ObterOrcamentoAsync(tenant.OficinaId, id, ct);
    if (orc is null) return Results.NotFound();
    var of = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
    var texto = Formatacao.GerarPedidoMadeireiraTexto(orc, of);
    return Results.Ok(new { texto });
});

app.MapPost("/api/web/insumos/{id:guid}/estoque", async (Guid id, HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var qtd = json?["quantidade"]?.GetValue<decimal>() ?? 0;
    var minimo = json?["minimo"]?.GetValue<decimal?>();
    var controlarEstoque = json?["controlarEstoque"]?.GetValue<bool?>();
    var registrarEntradaInicial = json?["registrarEntradaInicial"]?.GetValue<bool>() ?? false;

    if (registrarEntradaInicial && qtd > 0)
    {
        await repo.AtualizarEstoqueInsumoAsync(tenant.OficinaId, id, 0m, minimo, ct, controlarEstoque);
        await repo.RegistrarMovimentacaoEstoqueAsync(tenant.OficinaId, id, null, "entrada", qtd, "Saldo inicial no cadastro", ct);
    }
    else
    {
        await repo.AtualizarEstoqueInsumoAsync(tenant.OficinaId, id, qtd, minimo, ct, controlarEstoque);
    }
    return Results.Ok(new { status = "atualizado" });
});

app.MapPost("/api/web/insumos/mesclar", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    if (!Guid.TryParse(json?["principalId"]?.GetValue<string>(), out var principalId) ||
        !Guid.TryParse(json?["duplicadoId"]?.GetValue<string>(), out var duplicadoId))
    {
        return Results.BadRequest(new { erro = "Informe principalId e duplicadoId válidos." });
    }

    try
    {
        await repo.MesclarInsumosAsync(tenant.OficinaId, principalId, duplicadoId, ct);
        return Results.Ok(new { status = "mesclado", mensagem = "Insumos mesclados com sucesso!" });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { erro = ex.Message });
    }
});

app.MapGet("/api/web/estoque/movimentacoes", async (Guid? insumoId, int? limite, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var movs = await repo.ListarMovimentacoesEstoqueAsync(tenant.OficinaId, insumoId, limite ?? 80, ct);
    var insumos = (await repo.ListarInsumosAsync(tenant.OficinaId, ct)).ToDictionary(i => i.Id);
    var orcs = (await repo.ListarOrcamentosAsync(tenant.OficinaId, 100, ct)).ToDictionary(o => o.Id);

    return Results.Ok(movs.Select(m =>
    {
        insumos.TryGetValue(m.InsumoId, out var ins);
        OrcamentoSalvo? orc = null;
        if (m.OrcamentoId is { } oid) orcs.TryGetValue(oid, out orc);
        return new
        {
            id = m.Id,
            insumoId = m.InsumoId,
            insumoNome = ins?.Nome ?? "Insumo removido",
            insumoUnidade = ins?.Unidade ?? "un",
            orcamentoId = m.OrcamentoId,
            orcamentoNumero = orc?.Numero,
            orcamentoCliente = orc?.ClienteNome,
            tipo = m.Tipo,
            quantidade = m.Quantidade,
            quantidadeAnterior = m.QuantidadeAnterior,
            quantidadeAtual = m.QuantidadeAtual,
            motivo = m.Motivo,
            registradoEm = m.RegistradoEm
        };
    }));
});

app.MapGet("/api/web/dashboard", async (IRepositorio repo, TenantContext tenant, ILogger<Program> log, CancellationToken ct) =>
{
    var orcs = await repo.ListarOrcamentosAsync(tenant.OficinaId, 100, ct);
    var insumos = await repo.ListarInsumosAsync(tenant.OficinaId, ct);
    Oficina? oficina = null;
    try
    {
        oficina = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
    }
    catch (Exception ex)
    {
        log.LogWarning(ex, "Não foi possível carregar dados da oficina {OficinaId} para o dashboard.", tenant.OficinaId);
    }

    var ativos = orcs.Where(o => o.Status != "cancelado").ToList();
    var fechamentos = ativos.Select(o => OrcamentoService.CalcularFechamentoFinanceiro(o, oficina)).ToList();
    var totalFaturado = ativos.Sum(o => o.PrecoFinal);
    var lucroEstimado = fechamentos.Sum(f => f.LucroLiquido);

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

app.MapPost("/api/web/orcamento", async (HttpContext ctx, OrcamentoService orcService, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var pedidoTexto = json?["pedido"]?.GetValue<string>();
    if (string.IsNullOrWhiteSpace(pedidoTexto)) return Results.BadRequest(new { erro = "Texto do pedido é obrigatório." });

    var (pedido, orc, avisos) = await orcService.InterpretarECalcularAsync(tenant.OficinaId, tenant.Usuario?.Id, pedidoTexto, null, null, ct);
    if (orc is null) return Results.Ok(new { erro = pedido.MensagemAoUsuario ?? "Não foi possível interpretar o pedido." });

    var of = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
    var resumo = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(orc, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""));
    return Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, resumo, precoFinal = orc.PrecoFinal });
});

app.MapGet("/api/web/pdf/{id:guid}", async (Guid id, bool? inline, HttpContext ctx, OrcamentoService orcService, TenantContext tenant, ILogger<Program> log, CancellationToken ct) =>
{
    try
    {
        var r = await orcService.GerarPdfClienteAsync(tenant.OficinaId, id, ct, marcarComoEnviado: inline != true);
        if (r is null) return Results.NotFound(new { erro = "Orçamento não encontrado ou cancelado." });
        if (inline == true)
        {
            ctx.Response.Headers.ContentDisposition = $"inline; filename=\"Orcamento-{r.Value.Orcamento.Numero}.pdf\"";
            return Results.Bytes(r.Value.Pdf, "application/pdf");
        }
        return Results.File(r.Value.Pdf, "application/pdf", $"Orcamento-{r.Value.Orcamento.Numero}.pdf");
    }
    catch (Exception ex)
    {
        log.LogError(ex, "Erro ao gerar PDF do orçamento {OrcamentoId}", id);
        return Results.Json(new { erro = "Não foi possível gerar o PDF no momento. Verifique os dados da oficina e tente novamente." }, statusCode: StatusCodes.Status500InternalServerError);
    }
});

app.MapGet("/api/web/orcamentos/{id:guid}/ordem-servico", async (Guid id, bool? inline, HttpContext ctx, OrcamentoService orcService, TenantContext tenant, ILogger<Program> log, CancellationToken ct) =>
{
    try
    {
        var r = await orcService.GerarOrdemDeServicoPdfAsync(tenant.OficinaId, id, ct);
        if (r is null) return Results.NotFound(new { erro = "Orçamento não encontrado ou cancelado." });
        if (inline == true)
        {
            ctx.Response.Headers.ContentDisposition = $"inline; filename=\"OrdemServico-{r.Value.Orcamento.Numero}.pdf\"";
            return Results.Bytes(r.Value.Pdf, "application/pdf");
        }
        return Results.File(r.Value.Pdf, "application/pdf", $"OrdemServico-{r.Value.Orcamento.Numero}.pdf");
    }
    catch (Exception ex)
    {
        log.LogError(ex, "Erro ao gerar Ordem de Serviço do orçamento {OrcamentoId}", id);
        return Results.Json(new { erro = "Não foi possível gerar o PDF da Ordem de Serviço no momento." }, statusCode: StatusCodes.Status500InternalServerError);
    }
});

app.MapGet("/api/web/diretrizes", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var oficina = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
    return Results.Ok(new { diretrizes = oficina.DiretrizesIa });
});

app.MapPost("/api/web/diretrizes", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var diretrizes = json?["diretrizes"]?.GetValue<string>();
    if (string.IsNullOrWhiteSpace(diretrizes)) return Results.BadRequest(new { erro = "Diretrizes não podem estar vazias." });
    await repo.AtualizarOficinaAsync(tenant.OficinaId, new Dictionary<string, object?> { ["diretrizes_ia"] = diretrizes.Trim() }, ct);
    return Results.Ok(new { ok = true, mensagem = "Diretrizes atualizadas com sucesso!" });
});

// CRUD de Padrões
app.MapGet("/api/web/padroes", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var lista = await repo.ListarPadroesAsync(tenant.OficinaId, ct);
    return Results.Ok(lista);
});

app.MapPost("/api/web/padroes", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var titulo = json?["titulo"]?.GetValue<string>();
    var categoria = json?["categoria"]?.GetValue<string>() ?? "geral";
    var conteudo = json?["conteudo"]?.GetValue<string>();
    var ativo = json?["ativo"]?.GetValue<bool>() ?? true;
    var confirmarDuplicado = json?["confirmarDuplicado"]?.GetValue<bool>() ?? false;

    if (string.IsNullOrWhiteSpace(titulo) || string.IsNullOrWhiteSpace(conteudo))
        return Results.BadRequest(new { erro = "Título e conteúdo do padrão são obrigatórios." });

    if (!confirmarDuplicado)
    {
        var existentes = await repo.ListarPadroesAsync(tenant.OficinaId, ct);
        var similares = existentes
            .Where(p => Normalizador.EhSimilarPadrao(titulo, p.Titulo))
            .Take(5)
            .Select(p => new { p.Id, p.Titulo, p.Categoria })
            .ToList();

        if (similares.Count > 0)
        {
            return Results.Conflict(new
            {
                erro = "Já existe um padrão construtivo com título parecido.",
                similares
            });
        }
    }

    var id = await repo.CriarPadraoAsync(tenant.OficinaId, titulo, categoria, conteudo, ativo, ct);
    return Results.Ok(new { id, mensagem = "Padrão criado com sucesso!" });
});

app.MapPut("/api/web/padroes/{id:guid}", async (Guid id, HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var titulo = json?["titulo"]?.GetValue<string>();
    var categoria = json?["categoria"]?.GetValue<string>() ?? "geral";
    var conteudo = json?["conteudo"]?.GetValue<string>();
    var ativo = json?["ativo"]?.GetValue<bool>() ?? true;

    if (string.IsNullOrWhiteSpace(titulo) || string.IsNullOrWhiteSpace(conteudo))
        return Results.BadRequest(new { erro = "Título e conteúdo são obrigatórios." });

    await repo.AtualizarPadraoAsync(tenant.OficinaId, id, titulo, categoria, conteudo, ativo, ct);
    return Results.Ok(new { status = "atualizado" });
});

app.MapDelete("/api/web/padroes/{id:guid}", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    await repo.ExcluirPadraoAsync(tenant.OficinaId, id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapPost("/api/web/padroes/{id:guid}/toggle", async (Guid id, HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var ativo = json?["ativo"]?.GetValue<bool>() ?? true;
    await repo.AlternarAtivoPadraoAsync(tenant.OficinaId, id, ativo, ct);
    return Results.Ok(new { status = "ok", ativo });
});

app.MapPost("/api/web/assistente", async (HttpRequest req, IAssistenteIa ia, ITranscritorAudio groq,
    OrcamentoService orcService, AssistenteErpService assistenteErp, IRepositorio repo,
    TenantContext tenant, ILogger<Program> log, CancellationToken ct) =>
{
    try
    {
        var form = await req.ReadFormAsync(ct);
        var texto = form["texto"].ToString().Trim();
        var historico = form["historico"].ToString().Trim();
        string? transcricaoAudio = null;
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

            if (mime.StartsWith("audio/"))
            {
                var t = await groq.TranscreverAsync(bytes, mime, ct);
                if (string.IsNullOrWhiteSpace(t)) return Results.Ok(new { tipo = "erro", mensagem = "⚠️ Não consegui transcrever o áudio (Groq)." });
                transcricaoAudio = t.Trim();
                texto = (texto + " " + transcricaoAudio).Trim();
                file = null;
            }
            else
            {
                var oficina = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
                var padroes = (await repo.ListarPadroesAsync(tenant.OficinaId, ct)).Where(p => p.Ativo).Select(p => $"[{p.Titulo}]\n{p.Conteudo}");
                var diretrizes = string.Join("\n\n", new[] { oficina.DiretrizesIa }.Concat(padroes).Where(s => !string.IsNullOrWhiteSpace(s)));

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
                                var nfId = await repo.SalvarNotaFiscalAsync(tenant.OficinaId, tenant.Usuario?.Id, extraida, ct);
                                return Results.Ok(new
                                {
                                    tipo = "nota_fiscal_revisao",
                                    notaFiscalId = nfId,
                                    fornecedor = extraida.Fornecedor ?? "Fornecedor",
                                    totalItens = extraida.Itens.Count,
                                    itens = extraida.Itens,
                                    mensagem = $"🧾 Nota de {extraida.Fornecedor ?? "fornecedor"} lida ({extraida.Itens.Count} item(ns)). Confira os dados abaixo — posso confirmar e dar entrada no estoque?"
                                });
                            }
                        }
                        else
                        {
                            var catalogo = await repo.ListarInsumosAsync(tenant.OficinaId, ct);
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
                                    mensagem = $"📐 Projeto analisado: {proj.Modulos.Count} módulo(s) encontrado(s). Confira as medidas abaixo antes de gerar o orçamento."
                                });
                            }
                        }
                    }
                    catch (FalhaExternaException ex) { erro = ex.Message; log.LogWarning(ex, "Assistente: falha ao ler anexo como {Tipo}", tipo); break; }
                }

                // Se for imagem de produto/insumo/móvel (não é nota nem planta), analisa como foto de referência
                if (erro is null && mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    var catalogo = await repo.ListarInsumosAsync(tenant.OficinaId, ct);
                    var analiseImg = await ia.AnalisarImagemGeralAsync(bytes, mime, texto, catalogo, ct);
                    return Results.Ok(new { tipo = "conversa", mensagem = analiseImg });
                }

                return Results.Json(new
                {
                    tipo = "erro",
                    erro = erro is not null ? erro : "Não consegui identificar o arquivo como nota fiscal, planta técnica ou foto de marcenaria.",
                    mensagem = erro is not null ? "⚠️ " + erro : "Arquivo não identificado."
                }, statusCode: erro is not null ? StatusCodes.Status502BadGateway : StatusCodes.Status422UnprocessableEntity);
            }
        }

        if (string.IsNullOrWhiteSpace(texto))
            return Results.BadRequest(new { tipo = "erro", erro = "Digite uma pergunta ou pedido para o assistente.", mensagem = "Digite uma pergunta ou pedido para o assistente." });

        // 1. Classificação de intenção (consulta real ao ERP vs movimentação de estoque vs orçamento/conversa)
        var intencao = await assistenteErp.ClassificarIntencaoAsync(texto, historico, ct);

        if (intencao.Intencao == "consulta_erp")
        {
            var (respostaErp, ferramentasUsadas, textoWhatsApp) = await assistenteErp.ResponderConsultaAsync(tenant.OficinaId, texto, historico, intencao, ct);
            return Results.Ok(new
            {
                tipo = "consulta_erp",
                ferramentas = ferramentasUsadas,
                textoWhatsApp,
                transcricao = transcricaoAudio,
                mensagem = respostaErp
            });
        }

        var textoComContexto = string.IsNullOrWhiteSpace(historico) ? texto : $"HISTÓRICO:\n{historico}\n\nMENSAGEM:\n{texto}";

        if (intencao.Intencao == "movimentacao_estoque")
        {
            var (movExtraida, previaMov) = await assistenteErp.PrepararPreviaMovimentacaoEstoqueAsync(tenant.OficinaId, textoComContexto, ct);
            if (previaMov is null)
            {
                return Results.Ok(new
                {
                    tipo = "conversa",
                    transcricao = transcricaoAudio,
                    mensagem = movExtraida.MensagemAoUsuario ?? "Informe qual insumo e a quantidade que deseja dar entrada ou baixa no estoque."
                });
            }

            var msgMov = previaMov.TipoOperacao == "saida"
                ? $"📤 Prévia de BAIXA no estoque ({previaMov.Itens.Count} item(ns)). Confira os saldos abaixo — posso confirmar a baixa?"
                : $"📥 Prévia de ENTRADA no estoque ({previaMov.Itens.Count} item(ns)). Confira os dados abaixo — posso confirmar no estoque?";

            return Results.Ok(new
            {
                tipo = "estoque_movimentacao_previa",
                tipoOperacao = previaMov.TipoOperacao,
                fornecedorOuMotivo = previaMov.FornecedorOuMotivo,
                itens = previaMov.Itens,
                avisos = previaMov.Avisos,
                transcricao = transcricaoAudio,
                mensagem = msgMov
            });
        }

        if (intencao.Intencao == "lancamento_caixa")
        {
            var (cxExtraido, previaCx) = await assistenteErp.PrepararPreviaLancamentoCaixaAsync(tenant.OficinaId, textoComContexto, ct);
            if (previaCx is null)
            {
                return Results.Ok(new
                {
                    tipo = "conversa",
                    transcricao = transcricaoAudio,
                    mensagem = cxExtraido.MensagemAoUsuario ?? "Informe o valor e a descrição para lançar no Caixa (ex.: 'Recebi R$ 900 da Maria Silva no PIX')."
                });
            }

            var msgCx = previaCx.Tipo == "saida"
                ? $"📤 Prévia de SAÍDA no Caixa ({Formatacao.Moeda(previaCx.Valor)}). Confira os dados abaixo — posso lançar?"
                : $"📥 Prévia de ENTRADA no Caixa ({Formatacao.Moeda(previaCx.Valor)}). Confira os dados abaixo — posso lançar?";

            return Results.Ok(new
            {
                tipo = "caixa_lancamento_previa",
                previa = previaCx,
                transcricao = transcricaoAudio,
                mensagem = msgCx
            });
        }

        // 2. Orçamento / Conversa: simula o rascunho com dados reais (sem gravar no banco antes da confirmação!)
        var (pedido, previaOrc) = await orcService.SimularOrcamentoAsync(tenant.OficinaId, textoComContexto, null, null, ct);
        if (previaOrc is null)
        {
            return Results.Ok(new
            {
                tipo = "conversa",
                transcricao = transcricaoAudio,
                mensagem = pedido.MensagemAoUsuario ?? "Posso consultar seu estoque, sua esteira de orçamentos e padrões, ou montar um rascunho de orçamento (informe o móvel e as medidas)."
            });
        }

        return Results.Ok(new
        {
            tipo = "orcamento_previa",
            cliente = previaOrc.Cliente,
            ambiente = previaOrc.Ambiente,
            diasTrabalho = previaOrc.DiasTrabalho,
            precoFinal = previaOrc.PrecoFinal,
            resumo = previaOrc.ResumoTexto,
            avisos = previaOrc.Avisos,
            pedido = previaOrc.Pedido,
            pedidoOriginal = texto,
            transcricao = transcricaoAudio,
            mensagem = $"📋 Prévia do orçamento montada para {previaOrc.Cliente} ({Formatacao.Moeda(previaOrc.PrecoFinal)}). Posso salvar na esteira e liberar o PDF?"
        });
    }
    catch (FalhaExternaException ex)
    {
        log.LogWarning(ex, "Falha externa no assistente");
        return Results.Json(new { tipo = "erro", erro = ex.Message, mensagem = "⚠️ " + ex.Message }, statusCode: StatusCodes.Status502BadGateway);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { tipo = "erro", erro = ex.Message, mensagem = "⚠️ " + ex.Message });
    }
    catch (Exception ex)
    {
        log.LogError(ex, "Erro interno inesperado no assistente");
        return Results.Json(
            new { tipo = "erro", erro = "Ocorreu um erro interno ao processar sua solicitação. Tente novamente.", mensagem = "⚠️ Ocorreu um erro interno ao processar sua solicitação. Tente novamente." },
            statusCode: StatusCodes.Status500InternalServerError);
    }
});

app.MapPost("/api/web/orcamento/confirmar", async (HttpContext ctx, OrcamentoService orcService, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var pedidoNode = json?["pedido"];
    if (pedidoNode is null)
        return Results.BadRequest(new { erro = "Dados do rascunho de orçamento são obrigatórios." });

    var opts = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
    var pedido = System.Text.Json.JsonSerializer.Deserialize<PedidoInterpretado>(pedidoNode.ToJsonString(), opts);
    if (pedido is null || pedido.Modulos.Count == 0)
        return Results.BadRequest(new { erro = "Rascunho de orçamento inválido ou sem módulos." });

    var cliente = json?["cliente"]?.GetValue<string>();
    var diasTrabalho = json?["diasTrabalho"]?.GetValue<decimal?>();
    var pedidoOriginal = json?["pedidoOriginal"]?.GetValue<string>() ?? "";

    var (orc, avisos) = await orcService.ConfirmarOrcamentoPreviaAsync(
        tenant.OficinaId, tenant.Usuario?.Id, cliente, diasTrabalho, pedido, pedidoOriginal, ct);

    var of = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
    var resumo = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(orc, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""));
    var msgFinal = $"🎉 Orçamento #{orc.Numero} salvo na esteira!";
    if (avisos.Count > 0) msgFinal += "\n\n⚠️ Avisos:\n" + string.Join("\n", avisos.Select(a => "• " + a));

    return Results.Ok(new
    {
        orcamentoId = orc.Id,
        numero = orc.Numero,
        cliente = orc.ClienteNome,
        precoFinal = orc.PrecoFinal,
        resumo,
        avisos,
        mensagem = msgFinal
    });
});

app.MapPost("/api/web/estoque/movimentacao/confirmar", async (HttpContext ctx, AssistenteErpService assistenteErp, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var tipoOp = json?["tipoOperacao"]?.GetValue<string>() ?? "entrada";
    var motivo = json?["fornecedorOuMotivo"]?.GetValue<string>();
    var itensNode = json?["itens"];
    if (itensNode is null)
        return Results.BadRequest(new { erro = "Lista de itens é obrigatória." });

    var opts = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
    var itens = System.Text.Json.JsonSerializer.Deserialize<List<ItemMovimentacaoPrevia>>(itensNode.ToJsonString(), opts) ?? [];
    if (itens.Count == 0)
        return Results.BadRequest(new { erro = "Nenhum item válido informado para movimentação." });

    var (total, mensagem) = await assistenteErp.ConfirmarMovimentacaoEstoqueAsync(tenant.OficinaId, tipoOp, motivo, itens, ct);
    return Results.Ok(new { totalItens = total, mensagem });
});

app.MapPost("/api/web/nota-fiscal/confirmar", async (HttpContext ctx, OrcamentoService orcService, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var fornecedor = json?["fornecedor"]?.GetValue<string>() ?? "Fornecedor";
    var itensNode = json?["itens"];
    if (itensNode is null) return Results.BadRequest(new { erro = "Lista de itens é obrigatória." });
    var itens = System.Text.Json.JsonSerializer.Deserialize<List<ItemNotaFiscal>>(itensNode.ToJsonString(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true }) ?? [];

    if (itens.Count == 0)
        return Results.BadRequest(new { erro = "Informe pelo menos um item para importar." });

    foreach (var it in itens)
    {
        if (string.IsNullOrWhiteSpace(it.Nome) || it.Quantidade <= 0 || it.PrecoUnitario < 0)
            return Results.BadRequest(new { erro = $"Item inválido '{it.Nome}': quantidade deve ser > 0 e preço >= 0." });
    }

    var n = await orcService.ImportarNotaAsync(tenant.OficinaId, fornecedor, itens, "web_upload", ct);
    if (Guid.TryParse(json?["notaFiscalId"]?.GetValue<string>(), out var nfId) && nfId != Guid.Empty)
        await repo.AtualizarStatusNotaFiscalAsync(tenant.OficinaId, nfId, "aplicada", ct);

    return Results.Ok(new { totalItens = n, mensagem = $"✅ {n} itens salvos!" });
});

app.MapPost("/api/web/nota-fiscal/{id:guid}/descartar", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    await repo.AtualizarStatusNotaFiscalAsync(tenant.OficinaId, id, "descartada", ct);
    return Results.Ok(new { status = "descartada" });
});

app.MapGet("/api/web/ia/status", async (IAssistenteIa ia, CancellationToken ct) => Results.Ok(await ia.DiagnosticarAsync(ct)));

app.MapPut("/api/web/insumos/{id:guid}", async (Guid id, HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nome = j?["nome"]?.GetValue<string>();
    if (string.IsNullOrWhiteSpace(nome)) return Results.BadRequest();
    decimal Val(string k) => j?[k] is { } n ? n.GetValue<decimal>() : 0;
    var controlarEstoque = j?["controlarEstoque"]?.GetValue<bool>() ?? true;
    await repo.AtualizarInsumoAsync(tenant.OficinaId, id, nome, j?["categoria"]?.GetValue<string>() ?? "outros", j?["unidade"]?.GetValue<string>() ?? "un", Val("precoCusto"), Val("quantidadeEstoque"), Val("estoqueMinimo"), controlarEstoque, ct);
    return Results.Ok(new { status = "atualizado" });
});

app.MapDelete("/api/web/insumos/{id:guid}", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    await repo.ExcluirInsumoAsync(tenant.OficinaId, id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapPost("/api/web/insumos/{id:guid}/ajuste", async (Guid id, HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var tipo = j?["tipo"]?.GetValue<string>() == "saida" ? "saida_projeto" : "entrada";
    var qtd = j?["quantidade"]?.GetValue<decimal>() ?? 0;
    await repo.RegistrarMovimentacaoEstoqueAsync(tenant.OficinaId, id, null, tipo, qtd, j?["motivo"]?.GetValue<string>() ?? "Manual", ct);
    return Results.Ok(new { status = "ok" });
});

app.MapGet("/api/web/oficina", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
    // [FUTURO - Item 2] Expor apenas flags/máscaras de chaves de IA por oficina (nunca o segredo em texto claro).
    Results.Ok(await repo.ObterOficinaAsync(tenant.OficinaId, ct)));

app.MapGet("/api/web/canais/status", (IConfiguration config) =>
{
    var botUser = config["Telegram:BotUsername"]?.Trim().TrimStart('@');
    return Results.Ok(new
    {
        telegramHabilitado,
        telegramBotUsername = string.IsNullOrWhiteSpace(botUser) ? null : botUser,
        mcpHabilitado,
        whatsappWebhookPath = "/webhook/whatsapp"
    });
});

app.MapPut("/api/web/oficina", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var campos = new Dictionary<string, object?>();
    if (j?["nome"]?.GetValue<string>() is { Length: > 0 } nome) campos["nome"] = nome.Trim();
    if (j?["contato"]?.GetValue<string>() is { } contato) campos["contato"] = contato.Trim();
    if (j?["logoUrl"]?.GetValue<string>() is { } logoUrl) campos["logo_url"] = string.IsNullOrWhiteSpace(logoUrl) ? null : logoUrl.Trim();
    if (j?["corPrimaria"]?.GetValue<string>() is { Length: 7 } cor && cor.StartsWith('#')) campos["cor_primaria"] = cor;
    if (j?["valorDiariaOficina"]?.GetValue<decimal>() is { } diaria && diaria >= 0) campos["valor_diaria_oficina"] = diaria;
    if (j?["usarDiasMaoDeObra"]?.GetValue<bool>() is { } usarMo) campos["usar_dias_mao_de_obra"] = usarMo;
    if (j?["margemLucroPercentual"]?.GetValue<decimal>() is { } margem && margem is >= 0 and <= 300) campos["margem_lucro_percentual"] = margem;
    if (j?["taxasPercentual"]?.GetValue<decimal>() is { } taxas && taxas is >= 0 and <= 50) campos["taxas_percentual"] = taxas;
    if (j?["aproveitamentoChapaPct"]?.GetValue<decimal>() is { } aprov && aprov is >= 50 and <= 100) campos["aproveitamento_chapa_pct"] = aprov;
    if (j?["perdaFitaPercentual"]?.GetValue<decimal>() is { } perda && perda is >= 0 and <= 100) campos["perda_fita_percentual"] = perda;
    if (j?["prazoPadraoDias"]?.GetValue<int>() is { } prazo && prazo is >= 1 and <= 365) campos["prazo_padrao_dias"] = prazo;
    if (j?["condicoesPagamento"]?.GetValue<string>() is { Length: > 0 } pag) campos["condicoes_pagamento"] = pag.Trim();
    if (j?["keepaliveAtivo"]?.GetValue<bool>() is { } kaAtivo) campos["keepalive_ativo"] = kaAtivo;
    if (j?["keepaliveInicio"]?.GetValue<string>() is { Length: > 0 } kaIni) campos["keepalive_inicio"] = kaIni.Trim();
    if (j?["keepaliveFim"]?.GetValue<string>() is { Length: > 0 } kaFim) campos["keepalive_fim"] = kaFim.Trim();
    if (j?["keepaliveDias"]?.GetValue<string>() is { Length: > 0 } kaDias) campos["keepalive_dias"] = kaDias.Trim();
    if (campos.Count == 0) return Results.BadRequest(new { erro = "Nenhum parâmetro válido informado." });
    await repo.AtualizarOficinaAsync(tenant.OficinaId, campos, ct);
    return Results.Ok(new { status = "atualizado" });
});

app.MapPut("/api/web/orcamentos/{id:guid}", async (Guid id, HttpContext ctx, OrcamentoService orcService, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var clienteNome = j?["clienteNome"]?.GetValue<string?>();
    var ambiente = j?["ambiente"]?.GetValue<string?>();
    var diasTrabalho = j?["diasTrabalho"]?.GetValue<decimal?>();
    var prazoEntregaDias = j?["prazoEntregaDias"]?.GetValue<int?>();
    var condicoesPagamento = j?["condicoesPagamento"]?.GetValue<string?>();
    var sinalPercentual = j?["sinalPercentual"]?.GetValue<decimal?>();
    var numeroParcelas = j?["numeroParcelas"]?.GetValue<int?>();
    var recalcular = j?["recalcularComCatalogoAtual"]?.GetValue<bool>() ?? true;

    try
    {
        var (orc, avisos) = await orcService.AtualizarRascunhoAsync(
            tenant.OficinaId, id, clienteNome, ambiente, diasTrabalho, prazoEntregaDias,
            condicoesPagamento, sinalPercentual, numeroParcelas, recalcular, ct);
        return Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, precoFinal = orc.PrecoFinal, avisos });
    }
    catch (KeyNotFoundException ex)
    {
        return Results.NotFound(new { erro = ex.Message });
    }
    catch (InvalidOperationException ex)
    {
        return Results.Conflict(new { erro = ex.Message });
    }
});

app.MapDelete("/api/web/orcamentos/{id:guid}", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    await repo.ExcluirOrcamentoAsync(tenant.OficinaId, id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapPost("/api/web/orcamentos/{id:guid}/variacao", async (Guid id, HttpContext ctx, OrcamentoService orcService, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var orc = await orcService.CriarVariacaoAsync(tenant.OficinaId, id, j?["tipo"]?.GetValue<string>() ?? "economica", ct);
    return orc is null ? Results.NotFound() : Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, precoFinal = orc.PrecoFinal });
});

app.MapPost("/api/web/projeto-arquitetura/converter", async (HttpContext ctx, OrcamentoService orcService, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var cliente = json?["cliente"]?.GetValue<string>() ?? "Cliente";
    var projetoNode = json?["projeto"];
    if (projetoNode is null) return Results.BadRequest();
    var projetoExtraido = System.Text.Json.JsonSerializer.Deserialize<ProjetoArquiteturaExtraido>(projetoNode.ToJsonString(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    var orc = await orcService.CriarOrcamentoDeProjetoArquiteturaAsync(tenant.OficinaId, tenant.Usuario?.Id, cliente, projetoExtraido!, ct);
    var of = await repo.ObterOficinaAsync(tenant.OficinaId, ct);
    var resumo = System.Net.WebUtility.HtmlDecode(Formatacao.ResumoInterno(orc, of).Replace("<b>", "").Replace("</b>", "").Replace("<i>", "").Replace("</i>", ""));
    return Results.Ok(new { orcamentoId = orc.Id, numero = orc.Numero, resumo, precoFinal = orc.PrecoFinal });
});

app.MapPost("/api/web/chat/nova-conversa", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (tenant.Usuario is not { } u) return Results.Unauthorized();

    var titulo = "Nova conversa";
    if (ctx.Request.ContentLength is > 0 && ctx.Request.HasJsonContentType())
    {
        var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
        if (json?["titulo"]?.GetValue<string>() is { Length: > 0 } t)
            titulo = t.Trim();
    }

    var conv = await repo.CriarConversaAsync(tenant.OficinaId, u.Id, titulo, ct);
    return Results.Ok(new
    {
        conversaId = conv.Id,
        id = conv.Id,
        titulo = conv.Titulo,
        status = conv.Status,
        limiteMensagens = conv.LimiteMensagens,
        totalMensagens = conv.TotalMensagens,
        criadoEm = conv.CriadoEm,
        atualizadoEm = conv.AtualizadoEm
    });
});

app.MapGet("/api/web/chat/conversas", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (tenant.Usuario is not { } u) return Results.Unauthorized();
    var conversas = await repo.ListarConversasAsync(tenant.OficinaId, u.Id, ct);
    return Results.Ok(conversas);
});

app.MapPost("/api/web/chat/fechar-conversa", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (tenant.Usuario is not { } u) return Results.Unauthorized();
    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    if (!Guid.TryParse(json?["conversaId"]?.GetValue<string>(), out var conversaId) || conversaId == Guid.Empty)
        return Results.BadRequest(new { erro = "ID da conversa é obrigatório." });

    var fechado = await repo.FecharConversaAsync(tenant.OficinaId, u.Id, conversaId, ct);
    if (!fechado)
        return Results.NotFound(new { erro = "Conversa não encontrada para este usuário e oficina." });

    return Results.Ok(new { status = "encerrada", conversaId });
});

app.MapDelete("/api/web/chat/conversas/{conversaId:guid}", async (Guid conversaId, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (tenant.Usuario is not { } u) return Results.Unauthorized();
    if (conversaId == Guid.Empty)
        return Results.BadRequest(new { erro = "ID da conversa é obrigatório." });

    var excluido = await repo.ExcluirConversaAsync(tenant.OficinaId, u.Id, conversaId, ct);
    if (!excluido)
        return Results.NotFound(new { erro = "Conversa não encontrada para este usuário e oficina." });

    return Results.Ok(new { status = "excluida", conversaId });
});

app.MapPost("/api/web/chat/mensagem", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, ILogger<Program> log, CancellationToken ct) =>
{
    if (tenant.Usuario is not { } u) return Results.Unauthorized();

    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    if (!Guid.TryParse(json?["conversaId"]?.GetValue<string>(), out var conversaId) || conversaId == Guid.Empty)
        return Results.BadRequest(new { erro = "ID da conversa é obrigatório.", codigo = "CONVERSA_INVALIDA" });

    var conteudo = json?["conteudo"]?.GetValue<string>() ?? "";
    var role = json?["role"]?.GetValue<string>() ?? "user";

    Guid? orcamentoId = null;
    if (json?["orcamentoId"]?.GetValue<string>() is { Length: > 0 } orcStr)
    {
        if (!Guid.TryParse(orcStr, out var parsedOrc))
            return Results.BadRequest(new { erro = "orcamentoId inválido.", codigo = "ORCAMENTO_INVALIDO" });
        orcamentoId = parsedOrc;
    }

    try
    {
        var (mensagem, conversa) = await repo.RegistrarMensagemAsync(
            oficinaId: tenant.OficinaId,
            usuarioId: u.Id,
            conversaId: conversaId,
            role: role,
            conteudo: conteudo,
            orcamentoId: orcamentoId,
            ct: ct);

        return Results.Ok(new { status = "registrado", mensagem, conversa });
    }
    catch (ChatOperacaoException ex)
    {
        log.LogInformation("Bloqueio esperado ao registrar mensagem na conversa {ConversaId}: {Codigo} ({Status})", conversaId, ex.Codigo, ex.StatusCode);
        return Results.Json(new { erro = ex.Message, codigo = ex.Codigo }, statusCode: ex.StatusCode);
    }
});

app.MapGet("/api/web/chat/mensagens/{conversaId:guid}", async (Guid conversaId, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (tenant.Usuario is not { } u) return Results.Unauthorized();
    if (conversaId == Guid.Empty)
        return Results.BadRequest(new { erro = "ID da conversa inválido." });

    var mensagens = await repo.ListarMensagensConversaAsync(tenant.OficinaId, u.Id, conversaId, ct);
    if (mensagens is null)
        return Results.NotFound(new { erro = "Conversa não encontrada para este usuário e oficina." });

    return Results.Ok(mensagens);
});

// ---------------- Administração de Convites & Usuários (apenas admin_oficina / admin_master / super_admin) ----------------
static bool EhAdmin(TenantContext tenant) =>
    tenant.Usuario is { Papel: "admin_oficina" or "admin_master" or "super_admin" };

static bool EhSuperAdmin(TenantContext tenant) =>
    tenant.Usuario is { Papel: "super_admin" or "admin_master" };

app.MapGet("/api/web/superadmin/oficinas", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (!EhSuperAdmin(tenant))
        return Results.Json(new { erro = "Acesso restrito ao Super Admin." }, statusCode: StatusCodes.Status403Forbidden);

    var oficinas = await repo.ListarTodasOficinasAsync(ct);
    return Results.Ok(oficinas);
});

static string GerarCodigoConvite()
{
    const string alfabeto = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // sem 0/O/1/I para evitar confusão de leitura
    Span<char> parte1 = stackalloc char[4];
    Span<char> parte2 = stackalloc char[4];
    for (int i = 0; i < 4; i++)
    {
        parte1[i] = alfabeto[RandomNumberGenerator.GetInt32(alfabeto.Length)];
        parte2[i] = alfabeto[RandomNumberGenerator.GetInt32(alfabeto.Length)];
    }
    return $"MARC-{new string(parte1)}-{new string(parte2)}";
}

app.MapGet("/api/web/admin/convites", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (!EhAdmin(tenant))
        return Results.Json(new { erro = "Apenas administradores podem gerenciar convites." }, statusCode: StatusCodes.Status403Forbidden);

    var convites = await repo.ListarConvitesAsync(tenant.OficinaId, ct);
    var usuarios = await repo.ListarUsuariosOficinaAsync(tenant.OficinaId, ct);

    return Results.Ok(new
    {
        convites = convites.Select(c => new
        {
            id = c.Id,
            codigo = c.Codigo,
            nomeDestinatario = c.NomeDestinatario,
            emailDestinatario = c.EmailDestinatario,
            papel = c.Papel,
            tipoDestino = c.TipoDestino,
            status = c.Status == "pendente" && c.ExpiraEm <= DateTimeOffset.UtcNow ? "expirado" : c.Status,
            expiraEm = c.ExpiraEm,
            usadoEm = c.UsadoEm,
            criadoEm = c.CriadoEm
        }),
        usuarios = usuarios.Select(u => new
        {
            id = u.Id,
            nome = u.Nome,
            email = u.Email,
            papel = u.Papel,
            ativo = u.Ativo,
            criadoEm = u.CriadoEm
        })
    });
});

app.MapPost("/api/web/admin/convites", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (!EhAdmin(tenant) || tenant.Usuario is not { } admin)
        return Results.Json(new { erro = "Apenas administradores podem gerar convites." }, statusCode: StatusCodes.Status403Forbidden);

    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nomeDest = json?["nomeDestinatario"]?.GetValue<string>()?.Trim();
    var emailDest = json?["emailDestinatario"]?.GetValue<string>()?.Trim().ToLowerInvariant();
    var papel = json?["papel"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "operador";
    var tipoDestino = json?["tipoDestino"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "mesma_oficina";
    var validadeDias = Math.Clamp(json?["validadeDias"]?.GetValue<int>() ?? 7, 1, 30);

    if (tipoDestino is not ("mesma_oficina" or "nova_oficina"))
        tipoDestino = "mesma_oficina";

    if (tipoDestino == "nova_oficina" && !EhSuperAdmin(tenant))
        return Results.Json(new { erro = "Apenas o Super Admin pode emitir convites para criar novas oficinas." }, statusCode: StatusCodes.Status403Forbidden);

    if (papel is not ("admin_oficina" or "operador"))
        papel = "operador";

    if (tipoDestino == "nova_oficina")
        papel = "admin_oficina";

    string codigo = "";
    for (int tentativa = 0; tentativa < 5; tentativa++)
    {
        var candidato = GerarCodigoConvite();
        if (await repo.ObterConvitePorCodigoAsync(candidato, ct) is null)
        {
            codigo = candidato;
            break;
        }
    }
    if (string.IsNullOrEmpty(codigo))
        return Results.Json(new { erro = "Não foi possível gerar um código único. Tente novamente." }, statusCode: StatusCodes.Status500InternalServerError);

    var expiraEm = DateTimeOffset.UtcNow.AddDays(validadeDias);
    var criado = await repo.CriarConviteAsync(
        tenant.OficinaId, admin.Id, codigo, nomeDest, emailDest, papel, tipoDestino, expiraEm, ct);

    var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    var linkConvite = $"{origin}/?convite={Uri.EscapeDataString(criado.Codigo)}";

    return Results.Ok(new
    {
        id = criado.Id,
        codigo = criado.Codigo,
        link = linkConvite,
        nomeDestinatario = criado.NomeDestinatario,
        emailDestinatario = criado.EmailDestinatario,
        papel = criado.Papel,
        tipoDestino = criado.TipoDestino,
        status = criado.Status,
        expiraEm = criado.ExpiraEm,
        criadoEm = criado.CriadoEm
    });
});

app.MapDelete("/api/web/admin/convites/{id:guid}", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (!EhAdmin(tenant))
        return Results.Json(new { erro = "Apenas administradores podem revogar convites." }, statusCode: StatusCodes.Status403Forbidden);

    var revogado = await repo.RevogarConviteAsync(tenant.OficinaId, id, ct);
    if (!revogado)
        return Results.NotFound(new { erro = "Convite pendente não encontrado." });

    return Results.Ok(new { status = "revogado", id });
});

// ---------------- Clientes & Caixa (Fase 3) ----------------

static bool StatusOrcamentoAprovado(string? status) =>
    status is "aprovado" or "em_producao" or "pronto" or "entregue";

app.MapGet("/api/web/clientes", async (IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var clientes = await repo.ListarClientesAsync(tenant.OficinaId, ct);
    var orcs = await repo.ListarOrcamentosAsync(tenant.OficinaId, 100, ct);
    var caixa = await repo.ListarCaixaAsync(tenant.OficinaId, null, null, "entrada", 500, ct);

    var entradasPorOrc = caixa
        .Where(m => m.OrcamentoId.HasValue)
        .GroupBy(m => m.OrcamentoId!.Value)
        .ToDictionary(g => g.Key, g => g.Sum(x => x.Valor));

    var entradasDiretasPorCliente = caixa
        .Where(m => !m.OrcamentoId.HasValue && m.ClienteId.HasValue)
        .GroupBy(m => m.ClienteId!.Value)
        .ToDictionary(g => g.Key, g => g.Sum(x => x.Valor));

    return Results.Ok(clientes.Select(c =>
    {
        var orcsCli = orcs.Where(o =>
            o.ClienteId == c.Id ||
            (!o.ClienteId.HasValue && Normalizador.Normalizar(o.ClienteNome) == c.NomeNormalizado)).ToList();

        var aprovados = orcsCli.Where(o => StatusOrcamentoAprovado(o.Status)).ToList();
        var totalAprovado = aprovados.Sum(o => o.PrecoFinal);
        var recebidoOrcs = aprovados.Sum(o => entradasPorOrc.GetValueOrDefault(o.Id, 0m));
        var recebidoDireto = entradasDiretasPorCliente.GetValueOrDefault(c.Id, 0m);
        var valorRecebido = Math.Round(recebidoOrcs + recebidoDireto, 2);
        var faltaReceber = Math.Max(0m, Math.Round(totalAprovado - valorRecebido, 2));

        return new
        {
            id = c.Id,
            nome = c.Nome,
            whatsapp = c.Whatsapp,
            email = c.Email,
            endereco = c.Endereco,
            observacoes = c.Observacoes,
            totalOrcamentos = orcsCli.Count,
            totalAprovados = aprovados.Count,
            valorAprovado = Math.Round(totalAprovado, 2),
            valorRecebido,
            faltaReceber,
            criadoEm = c.CriadoEm
        };
    }));
});

app.MapGet("/api/web/clientes/{id:guid}/historico", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var cliente = await repo.ObterClienteAsync(tenant.OficinaId, id, ct);
    if (cliente is null) return Results.NotFound(new { erro = "Cliente não encontrado." });

    var orcs = (await repo.ListarOrcamentosAsync(tenant.OficinaId, 100, ct))
        .Where(o => o.ClienteId == cliente.Id || (!o.ClienteId.HasValue && Normalizador.Normalizar(o.ClienteNome) == cliente.NomeNormalizado))
        .ToList();

    var caixa = await repo.ListarCaixaAsync(tenant.OficinaId, null, null, null, 500, ct);
    var orcIds = orcs.Select(o => o.Id).ToHashSet();
    var movsCliente = caixa.Where(m => m.ClienteId == cliente.Id || (m.OrcamentoId.HasValue && orcIds.Contains(m.OrcamentoId.Value))).ToList();

    var entradasPorOrc = movsCliente
        .Where(m => m.Tipo == "entrada" && m.OrcamentoId.HasValue)
        .GroupBy(m => m.OrcamentoId!.Value)
        .ToDictionary(g => g.Key, g => g.Sum(x => x.Valor));

    return Results.Ok(new
    {
        cliente,
        orcamentos = orcs.Select(o =>
        {
            var recebido = entradasPorOrc.GetValueOrDefault(o.Id, 0m);
            var falta = StatusOrcamentoAprovado(o.Status) ? Math.Max(0m, o.PrecoFinal - recebido) : 0m;
            return new
            {
                id = o.Id,
                numero = o.Numero,
                ambiente = o.Projeto?.Ambiente ?? "Móveis sob medida",
                precoFinal = o.PrecoFinal,
                status = o.Status,
                valorRecebido = Math.Round(recebido, 2),
                faltaReceber = Math.Round(falta, 2),
                criadoEm = o.CriadoEm
            };
        }),
        pagamentos = movsCliente
    });
});

app.MapPost("/api/web/clientes", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nome = j?["nome"]?.GetValue<string>()?.Trim() ?? "";
    if (string.IsNullOrWhiteSpace(nome))
        return Results.BadRequest(new { erro = "O nome do cliente é obrigatório." });

    var norm = Normalizador.Normalizar(nome);
    var existentes = await repo.ListarClientesAsync(tenant.OficinaId, ct);
    if (existentes.Any(c => c.NomeNormalizado == norm))
        return Results.Conflict(new { erro = $"Já existe um cliente cadastrado com o nome '{nome}'." });

    var criado = await repo.CriarClienteAsync(
        tenant.OficinaId,
        nome,
        j?["whatsapp"]?.GetValue<string>(),
        j?["email"]?.GetValue<string>(),
        j?["endereco"]?.GetValue<string>(),
        j?["observacoes"]?.GetValue<string>(),
        ct);

    return Results.Ok(criado);
});

app.MapPut("/api/web/clientes/{id:guid}", async (Guid id, HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var nome = j?["nome"]?.GetValue<string>()?.Trim() ?? "";
    if (string.IsNullOrWhiteSpace(nome))
        return Results.BadRequest(new { erro = "O nome do cliente é obrigatório." });

    var norm = Normalizador.Normalizar(nome);
    var existentes = await repo.ListarClientesAsync(tenant.OficinaId, ct);
    if (existentes.Any(c => c.Id != id && c.NomeNormalizado == norm))
        return Results.Conflict(new { erro = $"Já existe outro cliente cadastrado com o nome '{nome}'." });

    await repo.AtualizarClienteAsync(
        tenant.OficinaId, id, nome,
        j?["whatsapp"]?.GetValue<string>(),
        j?["email"]?.GetValue<string>(),
        j?["endereco"]?.GetValue<string>(),
        j?["observacoes"]?.GetValue<string>(),
        ct);

    return Results.Ok(new { status = "atualizado" });
});

app.MapDelete("/api/web/clientes/{id:guid}", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    await repo.ExcluirClienteAsync(tenant.OficinaId, id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapGet("/api/web/caixa", async (string? mes, string? tipo, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var hojeBr = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)).DateTime);
    var inicio = new DateOnly(hojeBr.Year, hojeBr.Month, 1);
    if (!string.IsNullOrWhiteSpace(mes) && DateOnly.TryParse(mes.Trim() + "-01", out var mesParsed))
        inicio = new DateOnly(mesParsed.Year, mesParsed.Month, 1);
    var fim = inicio.AddMonths(1).AddDays(-1);

    var movsMes = await repo.ListarCaixaAsync(tenant.OficinaId, inicio, fim, tipo, 500, ct);
    var movsTodasEntradas = await repo.ListarCaixaAsync(tenant.OficinaId, null, null, "entrada", 500, ct);
    var orcs = await repo.ListarOrcamentosAsync(tenant.OficinaId, 100, ct);
    var clientes = await repo.ListarClientesAsync(tenant.OficinaId, ct);

    var orcsPorId = orcs.ToDictionary(o => o.Id);
    var clientesPorId = clientes.ToDictionary(c => c.Id);

    var entradasMes = movsMes.Where(m => m.Tipo == "entrada").Sum(m => m.Valor);
    var saidasMes = movsMes.Where(m => m.Tipo == "saida").Sum(m => m.Valor);
    var despesasMaterialMes = movsMes.Where(m => m.Tipo == "saida" && m.Categoria == "material").Sum(m => m.Valor);

    var entradasPorOrc = movsTodasEntradas
        .Where(m => m.OrcamentoId.HasValue)
        .GroupBy(m => m.OrcamentoId!.Value)
        .ToDictionary(g => g.Key, g => g.Sum(x => x.Valor));

    var aReceber = orcs
        .Where(o => StatusOrcamentoAprovado(o.Status))
        .Select(o =>
        {
            var recebido = entradasPorOrc.GetValueOrDefault(o.Id, 0m);
            var falta = Math.Max(0m, Math.Round(o.PrecoFinal - recebido, 2));
            return new
            {
                orcamentoId = o.Id,
                numero = o.Numero,
                clienteId = o.ClienteId,
                clienteNome = o.ClienteNome,
                ambiente = o.Projeto?.Ambiente ?? "Móveis sob medida",
                status = o.Status,
                valorTotal = Math.Round(o.PrecoFinal, 2),
                valorRecebido = Math.Round(recebido, 2),
                faltaReceber = falta
            };
        })
        .OrderByDescending(x => x.faltaReceber > 0)
        .ThenByDescending(x => x.numero)
        .ToList();

    return Results.Ok(new
    {
        mesReferencia = $"{inicio:yyyy-MM}",
        resumoMes = new
        {
            entradas = Math.Round(entradasMes, 2),
            saidas = Math.Round(saidasMes, 2),
            despesasMaterial = Math.Round(despesasMaterialMes, 2),
            saldo = Math.Round(entradasMes - saidasMes, 2),
            totalAReceber = Math.Round(aReceber.Sum(x => x.faltaReceber), 2)
        },
        movimentacoes = movsMes.Select(m =>
        {
            OrcamentoSalvo? orc = null;
            if (m.OrcamentoId is { } oid) orcsPorId.TryGetValue(oid, out orc);
            Cliente? cli = null;
            if (m.ClienteId is { } cid) clientesPorId.TryGetValue(cid, out cli);
            return new
            {
                id = m.Id,
                tipo = m.Tipo,
                categoria = m.Categoria,
                formaPagamento = m.FormaPagamento,
                descricao = m.Descricao,
                valor = m.Valor,
                dataMovimentacao = m.DataMovimentacao.ToString("yyyy-MM-dd"),
                orcamentoId = m.OrcamentoId,
                orcamentoNumero = orc?.Numero,
                clienteId = m.ClienteId,
                clienteNome = cli?.Nome ?? orc?.ClienteNome
            };
        }),
        aReceberPorOrcamento = aReceber
    });
});

app.MapPost("/api/web/caixa", async (HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    var j = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var tipo = j?["tipo"]?.GetValue<string>() ?? "entrada";
    var categoria = j?["categoria"]?.GetValue<string>() ?? "outros";
    var formaPagamento = j?["formaPagamento"]?.GetValue<string>() ?? "pix";
    var descricao = j?["descricao"]?.GetValue<string>()?.Trim() ?? "";
    var valor = j?["valor"]?.GetValue<decimal>() ?? 0m;

    if (valor <= 0 || string.IsNullOrWhiteSpace(descricao))
        return Results.BadRequest(new { erro = "Descrição e valor maior que zero são obrigatórios." });

    Guid? orcamentoId = Guid.TryParse(j?["orcamentoId"]?.GetValue<string>(), out var oid) && oid != Guid.Empty ? oid : null;
    Guid? clienteId = Guid.TryParse(j?["clienteId"]?.GetValue<string>(), out var cid) && cid != Guid.Empty ? cid : null;

    if (orcamentoId.HasValue && !clienteId.HasValue)
    {
        var orc = await repo.ObterOrcamentoAsync(tenant.OficinaId, orcamentoId.Value, ct);
        clienteId = orc?.ClienteId;
    }

    var parcelas = Math.Clamp(j?["parcelas"]?.GetValue<int>() ?? 1, 1, 24);
    var dataMov = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)).DateTime);
    if (j?["dataMovimentacao"]?.GetValue<string>() is { Length: > 0 } dtStr && DateOnly.TryParse(dtStr, out var dtParsed))
        dataMov = dtParsed;

    if (parcelas == 1)
    {
        var criada = await repo.CriarMovimentacaoCaixaAsync(
            tenant.OficinaId, orcamentoId, clienteId, tipo, categoria, formaPagamento, descricao, valor, dataMov, ct);
        return Results.Ok(criada);
    }

    var valorBase = Math.Round(valor / parcelas, 2, MidpointRounding.AwayFromZero);
    var criadas = new List<CaixaMovimentacao>(parcelas);
    for (var i = 0; i < parcelas; i++)
    {
        var valorParcela = i == parcelas - 1
            ? Math.Round(valor - valorBase * (parcelas - 1), 2, MidpointRounding.AwayFromZero)
            : valorBase;
        var descParcela = $"{descricao} ({i + 1}/{parcelas})";
        var criada = await repo.CriarMovimentacaoCaixaAsync(
            tenant.OficinaId, orcamentoId, clienteId, tipo, categoria, formaPagamento, descParcela, valorParcela, dataMov.AddMonths(i), ct);
        criadas.Add(criada);
    }

    return Results.Ok(new { status = "criado", quantidade = criadas.Count, movimentacoes = criadas });
});

app.MapDelete("/api/web/caixa/{id:guid}", async (Guid id, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    await repo.ExcluirMovimentacaoCaixaAsync(tenant.OficinaId, id, ct);
    return Results.Ok(new { status = "excluido" });
});

app.MapPost("/api/web/caixa/confirmar", async (HttpContext ctx, AssistenteErpService assistenteErp, TenantContext tenant, CancellationToken ct) =>
{
    var opts = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
    var previa = await ctx.Request.ReadFromJsonAsync<PreviaLancamentoCaixa>(opts, ct);
    if (previa is null || previa.Valor <= 0 || string.IsNullOrWhiteSpace(previa.Descricao))
        return Results.BadRequest(new { erro = "Descrição e valor maior que zero são obrigatórios para lançar no Caixa." });

    var (id, mensagem) = await assistenteErp.ConfirmarLancamentoCaixaAsync(tenant.OficinaId, previa, ct);
    return Results.Ok(new { id, mensagem });
});

app.MapPost("/api/web/admin/usuarios/{id:guid}/ativo", async (Guid id, HttpContext ctx, IRepositorio repo, AuthService auth, TenantContext tenant, CancellationToken ct) =>
{
    if (!EhAdmin(tenant) || tenant.Usuario is not { } admin)
        return Results.Json(new { erro = "Apenas administradores podem alterar o status de usuários." }, statusCode: StatusCodes.Status403Forbidden);

    if (id == admin.Id)
        return Results.BadRequest(new { erro = "Você não pode desativar sua própria conta." });

    var alvo = await repo.ObterUsuarioPorIdAsync(id, ct);
    if (alvo is null || (!EhSuperAdmin(tenant) && alvo.OficinaId != tenant.OficinaId))
        return Results.NotFound(new { erro = "Usuário não encontrado nesta oficina." });

    if (!EhSuperAdmin(tenant) && alvo.Papel is "super_admin" or "admin_master")
        return Results.Json(new { erro = "Você não tem permissão para alterar este usuário." }, statusCode: StatusCodes.Status403Forbidden);

    var json = await ctx.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct);
    var ativo = json?["ativo"]?.GetValue<bool>() ?? true;

    await repo.AtualizarAtivoAsync(alvo.OficinaId, id, ativo, ct);
    auth.InvalidarCacheUsuario(id);
    return Results.Ok(new { status = "atualizado", id, ativo });
});

app.MapPost("/api/web/admin/usuarios/{id:guid}/reset-senha", async (Guid id, HttpContext ctx, IRepositorio repo, TenantContext tenant, CancellationToken ct) =>
{
    if (!EhAdmin(tenant))
        return Results.Json(new { erro = "Apenas administradores podem gerar links de redefinição de senha." }, statusCode: StatusCodes.Status403Forbidden);

    var alvo = await repo.ObterUsuarioPorIdAsync(id, ct);
    if (alvo is null)
        return Results.NotFound(new { erro = "Usuário não encontrado." });

    if (!EhSuperAdmin(tenant) && alvo.OficinaId != tenant.OficinaId)
        return Results.Json(new { erro = "Você só pode redefinir senhas de usuários da sua própria oficina." }, statusCode: StatusCodes.Status403Forbidden);

    if (!EhSuperAdmin(tenant) && alvo.Papel is "super_admin" or "admin_master")
        return Results.Json(new { erro = "Você não tem permissão para redefinir a senha deste usuário." }, statusCode: StatusCodes.Status403Forbidden);

    var tokenPuro = GerarTokenResetSenha();
    var tokenHash = HashTokenSha256(tokenPuro);
    var expiraEm = DateTimeOffset.UtcNow.AddHours(1);
    await repo.CriarResetSenhaAsync(alvo.Id, alvo.OficinaId, tokenHash, expiraEm, ct);

    var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    var linkReset = $"{origin}/?reset={Uri.EscapeDataString(tokenPuro)}";

    return Results.Ok(new
    {
        link = linkReset,
        expiraEm,
        nome = alvo.Nome,
        email = alvo.Email
    });
});

// WhatsApp Dual-API (Meta Cloud API oficial + Evolution API) - opcional no startup
app.MapGet("/webhook/whatsapp", (HttpRequest req, IConfiguration config) =>
{
    var verifyTokenEsperado = config["WhatsApp:VerifyToken"] ?? Environment.GetEnvironmentVariable("WHATSAPP_VERIFY_TOKEN");
    if (string.IsNullOrWhiteSpace(verifyTokenEsperado))
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    var mode = req.Query["hub.mode"].ToString();
    var token = req.Query["hub.verify_token"].ToString();
    var challenge = req.Query["hub.challenge"].ToString();

    if (mode == "subscribe" && IguaisTempoConstante(token, verifyTokenEsperado))
        return Results.Text(challenge, "text/plain");

    return Results.StatusCode(StatusCodes.Status403Forbidden);
});

app.MapPost("/webhook/whatsapp", async (HttpRequest req, IConfiguration config, ConversaService conversa, CancellationToken ct) =>
{
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms, ct);
    var rawBytes = ms.ToArray();
    if (rawBytes.Length == 0) return Results.BadRequest(new { erro = "Payload vazio." });

    string? sender = null;
    string? text = null;

    var sigMeta = req.Headers["X-Hub-Signature-256"].ToString();
    if (!string.IsNullOrWhiteSpace(sigMeta))
    {
        // Modo 1: API Oficial Meta Cloud API (validação HMAC SHA-256)
        var appSecret = config["WhatsApp:AppSecret"] ?? Environment.GetEnvironmentVariable("WHATSAPP_APP_SECRET");
        if (string.IsNullOrWhiteSpace(appSecret))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(appSecret));
        var esperado = "sha256=" + Convert.ToHexStringLower(hmac.ComputeHash(rawBytes));
        if (!IguaisTempoConstante(sigMeta.Trim().ToLowerInvariant(), esperado))
            return Results.Unauthorized();

        var doc = System.Text.Json.Nodes.JsonNode.Parse(rawBytes);
        var msgNode = doc?["entry"]?[0]?["changes"]?[0]?["value"]?["messages"]?[0];
        sender = msgNode?["from"]?.GetValue<string>();
        text = msgNode?["text"]?["body"]?.GetValue<string>();
    }
    else
    {
        // Modo 2: Evolution API / Webhook padrão (validação por apikey ou X-Webhook-Secret)
        var secretEsperado = config["WhatsApp:WebhookSecret"] ?? Environment.GetEnvironmentVariable("WHATSAPP_WEBHOOK_SECRET");
        if (string.IsNullOrWhiteSpace(secretEsperado))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var recebido = req.Headers["X-Webhook-Secret"].ToString();
        if (string.IsNullOrWhiteSpace(recebido))
            recebido = req.Headers["apikey"].ToString();

        if (!IguaisTempoConstante(recebido, secretEsperado))
            return Results.Unauthorized();

        var doc = System.Text.Json.Nodes.JsonNode.Parse(rawBytes);
        var remoteJid = doc?["data"]?["key"]?["remoteJid"]?.GetValue<string>();
        sender = !string.IsNullOrWhiteSpace(remoteJid)
            ? remoteJid.Split('@')[0]
            : doc?["sender"]?.GetValue<string>();
        text = doc?["data"]?["message"]?["conversation"]?.GetValue<string>()
            ?? doc?["data"]?["message"]?["extendedTextMessage"]?["text"]?.GetValue<string>()
            ?? doc?["text"]?.GetValue<string>();
    }

    if (string.IsNullOrWhiteSpace(sender) || string.IsNullOrWhiteSpace(text))
        return Results.Ok(new { status = "ignorado" });

    var respostas = await conversa.ProcessarAsync(
        new MensagemEntrada { Canal = "whatsapp", ChatId = sender, RemetenteId = sender, Texto = text }, ct);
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
    app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/mcp"), mcp => mcp.Use(async (ctx, next) =>
    {
        var authHeader = ctx.Request.Headers.Authorization.ToString();
        var token = authHeader.StartsWith("Bearer ") ? authHeader[7..] : "";
        if (!IguaisTempoConstante(token, mcpKey!)) { ctx.Response.StatusCode = 401; return; }
        await next();
    }));
    app.MapMcp("/mcp");
}

// Bootstrap opcional do primeiro Super Admin via variáveis de ambiente
using (var scope = app.Services.CreateScope())
{
    var cfg = scope.ServiceProvider.GetRequiredService<IConfiguration>();
    var bootEmail = (cfg["Bootstrap:SuperAdminEmail"] ?? Environment.GetEnvironmentVariable("BOOTSTRAP_SUPERADMIN_EMAIL"))?.Trim().ToLowerInvariant();
    var bootPass = cfg["Bootstrap:SuperAdminPassword"] ?? Environment.GetEnvironmentVariable("BOOTSTRAP_SUPERADMIN_PASSWORD");
    var bootNome = (cfg["Bootstrap:SuperAdminNome"] ?? Environment.GetEnvironmentVariable("BOOTSTRAP_SUPERADMIN_NOME"))?.Trim();
    if (!string.IsNullOrWhiteSpace(bootEmail) && !string.IsNullOrWhiteSpace(bootPass) && bootPass.Length >= 6)
    {
        try
        {
            var repoBoot = scope.ServiceProvider.GetRequiredService<IRepositorio>();
            if (!await repoBoot.ExisteSuperAdminAsync(CancellationToken.None))
            {
                var oficinaBoot = await repoBoot.CriarOficinaAsync("Administração SaaS", null, CancellationToken.None);
                var hashBoot = BCrypt.Net.BCrypt.HashPassword(bootPass, workFactor: 11);
                await repoBoot.CriarUsuarioAsync(
                    oficinaBoot.Id,
                    string.IsNullOrWhiteSpace(bootNome) ? "Super Admin" : bootNome,
                    bootEmail, hashBoot, "super_admin", CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Bootstrap de Super Admin ignorado no startup.");
        }
    }
}

app.Run();

static bool IguaisTempoConstante(string a, string b) =>
    !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

public partial class Program;
