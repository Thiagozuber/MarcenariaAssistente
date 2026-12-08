// ================= VISÃO GERAL, ORÇAMENTOS, ESTOQUE, CLIENTES, CAIXA & CONFIG =================

function contarAlertasEstoque(lista) {
    return (lista || []).filter(i => {
        const controlar = i.controlarEstoque !== false && i.controlar_estoque !== false;
        if (!controlar) return false;
        const est = Number(i.quantidadeEstoque ?? 0);
        const min = Number(i.estoqueMinimo ?? 0);
        return est <= 0 || est <= min;
    }).length;
}

function renderizarVisaoGeral() {
    const nome = (usuarioLogadoAtual?.nome || 'Marceneiro').split(' ')[0];
    const hora = new Date().getHours();
    const saudacao = hora < 12 ? 'Bom dia' : (hora < 18 ? 'Boa tarde' : 'Boa noite');
    const saudEl = document.getElementById('visaoSaudacao');
    if (saudEl) saudEl.innerText = `${saudacao}, ${nome} 👋`;

    const ativos = orcamentosCarregados.filter(o => o.status !== 'cancelado');
    const pendentes = ativos.filter(o => o.status === 'rascunho' || o.status === 'enviado').length;
    const subEl = document.getElementById('visaoSubtitulo');
    if (subEl) subEl.innerText = `${ativos.length} orçamento(s) ativo(s) na esteira · ${pendentes} aguardando resposta do cliente.`;

    const valorEsteira = ativos.reduce((acc, o) => acc + Number(o.precoFinal || 0), 0);
    const lucroEsteira = ativos.reduce((acc, o) => acc + Number(o.valorMargem || 0), 0);
    const alertasEstoque = contarAlertasEstoque(insumosCarregados);

    const kpiAtivos = document.getElementById('visaoKpiAtivos');
    const kpiValor = document.getElementById('visaoKpiValor');
    const kpiLucro = document.getElementById('visaoKpiLucro');
    const kpiAlertas = document.getElementById('visaoKpiAlertas');
    if (kpiAtivos) kpiAtivos.innerText = ativos.length;
    if (kpiValor) kpiValor.innerText = formatarMoeda(valorEsteira);
    if (kpiLucro) kpiLucro.innerText = formatarMoeda(lucroEsteira);
    if (kpiAlertas) kpiAlertas.innerText = `${alertasEstoque} ite${alertasEstoque === 1 ? 'm' : 'ns'}`;

    const tbody = document.querySelector('#tabelaVisaoRecentes tbody');
    if (!tbody) return;
    atualizarOnboardingCard();
    const recentes = orcamentosCarregados.slice(0, 6);
    if (recentes.length === 0) {
        tbody.innerHTML = '<tr><td colspan="5" style="text-align:center; color:var(--text-muted); padding:18px;">Nenhum orçamento ainda. Clique em "🎙️ Novo por Áudio" para começar!</td></tr>';
        return;
    }
    const rotulo = { rascunho: 'Rascunho', enviado: 'Enviado', aprovado: 'Aprovado', em_producao: 'Em Produção', pronto: 'Pronto', entregue: 'Entregue', cancelado: 'Cancelado' };
    tbody.innerHTML = recentes.map(o => `
        <tr>
            <td><b>#${o.numero}</b> · ${escapeHtml(o.ambiente || 'Móveis')}</td>
            <td>${escapeHtml(o.clienteNome)}</td>
            <td><b>${formatarMoeda(o.precoFinal)}</b></td>
            <td><span class="badge-primary">${rotulo[o.status] || o.status}</span></td>
            <td style="display:flex; gap:6px; flex-wrap:wrap;">
                <button class="btn-sm btn-outline" onclick="abrirModalCustos('${o.id}')">Abrir</button>
                <button class="btn-sm" style="background:var(--success);" onclick="abrirPreviewPdf('${o.id}', 'cliente')">📄 PDF</button>
            </td>
        </tr>
    `).join('');
}

// ================= ORÇAMENTOS & PRÉVIA DE PDF =================
async function carregarDashboard() {
    try {
        const res = await fetch('/api/web/dashboard');
        if (res.ok) {
            const d = await res.json();
            document.getElementById('dashTotalOrcamentos').innerText = d.totalOrcamentos ?? 0;
            document.getElementById('dashFaturamento').innerText = formatarMoeda(d.faturamentoEstimado);
            document.getElementById('dashLucro').innerText = formatarMoeda(d.lucroEstimado);
        }
        const resOrcs = await fetch('/api/web/orcamentos');
        const orcs = resOrcs.ok ? await resOrcs.json() : [];
        orcamentosCarregados = Array.isArray(orcs) ? orcs : [];
        renderizarTabelaOrcamentos();
        renderizarVisaoGeral();
    } catch (e) { console.error('Erro dashboard:', e); }
}

function renderizarTabelaOrcamentos() {
    const tbody = document.querySelector('#tabelaUltimosOrcamentos tbody');
    if (!tbody) return;
    tbody.innerHTML = '';
    const termo = (document.getElementById('buscaOrcamentos')?.value || '').trim().toLowerCase();
    const filtrados = orcamentosCarregados.filter(o =>
        !termo || String(o.numero).includes(termo) ||
        (o.clienteNome || '').toLowerCase().includes(termo) ||
        (o.ambiente || '').toLowerCase().includes(termo) ||
        (o.status || '').toLowerCase().includes(termo)
    );
    if (filtrados.length === 0) {
        tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--text-muted); padding:20px;">Nenhum orçamento encontrado.</td></tr>';
        return;
    }

    const rotuloStatus = { rascunho: 'Rascunho', enviado: 'Enviado', aprovado: 'Aprovado', em_producao: 'Em Produção', pronto: 'Pronto', entregue: 'Entregue', cancelado: 'Cancelado' };
    filtrados.forEach(o => {
        let badgeClass = 'badge-warning';
        if (o.status === 'aprovado') badgeClass = 'badge-purple';
        else if (o.status === 'em_producao') badgeClass = 'badge-primary';
        else if (o.status === 'pronto' || o.status === 'entregue') badgeClass = 'badge';
        else if (o.status === 'cancelado') badgeClass = 'badge-danger';

        const dt = new Date(o.criadoEm).toLocaleDateString('pt-BR');
        const tr = document.createElement('tr');
        tr.innerHTML = `
            <td><b>#${o.numero}</b></td>
            <td><b>${escapeHtml(o.clienteNome)}</b><br><span style="font-size:11px; color:var(--text-muted);">${escapeHtml(o.ambiente || '')}</span></td>
            <td style="white-space:nowrap;">${dt}</td>
            <td><b>${formatarMoeda(o.precoFinal)}</b><br><span style="font-size:11px; color:var(--success);">Lucro: ${formatarMoeda(o.valorMargem)}</span></td>
            <td><span class="${badgeClass}">${rotuloStatus[o.status] || (o.status || '').toUpperCase()}</span></td>
            <td style="display:flex; gap:6px; flex-wrap:wrap;">
                <button class="btn-sm" style="background:var(--success);" onclick="abrirPreviewPdf('${o.id}', 'cliente')">📄 PDF</button>
                <button class="btn-sm" style="background:#25D366;" onclick="enviarWhatsAppCliente('${o.id}')">💬 WhatsApp</button>
                <button class="btn-sm btn-outline" onclick="abrirModalCustos('${o.id}')">📂 Abrir</button>
            </td>
        `;
        tbody.appendChild(tr);
    });
}

let pdfPreviewBlobUrl = null;

function revogarPreviewPdfBlob() {
    if (pdfPreviewBlobUrl) {
        URL.revokeObjectURL(pdfPreviewBlobUrl);
        pdfPreviewBlobUrl = null;
    }
}

