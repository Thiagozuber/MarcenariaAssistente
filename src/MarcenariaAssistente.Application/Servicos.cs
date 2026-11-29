using System.Globalization;
using System.Text;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using MarcenariaAssistente.Domain.Precificacao;

namespace MarcenariaAssistente.Application;

/// <summary>Casos de uso de orçamento - compartilhado entre bot, MCP e (futuramente) a página web.</summary>
public sealed class OrcamentoService(IRepositorio repo, IAssistenteIa ia, IGeradorPdf pdf, IBaixadorLogo logo)
{
    public async Task<(PedidoInterpretado Pedido, OrcamentoSalvo? Orcamento)> InterpretarECalcularAsync(
        Guid oficinaId, Guid? operadorId, string? texto, byte[]? audio, string? audioMime, CancellationToken ct)
    {
        var oficina = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
        var padroes = await repo.ListarPadroesAsync(oficinaId, ct);

        var sbDiretrizes = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(oficina.DiretrizesIa))
            sbDiretrizes.AppendLine(oficina.DiretrizesIa);

        foreach (var p in padroes.Where(p => p.Ativo))
            sbDiretrizes.AppendLine($"\n[PADRÃO ATIVO: {p.Titulo.ToUpperInvariant()}]\n{p.Conteudo}");

        var pedido = await ia.InterpretarPedidoAsync(texto, audio, audioMime, catalogo, sbDiretrizes.ToString(), ct);
        if (!pedido.EhPedidoDeOrcamento || pedido.Modulos.Count == 0) return (pedido, null);

