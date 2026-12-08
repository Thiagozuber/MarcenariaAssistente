using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Domain.Precificacao;

namespace MarcenariaAssistente.Application;

/// <summary>Casos de uso de orçamento - compartilhado entre bot, MCP e página web.</summary>
public sealed class OrcamentoService(IRepositorio repo, IAssistenteIa ia, IGeradorPdf pdf, IBaixadorLogo logo)
{
    public async Task<(PedidoInterpretado Pedido, PreviaOrcamentoCalculado? Previa)> SimularOrcamentoAsync(
        Guid oficinaId, string? texto, byte[]? audio, string? audioMime, CancellationToken ct)
    {
        var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
        var padroes = await repo.ListarPadroesAsync(oficinaId, ct);

        var sbDiretrizes = MontarDiretrizesTexto(oficina, padroes);
        var pedido = await ia.InterpretarPedidoAsync(texto, audio, audioMime, catalogo, sbDiretrizes, ct);
        if (!pedido.EhPedidoDeOrcamento || pedido.Modulos.Count == 0)
            return (pedido, null);

        var avisos = new List<string>();
        var pedidoAjustado = GarantirDiasTrabalhoCoerentes(pedido, oficina, avisos);
        var projeto = MontarProjeto(pedidoAjustado, catalogo, avisos);
        var calculo = MotorOrcamento.Calcular(projeto, oficina.Parametros());
        VerificarDisponibilidadeEstoque(calculo, catalogo, avisos);

        var cliente = string.IsNullOrWhiteSpace(pedidoAjustado.Cliente) ? "Cliente" : pedidoAjustado.Cliente.Trim();
        var ambiente = string.IsNullOrWhiteSpace(pedidoAjustado.Ambiente) ? "Móveis sob medida" : pedidoAjustado.Ambiente.Trim();
        var resumo = Formatacao.ResumoPreviaTexto(pedidoAjustado, calculo, oficina, avisos);

        return (pedidoAjustado, new PreviaOrcamentoCalculado
        {
            Pedido = pedidoAjustado,
            Calculo = calculo,
            Cliente = cliente,
            Ambiente = ambiente,
            DiasTrabalho = pedidoAjustado.DiasTrabalho,
            PrecoFinal = calculo.PrecoFinal,
            ResumoTexto = resumo,
            Avisos = avisos
        });
    }

    public async Task<(OrcamentoSalvo Orcamento, List<string> Avisos)> ConfirmarOrcamentoPreviaAsync(
        Guid oficinaId, Guid? operadorId, string? clienteOverride, decimal? diasOverride,
        PedidoInterpretado pedido, string pedidoOriginal, CancellationToken ct)
    {
        var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);

        var clienteFinal = !string.IsNullOrWhiteSpace(clienteOverride)
            ? clienteOverride.Trim()
            : (string.IsNullOrWhiteSpace(pedido.Cliente) ? "Cliente" : pedido.Cliente.Trim());
        var diasFinais = diasOverride is > 0 ? diasOverride.Value : pedido.DiasTrabalho;

        var avisos = new List<string>();
        var pedidoFinal = GarantirDiasTrabalhoCoerentes(pedido with { Cliente = clienteFinal, DiasTrabalho = diasFinais }, oficina, avisos);
        var projeto = MontarProjeto(pedidoFinal, catalogo, avisos);
        var calculo = MotorOrcamento.Calcular(projeto, oficina.Parametros());
        VerificarDisponibilidadeEstoque(calculo, catalogo, avisos);