async function abrirPreviewPdf(orcId, tipo = 'cliente') {
    const o = orcamentosCarregados.find(x => x.id === orcId);
    const ehOs = tipo === 'os';
    const urlInline = ehOs ? `/api/web/orcamentos/${orcId}/ordem-servico?inline=true` : `/api/web/pdf/${orcId}?inline=true`;
    const urlDownload = ehOs ? `/api/web/orcamentos/${orcId}/ordem-servico` : `/api/web/pdf/${orcId}`;

    try {
        const res = await fetch(urlInline);
        if (!res.ok) {
            const d = await res.json().catch(() => ({}));
            showToast(d.erro || 'Não foi possível carregar a prévia do PDF.', 'error');
            return;
        }
        const blob = await res.blob();
        revogarPreviewPdfBlob();
        pdfPreviewBlobUrl = URL.createObjectURL(blob);

        document.getElementById('modalPreviewPdfTitulo').innerText = ehOs
            ? `🔨 Prévia da Ficha de Corte / OS ${o ? '#' + o.numero : ''}`
            : `📄 Prévia do Orçamento ${o ? '#' + o.numero + ' — ' + o.clienteNome : ''}`;
        document.getElementById('iframePreviewPdf').src = pdfPreviewBlobUrl;
        document.getElementById('btnDownloadPdfDireto').href = urlDownload;
        const btnWpp = document.getElementById('btnPdfEnviarWhatsApp');
        if (btnWpp) {
            btnWpp.style.display = ehOs ? 'none' : 'inline-flex';
            btnWpp.onclick = () => enviarWhatsAppCliente(orcId);
        }
        abrirModal('modalPreviewPdf');
    } catch (e) {
        console.error('Erro ao abrir prévia PDF:', e);
        showToast('Erro de rede ao carregar a prévia do PDF.', 'error');
    }
}

function fecharPreviewPdf() {
    fecharModal('modalPreviewPdf');
    const iframe = document.getElementById('iframePreviewPdf');
    if (iframe) iframe.src = 'about:blank';
    revogarPreviewPdfBlob();
}

function abrirModalCustos(id) {
    const o = orcamentosCarregados.find(x => x.id === id);
    if (!o) return;
    document.getElementById('modalCustosTitulo').innerText = `🧾 Orçamento #${o.numero} — ${o.clienteNome}`;
    const matsRows = (o.materiais || []).map(m => `
        <tr><td>${escapeHtml(m.item)}</td><td>${Number(m.quantidade).toFixed(2)} ${escapeHtml(m.unidade)}</td><td>${formatarMoeda(m.precoUnitario)}</td><td><b>${formatarMoeda(m.total)}</b></td></tr>
    `).join('');

    document.getElementById('modalCustosBody').innerHTML = `
        <div style="margin-bottom:12px;">
            <label class="field-label">Alterar Status na Esteira:</label>
            <select onchange="alterarStatus('${o.id}', this.value, this)" style="margin:0;">
                <option value="rascunho" ${o.status==='rascunho'?'selected':''}>📝 Rascunho</option>
                <option value="enviado" ${o.status==='enviado'?'selected':''}>📤 Enviado ao Cliente</option>
                <option value="aprovado" ${o.status==='aprovado'?'selected':''}>✅ Aprovado (Baixa Estoque)</option>
                <option value="em_producao" ${o.status==='em_producao'?'selected':''}>🔨 Em Produção</option>
                <option value="pronto" ${o.status==='pronto'?'selected':''}>📦 Pronto</option>
                <option value="entregue" ${o.status==='entregue'?'selected':''}>🚚 Entregue</option>
                <option value="cancelado" ${o.status==='cancelado'?'selected':''}>❌ Cancelado</option>
            </select>
        </div>
        <div class="stats-grid" style="margin-bottom:14px;">
            <div class="stat-card" style="padding:12px;"><div class="stat-label">Materiais</div><div class="stat-value" style="font-size:16px;">${formatarMoeda(o.custoMateriais)}</div></div>
            <div class="stat-card" style="padding:12px;"><div class="stat-label">Mão de Obra</div><div class="stat-value" style="font-size:16px;">${formatarMoeda(o.custoMaoDeObra)}</div></div>
            <div class="stat-card" style="padding:12px;"><div class="stat-label">Lucro Líquido</div><div class="stat-value" style="font-size:16px; color:var(--success);">${formatarMoeda(o.valorMargem)}</div></div>
            <div class="stat-card" style="padding:12px;"><div class="stat-label">Preço Cliente</div><div class="stat-value" style="font-size:16px;">${formatarMoeda(o.precoFinal)}</div></div>
        </div>
        <p style="font-size:12px; color:var(--text-muted); margin-bottom:10px;">
            <b>Custo Total:</b> ${formatarMoeda(o.custoTotal)} | <b>Taxas:</b> ${formatarMoeda(o.valorTaxas)} | <b>Área MDF:</b> ${Number(o.areaMdfM2).toFixed(2)} m² | <b>Fita:</b> ${Number(o.metrosFita).toFixed(2)} m
        </p>
        <div style="overflow-x:auto; margin-bottom:12px;">
            <table><thead><tr><th>Material / Ferragem</th><th>Qtd</th><th>Unit.</th><th>Total</th></tr></thead>
            <tbody>${matsRows || '<tr><td colspan="4">Sem detalhamento</td></tr>'}</tbody></table>
        </div>
        <div class="pre-wrap-box" style="margin-bottom:0; max-height:160px; overflow-y:auto;">${escapeHtml(o.resumoInterno || '')}</div>
        ${o.status === 'rascunho' ? `
        <details style="margin-top:12px; border:1px solid var(--border); border-radius:10px; padding:10px 12px; background:var(--box-bg);">
            <summary style="cursor:pointer; font-weight:700; font-size:13px; color:var(--primary);">✏️ Editar & Recalcular Rascunho</summary>
            <div style="margin-top:10px;">
                <div class="form-row-2">
                    <div><label class="field-label">Cliente:</label><input type="text" id="editOrcCliente" value="${escapeHtml(o.clienteNome || '')}"></div>
                    <div><label class="field-label">Ambiente / Título:</label><input type="text" id="editOrcAmbiente" value="${escapeHtml(o.ambiente || '')}"></div>
                </div>
                <div class="form-row-2">
                    <div><label class="field-label">Prazo entrega (dias):</label><input type="number" id="editOrcPrazo" min="1" max="365" value="${o.prazoEntregaDias ?? ''}"></div>
                    <div><label class="field-label">Dias mão de obra:</label><input type="number" id="editOrcDias" min="0" step="0.5" value="${o.diasTrabalho ?? 0}"></div>
                </div>
                <label class="field-label">Condições de pagamento do orçamento:</label>
                <input type="text" id="editOrcPagamento" value="${escapeHtml(o.condicoesPagamentoPropria || '')}" placeholder="${escapeHtml(o.condicoesPagamento || 'Usar padrão da oficina')}">
                <div class="form-row-2">
                    <div><label class="field-label">Sinal sugerido (%):</label><input type="number" id="editOrcSinal" min="0" max="100" value="${o.sinalPercentual ?? ''}" placeholder="50"></div>
                    <div><label class="field-label">Parcelas sugeridas:</label><input type="number" id="editOrcParcelas" min="1" max="24" value="${o.numeroParcelas ?? ''}" placeholder="1"></div>
                </div>
                <button type="button" class="btn-sm" style="width:100%; background:var(--primary);" onclick="salvarEdicaoRascunho('${o.id}')">💾 Salvar & Recalcular com Catálogo Atual</button>
            </div>
        </details>` : ''}
    `;

    document.getElementById('modalCustosFooter').innerHTML = `
        <button class="btn-sm" style="background:var(--success);" onclick="fecharModal('modalCustosOrcamento'); abrirPreviewPdf('${o.id}', 'cliente')">📄 Prévia PDF</button>
        <button class="btn-sm" style="background:#1E293B;" onclick="fecharModal('modalCustosOrcamento'); abrirPreviewPdf('${o.id}', 'os')">🔨 Prévia OS</button>
        <button class="btn-sm" style="background:#25D366;" onclick="enviarWhatsAppCliente('${o.id}')">💬 WhatsApp</button>
        <button class="btn-sm" style="background:var(--accent);" onclick="copiarPedidoMadeireira('${o.id}')">📋 Madeireira</button>
        <button class="btn-sm btn-outline" onclick="gerarVariacaoOrcamento('${o.id}','economica')">🏷️ -Econ.</button>
        <button class="btn-sm btn-outline" onclick="gerarVariacaoOrcamento('${o.id}','premium')">⭐ +Prem.</button>
        <button class="btn-sm btn-danger-outline" onclick="fecharModal('modalCustosOrcamento'); excluirOrcamento('${o.id}', ${o.numero})">🗑️ Excluir</button>
        <button class="btn-outline btn-sm" onclick="fecharModal('modalCustosOrcamento')">Fechar</button>
    `;
    abrirModal('modalCustosOrcamento');
}