        var projeto = MontarProjeto(pedido, catalogo);
        var calculo = MotorOrcamento.Calcular(projeto, oficina.Parametros());
        var original = texto ?? pedido.Transcricao ?? "(áudio)";
        var salvo = await repo.SalvarOrcamentoAsync(oficinaId, operadorId, original, pedido, calculo, ct);
        return (pedido, salvo);
    }

    public async Task<OrcamentoSalvo> CriarOrcamentoDeProjetoArquiteturaAsync(
        Guid oficinaId, Guid? operadorId, string? cliente, ProjetoArquiteturaExtraido projetoArq, CancellationToken ct)
    {
        var of = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);

        var modulos = projetoArq.Modulos.Select(m => new ModuloInterpretado
        {
            Descricao = $"{m.Ambiente} - {m.Nome}",
            LarguraM = m.LarguraM,
            AlturaM = m.AlturaM,
            ProfundidadeM = m.ProfundidadeM,
            Quantidade = 1,
            Portas = m.Portas,
            Gavetas = m.Gavetas,
            Prateleiras = m.Prateleiras,
            TemFundo = true,
            AreaExtraM2 = 0
        }).ToList();

        var dias = Math.Max(1.0m, Math.Round(modulos.Count * 1.5m, 1));
        var especificacoes = new List<string>
        {
            "Mobiliário fabricado conforme especificações do projeto arquitetônico",
            "Caixaria e frentes estruturadas em MDF padrão de marcenaria",
            "Dobradiças 35mm com amortecedor slow motion integrado",
            "Corrediças telescópicas de extração suave",
            "Montagem e acabamento fino inclusos"
        };
        if (projetoArq.AvisosTecnicos.Count > 0)
        {
            especificacoes.AddRange(projetoArq.AvisosTecnicos.Take(3).Select(a => "Obs: " + a));
        }

        var pedido = new PedidoInterpretado
        {
            EhPedidoDeOrcamento = true,
            Cliente = string.IsNullOrWhiteSpace(cliente) ? "Cliente do Projeto" : cliente,
            Ambiente = projetoArq.ResumoGeral ?? (projetoArq.Modulos.FirstOrDefault()?.Ambiente ?? "Móveis sob medida"),
            DiasTrabalho = dias,
            Modulos = modulos,
            Especificacoes = especificacoes
        };

        var proj = MontarProjeto(pedido, catalogo);
        var calc = MotorOrcamento.Calcular(proj, of.Parametros());
        return await repo.SalvarOrcamentoAsync(oficinaId, operadorId, $"Projeto arquitetônico: {projetoArq.ResumoGeral}", pedido, calc, ct);
    }

    /// <summary>Aplica itens de uma nota fiscal: atualiza preços, define estoque mínimo padrão se zerado e dá ENTRADA no estoque.</summary>
    public async Task<int> ImportarNotaAsync(Guid oficinaId, string? fornecedor, IEnumerable<ItemNotaFiscal> itens, string origem, CancellationToken ct)
    {
        var existentes = (await repo.ListarInsumosAsync(oficinaId, ct)).ToDictionary(i => i.Id);
        var n = 0;
        foreach (var item in itens)
        {
            var id = await repo.UpsertInsumoAsync(oficinaId, item, fornecedor, origem, ct);
            if (item.Quantidade > 0)
                await repo.RegistrarMovimentacaoEstoqueAsync(oficinaId, id, null, "entrada", item.Quantidade, $"Entrada via nota fiscal - {fornecedor ?? "fornecedor"}", ct);

            if (!existentes.TryGetValue(id, out var ex) || ex.EstoqueMinimo <= 0)
            {
                var minPadrao = item.Categoria switch { "fita" => 20m, "dobradica" => 10m, "puxador" => 6m, "corredica" => 4m, _ => 2m };
                var saldoAtual = (ex?.QuantidadeEstoque ?? 0m) + Math.Max(0m, item.Quantidade);
                await repo.AtualizarEstoqueInsumoAsync(id, saldoAtual, minPadrao, ct);
            }
            n++;
        }
        return n;
    }

    /// <summary>Gera uma variação do orçamento (ex.: econômica = margem menor, premium = margem maior) sem chamar IA.</summary>
    public async Task<OrcamentoSalvo?> CriarVariacaoAsync(Guid oficinaId, Guid orcamentoId, string tipo, CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null) return null;
        var of = await repo.ObterOficinaAsync(oficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);

        var (delta, rotulo) = tipo == "premium" ? (10m, "Opção Premium") : (-8m, "Opção Econômica");
        var parametros = of.Parametros() with { MargemLucroPercentual = Math.Max(5m, of.MargemLucroPercentual + delta) };
        var pedido = orc.Projeto with { Cliente = $"{orc.ClienteNome} ({rotulo})" };
        var calculo = MotorOrcamento.Calcular(MontarProjeto(pedido, catalogo), parametros);
        return await repo.SalvarOrcamentoAsync(oficinaId, null, $"Variação {rotulo} do orçamento #{orc.Numero}", pedido, calculo, ct);
    }

    public async Task<(byte[] Pdf, OrcamentoSalvo Orcamento)?> GerarPdfClienteAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null || orc.Status == "cancelado") return null;
        var of = await repo.ObterOficinaAsync(oficinaId, ct);

        var doc = new DocumentoCliente
        {
            NomeOficina = of.Nome,
            Contato = of.Contato,
            Logo = await logo.BaixarAsync(of.LogoUrl, ct),
            CorPrimaria = of.CorPrimaria,
            Numero = orc.Numero,
            Data = DateOnly.FromDateTime(orc.CriadoEm.ToOffset(TimeSpan.FromHours(-3)).DateTime),
            Cliente = orc.ClienteNome,
            Ambiente = orc.Projeto.Ambiente ?? "Móveis sob medida",
            Itens = orc.Projeto.Modulos.Select(Formatacao.DescreverModulo).ToList(),
            Especificacoes = orc.Projeto.Especificacoes,
            PrazoEntregaDias = orc.Projeto.PrazoEntregaDias ?? of.PrazoPadraoDias,
            CondicoesPagamento = of.CondicoesPagamento,
            ValidadeDias = of.ValidadeOrcamentoDias,
            ValorTotal = orc.PrecoFinal,
        };
        var bytes = pdf.GerarOrcamentoCliente(doc);
        if (orc.Status == "rascunho") await repo.AtualizarStatusOrcamentoAsync(orc.Id, "enviado", ct);
        return (bytes, orc);
    }

    public async Task<(byte[] Pdf, OrcamentoSalvo Orcamento)?> GerarOrdemDeServicoPdfAsync(Guid oficinaId, Guid orcamentoId, CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null || orc.Status == "cancelado") return null;
        var of = await repo.ObterOficinaAsync(oficinaId, ct);
        var bytes = pdf.GerarOrdemDeServico(orc, of);
        return (bytes, orc);
    }

    public async Task<(string NovoStatus, string? AvisoEstoque)> AlterarStatusAsync(Guid oficinaId, Guid orcamentoId, string novoStatus, CancellationToken ct)
    {
        var orc = await repo.ObterOrcamentoAsync(oficinaId, orcamentoId, ct);
        if (orc is null) throw new InvalidOperationException("Orçamento não encontrado.");

        var statusAnterior = orc.Status;
        await repo.AtualizarStatusOrcamentoAsync(orcamentoId, novoStatus, ct);

        string? avisoEstoque = null;

        // Se foi aprovado agora, realiza a baixa automática no estoque!
        if (novoStatus == "aprovado" && statusAnterior != "aprovado" && statusAnterior != "em_producao" && statusAnterior != "pronto" && statusAnterior != "entregue")
        {
            var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
            var itensAbaixoMinimo = new List<string>();

            foreach (var mat in orc.Calculo.Materiais)
            {
                var insumo = catalogo.FirstOrDefault(i => i.Nome.Equals(mat.Item, StringComparison.OrdinalIgnoreCase));
                if (insumo is not null)
                {
                    await repo.RegistrarMovimentacaoEstoqueAsync(oficinaId, insumo.Id, orcamentoId, "saida_projeto", mat.Quantidade, $"Baixa automática - Orçamento #{orc.Numero} ({orc.ClienteNome})", ct);
                    
                    var saldoRestante = insumo.QuantidadeEstoque - mat.Quantidade;
                    if (saldoRestante <= insumo.EstoqueMinimo && insumo.EstoqueMinimo > 0)
                    {
                        itensAbaixoMinimo.Add($"{insumo.Nome} (restam {saldoRestante:0.##} {insumo.Unidade}, mínimo: {insumo.EstoqueMinimo})");
                    }
                }
            }

            if (itensAbaixoMinimo.Count > 0)
            {
                avisoEstoque = "⚠️ Materiais abaixo do estoque mínimo após a baixa:\n" + string.Join("\n", itensAbaixoMinimo.Select(i => "• " + i));
            }
        }
        // Se foi cancelado após ter sido aprovado, estorna os materiais
        else if (novoStatus == "cancelado" && (statusAnterior == "aprovado" || statusAnterior == "em_producao"))
        {
            var catalogo = await repo.ListarInsumosAsync(oficinaId, ct);
            foreach (var mat in orc.Calculo.Materiais)
            {
                var insumo = catalogo.FirstOrDefault(i => i.Nome.Equals(mat.Item, StringComparison.OrdinalIgnoreCase));
                if (insumo is not null)
                {
                    await repo.RegistrarMovimentacaoEstoqueAsync(oficinaId, insumo.Id, orcamentoId, "estorno", mat.Quantidade, $"Estorno por cancelamento - Orçamento #{orc.Numero}", ct);
                }
            }
        }

        return (novoStatus, avisoEstoque);
    }

    /// <summary>Converte a interpretação da IA em projeto calculável, validando os ids contra o catálogo real.</summary>
    public static Projeto MontarProjeto(PedidoInterpretado pedido, IReadOnlyList<Insumo> catalogo)
    {
        var porId = catalogo.ToDictionary(i => i.Id.ToString(), StringComparer.OrdinalIgnoreCase);

        InsumoPreco? Resolver(string? id, string categoria)
        {
            if (id is not null && porId.TryGetValue(id, out var i) && i.Categoria == categoria) return i.ParaPreco();
            var fallback = catalogo.Where(x => x.Categoria == categoria).OrderByDescending(x => x.Padrao).FirstOrDefault();
            return fallback?.ParaPreco();
        }

        var modulos = pedido.Modulos.Select(m => new Modulo
        {
            Descricao = string.IsNullOrWhiteSpace(m.Descricao) ? "Módulo" : m.Descricao,
            LarguraM = m.LarguraM,
            AlturaM = m.AlturaM,
            ProfundidadeM = m.ProfundidadeM,
            Quantidade = Math.Max(1, m.Quantidade),
            Portas = m.Portas,
            Gavetas = m.Gavetas,
            Prateleiras = m.Prateleiras,
            TemFundo = m.TemFundo,
            AreaExtraM2 = m.AreaExtraM2,
            Chapa = Resolver(m.ChapaInsumoId, "chapa")
                    ?? throw new InvalidOperationException("Nenhuma chapa cadastrada. Mande uma nota fiscal ou use /preco antes de orçar."),
            ChapaFundo = Resolver(m.FundoInsumoId, "fundo"),
        }).ToList();

        var avulsos = pedido.ItensAvulsos
            .Where(a => a.Quantidade > 0 && porId.ContainsKey(a.InsumoId))
            .Select(a => new ItemAvulso(porId[a.InsumoId].ParaPreco(), a.Quantidade))
            .ToList();

        return new Projeto
        {
            Cliente = pedido.Cliente ?? "Cliente",
            Ambiente = pedido.Ambiente ?? "",
            Modulos = modulos,
            DiasTrabalho = pedido.DiasTrabalho,
            FitaBorda = Resolver(pedido.FitaInsumoId, "fita"),
            Dobradica = Resolver(pedido.DobradicaInsumoId, "dobradica"),
            Corredica = Resolver(pedido.CorredicaInsumoId, "corredica"),
            Puxador = Resolver(pedido.PuxadorInsumoId, "puxador"),
            ItensAvulsos = avulsos,
        };
    }
}

