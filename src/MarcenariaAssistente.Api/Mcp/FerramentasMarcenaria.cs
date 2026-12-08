using System.ComponentModel;
using System.Text.Json;
using MarcenariaAssistente.Application;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Infrastructure.Configuracao;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace MarcenariaAssistente.Api.Mcp;

/// <summary>
/// Ferramentas MCP: permitem que um agente de IA (Antigravity, Claude, etc.) consulte e opere a marcenaria.
/// Cada chave MCP está amarrada a uma oficina (Oficina:Id) - multi-tenant futuro = uma chave por oficina.
/// </summary>
[McpServerToolType]
public sealed class FerramentasMarcenaria(IRepositorio repo, OrcamentoService orcamentos, AssistenteErpService assistenteErp, IOptions<OficinaOptions> oficina)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    private static readonly string[] Categorias = ["chapa", "fundo", "fita", "dobradica", "corredica", "puxador", "outros"];
    private static readonly string[] Unidades = ["chapa", "metro", "un", "par", "kg", "litro", "rolo"];

    private Guid OficinaId => oficina.Value.Id ?? throw new InvalidOperationException("Oficina:Id não configurado.");

    [McpServerTool(Name = "listar_insumos", ReadOnly = true), Description("Lista os insumos (chapas, fitas, ferragens) com preço de custo, quantidade em estoque e estoque mínimo.")]
    public async Task<string> ListarInsumos(CancellationToken ct) =>
        JsonSerializer.Serialize(await repo.ListarInsumosAsync(OficinaId, ct), Json);

    [McpServerTool(Name = "ajustar_estoque_insumo"), Description("Atualiza o estoque atual e estoque mínimo de um insumo.")]
    public async Task<string> AjustarEstoqueInsumo(
        [Description("ID UUID do insumo")] Guid insumoId,
        [Description("Quantidade física atual no estoque")] decimal quantidade,
        [Description("Estoque mínimo para alerta (opcional)")] decimal? estoqueMinimo,
        CancellationToken ct)
    {
        await repo.AtualizarEstoqueInsumoAsync(OficinaId, insumoId, quantidade, estoqueMinimo, ct);
        return $"OK - Estoque do insumo {insumoId} atualizado para {quantidade:0.##}";
    }

    [McpServerTool(Name = "alterar_status_orcamento"), Description("Altera o status do orçamento (enviado, aprovado, em_producao, pronto, entregue, cancelado). Quando 'aprovado', debita estoque atomicamente.")]
    public async Task<string> AlterarStatusOrcamento(
        [Description("ID UUID do orçamento")] Guid orcamentoId,
        [Description("Novo status: enviado | aprovado | em_producao | pronto | entregue | cancelado")] string novoStatus,
        CancellationToken ct)
    {
        var res = await orcamentos.AlterarStatusAsync(OficinaId, orcamentoId, novoStatus.ToLowerInvariant(), ct);
        return JsonSerializer.Serialize(new { res.Ok, res.Codigo, res.Status, res.EstoqueBaixado, res.Aviso, res.Faltantes }, Json);
    }

    [McpServerTool(Name = "obter_pedido_madeireira", ReadOnly = true), Description("Gera o texto da lista de compras formatado para enviar no WhatsApp do vendedor da madeireira.")]
    public async Task<string> ObterPedidoMadeireira(
        [Description("ID UUID do orçamento")] Guid orcamentoId,
        CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(OficinaId, orcamentoId, ct);
        if (orc is null) return "Orçamento não encontrado.";
        var of = await repo.ObterOficinaAsync(OficinaId, ct);
        return Formatacao.GerarPedidoMadeireiraTexto(orc, of);
    }

    [McpServerTool(Name = "atualizar_preco_insumo"), Description("Cria ou atualiza o preço de custo de um insumo (upsert pelo nome).")]
    public async Task<string> AtualizarPrecoInsumo(
        [Description("Nome padronizado, ex.: 'MDF Branco TX 15mm 2,75x1,85'")] string nome,
        [Description("chapa | fundo | fita | dobradica | corredica | puxador | outros")] string categoria,
        [Description("chapa | metro | un | par | kg | litro | rolo")] string unidade,
        [Description("Preço de custo unitário em R$")] decimal preco,
        [Description("Espessura em mm (só chapas)")] decimal? espessuraMm,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(nome) || nome.Length > 200) return "Nome inválido.";
        if (!Categorias.Contains(categoria) || !Unidades.Contains(unidade)) return "Categoria ou unidade inválida.";
        if (preco is < 0 or > 1_000_000) return "Preço inválido.";
        var id = await repo.UpsertInsumoAsync(OficinaId, new ItemNotaFiscal
        {
            Nome = nome, Categoria = categoria, Unidade = unidade, PrecoUnitario = preco, EspessuraMm = espessuraMm, Quantidade = 1,
        }, null, "mcp", ct);
        return $"OK - insumo {id} = R$ {preco:0.00}/{unidade}";
    }

    [McpServerTool(Name = "obter_parametros", ReadOnly = true), Description("Parâmetros de precificação da oficina (diária, margem, taxas, aproveitamento...).")]
    public async Task<string> ObterParametros(CancellationToken ct) =>
        JsonSerializer.Serialize(await repo.ObterOficinaAsync(OficinaId, ct), Json);

    [McpServerTool(Name = "atualizar_parametros"), Description("Atualiza parâmetros de precificação. Envie só os que mudam.")]
    public async Task<string> AtualizarParametros(
        [Description("Margem de lucro % (0-300)")] decimal? margem,
        [Description("Valor da diária da oficina em R$")] decimal? diaria,
        [Description("Imposto + maquininha % sobre o preço final (0-50)")] decimal? taxas,
        [Description("Aproveitamento da chapa % (50-100)")] decimal? aproveitamento,
        CancellationToken ct)
    {
        var campos = new Dictionary<string, object?>();
        if (margem is not null) { if (margem is < 0 or > 300) return "Margem inválida."; campos["margem_lucro_percentual"] = margem; }
        if (diaria is not null) { if (diaria is < 0 or > 100000) return "Diária inválida."; campos["valor_diaria_oficina"] = diaria; }
        if (taxas is not null) { if (taxas is < 0 or > 50) return "Taxas inválidas."; campos["taxas_percentual"] = taxas; }
        if (aproveitamento is not null) { if (aproveitamento is < 50 or > 100) return "Aproveitamento inválido."; campos["aproveitamento_chapa_pct"] = aproveitamento; }
        if (campos.Count == 0) return "Nada para atualizar.";
        await repo.AtualizarOficinaAsync(OficinaId, campos, ct);
        return "OK - parâmetros atualizados.";
    }

    [McpServerTool(Name = "criar_orcamento"), Description("Interpreta um pedido em linguagem natural, calcula e salva um orçamento como rascunho. Retorna o breakdown de custos (interno).")]
    public async Task<string> CriarOrcamento(
        [Description("Pedido, ex.: 'Balcão de cozinha 2m x 85cm, 3 gavetas e 2 portas, MDF branco 15mm, 2 dias, cliente Sr. Carlos'")] string pedido,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pedido) || pedido.Length > 4000) return "Pedido vazio ou longo demais.";
        var (interpretado, orc, avisos) = await orcamentos.InterpretarECalcularAsync(OficinaId, null, pedido, null, null, ct);
        if (orc is null) return interpretado.MensagemAoUsuario ?? "Não foi possível interpretar o pedido.";
        return JsonSerializer.Serialize(new { orc.Id, orc.Numero, orc.ClienteNome, orc.Projeto, orc.Calculo, Avisos = avisos }, Json);
    }

    [McpServerTool(Name = "obter_diretrizes_oficina", ReadOnly = true), Description("Obtém as diretrizes construtivas e perfil mestre da marcenaria (estilo ZFit) usadas pela IA para orçar com os padrões do marceneiro.")]
    public async Task<string> ObterDiretrizes(CancellationToken ct)
    {
        var of = await repo.ObterOficinaAsync(OficinaId, ct);
        return of.DiretrizesIa ?? "Nenhuma diretriz cadastrada.";
    }

    [McpServerTool(Name = "atualizar_diretrizes_oficina"), Description("Atualiza o perfil mestre e diretrizes construtivas da marcenaria (regras de MDF, ferragens, folgas, prazos).")]
    public async Task<string> AtualizarDiretrizes(
        [Description("Texto completo com as diretrizes e regras da oficina")] string diretrizes,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(diretrizes)) return "Diretrizes não podem ser vazias.";
        await repo.AtualizarOficinaAsync(OficinaId, new Dictionary<string, object?> { ["diretrizes_ia"] = diretrizes.Trim() }, ct);
        return "OK - Diretrizes da marcenaria atualizadas com sucesso.";
    }

    [McpServerTool(Name = "consultar_estoque", ReadOnly = true), Description("Retorna todos os insumos do estoque, quantidades atuais, estoque mínimo, valor total em estoque e alertas de itens zerados ou abaixo do mínimo.")]
    public async Task<string> ConsultarEstoque([Description("Filtro opcional por nome ou categoria")] string? busca, CancellationToken ct) =>
        JsonSerializer.Serialize(await assistenteErp.ConsultarEstoqueAsync(OficinaId, busca, ct), Json);

    [McpServerTool(Name = "consultar_padroes", ReadOnly = true), Description("Retorna os padrões construtivos cadastrados, diretrizes da IA e parâmetros de precificação da oficina.")]
    public async Task<string> ConsultarPadroes([Description("Filtro opcional por categoria ou título")] string? busca, CancellationToken ct) =>
        JsonSerializer.Serialize(await assistenteErp.ConsultarPadroesAsync(OficinaId, busca, ct), Json);

    [McpServerTool(Name = "listar_orcamentos", ReadOnly = true), Description("Retorna contagem, status, valor total da esteira, lucro estimado e resumo dos orçamentos da oficina.")]
    public async Task<string> ListarOrcamentos([Description("Quantidade (1-50)")] int limite, CancellationToken ct)
    {
        var resumo = await assistenteErp.ListarOrcamentosAsync(OficinaId, null, ct);
        var cortado = resumo with { Orcamentos = resumo.Orcamentos.Take(Math.Clamp(limite <= 0 ? 20 : limite, 1, 50)).ToList() };
        return JsonSerializer.Serialize(cortado, Json);
    }

    [McpServerTool(Name = "consultar_cliente", ReadOnly = true), Description("Consulta clientes cadastrados, histórico de orçamentos, total aprovado, já recebido e saldo a receber.")]
    public async Task<string> ConsultarCliente([Description("Filtro opcional por nome ou WhatsApp")] string? busca, CancellationToken ct) =>
        JsonSerializer.Serialize(await assistenteErp.ConsultarClientesAsync(OficinaId, busca, ct), Json);

    [McpServerTool(Name = "resumo_do_caixa", ReadOnly = true), Description("Retorna o fluxo de caixa do mês atual (entradas, saídas, despesas de material, saldo e valores a receber por orçamento).")]
    public async Task<string> ResumoDoCaixa([Description("Filtro opcional")] string? busca, CancellationToken ct) =>
        JsonSerializer.Serialize(await assistenteErp.ConsultarResumoCaixaAsync(OficinaId, busca, ct), Json);
}