async function salvarEdicaoRascunho(id) {
    const prazoVal = parseInt(document.getElementById('editOrcPrazo')?.value);
    const diasVal = parseFloat(document.getElementById('editOrcDias')?.value);
    const sinalVal = parseFloat(document.getElementById('editOrcSinal')?.value);
    const parcVal = parseInt(document.getElementById('editOrcParcelas')?.value);

    const payload = {
        clienteNome: document.getElementById('editOrcCliente')?.value.trim() || null,
        ambiente: document.getElementById('editOrcAmbiente')?.value.trim() || null,
        prazoEntregaDias: isNaN(prazoVal) ? null : prazoVal,
        diasTrabalho: isNaN(diasVal) ? null : diasVal,
        condicoesPagamento: document.getElementById('editOrcPagamento')?.value.trim() ?? '',
        sinalPercentual: isNaN(sinalVal) ? null : sinalVal,
        numeroParcelas: isNaN(parcVal) ? null : parcVal,
        recalcularComCatalogoAtual: true
    };

    const res = await fetch(`/api/web/orcamentos/${id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
    });
    const d = await res.json().catch(() => ({}));
    if (!res.ok) return showToast(d.erro || 'Erro ao salvar rascunho.', 'error');

    showToast(`Orçamento #${d.numero} recalculado (${formatarMoeda(d.precoFinal)})!`, 'success');
    if (Array.isArray(d.avisos) && d.avisos.length > 0) showToast(d.avisos[0], 'warning');
    await Promise.all([carregarDashboard(), carregarCaixa(), carregarClientes()]);
    abrirModalCustos(id);
}

function enviarWhatsAppCliente(id) {
    const o = orcamentosCarregados.find(x => x.id === id);
    if (!o) return;
    const marca = document.getElementById('cfgNome')?.value || document.getElementById('headerBrandName')?.innerText || 'Marcenaria';
    const prazo = o.prazoEntregaDias || document.getElementById('cfgPrazo')?.value || '20';
    const pag = o.condicoesPagamento || document.getElementById('cfgPagamento')?.value || '50% de entrada e 50% na entrega.';
    const msg = [
        `Olá, ${o.clienteNome}!`,
        '',
        `Segue o resumo do seu *Orçamento #${o.numero}* — *${marca}*:`,
        '',
        `*Projeto:* ${o.ambiente || 'Móveis sob medida'}`,
        `*Valor Total:* ${formatarMoeda(o.precoFinal)}`,
        `*Prazo estimado:* ${prazo} dias`,
        `*Condições de pagamento:* ${pag}`,
        '',
        'Qualquer dúvida ou ajuste, fico à disposição!'
    ].join('\n');

    let foneRaw = o.clienteWhatsapp || '';
    if (!foneRaw && Array.isArray(clientesCarregados)) {
        const cli = clientesCarregados.find(c =>
            (o.clienteId && c.id === o.clienteId) ||
            ((c.nome || '').trim().toLowerCase() === (o.clienteNome || '').trim().toLowerCase())
        );
        if (cli?.whatsapp) foneRaw = cli.whatsapp;
    }
    const fone = foneRaw.replace(/\D/g, '');
    const destino = fone.length >= 10 ? (fone.startsWith('55') ? fone : '55' + fone) : '';
    window.open(`https://wa.me/${destino}?text=${encodeURIComponent(msg)}`, '_blank');
}

async function alterarStatus(id, novoStatus, selectEl = null, forcarSemSaldo = false) {
    const orc = orcamentosCarregados.find(x => x.id === id);
    const statusAnterior = orc?.status;

    const executarAlteracao = async (forcar = forcarSemSaldo) => {
        const res = await fetch(`/api/web/orcamentos/${id}/status`, {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ status: novoStatus, forcarSemSaldo: forcar })
        });
        const d = await res.json().catch(() => ({}));
        if (res.status === 409 && d.codigo === 'SALDO_INSUFICIENTE') {
            const lista = (d.faltantes || []).map(f =>
                `• ${f.nome}: tem ${Number(f.saldoAtual).toFixed(2)} ${f.unidade}, precisa ${Number(f.necessario).toFixed(2)}`
            ).join('\n');
            pedirConfirmacao(
                '⚠️ Saldo Insuficiente no Estoque',
                `Não há saldo suficiente para aprovar o Orçamento #${orc?.numero || ''}:\n\n${lista}\n\nDeseja aprovar mesmo assim (o estoque ficará zerado)?`,
                () => executarAlteracao(true)
            );
            return;
        }
        if (!res.ok) {
            showToast(d.erro || 'Erro ao atualizar status.', 'error');
            return;
        }
        showToast(`Status atualizado para ${String(d.status || novoStatus).toUpperCase()}!`, 'success');
        if (d.aviso) showToast(d.aviso, 'warning');
        fecharModal('modalCustosOrcamento');
        await Promise.all([
            carregarDashboard(),
            carregarInsumos(),
            carregarMovimentacoesEstoque(),
            carregarCaixa(),
            carregarClientes()
        ]);

        if (novoStatus === 'aprovado' && orc) {
            const pctSinal = Number(orc.sinalPercentual) > 0 ? Number(orc.sinalPercentual) : 50;
            const valorSinal = Math.round((Number(orc.precoFinal || 0) * (pctSinal / 100)) * 100) / 100;
            pedirConfirmacao(
                '💵 Lançar Sinal no Caixa?',
                `Orçamento #${orc.numero} (${orc.clienteNome}) aprovado!\nDeseja já registrar a entrada/sinal de ${pctSinal}% (${formatarMoeda(valorSinal)}) no Caixa?`,
                () => abrirCaixaParaOrcamento(orc.id, orc.clienteId || '', orc.numero, orc.clienteNome, valorSinal, 'sinal_orcamento')
            );
        }
    };

    if (!forcarSemSaldo && novoStatus === 'aprovado' && orc && !['aprovado', 'em_producao', 'pronto', 'entregue'].includes(statusAnterior)) {
        const mats = (orc.materiais || []).filter(m => m.unidade !== 'vb').slice(0, 6)
            .map(m => `• ${m.item}: ${Number(m.quantidade).toFixed(2)} ${m.unidade}`).join('\n');
        document.getElementById('modalConfirmTitulo').innerText = '✅ Confirmar Aprovação & Baixa de Estoque';
        document.getElementById('modalConfirmMsg').innerText =
            `Ao aprovar o Orçamento #${orc.numero} (${orc.clienteNome}), os materiais serão baixados automaticamente do estoque:\n\n${mats || '(conforme composição do orçamento)'}\n\nConfirma a aprovação e baixa?`;
        confirmCallback = () => executarAlteracao(false);
        document.getElementById('modalConfirmBtn').onclick = async () => {
            fecharModal('modalConfirmar');
            if (confirmCallback) await confirmCallback();
        };
        if (selectEl) selectEl.value = statusAnterior;
        abrirModal('modalConfirmar');
        return;
    }
    await executarAlteracao(forcarSemSaldo);
}

async function gerarVariacaoOrcamento(id, tipo) {
    const res = await fetch(`/api/web/orcamentos/${id}/variacao`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tipo })
    });
    const d = await res.json();
    if (d.numero) {
        showToast(`Variação #${d.numero} criada (${formatarMoeda(d.precoFinal)})`, 'success');
        await carregarDashboard();
    }
}

function excluirOrcamento(id, numero) {
    pedirConfirmacao('Excluir Orçamento', `Tem certeza que deseja excluir permanentemente o Orçamento #${numero}?`, async () => {
        const res = await fetch(`/api/web/orcamentos/${id}`, { method: 'DELETE' });
        if (!res.ok) {
            const d = await res.json().catch(() => ({}));
            return showToast(d.erro || 'Erro ao excluir orçamento.', 'error');
        }
        showToast(`Orçamento #${numero} excluído.`, 'success');
        await Promise.all([carregarDashboard(), carregarCaixa(), carregarClientes()]);
    });
}

async function copiarPedidoMadeireira(orcId) {
    const res = await fetch(`/api/web/orcamentos/${orcId}/madeireira`);
    const d = await res.json();
    if (d.texto) {
        await navigator.clipboard.writeText(d.texto);
        showToast('📋 Lista de compras copiada!', 'success');
    }
}

// ================= ESTOQUE, MESCLAGEM & MOVIMENTAÇÕES =================
async function carregarInsumos() {
    try {
        const res = await fetch('/api/web/insumos');
        const dados = await res.json();
        insumosCarregados = Array.isArray(dados) ? dados : [];
        atualizarSelectFiltroMovimentacoes();
        renderizarTabelaInsumos();
        renderizarVisaoGeral();
    } catch (e) { console.error('Erro insumos:', e); }
}