/// <summary>Orquestra a conversa do marceneiro, independente do canal (Telegram, WhatsApp, web).</summary>
public sealed class ConversaService(IRepositorio repo, IAssistenteIa ia, OrcamentoService orcamentos)
{
    private const string Ajuda =
        "🪚 <b>MarcenariaAssistente</b>\n\n" +
        "📸 <b>Foto ou PDF da nota fiscal</b> → atualizo os preços dos insumos.\n" +
        "🎙️ <b>Áudio ou texto</b> com o pedido → monto o orçamento. Ex.:\n" +
        "<i>\"Orçamento pro Sr. Carlos, balcão de cozinha 2 m x 85 cm, 3 gavetas e 2 portas, MDF branco 15mm, 2 dias de trabalho\"</i>\n\n" +
        "<b>Comandos</b>\n" +
        "/insumos - preços cadastrados\n" +
        "/preco &lt;parte do nome&gt; &lt;valor&gt; - ajusta um preço\n" +
        "/config - ver parâmetros | /config margem 35\n" +
        "/orcamentos - últimos orçamentos";

    private static readonly Dictionary<string, (string Coluna, decimal Min, decimal Max)> CamposNumericos = new()
    {
        ["margem"] = ("margem_lucro_percentual", 0, 300),
        ["diaria"] = ("valor_diaria_oficina", 0, 100000),
        ["taxas"] = ("taxas_percentual", 0, 50),
        ["aproveitamento"] = ("aproveitamento_chapa_pct", 50, 100),
        ["perdafita"] = ("perda_fita_percentual", 0, 100),
        ["diversos"] = ("insumos_diversos_pct", 0, 50),
        ["prazo"] = ("prazo_padrao_dias", 1, 365),
        ["validade"] = ("validade_orcamento_dias", 1, 365),
    };

