using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MarcenariaAssistente.Application;

public static partial class Normalizador
{
    private static readonly HashSet<string> StopwordsInsumo = new(StringComparer.OrdinalIgnoreCase)
    {
        "chapa", "de", "do", "da", "dos", "das", "com", "para", "por", "em",
        "un", "unidade", "par", "metro", "metros", "mm", "cm", "m", "x", "pct", "pacote", "rolo"
    };

    /// <summary>minúsculas, sem acentos e espaços colapsados - chave de upsert dos insumos.</summary>
    public static string Normalizar(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return "";
        var decomposto = texto.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposto.Length);
        var espaco = false;
        foreach (var c in decomposto)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(c)) { if (!espaco) sb.Append(' '); espaco = true; continue; }
            sb.Append(c); espaco = false;
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public static decimal? ExtrairEspessuraMm(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var norm = Normalizar(texto);
        var m = Regex.Match(norm, @"\b(\d+(?:[.,]\d+)?)\s*mm\b");
        if (!m.Success) return null;
        return decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;
    }

    public static HashSet<string> ExtrairTokensRelevantes(string? texto)
    {
        var norm = Normalizar(texto);
        if (string.IsNullOrEmpty(norm)) return [];

        // Remove dimensões padrão de chapa (ex.: 2,75x1,85 ou 2750x1850)
        norm = Regex.Replace(norm, @"\b\d+[.,]\d+\s*[x×]\s*\d+[.,]\d+\b", " ");
        norm = Regex.Replace(norm, @"\b\d{3,4}\s*[x×]\s*\d{3,4}\b", " ");

        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(norm, @"[a-z0-9]+"))
        {
            var t = match.Value;
            if (t.Length <= 1 || StopwordsInsumo.Contains(t)) continue;
            tokens.Add(t);
        }
        return tokens;
    }

    public static double CalcularSimilaridade(string? a, string? b)
    {
        var normA = Normalizar(a);
        var normB = Normalizar(b);
        if (string.IsNullOrEmpty(normA) || string.IsNullOrEmpty(normB)) return 0.0;
        if (normA == normB) return 1.0;

        var espA = ExtrairEspessuraMm(normA);
        var espB = ExtrairEspessuraMm(normB);
        if (espA.HasValue && espB.HasValue && espA.Value != espB.Value)
            return 0.0;

        var tokensA = ExtrairTokensRelevantes(normA);
        var tokensB = ExtrairTokensRelevantes(normB);
        if (tokensA.Count == 0 || tokensB.Count == 0) return 0.0;

        var intersecao = tokensA.Count(t => tokensB.Contains(t));
        if (intersecao == 0) return 0.0;

        var uniao = tokensA.Count + tokensB.Count - intersecao;
        var overlap = (double)intersecao / Math.Min(tokensA.Count, tokensB.Count);
        var jaccard = (double)intersecao / uniao;
        return 0.6 * overlap + 0.4 * jaccard;
    }

    public static bool EhSimilarInsumo(string nomeA, string categoriaA, string nomeB, string categoriaB)
    {
        if (!string.Equals(categoriaA, categoriaB, StringComparison.OrdinalIgnoreCase))
            return false;
        return CalcularSimilaridade(nomeA, nomeB) >= 0.65;
    }

    public static bool EhSimilarPadrao(string tituloA, string tituloB) =>
        CalcularSimilaridade(tituloA, tituloB) >= 0.70;
}
