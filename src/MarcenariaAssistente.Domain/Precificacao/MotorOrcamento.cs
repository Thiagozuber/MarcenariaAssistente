namespace MarcenariaAssistente.Domain.Precificacao;

/// <summary>
/// Motor de cálculo determinístico. A IA só interpreta o pedido; TODA conta é feita aqui,
/// para ser auditável, testável e nunca "alucinar" preço.
///
/// Modelo geométrico simplificado de caixaria (medidas externas L x A x P):
///  - Laterais: 2 x (A x P) | Base + tampo: 2 x (L x P) | Prateleiras: n x (L x P)
///  - Frentes (portas + gavetas) cobrem L x A. Com portas e gavetas juntas, as gavetas
///    ficam numa coluna de largura L/(portas+1) e as portas dividem o restante.
///  - Caixa de gaveta: 2 laterais (P x 0,15) + frente/traseira internas (largura x 0,15) + fundo (largura x P) em chapa de fundo.
///  - Fita: perímetro de todas as frentes + bordas frontais da caixaria (laterais, base, tampo, prateleiras).
/// </summary>
public static class MotorOrcamento
{
    public const decimal LarguraChapaM = 2.75m;
    public const decimal AlturaChapaM = 1.85m;
    public const decimal AreaChapaM2 = LarguraChapaM * AlturaChapaM; // 5,0875 m²
    private const decimal AlturaCaixaGavetaM = 0.15m;

