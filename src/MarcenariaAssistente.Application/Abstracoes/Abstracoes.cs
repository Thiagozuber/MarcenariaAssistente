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

    Task<IaDiagnostico> DiagnosticarAsync(CancellationToken ct);
}

public interface IRepositorio
{
    Task<Operador?> ObterOperadorAsync(string canal, string identificadorExterno, CancellationToken ct);
    Task<Oficina> ObterOficinaAsync(Guid oficinaId, CancellationToken ct);
    Task AtualizarOficinaAsync(Guid oficinaId, IReadOnlyDictionary<string, object?> campos, CancellationToken ct);

    Task<IReadOnlyList<Insumo>> ListarInsumosAsync(Guid oficinaId, CancellationToken ct);
    Task<Guid> UpsertInsumoAsync(Guid oficinaId, ItemNotaFiscal item, string? fornecedor, string origem, CancellationToken ct);
    Task AtualizarEstoqueInsumoAsync(Guid insumoId, decimal novaQuantidade, decimal? novoMinimo, CancellationToken ct);
    Task AtualizarInsumoAsync(Guid oficinaId, Guid insumoId, string nome, string categoria, string unidade, decimal preco, decimal estoque, decimal minimo, CancellationToken ct);
    Task ExcluirInsumoAsync(Guid oficinaId, Guid insumoId, CancellationToken ct);
    Task ExcluirOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct);
    Task RegistrarMovimentacaoEstoqueAsync(Guid oficinaId, Guid insumoId, Guid? orcamentoId, string tipo, decimal qtd, string? motivo, CancellationToken ct);

    Task<Guid> SalvarNotaFiscalAsync(Guid oficinaId, Guid? operadorId, NotaFiscalExtraida nota, CancellationToken ct);
    Task<NotaFiscalSalva?> ObterNotaFiscalAsync(Guid oficinaId, Guid notaId, CancellationToken ct);
    Task AtualizarStatusNotaFiscalAsync(Guid notaId, string status, CancellationToken ct);

    Task<OrcamentoSalvo> SalvarOrcamentoAsync(Guid oficinaId, Guid? operadorId, string pedidoOriginal,
        PedidoInterpretado projeto, ResultadoOrcamento calculo, CancellationToken ct);
    Task<OrcamentoSalvo?> ObterOrcamentoAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct);
    Task AtualizarStatusOrcamentoAsync(Guid orcamentoId, string status, CancellationToken ct);
    Task<IReadOnlyList<OrcamentoSalvo>> ListarOrcamentosAsync(Guid oficinaId, int limite, CancellationToken ct);

    Task<IReadOnlyList<PadraoOficina>> ListarPadroesAsync(Guid oficinaId, CancellationToken ct);
    Task<Guid> CriarPadraoAsync(Guid oficinaId, string titulo, string categoria, string conteudo, bool ativo, CancellationToken ct);
    Task AtualizarPadraoAsync(Guid padraoId, string titulo, string categoria, string conteudo, bool ativo, CancellationToken ct);
    Task ExcluirPadraoAsync(Guid padraoId, CancellationToken ct);
    Task AlternarAtivoPadraoAsync(Guid padraoId, bool ativo, CancellationToken ct);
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
