using MarcenariaAssistente.Domain.Precificacao;

namespace MarcenariaAssistente.Application.Modelos;

// ---------------- Autenticação & SaaS Multi-tenant ----------------

public sealed record UsuarioSessao(
    Guid Id,
    Guid OficinaId,
    string Nome,
    string Email,
    string Papel,
    bool Ativo
);

public sealed record Usuario(
    Guid Id,
    Guid OficinaId,
    string Nome,
    string Email,
    string SenhaHash,
    string Papel,
    bool Ativo,
    DateTimeOffset CriadoEm,
    DateTimeOffset AtualizadoEm
);

public sealed record ConviteCadastro
{
    public Guid Id { get; init; }
    public string Codigo { get; init; } = "";
    public Guid? OficinaId { get; init; }
    public Guid? CriadoPorId { get; init; }
    public string? EmailDestinatario { get; init; }
    public string? NomeDestinatario { get; init; }
    public string Papel { get; init; } = "operador";
    public string TipoDestino { get; init; } = "mesma_oficina"; // mesma_oficina | nova_oficina
    public string Status { get; init; } = "pendente"; // pendente | usado | revogado
    public DateTimeOffset ExpiraEm { get; init; }
    public DateTimeOffset? UsadoEm { get; init; }
    public Guid? UsadoPorId { get; init; }
    public DateTimeOffset CriadoEm { get; init; }
}

public sealed record ResetSenhaToken(
    Guid Id,
    Guid UsuarioId,
    Guid OficinaId,
    string TokenHash,
    DateTimeOffset ExpiraEm,
    DateTimeOffset? UsadoEm,
    DateTimeOffset CriadoEm
);

public sealed record OficinaResumoAdmin(
    Guid Id,
    string Nome,
    string Nicho,
    string? Contato,
    DateTimeOffset CriadoEm
);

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
    public string? ErroGroq { get; init; }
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
    public string Nicho { get; init; } = "marcenaria";
    public string? Contato { get; init; }
    // [FUTURO - Item 2] Chaves de IA por oficina (gemini_api_key_enc / groq_api_key_enc / ia_provedor_preferido) reservadas no banco.
    public string? LogoUrl { get; init; }
    public string? CorPrimaria { get; init; }
    public decimal ValorDiariaOficina { get; init; }
    public bool UsarDiasMaoDeObra { get; init; } = true;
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
        ValorDiariaOficina = ValorDiariaOficina > 0 ? ValorDiariaOficina : 400m,
        MargemLucroPercentual = MargemLucroPercentual >= 0 ? MargemLucroPercentual : 30m,
        TaxasPercentual = TaxasPercentual >= 0 ? TaxasPercentual : 5m,
        AproveitamentoChapaPercentual = AproveitamentoChapaPct is >= 50m and <= 100m ? AproveitamentoChapaPct : 82m,
        PerdaFitaPercentual = PerdaFitaPercentual >= 0 ? PerdaFitaPercentual : 10m,
        InsumosDiversosPercentual = InsumosDiversosPct >= 0 ? InsumosDiversosPct : 5m,
        PermitirMeiaChapa = PermitirMeiaChapa,
        UsarDiasMaoDeObra = UsarDiasMaoDeObra,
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
    public bool ControlarEstoque { get; init; } = true;
    public DateTimeOffset AtualizadoEm { get; init; }

    public InsumoPreco ParaPreco() => new(Id.ToString(), Nome, Unidade, PrecoCusto);
}

public sealed record EstoqueMovimentacaoItem(
    long Id,
    Guid OficinaId,
    Guid InsumoId,
    Guid? OrcamentoId,
    string Tipo,
    decimal Quantidade,
    decimal QuantidadeAnterior,
    decimal QuantidadeAtual,
    string? Motivo,
    DateTimeOffset RegistradoEm
);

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
    public Guid? ClienteId { get; init; }
    public long Numero { get; init; }
    public string ClienteNome { get; init; } = "";
    public PedidoInterpretado Projeto { get; init; } = new();
    public ResultadoOrcamento Calculo { get; init; } = null!;
    public decimal PrecoFinal { get; init; }
    public string Status { get; init; } = "rascunho";
    public bool EstoqueBaixado { get; init; }
    public DateTimeOffset CriadoEm { get; init; }
}

