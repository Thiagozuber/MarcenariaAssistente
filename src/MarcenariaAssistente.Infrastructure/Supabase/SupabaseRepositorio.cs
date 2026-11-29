using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        await EnviarAsync(HttpMethod.Patch, $"oficinas?id=eq.{oficinaId}", corpo, ct);
    }

    public async Task<IReadOnlyList<Insumo>> ListarInsumosAsync(Guid oficinaId, CancellationToken ct) =>
        await GetAsync<List<Insumo>>($"insumos?select=id,nome,categoria,unidade,espessura_mm,preco_custo,quantidade_estoque,estoque_minimo,padrao,atualizado_em&oficina_id=eq.{oficinaId}&order=categoria,nome&limit=500", ct);

    public async Task AtualizarEstoqueInsumoAsync(Guid insumoId, decimal novaQuantidade, decimal? novoMinimo, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?> { ["quantidade_estoque"] = novaQuantidade };
        if (novoMinimo.HasValue) corpo["estoque_minimo"] = novoMinimo.Value;
        await EnviarAsync(HttpMethod.Patch, $"insumos?id=eq.{insumoId}", corpo, ct);
    }

    public async Task RegistrarMovimentacaoEstoqueAsync(Guid oficinaId, Guid insumoId, Guid? orcamentoId, string tipo, decimal qtd, string? motivo, CancellationToken ct)
    {
        var insumos = await GetAsync<List<Insumo>>($"insumos?select=id,quantidade_estoque&id=eq.{insumoId}", ct);
        var anterior = insumos.FirstOrDefault()?.QuantidadeEstoque ?? 0;
        var atual = tipo switch
        {
            "entrada" => anterior + qtd,
            "saida_projeto" => Math.Max(0, anterior - qtd),
            "estorno" => anterior + qtd,
            _ => qtd
        };

        await AtualizarEstoqueInsumoAsync(insumoId, atual, null, ct);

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

    public async Task AtualizarPadraoAsync(Guid padraoId, string titulo, string categoria, string conteudo, bool ativo, CancellationToken ct)
    {
        var corpo = new Dictionary<string, object?>
        {
            ["titulo"] = titulo.Trim(),
            ["categoria"] = string.IsNullOrWhiteSpace(categoria) ? "geral" : categoria.Trim().ToLowerInvariant(),
            ["conteudo"] = conteudo.Trim(),
            ["ativo"] = ativo,
            ["atualizado_em"] = DateTimeOffset.UtcNow
        };
        (await EnviarAsync(HttpMethod.Patch, $"oficinas_padroes?id=eq.{padraoId}", corpo, ct)).Dispose();
    }

    public async Task ExcluirPadraoAsync(Guid padraoId, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Delete, $"oficinas_padroes?id=eq.{padraoId}", new { }, ct)).Dispose();

    public async Task AlternarAtivoPadraoAsync(Guid padraoId, bool ativo, CancellationToken ct) =>
        (await EnviarAsync(HttpMethod.Patch, $"oficinas_padroes?id=eq.{padraoId}", new { ativo, atualizado_em = DateTimeOffset.UtcNow }, ct)).Dispose();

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
