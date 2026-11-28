using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using MarcenariaAssistente.Infrastructure.Configuracao;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarcenariaAssistente.Infrastructure.Ia;

public interface ITranscritorAudio
{
    Task<string?> TranscreverAsync(byte[] audio, string mimeType, CancellationToken ct);
}

/// <summary>
/// Transcrição ultra-rápida de áudio via Groq (Whisper Large v3) com resposta em < 1s no tier gratuito.
/// </summary>
public sealed class GroqTranscritor(HttpClient http, IOptions<GroqOptions> opcoes, ILogger<GroqTranscritor> log) : ITranscritorAudio
{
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
            form.Add(new StringContent(opcoes.Value.Modelo), "model");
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
}
