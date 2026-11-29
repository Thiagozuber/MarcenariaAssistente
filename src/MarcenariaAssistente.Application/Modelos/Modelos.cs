using MarcenariaAssistente.Domain.Precificacao;

namespace MarcenariaAssistente.Application.Modelos;

// ---------------- Dados persistidos ----------------

public sealed record Operador(Guid Id, Guid OficinaId, string Nome);

public sealed record IaDiagnostico
{
    public bool GeminiOk { get; init; }
    public string? ModeloAtivo { get; init; }
    public List<string> ModelosFlash { get; init; } = [];
    public string? ErroGemini { get; init; }
    public bool GroqConfigurado { get; init; }
    public bool GroqOk { get; init; }
}

public sealed record PadraoOficina
{
    public Guid Id { get; init; }
    public Guid OficinaId { get; init; }
    public string Titulo { get; init; } = "";
    public string Categoria { get; init; } = "geral";
    public string Conteudo { get; init; } = "";
    public bool Ativo { get; init; } = true;
    public DateTimeOffset CriadoEm { get; init; }
    public DateTimeOffset AtualizadoEm { get; init; }
}

public sealed record Oficina
{
    public Guid Id { get; init; }
    public string Nome { get; init; } = "";
    public string? Contato { get; init; }
    public string? LogoUrl { get; init; }
    public string? CorPrimaria { get; init; }
    public decimal ValorDiariaOficina { get; init; }
    public decimal MargemLucroPercentual { get; init; }
    public decimal TaxasPercentual { get; init; }
    public decimal AproveitamentoChapaPct { get; init; }
    public decimal PerdaFitaPercentual { get; init; }
    public decimal InsumosDiversosPct { get; init; }
    public bool PermitirMeiaChapa { get; init; }
    public int PrazoPadraoDias { get; init; }
    public string CondicoesPagamento { get; init; } = "";
    public int ValidadeOrcamentoDias { get; init; }
    public string? DiretrizesIa { get; init; }
    public bool KeepaliveAtivo { get; init; }
    public string KeepaliveInicio { get; init; } = "09:00";
    public string KeepaliveFim { get; init; } = "17:00";
    public string KeepaliveDias { get; init; } = "1,2,3,4,5";

    public ParametrosPrecificacao Parametros() => new()
    {
        ValorDiariaOficina = ValorDiariaOficina,
        MargemLucroPercentual = MargemLucroPercentual,
        TaxasPercentual = TaxasPercentual,
        AproveitamentoChapaPercentual = AproveitamentoChapaPct,
        PerdaFitaPercentual = PerdaFitaPercentual,
        InsumosDiversosPercentual = InsumosDiversosPct,
        PermitirMeiaChapa = PermitirMeiaChapa,
    };
}

public sealed record Insumo
{
    public Guid Id { get; init; }
    public string Nome { get; init; } = "";
    public string Categoria { get; init; } = "";
    public string Unidade { get; init; } = "";
    public decimal? EspessuraMm { get; init; }
    public decimal PrecoCusto { get; init; }
    public decimal QuantidadeEstoque { get; init; }
    public decimal EstoqueMinimo { get; init; }
    public bool Padrao { get; init; }
    public DateTimeOffset AtualizadoEm { get; init; }

    public InsumoPreco ParaPreco() => new(Id.ToString(), Nome, Unidade, PrecoCusto);
}

public sealed record ItemNotaFiscal
{
    public string Nome { get; init; } = "";
    public string Categoria { get; init; } = "outros";
    public string Unidade { get; init; } = "un";
    public decimal? EspessuraMm { get; init; }
    public decimal Quantidade { get; init; }
    public decimal PrecoUnitario { get; init; }
}

public sealed record NotaFiscalExtraida
{
    public bool EhNotaFiscal { get; init; }
    public string? Fornecedor { get; init; }
    public List<ItemNotaFiscal> Itens { get; init; } = [];
}

public sealed record NotaFiscalSalva(Guid Id, Guid OficinaId, string? Fornecedor, List<ItemNotaFiscal> Itens, string Status);

public sealed record OrcamentoSalvo
{
    public Guid Id { get; init; }
    public Guid OficinaId { get; init; }
    public long Numero { get; init; }
    public string ClienteNome { get; init; } = "";
    public PedidoInterpretado Projeto { get; init; } = new();
    public ResultadoOrcamento Calculo { get; init; } = null!;
    public decimal PrecoFinal { get; init; }
    public string Status { get; init; } = "rascunho";
    public DateTimeOffset CriadoEm { get; init; }
}

// ---------------- Saída da IA (interpretação do pedido) ----------------