    private static readonly Dictionary<string, string> CamposTexto = new()
    {
        ["nome"] = "nome", ["contato"] = "contato", ["pagamento"] = "condicoes_pagamento", ["logo"] = "logo_url",
    };

    public async Task<IReadOnlyList<RespostaSaida>> ProcessarAsync(MensagemEntrada msg, CancellationToken ct)
    {
        var operador = await repo.ObterOperadorAsync(msg.Canal, msg.RemetenteId, ct);
        if (operador is null)
            return [RespostaSaida.Texto($"🔒 Acesso não autorizado.\nSeu identificador: <code>{Formatacao.H(msg.RemetenteId)}</code>\nPeça ao administrador para liberar.")];

        if (msg.Acao is not null) return await ProcessarAcaoAsync(operador, msg.Acao, ct);

        var texto = msg.Texto?.Trim();
        if (texto is not null && texto.StartsWith('/')) return await ProcessarComandoAsync(operador, texto, ct);

        return msg.Anexo switch
        {
            TipoAnexo.Imagem or TipoAnexo.Pdf => await ProcessarNotaFiscalAsync(operador, msg, ct),
            TipoAnexo.Audio => await ProcessarPedidoAsync(operador, null, msg, ct),
            _ when !string.IsNullOrWhiteSpace(texto) => await ProcessarPedidoAsync(operador, texto, null, ct),
            _ => [RespostaSaida.Texto("Não entendi esse tipo de mensagem. Mande /ajuda.")],
        };
    }

