namespace MarcenariaAssistente.Application.Abstracoes;

/// <summary>Falha em serviço externo com mensagem segura para mostrar ao usuário.</summary>
public sealed class FalhaExternaException(string mensagemUsuario, Exception? inner = null) : Exception(mensagemUsuario, inner);

/// <summary>Violação de regra de negócio/validação em operações de chat com status HTTP explícito (400, 404, 409).</summary>
public sealed class ChatOperacaoException(int statusCode, string codigo, string mensagemUsuario, Exception? inner = null)
    : Exception(mensagemUsuario, inner)
{
    public int StatusCode { get; } = statusCode;
    public string Codigo { get; } = codigo;
}
