using System.Threading.Channels;
using MarcenariaAssistente.Application;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Infrastructure.Configuracao;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarcenariaAssistente.Infrastructure.Telegram;

/// <summary>
/// Fila em memória: o webhook responde 200 na hora (Telegram não reenvia) e o processamento
/// pesado (IA, PDF) roda aqui. Limitada para não estourar os 512 MB do Render Free.
/// </summary>
public sealed class FilaTelegram
{
    private readonly Channel<TgUpdate> _canal = Channel.CreateBounded<TgUpdate>(new BoundedChannelOptions(100)
    {
        FullMode = BoundedChannelFullMode.DropWrite, SingleReader = false,
    });
    private readonly HashSet<long> _vistos = [];
    private readonly Queue<long> _ordem = new();
    private readonly Lock _lock = new();

    /// <summary>Enfileira ignorando duplicados (Telegram reentrega em caso de timeout).</summary>
    public bool Enfileirar(TgUpdate update)
    {
        lock (_lock)
        {
            if (!_vistos.Add(update.UpdateId)) return false;
            _ordem.Enqueue(update.UpdateId);
            if (_ordem.Count > 1000) _vistos.Remove(_ordem.Dequeue());
        }
        return _canal.Writer.TryWrite(update);
    }

    public IAsyncEnumerable<TgUpdate> LerTodos(CancellationToken ct) => _canal.Reader.ReadAllAsync(ct);
}

