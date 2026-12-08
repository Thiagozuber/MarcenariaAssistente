using System.Globalization;
using System.Net;
using System.Text;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Domain.Precificacao;

namespace MarcenariaAssistente.Application;

/// <summary>Formatação de textos/valores em pt-BR para as mensagens (HTML do Telegram).</summary>
public static class Formatacao
{
    public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Moeda(decimal v) => v.ToString("C2", PtBr);
    public static string Num(decimal v) => v.ToString("0.##", PtBr);
    public static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string RotuloStatus(string? status) => status switch
    {
        "rascunho" => "Rascunho",
        "enviado" => "Enviado",
        "aprovado" => "Aprovado",
        "em_producao" => "Em Produção",
        "pronto" => "Pronto",
        "entregue" => "Entregue",
        "cancelado" => "Cancelado",
        _ => "Orçamento"
    };

    public static string DescreverModulo(ModuloInterpretado m)
    {
        var sb = new StringBuilder();
        if (m.Quantidade > 1) sb.Append($"{m.Quantidade}x ");
        sb.Append(m.Descricao);
        sb.Append($" - {Num(m.LarguraM * 100)} x {Num(m.AlturaM * 100)} x {Num(m.ProfundidadeM * 100)} cm (L x A x P)");
        var partes = new List<string>();
        if (m.Portas > 0) partes.Add($"{m.Portas} porta(s)");
        if (m.Gavetas > 0) partes.Add($"{m.Gavetas} gaveta(s)");
        if (m.Prateleiras > 0) partes.Add($"{m.Prateleiras} prateleira(s)");
        if (partes.Count > 0) sb.Append(", ").Append(string.Join(", ", partes));
        return sb.ToString();
    }

    public static string ResumoInterno(OrcamentoSalvo o, Oficina of)
    {
        var fin = OrcamentoService.CalcularFechamentoFinanceiro(o, of);
        var c = o.Calculo;
        var sb = new StringBuilder();
        sb.AppendLine($"🧾 <b>{RotuloStatus(o.Status)} #{o.Numero}</b> - {H(o.ClienteNome)}");
        sb.AppendLine($"<i>{H(o.Projeto.Ambiente)}</i>");
        foreach (var m in o.Projeto.Modulos) sb.AppendLine($"• {H(DescreverModulo(m))}");
        sb.AppendLine();
        sb.AppendLine("<b>Custos (só você vê):</b>");
        foreach (var l in c.Materiais)
            sb.AppendLine($"• {H(l.Item)}: {Num(l.Quantidade)} {H(l.Unidade)} x {Moeda(l.PrecoUnitario)} = <b>{Moeda(l.Total)}</b>");
        sb.AppendLine($"Materiais: <b>{Moeda(fin.CustoMateriais)}</b>  ({Num(c.AreaMdfM2)} m² MDF, {Num(c.MetrosFita)} m fita)");
        if (!of.UsarDiasMaoDeObra && fin.CustoMaoDeObra == 0)
            sb.AppendLine($"Mão de obra: desativada nas configurações (<b>{Moeda(0m)}</b>)");
        else
            sb.AppendLine($"Mão de obra: {Num(fin.DiasTrabalho)} dia(s) x {Moeda(fin.DiariaAplicada)} = <b>{Moeda(fin.CustoMaoDeObra)}</b>");
        sb.AppendLine($"Custo total (material + mão de obra): <b>{Moeda(fin.CustoTotal)}</b>");
        sb.AppendLine($"Lucro líquido (margem efetiva): <b>{Moeda(fin.LucroLiquido)}</b>");
        sb.AppendLine($"Taxas ({Num(fin.TaxasPercentual)}% maquininha/imposto): <b>{Moeda(fin.ValorTaxas)}</b>");
        sb.AppendLine();
        sb.AppendLine($"💰 <b>Preço para o cliente: {Moeda(o.PrecoFinal)}</b>");
        if (c.Avisos.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("⚠️ <b>Atenção:</b>");
            foreach (var a in c.Avisos) sb.AppendLine($"• {H(a)}");
        }
        return sb.ToString();
    }

