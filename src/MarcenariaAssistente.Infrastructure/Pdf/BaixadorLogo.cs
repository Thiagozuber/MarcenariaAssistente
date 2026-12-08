using System.Collections.Concurrent;
using MarcenariaAssistente.Application.Abstracoes;
using Microsoft.Extensions.Logging;

namespace MarcenariaAssistente.Infrastructure.Pdf;

/// <summary>Baixa a logo (https, até 1 MB) e mantém em cache na memória.</summary>
public sealed class BaixadorLogo(HttpClient http, ILogger<BaixadorLogo> log) : IBaixadorLogo
{
    private const int TamanhoMaximo = 1024 * 1024;
    private static readonly ConcurrentDictionary<string, byte[]> Cache = new();

    public async Task<byte[]?> BaixarAsync(string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (Cache.TryGetValue(url, out var cached)) return cached;
        try
        {
            using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > TamanhoMaximo) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > TamanhoMaximo) return null;
            if (!EhImagemSuportada(bytes))
            {
                log.LogWarning("Logo ignorada por formato inválido (aceito: PNG, JPEG ou WebP): {Url}", url);
                return null;
            }
            if (Cache.Count > 20) Cache.Clear();
            return Cache[url] = bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(ex, "Falha ao baixar logo");
            return null;
        }
    }

    private static bool EhImagemSuportada(byte[] b)
    {
        if (b.Length < 12) return false;
        // PNG: 89 50 4E 47
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true;
        // JPEG: FF D8 FF
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return true;
        // WebP: RIFF....WEBP
        if (b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' &&
            b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return true;
        return false;
    }
}