    public static ResultadoOrcamento Calcular(Projeto projeto, ParametrosPrecificacao p)
    {
        ArgumentNullException.ThrowIfNull(projeto);
        ArgumentNullException.ThrowIfNull(p);
        if (projeto.Modulos.Count == 0) throw new ArgumentException("O projeto precisa de ao menos um módulo.", nameof(projeto));

        var avisos = new List<string>();
        var areaPorChapa = new Dictionary<string, (InsumoPreco Insumo, decimal Area)>();
        var areaPorFundo = new Dictionary<string, (InsumoPreco Insumo, decimal Area)>();
        decimal fitaM = 0, dobradicas = 0, corredicas = 0, puxadores = 0, areaTotal = 0;

        foreach (var m in projeto.Modulos)
        {
            Validar(m);
            var q = m.Quantidade;
            decimal L = m.LarguraM, A = m.AlturaM, P = m.ProfundidadeM;

            // --- Caixaria + frentes (chapa principal)
            var caixaria = 2 * A * P + 2 * L * P + m.Prateleiras * L * P;
            var frentes = (m.Portas + m.Gavetas) > 0 ? L * A : 0;

            var (larguraGaveta, alturaFrenteGaveta, larguraPorta) = Layout(m);
            var caixasGaveta = m.Gavetas * (2 * P * AlturaCaixaGavetaM + 2 * larguraGaveta * AlturaCaixaGavetaM);
            var areaChapa = (caixaria + frentes + caixasGaveta + m.AreaExtraM2) * q;
            Somar(areaPorChapa, m.Chapa, areaChapa);
            areaTotal += areaChapa;

            // --- Fundo do móvel + fundo das gavetas (chapa fina)
            var areaFundo = ((m.TemFundo ? L * A : 0) + m.Gavetas * larguraGaveta * P) * q;
            if (areaFundo > 0)
            {
                if (m.ChapaFundo is null) avisos.Add($"'{m.Descricao}': chapa de fundo não cadastrada; fundo não foi cobrado.");
                else Somar(areaPorFundo, m.ChapaFundo, areaFundo);
            }

            // --- Fita de borda
            var perimetroFrentes = m.Portas * 2 * (larguraPorta + A) + m.Gavetas * 2 * (larguraGaveta + alturaFrenteGaveta);
            var bordasCaixaria = 2 * A + 2 * L + m.Prateleiras * L;
            fitaM += (perimetroFrentes + bordasCaixaria) * q;

            // --- Ferragens
            dobradicas += m.Portas * DobradicasPorPorta(A) * q;
            corredicas += m.Gavetas * q;
            puxadores += (m.Portas + m.Gavetas) * q;
        }

        var linhas = new List<LinhaCusto>();
        foreach (var (insumo, area) in areaPorChapa.Values) linhas.Add(LinhaChapa(insumo, area, p));
        foreach (var (insumo, area) in areaPorFundo.Values) linhas.Add(LinhaChapa(insumo, area, p));

        var fitaComPerda = Arred(fitaM * (1 + p.PerdaFitaPercentual / 100m));
        AdicionarItem(linhas, avisos, projeto.FitaBorda, fitaComPerda, "fita de borda", $"{Arred(fitaM)} m + {p.PerdaFitaPercentual}% perda");
        AdicionarItem(linhas, avisos, projeto.Dobradica, dobradicas, "dobradiça");
        AdicionarItem(linhas, avisos, projeto.Corredica, corredicas, "corrediça");
        AdicionarItem(linhas, avisos, projeto.Puxador, puxadores, "puxador");
        foreach (var avulso in projeto.ItensAvulsos)
            AdicionarItem(linhas, avisos, avulso.Insumo, avulso.Quantidade, avulso.Insumo.Nome);

        var subtotalMateriais = linhas.Sum(l => l.Total);
        if (p.InsumosDiversosPercentual > 0 && subtotalMateriais > 0)
        {
            var diversos = Arred(subtotalMateriais * p.InsumosDiversosPercentual / 100m);
            linhas.Add(new LinhaCusto("Insumos diversos (parafusos, cola, cavilhas)", "vb", 1, diversos, diversos, $"{p.InsumosDiversosPercentual}% dos materiais"));
        }

        var custoMateriais = Arred(linhas.Sum(l => l.Total));

        decimal custoMaoDeObra;
        if (!p.UsarDiasMaoDeObra)
        {
            custoMaoDeObra = 0m;
        }
        else
        {
            var diariaEfetiva = p.ValorDiariaOficina > 0 ? p.ValorDiariaOficina : 400m;
            if (p.ValorDiariaOficina <= 0)
                avisos.Add($"Diária da oficina estava zerada/inválida: aplicada diária padrão de R$ {diariaEfetiva:0.00}.");

            var diasEfetivos = projeto.DiasTrabalho > 0 ? projeto.DiasTrabalho : EstimarDiasTrabalho(projeto.Modulos);
            if (projeto.DiasTrabalho <= 0)
                avisos.Add($"Dias de trabalho não informados: estimado automaticamente em {diasEfetivos:0.#} dia(s).");

            custoMaoDeObra = Arred(diasEfetivos * diariaEfetiva);
        }
        var custoTotal = custoMateriais + custoMaoDeObra;

        // Fórmula de Margem sobre Venda (Gross Margin) com Proteção de Taxas:
        // Preço de Venda = Custo / (1 - (Margem% + Taxas%))
        // Fechamento exato: PrecoFinal = CustoMateriais + CustoMaoDeObra + ValorMargem (Lucro Líquido) + ValorTaxas.
        var margemPct = p.MargemLucroPercentual >= 0 ? p.MargemLucroPercentual : 30m;
        var taxasPct = p.TaxasPercentual >= 0 ? p.TaxasPercentual : 5m;
        var margemFracao = margemPct / 100m;
        var taxasFracao = taxasPct / 100m;
        var divisor = 1m - (margemFracao + taxasFracao);

        // Se a soma ultrapassar 95%, limita o divisor a 5% para evitar divisão por zero ou negativa
        if (divisor <= 0.05m) divisor = 0.05m;

        var precoCalculado = Arred(custoTotal / divisor);
        var precoArredondado = Math.Ceiling(precoCalculado / 10m) * 10m; // arredonda comercialmente para cima

        var valorTaxas = Arred(precoArredondado * taxasFracao);
        var valorArredondamento = Arred(precoArredondado - precoCalculado);
        // O lucro líquido absorve os centavos do arredondamento comercial para fechar 100%:
        // Material + Mão de Obra + Lucro Líquido (ValorMargem) + Taxas == PrecoFinal
        var valorMargem = Arred(precoArredondado - custoTotal - valorTaxas);

        return new ResultadoOrcamento
        {
            Materiais = linhas,
            CustoMateriais = custoMateriais,
            CustoMaoDeObra = custoMaoDeObra,
            CustoTotal = custoTotal,
            ValorMargem = valorMargem,
            ValorTaxas = valorTaxas,
            ValorArredondamento = valorArredondamento,
            PrecoFinal = precoArredondado,
            AreaMdfM2 = Arred(areaTotal),
            MetrosFita = fitaComPerda,
            Avisos = avisos,
        };
    }