        var textoOrigem = string.IsNullOrWhiteSpace(pedidoOriginal) ? $"Orçamento {clienteFinal} - {pedidoFinal.Ambiente}" : pedidoOriginal;
        var clienteReg = await repo.ObterOuCriarClientePorNomeAsync(oficinaId, clienteFinal, ct);
        var salvo = await repo.SalvarOrcamentoAsync(oficinaId, operadorId, textoOrigem, pedidoFinal, calculo, ct, clienteReg?.Id);
        return (salvo, avisos);
    }

    public async Task<(PedidoInterpretado Pedido, OrcamentoSalvo? Orcamento, List<string> Avisos)> InterpretarECalcularAsync(
        Guid oficinaId, Guid? operadorId, string? texto, byte[]? audio, string? audioMime, CancellationToken ct)
    {
        var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
        var padroes = await repo.ListarPadroesAsync(oficinaId, ct);

        var sbDiretrizes = MontarDiretrizesTexto(oficina, padroes);
        var pedido = await ia.InterpretarPedidoAsync(texto, audio, audioMime, catalogo, sbDiretrizes, ct);
        if (!pedido.EhPedidoDeOrcamento || pedido.Modulos.Count == 0) return (pedido, null, []);

        var avisos = new List<string>();
        var pedidoAjustado = GarantirDiasTrabalhoCoerentes(pedido, oficina, avisos);
        var projeto = MontarProjeto(pedidoAjustado, catalogo, avisos);
        var calculo = MotorOrcamento.Calcular(projeto, oficina.Parametros());
        VerificarDisponibilidadeEstoque(calculo, catalogo, avisos);
        var original = texto ?? pedidoAjustado.Transcricao ?? "(áudio)";
        var clienteReg = await repo.ObterOuCriarClientePorNomeAsync(oficinaId, pedidoAjustado.Cliente, ct);
        var salvo = await repo.SalvarOrcamentoAsync(oficinaId, operadorId, original, pedidoAjustado, calculo, ct, clienteReg?.Id);
        return (pedidoAjustado, salvo, avisos);
    }

    private static string MontarDiretrizesTexto(Oficina oficina, IReadOnlyList<PadraoOficina> padroes)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(oficina.DiretrizesIa))
            sb.AppendLine(oficina.DiretrizesIa);

        foreach (var p in padroes.Where(p => p.Ativo))
            sb.AppendLine($"\n[PADRÃO ATIVO: {p.Titulo.ToUpperInvariant()}]\n{p.Conteudo}");

        return sb.ToString();
    }

    private static PedidoInterpretado GarantirDiasTrabalhoCoerentes(PedidoInterpretado pedido, Oficina oficina, List<string> avisos)
    {
        if (!oficina.UsarDiasMaoDeObra)
            return pedido with { DiasTrabalho = 0m };

        var diaria = oficina.ValorDiariaOficina > 0 ? oficina.ValorDiariaOficina : 400m;
        if (oficina.ValorDiariaOficina <= 0)
            avisos.Add($"Diária da oficina não configurada: aplicada diária padrão de {Formatacao.Moeda(diaria)}.");

        if (pedido.DiasTrabalho > 0)
            return pedido;

        var estimados = EstimarDiasModulos(pedido.Modulos);
        avisos.Add($"Dias de mão de obra não informados: estimado em {Formatacao.Num(estimados)} dia(s) (diária {Formatacao.Moeda(diaria)}). Ajuste se desejar.");
        return pedido with { DiasTrabalho = estimados };
    }

    public static decimal EstimarDiasModulos(IReadOnlyList<ModuloInterpretado>? modulos)
    {
        if (modulos is null || modulos.Count == 0) return 1.0m;
        var totalModulos = modulos.Sum(m => Math.Max(1, m.Quantidade));
        var complexidade = modulos.Sum(m => (m.Gavetas * 0.2m + m.Portas * 0.1m) * Math.Max(1, m.Quantidade));
        return Math.Max(1.0m, Math.Round(totalModulos * 1.0m + complexidade, 1, MidpointRounding.AwayFromZero));
    }

    public sealed record FechamentoFinanceiroOrcamento(
        decimal DiasTrabalho,
        decimal DiariaAplicada,
        decimal CustoMateriais,
        decimal CustoMaoDeObra,
        decimal CustoTotal,
        decimal TaxasPercentual,
        decimal ValorTaxas,
        decimal LucroLiquido);

    /// <summary>
    /// Garante que diaria_mao_obra * dias_estimados nunca fique zerado por falha de parâmetro
    /// e que Material + Mão de Obra + Lucro Líquido + Taxas feche exatamente com o Preço Final.
    /// </summary>
    public static FechamentoFinanceiroOrcamento CalcularFechamentoFinanceiro(OrcamentoSalvo o, Oficina? of)
    {
        var usarMo = of?.UsarDiasMaoDeObra ?? true;
        var diaria = of is { ValorDiariaOficina: > 0 } ? of.ValorDiariaOficina : 400m;
        var taxasPct = of is { TaxasPercentual: >= 0 } ? of.TaxasPercentual : 5m;

        var dias = !usarMo
            ? 0m
            : (o.Projeto?.DiasTrabalho > 0
                ? o.Projeto.DiasTrabalho
                : EstimarDiasModulos(o.Projeto?.Modulos));

        var custoMateriais = Math.Round(o.Calculo?.CustoMateriais ?? 0m, 2, MidpointRounding.AwayFromZero);
        var custoMaoDeObraSalvo = o.Calculo?.CustoMaoDeObra ?? 0m;
        var custoMaoDeObra = !usarMo
            ? Math.Round(custoMaoDeObraSalvo, 2, MidpointRounding.AwayFromZero)
            : (custoMaoDeObraSalvo > 0
                ? Math.Round(custoMaoDeObraSalvo, 2, MidpointRounding.AwayFromZero)
                : Math.Round(dias * diaria, 2, MidpointRounding.AwayFromZero));

        var custoTotal = custoMateriais + custoMaoDeObra;
        var valorTaxas = o.Calculo is { ValorTaxas: > 0 }
            ? Math.Round(o.Calculo.ValorTaxas, 2, MidpointRounding.AwayFromZero)
            : Math.Round(o.PrecoFinal * (taxasPct / 100m), 2, MidpointRounding.AwayFromZero);

        // Fechamento contábil exato: Material + Mão de Obra + Lucro Líquido + Taxas == PrecoFinal
        var lucroLiquido = Math.Round(o.PrecoFinal - custoTotal - valorTaxas, 2, MidpointRounding.AwayFromZero);

        return new FechamentoFinanceiroOrcamento(
            DiasTrabalho: dias,
            DiariaAplicada: diaria,
            CustoMateriais: custoMateriais,
            CustoMaoDeObra: custoMaoDeObra,
            CustoTotal: custoTotal,
            TaxasPercentual: taxasPct,
            ValorTaxas: valorTaxas,
            LucroLiquido: lucroLiquido);
    }

    private static void VerificarDisponibilidadeEstoque(ResultadoOrcamento calculo, IReadOnlyList<Insumo> catalogo, List<string> avisos)
    {
        foreach (var mat in calculo.Materiais)
        {
            var insumo = catalogo.FirstOrDefault(i => i.Nome.Equals(mat.Item, StringComparison.OrdinalIgnoreCase));
            if (insumo is null) continue;

            if (insumo.QuantidadeEstoque <= 0)
                avisos.Add($"Estoque ZERADO para '{insumo.Nome}' (necessário: {Formatacao.Num(mat.Quantidade)} {mat.Unidade}).");
            else if (insumo.QuantidadeEstoque < mat.Quantidade)
                avisos.Add($"Saldo insuficiente de '{insumo.Nome}': em estoque {Formatacao.Num(insumo.QuantidadeEstoque)} {insumo.Unidade}, necessário {Formatacao.Num(mat.Quantidade)} {mat.Unidade}.");
        }
    }

    public async Task<OrcamentoSalvo> CriarOrcamentoDeProjetoArquiteturaAsync(
        Guid oficinaId, Guid? operadorId, string? cliente, ProjetoArquiteturaExtraido projetoArq, CancellationToken ct)
    {
        var of = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);

        var modulos = projetoArq.Modulos.Select(m => new ModuloInterpretado
        {
            Descricao = $"{m.Ambiente} - {m.Nome}",
            LarguraM = m.LarguraM,
            AlturaM = m.AlturaM,
            ProfundidadeM = m.ProfundidadeM,
            Quantidade = 1,
            Portas = m.Portas,
            Gavetas = m.Gavetas,
            Prateleiras = m.Prateleiras,
            TemFundo = true,
            AreaExtraM2 = 0
        }).ToList();

        var dias = of.UsarDiasMaoDeObra ? Math.Max(1.0m, Math.Round(modulos.Count * 1.5m, 1)) : 0m;
        var especificacoes = new List<string>
        {
            "Mobiliário fabricado conforme especificações do projeto arquitetônico",
            "Caixaria e frentes estruturadas em MDF padrão de marcenaria",
            "Dobradiças 35mm com amortecedor slow motion integrado",
            "Corrediças telescópicas de extração suave",
            "Montagem e acabamento fino inclusos"
        };
        if (projetoArq.AvisosTecnicos.Count > 0)
        {
            especificacoes.AddRange(projetoArq.AvisosTecnicos.Take(3).Select(a => "Obs: " + a));
        }

        var pedido = new PedidoInterpretado
        {
            EhPedidoDeOrcamento = true,
            Cliente = string.IsNullOrWhiteSpace(cliente) ? "Cliente do Projeto" : cliente,
            Ambiente = projetoArq.ResumoGeral ?? (projetoArq.Modulos.FirstOrDefault()?.Ambiente ?? "Móveis sob medida"),
            DiasTrabalho = dias,
            Modulos = modulos,
            Especificacoes = especificacoes
        };

        var avisos = new List<string>();
        var proj = MontarProjeto(pedido, catalogo, avisos);
        var calc = MotorOrcamento.Calcular(proj, of.Parametros());
        var clienteReg = await repo.ObterOuCriarClientePorNomeAsync(oficinaId, pedido.Cliente, ct);
        return await repo.SalvarOrcamentoAsync(oficinaId, operadorId, $"Projeto arquitetônico: {projetoArq.ResumoGeral}", pedido, calc, ct, clienteReg?.Id);
    }

    /// <summary>Aplica itens de uma nota fiscal: atualiza preços, define estoque mínimo padrão se zerado e dá ENTRADA no estoque.</summary>
    public async Task<int> ImportarNotaAsync(Guid oficinaId, string? fornecedor, IEnumerable<ItemNotaFiscal> itens, string origem, CancellationToken ct)
    {
        var existentes = (await repo.ListarInsumosAsync(oficinaId, ct)).ToDictionary(i => i.Id);
        var n = 0;
        foreach (var item in itens.Where(x => !string.IsNullOrWhiteSpace(x.Nome) && x.Quantidade > 0 && x.PrecoUnitario >= 0))
        {
            var id = await repo.UpsertInsumoAsync(oficinaId, item, fornecedor, origem, ct);
            if (item.Quantidade > 0)
                await repo.RegistrarMovimentacaoEstoqueAsync(oficinaId, id, null, "entrada", item.Quantidade, $"Entrada via nota fiscal - {fornecedor ?? "fornecedor"}", ct);

            if (!existentes.TryGetValue(id, out var ex) || ex.EstoqueMinimo <= 0)
            {
                var minPadrao = item.Categoria switch { "fita" => 20m, "dobradica" => 10m, "puxador" => 6m, "corredica" => 4m, _ => 2m };
                var saldoAtual = (ex?.QuantidadeEstoque ?? 0m) + Math.Max(0m, item.Quantidade);
                await repo.AtualizarEstoqueInsumoAsync(oficinaId, id, saldoAtual, minPadrao, ct);
            }
            n++;
        }
        return n;
    }

    /// <summary>Gera uma variação do orçamento (ex.: econômica = margem menor, premium = margem maior) sem chamar IA.</summary>
    public async Task<OrcamentoSalvo?> CriarVariacaoAsync(Guid oficinaId, Guid orcamentoId, string tipo, CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null) return null;
        var of = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);

        var (delta, rotulo) = tipo == "premium" ? (10m, "Opção Premium") : (-8m, "Opção Econômica");
        var parametros = of.Parametros() with { MargemLucroPercentual = Math.Max(5m, of.MargemLucroPercentual + delta) };
        var pedido = orc.Projeto with { Cliente = $"{orc.ClienteNome} ({rotulo})" };
        var avisos = new List<string>();
        var calculo = MotorOrcamento.Calcular(MontarProjeto(pedido, catalogo, avisos), parametros);
        return await repo.SalvarOrcamentoAsync(oficinaId, null, $"Variação {rotulo} do orçamento #{orc.Numero}", pedido, calculo, ct, orc.ClienteId);
    }

    public async Task<(byte[] Pdf, OrcamentoSalvo Orcamento)?> GerarPdfClienteAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct, bool marcarComoEnviado = true)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null || orc.Status == "cancelado") return null;
        var of = await repo.ObterOficinaAsync(oficinaId, ct);

        var doc = new DocumentoCliente
        {
            NomeOficina = of.Nome,
            Contato = of.Contato,
            Logo = await logo.BaixarAsync(of.LogoUrl, ct),
            CorPrimaria = of.CorPrimaria,
            Numero = orc.Numero,
            Data = DateOnly.FromDateTime(orc.CriadoEm.ToOffset(TimeSpan.FromHours(-3)).DateTime),
            Cliente = orc.ClienteNome,
            Ambiente = orc.Projeto.Ambiente ?? "Móveis sob medida",
            Itens = orc.Projeto.Modulos.Select(Formatacao.DescreverModulo).ToList(),
            Especificacoes = orc.Projeto.Especificacoes,
            PrazoEntregaDias = orc.Projeto.PrazoEntregaDias ?? of.PrazoPadraoDias,
            CondicoesPagamento = !string.IsNullOrWhiteSpace(orc.Projeto.CondicoesPagamento)
                ? orc.Projeto.CondicoesPagamento.Trim()
                : of.CondicoesPagamento,
            ValidadeDias = of.ValidadeOrcamentoDias,
            ValorTotal = orc.PrecoFinal,
        };
        var bytes = pdf.GerarOrcamentoCliente(doc);
        if (marcarComoEnviado && orc.Status == "rascunho")
            await repo.AtualizarStatusOrcamentoAsync(oficinaId, orc.Id, "enviado", ct);
        return (bytes, orc);
    }

    public async Task<(OrcamentoSalvo Orcamento, List<string> Avisos)> AtualizarRascunhoAsync(
        Guid oficinaId, Guid orcamentoId, string? clienteNome, string? ambiente, decimal? diasTrabalho,
        int? prazoEntregaDias, string? condicoesPagamento, decimal? sinalPercentual, int? numeroParcelas,
        bool recalcularComCatalogoAtual, CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct)
            ?? throw new KeyNotFoundException("Orçamento não encontrado.");
        if (orc.Status != "rascunho")
            throw new InvalidOperationException("Somente orçamentos em rascunho podem ser editados ou recalculados.");

        var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);

        var pedidoBase = orc.Projeto;
        if (recalcularComCatalogoAtual)
        {
            var idsValidos = catalogo.Select(c => c.Id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            pedidoBase = pedidoBase with
            {
                FitaInsumoId = pedidoBase.FitaInsumoId is not null && idsValidos.Contains(pedidoBase.FitaInsumoId) ? pedidoBase.FitaInsumoId : null,
                DobradicaInsumoId = pedidoBase.DobradicaInsumoId is not null && idsValidos.Contains(pedidoBase.DobradicaInsumoId) ? pedidoBase.DobradicaInsumoId : null,
                CorredicaInsumoId = pedidoBase.CorredicaInsumoId is not null && idsValidos.Contains(pedidoBase.CorredicaInsumoId) ? pedidoBase.CorredicaInsumoId : null,
                PuxadorInsumoId = pedidoBase.PuxadorInsumoId is not null && idsValidos.Contains(pedidoBase.PuxadorInsumoId) ? pedidoBase.PuxadorInsumoId : null,
                Modulos = pedidoBase.Modulos.Select(m => m with
                {
                    ChapaInsumoId = m.ChapaInsumoId is not null && idsValidos.Contains(m.ChapaInsumoId) ? m.ChapaInsumoId : null,
                    FundoInsumoId = m.FundoInsumoId is not null && idsValidos.Contains(m.FundoInsumoId) ? m.FundoInsumoId : null,
                }).ToList()
            };
        }

        var clienteFinal = !string.IsNullOrWhiteSpace(clienteNome) ? clienteNome.Trim() : orc.ClienteNome;
        var pedidoAtualizado = pedidoBase with
        {
            Cliente = clienteFinal,
            Ambiente = !string.IsNullOrWhiteSpace(ambiente) ? ambiente.Trim() : pedidoBase.Ambiente,
            DiasTrabalho = diasTrabalho.HasValue ? Math.Max(0m, diasTrabalho.Value) : pedidoBase.DiasTrabalho,
            PrazoEntregaDias = prazoEntregaDias.HasValue ? (prazoEntregaDias.Value > 0 ? prazoEntregaDias.Value : null) : pedidoBase.PrazoEntregaDias,
            CondicoesPagamento = condicoesPagamento is not null ? (string.IsNullOrWhiteSpace(condicoesPagamento) ? null : condicoesPagamento.Trim()) : pedidoBase.CondicoesPagamento,
            SinalPercentual = sinalPercentual.HasValue ? (sinalPercentual.Value > 0 ? Math.Clamp(sinalPercentual.Value, 0m, 100m) : null) : pedidoBase.SinalPercentual,
            NumeroParcelas = numeroParcelas.HasValue ? (numeroParcelas.Value > 0 ? Math.Clamp(numeroParcelas.Value, 1, 24) : null) : pedidoBase.NumeroParcelas,
        };

        var avisos = new List<string>();
        var pedidoAjustado = GarantirDiasTrabalhoCoerentes(pedidoAtualizado, oficina, avisos);
        var projeto = MontarProjeto(pedidoAjustado, catalogo, avisos);
        var calculo = MotorOrcamento.Calcular(projeto, oficina.Parametros());
        VerificarDisponibilidadeEstoque(calculo, catalogo, avisos);

        var clienteReg = await repo.ObterOuCriarClientePorNomeAsync(oficinaId, clienteFinal, ct);
        var atualizado = await repo.AtualizarOrcamentoRascunhoAsync(
            oficinaId, orcamentoId, clienteFinal, clienteReg?.Id ?? orc.ClienteId, pedidoAjustado, calculo, ct)
            ?? throw new InvalidOperationException("Não foi possível atualizar o rascunho (verifique se o status ainda é rascunho).");

        return (atualizado, avisos);
    }

    public async Task<(byte[] Pdf, OrcamentoSalvo Orcamento)?> GerarOrdemDeServicoPdfAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null || orc.Status == "cancelado") return null;
        var of = await repo.ObterOficinaAsync(oficinaId, ct);
        var bytes = pdf.GerarOrdemDeServico(orc, of);
        return (bytes, orc);
    }

    public async Task<ResultadoTransicaoStatus> AlterarStatusAsync(Guid oficinaId, Guid orcamentoId, string novoStatus, CancellationToken ct, bool forcarSemSaldo = false)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null) throw new InvalidOperationException("Orçamento não encontrado.");

        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
        var porId = catalogo.ToDictionary(i => i.Id);
        var porNorm = catalogo.GroupBy(i => Normalizador.Normalizar(i.Nome)).ToDictionary(g => g.Key, g => g.First());

        var itensAgrupados = new Dictionary<Guid, decimal>();
        var naoEncontrados = new List<string>();
        foreach (var mat in orc.Calculo?.Materiais ?? [])
        {
            if (mat.Quantidade <= 0 || string.Equals(mat.Unidade, "vb", StringComparison.OrdinalIgnoreCase))
                continue;

            Insumo? insumo = null;
            if (!string.IsNullOrWhiteSpace(mat.InsumoId) && Guid.TryParse(mat.InsumoId, out var gid))
                porId.TryGetValue(gid, out insumo);
            if (insumo is null)
                porNorm.TryGetValue(Normalizador.Normalizar(mat.Item), out insumo);

            if (insumo is not null)
                itensAgrupados[insumo.Id] = itensAgrupados.GetValueOrDefault(insumo.Id, 0m) + mat.Quantidade;
            else if (!string.IsNullOrWhiteSpace(mat.Item) && !naoEncontrados.Contains(mat.Item, StringComparer.OrdinalIgnoreCase))
                naoEncontrados.Add(mat.Item);
        }

        var itens = itensAgrupados.Select(kv => new ItemBaixaEstoque(kv.Key, kv.Value)).ToList();
        var resultado = await repo.TransicionarStatusOrcamentoAtomicoAsync(oficinaId, orcamentoId, novoStatus, itens, forcarSemSaldo, ct);

        if (resultado.Ok && naoEncontrados.Count > 0 && novoStatus is "aprovado" or "em_producao")
        {
            var avisoNaoCatalogados = itens.Count == 0
                ? $"Nenhum item foi baixado do estoque porque os materiais do orçamento não estão cadastrados/vinculados no catálogo: {string.Join(", ", naoEncontrados)}."
                : $"Os seguintes materiais não foram baixados do estoque por não estarem cadastrados/vinculados no catálogo: {string.Join(", ", naoEncontrados)}.";

            var avisoFinal = string.IsNullOrWhiteSpace(resultado.Aviso)
                ? avisoNaoCatalogados
                : $"{resultado.Aviso} {avisoNaoCatalogados}";
            return resultado with { Aviso = avisoFinal };
        }

        return resultado;
    }

    private static readonly Dictionary<string, InsumoPreco> PadroesSugeridosSistema = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chapa"] = new InsumoPreco("sugerido:chapa", "Chapa MDF 15mm (Padrão sugerido do sistema)", "chapa", 250.00m),
        ["fundo"] = new InsumoPreco("sugerido:fundo", "Chapa Fundo MDF 6mm (Padrão sugerido do sistema)", "chapa", 110.00m),
        ["fita"] = new InsumoPreco("sugerido:fita", "Fita de Borda (Padrão sugerido do sistema)", "metro", 1.80m),
        ["dobradica"] = new InsumoPreco("sugerido:dobradica", "Dobradiça 35mm (Padrão sugerido do sistema)", "un", 8.50m),
        ["corredica"] = new InsumoPreco("sugerido:corredica", "Corrediça Telescópica (Padrão sugerido do sistema)", "par", 32.00m),
        ["puxador"] = new InsumoPreco("sugerido:puxador", "Puxador Padrão (Padrão sugerido do sistema)", "un", 18.00m),
    };

    /// <summary>Converte a interpretação da IA em projeto calculável, validando os ids contra o catálogo real.</summary>
    public static Projeto MontarProjeto(PedidoInterpretado pedido, IReadOnlyList<Insumo> catalogo, List<string> avisos)
    {
        var porId = catalogo.ToDictionary(i => i.Id.ToString(), StringComparer.OrdinalIgnoreCase);
        var categoriasAvisadas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        InsumoPreco? Resolver(string? id, string categoria, string rotulo)
        {
            if (id is not null && porId.TryGetValue(id, out var i) && i.Categoria == categoria) return i.ParaPreco();
            var fallback = catalogo.Where(x => x.Categoria == categoria).OrderByDescending(x => x.Padrao).FirstOrDefault();
            if (fallback is not null) return fallback.ParaPreco();

            if (PadroesSugeridosSistema.TryGetValue(categoria, out var sugerido))
            {
                if (categoriasAvisadas.Add(categoria))
                    avisos.Add($"⚠️ {rotulo} não cadastrado no catálogo: aplicado valor de referência padrão sugerido do sistema ({Formatacao.Moeda(sugerido.PrecoCusto)}/{sugerido.Unidade}). Cadastre o item no Estoque para usar seu custo real e controlar compras/baixa.");
                return sugerido;
            }

            if (categoriasAvisadas.Add(categoria))
                avisos.Add($"⚠️ {rotulo} não encontrado no catálogo.");
            return null;
        }

        var modulos = pedido.Modulos.Select(m => new Modulo
        {
            Descricao = string.IsNullOrWhiteSpace(m.Descricao) ? "Módulo" : m.Descricao,
            LarguraM = m.LarguraM,
            AlturaM = m.AlturaM,
            ProfundidadeM = m.ProfundidadeM,
            Quantidade = Math.Max(1, m.Quantidade),
            Portas = m.Portas,
            Gavetas = m.Gavetas,
            Prateleiras = m.Prateleiras,
            TemFundo = m.TemFundo,
            AreaExtraM2 = m.AreaExtraM2,
            Chapa = Resolver(m.ChapaInsumoId, "chapa", "Chapa MDF")
                    ?? PadroesSugeridosSistema["chapa"],
            ChapaFundo = m.TemFundo ? Resolver(m.FundoInsumoId, "fundo", "Chapa de Fundo") : null,
        }).ToList();

        var avulsos = pedido.ItensAvulsos
            .Where(a => a.Quantidade > 0 && porId.ContainsKey(a.InsumoId))
            .Select(a => new ItemAvulso(porId[a.InsumoId].ParaPreco(), a.Quantidade))
            .ToList();

        return new Projeto
        {
            Cliente = pedido.Cliente ?? "Cliente",
            Ambiente = pedido.Ambiente ?? "",
            Modulos = modulos,
            DiasTrabalho = pedido.DiasTrabalho,
            FitaBorda = Resolver(pedido.FitaInsumoId, "fita", "Fita de borda"),
            Dobradica = Resolver(pedido.DobradicaInsumoId, "dobradica", "Dobradiça"),
            Corredica = Resolver(pedido.CorredicaInsumoId, "corredica", "Corrediça"),
            Puxador = Resolver(pedido.PuxadorInsumoId, "puxador", "Puxador"),
            ItensAvulsos = avulsos,
        };
    }
}