    public static string ResumoPreviaTexto(PedidoInterpretado pedido, ResultadoOrcamento c, Oficina of, IReadOnlyList<string> avisos)
    {
        var cliente = string.IsNullOrWhiteSpace(pedido.Cliente) ? "Cliente" : pedido.Cliente;
        var ambiente = string.IsNullOrWhiteSpace(pedido.Ambiente) ? "Móveis sob medida" : pedido.Ambiente;
        var diaria = of.ValorDiariaOficina > 0 ? of.ValorDiariaOficina : 400m;
        var dias = pedido.DiasTrabalho > 0 ? pedido.DiasTrabalho : Math.Round(c.CustoMaoDeObra / diaria, 1);
        var taxasPct = of.TaxasPercentual >= 0 ? of.TaxasPercentual : 5m;

        var sb = new StringBuilder();
        sb.AppendLine($"🧾 Rascunho de Orçamento — {cliente}");
        sb.AppendLine($"Ambiente: {ambiente}");
        foreach (var m in pedido.Modulos) sb.AppendLine($"• {DescreverModulo(m)}");
        sb.AppendLine();
        sb.AppendLine("Custos internos estimados (só você vê):");
        foreach (var l in c.Materiais)
            sb.AppendLine($"• {l.Item}: {Num(l.Quantidade)} {l.Unidade} × {Moeda(l.PrecoUnitario)} = {Moeda(l.Total)}");
        sb.AppendLine($"Materiais: {Moeda(c.CustoMateriais)} ({Num(c.AreaMdfM2)} m² MDF | {Num(c.MetrosFita)} m fita)");
        if (!of.UsarDiasMaoDeObra && c.CustoMaoDeObra == 0)
            sb.AppendLine($"Mão de obra: desativada nas configurações ({Moeda(0m)})");
        else
            sb.AppendLine($"Mão de obra: {Num(dias)} dia(s) × {Moeda(diaria)} = {Moeda(c.CustoMaoDeObra)}");
        sb.AppendLine($"Custo total (material + mão de obra): {Moeda(c.CustoTotal)}");
        sb.AppendLine($"Lucro líquido (margem efetiva): {Moeda(c.ValorMargem)}");
        sb.AppendLine($"Taxas ({Num(taxasPct)}%): {Moeda(c.ValorTaxas)}");
        sb.AppendLine();
        sb.AppendLine($"💰 Preço sugerido para o cliente: {Moeda(c.PrecoFinal)}");

        var todosAvisos = c.Avisos.Concat(avisos).Distinct().ToList();
        if (todosAvisos.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("⚠️ Conferir antes de salvar:");
            foreach (var a in todosAvisos) sb.AppendLine($"• {a}");
        }
        return sb.ToString().TrimEnd();
    }