    // ---------------- Nota fiscal ----------------

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarNotaFiscalAsync(Operador op, MensagemEntrada msg, CancellationToken ct)
    {
        var (dados, mime) = await msg.BaixarAnexo!(ct);
        var nota = await ia.ExtrairNotaFiscalAsync(dados, mime, ct);
        if (nota.EhNotaFiscal && nota.Itens.Count > 0)
        {
            var id = await repo.SalvarNotaFiscalAsync(op.OficinaId, op.Id, nota, ct);
            var sb = new StringBuilder($"📦 <b>Nota de {Formatacao.H(nota.Fornecedor ?? "fornecedor não identificado")}</b>\n\n");
            foreach (var i in nota.Itens)
                sb.AppendLine($"• {Formatacao.H(i.Nome)} <i>({i.Categoria})</i>: {i.Quantidade:0.##} {i.Unidade} × {Formatacao.Moeda(i.PrecoUnitario)}");
            sb.AppendLine("\nConfere? Ao salvar, os preços são atualizados e os itens entram no estoque.");
            return [RespostaSaida.Texto(sb.ToString(), new Botao("✅ Salvar preços e estoque", $"nf:ok:{id}"), new Botao("❌ Descartar", $"nf:x:{id}"))];
        }

        // Não é nota fiscal -> tenta interpretar como Projeto de Arquitetura / Planta (PDF ou foto)
        var oficina = await repo.ObterOficinaAsync(op.OficinaId, ct);
        var catalogo = await repo.ListarInsumosAsync(op.OficinaId, ct);
        var padroes = (await repo.ListarPadroesAsync(op.OficinaId, ct)).Where(p => p.Ativo).Select(p => $"[{p.Titulo}]\n{p.Conteudo}");
        var diretrizes = string.Join("\n\n", new[] { oficina.DiretrizesIa }.Concat(padroes).Where(s => !string.IsNullOrWhiteSpace(s)));

        var proj = await ia.InterpretarProjetoArquiteturaAsync(dados, mime, catalogo, diretrizes, ct);
        if (proj.EhProjetoValido && proj.Modulos.Count > 0)
        {
            var cliente = !string.IsNullOrWhiteSpace(msg.Texto) ? msg.Texto.Trim() : "Cliente do Projeto";
            var orc = await orcamentos.CriarOrcamentoDeProjetoArquiteturaAsync(op.OficinaId, op.Id, cliente, proj, ct);
            var sbProj = new StringBuilder($"📐 <b>Projeto lido com sucesso!</b> ({proj.Modulos.Count} módulo(s))\n");
            if (!string.IsNullOrWhiteSpace(proj.ResumoGeral))
                sbProj.AppendLine($"<i>{Formatacao.H(proj.ResumoGeral)}</i>\n");
            sbProj.Append(Formatacao.ResumoInterno(orc, oficina));
            return [RespostaSaida.Texto(sbProj.ToString(),
                new Botao("📄 PDF do cliente", $"orc:g:{orc.Id}"),
                new Botao("🔨 Ficha de Corte / OS", $"orc:os:{orc.Id}"),
                new Botao("📋 Pedido Madeireira", $"orc:m:{orc.Id}"),
                new Botao("✅ Aprovar (Baixa Estoque)", $"orc:st:aprovado:{orc.Id}"),
                new Botao("🗑️ Cancelar", $"orc:st:cancelado:{orc.Id}"))];
        }

        return [RespostaSaida.Texto("Não consegui identificar uma nota fiscal nem um projeto/planta nesse arquivo. Tente enviar um PDF ou foto mais nítida.")];
    }