/// <summary>Orquestra a conversa do marceneiro, independente do canal (Telegram, WhatsApp, web).</summary>
public sealed class ConversaService(IRepositorio repo, IAssistenteIa ia, OrcamentoService orcamentos, AssistenteErpService erp)
{
    private const string Ajuda =
        "🪚 <b>MarcenariaAssistente</b>\n\n" +
        "📸 <b>Foto ou PDF da nota fiscal</b> → atualizo os preços dos insumos.\n" +
        "🎙️ <b>Áudio ou texto</b> com o pedido → monto o orçamento. Ex.:\n" +
        "<i>\"Orçamento pro Sr. Carlos, balcão de cozinha 2 m x 85 cm, 3 gavetas e 2 portas, MDF branco 15mm, 2 dias de trabalho\"</i>\n\n" +
        "<b>Comandos</b>\n" +
        "/insumos - preços cadastrados\n" +
        "/preco &lt;parte do nome&gt; &lt;valor&gt; - ajusta um preço\n" +
        "/config - ver parâmetros | /config margem 35\n" +
        "/orcamentos - últimos orçamentos";

    private static readonly Dictionary<string, (string Coluna, decimal Min, decimal Max)> CamposNumericos = new()
    {
        ["margem"] = ("margem_lucro_percentual", 0, 300),
        ["diaria"] = ("valor_diaria_oficina", 0, 100000),
        ["taxas"] = ("taxas_percentual", 0, 50),
        ["aproveitamento"] = ("aproveitamento_chapa_pct", 50, 100),
        ["perdafita"] = ("perda_fita_percentual", 0, 100),
        ["diversos"] = ("insumos_diversos_pct", 0, 50),
        ["prazo"] = ("prazo_padrao_dias", 1, 365),
        ["validade"] = ("validade_orcamento_dias", 1, 365),
    };

    private static readonly Dictionary<string, string> CamposTexto = new()
    {
        ["nome"] = "nome", ["contato"] = "contato", ["pagamento"] = "condicoes_pagamento", ["logo"] = "logo_url",
    };

    public async Task<IReadOnlyList<RespostaSaida>> ProcessarAsync(MensagemEntrada msg, CancellationToken ct)
    {
        var operador = await repo.ObterOperadorAsync(msg.Canal, msg.RemetenteId, ct);
        if (operador is null)
            return [RespostaSaida.Texto($"🔒 Acesso não autorizado.\nSeu identificador: <code>{Formatacao.H(msg.RemetenteId)}</code>\nPeça ao administrador para liberar.")];

        if (msg.Acao is not null) return await ProcessarAcaoAsync(operador, msg.Acao, ct);

        var texto = msg.Texto?.Trim();
        if (texto is not null && texto.StartsWith('/')) return await ProcessarComandoAsync(operador, texto, ct);

        return msg.Anexo switch
        {
            TipoAnexo.Imagem or TipoAnexo.Pdf => await ProcessarNotaFiscalAsync(operador, msg, ct),
            TipoAnexo.Audio => await ProcessarPedidoAsync(operador, null, msg, ct),
            _ when !string.IsNullOrWhiteSpace(texto) => await ProcessarPedidoAsync(operador, texto, null, ct),
            _ => [RespostaSaida.Texto("Não entendi esse tipo de mensagem. Mande /ajuda.")],
        };
    }