function atualizarSelectFiltroMovimentacoes() {
    const sel = document.getElementById('filtroMovInsumo');
    if (!sel) return;
    const atual = sel.value;
    sel.innerHTML = '<option value="">Todos os insumos</option>' +
        insumosCarregados.map(i => `<option value="${escapeHtml(i.id)}">${escapeHtml(i.nome)}</option>`).join('');
    if (atual) sel.value = atual;
}

async function carregarMovimentacoesEstoque(insumoIdOverride = null) {
    const tbody = document.querySelector('#tabelaMovimentacoesEstoque tbody');
    const sel = document.getElementById('filtroMovInsumo');
    if (!tbody) return;
    if (insumoIdOverride !== null && sel) sel.value = insumoIdOverride;
    const insumoId = sel ? sel.value : '';
    try {
        const url = insumoId ? `/api/web/estoque/movimentacoes?insumoId=${encodeURIComponent(insumoId)}&limite=80` : '/api/web/estoque/movimentacoes?limite=80';
        const res = await fetch(url);
        if (!res.ok) return;
        const lista = await res.json();
        if (!Array.isArray(lista) || lista.length === 0) {
            tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--text-muted); padding:16px;">Nenhuma movimentação registrada ainda.</td></tr>';
            return;
        }
        const rotuloTipo = { entrada: '<span class="badge">📥 Entrada</span>', saida_projeto: '<span class="badge-danger">📤 Saída</span>', ajuste_manual: '<span class="badge-primary">🔧 Ajuste</span>', estorno: '<span class="badge-warning">↩️ Estorno</span>' };
        tbody.innerHTML = lista.map(m => {
            const dt = m.registradoEm ? new Date(m.registradoEm).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' }) : '—';
            const orcRef = m.orcamentoNumero ? ` <span class="badge-purple">#${m.orcamentoNumero} (${escapeHtml(m.orcamentoCliente || '')})</span>` : '';
            return `<tr><td style="white-space:nowrap;">${dt}</td><td><b>${escapeHtml(m.insumoNome)}</b></td><td>${rotuloTipo[m.tipo] || escapeHtml(m.tipo)}</td><td><b>${Number(m.quantidade).toFixed(2)}</b> ${escapeHtml(m.insumoUnidade)}</td><td>${Number(m.quantidadeAnterior).toFixed(2)} → <b>${Number(m.quantidadeAtual).toFixed(2)}</b></td><td>${escapeHtml(m.motivo || '—')}${orcRef}</td></tr>`;
        }).join('');
    } catch (e) { console.error('Erro movimentações:', e); }
}

function renderizarTabelaInsumos() {
    const tbody = document.querySelector('#tabelaInsumos tbody');
    if (!tbody) return;
    tbody.innerHTML = '';
    const termo = (document.getElementById('buscaInsumos')?.value || '').trim().toLowerCase();
    const filtrados = insumosCarregados.filter(i => !termo || (i.nome || '').toLowerCase().includes(termo) || (i.categoria || '').toLowerCase().includes(termo));
    const alertas = contarAlertasEstoque(insumosCarregados);
    const alertEl = document.getElementById('dashAlertasEstoque');
    if (alertEl) alertEl.innerText = alertas;

    if (filtrados.length === 0) {
        tbody.innerHTML = '<tr><td colspan="7" style="text-align:center;">Nenhum insumo encontrado.</td></tr>';
        return;
    }

    filtrados.forEach(i => {
        const preco = Number(i.precoCusto ?? 0), estoque = Number(i.quantidadeEstoque ?? 0), minimo = Number(i.estoqueMinimo ?? 0);
        const controlar = i.controlarEstoque !== false && i.controlar_estoque !== false;
        let statusBadge = '<span class="badge">✅ OK</span>';
        if (!controlar) statusBadge = '<span class="badge-primary">📋 SOB DEMANDA</span>';
        else if (estoque <= 0) statusBadge = '<span class="badge-danger">🚨 ZERADO</span>';
        else if (estoque <= minimo) statusBadge = '<span class="badge-warning">⚠️ BAIXO</span>';

        const tr = document.createElement('tr');
        tr.innerHTML = `
            <td><b>${escapeHtml(i.nome)}</b></td>
            <td><span class="badge-primary">${escapeHtml(i.categoria)}</span></td>
            <td><b>${formatarMoeda(preco)}</b> / ${escapeHtml(i.unidade)}</td>
            <td><b>${estoque.toFixed(1)} ${escapeHtml(i.unidade)}</b></td>
            <td>${minimo.toFixed(1)} ${escapeHtml(i.unidade)}</td>
            <td>${statusBadge}</td>
            <td style="display:flex; gap:4px; flex-wrap:wrap;">
                <button class="btn-outline btn-sm" onclick="prepararEdicaoInsumo('${i.id}')">✏️</button>
                <button class="btn-outline btn-sm" onclick="abrirModalAjuste('${i.id}', 'entrada')">+Entr.</button>
                <button class="btn-outline btn-sm" onclick="abrirModalAjuste('${i.id}', 'saida')">-Saída</button>
                <button class="btn-outline btn-sm" title="Mesclar duplicado" onclick="abrirModalMesclar('${i.id}')">🔀</button>
                <button class="btn-outline btn-sm" title="Histórico" onclick="carregarMovimentacoesEstoque('${i.id}')">📜</button>
                <button class="btn-danger-outline btn-sm" onclick="excluirInsumo('${i.id}', '${escapeHtml(i.nome).replace(/'/g, "\\'")}')">🗑️</button>
            </td>
        `;
        tbody.appendChild(tr);
    });
}

function abrirModalMesclar(principalId) {
    const principal = insumosCarregados.find(x => x.id === principalId);
    if (!principal) return;
    const outros = insumosCarregados.filter(x => x.id !== principalId);
    if (outros.length === 0) return showToast('Não há outros insumos para mesclar.', 'warning');
    document.getElementById('mesclarPrincipalId').value = principal.id;
    document.getElementById('mesclarPrincipalInfo').innerHTML = `Item principal (será mantido): <b>${escapeHtml(principal.nome)}</b> — Saldo: <b>${Number(principal.quantidadeEstoque ?? 0).toFixed(1)} ${escapeHtml(principal.unidade)}</b>`;
    document.getElementById('mesclarDuplicadoSelect').innerHTML = outros
        .sort((a, b) => (a.categoria === principal.categoria ? -1 : 1) - (b.categoria === principal.categoria ? -1 : 1))
        .map(o => `<option value="${escapeHtml(o.id)}">${escapeHtml(o.nome)} (${escapeHtml(o.categoria)} · saldo ${Number(o.quantidadeEstoque ?? 0).toFixed(1)} · ${formatarMoeda(o.precoCusto ?? 0)})</option>`)
        .join('');
    abrirModal('modalMesclarInsumo');
}

async function confirmarMesclagemInsumo() {
    const principalId = document.getElementById('mesclarPrincipalId').value;
    const duplicadoId = document.getElementById('mesclarDuplicadoSelect').value;
    const res = await fetch('/api/web/insumos/mesclar', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ principalId, duplicadoId })
    });
    const d = await res.json().catch(() => ({}));
    if (res.ok) {
        fecharModal('modalMesclarInsumo');
        showToast(d.mensagem || 'Insumos mesclados!', 'success');
        await carregarInsumos();
        await carregarMovimentacoesEstoque();
    } else showToast(d.erro || 'Erro ao mesclar insumos.', 'error');
}

function prepararEdicaoInsumo(id) {
    const i = insumosCarregados.find(x => x.id === id);
    if (!i) return;
    document.getElementById('insumoEditId').value = i.id;
    document.getElementById('insumoNome').value = i.nome;
    document.getElementById('insumoCategoria').value = i.categoria;
    document.getElementById('insumoUnidade').value = i.unidade;
    document.getElementById('insumoPreco').value = Number(i.precoCusto ?? 0);
    document.getElementById('insumoQtdEstoque').value = Number(i.quantidadeEstoque ?? 0);
    document.getElementById('insumoMinimo').value = Number(i.estoqueMinimo ?? 0);
    document.getElementById('insumoControlarEstoque').checked = (i.controlarEstoque !== false && i.controlar_estoque !== false);
    document.getElementById('tituloFormInsumo').innerText = '✏️ Editando Insumo';
    document.getElementById('btnCancelarEdicaoInsumo').style.display = 'inline-flex';
    window.scrollTo({ top: 0, behavior: 'smooth' });
}