    // ---------------- Pedido de orçamento ----------------

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarPedidoAsync(Operador op, string? texto, MensagemEntrada? audioMsg, CancellationToken ct)
    {
        byte[]? audio = null; string? mime = null;
        if (audioMsg?.BaixarAnexo is not null) (audio, mime) = await audioMsg.BaixarAnexo(ct);

        var (pedido, orc) = await orcamentos.InterpretarECalcularAsync(op.OficinaId, op.Id, texto, audio, mime, ct);
        if (orc is null)
            return [RespostaSaida.Texto(Formatacao.H(pedido.MensagemAoUsuario ?? "Me conte o que vai fabricar (móvel, medidas, material, dias de trabalho) que eu monto o orçamento. /ajuda"))];

        var oficina = await repo.ObterOficinaAsync(op.OficinaId, ct);
        var respostas = new List<RespostaSaida>();
        if (pedido.Transcricao is not null && audio is not null)
            respostas.Add(RespostaSaida.Texto($"🎙️ <i>{Formatacao.H(pedido.Transcricao)}</i>"));
        respostas.Add(RespostaSaida.Texto(Formatacao.ResumoInterno(orc, oficina),
            new Botao("📄 PDF do cliente", $"orc:g:{orc.Id}"),
            new Botao("🔨 Ficha de Corte / OS", $"orc:os:{orc.Id}"),
            new Botao("📋 Pedido Madeireira", $"orc:m:{orc.Id}"),
            new Botao("✅ Aprovar (Baixa Estoque)", $"orc:st:aprovado:{orc.Id}"),
            new Botao("🗑️ Cancelar", $"orc:st:cancelado:{orc.Id}")));
        return respostas;
    }

    // ---------------- Botões ----------------

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarAcaoAsync(Operador op, string acao, CancellationToken ct)
    {
        var partes = acao.Split(':');
        if (partes.Length < 3 || !Guid.TryParse(partes[^1], out var id)) return [RespostaSaida.Texto("Ação inválida.")];

        switch (partes[0], partes[1])
        {
            case ("nf", "ok"):
            {
                var nota = await repo.ObterNotaFiscalAsync(op.OficinaId, id, ct);
                if (nota is null || nota.Status != "pendente") return [RespostaSaida.Texto("Essa nota já foi processada.")];
                await orcamentos.ImportarNotaAsync(op.OficinaId, nota.Fornecedor, nota.Itens, "nota_fiscal", ct);
                await repo.AtualizarStatusNotaFiscalAsync(id, "aplicada", ct);
                return [RespostaSaida.Texto($"✅ {nota.Itens.Count} item(ns) atualizado(s) e dado entrada no estoque.")];
            }
            case ("nf", "x"):
                await repo.AtualizarStatusNotaFiscalAsync(id, "descartada", ct);
                return [RespostaSaida.Texto("Nota descartada.")];
            case ("orc", "g"):
            {
                var r = await orcamentos.GerarPdfClienteAsync(op.OficinaId, id, ct);
                if (r is null) return [RespostaSaida.Texto("Orçamento não encontrado ou cancelado.")];
                var (bytes, orc) = r.Value;
                var nome = $"Orcamento-{orc.Numero}-{Arquivo(orc.ClienteNome)}.pdf";
                return [new RespostaSaida { Documento = bytes, NomeDocumento = nome, TextoHtml = $"📄 <b>Selecionado: PDF do Cliente</b>\nOrçamento #{orc.Numero} pronto para encaminhar ao cliente (status: <b>ENVIADO</b>). Os demais botões acima continuam disponíveis." }];
            }
            case ("orc", "os"):
            {
                var r = await orcamentos.GerarOrdemDeServicoPdfAsync(op.OficinaId, id, ct);
                if (r is null) return [RespostaSaida.Texto("Orçamento não encontrado ou cancelado.")];
                var (bytes, orc) = r.Value;
                var nome = $"OrdemServico-{orc.Numero}-{Arquivo(orc.ClienteNome)}.pdf";
                return [new RespostaSaida { Documento = bytes, NomeDocumento = nome, TextoHtml = $"🔨 <b>Selecionado: Ficha de Corte / OS</b>\nOrdem de Serviço #{orc.Numero} pronta para a oficina." }];
            }
            case ("orc", "m"):
            {
                var orc = await repo.ObterOrcamentoAsync(op.OficinaId, id, ct);
                if (orc is null) return [RespostaSaida.Texto("Orçamento não encontrado.")];
                var of = await repo.ObterOficinaAsync(op.OficinaId, ct);
                var pedidoTexto = Formatacao.GerarPedidoMadeireiraTexto(orc, of);
                return [RespostaSaida.Texto($"📋 <b>Selecionado: Pedido Madeireira (Orçamento #{orc.Numero})</b>\nCopie e envie no WhatsApp:\n\n<pre>{Formatacao.H(pedidoTexto)}</pre>")];
            }
            case ("orc", "st"):
            {
                var partesSub = acao.Split(':');
                if (partesSub.Length == 4 && Guid.TryParse(partesSub[3], out var orcId))
                {
                    var novoStatus = partesSub[2];
                    var (st, aviso) = await orcamentos.AlterarStatusAsync(op.OficinaId, orcId, novoStatus, ct);
                    var msgRetorno = $"✅ <b>Selecionado: {st.ToUpper()}</b>\nStatus do orçamento atualizado para <b>{st.ToUpper()}</b>.";
                    if (!string.IsNullOrWhiteSpace(aviso)) msgRetorno += $"\n\n{aviso}";
                    return [RespostaSaida.Texto(msgRetorno)];
                }
                return [RespostaSaida.Texto("Ação de status inválida.")];
            }
            case ("orc", "x"):
                await repo.AtualizarStatusOrcamentoAsync(id, "cancelado", ct);
                return [RespostaSaida.Texto("Orçamento cancelado.")];
            default:
                return [RespostaSaida.Texto("Ação desconhecida.")];
        }
    }

