using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MarcenariaAssistente.Infrastructure.Ia;

/// <summary>
/// Descobre em tempo real quais modelos Flash a chave do Gemini realmente pode usar
/// (GET /v1beta/models), em vez de depender de nomes fixos que mudam/são descontinuados.
/// Resultado em cache (1h) na memória do processo.
/// </summary>
public static class GeminiModelos
{
    private static readonly TimeSpan Validade = TimeSpan.FromHours(1);
    private static readonly SemaphoreSlim Trava = new(1, 1);
    private static IReadOnlyList<string> _cache = [];
    private static DateTimeOffset _expira = DateTimeOffset.MinValue;
    private static readonly HashSet<string> Quarentena = new(StringComparer.OrdinalIgnoreCase);
    private static DateTimeOffset _quarentenaAte = DateTimeOffset.MinValue;

    public static string? UltimoModeloOk { get; private set; }
    public static DateTimeOffset? UltimaDescoberta { get; private set; }

    /// <summary>Marca modelo como ruim por alguns minutos (404/429/5xx) para não insistir nele.</summary>
    public static void Penalizar(string modelo, TimeSpan duracao)
    {
        lock (Quarentena)
        {
            Quarentena.Add(modelo);
            if (DateTimeOffset.UtcNow + duracao > _quarentenaAte) _quarentenaAte = DateTimeOffset.UtcNow + duracao;
            if (string.Equals(UltimoModeloOk, modelo, StringComparison.OrdinalIgnoreCase)) UltimoModeloOk = null;
        }
    }

    public static void MarcarOk(string modelo) => UltimoModeloOk = modelo;

    public static void Invalidar() => _expira = DateTimeOffset.MinValue;

    public static async Task<IReadOnlyList<string>> ObterAsync(HttpClient http, string apiKey, string? preferido, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow >= _expira || _cache.Count == 0)
        {
            await Trava.WaitAsync(ct);
            try
            {
                if (DateTimeOffset.UtcNow >= _expira || _cache.Count == 0)
                {
                    var lista = await ListarAsync(http, apiKey, ct);
                    if (lista.Count > 0)
                    {
                        _cache = lista;
                        _expira = DateTimeOffset.UtcNow + Validade;
                        UltimaDescoberta = DateTimeOffset.UtcNow;
                    }
                }
            }
            finally { Trava.Release(); }
        }

        var resultado = new List<string>();
        // Se já descobrimos um modelo que respondeu 200 OK nesta sessão, ele vai na frente!
        if (!string.IsNullOrWhiteSpace(UltimoModeloOk))
            resultado.Add(UltimoModeloOk);

        // Só respeita 'preferido' se estiver no catálogo e NÃO for a geração 2.x descontinuada
        if (!string.IsNullOrWhiteSpace(preferido)
            && !preferido.StartsWith("gemini-2.", StringComparison.OrdinalIgnoreCase)
            && !preferido.StartsWith("gemini-1.", StringComparison.OrdinalIgnoreCase)
            && _cache.Contains(preferido, StringComparer.OrdinalIgnoreCase)
            && !resultado.Contains(preferido, StringComparer.OrdinalIgnoreCase))
        {
            resultado.Add(preferido);
        }

        resultado.AddRange(_cache.Where(m => !resultado.Contains(m, StringComparer.OrdinalIgnoreCase)));

        if (resultado.Count == 0)
            resultado.AddRange(["gemini-3.5-flash-lite", "gemini-3.5-flash", "gemini-3.1-flash-lite", "gemini-flash-lite-latest"]);

        lock (Quarentena)
        {
            if (DateTimeOffset.UtcNow > _quarentenaAte) Quarentena.Clear();
            var bons = resultado.Where(m => !Quarentena.Contains(m)).ToList();
            var ruins = resultado.Where(m => Quarentena.Contains(m));
            return [.. bons, .. ruins];
        }
    }

    public static async Task<IReadOnlyList<string>> ListarAsync(HttpClient http, string apiKey, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        using var req = new HttpRequestMessage(HttpMethod.Get, "v1beta/models?pageSize=200");
        req.Headers.Add("x-goog-api-key", apiKey);
        using var resp = await http.SendAsync(req, cts.Token);
        var corpo = await resp.Content.ReadAsStringAsync(cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini /models respondeu {(int)resp.StatusCode}: {(corpo.Length > 300 ? corpo[..300] : corpo)}");

        var candidatos = new List<(string Nome, bool Geracao3OuMais, bool Estavel, bool Lite, decimal Versao)>();
        foreach (var m in JsonNode.Parse(corpo)?["models"]?.AsArray() ?? [])
        {
            var nome = (m?["name"]?.GetValue<string>() ?? "").Replace("models/", "");
            var metodos = m?["supportedGenerationMethods"]?.AsArray().Select(x => x?.GetValue<string>()).ToList() ?? [];
            if (!nome.Contains("flash", StringComparison.OrdinalIgnoreCase) || !metodos.Contains("generateContent")) continue;
            if (Regex.IsMatch(nome, "tts|image|live|audio|embedding|robotics|computer-use|native|thinking-exp", RegexOptions.IgnoreCase)) continue;

            var estavel = !Regex.IsMatch(nome, "preview|exp|-\\d{2}-\\d{4}|-0\\d{2}$", RegexOptions.IgnoreCase);
            var lite = nome.Contains("lite", StringComparison.OrdinalIgnoreCase);
            var mv = Regex.Match(nome, @"gemini-(\d+(?:\.\d+)?)");
            var versao = mv.Success ? decimal.Parse(mv.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0m;
            var geracao3OuMais = versao >= 3.0m;
            candidatos.Add((nome, geracao3OuMais, estavel, lite, versao));
        }

        // Prioriza 3.5-flash-lite / 3.5-flash / 3.6-flash / 3.1-flash-lite (estáveis e rápidos, ~0.6s a 1.5s)
        int Prioridade(string n) => n.ToLowerInvariant() switch
        {
            "gemini-3.5-flash-lite" => 100,
            "gemini-3.5-flash" => 95,
            "gemini-3.1-flash-lite" => 90,
            "gemini-flash-lite-latest" => 85,
            "gemini-3.6-flash" => 80,
            _ when n.StartsWith("gemini-3.") => 60,
            _ when n.EndsWith("-latest") => 50,
            _ => 10
        };

        return candidatos
            .OrderByDescending(c => Prioridade(c.Nome))
            .ThenByDescending(c => c.Estavel)
            .ThenByDescending(c => c.Versao)
            .Select(c => c.Nome)
            .ToList();
    }
}