function limparFormInsumo() {
    document.getElementById('insumoEditId').value = '';
    document.getElementById('insumoNome').value = '';
    document.getElementById('insumoPreco').value = '';
    document.getElementById('insumoQtdEstoque').value = '';
    document.getElementById('insumoMinimo').value = '';
    document.getElementById('insumoControlarEstoque').checked = true;
    document.getElementById('tituloFormInsumo').innerText = '➕ Cadastrar / Editar Insumo';
    document.getElementById('btnCancelarEdicaoInsumo').style.display = 'none';
}

async function salvarInsumoCrud(confirmarDuplicado = false) {
    const id = document.getElementById('insumoEditId').value;
    const nome = document.getElementById('insumoNome').value.trim();
    const categoria = document.getElementById('insumoCategoria').value;
    const unidade = document.getElementById('insumoUnidade').value;
    const preco = parseFloat(document.getElementById('insumoPreco').value);
    const estoque = parseFloat(document.getElementById('insumoQtdEstoque').value) || 0;
    const minimo = parseFloat(document.getElementById('insumoMinimo').value) || 0;
    const controlarEstoque = document.getElementById('insumoControlarEstoque').checked;

    if (!nome || isNaN(preco) || preco <= 0) return showToast('Preencha o nome e um preço de custo válido.', 'warning');

    if (id) {
        await fetch(`/api/web/insumos/${id}`, {
            method: 'PUT', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ nome, categoria, unidade, precoCusto: preco, quantidadeEstoque: estoque, estoqueMinimo: minimo, controlarEstoque })
        });
        showToast('Insumo atualizado!', 'success');
    } else {
        const res = await fetch('/api/web/insumos', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ nome, categoria, unidade, precoCusto: preco, controlarEstoque, confirmarDuplicado })
        });
        const d = await res.json().catch(() => ({}));
        if (res.status === 409 && Array.isArray(d.similares)) {
            const nomes = d.similares.map(s => `• ${s.nome} (${formatarMoeda(s.precoCusto)})`).join('\n');
            pedirConfirmacao('Possível Insumo Duplicado', `${d.erro}\n\nSimilares:\n${nomes}\n\nCadastrar mesmo assim?`, () => salvarInsumoCrud(true));
            return;
        }
        if (!res.ok) return showToast(d.erro || 'Erro ao cadastrar insumo.', 'error');
        if (d.id) {
            await fetch(`/api/web/insumos/${d.id}/estoque`, {
                method: 'POST', headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ quantidade: estoque, minimo, controlarEstoque, registrarEntradaInicial: estoque > 0 })
            });
        }
        showToast('Insumo cadastrado!', 'success');
    }
    limparFormInsumo();
    await Promise.all([carregarInsumos(), carregarMovimentacoesEstoque()]);
}

function abrirModalAjuste(id, tipo) {
    const i = insumosCarregados.find(x => x.id === id);
    if (!i) return;
    document.getElementById('ajusteInsumoId').value = id;
    document.getElementById('ajusteTipo').value = tipo;
    document.getElementById('modalAjusteTitulo').innerText = tipo === 'entrada' ? '📥 Entrada no Estoque' : '📤 Saída do Estoque';
    document.getElementById('ajusteInsumoNome').innerHTML = `Material: <b>${escapeHtml(i.nome)}</b> (Saldo atual: <b>${Number(i.quantidadeEstoque).toFixed(1)} ${escapeHtml(i.unidade)}</b>)`;
    document.getElementById('ajusteQtd').value = '1';
    document.getElementById('ajusteMotivo').value = '';
    abrirModal('modalAjusteEstoque');
}

async function confirmarAjusteEstoque() {
    const id = document.getElementById('ajusteInsumoId').value;
    const tipo = document.getElementById('ajusteTipo').value;
    const qtd = parseFloat(document.getElementById('ajusteQtd').value);
    const motivo = document.getElementById('ajusteMotivo').value.trim() || `Ajuste manual (${tipo})`;
    if (isNaN(qtd) || qtd <= 0) return showToast('Informe uma quantidade maior que zero.', 'warning');
    await fetch(`/api/web/insumos/${id}/ajuste`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tipo, quantidade: qtd, motivo })
    });
    fecharModal('modalAjusteEstoque');
    showToast(tipo === 'entrada' ? `+${qtd} adicionado!` : `-${qtd} baixado!`, 'success');
    await Promise.all([carregarInsumos(), carregarMovimentacoesEstoque()]);
}

function excluirInsumo(id, nome) {
    pedirConfirmacao('Excluir Insumo', `Deseja remover "${nome}"?`, async () => {
        const res = await fetch(`/api/web/insumos/${id}`, { method: 'DELETE' });
        if (!res.ok) {
            const d = await res.json().catch(() => ({}));
            return showToast(d.erro || 'Erro ao excluir insumo.', 'error');
        }
        showToast('Insumo excluído.', 'success');
        await Promise.all([carregarInsumos(), carregarMovimentacoesEstoque()]);
    });
}

// ================= CLIENTES & CAIXA =================
async function carregarClientes() {
    try {
        const res = await fetch('/api/web/clientes');
        if (!res.ok) return;
        const dados = await res.json();
        clientesCarregados = Array.isArray(dados) ? dados : [];
        renderizarTabelaClientes();
    } catch (e) { console.error('Erro clientes:', e); }
}

function renderizarTabelaClientes() {
    const tbody = document.querySelector('#tabelaClientes tbody');
    if (!tbody) return;
    const termo = (document.getElementById('buscaClientes')?.value || '').trim().toLowerCase();
    const filtrados = clientesCarregados.filter(c =>
        !termo || (c.nome || '').toLowerCase().includes(termo) || (c.whatsapp || '').toLowerCase().includes(termo) || (c.endereco || '').toLowerCase().includes(termo)
    );
    if (filtrados.length === 0) {
        tbody.innerHTML = '<tr><td colspan="6" style="text-align:center; color:var(--text-muted); padding:18px;">Nenhum cliente cadastrado ainda.</td></tr>';
        return;
    }
    tbody.innerHTML = filtrados.map(c => {
        const falta = Number(c.faltaReceber || 0);
        const fone = (c.whatsapp || '').replace(/\D/g, '');
        const wppBtn = fone.length >= 10 ? `<a href="https://wa.me/${fone.startsWith('55') ? fone : '55' + fone}" target="_blank" style="text-decoration:none;"><button class="btn-sm" style="background:#25D366;">💬</button></a>` : '';
        return `<tr>
            <td><b>${escapeHtml(c.nome)}</b><br><span style="font-size:11px; color:var(--text-muted);">${escapeHtml(c.whatsapp || 'Sem WhatsApp')}${c.endereco ? ' · ' + escapeHtml(c.endereco) : ''}</span></td>
            <td>${c.totalOrcamentos} (${c.totalAprovados} aprov.)</td>
            <td>${formatarMoeda(c.valorAprovado)}</td>
            <td style="color:var(--success);">${formatarMoeda(c.valorRecebido)}</td>
            <td><b style="color:${falta > 0 ? 'var(--warning)' : 'var(--success)'};">${formatarMoeda(falta)}</b></td>
            <td style="display:flex; gap:4px; flex-wrap:wrap;">
                <button class="btn-sm btn-outline" onclick="abrirHistoricoCliente('${c.id}')">📋 Histórico</button>
                ${wppBtn}
                <button class="btn-sm btn-outline" onclick="prepararEdicaoCliente('${c.id}')">✏️</button>
                <button class="btn-sm btn-danger-outline" onclick="excluirCliente('${c.id}', '${escapeHtml(c.nome).replace(/'/g, "\\'")}')">🗑️</button>
            </td>
        </tr>`;
    }).join('');
}

function prepararEdicaoCliente(id) {
    const c = clientesCarregados.find(x => x.id === id);
    if (!c) return;
    document.getElementById('clienteEditId').value = c.id;
    document.getElementById('clienteNomeInput').value = c.nome || '';
    document.getElementById('clienteWhatsappInput').value = c.whatsapp || '';
    document.getElementById('clienteEmailInput').value = c.email || '';
    document.getElementById('clienteEnderecoInput').value = c.endereco || '';
    document.getElementById('clienteObsInput').value = c.observacoes || '';
    document.getElementById('tituloFormCliente').innerText = '✏️ Editando Cliente';
    document.getElementById('btnCancelarEdicaoCliente').style.display = 'inline-flex';
}

function limparFormCliente() {
    ['clienteEditId','clienteNomeInput','clienteWhatsappInput','clienteEmailInput','clienteEnderecoInput','clienteObsInput'].forEach(id => {
        const el = document.getElementById(id);
        if (el) el.value = '';
    });
    document.getElementById('tituloFormCliente').innerText = '➕ Cadastrar / Editar Cliente';
    document.getElementById('btnCancelarEdicaoCliente').style.display = 'none';
}