    // ---------------- Comandos ----------------

    private async Task<IReadOnlyList<RespostaSaida>> ProcessarComandoAsync(Operador op, string texto, CancellationToken ct)
    {
        var partes = texto.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var comando = partes[0].Split('@')[0].ToLowerInvariant();
        var args = partes.Length > 1 ? partes[1] : "";

        switch (comando)
        {
            case "/start" or "/ajuda" or "/help":
                return [RespostaSaida.Texto($"Olá, {Formatacao.H(op.Nome)}! 👋\n\n{Ajuda}")];

            case "/insumos":
            {
                var lista = await repo.ListarInsumosAsync(op.OficinaId, ct);
                if (lista.Count == 0) return [RespostaSaida.Texto("Nenhum insumo cadastrado ainda. Mande a foto de uma nota fiscal.")];
                var sb = new StringBuilder("📋 <b>Insumos</b>\n");
                foreach (var g in lista.GroupBy(i => i.Categoria))
                {
                    sb.AppendLine($"\n<b>{g.Key}</b>");
                    foreach (var i in g)
                        sb.AppendLine($"• {Formatacao.H(i.Nome)}: {Formatacao.Moeda(i.PrecoCusto)}/{i.Unidade}{(i.Padrao ? " ⭐" : "")} <i>({i.AtualizadoEm:dd/MM})</i>");
                }
                return [RespostaSaida.Texto(sb.ToString())];
            }

            case "/preco":
                return [RespostaSaida.Texto(await AjustarPrecoAsync(op, args, ct))];

            case "/config":
                return [RespostaSaida.Texto(await ConfigAsync(op, args, ct))];

            case "/orcamentos":
            {
                var lista = await repo.ListarOrcamentosAsync(op.OficinaId, 10, ct);
                if (lista.Count == 0) return [RespostaSaida.Texto("Nenhum orçamento ainda.")];
                var sb = new StringBuilder("🗂️ <b>Últimos orçamentos</b>\n");
                foreach (var o in lista)
                    sb.AppendLine($"#{o.Numero} {o.CriadoEm.ToOffset(TimeSpan.FromHours(-3)):dd/MM} - {Formatacao.H(o.ClienteNome)} - {Formatacao.Moeda(o.PrecoFinal)} <i>({o.Status})</i>");
                return [RespostaSaida.Texto(sb.ToString())];
            }

            default:
                return [RespostaSaida.Texto(Ajuda)];
        }
    }

