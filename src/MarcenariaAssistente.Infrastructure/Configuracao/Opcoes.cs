using System.ComponentModel.DataAnnotations;

namespace MarcenariaAssistente.Infrastructure.Configuracao;

public sealed class SupabaseOptions
{
    public const string Secao = "Supabase";
    [Required, Url] public string Url { get; set; } = "";
    /// <summary>Chave SECRET (sb_secret_...). Só no servidor, nunca em front-end.</summary>
    [Required] public string SecretKey { get; set; } = "";
}

public sealed class GeminiOptions
{
    public const string Secao = "Gemini";
    [Required] public string ApiKey { get; set; } = "";
    public string Modelo { get; set; } = "gemini-2.0-flash";
    [Range(5, 120)] public int TimeoutSegundos { get; set; } = 60;
}

public sealed class GroqOptions
{
    public const string Secao = "Groq";
    public string? ApiKey { get; set; }
    public string ModeloAudio { get; set; } = "whisper-large-v3";
    public string ModeloTexto { get; set; } = "llama-3.3-70b-versatile";
    [Range(2, 60)] public int TimeoutSegundos { get; set; } = 15;
}

public sealed class TelegramOptions
{
    public const string Secao = "Telegram";
    [Required] public string BotToken { get; set; } = "";
    /// <summary>Segredo enviado pelo Telegram no header X-Telegram-Bot-Api-Secret-Token (A-Z a-z 0-9 _ -).</summary>
    [Required, MinLength(24), RegularExpression("^[A-Za-z0-9_-]+$")] public string WebhookSecret { get; set; } = "";
    /// <summary>URL pública (ex.: https://marcenaria-assistente.onrender.com). Vazio => modo polling (dev local).</summary>
    public string? PublicUrl { get; set; }
    [Range(1, 50)] public int TamanhoMaximoArquivoMb { get; set; } = 10;
}

public sealed class OficinaOptions
{
    public const string Secao = "Oficina";
    /// <summary>Oficina usada pelo MCP (cada chave MCP pertence a uma oficina).</summary>
    public Guid? Id { get; set; }
}

public sealed class McpOptions
{
    public const string Secao = "Mcp";
    /// <summary>Bearer token do endpoint /mcp. Vazio => MCP desligado.</summary>
    public string? ApiKey { get; set; }
}
