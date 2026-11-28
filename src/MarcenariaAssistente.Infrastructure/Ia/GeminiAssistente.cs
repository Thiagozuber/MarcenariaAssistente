using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MarcenariaAssistente.Infrastructure.Configuracao;

namespace MarcenariaAssistente.Infrastructure.Ia;

/// <summary>
/// Gemini via REST (sem SDK). Um único modelo multimodal faz visão (nota fiscal), áudio (transcrição)
/// e interpretação, sempre com saída JSON forçada por schema. A IA NÃO calcula preço: só estrutura dados.
/// </summary>
public sealed class GeminiAssistente(
    HttpClient http,
    ITranscritorAudio transcritorAudio,
    IOptions<GeminiOptions> opcoes,
    ILogger<GeminiAssistente> log) : IAssistenteIa
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<NotaFiscalExtraida> ExtrairNotaFiscalAsync(byte[] arquivo, string mimeType, CancellationToken ct)
    {
        var partes = new JsonArray
        {
            new JsonObject { ["text"] = "Extraia os itens desta nota fiscal / cupom / orçamento de fornecedor de marcenaria." },
            Inline(arquivo, mimeType),
        };
        return await GerarAsync<NotaFiscalExtraida>(Prompts.NotaFiscal, partes, Schemas.NotaFiscal, ct);
    }

    public async Task<PedidoInterpretado> InterpretarPedidoAsync(string? texto, byte[]? audio, string? audioMimeType,
        IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct)
    {
        string? transcricaoGroq = null;
        if (audio is not null)
        {
            // 1. Tenta transcrição em tempo recorde com Groq Whisper Large v3
            transcricaoGroq = await transcritorAudio.TranscreverAsync(audio, audioMimeType ?? "audio/ogg", ct);
            if (!string.IsNullOrWhiteSpace(transcricaoGroq))
            {
                texto = transcricaoGroq;
                audio = null;
            }
        }

        // 2. Se temos texto limpo (seja digitado ou vindo do áudio transcrito), tenta estruturar via Groq Llama 3.3 70B
        // O Groq responde em ~400ms e evita os timeouts do Gemini!
        if (!string.IsNullOrWhiteSpace(texto) && audio is null)
        {
            var interpretadoGroq = await transcritorAudio.InterpretarPedidoAsync(texto, catalogo, diretrizesOficina, ct);
            if (interpretadoGroq is not null && interpretadoGroq.EhPedidoDeOrcamento && interpretadoGroq.Modulos.Count > 0)
            {
                if (transcricaoGroq is not null && string.IsNullOrWhiteSpace(interpretadoGroq.Transcricao))
                {
                    return interpretadoGroq with { Transcricao = transcricaoGroq };
                }
                return interpretadoGroq;
            }
        }

        // 3. Fallback: Se o Groq não estiver configurado ou falhar, delega para o Gemini 3.8 Flash
        var sb = new StringBuilder("CATÁLOGO DE INSUMOS (id | categoria | nome | espessura_mm | unidade):\n");
        foreach (var i in catalogo)
            sb.Append(i.Id).Append(" | ").Append(i.Categoria).Append(" | ").Append(i.Nome).Append(" | ")
              .Append(i.EspessuraMm?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-").Append(" | ").Append(i.Unidade)
              .Append(i.Padrao ? " | PADRÃO" : "").Append('\n');
        if (catalogo.Count == 0) sb.Append("(vazio)\n");

        if (!string.IsNullOrWhiteSpace(diretrizesOficina))
        {
            sb.Append("\nDIRETRIZES & PADRÕES CONSTRUTIVOS DA OFICINA:\n").Append(diretrizesOficina).Append('\n');
        }

        var partes = new JsonArray { new JsonObject { ["text"] = sb.ToString() } };
        if (audio is not null)
        {
            partes.Add(new JsonObject { ["text"] = "PEDIDO DO MARCENEIRO (áudio a seguir). Transcreva no campo transcricao:" });
            partes.Add(Inline(audio, audioMimeType ?? "audio/ogg"));
        }
        else
        {
            partes.Add(new JsonObject { ["text"] = $"PEDIDO DO MARCENEIRO (texto):\n\"\"\"\n{texto}\n\"\"\"" });
        }
        var resultado = await GerarAsync<PedidoInterpretado>(Prompts.Pedido, partes, Schemas.Pedido, ct);
        if (transcricaoGroq is not null && string.IsNullOrWhiteSpace(resultado.Transcricao))
        {
            return resultado with { Transcricao = transcricaoGroq };
        }
        return resultado;
    }

    public async Task<ProjetoArquiteturaExtraido> InterpretarProjetoArquiteturaAsync(
        byte[] arquivo, string mimeType, IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct)
    {
        var sb = new StringBuilder("Analise esta prancha / planta baixa / corte técnico de arquitetura ou engenharia.\n");
        if (!string.IsNullOrWhiteSpace(diretrizesOficina))
        {
            sb.Append("\nDIRETRIZES TÉCNICAS DA MARCENARIA:\n").Append(diretrizesOficina).Append('\n');
        }

        var partes = new JsonArray
        {
            new JsonObject { ["text"] = sb.ToString() },
            Inline(arquivo, mimeType)
        };

        return await GerarAsync<ProjetoArquiteturaExtraido>(Prompts.ProjetoArquitetura, partes, Schemas.ProjetoArquitetura, ct);
    }

    private static JsonObject Inline(byte[] dados, string mime) =>
        new() { ["inline_data"] = new JsonObject { ["mime_type"] = mime, ["data"] = Convert.ToBase64String(dados) } };

    private static readonly string[] ModelosCandidatos = ["gemini-2.0-flash", "gemini-1.5-flash", "gemini-2.5-flash"];

    private async Task<T> GerarAsync<T>(string sistema, JsonArray partes, string schema, CancellationToken ct)
    {
        var o = opcoes.Value;
        var modeloInicial = (!string.IsNullOrWhiteSpace(o.Modelo) && !o.Modelo.Contains("3.8")) 
            ? o.Modelo 
            : "gemini-2.0-flash";

        var modelosParaTentar = new List<string> { modeloInicial };
        foreach (var m in ModelosCandidatos)
            if (!modelosParaTentar.Contains(m, StringComparer.OrdinalIgnoreCase))
                modelosParaTentar.Add(m);

        Exception? ultimaExcecao = null;

        foreach (var modelo in modelosParaTentar)
        {
            try
            {
                var corpo = new JsonObject
                {
                    ["system_instruction"] = new JsonObject { ["parts"] = new JsonArray { new JsonObject { ["text"] = sistema } } },
                    ["contents"] = new JsonArray { new JsonObject { ["role"] = "user", ["parts"] = partes } },
                    ["generationConfig"] = new JsonObject
                    {
                        ["temperature"] = 0.1,
                        ["responseMimeType"] = "application/json",
                        ["responseSchema"] = JsonNode.Parse(schema),
                    },
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{Uri.EscapeDataString(modelo)}:generateContent")
                {
                    Content = JsonContent.Create(corpo),
                };
                req.Headers.Add("x-goog-api-key", o.ApiKey);

                using var resp = await http.SendAsync(req, ct);
                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    log.LogWarning("Modelo Gemini {Modelo} retornou 404. Tentando fallback...", modelo);
                    continue;
                }

                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    log.LogWarning("Modelo Gemini {Modelo} limite de requisição (429). Tentando fallback...", modelo);
                    continue;
                }

                var bruto = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    log.LogWarning("Gemini {Modelo} erro {Status}: {Corpo}", modelo, (int)resp.StatusCode, bruto.Length > 200 ? bruto[..200] : bruto);
                    continue;
                }

                var texto = JsonNode.Parse(bruto)?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(texto))
                {
                    log.LogWarning("Gemini {Modelo} sem conteúdo: {Corpo}", modelo, bruto.Length > 200 ? bruto[..200] : bruto);
                    continue;
                }

                return JsonSerializer.Deserialize<T>(texto, Json) ?? throw new FalhaExternaException("Resposta da IA inválida.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                ultimaExcecao = ex;
                log.LogWarning(ex, "Falha tentando modelo Gemini {Modelo}", modelo);
            }
        }

        throw ultimaExcecao ?? new FalhaExternaException("A IA de visão está temporariamente indisponível. Tente novamente em instantes.");
    }
}
