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
        var c = o.Calculo;
        var sb = new StringBuilder();
        sb.AppendLine($"🧾 <b>Rascunho #{o.Numero}</b> - {H(o.ClienteNome)}");
        sb.AppendLine($"<i>{H(o.Projeto.Ambiente)}</i>");
        foreach (var m in o.Projeto.Modulos) sb.AppendLine($"• {H(DescreverModulo(m))}");
        sb.AppendLine();
        sb.AppendLine("<b>Custos (só você vê):</b>");
        foreach (var l in c.Materiais)
            sb.AppendLine($"• {H(l.Item)}: {Num(l.Quantidade)} {H(l.Unidade)} x {Moeda(l.PrecoUnitario)} = <b>{Moeda(l.Total)}</b>");
        sb.AppendLine($"Materiais: <b>{Moeda(c.CustoMateriais)}</b>  ({Num(c.AreaMdfM2)} m² MDF, {Num(c.MetrosFita)} m fita)");
        sb.AppendLine($"Mão de obra: {Num(o.Projeto.DiasTrabalho)} dia(s) x {Moeda(of.ValorDiariaOficina)} = <b>{Moeda(c.CustoMaoDeObra)}</b>");
        sb.AppendLine($"Custo total: <b>{Moeda(c.CustoTotal)}</b>");
        sb.AppendLine($"Margem líquida {Num(of.MargemLucroPercentual)}%: <b>{Moeda(c.ValorMargem)}</b>");
        sb.AppendLine($"Taxas ({Num(of.TaxasPercentual)}% maquininha/imposto): {Moeda(c.ValorTaxas)} | Arredondamento: {Moeda(c.ValorArredondamento)}");
        sb.AppendLine();
        sb.AppendLine($"💰 <b>Preço para o cliente: {Moeda(c.PrecoFinal)}</b>");
        if (c.Avisos.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("⚠️ <b>Atenção:</b>");
            foreach (var a in c.Avisos) sb.AppendLine($"• {H(a)}");
        }
        return sb.ToString();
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