    private async Task<string> AjustarPrecoAsync(Operador op, string args, CancellationToken ct)
    {
        var idx = args.LastIndexOf(' ');
        if (idx <= 0 || !TryDecimal(args[(idx + 1)..], out var valor) || valor < 0)
            return "Uso: /preco &lt;parte do nome&gt; &lt;valor&gt;\nEx.: <code>/preco dobradiça 9,90</code>";

        var busca = Normalizador.Normalizar(args[..idx]);
        var lista = await repo.ListarInsumosAsync(op.OficinaId, ct);
        var achados = lista.Where(i => Normalizador.Normalizar(i.Nome).Contains(busca)).ToList();
        if (achados.Count == 0) return $"Nenhum insumo contém \"{Formatacao.H(args[..idx])}\". Veja /insumos.";
        if (achados.Count > 1) return "Mais de um insumo encontrado, seja mais específico:\n" + string.Join("\n", achados.Select(a => "• " + Formatacao.H(a.Nome)));

        var alvo = achados[0];
        await repo.UpsertInsumoAsync(op.OficinaId, new ItemNotaFiscal
        {
            Nome = alvo.Nome, Categoria = alvo.Categoria, Unidade = alvo.Unidade, EspessuraMm = alvo.EspessuraMm, PrecoUnitario = valor, Quantidade = 1,
        }, null, "manual", ct);
        return $"✅ {Formatacao.H(alvo.Nome)}: {Formatacao.Moeda(alvo.PrecoCusto)} → <b>{Formatacao.Moeda(valor)}</b>";
    }

    private async Task<string> ConfigAsync(Operador op, string args, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(args))
        {
            var kv = args.Split(' ', 2, StringSplitOptions.TrimEntries);
            var chave = Normalizador.Normalizar(kv[0]).Replace(" ", "");
            var valor = kv.Length > 1 ? kv[1] : "";
            object? novo;

            if (CamposNumericos.TryGetValue(chave, out var campo))
            {
                if (!TryDecimal(valor, out var d) || d < campo.Min || d > campo.Max)
                    return $"Valor inválido para {chave} (entre {campo.Min} e {campo.Max}).";
                novo = d;
                await repo.AtualizarOficinaAsync(op.OficinaId, new Dictionary<string, object?> { [campo.Coluna] = novo }, ct);
            }
            else if (chave == "meiachapa")
            {
                novo = valor.StartsWith("s", StringComparison.OrdinalIgnoreCase);
                await repo.AtualizarOficinaAsync(op.OficinaId, new Dictionary<string, object?> { ["permitir_meia_chapa"] = novo }, ct);
            }
            else if (CamposTexto.TryGetValue(chave, out var coluna))
            {
                if (valor.Length is 0 or > 500) return "Texto vazio ou longo demais.";
                if (coluna == "logo_url" && !valor.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "A logo precisa ser um link https://";
                await repo.AtualizarOficinaAsync(op.OficinaId, new Dictionary<string, object?> { [coluna] = valor }, ct);
            }
            else return "Campo desconhecido. Use: margem, diaria, taxas, aproveitamento, perdafita, diversos, prazo, validade, meiachapa, nome, contato, pagamento, logo.";
        }

        var of = await repo.ObterOficinaAsync(op.OficinaId, ct);
        return $"""
            ⚙️ <b>Parâmetros de {Formatacao.H(of.Nome)}</b>
            margem: {Formatacao.Num(of.MargemLucroPercentual)}%
            diaria: {Formatacao.Moeda(of.ValorDiariaOficina)}
            taxas: {Formatacao.Num(of.TaxasPercentual)}% (imposto + maquininha)
            aproveitamento: {Formatacao.Num(of.AproveitamentoChapaPct)}% da chapa
            perdafita: {Formatacao.Num(of.PerdaFitaPercentual)}%
            diversos: {Formatacao.Num(of.InsumosDiversosPct)}% (parafusos, cola)
            meiachapa: {(of.PermitirMeiaChapa ? "sim" : "não")}
            prazo: {of.PrazoPadraoDias} dias | validade: {of.ValidadeOrcamentoDias} dias
            contato: {Formatacao.H(of.Contato)}
            pagamento: {Formatacao.H(of.CondicoesPagamento)}

            Alterar: <code>/config margem 35</code>
            """;
    }

    private static bool TryDecimal(string s, out decimal v) =>
        decimal.TryParse(s.Replace("R$", "").Replace("%", "").Trim(), NumberStyles.Number, Formatacao.PtBr, out v);

    private static string Arquivo(string s) =>
        new string(Normalizador.Normalizar(s).Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
}
