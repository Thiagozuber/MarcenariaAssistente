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
            if (Cache.Count > 20) Cache.Clear();
            return Cache[url] = bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(ex, "Falha ao baixar logo");
            return null;
        }
    }
}