async function salvarClienteCrud() {
    const id = document.getElementById('clienteEditId').value;
    const payload = {
        nome: document.getElementById('clienteNomeInput').value.trim(),
        whatsapp: document.getElementById('clienteWhatsappInput').value.trim(),
        email: document.getElementById('clienteEmailInput').value.trim(),
        endereco: document.getElementById('clienteEnderecoInput').value.trim(),
        observacoes: document.getElementById('clienteObsInput').value.trim()
    };
    if (!payload.nome) return showToast('Informe o nome do cliente.', 'warning');
    const res = await fetch(id ? `/api/web/clientes/${id}` : '/api/web/clientes', {
        method: id ? 'PUT' : 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
    });
    const d = await res.json().catch(() => ({}));
    if (!res.ok) return showToast(d.erro || 'Erro ao salvar cliente.', 'error');
    showToast(id ? 'Cliente atualizado!' : 'Cliente cadastrado!', 'success');
    limparFormCliente();
    await carregarClientes();
}

function excluirCliente(id, nome) {
    pedirConfirmacao('Excluir Cliente', `Deseja remover "${nome}"?`, async () => {
        await fetch(`/api/web/clientes/${id}`, { method: 'DELETE' });
        showToast('Cliente excluído.', 'success');
        carregarClientes();
    });
}

async function abrirHistoricoCliente(id) {
    const res = await fetch(`/api/web/clientes/${id}/historico`);
    if (!res.ok) return showToast('Erro ao carregar histórico.', 'error');
    const d = await res.json();
    const cli = d.cliente || {};
    document.getElementById('modalHistClienteTitulo').innerText = `👤 ${cli.nome || 'Cliente'} — Histórico`;
    const orcsHtml = (d.orcamentos || []).map(o => `<tr>
        <td><b>#${o.numero}</b></td><td>${escapeHtml(o.ambiente)}</td><td><span class="badge-primary">${escapeHtml(o.status)}</span></td>
        <td>${formatarMoeda(o.precoFinal)}</td>
        <td style="color:var(--success);">${formatarMoeda(o.valorRecebido)}</td>
        <td><b>${formatarMoeda(o.faltaReceber)}</b></td>
        <td>${o.faltaReceber > 0 ? `<button class="btn-sm" onclick="fecharModal('modalHistoricoCliente'); abrirCaixaParaOrcamento('${o.id}','${cli.id}',${o.numero},'${escapeHtml(cli.nome).replace(/'/g, "\\'")}',${o.faltaReceber},'parcela_orcamento')">💵 Receber</button>` : '✅ Quitado'}</td>
    </tr>`).join('');
    const pagsHtml = (d.pagamentos || []).map(p => `<tr>
        <td>${p.dataMovimentacao}</td><td>${escapeHtml(p.descricao)}</td><td>${escapeHtml(p.formaPagamento)}</td>
        <td style="color:${p.tipo === 'entrada' ? 'var(--success)' : 'var(--danger)'};"><b>${formatarMoeda(p.valor)}</b></td>
    </tr>`).join('');
    document.getElementById('modalHistClienteBody').innerHTML = `
        <p style="font-size:12.5px; color:var(--text-muted); margin-bottom:12px;"><b>WhatsApp:</b> ${escapeHtml(cli.whatsapp || '—')} | <b>E-mail:</b> ${escapeHtml(cli.email || '—')} | <b>Endereço:</b> ${escapeHtml(cli.endereco || '—')}</p>
        <h4 style="font-size:13.5px; margin-bottom:6px;">📐 Orçamentos</h4>
        <div style="overflow-x:auto; margin-bottom:14px;"><table><thead><tr><th>#</th><th>Ambiente</th><th>Status</th><th>Total</th><th>Recebido</th><th>Falta</th><th></th></tr></thead><tbody>${orcsHtml || '<tr><td colspan="7" style="text-align:center;">Sem orçamentos.</td></tr>'}</tbody></table></div>
        <h4 style="font-size:13.5px; margin-bottom:6px;">💵 Pagamentos</h4>
        <div style="overflow-x:auto;"><table><thead><tr><th>Data</th><th>Descrição</th><th>Forma</th><th>Valor</th></tr></thead><tbody>${pagsHtml || '<tr><td colspan="4" style="text-align:center;">Sem pagamentos.</td></tr>'}</tbody></table></div>
    `;
    abrirModal('modalHistoricoCliente');
}

function abrirCaixaParaOrcamento(orcamentoId, clienteId, numero, clienteNome, valor, categoria) {
    switchTab('caixa');
    document.getElementById('caixaTipoInput').value = 'entrada';
    document.getElementById('caixaValorInput').value = Number(valor || 0).toFixed(2);
    document.getElementById('caixaCategoriaInput').value = categoria || 'parcela_orcamento';
    document.getElementById('caixaClienteIdInput').value = clienteId || '';
    const sel = document.getElementById('caixaOrcamentoSelect');
    if (sel) sel.value = orcamentoId || '';
    document.getElementById('caixaDescInput').value = `${categoria === 'sinal_orcamento' ? 'Sinal' : 'Pagamento'} Orçamento #${numero} - ${clienteNome}`;
    document.getElementById('caixaValorInput').focus();
}

async function carregarCaixa() {
    const mesInput = document.getElementById('caixaMesFiltro');
    const dataInput = document.getElementById('caixaDataInput');
    if (dataInput && !dataInput.value) dataInput.value = new Date().toISOString().slice(0, 10);
    if (mesInput && !mesInput.value) mesInput.value = new Date().toISOString().slice(0, 7);
    const mes = mesInput ? mesInput.value : '';
    const tipo = document.getElementById('caixaTipoFiltro')?.value || '';
    try {
        const res = await fetch(`/api/web/caixa?mes=${encodeURIComponent(mes)}&tipo=${encodeURIComponent(tipo)}`);
        if (!res.ok) return;
        const d = await res.json();
        const r = d.resumoMes || {};
        document.getElementById('caixaKpiEntradas').innerText = formatarMoeda(r.entradas);
        document.getElementById('caixaKpiSaidas').innerText = formatarMoeda(r.saidas);
        document.getElementById('caixaKpiSaldo').innerText = formatarMoeda(r.saldo);
        document.getElementById('caixaKpiAReceber').innerText = formatarMoeda(r.totalAReceber);

        const selOrc = document.getElementById('caixaOrcamentoSelect');
        if (selOrc) {
            const atual = selOrc.value;
            selOrc.innerHTML = '<option value="">Sem vínculo</option>' +
                orcamentosCarregados.filter(o => o.status !== 'cancelado').map(o => `<option value="${o.id}">#${o.numero} - ${escapeHtml(o.clienteNome)} (${formatarMoeda(o.precoFinal)})</option>`).join('');
            if (atual) selOrc.value = atual;
        }
        const tbRec = document.querySelector('#tabelaAReceber tbody');
        if (tbRec) {
            const aReceber = d.aReceberPorOrcamento || [];
            tbRec.innerHTML = aReceber.length === 0
                ? '<tr><td colspan="5" style="text-align:center; color:var(--text-muted);">Nenhum orçamento aprovado pendente.</td></tr>'
                : aReceber.map(x => `<tr>
                    <td><b>#${x.numero}</b> ${escapeHtml(x.clienteNome)}<br><span style="font-size:11px; color:var(--text-muted);">${escapeHtml(x.ambiente)}</span></td>
                    <td>${formatarMoeda(x.valorTotal)}</td>
                    <td style="color:var(--success);">${formatarMoeda(x.valorRecebido)}</td>
                    <td><b style="color:${x.faltaReceber > 0 ? 'var(--warning)' : 'var(--success)'};">${formatarMoeda(x.faltaReceber)}</b></td>
                    <td>${x.faltaReceber > 0 ? `<button class="btn-sm" onclick="abrirCaixaParaOrcamento('${x.orcamentoId}','${x.clienteId || ''}',${x.numero},'${escapeHtml(x.clienteNome).replace(/'/g, "\\'")}',${x.faltaReceber},'parcela_orcamento')">💵 Receber</button>` : '<span class="badge">Quitado</span>'}</td>
                </tr>`).join('');
        }
        const tbMov = document.querySelector('#tabelaCaixaMovs tbody');
        if (tbMov) {
            const movs = d.movimentacoes || [];
            tbMov.innerHTML = movs.length === 0
                ? '<tr><td colspan="5" style="text-align:center; color:var(--text-muted);">Nenhuma movimentação neste mês.</td></tr>'
                : movs.map(m => {
                    const jaTemNum = m.orcamentoNumero && String(m.descricao || '').includes('#' + m.orcamentoNumero);
                    const badgeNum = (m.orcamentoNumero && !jaTemNum) ? ` <span class="badge-purple">#${m.orcamentoNumero}</span>` : '';
                    return `<tr>
                        <td style="white-space:nowrap;">${m.dataMovimentacao}</td>
                        <td><b>${escapeHtml(m.descricao)}</b>${badgeNum}</td>
                        <td><span class="badge-primary">${escapeHtml(m.formaPagamento)}</span></td>
                        <td style="color:${m.tipo === 'entrada' ? 'var(--success)' : 'var(--danger)'};"><b>${m.tipo === 'entrada' ? '+' : '-'} ${formatarMoeda(m.valor)}</b></td>
                        <td><button class="btn-sm btn-danger-outline" onclick="excluirMovimentacaoCaixa('${m.id}')">🗑️</button></td>
                    </tr>`;
                }).join('');
        }
    } catch (e) { console.error('Erro caixa:', e); }
}

