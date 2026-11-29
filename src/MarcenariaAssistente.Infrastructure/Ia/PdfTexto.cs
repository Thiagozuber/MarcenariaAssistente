using System.Text;
using UglyToad.PdfPig;

namespace MarcenariaAssistente.Infrastructure.Ia;

/// <summary>Extrai texto de PDFs digitais (reforço/fallback quando a visão da IA falha ou para classificar o arquivo).</summary>
public static class PdfTexto
{
    public static bool EhPdf(byte[] dados, string? mime) =>
        (mime?.Contains("pdf", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (dados.Length > 4 && dados[0] == 0x25 && dados[1] == 0x50 && dados[2] == 0x44 && dados[3] == 0x46);

    public static string Extrair(byte[] dados, int maxPaginas = 12, int maxChars = 18000)
    {
        try
        {
            using var doc = PdfDocument.Open(dados);
            var sb = new StringBuilder();
            foreach (var pagina in doc.GetPages().Take(maxPaginas))
            {
                sb.AppendLine(pagina.Text);
                foreach (var linha in pagina.GetWords().GroupBy(w => Math.Round(w.BoundingBox.Bottom / 3)).OrderByDescending(g => g.Key))
                    sb.AppendLine(string.Join(' ', linha.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)));
                if (sb.Length > maxChars) break;
            }
            var t = sb.ToString();
            return t.Length > maxChars ? t[..maxChars] : t;
        }
        catch { return ""; }
    }
}
