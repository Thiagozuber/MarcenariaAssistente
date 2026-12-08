using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Infrastructure.Configuracao;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarcenariaAssistente.Infrastructure.Ia;

public interface ITranscritorAudio
{
    Task<string?> TranscreverAsync(byte[] audio, string mimeType, CancellationToken ct);
    Task<PedidoInterpretado?> InterpretarPedidoAsync(string texto, IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct);
    bool Configurado { get; }
    Task<(bool Ok, string? Erro)> DiagnosticarAsync(CancellationToken ct);
    /// <summary>Estrutura um texto qualquer em JSON tipado (usado como reforço quando a visão do Gemini falha em PDFs digitais).</summary>
    Task<T?> EstruturarAsync<T>(string sistema, string usuario, string schema, CancellationToken ct) where T : class;
}

/// <summary>
/// Executa com velocidade extrema (< 1 segundo) no Groq:
/// 1. Whisper Large v3 (ou turbo) para áudio
/// 2. Modelos de texto descobertos dinamicamente via GET /openai/v1/models (com cache de 1h e fallback automático).
/// </summary>
public sealed class GroqTranscritor(HttpClient http, IOptions<GroqOptions> opcoes, ILogger<GroqTranscritor> log) : ITranscritorAudio
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
    private static readonly SemaphoreSlim Trava = new(1, 1);
    private static IReadOnlyList<string> _modelosTexto = [];
    private static DateTimeOffset _expira = DateTimeOffset.MinValue;

    public bool Configurado => !string.IsNullOrWhiteSpace(opcoes.Value.ApiKey);

    public async Task<(bool Ok, string? Erro)> DiagnosticarAsync(CancellationToken ct)
    {
        var apiKey = opcoes.Value.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, "Chave do Groq não configurada.");

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Get, "openai/v1/models");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var resp = await http.SendAsync(req, cts.Token);
            if (resp.IsSuccessStatusCode)
                return (true, null);

            var msg = $"HTTP {(int)resp.StatusCode}";
            return (false, msg);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private async Task<IReadOnlyList<string>> ObterModelosTextoAsync(string apiKey, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow >= _expira || _modelosTexto.Count == 0)
        {
            await Trava.WaitAsync(ct);
            try
            {
                if (DateTimeOffset.UtcNow >= _expira || _modelosTexto.Count == 0)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, "openai/v1/models");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    using var resp = await http.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        var bruto = await resp.Content.ReadAsStringAsync(ct);
                        var ids = JsonNode.Parse(bruto)?["data"]?.AsArray()
                            .Where(m => m?["active"]?.GetValue<bool>() != false)
                            .Select(m => m?["id"]?.GetValue<string>() ?? "")
                            .Where(id => !string.IsNullOrWhiteSpace(id)
                                && !id.Contains("whisper", StringComparison.OrdinalIgnoreCase)
                                && !id.Contains("guard", StringComparison.OrdinalIgnoreCase)
                                && !id.Contains("safeguard", StringComparison.OrdinalIgnoreCase)
                                && !id.Contains("orpheus", StringComparison.OrdinalIgnoreCase)
                                && !id.Contains("tts", StringComparison.OrdinalIgnoreCase)
                                && !id.Contains("allam", StringComparison.OrdinalIgnoreCase))
                            .ToList() ?? [];

                        // Ordena priorizando modelos fortes/rápidos para JSON
                        int Peso(string id) => id switch
                        {
                            _ when id.Contains("gpt-oss-120b", StringComparison.OrdinalIgnoreCase) => 100,
                            _ when id.Contains("llama-3.3-70b", StringComparison.OrdinalIgnoreCase) => 95,
                            _ when id.Contains("qwen", StringComparison.OrdinalIgnoreCase) => 90,
                            _ when id.Contains("gpt-oss-20b", StringComparison.OrdinalIgnoreCase) => 85,
                            _ when id.Contains("70b", StringComparison.OrdinalIgnoreCase) => 80,
                            _ => 50
                        };

                        var ordenados = ids.OrderByDescending(Peso).ToList();
                        if (ordenados.Count > 0)
                        {
                            _modelosTexto = ordenados;
                            _expira = DateTimeOffset.UtcNow + TimeSpan.FromHours(1);
                        }
                    }
                }
            }
            catch (Exception ex) { log.LogWarning(ex, "Falha listando modelos do Groq"); }
            finally { Trava.Release(); }
        }

        return _modelosTexto.Count > 0
            ? _modelosTexto
            : ["openai/gpt-oss-120b", "qwen/qwen3.8-27b", "openai/gpt-oss-20b", "llama-3.3-70b-versatile"];
    }

    public async Task<T?> EstruturarAsync<T>(string sistema, string usuario, string schema, CancellationToken ct) where T : class
    {
        var apiKey = opcoes.Value.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        var modelos = await ObterModelosTextoAsync(apiKey, ct);

        foreach (var modelo in modelos.Take(3))
        {
            try
            {
                var corpo = new JsonObject
                {
                    ["model"] = modelo,
                    ["messages"] = new JsonArray
                    {
                        new JsonObject { ["role"] = "system", ["content"] = sistema + "\nRESPONDA APENAS EM JSON VÁLIDO (camelCase) NESTE SCHEMA:\n" + schema },
                        new JsonObject { ["role"] = "user", ["content"] = usuario },
                    },
                    ["response_format"] = new JsonObject { ["type"] = "json_object" },
                    ["temperature"] = 0.1,
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, "openai/v1/chat/completions")
                {
                    Content = new StringContent(corpo.ToJsonString(), Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using var resp = await http.SendAsync(req, ct);
                var bruto = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    log.LogWarning("Groq {Modelo} falhou ({Status}): {Corpo}", modelo, (int)resp.StatusCode, bruto.Length > 250 ? bruto[..250] : bruto);
                    continue;
                }
                var content = JsonNode.Parse(bruto)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(content)) continue;
                return JsonSerializer.Deserialize<T>(content, JsonOpts);
            }
            catch (Exception ex) { log.LogWarning(ex, "Erro Groq {Modelo}", modelo); }
        }
        return null;
    }

    public async Task<string?> TranscreverAsync(byte[] audio, string mimeType, CancellationToken ct)
    {
        var apiKey = opcoes.Value.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        try
        {
            using var form = new MultipartFormDataContent();
            var audioContent = new ByteArrayContent(audio);
            audioContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            var extensao = mimeType switch
            {
                "audio/ogg" => "audio.ogg",
                "audio/mpeg" => "audio.mp3",
                "audio/wav" => "audio.wav",
                "audio/mp4" or "audio/x-m4a" => "audio.m4a",
                _ => "audio.ogg"
            };
            form.Add(audioContent, "file", extensao);
            form.Add(new StringContent(opcoes.Value.ModeloAudio), "model");
            form.Add(new StringContent("pt"), "language");
            form.Add(new StringContent("json"), "response_format");

            using var req = new HttpRequestMessage(HttpMethod.Post, "openai/v1/audio/transcriptions") { Content = form };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                log.LogWarning("Groq Whisper falhou ({Status}): {Corpo}", (int)resp.StatusCode, err);
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            return JsonNode.Parse(json)?["text"]?.GetValue<string>();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Erro chamando Groq Whisper");
            return null;
        }
    }

    public async Task<PedidoInterpretado?> InterpretarPedidoAsync(string texto, IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct)
    {
        var sb = new StringBuilder("CATÁLOGO DE INSUMOS (id | categoria | nome | unidade):\n");
        foreach (var i in catalogo)
            sb.Append(i.Id).Append(" | ").Append(i.Categoria).Append(" | ").Append(i.Nome).Append(" | ").Append(i.Unidade).Append(i.Padrao ? " | PADRÃO\n" : "\n");

        var diretrizesTexto = !string.IsNullOrWhiteSpace(diretrizesOficina)
            ? $"\n\nDIRETRIZES & PADRÕES CONSTRUTIVOS DESTA OFICINA (SIGA RIGOROSAMENTE):\n{diretrizesOficina}\n"
            : "";

        var promptUsuario = $"{sb}\n\nPEDIDO DO MARCENEIRO:\n\"\"\"\n{texto}\n\"\"\"";
        return await EstruturarAsync<PedidoInterpretado>(Prompts.Pedido + diretrizesTexto, promptUsuario, Schemas.Pedido, ct);
    }
}
