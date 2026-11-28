using System.Net.Http.Headers;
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
}

/// <summary>
/// Executa com velocidade extrema (< 1 segundo) no Groq:
/// 1. Whisper Large v3 para áudio
/// 2. Llama 3.3 70B para estruturação de pedidos em texto JSON
/// </summary>
public sealed class GroqTranscritor(HttpClient http, IOptions<GroqOptions> opcoes, ILogger<GroqTranscritor> log) : ITranscritorAudio
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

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

            using var req = new HttpRequestMessage(HttpMethod.Post, "openai/v1/audio/transcriptions")
            {
                Content = form
            };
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
        var apiKey = opcoes.Value.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        try
        {
            var sb = new System.Text.StringBuilder("CATÁLOGO DE INSUMOS (id | categoria | nome | unidade):\n");
            foreach (var i in catalogo)
                sb.Append(i.Id).Append(" | ").Append(i.Categoria).Append(" | ").Append(i.Nome).Append(" | ").Append(i.Unidade).Append(i.Padrao ? " | PADRÃO\n" : "\n");

            var diretrizesTexto = !string.IsNullOrWhiteSpace(diretrizesOficina)
                ? $"\n\nDIRETRIZES & PADRÕES CONSTRUTIVOS DESTA OFICINA (SIGA RIGOROSAMENTE):\n{diretrizesOficina}\n"
                : "";

            var promptSistema = Prompts.Pedido + diretrizesTexto + "\nRESPONDA OBRIGATORIAMENTE APENAS EM JSON VÁLIDO SEGUINDO ESTE SCHEMA EXATO:\n" + Schemas.Pedido;
            var promptUsuario = $"{sb}\n\nPEDIDO DO MARCENEIRO:\n\"\"\"\n{texto}\n\"\"\"";

            var corpo = new JsonObject
            {
                ["model"] = opcoes.Value.ModeloTexto,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = promptSistema },
                    new JsonObject { ["role"] = "user", ["content"] = promptUsuario }
                },
                ["response_format"] = new JsonObject { ["type"] = "json_object" },
                ["temperature"] = 0.1
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, "openai/v1/chat/completions")
            {
                Content = System.Net.Http.Json.JsonContent.Create(corpo)
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                log.LogWarning("Groq Llama falhou ({Status}): {Corpo}", (int)resp.StatusCode, err);
                return null;
            }

            var jsonResp = await resp.Content.ReadAsStringAsync(ct);
            var content = JsonNode.Parse(jsonResp)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(content)) return null;

            return JsonSerializer.Deserialize<PedidoInterpretado>(content, JsonOpts);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Erro chamando Groq Llama");
            return null;
        }
    }
}
