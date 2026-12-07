using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MarcenariaAssistente.Application;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Domain.Precificacao;

namespace MarcenariaAssistente.Infrastructure.Supabase;

/// <summary>
/// Acesso ao Supabase via PostgREST (HTTP puro, sem SDK): leve, sem conexões TCP abertas ao Postgres
/// e sem precisar da senha do banco. Toda query filtra por oficina_id (isolamento multi-tenant).
/// </summary>
public sealed class SupabaseRepositorio(HttpClient http) : IRepositorio
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static string E(object v) => Uri.EscapeDataString(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!);

    public async Task<Operador> CriarOperadorAsync(Guid oficinaId, Guid usuarioId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "operadores?on_conflict=canal,identificador_externo&select=id,oficina_id,nome")
        {
            Content = JsonContent.Create(new
            {
                id = usuarioId,
                oficina_id = oficinaId,
                nome = "Operador " + usuarioId.ToString()[..8],
                canal = "web",
                identificador_externo = usuarioId.ToString(),
                ativo = true
            }, options: Json)
        };
        req.Headers.Add("Prefer", "resolution=merge-duplicates,return=representation");
        using var resp = await http.SendAsync(req, ct);
        await GarantirSucessoAsync(resp, ct);
        var r = (await resp.Content.ReadFromJsonAsync<List<Operador>>(Json, ct))!;
        return r[0];
    }

    public async Task<Operador?> ObterOperadorAsync(string canal, string identificadorExterno, CancellationToken ct)
    {
        var r = await GetAsync<List<Operador>>($"operadores?select=id,oficina_id,nome&ativo=is.true&canal=eq.{E(canal)}&identificador_externo=eq.{E(identificadorExterno)}&limit=1", ct);
        return r.FirstOrDefault();
    }

    public async Task<Oficina> ObterOficinaAsync(Guid oficinaId, CancellationToken ct)
    {
        var r = await GetAsync<List<Oficina>>($"oficinas?select=*&id=eq.{oficinaId}", ct);
        return r.FirstOrDefault() ?? throw new InvalidOperationException($"Oficina {oficinaId} não encontrada.");
    }

    public async Task AtualizarOficinaAsync(Guid oficinaId, IReadOnlyDictionary<string, object?> campos, CancellationToken ct)
    {
        var corpo = campos.ToDictionary(k => k.Key, k => k.Value);
        corpo["atualizado_em"] = DateTimeOffset.UtcNow;
        (await EnviarAsync(HttpMethod.Patch, $"oficinas?id=eq.{oficinaId}", corpo, ct)).Dispose();
    }

    public async Task<IReadOnlyList<Insumo>> ListarInsumosAsync(Guid oficinaId, CancellationToken ct) =>
        await GetAsync<List<Insumo>>($"insumos?select=id,nome,categoria,unidade,espessura_mm,preco_custo,quantidade_estoque,estoque_minimo,padrao,atualizado_em&oficina_id=eq.{oficinaId}&order=categoria,nome&limit=500", ct);

    public async Task AtualizarEstoqueInsumoAsync(Guid oficinaId, Guid insumoId, decimal novaQuantidade, decimal? novoMinimo, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?> { ["quantidade_estoque"] = novaQuantidade };
        if (novoMinimo.HasValue) corpo["estoque_minimo"] = novoMinimo.Value;
        (await EnviarAsync(HttpMethod.Patch, $"insumos?id=eq.{insumoId}&oficina_id=eq.{oficinaId}", corpo, ct)).Dispose();
    }

    public async Task RegistrarMovimentacaoEstoqueAsync(Guid oficinaId, Guid insumoId, Guid? orcamentoId, string tipo, decimal qtd, string? motivo, CancellationToken ct)
    {
        var insumos = await GetAsync<List<Insumo>>($"insumos?select=id,quantidade_estoque&id=eq.{insumoId}&oficina_id=eq.{oficinaId}", ct);
        var anterior = insumos.FirstOrDefault()?.QuantidadeEstoque ?? 0;
        var atual = tipo switch
        {
            "entrada" => anterior + qtd,
            "saida_projeto" => Math.Max(0, anterior - qtd),
            "estorno" => anterior + qtd,
            _ => qtd
        };

        await AtualizarEstoqueInsumoAsync(oficinaId, insumoId, atual, null, ct);

        (await EnviarAsync(HttpMethod.Post, "estoque_movimentacoes", new
        {
            oficina_id = oficinaId,
            insumo_id = insumoId,
            orcamento_id = orcamentoId,
            tipo,
            quantidade = qtd,
            quantidade_anterior = anterior,
            quantidade_atual = atual,
            motivo
        }, ct)).Dispose();
    }

    private static readonly string[] CategoriasOk = ["chapa", "fundo", "fita", "dobradica", "corredica", "puxador", "outros"];
    private static readonly string[] UnidadesOk = ["chapa", "metro", "un", "par", "kg", "litro", "rolo"];

    public async Task AtualizarInsumoAsync(Guid oficinaId, Guid insumoId, string nome, string categoria, string unidade, decimal preco, decimal estoque, decimal minimo, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?>
        {
            ["nome"] = nome.Trim(),
            ["nome_normalizado"] = Normalizador.Normalizar(nome),
            ["categoria"] = CategoriasOk.Contains(categoria) ? categoria : "outros",
            ["unidade"] = UnidadesOk.Contains(unidade) ? unidade : "un",
            ["preco_custo"] = Math.Max(0, preco),
            ["quantidade_estoque"] = Math.Max(0, estoque),
            ["estoque_minimo"] = Math.Max(0, minimo),
            ["atualizado_em"] = DateTimeOffset.UtcNow,
        };
        (await EnviarAsync(HttpMethod.Patch, $"insumos?id=eq.{insumoId}&oficina_id=eq.{oficinaId}", corpo, ct)).Dispose();
    }

    public async Task ExcluirInsumoAsync(Guid oficinaId, Guid insumoId, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Delete, $"insumos?id=eq.{insumoId}&oficina_id=eq.{oficinaId}", new { }, ct)).Dispose();

    public async Task ExcluirOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Delete, $"orcamentos?id=eq.{orcamentoId}&oficina_id=eq.{oficinaId}", new { }, ct)).Dispose();

    public async Task<Guid> UpsertInsumoAsync(Guid oficinaId, ItemNotaFiscal item, string? fornecedor, string origem, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?>
        {
            ["p_oficina_id"] = oficinaId,
            ["p_nome"] = item.Nome.Trim(),
            ["p_nome_normalizado"] = Normalizador.Normalizar(item.Nome),
            ["p_categoria"] = CategoriasOk.Contains(item.Categoria) ? item.Categoria : "outros",
            ["p_unidade"] = UnidadesOk.Contains(item.Unidade) ? item.Unidade : "un",
            ["p_espessura_mm"] = item.EspessuraMm,
            ["p_preco"] = item.PrecoUnitario,
            ["p_fornecedor"] = fornecedor,
            ["p_origem"] = origem,
        };
        using var resp = await EnviarAsync(HttpMethod.Post, "rpc/upsert_insumo", corpo, ct);
        return (await resp.Content.ReadFromJsonAsync<Guid>(Json, ct));
    }

    public async Task<Guid> SalvarNotaFiscalAsync(Guid oficinaId, Guid? operadorId, NotaFiscalExtraida nota, CancellationToken ct)
    {
        var r = await InserirAsync<List<IdRow>>("notas_fiscais", new { oficina_id = oficinaId, operador_id = operadorId, fornecedor = nota.Fornecedor, itens = nota.Itens }, ct);
        return r[0].Id;
    }

    public async Task<NotaFiscalSalva?> ObterNotaFiscalAsync(Guid oficinaId, Guid notaId, CancellationToken ct) =>
        (await GetAsync<List<NotaFiscalSalva>>($"notas_fiscais?select=id,oficina_id,fornecedor,itens,status&id=eq.{notaId}&oficina_id=eq.{oficinaId}", ct)).FirstOrDefault();

    public async Task AtualizarStatusNotaFiscalAsync(Guid notaId, string status, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"notas_fiscais?id=eq.{notaId}", new { status }, ct)).Dispose();

    public async Task<OrcamentoSalvo> SalvarOrcamentoAsync(Guid oficinaId, Guid? operadorId, string pedidoOriginal,
        PedidoInterpretado projeto, ResultadoOrcamento calculo, CancellationToken ct)
    {
        var r = await InserirAsync<List<OrcamentoSalvo>>("orcamentos", new
        {
            oficina_id = oficinaId,
            operador_id = operadorId,
            cliente_nome = string.IsNullOrWhiteSpace(projeto.Cliente) ? "Cliente" : projeto.Cliente,
            pedido_original = pedidoOriginal.Length > 4000 ? pedidoOriginal[..4000] : pedidoOriginal,
            projeto,
            calculo,
            custo_total = calculo.CustoTotal,
            preco_final = calculo.PrecoFinal,
        }, ct, select: SelectOrcamento);
        return r[0];
    }

    private const string SelectOrcamento = "id,oficina_id,numero,cliente_nome,projeto,calculo,preco_final,status,criado_em";

    public async Task<OrcamentoSalvo?> ObterOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct) =>
        (await GetAsync<List<OrcamentoSalvo>>($"orcamentos?select={SelectOrcamento}&id=eq.{orcamentoId}&oficina_id=eq.{oficinaId}", ct)).FirstOrDefault();

    public async Task AtualizarStatusOrcamentoAsync(Guid orcamentoId, string status, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"orcamentos?id=eq.{orcamentoId}", new { status }, ct)).Dispose();

    public async Task<IReadOnlyList<OrcamentoSalvo>> ListarOrcamentosAsync(Guid oficinaId, int limite, CancellationToken ct) =>
        await GetAsync<List<OrcamentoSalvo>>($"orcamentos?select={SelectOrcamento}&oficina_id=eq.{oficinaId}&order=criado_em.desc&limit={Math.Clamp(limite, 1, 100)}", ct);

    // ---------------- Chat & Conversas (Isolamento por oficina_id + usuario_id) ----------------

    private const string SelectChatConversa = "id,oficina_id,usuario_id,titulo,status,limite_mensagens,total_mensagens,criado_em,atualizado_em";
    private const string SelectChatMensagem = "id,conversa_id,oficina_id,role,conteudo,orcamento_id,criado_em";
    private static readonly string[] RolesChatOk = ["user", "assistant", "system"];

    public async Task<ChatConversa> CriarConversaAsync(Guid oficinaId, Guid usuarioId, string titulo, CancellationToken ct)
    {
        var tituloLimpo = string.IsNullOrWhiteSpace(titulo) ? "Nova conversa" : titulo.Trim();
        if (tituloLimpo.Length > 120) tituloLimpo = tituloLimpo[..120];

        var r = await InserirAsync<List<ChatConversa>>("chat_conversas", new
        {
            oficina_id = oficinaId,
            usuario_id = usuarioId,
            titulo = tituloLimpo,
            status = "aberta",
            limite_mensagens = 50
        }, ct, select: SelectChatConversa);
        return r[0];
    }

    public async Task<IReadOnlyList<ChatConversa>> ListarConversasAsync(Guid oficinaId, Guid usuarioId, CancellationToken ct) =>
        await GetAsync<List<ChatConversa>>(
            $"chat_conversas?select={SelectChatConversa}&oficina_id=eq.{oficinaId}&usuario_id=eq.{usuarioId}&order=atualizado_em.desc,criado_em.desc&limit=50",
            ct);

    public async Task<ChatConversa?> ObterConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct) =>
        (await GetAsync<List<ChatConversa>>(
            $"chat_conversas?select={SelectChatConversa}&id=eq.{conversaId}&oficina_id=eq.{oficinaId}&usuario_id=eq.{usuarioId}&limit=1",
            ct)).FirstOrDefault();

    public async Task<bool> AtualizarTituloConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, string titulo, CancellationToken ct)
    {
        var tituloLimpo = titulo.Trim();
        if (tituloLimpo.Length > 120) tituloLimpo = tituloLimpo[..120];
        var r = await EnviarRetornandoAsync<List<IdRow>>(
            HttpMethod.Patch,
            $"chat_conversas?id=eq.{conversaId}&oficina_id=eq.{oficinaId}&usuario_id=eq.{usuarioId}&select=id",
            new { titulo = tituloLimpo, atualizado_em = DateTimeOffset.UtcNow },
            ct);
        return r.Count > 0;
    }

    public async Task<bool> FecharConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct)
    {
        var r = await EnviarRetornandoAsync<List<IdRow>>(
            HttpMethod.Patch,
            $"chat_conversas?id=eq.{conversaId}&oficina_id=eq.{oficinaId}&usuario_id=eq.{usuarioId}&select=id",
            new { status = "encerrada", atualizado_em = DateTimeOffset.UtcNow },
            ct);
        return r.Count > 0;
    }

    public async Task<bool> ExcluirConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct)
    {
        var r = await EnviarRetornandoAsync<List<IdRow>>(
            HttpMethod.Delete,
            $"chat_conversas?id=eq.{conversaId}&oficina_id=eq.{oficinaId}&usuario_id=eq.{usuarioId}&select=id",
            null,
            ct);
        return r.Count > 0;
    }

    public async Task<IReadOnlyList<ChatMensagem>?> ListarMensagensConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct)
    {
        var conversa = await ObterConversaAsync(oficinaId, usuarioId, conversaId, ct);
        if (conversa is null) return null;

        return await GetAsync<List<ChatMensagem>>(
            $"chat_mensagens?select={SelectChatMensagem}&conversa_id=eq.{conversaId}&oficina_id=eq.{oficinaId}&order=criado_em.asc&limit=200",
            ct);
    }

    public async Task<(ChatMensagem Mensagem, ChatConversa Conversa)> RegistrarMensagemAsync(
        Guid oficinaId, Guid usuarioId, Guid conversaId, string role, string conteudo, Guid? orcamentoId, CancellationToken ct)
    {
        if (conversaId == Guid.Empty)
            throw new ChatOperacaoException(400, "CONVERSA_INVALIDA", "ID da conversa é obrigatório.");

        var roleNorm = role?.Trim().ToLowerInvariant() ?? "";
        if (!RolesChatOk.Contains(roleNorm))
            throw new ChatOperacaoException(400, "ROLE_INVALIDA", "Role da mensagem inválida. Use 'user', 'assistant' ou 'system'.");

        var texto = conteudo?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(texto))
            throw new ChatOperacaoException(400, "CONTEUDO_VAZIO", "O conteúdo da mensagem não pode estar vazio.");
        if (texto.Length > 16000)
            texto = texto[..16000];

        var conversa = await ObterConversaAsync(oficinaId, usuarioId, conversaId, ct)
            ?? throw new ChatOperacaoException(404, "CONVERSA_NAO_ENCONTRADA", "Conversa não encontrada para este usuário e oficina.");

        if (conversa.Status == "encerrada" || conversa.TotalMensagens >= conversa.LimiteMensagens)
        {
            if (conversa.Status != "encerrada")
                await FecharConversaAsync(oficinaId, usuarioId, conversaId, ct);

            throw new ChatOperacaoException(
                409,
                "LIMITE_MENSAGENS",
                $"Esta conversa está encerrada ({conversa.TotalMensagens}/{conversa.LimiteMensagens} mensagens). Clique em '➕ Nova Conversa' para continuar.");
        }

        // Atualiza o título no banco na primeira mensagem do usuário
        if (roleNorm == "user" && (conversa.TotalMensagens == 0 || string.Equals(conversa.Titulo, "Nova conversa", StringComparison.OrdinalIgnoreCase)))
        {
            var novoTitulo = GerarTituloConversa(texto);
            if (!string.IsNullOrWhiteSpace(novoTitulo) && !string.Equals(novoTitulo, conversa.Titulo, StringComparison.Ordinal))
                await AtualizarTituloConversaAsync(oficinaId, usuarioId, conversaId, novoTitulo, ct);
        }

        Guid? orcamentoValido = null;
        if (orcamentoId is { } oid && oid != Guid.Empty)
        {
            var orc = await ObterOrcamentoAsync(oficinaId, oid, ct);
            if (orc is not null) orcamentoValido = orc.Id;
        }

        ChatMensagem msgSalva;
        try
        {
            var r = await InserirAsync<List<ChatMensagem>>("chat_mensagens", new
            {
                conversa_id = conversaId,
                oficina_id = oficinaId,
                role = roleNorm,
                conteudo = texto,
                orcamento_id = orcamentoValido
            }, ct, select: SelectChatMensagem);
            msgSalva = r[0];
        }
        catch (HttpRequestException ex) when (EhErroLimiteOuEncerrada(ex))
        {
            throw new ChatOperacaoException(
                409,
                "LIMITE_MENSAGENS",
                "Esta conversa atingiu o limite de mensagens ou foi encerrada. Clique em '➕ Nova Conversa' para continuar.",
                ex);
        }

        var conversaAtualizada = await ObterConversaAsync(oficinaId, usuarioId, conversaId, ct) ?? conversa;
        return (msgSalva, conversaAtualizada);
    }

    private static string GerarTituloConversa(string texto)
    {
        var limpo = Regex.Replace(texto, @"\s+", " ").Trim();
        if (string.IsNullOrWhiteSpace(limpo)) return "Nova conversa";
        return limpo.Length > 48 ? limpo[..48].TrimEnd() + "…" : limpo;
    }

    private static bool EhErroLimiteOuEncerrada(HttpRequestException ex)
    {
        var msg = ex.Message;
        return msg.Contains("P0001", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("limite", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("encerrada", StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- CRUD Padrões da Oficina ----------------
    private const string SelectPadrao = "id,oficina_id,titulo,categoria,conteudo,ativo,criado_em,atualizado_em";

    public async Task<IReadOnlyList<PadraoOficina>> ListarPadroesAsync(Guid oficinaId, CancellationToken ct) =>
        await GetAsync<List<PadraoOficina>>($"oficinas_padroes?select={SelectPadrao}&oficina_id=eq.{oficinaId}&order=ativo.desc,criado_em.asc", ct);

    public async Task<Guid> CriarPadraoAsync(Guid oficinaId, string titulo, string categoria, string conteudo, bool ativo, CancellationToken ct)
    {
        var r = await InserirAsync<List<IdRow>>("oficinas_padroes", new
        {
            oficina_id = oficinaId,
            titulo = titulo.Trim(),
            categoria = string.IsNullOrWhiteSpace(categoria) ? "geral" : categoria.Trim().ToLowerInvariant(),
            conteudo = conteudo.Trim(),
            ativo
        }, ct);
        return r[0].Id;
    }

    public async Task AtualizarPadraoAsync(Guid oficinaId, Guid padraoId, string titulo, string categoria, string conteudo, bool ativo, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?>
        {
            ["titulo"] = titulo.Trim(),
            ["categoria"] = string.IsNullOrWhiteSpace(categoria) ? "geral" : categoria.Trim().ToLowerInvariant(),
            ["conteudo"] = conteudo.Trim(),
            ["ativo"] = ativo,
            ["atualizado_em"] = DateTimeOffset.UtcNow
        };
        (await EnviarAsync(HttpMethod.Patch, $"oficinas_padroes?id=eq.{padraoId}&oficina_id=eq.{oficinaId}", corpo, ct)).Dispose();
    }

    public async Task ExcluirPadraoAsync(Guid oficinaId, Guid padraoId, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Delete, $"oficinas_padroes?id=eq.{padraoId}&oficina_id=eq.{oficinaId}", new { }, ct)).Dispose();

    public async Task AlternarAtivoPadraoAsync(Guid oficinaId, Guid padraoId, bool ativo, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"oficinas_padroes?id=eq.{padraoId}&oficina_id=eq.{oficinaId}", new { ativo, atualizado_em = DateTimeOffset.UtcNow }, ct)).Dispose();

    // ---------------- Autenticação & SaaS ----------------
    private const string SelectUsuario = "id,oficina_id,nome,email,senha_hash,papel,ativo,criado_em,atualizado_em";
    private const string SelectConvite = "id,codigo,oficina_id,criado_por_id,email_destinatario,nome_destinatario,papel,tipo_destino,status,expira_em,usado_em,usado_por_id,criado_em";
    private static readonly string[] PapeisConviteOk = ["admin_oficina", "operador"];
    private static readonly string[] TiposDestinoConviteOk = ["mesma_oficina", "nova_oficina"];

    public async Task<Oficina> CriarOficinaAsync(string nome, string? contato, CancellationToken ct)
    {
        var nomeLimpo = string.IsNullOrWhiteSpace(nome) ? "Nova Marcenaria" : nome.Trim();
        var r = await InserirAsync<List<Oficina>>("oficinas", new
        {
            nome = nomeLimpo,
            contato = string.IsNullOrWhiteSpace(contato) ? null : contato.Trim()
        }, ct, select: "*");
        return r[0];
    }

    public async Task<Usuario?> ObterUsuarioPorEmailAsync(string email, CancellationToken ct) =>
        (await GetAsync<List<Usuario>>($"usuarios?select={SelectUsuario}&email=eq.{E(email)}&limit=1", ct)).FirstOrDefault();

    public async Task<Usuario?> ObterUsuarioPorIdAsync(Guid usuarioId, CancellationToken ct) =>
        (await GetAsync<List<Usuario>>($"usuarios?select={SelectUsuario}&id=eq.{usuarioId}&limit=1", ct)).FirstOrDefault();

    public async Task<IReadOnlyList<Usuario>> ListarUsuariosOficinaAsync(Guid oficinaId, CancellationToken ct) =>
        await GetAsync<List<Usuario>>($"usuarios?select={SelectUsuario}&oficina_id=eq.{oficinaId}&order=criado_em.asc&limit=200", ct);

    public async Task<Usuario> CriarUsuarioAsync(Guid oficinaId, string nome, string email, string senhaHash, string papel, CancellationToken ct)
    {
        var r = await InserirAsync<List<Usuario>>("usuarios", new
        {
            oficina_id = oficinaId,
            nome = nome.Trim(),
            email = email.Trim().ToLowerInvariant(),
            senha_hash = senhaHash,
            papel = string.IsNullOrWhiteSpace(papel) ? "operador" : papel,
            ativo = true
        }, ct, select: SelectUsuario);
        return r[0];
    }

    public async Task AtualizarSenhaAsync(Guid usuarioId, string novaSenhaHash, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"usuarios?id=eq.{usuarioId}", new { senha_hash = novaSenhaHash, atualizado_em = DateTimeOffset.UtcNow }, ct)).Dispose();

    public async Task AtualizarAtivoAsync(Guid oficinaId, Guid usuarioId, bool ativo, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"usuarios?id=eq.{usuarioId}&oficina_id=eq.{oficinaId}", new { ativo, atualizado_em = DateTimeOffset.UtcNow }, ct)).Dispose();

    // ---------------- Convites de Cadastro ----------------
    public async Task<ConviteCadastro> CriarConviteAsync(
        Guid oficinaId, Guid criadoPorId, string codigo, string? nomeDestinatario, string? emailDestinatario,
        string papel, string tipoDestino, DateTimeOffset expiraEm, CancellationToken ct)
    {
        var papelNorm = PapeisConviteOk.Contains(papel) ? papel : "operador";
        var tipoNorm = TiposDestinoConviteOk.Contains(tipoDestino) ? tipoDestino : "mesma_oficina";
        if (tipoNorm == "nova_oficina") papelNorm = "admin_oficina";

        var r = await InserirAsync<List<ConviteCadastro>>("convites", new
        {
            codigo = codigo.Trim().ToUpperInvariant(),
            oficina_id = oficinaId,
            criado_por_id = criadoPorId,
            nome_destinatario = string.IsNullOrWhiteSpace(nomeDestinatario) ? null : nomeDestinatario.Trim(),
            email_destinatario = string.IsNullOrWhiteSpace(emailDestinatario) ? null : emailDestinatario.Trim().ToLowerInvariant(),
            papel = papelNorm,
            tipo_destino = tipoNorm,
            status = "pendente",
            expira_em = expiraEm
        }, ct, select: SelectConvite);
        return r[0];
    }

    public async Task<ConviteCadastro?> ObterConvitePorCodigoAsync(string codigo, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(codigo)) return null;
        var norm = codigo.Trim().ToUpperInvariant();
        return (await GetAsync<List<ConviteCadastro>>($"convites?select={SelectConvite}&codigo=eq.{E(norm)}&limit=1", ct)).FirstOrDefault();
    }

    public async Task<IReadOnlyList<ConviteCadastro>> ListarConvitesAsync(Guid oficinaId, CancellationToken ct) =>
        await GetAsync<List<ConviteCadastro>>($"convites?select={SelectConvite}&oficina_id=eq.{oficinaId}&order=criado_em.desc&limit=100", ct);

    public async Task<bool> ConsumirConviteAsync(Guid conviteId, Guid usuarioCriadoId, CancellationToken ct)
    {
        var agoraIso = DateTimeOffset.UtcNow.ToString("O");
        var r = await EnviarRetornandoAsync<List<IdRow>>(
            HttpMethod.Patch,
            $"convites?id=eq.{conviteId}&status=eq.pendente&expira_em=gt.{E(agoraIso)}&select=id",
            new
            {
                status = "usado",
                usado_em = DateTimeOffset.UtcNow,
                usado_por_id = usuarioCriadoId
            },
            ct);
        return r.Count > 0;
    }

    public async Task<bool> RevogarConviteAsync(Guid oficinaId, Guid conviteId, CancellationToken ct)
    {
        var r = await EnviarRetornandoAsync<List<IdRow>>(
            HttpMethod.Patch,
            $"convites?id=eq.{conviteId}&oficina_id=eq.{oficinaId}&status=eq.pendente&select=id",
            new { status = "revogado" },
            ct);
        return r.Count > 0;
    }

    // ---------------- HTTP helpers ----------------

    private sealed record IdRow(Guid Id);

    private async Task<T> GetAsync<T>(string caminho, CancellationToken ct)
    {
        using var resp = await http.GetAsync(caminho, ct);
        await GarantirSucessoAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }

    private async Task<T> InserirAsync<T>(string tabela, object corpo, CancellationToken ct, string select = "id")
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{tabela}?select={select}") { Content = JsonContent.Create(corpo, options: Json) };
        req.Headers.Add("Prefer", "return=representation");
        using var resp = await http.SendAsync(req, ct);
        await GarantirSucessoAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }

    private async Task<T> EnviarRetornandoAsync<T>(HttpMethod metodo, string caminho, object? corpo, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(metodo, caminho);
        if (corpo is not null)
            req.Content = JsonContent.Create(corpo, options: Json);
        req.Headers.Add("Prefer", "return=representation");
        using var resp = await http.SendAsync(req, ct);
        await GarantirSucessoAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }

    private async Task<HttpResponseMessage> EnviarAsync(HttpMethod metodo, string caminho, object corpo, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(metodo, caminho) { Content = JsonContent.Create(corpo, options: Json) };
        req.Headers.Add("Prefer", "return=minimal");
        var resp = await http.SendAsync(req, ct);
        await GarantirSucessoAsync(resp, ct);
        return resp;
    }

    private static async Task GarantirSucessoAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        var corpo = await resp.Content.ReadAsStringAsync(ct);
        if (corpo.Length > 500) corpo = corpo[..500];
        throw new HttpRequestException($"Supabase {(int)resp.StatusCode} em {resp.RequestMessage?.RequestUri?.AbsolutePath}: {corpo}", null, resp.StatusCode);
    }

    internal static void Configurar(HttpClient http, string url, string secretKey)
    {
        http.BaseAddress = new Uri(url.TrimEnd('/') + "/rest/v1/");
        http.DefaultRequestHeaders.Add("apikey", secretKey);
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestVersion = HttpVersion.Version11;
    }
}
