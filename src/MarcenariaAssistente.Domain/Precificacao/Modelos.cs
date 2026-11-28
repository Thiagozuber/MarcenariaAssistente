namespace MarcenariaAssistente.Domain.Precificacao;

/// <summary>Parâmetros de precificação da oficina (todos ajustáveis pelo marceneiro).</summary>
public sealed record ParametrosPrecificacao
{
    public decimal ValorDiariaOficina { get; init; } = 400m;
    public decimal MargemLucroPercentual { get; init; } = 30m;
    /// <summary>Imposto + maquininha, incidindo sobre o preço final (gross-up).</summary>
    public decimal TaxasPercentual { get; init; } = 5m;
    public decimal AproveitamentoChapaPercentual { get; init; } = 82m;
    public decimal PerdaFitaPercentual { get; init; } = 10m;
    public decimal InsumosDiversosPercentual { get; init; } = 5m;
    public bool PermitirMeiaChapa { get; init; }
}

/// <summary>Preço de custo de um insumo já resolvido no catálogo.</summary>
public sealed record InsumoPreco(string Id, string Nome, string Unidade, decimal PrecoCusto);

/// <summary>Um módulo/móvel (balcão, armário, aéreo, painel...). Medidas em metros.</summary>
public sealed record Modulo
{
    public required string Descricao { get; init; }
    public decimal LarguraM { get; init; }
    public decimal AlturaM { get; init; }
    public decimal ProfundidadeM { get; init; }
    public int Quantidade { get; init; } = 1;
    public int Portas { get; init; }
    public int Gavetas { get; init; }
    public int Prateleiras { get; init; }
    public bool TemFundo { get; init; } = true;
    /// <summary>Área extra de MDF (m²) para peças não modeladas (tamponamentos, nichos...).</summary>
    public decimal AreaExtraM2 { get; init; }
    public required InsumoPreco Chapa { get; init; }
    public InsumoPreco? ChapaFundo { get; init; }
}

/// <summary>Projeto completo a ser orçado.</summary>
public sealed record Projeto
{
    public required string Cliente { get; init; }
    public required string Ambiente { get; init; }
    public required IReadOnlyList<Modulo> Modulos { get; init; }
    public decimal DiasTrabalho { get; init; }
    public InsumoPreco? FitaBorda { get; init; }
    public InsumoPreco? Dobradica { get; init; }
    public InsumoPreco? Corredica { get; init; }
    public InsumoPreco? Puxador { get; init; }
    /// <summary>Itens avulsos (ex.: 4 pés reguláveis, LED). Quantidade na unidade do insumo.</summary>
    public IReadOnlyList<ItemAvulso> ItensAvulsos { get; init; } = [];
}

public sealed record ItemAvulso(InsumoPreco Insumo, decimal Quantidade);

public sealed record LinhaCusto(string Item, string Unidade, decimal Quantidade, decimal PrecoUnitario, decimal Total, string? Observacao = null);

public sealed record ResultadoOrcamento
{
    public required IReadOnlyList<LinhaCusto> Materiais { get; init; }
    public required decimal CustoMateriais { get; init; }
    public required decimal CustoMaoDeObra { get; init; }
    public required decimal CustoTotal { get; init; }
    public required decimal ValorMargem { get; init; }
    public required decimal ValorTaxas { get; init; }
    public required decimal ValorArredondamento { get; init; }
    public required decimal PrecoFinal { get; init; }
    public required decimal AreaMdfM2 { get; init; }
    public required decimal MetrosFita { get; init; }
    public required IReadOnlyList<string> Avisos { get; init; }
}