async function salvarLancamentoCaixa() {
    const parcelas = Math.max(1, Math.min(24, parseInt(document.getElementById('caixaParcelasInput')?.value) || 1));
    const payload = {
        tipo: document.getElementById('caixaTipoInput').value,
        valor: parseFloat(document.getElementById('caixaValorInput').value),
        categoria: document.getElementById('caixaCategoriaInput').value,
        formaPagamento: document.getElementById('caixaFormaInput').value,
        orcamentoId: document.getElementById('caixaOrcamentoSelect').value || null,
        clienteId: document.getElementById('caixaClienteIdInput').value || null,
        dataMovimentacao: document.getElementById('caixaDataInput').value || null,
        parcelas,
        descricao: document.getElementById('caixaDescInput').value.trim()
    };
    if (!payload.descricao || isNaN(payload.valor) || payload.valor <= 0) return showToast('Informe descrição e valor > 0.', 'warning');
    const res = await fetch('/api/web/caixa', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
    });
    const d = await res.json().catch(() => ({}));
    if (!res.ok) return showToast(d.erro || 'Erro ao lançar.', 'error');
    showToast(parcelas > 1 ? `✅ ${parcelas} parcelas registradas no Caixa!` : '✅ Lançamento registrado no Caixa!', 'success');
    document.getElementById('caixaValorInput').value = '';
    document.getElementById('caixaDescInput').value = '';
    document.getElementById('caixaClienteIdInput').value = '';
    if (document.getElementById('caixaParcelasInput')) document.getElementById('caixaParcelasInput').value = '1';
    await Promise.all([carregarCaixa(), carregarClientes(), carregarDashboard()]);
}

function excluirMovimentacaoCaixa(id) {
    pedirConfirmacao('Excluir Lançamento', 'Deseja excluir esta movimentação?', async () => {
        await fetch(`/api/web/caixa/${id}`, { method: 'DELETE' });
        showToast('Movimentação removida.', 'success');
        await Promise.all([carregarCaixa(), carregarClientes(), carregarDashboard()]);
    });
}

// ================= PADRÕES & CONFIGURAÇÕES =================
async function carregarPadroesCrud() {
    const container = document.getElementById('listaPadroesContainer');
    if (!container) return;
    try {
        const res = await fetch('/api/web/padroes');
        const padroes = await res.json();
        padroesCarregados = Array.isArray(padroes) ? padroes : [];
        if (padroesCarregados.length === 0) {
            container.innerHTML = '<p style="text-align:center; color:var(--text-muted); padding:20px;">Nenhum padrão cadastrado.</p>';
            return;
        }
        container.innerHTML = padroesCarregados.map(p => `
            <div class="padrao-card">
                <div class="padrao-header">
                    <div><b style="font-size:14px; color:var(--primary);">${escapeHtml(p.titulo)}</b> <span class="badge-primary">${escapeHtml(p.categoria)}</span></div>
                    <label style="font-size:12px; display:flex; align-items:center; gap:5px; cursor:pointer;"><input type="checkbox" ${p.ativo ? 'checked' : ''} onchange="toggleAtivoPadrao('${p.id}', this.checked)" style="width:auto; margin:0;"><b>Ativo na IA</b></label>
                </div>
                <div class="padrao-conteudo">${escapeHtml(p.conteudo)}</div>
                <div class="padrao-actions">
                    <button class="btn-outline btn-sm" onclick="prepararEdicaoPadrao('${p.id}')">✏️ Editar</button>
                    <button class="btn-danger-outline btn-sm" onclick="excluirPadrao('${p.id}', '${escapeHtml(p.titulo).replace(/'/g, "\\'")}')">🗑️ Excluir</button>
                </div>
            </div>
        `).join('');
    } catch (e) { console.error('Erro padrões:', e); }
}

function abrirModalPadrao() {
    document.getElementById('editPadraoId').value = '';
    document.getElementById('padraoInputTitulo').value = '';
    document.getElementById('padraoInputConteudo').value = '';
    document.getElementById('padraoInputAtivo').checked = true;
    document.getElementById('formPadraoTitulo').innerText = '➕ Cadastrar Novo Padrão';
    document.getElementById('formPadraoContainer').style.display = 'block';
}
function fecharModalPadrao() { document.getElementById('formPadraoContainer').style.display = 'none'; }

function prepararEdicaoPadrao(id) {
    const p = padroesCarregados.find(x => x.id === id);
    if (!p) return;
    document.getElementById('editPadraoId').value = p.id;
    document.getElementById('padraoInputTitulo').value = p.titulo;
    document.getElementById('padraoInputCategoria').value = p.categoria;
    document.getElementById('padraoInputConteudo').value = p.conteudo;
    document.getElementById('padraoInputAtivo').checked = p.ativo;
    document.getElementById('formPadraoTitulo').innerText = '✏️ Editar Padrão da Oficina';
    document.getElementById('formPadraoContainer').style.display = 'block';
}

async function salvarPadraoCrud(confirmarDuplicado = false) {
    const id = document.getElementById('editPadraoId').value;
    const titulo = document.getElementById('padraoInputTitulo').value.trim();
    const categoria = document.getElementById('padraoInputCategoria').value;
    const conteudo = document.getElementById('padraoInputConteudo').value.trim();
    const ativo = document.getElementById('padraoInputAtivo').checked;
    if (!titulo || !conteudo) return showToast('Título e conteúdo são obrigatórios.', 'warning');

    const res = await fetch(id ? `/api/web/padroes/${id}` : '/api/web/padroes', {
        method: id ? 'PUT' : 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ titulo, categoria, conteudo, ativo, confirmarDuplicado })
    });
    const d = await res.json().catch(() => ({}));
    if (res.status === 409 && Array.isArray(d.similares)) {
        pedirConfirmacao('Padrão Parecido', `${d.erro}\n\n• ${d.similares.map(s => s.titulo).join('\n• ')}\n\nCriar mesmo assim?`, () => salvarPadraoCrud(true));
        return;
    }
    if (!res.ok) return showToast(d.erro || 'Erro ao salvar padrão.', 'error');
    fecharModalPadrao();
    showToast('Padrão salvo!', 'success');
    carregarPadroesCrud();
}

async function toggleAtivoPadrao(id, ativo) {
    await fetch(`/api/web/padroes/${id}/toggle`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ativo }) });
    carregarPadroesCrud();
}

function excluirPadrao(id, titulo) {
    pedirConfirmacao('Excluir Padrão', `Deseja excluir "${titulo}"?`, async () => {
        await fetch(`/api/web/padroes/${id}`, { method: 'DELETE' });
        showToast('Padrão excluído.', 'success');
        carregarPadroesCrud();
    });
}

async function toggleAudioPadrao() {
    const btn = document.getElementById('btnMicPadrao');
    if (!gravando) {
        try {
            const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
            mediaRecorder = new MediaRecorder(stream);
            audioChunks = [];
            mediaRecorder.ondataavailable = e => audioChunks.push(e.data);
            mediaRecorder.onstop = async () => {
                const audioBlob = new Blob(audioChunks, { type: 'audio/ogg' });
                btn.innerText = 'Transcrevendo...';
                const form = new FormData();
                form.append('audio', audioBlob, 'audio.ogg');
                try {
                    const res = await fetch('/api/web/audio-transcrever', { method: 'POST', body: form });
                    const data = await res.json();
                    if (data.texto) {
                        const campo = document.getElementById('padraoInputConteudo');
                        campo.value = (campo.value ? campo.value + '\n' : '') + data.texto;
                    }
                } catch { showToast('Erro ao transcrever.', 'error'); }
                btn.innerText = '🎙️ Ditar por Voz';
            };
            mediaRecorder.start();
            gravando = true;
            btn.classList.add('recording');
        } catch { showToast('Permissão de microfone negada.', 'error'); }
    } else {
        mediaRecorder.stop();
        mediaRecorder.stream.getTracks().forEach(t => t.stop());
        gravando = false;
        btn.classList.remove('recording');
    }
}