public sealed record PedidoInterpretado
{
    public bool EhPedidoDeOrcamento { get; init; }
    /// <summary>Resposta curta ao marceneiro quando não é pedido ou faltam dados.</summary>
    public string? MensagemAoUsuario { get; init; }
    public string? Transcricao { get; init; }
    public string? Cliente { get; init; }
    public string? Ambiente { get; init; }
    public decimal DiasTrabalho { get; init; }
    public int? PrazoEntregaDias { get; init; }
    public List<ModuloInterpretado> Modulos { get; init; } = [];
    public string? FitaInsumoId { get; init; }
    public string? DobradicaInsumoId { get; init; }
    public string? CorredicaInsumoId { get; init; }
    public string? PuxadorInsumoId { get; init; }
    public List<ItemAvulsoInterpretado> ItensAvulsos { get; init; } = [];
    /// <summary>Especificações técnicas para o cliente (ex.: "MDF 15mm Branco TX").</summary>
    public List<string> Especificacoes { get; init; } = [];
}

public sealed record ModuloInterpretado
{
    public string Descricao { get; init; } = "";
    public decimal LarguraM { get; init; }
    public decimal AlturaM { get; init; }
    public decimal ProfundidadeM { get; init; }
    public int Quantidade { get; init; } = 1;
    public int Portas { get; init; }
    public int Gavetas { get; init; }
    public int Prateleiras { get; init; }
    public bool TemFundo { get; init; } = true;
    public decimal AreaExtraM2 { get; init; }
    public string? ChapaInsumoId { get; init; }
    public string? FundoInsumoId { get; init; }
}

public sealed record ItemAvulsoInterpretado(string InsumoId, decimal Quantidade);

// ---------------- Mensageria agnóstica de canal ----------------

public enum TipoAnexo { Nenhum, Imagem, Pdf, Audio }

public sealed record MensagemEntrada
{
    public required string Canal { get; init; }
    /// <summary>Para onde responder (conversa).</summary>
    public required string ChatId { get; init; }
    /// <summary>Quem enviou (usado na autorização - em grupo, ChatId é o grupo).</summary>
    public required string RemetenteId { get; init; }
    public string? Texto { get; init; }
    public TipoAnexo Anexo { get; init; }
    public Func<CancellationToken, Task<(byte[] Dados, string MimeType)>>? BaixarAnexo { get; init; }
    /// <summary>Dados de botão clicado (callback).</summary>
    public string? Acao { get; init; }
}

public sealed record Botao(string Texto, string Acao);

public sealed record RespostaSaida
{
    public string? TextoHtml { get; init; }
    public IReadOnlyList<Botao> Botoes { get; init; } = [];
    public byte[]? Documento { get; init; }
    public string? NomeDocumento { get; init; }

    public static RespostaSaida Texto(string html, params Botao[] botoes) => new() { TextoHtml = html, Botoes = botoes };
}

// ---------------- Documento para o cliente (sem custos!) ----------------

public sealed record DocumentoCliente
{
    public required string NomeOficina { get; init; }
    public string? Contato { get; init; }
    public byte[]? Logo { get; init; }
    public string? CorPrimaria { get; init; }
    public required long Numero { get; init; }
    public required DateOnly Data { get; init; }
    public required string Cliente { get; init; }
    public required string Ambiente { get; init; }
    public required IReadOnlyList<string> Itens { get; init; }
    public required IReadOnlyList<string> Especificacoes { get; init; }
    public required int PrazoEntregaDias { get; init; }
    public required string CondicoesPagamento { get; init; }
    public required int ValidadeDias { get; init; }
    public required decimal ValorTotal { get; init; }
}

// ---------------- Leitura de Projeto de Engenharia / Arquitetura ----------------

public sealed record ModuloProjetoArquitetura
{
    public string Ambiente { get; init; } = "";
    public string Nome { get; init; } = "";
    public decimal LarguraM { get; init; }
    public decimal AlturaM { get; init; }
    public decimal ProfundidadeM { get; init; }
    public int Portas { get; init; }
    public int Gavetas { get; init; }
    public int Prateleiras { get; init; }
    public string? MaterialSugerido { get; init; }
    public string? ObservacoesTecnicas { get; init; }
}

public sealed record ProjetoArquiteturaExtraido
{
    public bool EhProjetoValido { get; init; }
    public string? ResumoGeral { get; init; }
    public List<ModuloProjetoArquitetura> Modulos { get; init; } = [];
    public List<string> AvisosTecnicos { get; init; } = [];
    public string? MensagemAoMarceneiro { get; init; }
}

// ---------------- Ficha de Corte / Ordem de Serviço da Oficina ----------------

public sealed record PecaCorte
{
    public string Descricao { get; init; } = "";
    public int Quantidade { get; init; }
    public decimal ComprimentoMm { get; init; }
    public decimal LarguraMm { get; init; }
    public decimal EspessuraMm { get; init; }
    public string FitaBorda { get; init; } = ""; // ex: "1L (Frente)", "4L (Todas as Bordas)", "Sem Fita"
    public string Material { get; init; } = "";
    public string? Observacoes { get; init; }
}

public sealed record OrdemDeServicoOficina
{
    public long NumeroOrcamento { get; init; }
    public string Cliente { get; init; } = "";
    public string Ambiente { get; init; } = "";
    public DateOnly Data { get; init; }
    public int PrazoDias { get; init; }
    public string NomeOficina { get; init; } = "";
    public List<PecaCorte> Pecas { get; init; } = [];
    public List<string> FerragensSeparar { get; init; } = [];
    public List<string> Checklist { get; init; } = [];
}
