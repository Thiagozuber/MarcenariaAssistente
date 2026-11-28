using System.Globalization;
using System.Text;

namespace MarcenariaAssistente.Application;

public static class Normalizador
{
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
}