    public static string GerarListaComprasConsolidadaWhatsApp(
        string nomeOficina,
        IReadOnlyList<string> orcamentosReferencia,
        IReadOnlyList<ItemListaComprasConsolidada> itensFaltantes,
        IReadOnlyList<ItemEstoqueConsulta> reposicaoMinima)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"📦 *Lista de Compras / Pedido Madeireira - {(string.IsNullOrWhiteSpace(nomeOficina) ? "Marcenaria" : nomeOficina)}*");
        if (orcamentosReferencia.Count > 0)
            sb.AppendLine($"📋 *Orçamentos ativos/aprovados ({orcamentosReferencia.Count}):* {string.Join(", ", orcamentosReferencia)}");
        sb.AppendLine("------------------------------------");

        if (itensFaltantes.Count == 0 && reposicaoMinima.Count == 0)
        {
            sb.AppendLine("\n✅ Todos os materiais dos orçamentos ativos estão cobertos pelo saldo atual em estoque!");
            return sb.ToString().TrimEnd();
        }

        (string Chave, string Titulo)[] secoes =
        [
            ("chapa", "🪵 *Chapas (MDF / MDP):*"),
            ("fundo", "📄 *Chapas de Fundo:*"),
            ("fita", "🎗️ *Fitas de Borda:*"),
            ("dobradica", "🔩 *Dobradiças:*"),
            ("corredica", "🧰 *Corrediças:*"),
            ("puxador", "✨ *Puxadores:*"),
            ("outros", "📦 *Outros Materiais / Avulsos:*")
        ];

        foreach (var (chave, titulo) in secoes)
        {
            var grupo = itensFaltantes.Where(i => string.Equals(i.Categoria, chave, StringComparison.OrdinalIgnoreCase)).ToList();
            if (grupo.Count == 0) continue;

            sb.AppendLine($"\n{titulo}");
            foreach (var item in grupo)
            {
                var detalheEstoque = item.SaldoEstoqueAtual > 0
                    ? $" _(demanda: {Num(item.DemandaOrcamentos)}, em estoque: {Num(item.SaldoEstoqueAtual)})_"
                    : "";
                var tagPendente = item.NaoCadastradoOuPendente ? " *[⚠️ não cadastrado]*" : "";
                sb.AppendLine($"• *{Num(item.QuantidadeFaltante)} {item.Unidade}* - {item.Nome}{detalheEstoque}{tagPendente}");
            }
        }

        if (reposicaoMinima.Count > 0)
        {
            sb.AppendLine("\n📌 *Reposição de Estoque Mínimo (sem orçamento vinculado):*");
            foreach (var r in reposicaoMinima)
            {
                var repor = r.FaltaParaMinimo > 0 ? r.FaltaParaMinimo : 1m;
                sb.AppendLine($"• *{Num(repor)} {r.Unidade}* - {r.Nome} _(atual: {Num(r.QuantidadeEstoque)} / mín: {Num(r.EstoqueMinimo)})_");
            }
        }

        sb.AppendLine("\nFavor confirmar disponibilidade, valores e prazo de entrega. Obrigado!");
        return sb.ToString().TrimEnd();
    }

    public static string GerarPedidoMadeireiraTexto(OrcamentoSalvo o, Oficina of)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"📦 *Pedido de Materiais - {of.Nome}*");
        sb.AppendLine($"Projeto: Orçamento #{o.Numero} - Cliente: {o.ClienteNome}");
        sb.AppendLine($"Ambiente: {o.Projeto.Ambiente}");
        sb.AppendLine("------------------------------------");

        var materiais = o.Calculo.Materiais;
        var chapas = materiais.Where(m => m.Unidade == "chapa").ToList();
        var fitas = materiais.Where(m => m.Unidade == "metro").ToList();
        var ferragens = materiais.Where(m => m.Unidade is "un" or "par").ToList();
        var outros = materiais.Where(m => m.Unidade is not "chapa" and not "metro" and not "un" and not "par").ToList();

        if (chapas.Count > 0)
        {
            sb.AppendLine("\n🪵 *Chapas de MDF:*");
            foreach (var c in chapas) sb.AppendLine($"• {Num(c.Quantidade)} un - {c.Item}");
        }

        if (fitas.Count > 0)
        {
            sb.AppendLine("\n🎗️ *Fita de Borda:*");
            foreach (var f in fitas) sb.AppendLine($"• {Num(f.Quantidade)} m - {f.Item}");
        }

        if (ferragens.Count > 0)
        {
            sb.AppendLine("\n🔩 *Ferragens & Acessórios:*");
            foreach (var fe in ferragens) sb.AppendLine($"• {Num(fe.Quantidade)} {fe.Unidade} - {fe.Item}");
        }

        if (outros.Count > 0)
        {
            sb.AppendLine("\n🧰 *Outros:*");
            foreach (var ou in outros) sb.AppendLine($"• {ou.Item}");
        }

        sb.AppendLine("\nFavor confirmar disponibilidade e prazo de entrega. Obrigado!");
        return sb.ToString();
    }
}
