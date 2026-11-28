using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Infrastructure.Configuracao;
using Microsoft.Extensions.Options;

namespace MarcenariaAssistente.Infrastructure.Telegram;

/// <summary>
/// Cliente HTTP mínimo da Bot API. O token vai na URL (exigência do Telegram), por isso o logging
/// de HttpClient fica em Warning (ver appsettings) e as exceções nunca incluem a URI.
/// </summary>
public sealed class TelegramClient(HttpClient http, IOptions<TelegramOptions> opcoes)
{
    private const int LimiteTexto = 4000;
    private string Base => $"https://api.telegram.org/bot{opcoes.Value.BotToken}/";

    public async Task EnviarAsync(string chatId, RespostaSaida r, CancellationToken ct)
    {
        if (r.Documento is not null)
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent(chatId), "chat_id" },
                { new ByteArrayContent(r.Documento), "document", r.NomeDocumento ?? "orcamento.pdf" },
            };
            if (r.TextoHtml is not null) { form.Add(new StringContent(Cortar(r.TextoHtml)), "caption"); form.Add(new StringContent("HTML"), "parse_mode"); }
            await PostAsync("sendDocument", form, ct);
            return;
        }

        var corpo = new JsonObject
        {
            ["chat_id"] = chatId,
            ["text"] = Cortar(r.TextoHtml ?? ""),
            ["parse_mode"] = "HTML",
            ["link_preview_options"] = new JsonObject { ["is_disabled"] = true },
        };
        if (r.Botoes.Count > 0)
            corpo["reply_markup"] = new JsonObject
            {
                ["inline_keyboard"] = new JsonArray(r.Botoes.Select(b => (JsonNode)new JsonArray(new JsonObject { ["text"] = b.Texto, ["callback_data"] = b.Acao })).ToArray()),
            };
        await PostAsync("sendMessage", JsonContent.Create(corpo), ct);
    }

    public Task DigitandoAsync(string chatId, CancellationToken ct) =>
        PostAsync("sendChatAction", JsonContent.Create(new { chat_id = chatId, action = "typing" }), ct);

    public Task ResponderCallbackAsync(string callbackId, CancellationToken ct) =>
        PostAsync("answerCallbackQuery", JsonContent.Create(new { callback_query_id = callbackId }), ct);

    public Task RemoverBotoesAsync(string chatId, long messageId, CancellationToken ct) =>
        PostAsync("editMessageReplyMarkup", JsonContent.Create(new { chat_id = chatId, message_id = messageId }), ct);

    public async Task<(byte[] Dados, string? FilePath)> BaixarArquivoAsync(string fileId, CancellationToken ct)
    {
        var info = await PostAsync<TgFilePath>("getFile", JsonContent.Create(new { file_id = fileId }), ct);
        if (info?.FilePath is null) throw new FalhaExternaException("Não consegui baixar o arquivo do Telegram.");
        using var resp = await http.GetAsync($"https://api.telegram.org/file/bot{opcoes.Value.BotToken}/{info.FilePath}", ct);
        if (!resp.IsSuccessStatusCode) throw new FalhaExternaException("Não consegui baixar o arquivo do Telegram.");
        return (await resp.Content.ReadAsByteArrayAsync(ct), info.FilePath);
    }

    public Task ConfigurarWebhookAsync(string url, string segredo, CancellationToken ct) =>
        PostAsync("setWebhook", JsonContent.Create(new
        {
            url,
            secret_token = segredo,
            allowed_updates = new[] { "message", "callback_query" },
            max_connections = 10,
        }), ct);

    public Task RemoverWebhookAsync(CancellationToken ct) =>
        PostAsync("deleteWebhook", JsonContent.Create(new { drop_pending_updates = false }), ct);

    public async Task<IReadOnlyList<TgUpdate>> ObterUpdatesAsync(long offset, CancellationToken ct) =>
        await PostAsync<List<TgUpdate>>("getUpdates", JsonContent.Create(new
        {
            offset,
            timeout = 25,
            allowed_updates = new[] { "message", "callback_query" },
        }), ct) ?? [];

    public Task DefinirComandosAsync(CancellationToken ct) =>
        PostAsync("setMyCommands", JsonContent.Create(new
        {
            commands = new[]
            {
                new { command = "ajuda", description = "Como usar" },
                new { command = "insumos", description = "Preços cadastrados" },
                new { command = "preco", description = "Ajustar preço: /preco dobradiça 9,90" },
                new { command = "config", description = "Parâmetros (margem, diária...)" },
                new { command = "orcamentos", description = "Últimos orçamentos" },
            },
        }), ct);

    private async Task PostAsync(string metodo, HttpContent conteudo, CancellationToken ct) =>
        await PostAsync<JsonElement>(metodo, conteudo, ct);

    private async Task<T?> PostAsync<T>(string metodo, HttpContent conteudo, CancellationToken ct)
    {
        using var resp = await http.PostAsync(Base + metodo, conteudo, ct);
        var r = await resp.Content.ReadFromJsonAsync<TgResposta<T>>(cancellationToken: ct);
        if (r is null || !r.Ok) throw new HttpRequestException($"Telegram {metodo} falhou ({(int)resp.StatusCode}): {r?.Description}");
        return r.Result;
    }

    private static string Cortar(string s) => s.Length <= LimiteTexto ? s : s[..LimiteTexto] + "\n…";
}
