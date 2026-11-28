namespace MarcenariaAssistente.Application.Abstracoes;

/// <summary>Falha em serviço externo com mensagem segura para mostrar ao usuário.</summary>
public sealed class FalhaExternaException(string mensagemUsuario, Exception? inner = null) : Exception(mensagemUsuario, inner);
