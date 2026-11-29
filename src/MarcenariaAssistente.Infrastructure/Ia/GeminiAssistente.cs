using System.Net;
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
/// Gemini via REST (sem SDK). Os modelos são descobertos dinamicamente (GET /v1beta/models) e testados em ordem
/// de preferência com fallback automático em 404/429/5xx. Groq é a primeira linha para texto/áudio.
/// A IA NÃO calcula preço: só estrutura dados.
/// </summary>
public sealed class GeminiAssistente(
    HttpClient http,
    ITranscritorAudio transcritorAudio,
    IOptions<GeminiOptions> opcoes,
    ILogger<GeminiAssistente> log) : IAssistenteIa
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public async Task<NotaFiscalExtraida> ExtrairNotaFiscalAsync(byte[] arquivo, string mimeType, CancellationToken ct)
    {
        var partes = new JsonArray
        {
            new JsonObject { ["text"] = "Extraia os itens desta nota fiscal / cupom / orçamento de fornecedor de marcenaria." },
            Inline(arquivo, mimeType),
        };
        try
        {
            return await GerarAsync<NotaFiscalExtraida>(Prompts.NotaFiscal, partes, Schemas.NotaFiscal, ct);
        }
        catch (FalhaExternaException) when (PdfTexto.EhPdf(arquivo, mimeType) && transcritorAudio.Configurado)
        {
            var texto = PdfTexto.Extrair(arquivo);
            log.LogWarning("Gemini falhou na nota fiscal; usando texto do PDF ({Chars} chars) + Groq", texto.Length);
            if (string.IsNullOrWhiteSpace(texto)) throw;
            var r = await transcritorAudio.EstruturarAsync<NotaFiscalExtraida>(Prompts.NotaFiscal, "TEXTO EXTRAÍDO DO PDF:\n" + texto, Schemas.NotaFiscal, ct);
            return r ?? throw new FalhaExternaException("Não consegui ler a nota fiscal (Gemini indisponível e o texto do PDF não pôde ser estruturado).");
        }
    }

    public async Task<PedidoInterpretado> InterpretarPedidoAsync(string? texto, byte[]? audio, string? audioMimeType,
        IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct)
    {
        string? transcricaoGroq = null;
        if (audio is not null)
        {
            transcricaoGroq = await transcritorAudio.TranscreverAsync(audio, audioMimeType ?? "audio/ogg", ct);
            if (!string.IsNullOrWhiteSpace(transcricaoGroq)) { texto = transcricaoGroq; audio = null; }
        }

        // Groq é a primeira linha: ~400-800ms, também para conversa ("e aí", dúvidas).
        if (!string.IsNullOrWhiteSpace(texto) && audio is null)
        {
            var g = await transcritorAudio.InterpretarPedidoAsync(texto, catalogo, diretrizesOficina, ct);
            if (g is not null && ((g.EhPedidoDeOrcamento && g.Modulos.Count > 0) || !string.IsNullOrWhiteSpace(g.MensagemAoUsuario)))
                return transcricaoGroq is not null && string.IsNullOrWhiteSpace(g.Transcricao) ? g with { Transcricao = transcricaoGroq } : g;
        }

        var sb = new StringBuilder("CATÁLOGO DE INSUMOS (id | categoria | nome | espessura_mm | unidade):\n");
        foreach (var i in catalogo)
            sb.Append(i.Id).Append(" | ").Append(i.Categoria).Append(" | ").Append(i.Nome).Append(" | ")
              .Append(i.EspessuraMm?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-").Append(" | ").Append(i.Unidade)
              .Append(i.Padrao ? " | PADRÃO" : "").Append('\n');
        if (catalogo.Count == 0) sb.Append("(vazio)\n");
        if (!string.IsNullOrWhiteSpace(diretrizesOficina))
            sb.Append("\nDIRETRIZES & PADRÕES CONSTRUTIVOS DA OFICINA:\n").Append(diretrizesOficina).Append('\n');

        var partes = new JsonArray { new JsonObject { ["text"] = sb.ToString() } };
        if (audio is not null)
        {
            partes.Add(new JsonObject { ["text"] = "PEDIDO DO MARCENEIRO (áudio a seguir). Transcreva no campo transcricao:" });
            partes.Add(Inline(audio, audioMimeType ?? "audio/ogg"));
        }
        else partes.Add(new JsonObject { ["text"] = $"PEDIDO DO MARCENEIRO (texto):\n\"\"\"\n{texto}\n\"\"\"" });

        var resultado = await GerarAsync<PedidoInterpretado>(Prompts.Pedido, partes, Schemas.Pedido, ct);
        return transcricaoGroq is not null && string.IsNullOrWhiteSpace(resultado.Transcricao) ? resultado with { Transcricao = transcricaoGroq } : resultado;
    }

    public async Task<ProjetoArquiteturaExtraido> InterpretarProjetoArquiteturaAsync(
        byte[] arquivo, string mimeType, IReadOnlyList<Insumo> catalogo, string? diretrizesOficina, CancellationToken ct)
    {
        var sb = new StringBuilder("Analise esta prancha / planta baixa / corte técnico de arquitetura ou engenharia.\n");
        if (!string.IsNullOrWhiteSpace(diretrizesOficina))
            sb.Append("\nDIRETRIZES TÉCNICAS DA MARCENARIA:\n").Append(diretrizesOficina).Append('\n');

        var partes = new JsonArray { new JsonObject { ["text"] = sb.ToString() }, Inline(arquivo, mimeType) };
        try
        {
            return await GerarAsync<ProjetoArquiteturaExtraido>(Prompts.ProjetoArquitetura, partes, Schemas.ProjetoArquitetura, ct);
        }
        catch (FalhaExternaException) when (PdfTexto.EhPdf(arquivo, mimeType) && transcritorAudio.Configurado)
        {
            var texto = PdfTexto.Extrair(arquivo);
            log.LogWarning("Gemini falhou no projeto; usando texto do PDF ({Chars} chars) + Groq", texto.Length);
            if (string.IsNullOrWhiteSpace(texto)) throw;
            var r = await transcritorAudio.EstruturarAsync<ProjetoArquiteturaExtraido>(Prompts.ProjetoArquitetura, sb + "\nTEXTO EXTRAÍDO DO PDF:\n" + texto, Schemas.ProjetoArquitetura, ct);
            return r ?? throw new FalhaExternaException("Não consegui ler o projeto (Gemini indisponível e o texto do PDF não pôde ser estruturado).");
        }
    }

    public async Task<IaDiagnostico> DiagnosticarAsync(CancellationToken ct)
    {
        var o = opcoes.Value;
        GeminiModelos.Invalidar();
        try
        {
            var modelos = await GeminiModelos.ObterAsync(http, o.ApiKey, o.Modelo, ct);
            var corpoJson = new JsonObject
            {
                ["contents"] = new JsonArray { new JsonObject { ["role"] = "user", ["parts"] = new JsonArray { new JsonObject { ["text"] = "Responda apenas: ok" } } } }
            }.ToJsonString();

            string? ultimoErro = null;
            foreach (var m in modelos.Take(5))
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(10));
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{Uri.EscapeDataString(m)}:generateContent")
                    {
                        Content = new StringContent(corpoJson, Encoding.UTF8, "application/json")
                    };
                    req.Headers.Add("x-goog-api-key", o.ApiKey);
                    using var resp = await http.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        GeminiModelos.MarcarOk(m);
                        return new IaDiagnostico { GeminiOk = true, ModeloAtivo = m, ModelosFlash = [.. modelos], GroqConfigurado = transcritorAudio.Configurado, GroqOk = transcritorAudio.Configurado };
                    }
                    GeminiModelos.Penalizar(m, TimeSpan.FromHours(1));
                    ultimoErro = $"{m}: HTTP {(int)resp.StatusCode} {Resumo(await resp.Content.ReadAsStringAsync(ct))}";
                }
                catch (Exception ex)
                {
                    GeminiModelos.Penalizar(m, TimeSpan.FromMinutes(5));
                    ultimoErro = $"{m}: {ex.Message}";
                }
            }
            return new IaDiagnostico { GeminiOk = false, ModelosFlash = [.. modelos], ErroGemini = ultimoErro, GroqConfigurado = transcritorAudio.Configurado, GroqOk = transcritorAudio.Configurado };
        }
        catch (Exception ex)
        {
            return new IaDiagnostico { GeminiOk = false, ErroGemini = ex.Message, GroqConfigurado = transcritorAudio.Configurado, GroqOk = transcritorAudio.Configurado };
        }
    }

    private static JsonObject Inline(byte[] dados, string mime) =>
        new() { ["inline_data"] = new JsonObject { ["mime_type"] = mime, ["data"] = Convert.ToBase64String(dados) } };

    private static string Resumo(string corpo)
    {
        try { var m = JsonNode.Parse(corpo)?["error"]?["message"]?.GetValue<string>(); if (!string.IsNullOrWhiteSpace(m)) return m.Length > 220 ? m[..220] : m; } catch { }
        return corpo.Length > 220 ? corpo[..220] : corpo;
    }

    private async Task<T> GerarAsync<T>(string sistema, JsonArray partes, string schema, CancellationToken ct)
    {
        var o = opcoes.Value;
        if (string.IsNullOrWhiteSpace(o.ApiKey)) throw new FalhaExternaException("Chave do Gemini não configurada (Gemini:ApiKey).");

        IReadOnlyList<string> modelos;
        try { modelos = await GeminiModelos.ObterAsync(http, o.ApiKey, o.Modelo, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogError(ex, "Falha ao listar modelos do Gemini");
            throw new FalhaExternaException("Não consegui consultar os modelos do Gemini: " + ex.Message, ex);
        }

        var corpoJson = new JsonObject
        {
            ["system_instruction"] = new JsonObject { ["parts"] = new JsonArray { new JsonObject { ["text"] = sistema } } },
            ["contents"] = new JsonArray { new JsonObject { ["role"] = "user", ["parts"] = partes } },
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = 0.1,
                ["responseMimeType"] = "application/json",
                ["responseSchema"] = JsonNode.Parse(schema),
            },
        }.ToJsonString();

        string? ultimoErro = null;
        foreach (var modelo in modelos.Take(5))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(22));
                using var req = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{Uri.EscapeDataString(modelo)}:generateContent")
                {
                    Content = new StringContent(corpoJson, Encoding.UTF8, "application/json")
                };
                req.Headers.Add("x-goog-api-key", o.ApiKey);

                using var resp = await http.SendAsync(req, cts.Token);
                var bruto = await resp.Content.ReadAsStringAsync(cts.Token);

                if (!resp.IsSuccessStatusCode)
                {
                    ultimoErro = $"{modelo}: HTTP {(int)resp.StatusCode} {Resumo(bruto)}";
                    log.LogWarning("Gemini {Erro}", ultimoErro);
                    if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                        throw new FalhaExternaException("Chave do Gemini recusada: " + ultimoErro);
                    GeminiModelos.Penalizar(modelo, resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(2));
                    continue;
                }

                var texto = JsonNode.Parse(bruto)?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(texto))
                {
                    ultimoErro = $"{modelo}: resposta vazia";
                    log.LogWarning("Gemini {Modelo} sem conteúdo: {Corpo}", modelo, bruto.Length > 300 ? bruto[..300] : bruto);
                    continue;
                }

                GeminiModelos.MarcarOk(modelo);
                return JsonSerializer.Deserialize<T>(texto, Json) ?? throw new FalhaExternaException("Resposta da IA inválida.");
            }
            catch (FalhaExternaException) { throw; }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                GeminiModelos.Penalizar(modelo, TimeSpan.FromMinutes(2));
                ultimoErro = $"{modelo}: {ex.GetType().Name} {ex.Message}";
                log.LogWarning(ex, "Falha no modelo Gemini {Modelo}", modelo);
            }
        }

        throw new FalhaExternaException("IA indisponível agora. Último erro: " + (ultimoErro ?? "nenhum modelo disponível"));
    }
}