public sealed class TelegramWorker(
    FilaTelegram fila, TelegramClient tg, IServiceScopeFactory scopes, IOptions<TelegramOptions> opcoes, ILogger<TelegramWorker> log) : BackgroundService
{
    private const int Paralelismo = 2;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Parallel.ForEachAsync(fila.LerTodos(stoppingToken), new ParallelOptions { MaxDegreeOfParallelism = Paralelismo, CancellationToken = stoppingToken },
            async (u, ct) => await ProcessarAsync(u, ct));

    private async Task ProcessarAsync(TgUpdate u, CancellationToken ct)
    {
        var msg = Mapear(u);
        if (msg is null) return;
        try
        {
            if (u.CallbackQuery is { } cb)
            {
                await tg.ResponderCallbackAsync(cb.Id, ct);
                // Mantém os botões do orçamento visíveis para o marceneiro poder clicar em PDF, Ficha OS, Madeireira e Aprovar em sequência.
                // Só remove os botões em ações terminais (nota aplicada/descartada ou orçamento cancelado).
                var acaoFinal = cb.Data is not null && (cb.Data.StartsWith("nf:") || cb.Data.StartsWith("orc:x:") || cb.Data.StartsWith("orc:st:cancelado:"));
                if (acaoFinal && cb.Message is not null) await tg.RemoverBotoesAsync(msg.ChatId, cb.Message.MessageId, ct);
            }
            await tg.DigitandoAsync(msg.ChatId, ct);

            // Aviso imediato para o marceneiro saber que o bot acordou e já está trabalhando
            if (u.CallbackQuery is null && (msg.Texto is null || !msg.Texto.TrimStart().StartsWith('/')))
            {
                var avisoRapido = msg.Anexo switch
                {
                    TipoAnexo.Audio => "🎙️ Recebi seu áudio, estou transcrevendo e calculando...",
                    TipoAnexo.Pdf or TipoAnexo.Imagem => "📄 Recebi seu arquivo, estou analisando os dados...",
                    _ => "⏳ Recebi seu pedido, já estou calculando..."
                };
                try { await tg.EnviarAsync(msg.ChatId, RespostaSaida.Texto(avisoRapido), ct); } catch { }
            }

            using var scope = scopes.CreateScope();
            var conversa = scope.ServiceProvider.GetRequiredService<ConversaService>();
            foreach (var r in await conversa.ProcessarAsync(msg, ct)) await tg.EnviarAsync(msg.ChatId, r, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var amigavel = ex is FalhaExternaException or InvalidOperationException or ArgumentException
                ? ex.Message
                : "Tive um problema para processar isso. Já registrei o erro; tente novamente.";
            if (ex is FalhaExternaException) log.LogWarning(ex, "Falha externa no update {UpdateId}", u.UpdateId);
            else log.LogError(ex, "Erro processando update {UpdateId}", u.UpdateId);
            try { await tg.EnviarAsync(msg.ChatId, RespostaSaida.Texto("⚠️ " + Formatacao.H(amigavel)), ct); }
            catch (Exception e2) { log.LogWarning(e2, "Falha ao avisar usuário"); }
        }
    }

    internal MensagemEntrada? Mapear(TgUpdate u)
    {
        if (u.CallbackQuery is { Message: not null } cb)
            return new MensagemEntrada { Canal = "telegram", ChatId = cb.Message.Chat.Id.ToString(), RemetenteId = cb.From.Id.ToString(), Acao = cb.Data };

        if (u.Message is not { From: not null } m) return null;
        var baseMsg = new MensagemEntrada { Canal = "telegram", ChatId = m.Chat.Id.ToString(), RemetenteId = m.From.Id.ToString(), Texto = m.Text ?? m.Caption };

        if (m.Photo is { Count: > 0 })
        {
            var maior = m.Photo.MaxBy(p => p.Width)!;
            return baseMsg with { Anexo = TipoAnexo.Imagem, BaixarAnexo = Baixador(maior.FileId, maior.FileSize, "image/jpeg") };
        }
        if (m.Document is { } d)
        {
            var mime = d.MimeType ?? "";
            if (mime == "application/pdf") return baseMsg with { Anexo = TipoAnexo.Pdf, BaixarAnexo = Baixador(d.FileId, d.FileSize, mime) };
            if (mime is "image/jpeg" or "image/png" or "image/webp") return baseMsg with { Anexo = TipoAnexo.Imagem, BaixarAnexo = Baixador(d.FileId, d.FileSize, mime) };
            return baseMsg with { Texto = null }; // tipo não suportado -> resposta padrão
        }
        if ((m.Voice ?? m.Audio) is { } a)
        {
            var mime = a.MimeType is "audio/ogg" or "audio/mpeg" or "audio/mp4" or "audio/wav" or "audio/x-m4a" ? a.MimeType : "audio/ogg";
            return baseMsg with { Anexo = TipoAnexo.Audio, BaixarAnexo = Baixador(a.FileId, a.FileSize, mime) };
        }
        return baseMsg;
    }

    private Func<CancellationToken, Task<(byte[], string)>> Baixador(string fileId, long? tamanho, string mime) => async ct =>
    {
        var limite = opcoes.Value.TamanhoMaximoArquivoMb * 1024L * 1024L;
        if (tamanho > limite) throw new FalhaExternaException($"Arquivo muito grande (máx. {opcoes.Value.TamanhoMaximoArquivoMb} MB).");
        var (dados, _) = await tg.BaixarArquivoAsync(fileId, ct);
        if (dados.Length > limite) throw new FalhaExternaException($"Arquivo muito grande (máx. {opcoes.Value.TamanhoMaximoArquivoMb} MB).");
        return (dados, mime);
    };
}

/// <summary>
/// Produção (PublicUrl definido): registra o webhook no startup.
/// Dev local (sem PublicUrl): faz long polling, sem precisar expor a máquina.
/// </summary>
public sealed class TelegramInicializador(TelegramClient tg, FilaTelegram fila, IOptions<TelegramOptions> opcoes, ILogger<TelegramInicializador> log) : BackgroundService
{
    public const string RotaWebhook = "/telegram/webhook";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var o = opcoes.Value;
        try { await tg.DefinirComandosAsync(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { try { log.LogWarning(ex, "Não foi possível definir comandos"); } catch { } }
        if (ct.IsCancellationRequested) return;

        if (!string.IsNullOrWhiteSpace(o.PublicUrl))
        {
            var url = o.PublicUrl.TrimEnd('/') + RotaWebhook;
            await tg.ConfigurarWebhookAsync(url, o.WebhookSecret, ct);
            log.LogInformation("Webhook do Telegram configurado em {Url}", url);
            return;
        }

        log.LogInformation("Telegram em modo polling (Telegram:PublicUrl vazio)");
        await tg.RemoverWebhookAsync(ct);
        long offset = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var u in await tg.ObterUpdatesAsync(offset, ct))
                {
                    offset = u.UpdateId + 1;
                    fila.Enfileirar(u);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Erro no polling do Telegram");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}