    // ---------------- Nota fiscal ----------------

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarNotaFiscalAsync(Operador op, MensagemEntrada msg, CancellationToken ct)
    {
        var (dados, mime) = await msg.BaixarAnexo!(ct);
        var nota = await ia.ExtrairNotaFiscalAsync(dados, mime, ct);
        if (nota.EhNotaFiscal && nota.Itens.Count > 0)
        {
            var id = await repo.SalvarNotaFiscalAsync(op.OficinaId, op.Id, nota, ct);
            var sb = new StringBuilder($"📦 <b>Nota de {Formatacao.H(nota.Fornecedor ?? "fornecedor não identificado")}</b>\n\n");
            foreach (var i in nota.Itens)
                sb.AppendLine($"• {Formatacao.H(i.Nome)} <i>({i.Categoria})</i>: {i.Quantidade:0.##} {i.Unidade} × {Formatacao.Moeda(i.PrecoUnitario)}");
            sb.AppendLine("\nConfere? Ao salvar, os preços são atualizados e os itens entram no estoque.");
            return [RespostaSaida.Texto(sb.ToString(), new Botao("✅ Salvar preços e estoque", $"nf:ok:{id}"), new Botao("❌ Descartar", $"nf:x:{id}"))];
        }

        // Não é nota fiscal -> tenta interpretar como Projeto de Arquitetura / Planta (PDF ou foto)
        var oficina = await repo.ObterOficinaAsync(op.OficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(op.OficinaId, ct);
        var padroes = (await repo.ListarPadroesAsync(op.OficinaId, ct)).Where(p => p.Ativo).Select(p => $"[{p.Titulo}]\n{p.Conteudo}");
        var diretrizes = string.Join("\n\n", new[] { oficina.DiretrizesIa }.Concat(padroes).Where(s => !string.IsNullOrWhiteSpace(s)));

        var proj = await ia.InterpretarProjetoArquiteturaAsync(dados, mime, catalogo, diretrizes, ct);
        if (proj.EhProjetoValido && proj.Modulos.Count > 0)
        {
            var cliente = !string.IsNullOrWhiteSpace(msg.Texto) ? msg.Texto.Trim() : "Cliente do Projeto";
            var orc = await orcamentos.CriarOrcamentoDeProjetoArquiteturaAsync(op.OficinaId, op.Id, cliente, proj, ct);
            var sbProj = new StringBuilder($"📐 <b>Projeto lido com sucesso!</b> ({proj.Modulos.Count} módulo(s))\n");
            if (!string.IsNullOrWhiteSpace(proj.ResumoGeral))
                sbProj.AppendLine($"<i>{Formatacao.H(proj.ResumoGeral)}</i>\n");
            sbProj.Append(Formatacao.ResumoInterno(orc, oficina));
            return [RespostaSaida.Texto(sbProj.ToString(),
                new Botao("📄 PDF do cliente", $"orc:g:{orc.Id}"),
                new Botao("🔨 Ficha de Corte / OS", $"orc:os:{orc.Id}"),
                new Botao("📋 Pedido Madeireira", $"orc:m:{orc.Id}"),
                new Botao("✅ Aprovar (Baixa Estoque)", $"orc:st:aprovado:{orc.Id}"),
                new Botao("🗑️ Cancelar", $"orc:st:cancelado:{orc.Id}"))];
        }

        return [RespostaSaida.Texto("Não consegui identificar uma nota fiscal nem um projeto/planta nesse arquivo. Tente enviar um PDF ou foto mais nítida.")];
    }

    // ---------------- Pedido de orçamento (com prévia e aprovação obrigatória) ----------------

    private sealed record PreviaPendenteCanal(
        Guid OficinaId,
        Guid? OperadorId,
        string Tipo,
        DateTimeOffset CriadoEm,
        PreviaOrcamentoCalculado? PreviaOrcamento = null,
        string? PedidoOriginal = null,
        PreviaMovimentacaoEstoque? PreviaEstoque = null,
        PreviaLancamentoCaixa? PreviaCaixa = null);

    private static readonly ConcurrentDictionary<Guid, PreviaPendenteCanal> PreviasPendentes = new();

    private static Guid RegistrarPreviaCanal(PreviaPendenteCanal previa)
    {
        var limite = DateTimeOffset.UtcNow.AddMinutes(-30);
        foreach (var kv in PreviasPendentes)
        {
            if (kv.Value.CriadoEm < limite)
                PreviasPendentes.TryRemove(kv.Key, out _);
        }
        var id = Guid.NewGuid();
        PreviasPendentes[id] = previa;
        return id;
    }

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarPedidoAsync(Operador op, string? texto, MensagemEntrada? audioMsg, CancellationToken ct)
    {
        byte[]? audio = null; string? mime = null;
        if (audioMsg?.BaixarAnexo is not null) (audio, mime) = await audioMsg.BaixarAnexo(ct);

        if (!string.IsNullOrWhiteSpace(texto) && audio is null)
        {
            var intencao = await erp.ClassificarIntencaoAsync(texto, null, ct);
            if (intencao.Intencao == "consulta_erp")
            {
                var (respostaConsulta, _, _) = await erp.ResponderConsultaAsync(op.OficinaId, texto, null, intencao, ct);
                return [RespostaSaida.Texto(Formatacao.H(respostaConsulta))];
            }

            if (intencao.Intencao == "movimentacao_estoque")
            {
                var (movExtraida, previaMov) = await erp.PrepararPreviaMovimentacaoEstoqueAsync(op.OficinaId, texto, ct);
                if (previaMov is null)
                    return [RespostaSaida.Texto(Formatacao.H(movExtraida.MensagemAoUsuario ?? "Informe qual insumo e a quantidade para dar entrada ou baixa no estoque."))];

                var prevId = RegistrarPreviaCanal(new PreviaPendenteCanal(op.OficinaId, op.Id, "estoque", DateTimeOffset.UtcNow, PreviaEstoque: previaMov));
                var sbMov = new StringBuilder(previaMov.TipoOperacao == "saida" ? "📤 <b>Prévia de BAIXA no Estoque</b>\n" : "📥 <b>Prévia de ENTRADA no Estoque</b>\n");
                sbMov.AppendLine($"<i>Motivo/Fornecedor: {Formatacao.H(previaMov.FornecedorOuMotivo)}</i>\n");
                foreach (var it in previaMov.Itens)
                    sbMov.AppendLine($"• {Formatacao.H(it.Nome)}: {Formatacao.Num(it.Quantidade)} {it.Unidade} (saldo: {Formatacao.Num(it.SaldoAtual)} → <b>{Formatacao.Num(it.SaldoProjetado)}</b>)");
                if (previaMov.Avisos.Count > 0)
                    sbMov.AppendLine("\n⚠️ " + string.Join("\n⚠️ ", previaMov.Avisos.Select(Formatacao.H)));
                sbMov.AppendLine("\n<b>Posso confirmar no estoque?</b>");

                return [RespostaSaida.Texto(sbMov.ToString(),
                    new Botao("✅ Confirmar Estoque", $"est_prev:ok:{prevId}"),
                    new Botao("❌ Descartar", $"est_prev:x:{prevId}"))];
            }

            if (intencao.Intencao == "lancamento_caixa")
            {
                var (cxExtraido, previaCx) = await erp.PrepararPreviaLancamentoCaixaAsync(op.OficinaId, texto, ct);
                if (previaCx is null)
                    return [RespostaSaida.Texto(Formatacao.H(cxExtraido.MensagemAoUsuario ?? "Informe a descrição e o valor do lançamento no Caixa."))];

                var prevId = RegistrarPreviaCanal(new PreviaPendenteCanal(op.OficinaId, op.Id, "caixa", DateTimeOffset.UtcNow, PreviaCaixa: previaCx));
                var sbCx = new StringBuilder(previaCx.Tipo == "saida" ? "📤 <b>Prévia de SAÍDA no Caixa</b>\n" : "📥 <b>Prévia de ENTRADA no Caixa</b>\n");
                sbCx.AppendLine($"• <b>Valor:</b> {Formatacao.Moeda(previaCx.Valor)} ({Formatacao.H(previaCx.FormaPagamento.ToUpperInvariant())})");
                sbCx.AppendLine($"• <b>Descrição:</b> {Formatacao.H(previaCx.Descricao)}");
                if (!string.IsNullOrWhiteSpace(previaCx.ClienteNome))
                    sbCx.AppendLine($"• <b>Cliente:</b> {Formatacao.H(previaCx.ClienteNome)}");
                if (previaCx.OrcamentoNumero.HasValue)
                    sbCx.AppendLine($"• <b>Orçamento:</b> #{previaCx.OrcamentoNumero}");
                sbCx.AppendLine("\n<b>Posso lançar no Caixa?</b>");

                return [RespostaSaida.Texto(sbCx.ToString(),
                    new Botao("✅ Confirmar no Caixa", $"cx_prev:ok:{prevId}"),
                    new Botao("❌ Descartar", $"cx_prev:x:{prevId}"))];
            }
        }

        var (pedido, previaOrc) = await orcamentos.SimularOrcamentoAsync(op.OficinaId, texto, audio, mime, ct);
        if (previaOrc is null)
        {
            var msg = pedido.MensagemAoUsuario ?? "Me conte o que vai fabricar (móvel, medidas, material, dias de trabalho) que eu monto o orçamento. /ajuda";
            return [RespostaSaida.Texto(Formatacao.H(msg))];
        }

        var respostas = new List<RespostaSaida>();
        if (pedido.Transcricao is not null && audio is not null)
            respostas.Add(RespostaSaida.Texto($"🎙️ <i>{Formatacao.H(pedido.Transcricao)}</i>"));

        var original = texto ?? pedido.Transcricao ?? "(áudio)";
        var prevOrcId = RegistrarPreviaCanal(new PreviaPendenteCanal(op.OficinaId, op.Id, "orcamento", DateTimeOffset.UtcNow, PreviaOrcamento: previaOrc, PedidoOriginal: original));
        var textoPrevia = $"📋 <b>Rascunho de Orçamento (aguardando sua aprovação)</b>\n\n<pre>{Formatacao.H(previaOrc.ResumoTexto)}</pre>\n\n<b>Posso salvar na esteira?</b>";

        respostas.Add(RespostaSaida.Texto(textoPrevia,
            new Botao("✅ Salvar Orçamento", $"orc_prev:ok:{prevOrcId}"),
            new Botao("❌ Descartar", $"orc_prev:x:{prevOrcId}")));
        return respostas;
    }

    // ---------------- Botões ----------------

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarAcaoAsync(Operador op, string acao, CancellationToken ct)
    {
        var partes = acao.Split(':');
        if (partes.Length < 3 || !Guid.TryParse(partes[^1], out var id)) return [RespostaSaida.Texto("Ação inválida.")];

        switch (partes[0], partes[1])
        {
            case ("nf", "ok"):
            {
                var nota = await repo.ObterNotaFiscalAsync(op.OficinaId, id, ct);
                if (nota is null || nota.Status != "pendente") return [RespostaSaida.Texto("Essa nota já foi processada.")];
                await orcamentos.ImportarNotaAsync(op.OficinaId, nota.Fornecedor, nota.Itens, "nota_fiscal", ct);
                await repo.AtualizarStatusNotaFiscalAsync(op.OficinaId, id, "aplicada", ct);
                return [RespostaSaida.Texto($"✅ {nota.Itens.Count} item(ns) atualizado(s) e dado entrada no estoque.")];
            }
            case ("nf", "x"):
                await repo.AtualizarStatusNotaFiscalAsync(op.OficinaId, id, "descartada", ct);
                return [RespostaSaida.Texto("Nota descartada.")];
            case ("orc", "g"):
            {
                var r = await orcamentos.GerarPdfClienteAsync(op.OficinaId, id, ct);
                if (r is null) return [RespostaSaida.Texto("Orçamento não encontrado ou cancelado.")];
                var (bytes, orc) = r.Value;
                var nome = $"Orcamento-{orc.Numero}-{Arquivo(orc.ClienteNome)}.pdf";
                return [new RespostaSaida { Documento = bytes, NomeDocumento = nome, TextoHtml = $"📄 <b>Selecionado: PDF do Cliente</b>\nOrçamento #{orc.Numero} pronto para encaminhar ao cliente (status: <b>ENVIADO</b>). Os demais botões acima continuam disponíveis." }];
            }
            case ("orc", "os"):
            {
                var r = await orcamentos.GerarOrdemDeServicoPdfAsync(op.OficinaId, id, ct);
                if (r is null) return [RespostaSaida.Texto("Orçamento não encontrado ou cancelado.")];
                var (bytes, orc) = r.Value;
                var nome = $"OrdemServico-{orc.Numero}-{Arquivo(orc.ClienteNome)}.pdf";
                return [new RespostaSaida { Documento = bytes, NomeDocumento = nome, TextoHtml = $"🔨 <b>Selecionado: Ficha de Corte / OS</b>\nOrdem de Serviço #{orc.Numero} pronta para a oficina." }];
            }
            case ("orc", "m"):
            {
                var orc = await repo.ObterOrcamentoAsync(op.OficinaId, id, ct);
                if (orc is null) return [RespostaSaida.Texto("Orçamento não encontrado.")];
                var of = await repo.ObterOficinaAsync(op.OficinaId, ct);
                var pedidoTexto = Formatacao.GerarPedidoMadeireiraTexto(orc, of);
                return [RespostaSaida.Texto($"📋 <b>Selecionado: Pedido Madeireira (Orçamento #{orc.Numero})</b>\nCopie e envie no WhatsApp:\n\n<pre>{Formatacao.H(pedidoTexto)}</pre>")];
            }
            case ("orc", "st"):
            {
                var partesSub = acao.Split(':');
                if (partesSub.Length == 4 && Guid.TryParse(partesSub[3], out var orcId))
                {
                    var novoStatus = partesSub[2];
                    var res = await orcamentos.AlterarStatusAsync(op.OficinaId, orcId, novoStatus, ct, forcarSemSaldo: false);
                    if (!res.Ok && res.Codigo == "SALDO_INSUFICIENTE")
                    {
                        var listaFalt = string.Join("\n", res.Faltantes.Select(f => $"• {Formatacao.H(f.Nome)}: tem {Formatacao.Num(f.SaldoAtual)} {f.Unidade}, precisa {Formatacao.Num(f.Necessario)}"));
                        return [RespostaSaida.Texto($"⚠️ <b>Saldo insuficiente para aprovar este orçamento:</b>\n\n{listaFalt}\n\nReponha o estoque ou confirme pela tela Web se desejar aprovar mesmo assim.")];
                    }
                    var msgRetorno = $"✅ <b>Selecionado: {res.Status.ToUpper()}</b>\nStatus do orçamento atualizado para <b>{res.Status.ToUpper()}</b>.";
                    if (!string.IsNullOrWhiteSpace(res.Aviso)) msgRetorno += $"\n\n{Formatacao.H(res.Aviso)}";
                    return [RespostaSaida.Texto(msgRetorno)];
                }
                return [RespostaSaida.Texto("Ação de status inválida.")];
            }
            case ("orc", "x"):
                await repo.AtualizarStatusOrcamentoAsync(op.OficinaId, id, "cancelado", ct);
                return [RespostaSaida.Texto("Orçamento cancelado.")];
            case ("orc_prev", "ok"):
            {
                if (!PreviasPendentes.TryRemove(id, out var prev) || prev.OficinaId != op.OficinaId || prev.PreviaOrcamento is null)
                    return [RespostaSaida.Texto("Esta prévia de orçamento já foi processada ou expirou.")];

                var (orc, avisos) = await orcamentos.ConfirmarOrcamentoPreviaAsync(
                    op.OficinaId, op.Id, prev.PreviaOrcamento.Cliente, prev.PreviaOrcamento.DiasTrabalho,
                    prev.PreviaOrcamento.Pedido, prev.PedidoOriginal ?? "", ct);
                var oficina = await repo.ObterOficinaAsync(op.OficinaId, ct);
                var resumo = Formatacao.ResumoInterno(orc, oficina);
                if (avisos.Count > 0) resumo += "\n\n⚠️ <b>Avisos:</b>\n" + string.Join("\n", avisos.Select(a => "• " + Formatacao.H(a)));

                return [RespostaSaida.Texto($"🎉 <b>Orçamento #{orc.Numero} salvo na esteira!</b>\n\n" + resumo,
                    new Botao("📄 PDF do cliente", $"orc:g:{orc.Id}"),
                    new Botao("🔨 Ficha de Corte / OS", $"orc:os:{orc.Id}"),
                    new Botao("📋 Pedido Madeireira", $"orc:m:{orc.Id}"),
                    new Botao("✅ Aprovar (Baixa Estoque)", $"orc:st:aprovado:{orc.Id}"),
                    new Botao("🗑️ Cancelar", $"orc:st:cancelado:{orc.Id}"))];
            }
            case ("orc_prev", "x"):
                PreviasPendentes.TryRemove(id, out _);
                return [RespostaSaida.Texto("Rascunho de orçamento descartado (não foi salvo).")];
            case ("est_prev", "ok"):
            {
                if (!PreviasPendentes.TryRemove(id, out var prev) || prev.OficinaId != op.OficinaId || prev.PreviaEstoque is null)
                    return [RespostaSaida.Texto("Esta prévia de estoque já foi processada ou expirou.")];

                var (_, msgEst) = await erp.ConfirmarMovimentacaoEstoqueAsync(
                    op.OficinaId, prev.PreviaEstoque.TipoOperacao, prev.PreviaEstoque.FornecedorOuMotivo, prev.PreviaEstoque.Itens, ct);
                return [RespostaSaida.Texto(Formatacao.H(msgEst))];
            }
            case ("est_prev", "x"):
                PreviasPendentes.TryRemove(id, out _);
                return [RespostaSaida.Texto("Movimentação de estoque descartada.")];
            case ("cx_prev", "ok"):
            {
                if (!PreviasPendentes.TryRemove(id, out var prev) || prev.OficinaId != op.OficinaId || prev.PreviaCaixa is null)
                    return [RespostaSaida.Texto("Esta prévia de caixa já foi processada ou expirou.")];

                var (_, msgCx) = await erp.ConfirmarLancamentoCaixaAsync(op.OficinaId, prev.PreviaCaixa, ct);
                return [RespostaSaida.Texto(Formatacao.H(msgCx))];
            }
            case ("cx_prev", "x"):
                PreviasPendentes.TryRemove(id, out _);
                return [RespostaSaida.Texto("Lançamento no Caixa descartado.")];
            default:
                return [RespostaSaida.Texto("Ação desconhecida.")];
        }
    }

    // ---------------- Comandos ----------------

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarComandoAsync(Operador op, string texto, CancellationToken ct)
    {
        var partes = texto.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var comando = partes[0].Split('@')[0].ToLowerInvariant();
        var args = partes.Length > 1 ? partes[1] : "";

        switch (comando)
        {
            case "/start" or "/ajuda" or "/help":
                return [RespostaSaida.Texto($"Olá, {Formatacao.H(op.Nome)}! 👋\n\n{Ajuda}")];

            case "/insumos":
            {
                var lista = await repo.ListarInsumosAsync(op.OficinaId, ct);
                if (lista.Count == 0) return [RespostaSaida.Texto("Nenhum insumo cadastrado ainda. Mande a foto de uma nota fiscal.")];
                var sb = new StringBuilder("📋 <b>Insumos</b>\n");
                foreach (var g in lista.GroupBy(i => i.Categoria))
                {
                    sb.AppendLine($"\n<b>{g.Key}</b>");
                    foreach (var i in g)
                        sb.AppendLine($"• {Formatacao.H(i.Nome)}: {Formatacao.Moeda(i.PrecoCusto)}/{i.Unidade}{(i.Padrao ? " ⭐" : "")} <i>({i.AtualizadoEm:dd/MM})</i>");
                }
                return [RespostaSaida.Texto(sb.ToString())];
            }

            case "/preco":
                return [RespostaSaida.Texto(await AjustarPrecoAsync(op, args, ct))];

            case "/config":
                return [RespostaSaida.Texto(await ConfigAsync(op, args, ct))];

            case "/orcamentos":
            {
                var lista = await repo.ListarOrcamentosAsync(op.OficinaId, 10, ct);
                if (lista.Count == 0) return [RespostaSaida.Texto("Nenhum orçamento ainda.")];
                var sb = new StringBuilder("🗂️ <b>Últimos orçamentos</b>\n");
                foreach (var o in lista)
                    sb.AppendLine($"#{o.Numero} {o.CriadoEm.ToOffset(TimeSpan.FromHours(-3)):dd/MM} - {Formatacao.H(o.ClienteNome)} - {Formatacao.Moeda(o.PrecoFinal)} <i>({o.Status})</i>");
                return [RespostaSaida.Texto(sb.ToString())];
            }

            default:
                return [RespostaSaida.Texto(Ajuda)];
        }
    }

    private async Task<string> AjustarPrecoAsync(Operador op, string args, CancellationToken ct)
    {
        var idx = args.LastIndexOf(' ');
        if (idx <= 0 || !TryDecimal(args[(idx + 1)..], out var valor) || valor < 0)
            return "Uso: /preco &lt;parte do nome&gt; &lt;valor&gt;\nEx.: <code>/preco dobradiça 9,90</code>";

        var busca = Normalizador.Normalizar(args[..idx]);
        var lista = await repo.ListarInsumosAsync(op.OficinaId, ct);
        var achados = lista.Where(i => Normalizador.Normalizar(i.Nome).Contains(busca)).ToList();
        if (achados.Count == 0) return $"Nenhum insumo contém \"{Formatacao.H(args[..idx])}\". Veja /insumos.";
        if (achados.Count > 1) return "Mais de um insumo encontrado, seja mais específico:\n" + string.Join("\n", achados.Select(a => "• " + Formatacao.H(a.Nome)));

        var alvo = achados[0];
        await repo.UpsertInsumoAsync(op.OficinaId, new ItemNotaFiscal
        {
            Nome = alvo.Nome, Categoria = alvo.Categoria, Unidade = alvo.Unidade, EspessuraMm = alvo.EspessuraMm, PrecoUnitario = valor, Quantidade = 1,
        }, null, "manual", ct);
        return $"✅ {Formatacao.H(alvo.Nome)}: {Formatacao.Moeda(alvo.PrecoCusto)} → <b>{Formatacao.Moeda(valor)}</b>";
    }

    private async Task<string> ConfigAsync(Operador op, string args, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(args))
        {
            var kv = args.Split(' ', 2, StringSplitOptions.TrimEntries);
            var chave = Normalizador.Normalizar(kv[0]).Replace(" ", "");
            var valor = kv.Length > 1 ? kv[1] : "";
            object? novo;

            if (CamposNumericos.TryGetValue(chave, out var campo))
            {
                if (!TryDecimal(valor, out var d) || d < campo.Min || d > campo.Max)
                    return $"Valor inválido para {chave} (entre {campo.Min} e {campo.Max}).";
                novo = d;
                await repo.AtualizarOficinaAsync(op.OficinaId, new Dictionary<string, object?> { [campo.Coluna] = novo }, ct);
            }
            else if (chave == "meiachapa")
            {
                novo = valor.StartsWith("s", StringComparison.OrdinalIgnoreCase);
                await repo.AtualizarOficinaAsync(op.OficinaId, new Dictionary<string, object?> { ["permitir_meia_chapa"] = novo }, ct);
            }
            else if (CamposTexto.TryGetValue(chave, out var coluna))
            {
                if (valor.Length is 0 or > 500) return "Texto vazio ou longo demais.";
                if (coluna == "logo_url" && !valor.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "A logo precisa ser um link https://";
                await repo.AtualizarOficinaAsync(op.OficinaId, new Dictionary<string, object?> { [coluna] = valor }, ct);
            }
            else return "Campo desconhecido. Use: margem, diaria, taxas, aproveitamento, perdafita, diversos, prazo, validade, meiachapa, nome, contato, pagamento, logo.";
        }

        var of = await repo.ObterOficinaAsync(op.OficinaId, ct);
        return $"""
            ⚙️ <b>Parâmetros de {Formatacao.H(of.Nome)}</b>
            margem: {Formatacao.Num(of.MargemLucroPercentual)}%
            diaria: {Formatacao.Moeda(of.ValorDiariaOficina)}
            taxas: {Formatacao.Num(of.TaxasPercentual)}% (imposto + maquininha)
            aproveitamento: {Formatacao.Num(of.AproveitamentoChapaPct)}% da chapa
            perdafita: {Formatacao.Num(of.PerdaFitaPercentual)}%
            diversos: {Formatacao.Num(of.InsumosDiversosPct)}% (parafusos, cola)
            meiachapa: {(of.PermitirMeiaChapa ? "sim" : "não")}
            prazo: {of.PrazoPadraoDias} dias | validade: {of.ValidadeOrcamentoDias} dias
            contato: {Formatacao.H(of.Contato)}
            pagamento: {Formatacao.H(of.CondicoesPagamento)}

            Alterar: <code>/config margem 35</code>
            """;
    }

    private static bool TryDecimal(string s, out decimal v) =>
        decimal.TryParse(s.Replace("R$", "").Replace("%", "").Trim(), NumberStyles.Number, Formatacao.PtBr, out v);

    private static string Arquivo(string s) =>
        new string(Normalizador.Normalizar(s).Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
}

/// <summary>
/// Fase 1: Assistente conectado aos dados reais do ERP (multi-tenant por oficinaId).
/// Executa classificação de intenção, ferramentas de leitura (consultar_estoque, listar_orcamentos, consultar_padroes)
/// e montagem/confirmação de prévias de movimentação de estoque sem alterar o banco antes da confirmação explícita.
/// </summary>
public sealed class AssistenteErpService(IRepositorio repo, IAssistenteIa ia, OrcamentoService orcService)
{
    private static readonly JsonSerializerOptions JsonErp = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public const string FerramentaEstoque = "consultar_estoque";
    public const string FerramentaOrcamentos = "listar_orcamentos";
    public const string FerramentaPadroes = "consultar_padroes";
    public const string FerramentaCliente = "consultar_cliente";
    public const string FerramentaCaixa = "resumo_do_caixa";

    /// <summary>
    /// Ferramenta de leitura real: consultar_estoque (filtrada por oficinaId).
    /// Consolida também todos os materiais, ferragens e itens não cadastrados/pendentes dos orçamentos ativos/aprovados,
    /// descontando o saldo atual do estoque e gerando a lista pronta para WhatsApp agrupada por categoria.
    /// </summary>
    public async Task<ResultadoConsultaEstoque> ConsultarEstoqueAsync(Guid oficinaId, string? filtroBusca, CancellationToken ct)
    {
        var insumos = await repo.ListarInsumosAsync(oficinaId, ct);
        var orcs = await repo.ListarOrcamentosAsync(oficinaId, 100, ct);
        Oficina? oficina = null;
        try { oficina = await repo.ObterOficinaAsync(oficinaId, ct); }
        catch (InvalidOperationException) { }

        var mapeados = insumos.Select(i =>
        {
            string situacao;
            decimal falta;
            if (!i.ControlarEstoque)
            {
                situacao = "SOB_DEMANDA";
                falta = 0m;
            }
            else
            {
                situacao = i.QuantidadeEstoque <= 0
                    ? "ZERADO"
                    : (i.QuantidadeEstoque <= i.EstoqueMinimo ? "ABAIXO_DO_MINIMO" : "OK");
                falta = Math.Max(0m, i.EstoqueMinimo - i.QuantidadeEstoque);
            }
            return new ItemEstoqueConsulta
            {
                Id = i.Id,
                Nome = i.Nome,
                Categoria = i.Categoria,
                Unidade = i.Unidade,
                EspessuraMm = i.EspessuraMm,
                PrecoCusto = i.PrecoCusto,
                QuantidadeEstoque = i.QuantidadeEstoque,
                EstoqueMinimo = i.EstoqueMinimo,
                Padrao = i.Padrao,
                Situacao = situacao,
                FaltaParaMinimo = falta
            };
        }).ToList();

        var zerados = mapeados.Where(x => x.Situacao == "ZERADO").ToList();
        var abaixo = mapeados.Where(x => x.Situacao == "ABAIXO_DO_MINIMO").ToList();
        var valorTotal = insumos.Sum(i => Math.Max(0m, i.QuantidadeEstoque) * i.PrecoCusto);

        var listaCompras = CalcularListaComprasConsolidada(oficina, insumos, mapeados, orcs);

        var listaRetorno = mapeados;
        if (!string.IsNullOrWhiteSpace(filtroBusca))
        {
            var termo = Normalizador.Normalizar(filtroBusca);
            var filtrados = mapeados.Where(x =>
                Normalizador.Normalizar(x.Nome).Contains(termo) ||
                Normalizador.Normalizar(x.Categoria).Contains(termo)).ToList();
            if (filtrados.Count > 0)
                listaRetorno = filtrados;
        }

        return new ResultadoConsultaEstoque
        {
            TotalItensCadastrados = mapeados.Count,
            TotalZerados = zerados.Count,
            TotalAbaixoDoMinimo = abaixo.Count,
            TotalEmAlerta = zerados.Count + abaixo.Count,
            TotalOk = mapeados.Count - zerados.Count - abaixo.Count,
            ValorTotalEmEstoque = Math.Round(valorTotal, 2),
            ItensZerados = zerados,
            ItensAbaixoDoMinimo = abaixo,
            Itens = listaRetorno,
            ListaComprasMadeireira = listaCompras
        };
    }

    private sealed class AcumuladorDemanda
    {
        public required string Nome { get; set; }
        public required string Categoria { get; set; }
        public required string Unidade { get; set; }
        public decimal Demanda { get; set; }
        public decimal SaldoAtual { get; set; }
        public decimal PrecoUnitario { get; set; }
        public bool NaoCadastrado { get; set; }
        public HashSet<string> Orcamentos { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static ListaComprasConsolidada CalcularListaComprasConsolidada(
        Oficina? oficina,
        IReadOnlyList<Insumo> catalogo,
        IReadOnlyList<ItemEstoqueConsulta> estoqueMapeado,
        IReadOnlyList<OrcamentoSalvo> orcamentos)
    {
        // Considera todos os orçamentos ativos/aprovados da oficina que demandam materiais (exclui cancelados e já entregues)
        var ativos = orcamentos
            .Where(o => o.Status is not ("cancelado" or "entregue" or "pronto"))
            .OrderByDescending(o => o.Numero)
            .ToList();

        var catalogoPorNorm = catalogo
            .GroupBy(i => Normalizador.Normalizar(i.Nome))
            .ToDictionary(g => g.Key, g => g.First());
        var catalogoPorId = catalogo.ToDictionary(i => i.Id.ToString(), StringComparer.OrdinalIgnoreCase);

        var demandas = new Dictionary<string, AcumuladorDemanda>(StringComparer.OrdinalIgnoreCase);
        var parametros = (oficina ?? new Oficina()).Parametros();

        void SomarDemanda(string chave, string nome, string categoria, string unidade, decimal qtd, decimal saldo, decimal preco, bool naoCadastrado, string refOrc)
        {
            if (qtd <= 0) return;
            if (!demandas.TryGetValue(chave, out var acc))
            {
                acc = new AcumuladorDemanda
                {
                    Nome = nome,
                    Categoria = categoria,
                    Unidade = unidade,
                    SaldoAtual = Math.Max(0m, saldo),
                    PrecoUnitario = Math.Max(0m, preco),
                    NaoCadastrado = naoCadastrado
                };
                demandas[chave] = acc;
            }
            acc.Demanda += qtd;
            acc.Orcamentos.Add(refOrc);
        }

        var refsOrcamentos = new List<string>();

        foreach (var o in ativos)
        {
            var refOrc = $"#{o.Numero} ({o.ClienteNome})";
            refsOrcamentos.Add(refOrc);

            var materiais = o.Calculo?.Materiais ?? [];
            var categoriasPresentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var mat in materiais)
            {
                if (mat.Quantidade <= 0 || string.Equals(mat.Unidade, "vb", StringComparison.OrdinalIgnoreCase))
                    continue;

                var chaveNorm = Normalizador.Normalizar(mat.Item);
                var ehPadraoSugerido = mat.Item.Contains("Padrão sugerido", StringComparison.OrdinalIgnoreCase);

                if (!ehPadraoSugerido && catalogoPorNorm.TryGetValue(chaveNorm, out var ins))
                {
                    categoriasPresentes.Add(ins.Categoria);
                    SomarDemanda(
                        chave: $"ins:{ins.Id}",
                        nome: ins.Nome,
                        categoria: ins.Categoria,
                        unidade: ins.Unidade,
                        qtd: mat.Quantidade,
                        saldo: ins.QuantidadeEstoque,
                        preco: ins.PrecoCusto,
                        naoCadastrado: false,
                        refOrc: refOrc);
                }
                else
                {
                    var catInferida = InferirCategoriaMaterial(mat.Item, mat.Unidade);
                    categoriasPresentes.Add(catInferida);
                    SomarDemanda(
                        chave: $"pend:{chaveNorm}:{mat.Unidade}",
                        nome: mat.Item,
                        categoria: catInferida,
                        unidade: mat.Unidade,
                        qtd: mat.Quantidade,
                        saldo: 0m,
                        preco: mat.PrecoUnitario,
                        naoCadastrado: true,
                        refOrc: refOrc);
                }
            }

            // Reconstrução determinística de materiais/ferragens pendentes ou não cadastrados no momento do orçamento!
            var modulos = o.Projeto?.Modulos ?? [];
            if (modulos.Count > 0)
            {
                // 1. Chapa de fundo pendente
                if (!categoriasPresentes.Contains("fundo"))
                {
                    decimal areaFundoTotal = 0m;
                    foreach (var m in modulos)
                    {
                        var q = Math.Max(1, m.Quantidade);
                        var largGav = m.Gavetas == 0 ? 0m : (m.Portas == 0 ? m.LarguraM : m.LarguraM / (m.Portas + 1));
                        areaFundoTotal += ((m.TemFundo ? m.LarguraM * m.AlturaM : 0m) + m.Gavetas * largGav * m.ProfundidadeM) * q;
                    }
                    var chapasFundo = MotorOrcamento.ChapasNecessarias(areaFundoTotal, parametros);
                    if (chapasFundo > 0)
                    {
                        var insFundo = ResolverInsumoPadraoCatalogo(catalogo, o.Projeto?.Modulos.FirstOrDefault()?.FundoInsumoId, "fundo");
                        SomarDemanda(
                            chave: insFundo is not null ? $"ins:{insFundo.Id}" : "pend:fundo_mdf_6mm",
                            nome: insFundo?.Nome ?? "Chapa de Fundo MDF 6mm (pendente de cadastro)",
                            categoria: "fundo",
                            unidade: insFundo?.Unidade ?? "chapa",
                            qtd: chapasFundo,
                            saldo: insFundo?.QuantidadeEstoque ?? 0m,
                            preco: insFundo?.PrecoCusto ?? 0m,
                            naoCadastrado: insFundo is null,
                            refOrc: refOrc);
                    }
                }

                // 2. Fita de borda pendente
                if (!categoriasPresentes.Contains("fita"))
                {
                    var metrosFita = o.Calculo?.MetrosFita ?? 0m;
                    if (metrosFita > 0)
                    {
                        var insFita = ResolverInsumoPadraoCatalogo(catalogo, o.Projeto?.FitaInsumoId, "fita");
                        SomarDemanda(
                            chave: insFita is not null ? $"ins:{insFita.Id}" : "pend:fita_borda_pvc",
                            nome: insFita?.Nome ?? "Fita de Borda PVC 22mm (pendente de cadastro)",
                            categoria: "fita",
                            unidade: insFita?.Unidade ?? "metro",
                            qtd: metrosFita,
                            saldo: insFita?.QuantidadeEstoque ?? 0m,
                            preco: insFita?.PrecoCusto ?? 0m,
                            naoCadastrado: insFita is null,
                            refOrc: refOrc);
                    }
                }

                // 3. Dobradiças pendentes
                if (!categoriasPresentes.Contains("dobradica"))
                {
                    var totalDob = modulos.Sum(m => m.Portas * MotorOrcamento.DobradicasPorPorta(m.AlturaM) * Math.Max(1, m.Quantidade));
                    if (totalDob > 0)
                    {
                        var insDob = ResolverInsumoPadraoCatalogo(catalogo, o.Projeto?.DobradicaInsumoId, "dobradica");
                        SomarDemanda(
                            chave: insDob is not null ? $"ins:{insDob.Id}" : "pend:dobradica_35mm",
                            nome: insDob?.Nome ?? "Dobradiça 35mm c/ Amortecedor (pendente de cadastro)",
                            categoria: "dobradica",
                            unidade: insDob?.Unidade ?? "un",
                            qtd: totalDob,
                            saldo: insDob?.QuantidadeEstoque ?? 0m,
                            preco: insDob?.PrecoCusto ?? 0m,
                            naoCadastrado: insDob is null,
                            refOrc: refOrc);
                    }
                }

                // 4. Corrediças pendentes
                if (!categoriasPresentes.Contains("corredica"))
                {
                    var totalCor = modulos.Sum(m => m.Gavetas * Math.Max(1, m.Quantidade));
                    if (totalCor > 0)
                    {
                        var insCor = ResolverInsumoPadraoCatalogo(catalogo, o.Projeto?.CorredicaInsumoId, "corredica");
                        SomarDemanda(
                            chave: insCor is not null ? $"ins:{insCor.Id}" : "pend:corredica_telescopica",
                            nome: insCor?.Nome ?? "Corrediça Telescópica (pendente de cadastro)",
                            categoria: "corredica",
                            unidade: insCor?.Unidade ?? "par",
                            qtd: totalCor,
                            saldo: insCor?.QuantidadeEstoque ?? 0m,
                            preco: insCor?.PrecoCusto ?? 0m,
                            naoCadastrado: insCor is null,
                            refOrc: refOrc);
                    }
                }

                // 5. Puxadores pendentes
                if (!categoriasPresentes.Contains("puxador"))
                {
                    var totalPux = modulos.Sum(m => (m.Portas + m.Gavetas) * Math.Max(1, m.Quantidade));
                    if (totalPux > 0)
                    {
                        var insPux = ResolverInsumoPadraoCatalogo(catalogo, o.Projeto?.PuxadorInsumoId, "puxador");
                        SomarDemanda(
                            chave: insPux is not null ? $"ins:{insPux.Id}" : "pend:puxador_padrao",
                            nome: insPux?.Nome ?? "Puxador (pendente de cadastro)",
                            categoria: "puxador",
                            unidade: insPux?.Unidade ?? "un",
                            qtd: totalPux,
                            saldo: insPux?.QuantidadeEstoque ?? 0m,
                            preco: insPux?.PrecoCusto ?? 0m,
                            naoCadastrado: insPux is null,
                            refOrc: refOrc);
                    }
                }
            }

            // 6. Itens avulsos não refletidos nos materiais
            foreach (var av in o.Projeto?.ItensAvulsos ?? [])
            {
                if (av.Quantidade <= 0) continue;
                if (catalogoPorId.TryGetValue(av.InsumoId, out var insAv))
                {
                    if (materiais.Any(m => Normalizador.Normalizar(m.Item) == Normalizador.Normalizar(insAv.Nome)))
                        continue;
                    SomarDemanda($"ins:{insAv.Id}", insAv.Nome, insAv.Categoria, insAv.Unidade, av.Quantidade, insAv.QuantidadeEstoque, insAv.PrecoCusto, false, refOrc);
                }
                else
                {
                    SomarDemanda($"pend:avulso:{av.InsumoId}", $"Item avulso ({av.InsumoId})", "outros", "un", av.Quantidade, 0m, 0m, true, refOrc);
                }
            }
        }

        var itensFaltantes = demandas.Values
            .Select(acc =>
            {
                var faltante = Math.Max(0m, Math.Round(acc.Demanda - acc.SaldoAtual, 2, MidpointRounding.AwayFromZero));
                var subtotal = Math.Round(faltante * acc.PrecoUnitario, 2, MidpointRounding.AwayFromZero);
                return new ItemListaComprasConsolidada
                {
                    Nome = acc.Nome,
                    Categoria = acc.Categoria,
                    Unidade = acc.Unidade,
                    DemandaOrcamentos = Math.Round(acc.Demanda, 2, MidpointRounding.AwayFromZero),
                    SaldoEstoqueAtual = acc.SaldoAtual,
                    QuantidadeFaltante = faltante,
                    PrecoUnitarioEstimado = acc.PrecoUnitario,
                    SubtotalEstimado = subtotal,
                    NaoCadastradoOuPendente = acc.NaoCadastrado,
                    OrigemOrcamentos = acc.Orcamentos.ToList()
                };
            })
            .Where(x => x.QuantidadeFaltante > 0)
            .OrderBy(x => OrdemCategoria(x.Categoria))
            .ThenBy(x => x.Nome)
            .ToList();

        var nomesJaNaLista = new HashSet<string>(itensFaltantes.Select(i => Normalizador.Normalizar(i.Nome)));
        var reposicaoSemOrcamento = estoqueMapeado
            .Where(e => e.Situacao is "ZERADO" or "ABAIXO_DO_MINIMO" && !nomesJaNaLista.Contains(Normalizador.Normalizar(e.Nome)))
            .OrderBy(e => OrdemCategoria(e.Categoria))
            .ThenBy(e => e.Nome)
            .ToList();

        var textoWhatsApp = Formatacao.GerarListaComprasConsolidadaWhatsApp(
            oficina?.Nome ?? "Marcenaria",
            refsOrcamentos,
            itensFaltantes,
            reposicaoSemOrcamento);

        return new ListaComprasConsolidada
        {
            TotalOrcamentosConsiderados = ativos.Count,
            OrcamentosReferencia = refsOrcamentos,
            TotalItensParaComprar = itensFaltantes.Count,
            TotalItensNaoCadastradosPendentes = itensFaltantes.Count(i => i.NaoCadastradoOuPendente),
            CustoEstimadoReposicao = Math.Round(itensFaltantes.Sum(i => i.SubtotalEstimado), 2, MidpointRounding.AwayFromZero),
            ItensParaComprar = itensFaltantes,
            ReposicaoEstoqueMinimoSemOrcamento = reposicaoSemOrcamento,
            TextoProntoWhatsApp = textoWhatsApp
        };
    }

    private static Insumo? ResolverInsumoPadraoCatalogo(IReadOnlyList<Insumo> catalogo, string? idPreferido, string categoria)
    {
        if (!string.IsNullOrWhiteSpace(idPreferido) && Guid.TryParse(idPreferido, out var gid))
        {
            var exato = catalogo.FirstOrDefault(c => c.Id == gid && c.Categoria == categoria);
            if (exato is not null) return exato;
        }
        return catalogo.Where(c => c.Categoria == categoria).OrderByDescending(c => c.Padrao).FirstOrDefault();
    }

    private static string InferirCategoriaMaterial(string nome, string unidade)
    {
        var n = Normalizador.Normalizar(nome);
        if (n.Contains("fundo") || n.Contains("6mm") || n.Contains("3mm")) return "fundo";
        if (unidade == "chapa" || n.Contains("mdf") || n.Contains("mdp") || n.Contains("compensado") || n.Contains("chapa")) return "chapa";
        if (unidade == "metro" || n.Contains("fita")) return "fita";
        if (n.Contains("dobradic")) return "dobradica";
        if (unidade == "par" || n.Contains("corredic")) return "corredica";
        if (n.Contains("puxador") || n.Contains("perfil")) return "puxador";
        return "outros";
    }

    private static int OrdemCategoria(string cat) => cat switch
    {
        "chapa" => 1,
        "fundo" => 2,
        "fita" => 3,
        "dobradica" => 4,
        "corredica" => 5,
        "puxador" => 6,
        _ => 7
    };

    /// <summary>Ferramenta de leitura real: listar_orcamentos (filtrada por oficinaId, com lucro líquido reconciliado).</summary>
    public async Task<ResultadoListarOrcamentos> ListarOrcamentosAsync(Guid oficinaId, string? filtroBusca, CancellationToken ct)
    {
        var orcs = await repo.ListarOrcamentosAsync(oficinaId, 100, ct);
        Oficina? oficina = null;
        try { oficina = await repo.ObterOficinaAsync(oficinaId, ct); }
        catch (InvalidOperationException) { }

        var agora = DateTimeOffset.UtcNow;

        var ativos = orcs.Where(o => o.Status != "cancelado").ToList();
        var cancelados = orcs.Count - ativos.Count;
        var fechamentosAtivos = ativos.Select(o => OrcamentoService.CalcularFechamentoFinanceiro(o, oficina)).ToList();

        var valorEsteira = ativos.Sum(o => o.PrecoFinal);
        var custoEsteira = fechamentosAtivos.Sum(f => f.CustoTotal);
        var lucroEsteira = fechamentosAtivos.Sum(f => f.LucroLiquido);

        var parados = ativos.Count(o =>
            (o.Status is "rascunho" or "enviado") &&
            (agora - o.CriadoEm).TotalDays > 5);

        var porStatus = orcs
            .GroupBy(o => o.Status)
            .Select(g => new ResumoStatusEsteira(g.Key, g.Count(), g.Sum(x => x.PrecoFinal)))
            .OrderByDescending(x => x.Quantidade)
            .ToList();

        var itens = orcs.Select(o =>
        {
            var fin = OrcamentoService.CalcularFechamentoFinanceiro(o, oficina);
            var dias = Math.Max(0, (int)Math.Floor((agora - o.CriadoEm).TotalDays));
            return new OrcamentoConsultaItem
            {
                Id = o.Id,
                Numero = o.Numero,
                ClienteNome = o.ClienteNome,
                Ambiente = o.Projeto?.Ambiente ?? "Móveis sob medida",
                PrecoFinal = o.PrecoFinal,
                CustoTotal = fin.CustoTotal,
                LucroEstimado = fin.LucroLiquido,
                Status = o.Status,
                CriadoEmData = o.CriadoEm.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy", Formatacao.PtBr),
                DiasDesdeCriacao = dias
            };
        }).ToList();

        if (!string.IsNullOrWhiteSpace(filtroBusca))
        {
            var termo = Normalizador.Normalizar(filtroBusca).TrimStart('#');
            var filtrados = itens.Where(o =>
                o.Numero.ToString(CultureInfo.InvariantCulture) == termo ||
                Normalizador.Normalizar(o.ClienteNome).Contains(termo) ||
                Normalizador.Normalizar(o.Ambiente).Contains(termo) ||
                Normalizador.Normalizar(o.Status).Contains(termo)).ToList();
            if (filtrados.Count > 0)
                itens = filtrados;
        }

        return new ResultadoListarOrcamentos
        {
            TotalOrcamentos = orcs.Count,
            TotalAtivosNaEsteira = ativos.Count,
            TotalCancelados = cancelados,
            ValorTotalEsteira = Math.Round(valorEsteira, 2),
            CustoTotalEsteira = Math.Round(custoEsteira, 2),
            LucroEstimadoEsteira = Math.Round(lucroEsteira, 2),
            OrcamentosParadosMaisDe5Dias = parados,
            ResumoPorStatus = porStatus,
            Orcamentos = itens.Take(35).ToList()
        };
    }

    /// <summary>Ferramenta de leitura real: consultar_padroes (filtrada por oficinaId).</summary>
    public async Task<ResultadoConsultarPadroes> ConsultarPadroesAsync(Guid oficinaId, string? filtroBusca, CancellationToken ct)
    {
        var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
        var padroes = await repo.ListarPadroesAsync(oficinaId, ct);

        var itens = padroes.Select(p => new PadraoConsultaItem(p.Id, p.Titulo, p.Categoria, p.Ativo, p.Conteudo)).ToList();
        if (!string.IsNullOrWhiteSpace(filtroBusca))
        {
            var termo = Normalizador.Normalizar(filtroBusca);
            var filtrados = itens.Where(p =>
                Normalizador.Normalizar(p.Titulo).Contains(termo) ||
                Normalizador.Normalizar(p.Categoria).Contains(termo) ||
                Normalizador.Normalizar(p.Conteudo).Contains(termo)).ToList();
            if (filtrados.Count > 0)
                itens = filtrados;
        }

        return new ResultadoConsultarPadroes
        {
            NomeOficina = oficina.Nome,
            ValorDiariaOficina = oficina.ValorDiariaOficina,
            MargemLucroPercentual = oficina.MargemLucroPercentual,
            TaxasPercentual = oficina.TaxasPercentual,
            AproveitamentoChapaPct = oficina.AproveitamentoChapaPct,
            PerdaFitaPercentual = oficina.PerdaFitaPercentual,
            PrazoPadraoDias = oficina.PrazoPadraoDias,
            CondicoesPagamento = oficina.CondicoesPagamento,
            DiretrizesMestreIa = oficina.DiretrizesIa,
            TotalPadroes = padroes.Count,
            TotalPadroesAtivos = padroes.Count(p => p.Ativo),
            Padroes = itens
        };
    }

    public async Task<IntencaoAssistente> ClassificarIntencaoAsync(string mensagem, string? historico, CancellationToken ct)
    {
        var heuristica = DetectarIntencaoDeterministica(mensagem);

        IntencaoAssistente? classificadaIa = null;
        try
        {
            classificadaIa = await ia.ClassificarIntencaoAsync(mensagem, historico, ct);
        }
        catch (FalhaExternaException)
        {
            // Se a IA estiver indisponível no classificador, usa a classificação determinística segura abaixo.
        }

        if (classificadaIa is null)
            return heuristica ?? new IntencaoAssistente { Intencao = "orcamento", Ferramentas = [] };

        // Se a heurística identificou claramente uma pergunta direta de ERP e a IA caiu em conversa_geral/orcamento sem medidas, garante consulta_erp!
        if (heuristica is { Intencao: "consulta_erp" } && classificadaIa.Intencao is "conversa_geral" or "orcamento" && !ParecePedidoDeMovelComMedidas(mensagem))
            return CombinarFerramentas(heuristica, classificadaIa);

        if (classificadaIa.Intencao == "consulta_erp")
            return GarantirFerramentasConsulta(mensagem, classificadaIa);

        return classificadaIa;
    }

    public async Task<(string Resposta, IReadOnlyList<string> FerramentasUsadas, string? TextoWhatsApp)> ResponderConsultaAsync(
        Guid oficinaId, string pergunta, string? historico, IntencaoAssistente intencao, CancellationToken ct)
    {
        var ajustada = GarantirFerramentasConsulta(pergunta, intencao);
        var ferramentas = ajustada.Ferramentas.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        ResultadoConsultaEstoque? dadosEstoque = null;
        ResultadoListarOrcamentos? dadosOrcamentos = null;
        ResultadoConsultarPadroes? dadosPadroes = null;
        ResultadoConsultarClientes? dadosClientes = null;
        ResultadoResumoCaixa? dadosCaixa = null;

        if (ferramentas.Contains(FerramentaEstoque, StringComparer.OrdinalIgnoreCase))
            dadosEstoque = await ConsultarEstoqueAsync(oficinaId, ajustada.FiltroBusca, ct);

        if (ferramentas.Contains(FerramentaOrcamentos, StringComparer.OrdinalIgnoreCase))
            dadosOrcamentos = await ListarOrcamentosAsync(oficinaId, ajustada.FiltroBusca, ct);

        if (ferramentas.Contains(FerramentaPadroes, StringComparer.OrdinalIgnoreCase))
            dadosPadroes = await ConsultarPadroesAsync(oficinaId, ajustada.FiltroBusca, ct);

        if (ferramentas.Contains(FerramentaCliente, StringComparer.OrdinalIgnoreCase))
            dadosClientes = await ConsultarClientesAsync(oficinaId, ajustada.FiltroBusca, ct);

        if (ferramentas.Contains(FerramentaCaixa, StringComparer.OrdinalIgnoreCase))
            dadosCaixa = await ConsultarResumoCaixaAsync(oficinaId, ajustada.FiltroBusca, ct);

        var pediuListaComprasOuFalta = EhPerguntaDeFaltaOuListaCompras(pergunta);
        var textoWhatsApp = pediuListaComprasOuFalta ? dadosEstoque?.ListaComprasMadeireira?.TextoProntoWhatsApp : null;

        // Se o usuário pediu explicitamente o que falta no estoque ou a lista de compras/madeireira,
        // garante que a lista consolidada pronta para WhatsApp agrupada por categoria seja entregue sem distorção!
        if (pediuListaComprasOuFalta && dadosEstoque?.ListaComprasMadeireira is { } lc)
        {
            var sbDireto = new StringBuilder();
            sbDireto.AppendLine($"Analisei *{lc.TotalOrcamentosConsiderados} orçamento(s) ativo(s)/aprovado(s)* cruzando com o saldo atual do seu estoque:");
            sbDireto.AppendLine($"• Itens faltantes p/ produção: {lc.TotalItensParaComprar} (sendo {lc.TotalItensNaoCadastradosPendentes} pendente(s) de cadastro)");
            if (lc.CustoEstimadoReposicao > 0)
                sbDireto.AppendLine($"• Custo estimado de compra (itens precificados): {Formatacao.Moeda(lc.CustoEstimadoReposicao)}");
            sbDireto.AppendLine($"• Insumos cadastrados zerados hoje: {dadosEstoque.TotalZerados} de {dadosEstoque.TotalItensCadastrados}");
            sbDireto.AppendLine();
            sbDireto.AppendLine("Segue a lista pronta para copiar e enviar no WhatsApp da madeireira:");
            sbDireto.AppendLine();
            sbDireto.Append(lc.TextoProntoWhatsApp);
            return (sbDireto.ToString(), ferramentas, textoWhatsApp);
        }

        var pacoteJson = JsonSerializer.Serialize(new
        {
            consultar_estoque = dadosEstoque,
            listar_orcamentos = dadosOrcamentos,
            consultar_padroes = dadosPadroes,
            consultar_cliente = dadosClientes,
            resumo_do_caixa = dadosCaixa
        }, JsonErp);

        try
        {
            var respostaIa = await ia.ResponderConsultaErpAsync(pergunta, historico, pacoteJson, ct);
            if (!string.IsNullOrWhiteSpace(respostaIa))
                return (respostaIa, ferramentas, textoWhatsApp);
        }
        catch (FalhaExternaException)
        {
            // Fallback determinístico com os dados reais do banco caso a API externa oscile.
        }

        return (FormatarRespostaObjetivaFallback(dadosEstoque, dadosOrcamentos, dadosPadroes, dadosClientes, dadosCaixa), ferramentas, textoWhatsApp);
    }

    private static bool EhPerguntaDeFaltaOuListaCompras(string pergunta)
    {
        var norm = Normalizador.Normalizar(pergunta);
        return Regex.IsMatch(norm, @"\b(falta|faltam|faltando|lista de compra|lista de compras|madeireira|pedido de compra|pedido de materiais|preciso comprar|precisamos comprar|comprar pro estoque|repor)\b");
    }

    public async Task<(MovimentacaoEstoqueExtraida Extraida, PreviaMovimentacaoEstoque? Previa)> PrepararPreviaMovimentacaoEstoqueAsync(
        Guid oficinaId, string texto, CancellationToken ct)
    {
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
        var extraida = await ia.InterpretarMovimentacaoEstoqueAsync(texto, catalogo, ct);
        if (!extraida.EhMovimentacaoValida || extraida.Itens.Count == 0)
            return (extraida, null);

        var tipoOp = string.Equals(extraida.TipoOperacao, "saida", StringComparison.OrdinalIgnoreCase) ? "saida" : "entrada";
        var avisos = new List<string>();
        var itensPrevia = new List<ItemMovimentacaoPrevia>();

        foreach (var it in extraida.Itens.Where(x => !string.IsNullOrWhiteSpace(x.Nome) && x.Quantidade > 0))
        {
            Insumo? existente = null;
            if (!string.IsNullOrWhiteSpace(it.InsumoId) && Guid.TryParse(it.InsumoId, out var idParsed))
                existente = catalogo.FirstOrDefault(c => c.Id == idParsed);

            existente ??= catalogo.FirstOrDefault(c =>
                Normalizador.Normalizar(c.Nome) == Normalizador.Normalizar(it.Nome));

            var saldoAtual = existente?.QuantidadeEstoque ?? 0m;
            var preco = it.PrecoUnitario is > 0 ? it.PrecoUnitario.Value : (existente?.PrecoCusto ?? 0m);
            var saldoProj = tipoOp == "entrada"
                ? saldoAtual + it.Quantidade
                : Math.Max(0m, saldoAtual - it.Quantidade);

            if (tipoOp == "saida" && existente is null)
            {
                avisos.Add($"O item '{it.Nome}' não foi encontrado no catálogo para baixa.");
                continue;
            }

            if (tipoOp == "saida" && existente is not null && existente.QuantidadeEstoque < it.Quantidade)
                avisos.Add($"Atenção: '{existente.Nome}' possui apenas {Formatacao.Num(existente.QuantidadeEstoque)} {existente.Unidade} em estoque (baixa solicitada: {Formatacao.Num(it.Quantidade)}).");

            if (tipoOp == "entrada" && existente is null && preco <= 0)
                avisos.Add($"Informe o preço unitário de custo para cadastrar o novo insumo '{it.Nome}'.");

            itensPrevia.Add(new ItemMovimentacaoPrevia
            {
                InsumoId = existente?.Id,
                Nome = existente?.Nome ?? it.Nome.Trim(),
                Categoria = existente?.Categoria ?? it.Categoria,
                Unidade = existente?.Unidade ?? it.Unidade,
                EspessuraMm = existente?.EspessuraMm ?? it.EspessuraMm,
                Quantidade = it.Quantidade,
                PrecoUnitario = preco,
                SaldoAtual = saldoAtual,
                SaldoProjetado = saldoProj,
                NovoCadastro = existente is null
            });
        }

        if (itensPrevia.Count == 0)
        {
            var msgErro = avisos.Count > 0 ? string.Join(" ", avisos) : "Nenhum insumo válido identificado para movimentar no estoque.";
            return (extraida with { EhMovimentacaoValida = false, MensagemAoUsuario = msgErro }, null);
        }

        var motivoPadrao = tipoOp == "entrada" ? "Entrada via Assistente IA" : "Baixa manual via Assistente IA";
        return (extraida, new PreviaMovimentacaoEstoque
        {
            TipoOperacao = tipoOp,
            FornecedorOuMotivo = string.IsNullOrWhiteSpace(extraida.FornecedorOuMotivo) ? motivoPadrao : extraida.FornecedorOuMotivo.Trim(),
            Itens = itensPrevia,
            Avisos = avisos
        });
    }

    public async Task<(int TotalProcessados, string Mensagem)> ConfirmarMovimentacaoEstoqueAsync(
        Guid oficinaId, string tipoOperacao, string? fornecedorOuMotivo, IReadOnlyList<ItemMovimentacaoPrevia> itens, CancellationToken ct)
    {
        var ehSaida = string.Equals(tipoOperacao, "saida", StringComparison.OrdinalIgnoreCase);
        var motivo = string.IsNullOrWhiteSpace(fornecedorOuMotivo)
            ? (ehSaida ? "Baixa via Assistente IA" : "Entrada via Assistente IA")
            : fornecedorOuMotivo.Trim();

        if (!ehSaida)
        {
            var catalogo = (await repo.ListarInsumosAsync(oficinaId, ct)).ToDictionary(i => i.Id);
            var processados = 0;
            foreach (var it in itens.Where(x => !string.IsNullOrWhiteSpace(x.Nome) && x.Quantidade > 0))
            {
                if (it.InsumoId is { } idExistente && catalogo.TryGetValue(idExistente, out var insExistente) && it.PrecoUnitario <= 0)
                {
                    await repo.RegistrarMovimentacaoEstoqueAsync(oficinaId, insExistente.Id, null, "entrada", it.Quantidade, motivo, ct);
                    processados++;
                    continue;
                }

                if (it.PrecoUnitario <= 0)
                    continue;

                await orcService.ImportarNotaAsync(oficinaId, motivo, [new ItemNotaFiscal
                {
                    Nome = it.Nome.Trim(),
                    Categoria = it.Categoria,
                    Unidade = it.Unidade,
                    EspessuraMm = it.EspessuraMm,
                    Quantidade = it.Quantidade,
                    PrecoUnitario = it.PrecoUnitario
                }], "assistente_chat", ct);
                processados++;
            }
            return (processados, $"✅ Entrada confirmada: {processados} item(ns) atualizado(s) no estoque!");
        }
        else
        {
            var catalogo = (await repo.ListarInsumosAsync(oficinaId, ct)).ToList();
            var processados = 0;
            foreach (var it in itens.Where(x => x.Quantidade > 0))
            {
                var insumo = it.InsumoId is { } guid
                    ? catalogo.FirstOrDefault(c => c.Id == guid)
                    : catalogo.FirstOrDefault(c => Normalizador.Normalizar(c.Nome) == Normalizador.Normalizar(it.Nome));

                if (insumo is null) continue;
                await repo.RegistrarMovimentacaoEstoqueAsync(oficinaId, insumo.Id, null, "saida_projeto", it.Quantidade, motivo, ct);
                processados++;
            }
            return (processados, $"✅ Baixa confirmada: {processados} item(ns) debitado(s) do estoque!");
        }
    }

    private static bool ParecePedidoDeMovelComMedidas(string texto)
    {
        var norm = Normalizador.Normalizar(texto);
        var temMedida = Regex.IsMatch(norm, @"\b\d+([.,]\d+)?\s*(m|cm|mm|por|x)\b");
        var temMovel = Regex.IsMatch(norm, @"\b(balcao|armario|roupeiro|guarda.?roupa|cozinha|painel|gaveta|porta|prateleira|closet|nicho|bancada|gabinete)\b");
        return temMedida && temMovel;
    }

    private static IntencaoAssistente? DetectarIntencaoDeterministica(string texto)
    {
        var norm = Normalizador.Normalizar(texto);
        if (string.IsNullOrWhiteSpace(norm) || ParecePedidoDeMovelComMedidas(texto))
            return null;

        // Movimentação explícita de estoque (entrada/baixa)
        if (Regex.IsMatch(norm, @"\b(chegaram|chegou|comprei|compramos|dar entrada|da entrada|lancar entrada|dar baixa|da baixa|baixar do estoque|retira do estoque|retirar do estoque)\b"))
            return new IntencaoAssistente { Intencao = "movimentacao_estoque", Ferramentas = [] };

        // Lançamento explícito no Caixa (pagamento recebido ou despesa com valor)
        var temValor = Regex.IsMatch(norm, @"\b\d+([.,]\d+)?\b");
        if (temValor && Regex.IsMatch(norm, @"\b(recebi|recebemos|pagou|paguei|lancar no caixa|lanca no caixa|registrar pagamento|quitar|quitou|despesa de|gastei)\b"))
            return new IntencaoAssistente { Intencao = "lancamento_caixa", Ferramentas = [] };

        var ferramentas = InferirFerramentasPorTexto(norm);
        var parecePergunta = texto.Contains('?') ||
            Regex.IsMatch(norm, @"\b(o que|oq|quais|qual|quanto|quantos|quantas|temos|tenho|tem |falta|faltam|faltando|zerado|zerados|abaixo do minimo|listar|liste|mostra|mostre|resumo|status|valor da esteira|faturamento|lucro|lista de compra|lista de compras|madeireira|preciso comprar)\b");

        if (parecePergunta && ferramentas.Count > 0)
            return new IntencaoAssistente { Intencao = "consulta_erp", Ferramentas = ferramentas };

        return null;
    }

    private static List<string> InferirFerramentasPorTexto(string norm)
    {
        var f = new List<string>();
        if (Regex.IsMatch(norm, @"\b(estoque|insumo|insumos|zerado|zerados|zerada|falta|faltam|faltando|acabou|minimo|saldo|catalogo|chapa|chapas|fita|dobradica|corredica|puxador|ferragem|ferragens|comprar|lista de compra|lista de compras|madeireira|repor)\b"))
            f.Add(FerramentaEstoque);

        if (Regex.IsMatch(norm, @"\b(orcamento|orcamentos|esteira|faturamento|lucro|receita|cliente|clientes|aprovado|aprovados|producao|rascunho|rascunhos|enviado|parado|parados|pedido|pedidos|venda|vendas|#\d+)\b"))
            f.Add(FerramentaOrcamentos);

        if (Regex.IsMatch(norm, @"\b(padrao|padroes|regra|regras|diretriz|diretrizes|construtiv|diaria|margem|taxa|taxas|aproveitamento|prazo)\b"))
            f.Add(FerramentaPadroes);

        if (Regex.IsMatch(norm, @"\b(cliente|clientes|deve|devendo|falta pagar|historico d|whatsapp d|telefone d|endereco d)\b"))
            f.Add(FerramentaCliente);

        if (Regex.IsMatch(norm, @"\b(caixa|entrou|saiu|despesa|despesas|a receber|recebido|saldo do mes|financeiro|faturamento do mes)\b"))
            f.Add(FerramentaCaixa);

        return f;
    }

    private static IntencaoAssistente CombinarFerramentas(IntencaoAssistente a, IntencaoAssistente b)
    {
        var uniao = a.Ferramentas.Concat(b.Ferramentas).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new IntencaoAssistente
        {
            Intencao = "consulta_erp",
            Ferramentas = uniao.Count > 0 ? uniao : [FerramentaEstoque, FerramentaOrcamentos],
            FiltroBusca = b.FiltroBusca ?? a.FiltroBusca
        };
    }

    private static IntencaoAssistente GarantirFerramentasConsulta(string pergunta, IntencaoAssistente intencao)
    {
        var inferidas = InferirFerramentasPorTexto(Normalizador.Normalizar(pergunta));
        var todas = intencao.Ferramentas.Concat(inferidas).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (todas.Count == 0)
            todas = [FerramentaEstoque, FerramentaOrcamentos, FerramentaPadroes];

        return intencao with { Intencao = "consulta_erp", Ferramentas = todas };
    }

    public async Task<ResultadoConsultarClientes> ConsultarClientesAsync(Guid oficinaId, string? filtroBusca, CancellationToken ct)
    {
        var clientes = await repo.ListarClientesAsync(oficinaId, ct);
        var orcs = await repo.ListarOrcamentosAsync(oficinaId, 100, ct);
        var caixa = await repo.ListarCaixaAsync(oficinaId, null, null, "entrada", 500, ct);

        var entradasPorOrc = caixa
            .Where(m => m.OrcamentoId.HasValue)
            .GroupBy(m => m.OrcamentoId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Valor));

        var entradasDiretasPorCliente = caixa
            .Where(m => !m.OrcamentoId.HasValue && m.ClienteId.HasValue)
            .GroupBy(m => m.ClienteId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Valor));

        var itens = clientes.Select(c =>
        {
            var orcsCli = orcs.Where(o =>
                o.ClienteId == c.Id ||
                (!o.ClienteId.HasValue && Normalizador.Normalizar(o.ClienteNome) == c.NomeNormalizado)).ToList();

            var aprovados = orcsCli.Where(o => o.Status is "aprovado" or "em_producao" or "pronto" or "entregue").ToList();
            var totalAprovado = aprovados.Sum(o => o.PrecoFinal);
            var recebido = aprovados.Sum(o => entradasPorOrc.GetValueOrDefault(o.Id, 0m)) + entradasDiretasPorCliente.GetValueOrDefault(c.Id, 0m);
            var falta = Math.Max(0m, Math.Round(totalAprovado - recebido, 2));

            return new ClienteConsultaItem
            {
                Id = c.Id,
                Nome = c.Nome,
                Whatsapp = c.Whatsapp,
                Endereco = c.Endereco,
                TotalOrcamentos = orcsCli.Count,
                TotalAprovados = aprovados.Count,
                ValorAprovado = Math.Round(totalAprovado, 2),
                ValorRecebido = Math.Round(recebido, 2),
                FaltaReceber = falta,
                OrcamentosResumo = orcsCli.Take(8).Select(o => $"#{o.Numero} ({o.Projeto?.Ambiente ?? "Móveis"}): {Formatacao.Moeda(o.PrecoFinal)} [{o.Status}]").ToList()
            };
        }).ToList();

        var totalPendentes = itens.Count(i => i.FaltaReceber > 0);
        var totalGeral = Math.Round(itens.Sum(i => i.FaltaReceber), 2);

        if (!string.IsNullOrWhiteSpace(filtroBusca))
        {
            var termo = Normalizador.Normalizar(filtroBusca);
            var filtrados = itens.Where(c =>
                Normalizador.Normalizar(c.Nome).Contains(termo) ||
                (!string.IsNullOrWhiteSpace(c.Whatsapp) && c.Whatsapp.Contains(termo))).ToList();
            if (filtrados.Count > 0)
                itens = filtrados;
        }

        return new ResultadoConsultarClientes
        {
            TotalClientes = clientes.Count,
            TotalComSaldoPendente = totalPendentes,
            TotalAReceberGeral = totalGeral,
            Clientes = itens.Take(30).ToList()
        };
    }

    public async Task<ResultadoResumoCaixa> ConsultarResumoCaixaAsync(Guid oficinaId, string? filtroBusca, CancellationToken ct)
    {
        var hojeBr = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)).DateTime);
        var inicio = new DateOnly(hojeBr.Year, hojeBr.Month, 1);
        var fim = inicio.AddMonths(1).AddDays(-1);

        var movsMes = await repo.ListarCaixaAsync(oficinaId, inicio, fim, null, 200, ct);
        var movsEntradas = await repo.ListarCaixaAsync(oficinaId, null, null, "entrada", 500, ct);
        var orcs = await repo.ListarOrcamentosAsync(oficinaId, 100, ct);
        var clientes = await repo.ListarClientesAsync(oficinaId, ct);

        var orcsPorId = orcs.ToDictionary(o => o.Id);
        var clientesPorId = clientes.ToDictionary(c => c.Id);

        var entradas = movsMes.Where(m => m.Tipo == "entrada").Sum(m => m.Valor);
        var saidas = movsMes.Where(m => m.Tipo == "saida").Sum(m => m.Valor);
        var despMaterial = movsMes.Where(m => m.Tipo == "saida" && m.Categoria == "material").Sum(m => m.Valor);

        var entradasPorOrc = movsEntradas
            .Where(m => m.OrcamentoId.HasValue)
            .GroupBy(m => m.OrcamentoId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Valor));

        var aReceber = orcs
            .Where(o => o.Status is "aprovado" or "em_producao" or "pronto" or "entregue")
            .Select(o =>
            {
                var rec = entradasPorOrc.GetValueOrDefault(o.Id, 0m);
                var falta = Math.Max(0m, Math.Round(o.PrecoFinal - rec, 2));
                return new AReceberConsultaItem
                {
                    Numero = o.Numero,
                    ClienteNome = o.ClienteNome,
                    Ambiente = o.Projeto?.Ambiente ?? "Móveis sob medida",
                    Status = o.Status,
                    ValorTotal = Math.Round(o.PrecoFinal, 2),
                    ValorRecebido = Math.Round(rec, 2),
                    FaltaReceber = falta
                };
            })
            .Where(x => x.FaltaReceber > 0)
            .ToList();

        return new ResultadoResumoCaixa
        {
            MesReferencia = $"{inicio:yyyy-MM}",
            EntradasMes = Math.Round(entradas, 2),
            SaidasMes = Math.Round(saidas, 2),
            DespesasMaterialMes = Math.Round(despMaterial, 2),
            SaldoMes = Math.Round(entradas - saidas, 2),
            TotalAReceber = Math.Round(aReceber.Sum(x => x.FaltaReceber), 2),
            AReceberPorOrcamento = aReceber.Take(20).ToList(),
            UltimasMovimentacoes = movsMes.Take(20).Select(m =>
            {
                OrcamentoSalvo? orc = null;
                if (m.OrcamentoId is { } oid) orcsPorId.TryGetValue(oid, out orc);
                Cliente? cli = null;
                if (m.ClienteId is { } cid) clientesPorId.TryGetValue(cid, out cli);
                return new MovimentacaoCaixaConsultaItem
                {
                    Data = m.DataMovimentacao.ToString("dd/MM/yyyy"),
                    Tipo = m.Tipo,
                    Categoria = m.Categoria,
                    FormaPagamento = m.FormaPagamento,
                    Descricao = m.Descricao,
                    Valor = m.Valor,
                    ClienteNome = cli?.Nome ?? orc?.ClienteNome,
                    OrcamentoNumero = orc?.Numero
                };
            }).ToList()
        };
    }

    public async Task<(LancamentoCaixaExtraido Extraido, PreviaLancamentoCaixa? Previa)> PrepararPreviaLancamentoCaixaAsync(
        Guid oficinaId, string texto, CancellationToken ct)
    {
        var clientes = await repo.ListarClientesAsync(oficinaId, ct);
        var orcs = await repo.ListarOrcamentosAsync(oficinaId, 40, ct);

        var sbCtx = new StringBuilder();
        sbCtx.AppendLine("Clientes: " + string.Join(", ", clientes.Take(30).Select(c => c.Nome)));
        sbCtx.AppendLine("Orçamentos recentes: " + string.Join(", ", orcs.Take(25).Select(o => $"#{o.Numero} ({o.ClienteNome} - {Formatacao.Moeda(o.PrecoFinal)})")));

        var extraido = await ia.InterpretarLancamentoCaixaAsync(texto, sbCtx.ToString(), ct);
        if (!extraido.EhLancamentoValido || extraido.Valor <= 0)
            return (extraido, null);

        var avisos = new List<string>();
        OrcamentoSalvo? orcVinculado = null;
        if (extraido.OrcamentoNumero.HasValue)
            orcVinculado = orcs.FirstOrDefault(o => o.Numero == extraido.OrcamentoNumero.Value);

        Cliente? cliVinculado = null;
        if (!string.IsNullOrWhiteSpace(extraido.ClienteNome))
        {
            var normCli = Normalizador.Normalizar(extraido.ClienteNome);
            cliVinculado = clientes.FirstOrDefault(c => c.NomeNormalizado == normCli)
                ?? clientes.FirstOrDefault(c => c.NomeNormalizado.Contains(normCli));
        }
        if (cliVinculado is null && orcVinculado?.ClienteId is { } cid)
            cliVinculado = clientes.FirstOrDefault(c => c.Id == cid);

        var hojeStr = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)).DateTime).ToString("yyyy-MM-dd");
        var dataMov = DateOnly.TryParse(extraido.DataMovimentacao, out var dtOk) ? dtOk.ToString("yyyy-MM-dd") : hojeStr;

        if (extraido.OrcamentoNumero.HasValue && orcVinculado is null)
            avisos.Add($"Orçamento #{extraido.OrcamentoNumero} não encontrado; será lançado sem vínculo de orçamento.");

        return (extraido, new PreviaLancamentoCaixa
        {
            Tipo = string.Equals(extraido.Tipo, "saida", StringComparison.OrdinalIgnoreCase) ? "saida" : "entrada",
            Categoria = string.IsNullOrWhiteSpace(extraido.Categoria) ? "outros" : extraido.Categoria,
            FormaPagamento = string.IsNullOrWhiteSpace(extraido.FormaPagamento) ? "pix" : extraido.FormaPagamento,
            Descricao = string.IsNullOrWhiteSpace(extraido.Descricao) ? (extraido.Tipo == "saida" ? "Saída no Caixa" : "Recebimento") : extraido.Descricao.Trim(),
            Valor = Math.Round(extraido.Valor, 2, MidpointRounding.AwayFromZero),
            DataMovimentacao = dataMov,
            OrcamentoId = orcVinculado?.Id,
            OrcamentoNumero = orcVinculado?.Numero,
            ClienteId = cliVinculado?.Id,
            ClienteNome = cliVinculado?.Nome ?? extraido.ClienteNome,
            Avisos = avisos
        });
    }

    public async Task<(Guid Id, string Mensagem)> ConfirmarLancamentoCaixaAsync(Guid oficinaId, PreviaLancamentoCaixa previa, CancellationToken ct)
    {
        var dataMov = DateOnly.TryParse(previa.DataMovimentacao, out var dt)
            ? dt
            : DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)).DateTime);

        var salva = await repo.CriarMovimentacaoCaixaAsync(
            oficinaId, previa.OrcamentoId, previa.ClienteId, previa.Tipo, previa.Categoria,
            previa.FormaPagamento, previa.Descricao, previa.Valor, dataMov, ct);

        var sinal = salva.Tipo == "saida" ? "📤 Saída" : "📥 Entrada";
        return (salva.Id, $"✅ {sinal} de {Formatacao.Moeda(salva.Valor)} registrada no Caixa ({salva.Descricao})!");
    }

    private static string FormatarRespostaObjetivaFallback(
        ResultadoConsultaEstoque? estoque,
        ResultadoListarOrcamentos? orcamentos,
        ResultadoConsultarPadroes? padroes,
        ResultadoConsultarClientes? clientes = null,
        ResultadoResumoCaixa? caixa = null)
    {
        var sb = new StringBuilder();
        if (estoque is not null)
        {
            sb.AppendLine($"📦 Estoque ({estoque.TotalItensCadastrados} itens cadastrados | valor atual: {Formatacao.Moeda(estoque.ValorTotalEmEstoque)}):");
            sb.AppendLine($"• Zerados: {estoque.TotalZerados} | Abaixo do mínimo: {estoque.TotalAbaixoDoMinimo} | Em dia: {estoque.TotalOk}");
            foreach (var z in estoque.ItensZerados.Take(12))
                sb.AppendLine($"  - [ZERADO] {z.Nome} (mínimo: {Formatacao.Num(z.EstoqueMinimo)} {z.Unidade} | custo: {Formatacao.Moeda(z.PrecoCusto)})");
            foreach (var a in estoque.ItensAbaixoDoMinimo.Take(10))
                sb.AppendLine($"  - [BAIXO] {a.Nome}: {Formatacao.Num(a.QuantidadeEstoque)}/{Formatacao.Num(a.EstoqueMinimo)} {a.Unidade}");
            sb.AppendLine();
        }
        if (orcamentos is not null)
        {
            sb.AppendLine($"📊 Esteira de Orçamentos ({orcamentos.TotalOrcamentos} total | {orcamentos.TotalAtivosNaEsteira} ativos):");
            sb.AppendLine($"• Valor total na esteira: {Formatacao.Moeda(orcamentos.ValorTotalEsteira)} | Lucro previsto: {Formatacao.Moeda(orcamentos.LucroEstimadoEsteira)}");
            foreach (var o in orcamentos.Orcamentos.Take(10))
                sb.AppendLine($"  - #{o.Numero} {o.ClienteNome} ({o.Ambiente}): {Formatacao.Moeda(o.PrecoFinal)} [{o.Status.ToUpperInvariant()}]");
            sb.AppendLine();
        }
        if (padroes is not null)
        {
            sb.AppendLine($"⚙️ Oficina {padroes.NomeOficina} — Diária: {Formatacao.Moeda(padroes.ValorDiariaOficina)} | Margem: {Formatacao.Num(padroes.MargemLucroPercentual)}% | Taxas: {Formatacao.Num(padroes.TaxasPercentual)}%");
            sb.AppendLine($"• Padrões construtivos: {padroes.TotalPadroesAtivos} ativo(s) de {padroes.TotalPadroes} cadastrado(s).");
            foreach (var p in padroes.Padroes)
                sb.AppendLine($"  - {(p.Ativo ? "[ATIVO]" : "[INATIVO]")} {p.Titulo} ({p.Categoria})");
            sb.AppendLine();
        }
        if (clientes is not null)
        {
            sb.AppendLine($"👥 Clientes ({clientes.TotalClientes} cadastrado(s) | A receber geral: {Formatacao.Moeda(clientes.TotalAReceberGeral)}):");
            foreach (var c in clientes.Clientes.Take(10))
                sb.AppendLine($"  - {c.Nome}: aprovado {Formatacao.Moeda(c.ValorAprovado)} | recebido {Formatacao.Moeda(c.ValorRecebido)} | falta {Formatacao.Moeda(c.FaltaReceber)}");
            sb.AppendLine();
        }
        if (caixa is not null)
        {
            sb.AppendLine($"💰 Caixa ({caixa.MesReferencia}): Entradas {Formatacao.Moeda(caixa.EntradasMes)} | Saídas {Formatacao.Moeda(caixa.SaidasMes)} | Saldo {Formatacao.Moeda(caixa.SaldoMes)} | A receber {Formatacao.Moeda(caixa.TotalAReceber)}");
        }
        return sb.ToString().Trim();
    }
}
