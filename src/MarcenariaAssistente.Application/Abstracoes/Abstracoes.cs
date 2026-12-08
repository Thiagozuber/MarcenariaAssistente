using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Domain.Precificacao;

namespace MarcenariaAssistente.Application.Abstracoes;

public interface IAssistenteIa
{
    Task<NotaFiscalExtraida> ExtrairNotaFiscalAsync(byte[] arquivo, string mimeType, CancellationToken ct);

    Task<PedidoInterpretado> InterpretarPedidoAsync(string? texto, byte[]? audio, string? audioMimeType,
        IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct);

    Task<ProjetoArquiteturaExtraido> InterpretarProjetoArquiteturaAsync(byte[] arquivo, string mimeType,
        IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct);

    Task<IntencaoAssistente> ClassificarIntencaoAsync(string mensagem, string? historico, CancellationToken ct);

    Task<string> ResponderConsultaErpAsync(string pergunta, string? historico, string dadosFerramentasJson, CancellationToken ct);

    Task<MovimentacaoEstoqueExtraida> InterpretarMovimentacaoEstoqueAsync(string texto, IReadOnlyList<Insumo> catalogo, CancellationToken ct);

    Task<LancamentoCaixaExtraido> InterpretarLancamentoCaixaAsync(string texto, string contextoClientesOrcamentos, CancellationToken ct);

    Task<string> AnalisarImagemGeralAsync(byte[] arquivo, string mimeType, string? perguntaUsuario, IReadOnlyList<Insumo> catalogo, CancellationToken ct);

    Task<IaDiagnostico> DiagnosticarAsync(CancellationToken ct);
}

public interface IRepositorio
{
    Task<Operador?> ObterOperadorAsync(string canal, string identificadorExterno, CancellationToken ct);
    Task<Operador> CriarOperadorAsync(Guid oficinaId, Guid usuarioId, CancellationToken ct);
    Task<Oficina> ObterOficinaAsync(Guid oficinaId, CancellationToken ct);
    Task AtualizarOficinaAsync(Guid oficinaId, IReadOnlyDictionary<string, object?> campos, CancellationToken ct);

