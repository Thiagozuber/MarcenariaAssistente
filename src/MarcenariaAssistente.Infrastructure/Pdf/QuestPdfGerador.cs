using System.Globalization;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MarcenariaAssistente.Infrastructure.Pdf;

/// <summary>PDF do CLIENTE: descrição, especificações, prazo, pagamento e total. Nunca custos ou margem.</summary>
public sealed class QuestPdfGerador : IGeradorPdf
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private const string Cor = "#5D4037"; // marrom madeira

    static QuestPdfGerador() => QuestPDF.Settings.License = LicenseType.Community;

    public byte[] GerarOrcamentoCliente(DocumentoCliente d) => Document.Create(doc => doc.Page(page =>
    {
        page.Size(PageSizes.A4);
        page.Margin(36);
        page.DefaultTextStyle(t => t.FontSize(10.5f).FontColor(Colors.Grey.Darken4));

        page.Header().PaddingBottom(12).BorderBottom(2).BorderColor(Cor).Row(row =>
        {
            if (d.Logo is { Length: > 0 })
                row.ConstantItem(80).Height(60).Image(d.Logo).FitArea();
            row.RelativeItem().PaddingLeft(d.Logo is { Length: > 0 } ? 12 : 0).Column(c =>
            {
                c.Item().Text(d.NomeOficina).FontSize(18).Bold().FontColor(Cor);
                if (!string.IsNullOrWhiteSpace(d.Contato)) c.Item().Text(d.Contato).FontColor(Colors.Grey.Darken1);
            });
            row.ConstantItem(150).AlignRight().Column(c =>
            {
                c.Item().AlignRight().Text($"ORÇAMENTO Nº {d.Numero}").Bold().FontSize(12);
                c.Item().AlignRight().Text(d.Data.ToString("dd/MM/yyyy", PtBr));
            });
        });

        page.Content().PaddingVertical(16).Column(col =>
        {
            col.Spacing(14);
            col.Item().Text(t => { t.Span("Cliente: ").Bold(); t.Span(d.Cliente); });
            col.Item().Text(d.Ambiente).FontSize(14).Bold().FontColor(Cor);

            Secao(col, "Descrição dos móveis", d.Itens);
            if (d.Especificacoes.Count > 0) Secao(col, "Especificações técnicas", d.Especificacoes);

            col.Item().Background(Colors.Grey.Lighten4).Padding(12).Column(c =>
            {
                c.Spacing(4);
                c.Item().Text(t => { t.Span("Prazo de entrega: ").Bold(); t.Span($"{d.PrazoEntregaDias} dias após a confirmação"); });
                c.Item().Text(t => { t.Span("Condições de pagamento: ").Bold(); t.Span(d.CondicoesPagamento); });
                c.Item().Text(t => { t.Span("Validade da proposta: ").Bold(); t.Span($"{d.ValidadeDias} dias"); });
            });

            col.Item().AlignRight().Background(Cor).PaddingVertical(10).PaddingHorizontal(16)
                .Text($"VALOR TOTAL: {d.ValorTotal.ToString("C2", PtBr)}").FontSize(16).Bold().FontColor(Colors.White);
        });

        page.Footer().AlignCenter().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Medium));
            t.Span("Móveis sob medida. Medidas finais confirmadas na visita técnica. Página ");
            t.CurrentPageNumber();
        });
    })).GeneratePdf();

    private static void Secao(ColumnDescriptor col, string titulo, IReadOnlyList<string> linhas) => col.Item().Column(c =>
    {
        c.Spacing(3);
        c.Item().Text(titulo).Bold().FontSize(11.5f);
        foreach (var l in linhas) c.Item().PaddingLeft(8).Text($"•  {l}");
    });
}
