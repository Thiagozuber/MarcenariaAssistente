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
        await GetAsync<List<Insumo>>($"insumos?select=id,nome,categoria,unidade,espessura_mm,preco_custo,quantidade_estoque,estoque_minimo,padrao,controlar_estoque,atualizado_em&oficina_id=eq.{oficinaId}&order=categoria,nome&limit=500", ct);

    public async Task AtualizarEstoqueInsumoAsync(Guid oficinaId, Guid insumoId, decimal novaQuantidade, decimal? novoMinimo, CancellationToken ct, bool? controlarEstoque = null)
    {
        var corpo = new Dictionary<string, object?> { ["quantidade_estoque"] = novaQuantidade };
        if (novoMinimo.HasValue) corpo["estoque_minimo"] = novoMinimo.Value;
        if (controlarEstoque.HasValue) corpo["controlar_estoque"] = controlarEstoque.Value;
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

    public async Task AtualizarInsumoAsync(Guid oficinaId, Guid insumoId, string nome, string categoria, string unidade, decimal preco, decimal estoque, decimal minimo, bool controlarEstoque, CancellationToken ct)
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
            ["controlar_estoque"] = controlarEstoque,
            ["atualizado_em"] = DateTimeOffset.UtcNow,
        };
        (await EnviarAsync(HttpMethod.Patch, $"insumos?id=eq.{insumoId}&oficina_id=eq.{oficinaId}", corpo, ct)).Dispose();
    }

    public async Task<IReadOnlyList<EstoqueMovimentacaoItem>> ListarMovimentacoesEstoqueAsync(Guid oficinaId, Guid? insumoId, int limite, CancellationToken ct)
    {
        var filtroInsumo = insumoId.HasValue && insumoId.Value != Guid.Empty ? $"&insumo_id=eq.{insumoId.Value}" : "";
        return await GetAsync<List<EstoqueMovimentacaoItem>>(
            $"estoque_movimentacoes?select=id,oficina_id,insumo_id,orcamento_id,tipo,quantidade,quantidade_anterior,quantidade_atual,motivo,registrado_em&oficina_id=eq.{oficinaId}{filtroInsumo}&order=registrado_em.desc&limit={Math.Clamp(limite, 1, 200)}",
            ct);
    }

    public async Task MesclarInsumosAsync(Guid oficinaId, Guid principalId, Guid duplicadoId, CancellationToken ct)
    {
        if (principalId == Guid.Empty || duplicadoId == Guid.Empty || principalId == duplicadoId)
            throw new InvalidOperationException("Selecione dois insumos diferentes para mesclar.");

        var lista = await ListarInsumosAsync(oficinaId, ct);
        var principal = lista.FirstOrDefault(i => i.Id == principalId)
            ?? throw new InvalidOperationException("Insumo principal não encontrado nesta oficina.");
        var duplicado = lista.FirstOrDefault(i => i.Id == duplicadoId)
            ?? throw new InvalidOperationException("Insumo duplicado não encontrado nesta oficina.");

        var novoSaldo = principal.QuantidadeEstoque + duplicado.QuantidadeEstoque;
        var novoMinimo = Math.Max(principal.EstoqueMinimo, duplicado.EstoqueMinimo);

        // Transfere histórico de movimentações e histórico de preços para o insumo principal
        (await EnviarAsync(HttpMethod.Patch, $"estoque_movimentacoes?insumo_id=eq.{duplicadoId}&oficina_id=eq.{oficinaId}", new { insumo_id = principalId }, ct)).Dispose();
        (await EnviarAsync(HttpMethod.Patch, $"insumos_historico_preco?insumo_id=eq.{duplicadoId}", new { insumo_id = principalId }, ct)).Dispose();

        await AtualizarEstoqueInsumoAsync(oficinaId, principalId, novoSaldo, novoMinimo, ct);

        if (duplicado.QuantidadeEstoque > 0)
        {
            (await EnviarAsync(HttpMethod.Post, "estoque_movimentacoes", new
            {
                oficina_id = oficinaId,
                insumo_id = principalId,
                orcamento_id = (Guid?)null,
                tipo = "ajuste_manual",
                quantidade = duplicado.QuantidadeEstoque,
                quantidade_anterior = principal.QuantidadeEstoque,
                quantidade_atual = novoSaldo,
                motivo = $"Mesclagem de duplicado: {duplicado.Nome}"
            }, ct)).Dispose();
        }

        await ExcluirInsumoAsync(oficinaId, duplicadoId, ct);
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

    public async Task AtualizarStatusNotaFiscalAsync(Guid oficinaId, Guid notaId, string status, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"notas_fiscais?id=eq.{notaId}&oficina_id=eq.{oficinaId}", new { status }, ct)).Dispose();

    public async Task<OrcamentoSalvo> SalvarOrcamentoAsync(Guid oficinaId, Guid? operadorId, string pedidoOriginal,
        PedidoInterpretado projeto, ResultadoOrcamento calculo, CancellationToken ct, Guid? clienteId = null)
    {
        var r = await InserirAsync<List<OrcamentoSalvo>>("orcamentos", new
        {
            oficina_id = oficinaId,
            operador_id = operadorId,
            cliente_id = clienteId,
            cliente_nome = string.IsNullOrWhiteSpace(projeto.Cliente) ? "Cliente" : projeto.Cliente,
            pedido_original = pedidoOriginal.Length > 4000 ? pedidoOriginal[..4000] : pedidoOriginal,
            projeto,
            calculo,
            custo_total = calculo.CustoTotal,
            preco_final = calculo.PrecoFinal,
        }, ct, select: SelectOrcamento);
        return r[0];
    }

    private const string SelectOrcamento = "id,oficina_id,cliente_id,numero,cliente_nome,projeto,calculo,preco_final,status,estoque_baixado,criado_em";

    public async Task<OrcamentoSalvo?> AtualizarOrcamentoRascunhoAsync(
        Guid oficinaId, Guid orcamentoId, string clienteNome, Guid? clienteId,
        PedidoInterpretado projeto, ResultadoOrcamento calculo, CancellationToken ct)
    {
        var r = await EnviarRetornandoAsync<List<OrcamentoSalvo>>(
            HttpMethod.Patch,
            $"orcamentos?id=eq.{orcamentoId}&oficina_id=eq.{oficinaId}&status=eq.rascunho&select={SelectOrcamento}",
            new
            {
                cliente_nome = string.IsNullOrWhiteSpace(clienteNome) ? "Cliente" : clienteNome.Trim(),
                cliente_id = clienteId,
                projeto,
                calculo,
                custo_total = calculo.CustoTotal,
                preco_final = calculo.PrecoFinal,
            },
            ct);
        return r.FirstOrDefault();
    }

    public async Task<OrcamentoSalvo?> ObterOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct) =>
        (await GetAsync<List<OrcamentoSalvo>>($"orcamentos?select={SelectOrcamento}&id=eq.{orcamentoId}&oficina_id=eq.{oficinaId}", ct)).FirstOrDefault();

    public async Task AtualizarStatusOrcamentoAsync(Guid oficinaId, Guid orcamentoId, string status, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"orcamentos?id=eq.{orcamentoId}&oficina_id=eq.{oficinaId}", new { status }, ct)).Dispose();

    public async Task<ResultadoTransicaoStatus> TransicionarStatusOrcamentoAtomicoAsync(
        Guid oficinaId, Guid orcamentoId, string novoStatus, IReadOnlyList<ItemBaixaEstoque> itens, bool forcarSemSaldo, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?>
        {
            ["p_oficina_id"] = oficinaId,
            ["p_orcamento_id"] = orcamentoId,
            ["p_novo_status"] = novoStatus,
            ["p_itens"] = itens.Select(i => new { insumo_id = i.InsumoId, quantidade = i.Quantidade }).ToList(),
            ["p_forcar_sem_saldo"] = forcarSemSaldo
        };

        using var resp = await EnviarAsync(HttpMethod.Post, "rpc/fn_transicionar_status_orcamento", corpo, ct);
        return (await resp.Content.ReadFromJsonAsync<ResultadoTransicaoStatus>(Json, ct))!;
    }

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

    public async Task<IReadOnlyList<OficinaResumoAdmin>> ListarTodasOficinasAsync(CancellationToken ct) =>
        await GetAsync<List<OficinaResumoAdmin>>("oficinas?select=id,nome,nicho,contato,criado_em&order=criado_em.desc&limit=200", ct);

    public async Task CriarResetSenhaAsync(Guid usuarioId, Guid oficinaId, string tokenHash, DateTimeOffset expiraEm, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Post, "usuarios_reset_senha", new
        {
            usuario_id = usuarioId,
            oficina_id = oficinaId,
            token_hash = tokenHash,
            expira_em = expiraEm
        }, ct)).Dispose();

    public async Task<ResetSenhaToken?> ObterResetSenhaPorHashAsync(string tokenHash, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tokenHash)) return null;
        return (await GetAsync<List<ResetSenhaToken>>(
            $"usuarios_reset_senha?select=id,usuario_id,oficina_id,token_hash,expira_em,usado_em,criado_em&token_hash=eq.{E(tokenHash)}&limit=1",
            ct)).FirstOrDefault();
    }

    public async Task<bool> ConsumirResetSenhaAsync(Guid resetId, CancellationToken ct)
    {
        var agoraIso = DateTimeOffset.UtcNow.ToString("O");
        var r = await EnviarRetornandoAsync<List<IdRow>>(
            HttpMethod.Patch,
            $"usuarios_reset_senha?id=eq.{resetId}&usado_em=is.null&expira_em=gt.{E(agoraIso)}&select=id",
            new { usado_em = DateTimeOffset.UtcNow },
            ct);
        return r.Count > 0;
    }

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

    public async Task<UsuarioSessao> CadastrarPorConviteAtomicoAsync(
        string codigo, string nome, string email, string senhaHash, string? nomeOficinaNova, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?>
        {
            ["p_codigo"] = codigo.Trim().ToUpperInvariant(),
            ["p_nome"] = nome.Trim(),
            ["p_email"] = email.Trim().ToLowerInvariant(),
            ["p_senha_hash"] = senhaHash,
            ["p_nome_oficina_nova"] = string.IsNullOrWhiteSpace(nomeOficinaNova) ? null : nomeOficinaNova.Trim()
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "rpc/fn_cadastrar_por_convite")
        {
            Content = JsonContent.Create(corpo, options: Json)
        };
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var errBruto = await resp.Content.ReadAsStringAsync(ct);
            string? code = null;
            string? msg = null;
            try
            {
                using var doc = JsonDocument.Parse(errBruto);
                if (doc.RootElement.TryGetProperty("code", out var cEl)) code = cEl.GetString();
                if (doc.RootElement.TryGetProperty("message", out var mEl)) msg = mEl.GetString();
            }
            catch { }

            var statusHttp = code switch
            {
                "P0404" => 404,
                "P0409" => 409,
                "P0400" => 400,
                _ => (int)resp.StatusCode is >= 400 and < 500 ? (int)resp.StatusCode : 400
            };
            throw new ChatOperacaoException(statusHttp, code ?? "ERRO_CADASTRO_CONVITE", msg ?? "Não foi possível concluir o cadastro com este convite.");
        }

        return (await resp.Content.ReadFromJsonAsync<UsuarioSessao>(Json, ct))!;
    }

    public async Task<bool> ExisteSuperAdminAsync(CancellationToken ct)
    {
        var r = await GetAsync<List<IdRow>>("usuarios?select=id&papel=in.(super_admin,admin_master)&limit=1", ct);
        return r.Count > 0;
    }

    // ---------------- Clientes & Caixa (Fase 3) ----------------
    private const string SelectCliente = "id,oficina_id,nome,nome_normalizado,whatsapp,email,endereco,observacoes,ativo,criado_em,atualizado_em";
    private const string SelectCaixa = "id,oficina_id,orcamento_id,cliente_id,tipo,categoria,forma_pagamento,descricao,valor,data_movimentacao,criado_em";
    private static readonly string[] CategoriasCaixaOk = ["sinal_orcamento", "parcela_orcamento", "material", "despesa_fixa", "mao_de_obra", "outros"];
    private static readonly string[] FormasPagamentoOk = ["pix", "dinheiro", "cartao", "boleto", "transferencia", "outros"];

    public async Task<IReadOnlyList<Cliente>> ListarClientesAsync(Guid oficinaId, CancellationToken ct) =>
        await GetAsync<List<Cliente>>($"clientes?select={SelectCliente}&oficina_id=eq.{oficinaId}&order=nome.asc&limit=500", ct);

    public async Task<Cliente?> ObterClienteAsync(Guid oficinaId, Guid clienteId, CancellationToken ct) =>
        (await GetAsync<List<Cliente>>($"clientes?select={SelectCliente}&id=eq.{clienteId}&oficina_id=eq.{oficinaId}&limit=1", ct)).FirstOrDefault();

    public async Task<Cliente?> ObterOuCriarClientePorNomeAsync(Guid oficinaId, string? nome, CancellationToken ct)
    {
        var limpo = nome?.Trim() ?? "";
        var norm = Normalizador.Normalizar(limpo);
        if (string.IsNullOrWhiteSpace(norm) || norm is "cliente" or "cliente do projeto")
            return null;

        var existente = (await GetAsync<List<Cliente>>(
            $"clientes?select={SelectCliente}&oficina_id=eq.{oficinaId}&nome_normalizado=eq.{E(norm)}&limit=1", ct)).FirstOrDefault();
        if (existente is not null)
            return existente;

        return await CriarClienteAsync(oficinaId, limpo, null, null, null, null, ct);
    }

    public async Task<Cliente> CriarClienteAsync(Guid oficinaId, string nome, string? whatsapp, string? email, string? endereco, string? observacoes, CancellationToken ct)
    {
        var r = await InserirAsync<List<Cliente>>("clientes", new
        {
            oficina_id = oficinaId,
            nome = nome.Trim(),
            nome_normalizado = Normalizador.Normalizar(nome),
            whatsapp = string.IsNullOrWhiteSpace(whatsapp) ? null : whatsapp.Trim(),
            email = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant(),
            endereco = string.IsNullOrWhiteSpace(endereco) ? null : endereco.Trim(),
            observacoes = string.IsNullOrWhiteSpace(observacoes) ? null : observacoes.Trim(),
            ativo = true
        }, ct, select: SelectCliente);
        return r[0];
    }

    public async Task AtualizarClienteAsync(Guid oficinaId, Guid clienteId, string nome, string? whatsapp, string? email, string? endereco, string? observacoes, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?>
        {
            ["nome"] = nome.Trim(),
            ["nome_normalizado"] = Normalizador.Normalizar(nome),
            ["whatsapp"] = string.IsNullOrWhiteSpace(whatsapp) ? null : whatsapp.Trim(),
            ["email"] = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant(),
            ["endereco"] = string.IsNullOrWhiteSpace(endereco) ? null : endereco.Trim(),
            ["observacoes"] = string.IsNullOrWhiteSpace(observacoes) ? null : observacoes.Trim(),
            ["atualizado_em"] = DateTimeOffset.UtcNow
        };
        (await EnviarAsync(HttpMethod.Patch, $"clientes?id=eq.{clienteId}&oficina_id=eq.{oficinaId}", corpo, ct)).Dispose();
    }

    public async Task ExcluirClienteAsync(Guid oficinaId, Guid clienteId, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Delete, $"clientes?id=eq.{clienteId}&oficina_id=eq.{oficinaId}", new { }, ct)).Dispose();

    public async Task<IReadOnlyList<CaixaMovimentacao>> ListarCaixaAsync(Guid oficinaId, DateOnly? inicio, DateOnly? fim, string? tipo, int limite, CancellationToken ct)
    {
        var filtros = new List<string> { $"oficina_id=eq.{oficinaId}" };
        if (inicio.HasValue) filtros.Add($"data_movimentacao=gte.{inicio.Value:yyyy-MM-dd}");
        if (fim.HasValue) filtros.Add($"data_movimentacao=lte.{fim.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(tipo) && tipo is "entrada" or "saida") filtros.Add($"tipo=eq.{tipo}");
        var query = string.Join("&", filtros);
        return await GetAsync<List<CaixaMovimentacao>>(
            $"caixa_movimentacoes?select={SelectCaixa}&{query}&order=data_movimentacao.desc,criado_em.desc&limit={Math.Clamp(limite, 1, 500)}",
            ct);
    }

    public async Task<IReadOnlyList<CaixaMovimentacao>> ListarCaixaPorOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct) =>
        await GetAsync<List<CaixaMovimentacao>>(
            $"caixa_movimentacoes?select={SelectCaixa}&oficina_id=eq.{oficinaId}&orcamento_id=eq.{orcamentoId}&order=data_movimentacao.desc,criado_em.desc&limit=100",
            ct);

    public async Task<CaixaMovimentacao> CriarMovimentacaoCaixaAsync(
        Guid oficinaId, Guid? orcamentoId, Guid? clienteId, string tipo, string categoria,
        string formaPagamento, string descricao, decimal valor, DateOnly dataMovimentacao, CancellationToken ct)
    {
        var tipoNorm = string.Equals(tipo, "saida", StringComparison.OrdinalIgnoreCase) ? "saida" : "entrada";
        var catNorm = CategoriasCaixaOk.Contains(categoria) ? categoria : "outros";
        var formaNorm = FormasPagamentoOk.Contains(formaPagamento) ? formaPagamento : "pix";

        var r = await InserirAsync<List<CaixaMovimentacao>>("caixa_movimentacoes", new
        {
            oficina_id = oficinaId,
            orcamento_id = orcamentoId,
            cliente_id = clienteId,
            tipo = tipoNorm,
            categoria = catNorm,
            forma_pagamento = formaNorm,
            descricao = descricao.Trim(),
            valor = Math.Round(valor, 2, MidpointRounding.AwayFromZero),
            data_movimentacao = dataMovimentacao.ToString("yyyy-MM-dd")
        }, ct, select: SelectCaixa);
        return r[0];
    }

    public async Task ExcluirMovimentacaoCaixaAsync(Guid oficinaId, Guid movimentacaoId, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Delete, $"caixa_movimentacoes?id=eq.{movimentacaoId}&oficina_id=eq.{oficinaId}", new { }, ct)).Dispose();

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