async function testarConexaoIa(mostrarToast = true) {
    const badge = document.getElementById('badgeStatusIa');
    const box = document.getElementById('boxStatusIa');
    try {
        const res = await fetch('/api/web/ia/status');
        const d = await res.json();
        const geminiOk = d.geminiOk;
        const groqOk = d.groqOk;
        if (badge) {
            badge.className = (geminiOk || groqOk) ? 'badge' : 'badge-danger';
            badge.innerText = geminiOk ? '● IA Online' : (groqOk ? '● Groq Online' : '● IA Offline');
        }
        if (box) {
            const groqTxt = d.groqOk ? 'OK' : (d.groqConfigurado ? `Falha (${d.erroGroq || 'erro'})` : 'Não configurado');
            box.innerText = `🤖 Gemini: ${geminiOk ? 'OK (' + d.modeloAtivo + ')' : 'Indisponível (' + (d.erroGemini || '') + ')'}\n🎙️ Groq Whisper/Texto: ${groqTxt}`;
        }
        if (mostrarToast) showToast('Diagnóstico de IA atualizado!', 'success');
    } catch { if (mostrarToast) showToast('Erro ao testar IA.', 'error'); }
}

function atualizarResumoKeepalive() {
    const ativo = document.getElementById('cfgKeepaliveAtivo')?.checked;
    const ini = document.getElementById('cfgKeepaliveInicio')?.value || '09:00';
    const fim = document.getElementById('cfgKeepaliveFim')?.value || '17:00';
    const box = document.getElementById('cfgKeepaliveHorarios');
    const res = document.getElementById('cfgKeepaliveResumo');
    if (box) box.style.opacity = ativo ? '1' : '0.5';
    if (res) res.innerText = ativo ? `Ativo seg–sex das ${ini} às ${fim}.` : 'Keep-alive desativado (padrão).';
}

async function carregarConfigOficina() {
    try {
        const res = await fetch('/api/web/oficina');
        if (!res.ok) return;
        const of = await res.json();
        document.getElementById('cfgNome').value = of.nome || '';
        document.getElementById('cfgContato').value = of.contato || '';
        document.getElementById('cfgLogoUrl').value = of.logoUrl || '';
        document.getElementById('cfgCorPrimaria').value = of.corPrimaria || '#1976D2';
        document.getElementById('cfgDiaria').value = of.valorDiariaOficina ?? 400;
        document.getElementById('cfgUsarMaoDeObra').checked = of.usarDiasMaoDeObra !== false;
        document.getElementById('cfgMargem').value = of.margemLucroPercentual ?? 30;
        document.getElementById('cfgTaxas').value = of.taxasPercentual ?? 5;
        document.getElementById('cfgAproveitamento').value = of.aproveitamentoChapaPct ?? 82;
        document.getElementById('cfgPerdaFita').value = of.perdaFitaPercentual ?? 10;
        document.getElementById('cfgPrazo').value = of.prazoPadraoDias ?? 20;
        document.getElementById('cfgPagamento').value = of.condicoesPagamento || '';
        document.getElementById('cfgKeepaliveAtivo').checked = !!of.keepaliveAtivo;
        document.getElementById('cfgKeepaliveInicio').value = of.keepaliveInicio || '09:00';
        document.getElementById('cfgKeepaliveFim').value = of.keepaliveFim || '17:00';
        atualizarResumoKeepalive();

        const brandEl = document.getElementById('headerBrandName');
        if (brandEl) brandEl.innerText = of.nome || 'Marcenaria Pro';
        const logoImg = document.getElementById('headerLogoImg');
        if (logoImg) {
            if (of.logoUrl) { logoImg.src = of.logoUrl; logoImg.style.display = 'block'; }
            else logoImg.style.display = 'none';
        }
        if (of.corPrimaria) aplicarCorMarca(of.corPrimaria);
    } catch (e) { console.error('Erro config oficina:', e); }
}

async function salvarConfigOficina() {
    const payload = {
        nome: document.getElementById('cfgNome').value.trim(),
        contato: document.getElementById('cfgContato').value.trim(),
        logoUrl: document.getElementById('cfgLogoUrl').value.trim(),
        corPrimaria: document.getElementById('cfgCorPrimaria').value,
        valorDiariaOficina: parseFloat(document.getElementById('cfgDiaria').value) || 400,
        usarDiasMaoDeObra: document.getElementById('cfgUsarMaoDeObra').checked,
        margemLucroPercentual: parseFloat(document.getElementById('cfgMargem').value) || 30,
        taxasPercentual: parseFloat(document.getElementById('cfgTaxas').value) || 5,
        aproveitamentoChapaPct: parseFloat(document.getElementById('cfgAproveitamento').value) || 82,
        perdaFitaPercentual: parseFloat(document.getElementById('cfgPerdaFita').value) || 10,
        prazoPadraoDias: parseInt(document.getElementById('cfgPrazo').value) || 20,
        condicoesPagamento: document.getElementById('cfgPagamento').value.trim(),
        keepaliveAtivo: document.getElementById('cfgKeepaliveAtivo').checked,
        keepaliveInicio: document.getElementById('cfgKeepaliveInicio').value || '09:00',
        keepaliveFim: document.getElementById('cfgKeepaliveFim').value || '17:00',
        keepaliveDias: '1,2,3,4,5'
    };
    const res = await fetch('/api/web/oficina', {
        method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
    });
    if (res.ok) {
        showToast('✅ Configurações salvas!', 'success');
        await carregarConfigOficina();
    } else showToast('Erro ao salvar configurações.', 'error');
}

function dispensarOnboarding() {
    localStorage.setItem('marcenaria_onb_ok', '1');
    document.getElementById('onboardingCard')?.classList.add('hidden');
}

function atualizarOnboardingCard() {
    const card = document.getElementById('onboardingCard');
    if (!card) return;
    if (localStorage.getItem('marcenaria_onb_ok') === '1') {
        card.classList.add('hidden');
        return;
    }
    card.classList.remove('hidden');
    const stepOf = document.getElementById('onbStepOficina');
    const stepEst = document.getElementById('onbStepEstoque');
    const stepOrc = document.getElementById('onbStepOrc');
    const stepCx = document.getElementById('onbStepCaixa');
    const nomeOf = document.getElementById('cfgNome')?.value?.trim();
    if (stepOf) stepOf.classList.toggle('done', !!nomeOf && nomeOf !== 'Marcenaria');
    if (stepEst) stepEst.classList.toggle('done', insumosCarregados.length > 0);
    if (stepOrc) stepOrc.classList.toggle('done', orcamentosCarregados.length > 0);
    if (stepCx) stepCx.classList.toggle('done', clientesCarregados.length > 0);
}

function simularChapa() {
    const L = (parseFloat(document.getElementById('simLarg')?.value) || 0) / 100;
    const A = (parseFloat(document.getElementById('simAlt')?.value) || 0) / 100;
    const P = (parseFloat(document.getElementById('simProf')?.value) || 0) / 100;
    const portas = parseInt(document.getElementById('simPortas')?.value) || 0;
    const gav = parseInt(document.getElementById('simGavetas')?.value) || 0;
    const prat = parseInt(document.getElementById('simPrat')?.value) || 0;
    const aprov = (parseFloat(document.getElementById('cfgAproveitamento')?.value) || 82) / 100;
    const areaTotalMdf = (2 * A * P + 2 * L * P + prat * L * P) + ((portas > 0 || gav > 0) ? L * A : 0) + (gav * (2 * 0.15 * P + 2 * 0.15 * (L * 0.45)));
    const areaChapaUtil = 2.75 * 1.85 * aprov;
    const chapasInteiras = Math.max(1, Math.ceil(areaTotalMdf / areaChapaUtil));
    const el = document.getElementById('simResultado');
    if (el) el.innerText = `📏 Área MDF: ${areaTotalMdf.toFixed(2)} m² | ✅ Chapas necessárias: ${chapasInteiras} chapa(s) (aprov. ${(aprov * 100).toFixed(0)}%)`;
}