public sealed record Cliente
{
    public Guid Id { get; init; }
    public Guid OficinaId { get; init; }
    public string Nome { get; init; } = "";
    public string NomeNormalizado { get; init; } = "";
    public string? Whatsapp { get; init; }
    public string? Email { get; init; }
    public string? Endereco { get; init; }
    public string? Observacoes { get; init; }
    public bool Ativo { get; init; } = true;
    public DateTimeOffset CriadoEm { get; init; }
    public DateTimeOffset AtualizadoEm { get; init; }
}

public sealed record CaixaMovimentacao
{
    public Guid Id { get; init; }
    public Guid OficinaId { get; init; }
    public Guid? OrcamentoId { get; init; }
    public Guid? ClienteId { get; init; }
    public string Tipo { get; init; } = "entrada";
    public string Categoria { get; init; } = "outros";
    public string FormaPagamento { get; init; } = "pix";
    public string Descricao { get; init; } = "";
    public decimal Valor { get; init; }
    public DateOnly DataMovimentacao { get; init; }
    public DateTimeOffset CriadoEm { get; init; }
}

public sealed record ChatConversa
{
    public Guid Id { get; init; }
    public Guid OficinaId { get; init; }
    public Guid UsuarioId { get; init; }
    public string Titulo { get; init; } = "Nova conversa";
    public string Status { get; init; } = "aberta";
    public int LimiteMensagens { get; init; } = 50;
    public int TotalMensagens { get; init; }
    public DateTimeOffset CriadoEm { get; init; }
    public DateTimeOffset AtualizadoEm { get; init; }
}

public sealed record ChatMensagem
{
    public Guid Id { get; init; }
    public Guid ConversaId { get; init; }
    public Guid OficinaId { get; init; }
    public string Role { get; init; } = "user"; // user, assistant ou system
    public string Conteudo { get; init; } = "";
    public Guid? OrcamentoId { get; init; }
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
    public string? CondicoesPagamento { get; init; }
    public decimal? SinalPercentual { get; init; }
    public int? NumeroParcelas { get; init; }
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

// ---------------- Fase 1: Assistente conectado ao ERP (Intenção, Leitura & Prévias) ----------------

public sealed record IntencaoAssistente
{
    /// <summary>consulta_erp | orcamento | movimentacao_estoque | conversa_geral</summary>
    public string Intencao { get; init; } = "orcamento";
    /// <summary>Ferramentas de leitura selecionadas: consultar_estoque, listar_orcamentos, consultar_padroes</summary>
    public List<string> Ferramentas { get; init; } = [];
    public string? FiltroBusca { get; init; }
}

public sealed record ItemEstoqueConsulta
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
    public string Situacao { get; init; } = "OK";
    public decimal FaltaParaMinimo { get; init; }
}

public sealed record ItemListaComprasConsolidada
{
    public string Nome { get; init; } = "";
    public string Categoria { get; init; } = "outros";
    public string Unidade { get; init; } = "un";
    public decimal DemandaOrcamentos { get; init; }
    public decimal SaldoEstoqueAtual { get; init; }
    public decimal QuantidadeFaltante { get; init; }
    public decimal PrecoUnitarioEstimado { get; init; }
    public decimal SubtotalEstimado { get; init; }
    public bool NaoCadastradoOuPendente { get; init; }
    public List<string> OrigemOrcamentos { get; init; } = [];
}

public sealed record ListaComprasConsolidada
{
    public int TotalOrcamentosConsiderados { get; init; }
    public List<string> OrcamentosReferencia { get; init; } = [];
    public int TotalItensParaComprar { get; init; }
    public int TotalItensNaoCadastradosPendentes { get; init; }
    public decimal CustoEstimadoReposicao { get; init; }
    public List<ItemListaComprasConsolidada> ItensParaComprar { get; init; } = [];
    public List<ItemEstoqueConsulta> ReposicaoEstoqueMinimoSemOrcamento { get; init; } = [];
    public string TextoProntoWhatsApp { get; init; } = "";
}