    Task<IReadOnlyList<Insumo>> ListarInsumosAsync(Guid oficinaId, CancellationToken ct);
    Task<Guid> UpsertInsumoAsync(Guid oficinaId, ItemNotaFiscal item, string? fornecedor, string origem, CancellationToken ct);
    Task AtualizarEstoqueInsumoAsync(Guid oficinaId, Guid insumoId, decimal novaQuantidade, decimal? novoMinimo, CancellationToken ct, bool? controlarEstoque = null);
    Task AtualizarInsumoAsync(Guid oficinaId, Guid insumoId, string nome, string categoria, string unidade, decimal preco, decimal estoque, decimal minimo, bool controlarEstoque, CancellationToken ct);
    Task ExcluirInsumoAsync(Guid oficinaId, Guid insumoId, CancellationToken ct);
    Task ExcluirOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct);
    Task RegistrarMovimentacaoEstoqueAsync(Guid oficinaId, Guid insumoId, Guid? orcamentoId, string tipo, decimal qtd, string? motivo, CancellationToken ct);
    Task<IReadOnlyList<EstoqueMovimentacaoItem>> ListarMovimentacoesEstoqueAsync(Guid oficinaId, Guid? insumoId, int limite, CancellationToken ct);
    Task MesclarInsumosAsync(Guid oficinaId, Guid principalId, Guid duplicadoId, CancellationToken ct);

    Task<Guid> SalvarNotaFiscalAsync(Guid oficinaId, Guid? operadorId, NotaFiscalExtraida nota, CancellationToken ct);
    Task<NotaFiscalSalva?> ObterNotaFiscalAsync(Guid oficinaId, Guid notaId, CancellationToken ct);
    Task AtualizarStatusNotaFiscalAsync(Guid oficinaId, Guid notaId, string status, CancellationToken ct);

    Task<OrcamentoSalvo> SalvarOrcamentoAsync(Guid oficinaId, Guid? operadorId, string pedidoOriginal,
        PedidoInterpretado projeto, ResultadoOrcamento calculo, CancellationToken ct, Guid? clienteId = null);
    Task<OrcamentoSalvo?> AtualizarOrcamentoRascunhoAsync(Guid oficinaId, Guid orcamentoId, string clienteNome, Guid? clienteId,
        PedidoInterpretado projeto, ResultadoOrcamento calculo, CancellationToken ct);
    Task<OrcamentoSalvo?> ObterOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct);
    Task AtualizarStatusOrcamentoAsync(Guid oficinaId, Guid orcamentoId, string status, CancellationToken ct);
    Task<ResultadoTransicaoStatus> TransicionarStatusOrcamentoAtomicoAsync(Guid oficinaId, Guid orcamentoId, string novoStatus, IReadOnlyList<ItemBaixaEstoque> itens, bool forcarSemSaldo, CancellationToken ct);
    Task<IReadOnlyList<OrcamentoSalvo>> ListarOrcamentosAsync(Guid oficinaId, int limite, CancellationToken ct);

    Task<IReadOnlyList<PadraoOficina>> ListarPadroesAsync(Guid oficinaId, CancellationToken ct);
    Task<Guid> CriarPadraoAsync(Guid oficinaId, string titulo, string categoria, string conteudo, bool ativo, CancellationToken ct);
    Task AtualizarPadraoAsync(Guid oficinaId, Guid padraoId, string titulo, string categoria, string conteudo, bool ativo, CancellationToken ct);
    Task ExcluirPadraoAsync(Guid oficinaId, Guid padraoId, CancellationToken ct);
    Task AlternarAtivoPadraoAsync(Guid oficinaId, Guid padraoId, bool ativo, CancellationToken ct);

    // ---------------- Autenticação & SaaS ----------------
    Task<Oficina> CriarOficinaAsync(string nome, string? contato, CancellationToken ct);
    Task<Usuario?> ObterUsuarioPorEmailAsync(string email, CancellationToken ct);
    Task<Usuario?> ObterUsuarioPorIdAsync(Guid usuarioId, CancellationToken ct);
    Task<IReadOnlyList<Usuario>> ListarUsuariosOficinaAsync(Guid oficinaId, CancellationToken ct);
    Task<Usuario> CriarUsuarioAsync(Guid oficinaId, string nome, string email, string senhaHash, string papel, CancellationToken ct);
    Task AtualizarSenhaAsync(Guid usuarioId, string novaSenhaHash, CancellationToken ct);
    Task AtualizarAtivoAsync(Guid oficinaId, Guid usuarioId, bool ativo, CancellationToken ct);
    Task<IReadOnlyList<OficinaResumoAdmin>> ListarTodasOficinasAsync(CancellationToken ct);
    Task CriarResetSenhaAsync(Guid usuarioId, Guid oficinaId, string tokenHash, DateTimeOffset expiraEm, CancellationToken ct);
    Task<ResetSenhaToken?> ObterResetSenhaPorHashAsync(string tokenHash, CancellationToken ct);
    Task<bool> ConsumirResetSenhaAsync(Guid resetId, CancellationToken ct);

    // ---------------- Convites de Cadastro ----------------
    Task<ConviteCadastro> CriarConviteAsync(Guid oficinaId, Guid criadoPorId, string codigo, string? nomeDestinatario, string? emailDestinatario, string papel, string tipoDestino, DateTimeOffset expiraEm, CancellationToken ct);
    Task<ConviteCadastro?> ObterConvitePorCodigoAsync(string codigo, CancellationToken ct);
    Task<IReadOnlyList<ConviteCadastro>> ListarConvitesAsync(Guid oficinaId, CancellationToken ct);
    Task<bool> ConsumirConviteAsync(Guid conviteId, Guid usuarioCriadoId, CancellationToken ct);
    Task<bool> RevogarConviteAsync(Guid oficinaId, Guid conviteId, CancellationToken ct);
    Task<UsuarioSessao> CadastrarPorConviteAtomicoAsync(string codigo, string nome, string email, string senhaHash, string? nomeOficinaNova, CancellationToken ct);
    Task<bool> ExisteSuperAdminAsync(CancellationToken ct);

    // ---------------- Chat & Conversas ----------------
    Task<ChatConversa> CriarConversaAsync(Guid oficinaId, Guid usuarioId, string titulo, CancellationToken ct);
    Task<IReadOnlyList<ChatConversa>> ListarConversasAsync(Guid oficinaId, Guid usuarioId, CancellationToken ct);
    Task<ChatConversa?> ObterConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct);
    Task<bool> AtualizarTituloConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, string titulo, CancellationToken ct);
    Task<bool> FecharConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct);
    Task<bool> ExcluirConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct);
    Task<(ChatMensagem Mensagem, ChatConversa Conversa)> RegistrarMensagemAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, string role, string conteudo, Guid? orcamentoId, CancellationToken ct);
    Task<IReadOnlyList<ChatMensagem>?> ListarMensagensConversaAsync(Guid oficinaId, Guid usuarioId, Guid conversaId, CancellationToken ct);

    // ---------------- Clientes & Caixa (Fase 3) ----------------
    Task<IReadOnlyList<Cliente>> ListarClientesAsync(Guid oficinaId, CancellationToken ct);
    Task<Cliente?> ObterClienteAsync(Guid oficinaId, Guid clienteId, CancellationToken ct);
    Task<Cliente?> ObterOuCriarClientePorNomeAsync(Guid oficinaId, string? nome, CancellationToken ct);
    Task<Cliente> CriarClienteAsync(Guid oficinaId, string nome, string? whatsapp, string? email, string? endereco, string? observacoes, CancellationToken ct);
    Task AtualizarClienteAsync(Guid oficinaId, Guid clienteId, string nome, string? whatsapp, string? email, string? endereco, string? observacoes, CancellationToken ct);
    Task ExcluirClienteAsync(Guid oficinaId, Guid clienteId, CancellationToken ct);

    Task<IReadOnlyList<CaixaMovimentacao>> ListarCaixaAsync(Guid oficinaId, DateOnly? inicio, DateOnly? fim, string? tipo, int limite, CancellationToken ct);
    Task<IReadOnlyList<CaixaMovimentacao>> ListarCaixaPorOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct);
    Task<CaixaMovimentacao> CriarMovimentacaoCaixaAsync(Guid oficinaId, Guid? orcamentoId, Guid? clienteId, string tipo, string categoria, string formaPagamento, string descricao, decimal valor, DateOnly dataMovimentacao, CancellationToken ct);
    Task ExcluirMovimentacaoCaixaAsync(Guid oficinaId, Guid movimentacaoId, CancellationToken ct);
}

public interface IGeradorPdf
{
    byte[] GerarOrcamentoCliente(DocumentoCliente documento);
    byte[] GerarOrdemDeServico(OrcamentoSalvo orcamento, Oficina oficina);
}

public interface IBaixadorLogo
{
    Task<byte[]?> BaixarAsync(string? url, CancellationToken ct);
}