    /// <summary>Estima dias mínimos de fabricação + instalação com base nos módulos, portas e gavetas (nunca <= 0).</summary>
    public static decimal EstimarDiasTrabalho(IReadOnlyList<Modulo> modulos)
    {
        if (modulos is null || modulos.Count == 0) return 1.0m;
        var totalModulos = modulos.Sum(m => Math.Max(1, m.Quantidade));
        var complexidade = modulos.Sum(m => (m.Gavetas * 0.2m + m.Portas * 0.1m) * Math.Max(1, m.Quantidade));
        return Math.Max(1.0m, Math.Round(totalModulos * 1.0m + complexidade, 1, MidpointRounding.AwayFromZero));
    }

    public static int DobradicasPorPorta(decimal alturaPortaM) => alturaPortaM switch
    {
        <= 0.9m => 2,
        <= 1.6m => 3,
        _ => 4,
    };

    /// <summary>Quantidade de chapas para uma área, considerando o aproveitamento.</summary>
    public static decimal ChapasNecessarias(decimal areaM2, ParametrosPrecificacao p)
    {
        if (areaM2 <= 0) return 0;
        var util = AreaChapaM2 * p.AproveitamentoChapaPercentual / 100m;
        var bruto = areaM2 / util;
        return p.PermitirMeiaChapa ? Math.Ceiling(bruto * 2) / 2 : Math.Ceiling(bruto);
    }

    private static (decimal LarguraGaveta, decimal AlturaFrenteGaveta, decimal LarguraPorta) Layout(Modulo m)
    {
        decimal L = m.LarguraM, A = m.AlturaM;
        if (m.Gavetas == 0) return (0, 0, m.Portas > 0 ? L / m.Portas : 0);
        if (m.Portas == 0) return (L, A / m.Gavetas, 0);
        var colunaGavetas = L / (m.Portas + 1);
        return (colunaGavetas, A / m.Gavetas, (L - colunaGavetas) / m.Portas);
    }

    private static LinhaCusto LinhaChapa(InsumoPreco insumo, decimal area, ParametrosPrecificacao p)
    {
        var chapas = ChapasNecessarias(area, p);
        return new LinhaCusto(insumo.Nome, "chapa", chapas, insumo.PrecoCusto, Arred(chapas * insumo.PrecoCusto),
            $"{Arred(area)} m² úteis, aproveitamento {p.AproveitamentoChapaPercentual}%",
            Guid.TryParse(insumo.Id, out _) ? insumo.Id : null);
    }

    private static void AdicionarItem(List<LinhaCusto> linhas, List<string> avisos, InsumoPreco? insumo, decimal qtd, string rotulo, string? obs = null)
    {
        if (qtd <= 0) return;
        if (insumo is null) { avisos.Add($"Preço de {rotulo} não cadastrado: {qtd} item(ns) ficaram fora do custo."); return; }
        linhas.Add(new LinhaCusto(insumo.Nome, insumo.Unidade, qtd, insumo.PrecoCusto, Arred(qtd * insumo.PrecoCusto), obs, Guid.TryParse(insumo.Id, out _) ? insumo.Id : null));
    }

    private static void Somar(Dictionary<string, (InsumoPreco, decimal)> acc, InsumoPreco insumo, decimal area)
        => acc[insumo.Id] = acc.TryGetValue(insumo.Id, out var atual) ? (insumo, atual.Item2 + area) : (insumo, area);

    private static void Validar(Modulo m)
    {
        if (m.LarguraM is <= 0 or > 10 || m.AlturaM is <= 0 or > 4 || m.ProfundidadeM is <= 0 or > 1.5m)
            throw new ArgumentException($"Medidas inválidas em '{m.Descricao}' (L={m.LarguraM} A={m.AlturaM} P={m.ProfundidadeM} m).");
        if (m.Quantidade is < 1 or > 100 || m.Portas is < 0 or > 20 || m.Gavetas is < 0 or > 20 || m.Prateleiras is < 0 or > 30)
            throw new ArgumentException($"Quantidades inválidas em '{m.Descricao}'.");
        if (m.AreaExtraM2 is < 0 or > 50) throw new ArgumentException($"Área extra inválida em '{m.Descricao}'.");
    }

    private static decimal Arred(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}