public sealed record ResultadoConsultaEstoque
{
    public int TotalItensCadastrados { get; init; }
    public int TotalZerados { get; init; }
    public int TotalAbaixoDoMinimo { get; init; }
    public int TotalEmAlerta { get; init; }
    public int TotalOk { get; init; }
    public decimal ValorTotalEmEstoque { get; init; }
    public List<ItemEstoqueConsulta> ItensZerados { get; init; } = [];
    public List<ItemEstoqueConsulta> ItensAbaixoDoMinimo { get; init; } = [];
    public List<ItemEstoqueConsulta> Itens { get; init; } = [];
    public ListaComprasConsolidada? ListaComprasMadeireira { get; init; }
}

public sealed record ResumoStatusEsteira(string Status, int Quantidade, decimal ValorTotal);

public sealed record OrcamentoConsultaItem
{
    public Guid Id { get; init; }
    public long Numero { get; init; }
    public string ClienteNome { get; init; } = "";
    public string Ambiente { get; init; } = "";
    public decimal PrecoFinal { get; init; }
    public decimal CustoTotal { get; init; }
    public decimal LucroEstimado { get; init; }
    public string Status { get; init; } = "";
    public string CriadoEmData { get; init; } = "";
    public int DiasDesdeCriacao { get; init; }
}

public sealed record ResultadoListarOrcamentos
{
    public int TotalOrcamentos { get; init; }
    public int TotalAtivosNaEsteira { get; init; }
    public int TotalCancelados { get; init; }
    public decimal ValorTotalEsteira { get; init; }
    public decimal CustoTotalEsteira { get; init; }
    public decimal LucroEstimadoEsteira { get; init; }
    public int OrcamentosParadosMaisDe5Dias { get; init; }
    public List<ResumoStatusEsteira> ResumoPorStatus { get; init; } = [];
    public List<OrcamentoConsultaItem> Orcamentos { get; init; } = [];
}

public sealed record PadraoConsultaItem(Guid Id, string Titulo, string Categoria, bool Ativo, string Conteudo);

public sealed record ResultadoConsultarPadroes
{
    public string NomeOficina { get; init; } = "";
    public decimal ValorDiariaOficina { get; init; }
    public bool UsarDiasMaoDeObra { get; init; } = true;
    public decimal MargemLucroPercentual { get; init; }
    public decimal TaxasPercentual { get; init; }
    public decimal AproveitamentoChapaPct { get; init; }
    public decimal PerdaFitaPercentual { get; init; }
    public int PrazoPadraoDias { get; init; }
    public string CondicoesPagamento { get; init; } = "";
    public string? DiretrizesMestreIa { get; init; }
    public int TotalPadroes { get; init; }
    public int TotalPadroesAtivos { get; init; }
    public List<PadraoConsultaItem> Padroes { get; init; } = [];
}

public sealed record PreviaOrcamentoCalculado
{
    public required PedidoInterpretado Pedido { get; init; }
    public required ResultadoOrcamento Calculo { get; init; }
    public required string Cliente { get; init; }
    public required string Ambiente { get; init; }
    public required decimal DiasTrabalho { get; init; }
    public required decimal PrecoFinal { get; init; }
    public required string ResumoTexto { get; init; }
    public required List<string> Avisos { get; init; }
}

public sealed record ItemMovimentacaoEstoque
{
    public string? InsumoId { get; init; }
    public string Nome { get; init; } = "";
    public string Categoria { get; init; } = "outros";
    public string Unidade { get; init; } = "un";
    public decimal? EspessuraMm { get; init; }
    public decimal Quantidade { get; init; }
    public decimal? PrecoUnitario { get; init; }
}

public sealed record MovimentacaoEstoqueExtraida
{
    public bool EhMovimentacaoValida { get; init; }
    /// <summary>"entrada" ou "saida"</summary>
    public string TipoOperacao { get; init; } = "entrada";
    public string? FornecedorOuMotivo { get; init; }
    public string? MensagemAoUsuario { get; init; }
    public List<ItemMovimentacaoEstoque> Itens { get; init; } = [];
}

public sealed record ItemMovimentacaoPrevia
{
    public Guid? InsumoId { get; init; }
    public string Nome { get; init; } = "";
    public string Categoria { get; init; } = "outros";
    public string Unidade { get; init; } = "un";
    public decimal? EspessuraMm { get; init; }
    public decimal Quantidade { get; init; }
    public decimal PrecoUnitario { get; init; }
    public decimal SaldoAtual { get; init; }
    public decimal SaldoProjetado { get; init; }
    public bool NovoCadastro { get; init; }
}

