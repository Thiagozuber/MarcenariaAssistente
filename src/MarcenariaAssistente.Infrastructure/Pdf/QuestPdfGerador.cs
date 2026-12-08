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
    private const string CorPadrao = "#1976D2";
    private const string FontePadrao = "Lato";

    static QuestPdfGerador()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
    }

    private static string CorValida(string? cor) =>
        !string.IsNullOrWhiteSpace(cor) && cor.StartsWith('#') && (cor.Length == 7 || cor.Length == 4) ? cor : CorPadrao;

    public byte[] GerarOrcamentoCliente(DocumentoCliente d)
    {
        var cor = CorValida(d.CorPrimaria);
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(t => t.FontFamily(FontePadrao).FontSize(10.5f).FontColor(Colors.Grey.Darken4));

            page.Header().PaddingBottom(12).BorderBottom(2).BorderColor(cor).Row(row =>
            {
                if (d.Logo is { Length: > 0 })
                    row.ConstantItem(80).Height(60).Image(d.Logo).FitArea();
                row.RelativeItem().PaddingLeft(d.Logo is { Length: > 0 } ? 12 : 0).Column(c =>
                {
                    c.Item().Text(d.NomeOficina).FontSize(18).Bold().FontColor(cor);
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
                col.Item().Text(d.Ambiente).FontSize(14).Bold().FontColor(cor);

                Secao(col, "Descrição dos móveis", d.Itens);
                if (d.Especificacoes.Count > 0) Secao(col, "Especificações técnicas", d.Especificacoes);

                col.Item().Background(Colors.Grey.Lighten4).Padding(12).Column(c =>
                {
                    c.Spacing(4);
                    c.Item().Text(t => { t.Span("Prazo de entrega: ").Bold(); t.Span($"{d.PrazoEntregaDias} dias após a confirmação"); });
                    c.Item().Text(t => { t.Span("Condições de pagamento: ").Bold(); t.Span(d.CondicoesPagamento); });
                    c.Item().Text(t => { t.Span("Validade da proposta: ").Bold(); t.Span($"{d.ValidadeDias} dias"); });
                });

                col.Item().AlignRight().Background(cor).PaddingVertical(10).PaddingHorizontal(16)
                    .Text($"VALOR TOTAL: {d.ValorTotal.ToString("C2", PtBr)}").FontSize(16).Bold().FontColor(Colors.White);
            });

            page.Footer().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Medium));
                t.Span("Móveis sob medida. Medidas finais confirmadas na visita técnica. Página ");
                t.CurrentPageNumber();
            });
        })).GeneratePdf();
    }

    private static void Secao(ColumnDescriptor col, string titulo, IReadOnlyList<string> linhas) => col.Item().Column(c =>
    {
        c.Spacing(3);
        c.Item().Text(titulo).Bold().FontSize(11.5f);
        foreach (var l in linhas) c.Item().PaddingLeft(8).Text($"•  {l}");
    });

    public byte[] GerarOrdemDeServico(OrcamentoSalvo orc, Oficina of)
    {
        const string CorOficina = "#1E293B";
        var CorDestaque = CorValida(of.CorPrimaria);

        var pecas = CalcularPecasCorte(orc);

        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(30);
            page.DefaultTextStyle(t => t.FontFamily(FontePadrao).FontSize(9.5f).FontColor(Colors.Grey.Darken4));

            page.Header().PaddingBottom(10).BorderBottom(2).BorderColor(CorDestaque).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("ORDEM DE SERVIÇO & FICHA DE CORTE").FontSize(16).Bold().FontColor(CorOficina);
                    c.Item().Text($"{of.Nome} • Oficina & Produção").FontSize(11).FontColor(Colors.Grey.Darken2);
                });
                row.ConstantItem(180).AlignRight().Column(c =>
                {
                    c.Item().AlignRight().Text($"ORÇAMENTO Nº {orc.Numero}").Bold().FontSize(12).FontColor(CorDestaque);
                    c.Item().AlignRight().Text($"Data: {orc.CriadoEm.ToOffset(TimeSpan.FromHours(-3)):dd/MM/yyyy}");
                    c.Item().AlignRight().Text($"Prazo: {orc.Projeto.PrazoEntregaDias ?? of.PrazoPadraoDias} dias").Bold();
                });
            });

            page.Content().PaddingVertical(10).Column(col =>
            {
                col.Spacing(10);

                // Dados do Projeto
                col.Item().Background(Colors.Grey.Lighten4).Padding(8).Row(r =>
                {
                    r.RelativeItem().Text(t => { t.Span("Cliente: ").Bold(); t.Span(orc.ClienteNome); });
                    r.RelativeItem().Text(t => { t.Span("Ambiente: ").Bold(); t.Span(orc.Projeto.Ambiente ?? "Geral"); });
                    r.ConstantItem(120).AlignRight().Text(t => { t.Span("Status: ").Bold(); t.Span(orc.Status.ToUpper()); });
                });

                // Alerta da Oficina
                col.Item().Background("#EFF6FF").Border(1).BorderColor("#BFDBFE").Padding(6).Row(r =>
                {
                    r.RelativeItem().Text("ATENÇÃO MARCENARIA: Todas as medidas de corte estão em MILÍMETROS (mm). Confira o esquadro e a espessura real do lote antes de iniciar o corte.")
                        .FontSize(8.5f).FontColor("#1E40AF").Bold();
                });

                // Tabela de Peças a Cortar
                col.Item().Text("1. LISTA DE PEÇAS A CORTAR & FITAR").Bold().FontSize(11).FontColor(CorDestaque);
                col.Item().Table(tab =>
                {
                    tab.ColumnsDefinition(cd =>
                    {
                        cd.RelativeColumn(3); // Peça
                        cd.ConstantColumn(35); // Qtd
                        cd.ConstantColumn(55); // Comp (mm)
                        cd.ConstantColumn(55); // Larg (mm)
                        cd.ConstantColumn(40); // Esp
                        cd.RelativeColumn(2); // Fita
                        cd.RelativeColumn(2.5f); // Material
                        cd.RelativeColumn(3); // Furação / Obs
                    });

                    tab.Header(h =>
                    {
                        h.Cell().Background(CorOficina).Padding(4).Text("Peça").Bold().FontColor(Colors.White);
                        h.Cell().Background(CorOficina).Padding(4).AlignCenter().Text("Qtd").Bold().FontColor(Colors.White);
                        h.Cell().Background(CorOficina).Padding(4).AlignRight().Text("Comp").Bold().FontColor(Colors.White);
                        h.Cell().Background(CorOficina).Padding(4).AlignRight().Text("Larg").Bold().FontColor(Colors.White);
                        h.Cell().Background(CorOficina).Padding(4).AlignCenter().Text("Esp").Bold().FontColor(Colors.White);
                        h.Cell().Background(CorOficina).Padding(4).Text("Borda/Fita").Bold().FontColor(Colors.White);
                        h.Cell().Background(CorOficina).Padding(4).Text("Material").Bold().FontColor(Colors.White);
                        h.Cell().Background(CorOficina).Padding(4).Text("Furação / Obs").Bold().FontColor(Colors.White);
                    });

                    var zebra = false;
                    foreach (var p in pecas)
                    {
                        var bg = zebra ? Colors.Grey.Lighten4 : Colors.White;
                        tab.Cell().Background(bg).Padding(4).Text(p.Descricao).FontSize(8.5f);
                        tab.Cell().Background(bg).Padding(4).AlignCenter().Text(p.Quantidade.ToString()).Bold().FontSize(8.5f);
                        tab.Cell().Background(bg).Padding(4).AlignRight().Text($"{p.ComprimentoMm:0}").Bold().FontSize(8.5f);
                        tab.Cell().Background(bg).Padding(4).AlignRight().Text($"{p.LarguraMm:0}").Bold().FontSize(8.5f);
                        tab.Cell().Background(bg).Padding(4).AlignCenter().Text($"{p.EspessuraMm:0}mm").FontSize(8.5f);
                        tab.Cell().Background(bg).Padding(4).Text(p.FitaBorda).FontSize(8f);
                        tab.Cell().Background(bg).Padding(4).Text(p.Material).FontSize(8f);
                        tab.Cell().Background(bg).Padding(4).Text(p.Observacoes ?? "-").FontSize(7.5f).FontColor(Colors.Grey.Darken2);
                        zebra = !zebra;
                    }
                });

                // Ferragens a Separar do Almoxarifado
                col.Item().PaddingTop(6).Text("2. FERRAGENS & INSUMOS PARA SEPARAR NA BANCADA").Bold().FontSize(11).FontColor(CorDestaque);
                col.Item().Background(Colors.Grey.Lighten5).Border(1).BorderColor(Colors.Grey.Lighten3).Padding(8).Column(c =>
                {
                    c.Spacing(4);
                    foreach (var mat in orc.Calculo.Materiais)
                    {
                        c.Item().Text(t =>
                        {
                            t.DefaultTextStyle(s => s.FontSize(8.5f));
                            t.Span("• ").Bold();
                            t.Span($"{mat.Quantidade:0.##} {mat.Unidade}").Bold().FontColor(CorOficina);
                            t.Span($" - {mat.Item}");
                        });
                    }
                });

                // Checklist da Oficina
                col.Item().PaddingTop(6).Text("3. CONTROLE DE QUALIDADE & EXPEDIÇÃO").Bold().FontSize(11).FontColor(CorDestaque);
                col.Item().Row(r =>
                {
                    r.RelativeItem().Column(c =>
                    {
                        c.Spacing(4);
                        c.Item().Text("[  ] 1. Conferência e esquadrejamento das chapas").FontSize(8.5f);
                        c.Item().Text("[  ] 2. Colagem de fita de borda e refilo perfeito").FontSize(8.5f);
                        c.Item().Text("[  ] 3. Furação de dobradiças e canecos").FontSize(8.5f);
                    });
                    r.RelativeItem().Column(c =>
                    {
                        c.Spacing(4);
                        c.Item().Text("[  ] 4. Canal de 6mm para fundo").FontSize(8.5f);
                        c.Item().Text("[  ] 5. Montagem da caixa e alinhamento de gavetas").FontSize(8.5f);
                        c.Item().Text("[  ] 6. Limpeza e embalagem protetora").FontSize(8.5f);
                    });
                });
            });

            page.Footer().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Medium));
                t.Span($"Documento interno operacional de oficina • {of.Nome} • Página ");
                t.CurrentPageNumber();
            });
        })).GeneratePdf();
    }

    private static List<PecaCorte> CalcularPecasCorte(OrcamentoSalvo orc)
    {
        var lista = new List<PecaCorte>();
        var matChapa = orc.Calculo.Materiais.FirstOrDefault(m => m.Unidade == "chapa")?.Item ?? "MDF 15mm Branco TX";
        var matFundo = orc.Calculo.Materiais.FirstOrDefault(m => m.Item.Contains("fundo", StringComparison.OrdinalIgnoreCase))?.Item ?? "MDF 6mm Branco";

        int num = 1;
        foreach (var mod in orc.Projeto.Modulos)
        {
            var nomeMod = string.IsNullOrWhiteSpace(mod.Descricao) ? $"Módulo #{num}" : mod.Descricao;
            var alt = Math.Round(mod.AlturaM * 1000m);
            var larg = Math.Round(mod.LarguraM * 1000m);
            var prof = Math.Round(mod.ProfundidadeM * 1000m);

            // Laterais da caixa
            lista.Add(new PecaCorte
            {
                Descricao = $"{nomeMod} - Lateral (Esq/Dir)",
                Quantidade = 2,
                ComprimentoMm = alt,
                LarguraMm = prof,
                EspessuraMm = 15,
                FitaBorda = "1L (Frente)",
                Material = matChapa,
                Observacoes = "Canal de fundo a 15mm da borda"
            });

            // Base Inferior
            lista.Add(new PecaCorte
            {
                Descricao = $"{nomeMod} - Base Inferior",
                Quantidade = 1,
                ComprimentoMm = Math.Max(100, larg - 30),
                LarguraMm = prof,
                EspessuraMm = 15,
                FitaBorda = "1L (Frente)",
                Material = matChapa,
                Observacoes = "Desconto de 30mm das 2 laterais"
            });

            // Travessas / Régua Superior
            lista.Add(new PecaCorte
            {
                Descricao = $"{nomeMod} - Travessas Sup.",
                Quantidade = 2,
                ComprimentoMm = Math.Max(100, larg - 30),
                LarguraMm = 100,
                EspessuraMm = 15,
                FitaBorda = "1L (Borda)",
                Material = matChapa,
                Observacoes = "Fixação para tampo / travamento"
            });

            // Fundo
            if (mod.TemFundo)
            {
                lista.Add(new PecaCorte
                {
                    Descricao = $"{nomeMod} - Fundo",
                    Quantidade = 1,
                    ComprimentoMm = Math.Max(100, larg - 10),
                    LarguraMm = Math.Max(100, alt - 10),
                    EspessuraMm = 6,
                    FitaBorda = "Sem Fita",
                    Material = matFundo,
                    Observacoes = "Encaixe no canal de 6mm"
                });
            }

            // Prateleiras
            if (mod.Prateleiras > 0)
            {
                lista.Add(new PecaCorte
                {
                    Descricao = $"{nomeMod} - Prateleira Interna",
                    Quantidade = mod.Prateleiras,
                    ComprimentoMm = Math.Max(100, larg - 32),
                    LarguraMm = Math.Max(100, prof - 20),
                    EspessuraMm = 15,
                    FitaBorda = "1L (Frente)",
                    Material = matChapa,
                    Observacoes = "Folga de 2mm para regulagem"
                });
            }

            // Portas
            if (mod.Portas > 0)
            {
                var largPorta = Math.Round((larg - (mod.Portas * 3)) / mod.Portas);
                lista.Add(new PecaCorte
                {
                    Descricao = $"{nomeMod} - Porta",
                    Quantidade = mod.Portas,
                    ComprimentoMm = Math.Max(100, alt - 4),
                    LarguraMm = Math.Max(100, largPorta),
                    EspessuraMm = 15,
                    FitaBorda = "4L (Todas)",
                    Material = matChapa,
                    Observacoes = "Furos Ø35mm a 100mm das extremidades"
                });
            }

            // Gavetas
            if (mod.Gavetas > 0)
            {
                var altFrente = Math.Round((alt / mod.Gavetas) - 4);
                // Frentes
                lista.Add(new PecaCorte
                {
                    Descricao = $"{nomeMod} - Frente de Gaveta",
                    Quantidade = mod.Gavetas,
                    ComprimentoMm = Math.Max(80, altFrente),
                    LarguraMm = Math.Max(100, larg - 4),
                    EspessuraMm = 15,
                    FitaBorda = "4L (Todas)",
                    Material = matChapa,
                    Observacoes = "Puxador perfil ou central"
                });
                // Laterais de Gaveta
                lista.Add(new PecaCorte
                {
                    Descricao = $"{nomeMod} - Laterais Gaveta",
                    Quantidade = mod.Gavetas * 2,
                    ComprimentoMm = Math.Max(100, prof - 50),
                    LarguraMm = 140,
                    EspessuraMm = 15,
                    FitaBorda = "1L (Topo)",
                    Material = matChapa,
                    Observacoes = "Para corrediça telescópica"
                });
                // Contra-frente e Traseira de Gaveta
                lista.Add(new PecaCorte
                {
                    Descricao = $"{nomeMod} - Contra-Frente/Traseira",
                    Quantidade = mod.Gavetas * 2,
                    ComprimentoMm = Math.Max(80, larg - 70),
                    LarguraMm = 130,
                    EspessuraMm = 15,
                    FitaBorda = "1L (Topo)",
                    Material = matChapa,
                    Observacoes = "Caixa interna da gaveta"
                });
                // Fundo da Gaveta
                lista.Add(new PecaCorte
                {
                    Descricao = $"{nomeMod} - Fundo de Gaveta",
                    Quantidade = mod.Gavetas,
                    ComprimentoMm = Math.Max(80, larg - 50),
                    LarguraMm = Math.Max(100, prof - 50),
                    EspessuraMm = 6,
                    FitaBorda = "Sem Fita",
                    Material = matFundo,
                    Observacoes = "Fundo 6mm ranhurado"
                });
            }

            num++;
        }

        return lista;
    }
}