public sealed record PreviaMovimentacaoEstoque
{
    public required string TipoOperacao { get; init; }
    public required string FornecedorOuMotivo { get; init; }
    public required List<ItemMovimentacaoPrevia> Itens { get; init; }
    public required List<string> Avisos { get; init; }
}

// ---------------- Etapa 4: IA conectada a Clientes & Caixa ----------------

public sealed record ClienteConsultaItem
{
    public Guid Id { get; init; }
    public string Nome { get; init; } = "";
    public string? Whatsapp { get; init; }
    public string? Endereco { get; init; }
    public int TotalOrcamentos { get; init; }
    public int TotalAprovados { get; init; }
    public decimal ValorAprovado { get; init; }
    public decimal ValorRecebido { get; init; }
    public decimal FaltaReceber { get; init; }
    public List<string> OrcamentosResumo { get; init; } = [];
}

public sealed record ResultadoConsultarClientes
{
    public int TotalClientes { get; init; }
    public int TotalComSaldoPendente { get; init; }
    public decimal TotalAReceberGeral { get; init; }
    public List<ClienteConsultaItem> Clientes { get; init; } = [];
}

public sealed record AReceberConsultaItem
{
    public long Numero { get; init; }
    public string ClienteNome { get; init; } = "";
    public string Ambiente { get; init; } = "";
    public string Status { get; init; } = "";
    public decimal ValorTotal { get; init; }
    public decimal ValorRecebido { get; init; }
    public decimal FaltaReceber { get; init; }
}

public sealed record MovimentacaoCaixaConsultaItem
{
    public string Data { get; init; } = "";
    public string Tipo { get; init; } = "";
    public string Categoria { get; init; } = "";
    public string FormaPagamento { get; init; } = "";
    public string Descricao { get; init; } = "";
    public decimal Valor { get; init; }
    public string? ClienteNome { get; init; }
    public long? OrcamentoNumero { get; init; }
}

public sealed record ResultadoResumoCaixa
{
    public string MesReferencia { get; init; } = "";
    public decimal EntradasMes { get; init; }
    public decimal SaidasMes { get; init; }
    public decimal DespesasMaterialMes { get; init; }
    public decimal SaldoMes { get; init; }
    public decimal TotalAReceber { get; init; }
    public List<AReceberConsultaItem> AReceberPorOrcamento { get; init; } = [];
    public List<MovimentacaoCaixaConsultaItem> UltimasMovimentacoes { get; init; } = [];
}

public sealed record LancamentoCaixaExtraido
{
    public bool EhLancamentoValido { get; init; }
    public string Tipo { get; init; } = "entrada";
    public string Categoria { get; init; } = "outros";
    public string FormaPagamento { get; init; } = "pix";
    public string Descricao { get; init; } = "";
    public decimal Valor { get; init; }
    public string? DataMovimentacao { get; init; }
    public long? OrcamentoNumero { get; init; }
    public string? ClienteNome { get; init; }
    public string? MensagemAoUsuario { get; init; }
}

public sealed record PreviaLancamentoCaixa
{
    public required string Tipo { get; init; }
    public required string Categoria { get; init; }
    public required string FormaPagamento { get; init; }
    public required string Descricao { get; init; }
    public required decimal Valor { get; init; }
    public required string DataMovimentacao { get; init; }
    public Guid? OrcamentoId { get; init; }
    public long? OrcamentoNumero { get; init; }
    public Guid? ClienteId { get; init; }
    public string? ClienteNome { get; init; }
    public required List<string> Avisos { get; init; }
}

// ---------------- Prioridade 2: Transição Atômica de Estoque ----------------

public sealed record ItemBaixaEstoque(Guid InsumoId, decimal Quantidade);

public sealed record ItemSaldoInsuficiente(
    Guid InsumoId,
    string Nome,
    string Unidade,
    decimal SaldoAtual,
    decimal Necessario
);

public sealed record ResultadoTransicaoStatus(
    bool Ok,
    string? Codigo,
    string Status,
    bool EstoqueBaixado,
    string? Aviso,
    List<ItemSaldoInsuficiente> Faltantes
);
