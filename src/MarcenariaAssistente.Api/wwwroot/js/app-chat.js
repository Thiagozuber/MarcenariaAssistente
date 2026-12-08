// ================= ASSISTENTE IA, HISTÓRICO & PRÉVIAS =================
function obterConversaAtiva() {
    return conversas.find(c => c.id === conversaAtivaId) || null;
}

function atualizarEstadoInputChat() {
    const ativa = obterConversaAtiva();
    const encerrada = !ativa || ativa.status === 'encerrada' || (ativa.totalMensagens >= ativa.limiteMensagens);
    const notice = document.getElementById('chatClosedNotice');
    const txt = document.getElementById('chatInputText');
    const btnSend = document.getElementById('btnChatSend');
    const btnAttach = document.getElementById('btnChatAttach');
    const btnMic = document.getElementById('btnChatMic');
    const btnEnc = document.getElementById('btnEncerrarConversa');

    if (notice) notice.style.display = encerrada ? 'flex' : 'none';
    if (txt) {
        txt.disabled = encerrada;
        txt.placeholder = encerrada
            ? 'Conversa encerrada. Clique em "➕ Nova Conversa" para continuar.'
            : 'Peça um orçamento, consulte clientes/caixa ou anexe PDF de nota/projeto...';
    }
    if (btnSend) btnSend.disabled = encerrada;
    if (btnAttach) btnAttach.disabled = encerrada;
    if (btnMic) btnMic.disabled = encerrada;
    if (btnEnc) btnEnc.style.display = (ativa && !encerrada) ? 'inline-flex' : 'none';
}

function renderizarSidebarConversas() {
    const list = document.getElementById('chatHistoryList');
    if (!list) return;
    list.innerHTML = '';
    if (conversas.length === 0) {
        list.innerHTML = '<div style="padding:12px; font-size:12px; color:var(--text-muted); text-align:center;">Nenhuma conversa ainda.</div>';
        return;
    }
    conversas.forEach(c => {
        const div = document.createElement('div');
        const encerrada = c.status === 'encerrada' || c.totalMensagens >= c.limiteMensagens;
        div.className = 'chat-hist-item' + (c.id === conversaAtivaId ? ' active' : '') + (encerrada ? ' closed' : '');
        div.onclick = () => selecionarConversa(c.id);
        div.innerHTML = `
            <span class="chat-hist-title" title="${escapeHtml(c.titulo)}">${encerrada ? '🔒' : '💬'} ${escapeHtml(c.titulo)}</span>
            <span class="chat-hist-meta">${c.totalMensagens ?? 0}/${c.limiteMensagens ?? 50}</span>
            <button class="chat-hist-del" title="Excluir conversa" onclick="event.stopPropagation(); excluirConversa('${c.id}')">✕</button>
        `;
        list.appendChild(div);
    });
    const ativa = obterConversaAtiva();
    const titleEl = document.getElementById('chatCurrentTitle');
    if (titleEl && ativa) titleEl.innerText = ativa.titulo || 'Nova conversa';
    atualizarEstadoInputChat();
}

function montarHtmlOrcamentoSalvo(textoResumo, orcamentoId) {
    const idEsc = escapeHtml(orcamentoId);
    return `
        <div class="pre-wrap-box">${escapeHtml(textoResumo)}</div>
        <div style="display:flex; gap:8px; flex-wrap:wrap;">
            <button type="button" class="btn-sm" style="background:var(--success); padding:8px 14px;" onclick="abrirPreviewPdf('${idEsc}', 'cliente')">📄 Prévia PDF</button>
            <button type="button" class="btn-sm" style="background:#1E293B; padding:8px 14px;" onclick="abrirPreviewPdf('${idEsc}', 'os')">🔨 Ficha OS</button>
            <button type="button" class="btn-sm" onclick="copiarPedidoMadeireira('${idEsc}')" style="background:var(--accent); padding:8px 14px;">📋 Madeireira</button>
            <button type="button" class="btn-sm" onclick="alterarStatus('${idEsc}', 'aprovado')" style="background:var(--purple); padding:8px 14px;">✅ Aprovar</button>
        </div>
    `;
}

function renderizarConteudoMensagemHtml(m) {
    if (m.htmlSessao) return m.htmlSessao;
    if (m.role === 'assistant' && m.orcamentoId) return montarHtmlOrcamentoSalvo(m.conteudo, m.orcamentoId);
    return escapeHtml(m.conteudo || '').replace(/\n/g, '<br>');
}

function renderizarMensagensConversa() {
    const stream = document.getElementById('chatStream');
    if (!stream) return;
    const ativa = obterConversaAtiva();
    const nomeMarca = escapeHtml(document.getElementById('headerBrandName')?.innerText || 'sua marcenaria');

    stream.innerHTML = `
        <div class="chat-msg assistant">
            <b>👋 Assistente ERP & Orçamentos — ${nomeMarca}</b><br>
            Conectado em tempo real ao estoque, esteira, clientes, caixa e padrões da sua oficina:<br>
            • 📊 <b>Consultas rápidas ao ERP</b>: <i>"Quanto a Maria Silva me deve?", "O que entrou e saiu no caixa este mês?", "O que falta no estoque?"</i><br>
            • 🎙️ <b>Orçamento com confirmação (texto ou voz)</b>: <i>"Balcão de cozinha 2m x 85cm, 2 portas e 3 gavetas, MDF Branco 15mm, 2 dias, cliente Sr. Carlos"</i><br>
            • 💵 <b>Lançamento no Caixa</b>: <i>"Recebi R$ 900 da Maria Silva no PIX do orçamento #17"</i><br>
            • 📦 <b>Estoque / Nota Fiscal / Projeto PDF</b>: sempre exibe prévia para sua aprovação antes de salvar.
        </div>
    `;

    if (ativa && Array.isArray(ativa.mensagens)) {
        ativa.mensagens.forEach(m => {
            const div = document.createElement('div');
            div.className = `chat-msg ${m.role === 'user' ? 'user' : 'assistant'}`;
            div.innerHTML = renderizarConteudoMensagemHtml(m);
            stream.appendChild(div);
        });
    }
    stream.scrollTop = stream.scrollHeight;
    atualizarEstadoInputChat();
}

async function carregarConversas() {
    try {
        const res = await fetch('/api/web/chat/conversas');
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        const data = await res.json();
        conversas = (Array.isArray(data) ? data : []).map(c => ({
            id: c.id, titulo: c.titulo || 'Nova conversa',
            criadaEm: c.criadoEm, atualizadoEm: c.atualizadoEm,
            mensagens: [], status: c.status || 'aberta',
            totalMensagens: c.totalMensagens ?? 0, limiteMensagens: c.limiteMensagens ?? 50
        }));
        if (conversas.length === 0) await novaConversa();
        else {
            conversaAtivaId = conversas[0].id;
            renderizarSidebarConversas();
            await carregarMensagensConversa(conversaAtivaId);
        }
    } catch (e) { console.error('Erro conversas:', e); }
}

async function carregarMensagensConversa(conversaId) {
    try {
        const res = await fetch(`/api/web/chat/mensagens/${conversaId}`);
        if (!res.ok) return;
        const msgs = await res.json();
        const conv = conversas.find(c => c.id === conversaId);
        if (conv) {
            conv.mensagens = (Array.isArray(msgs) ? msgs : []).map(m => ({
                id: m.id, role: m.role, conteudo: m.conteudo, orcamentoId: m.orcamentoId || null, criadoEm: m.criadoEm
            }));
        }
        renderizarMensagensConversa();
    } catch (e) { console.error('Erro mensagens:', e); }
}

async function novaConversa() {
    try {
        const res = await fetch('/api/web/chat/nova-conversa', {
            method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ titulo: 'Nova conversa' })
        });
        if (!res.ok) return;
        const c = await res.json();
        conversas.unshift({
            id: c.id || c.conversaId, titulo: c.titulo || 'Nova conversa',
            criadaEm: c.criadoEm, atualizadoEm: c.atualizadoEm, mensagens: [],
            status: c.status || 'aberta', totalMensagens: c.totalMensagens ?? 0, limiteMensagens: c.limiteMensagens ?? 50
        });
        conversaAtivaId = c.id || c.conversaId;
        renderizarSidebarConversas();
        renderizarMensagensConversa();
    } catch (e) { console.error('Erro nova conversa:', e); }
}

async function selecionarConversa(id) {
    conversaAtivaId = id;
    renderizarSidebarConversas();
    const conv = obterConversaAtiva();
    if (conv && conv.mensagens.length === 0 && conv.totalMensagens > 0) await carregarMensagensConversa(id);
    else renderizarMensagensConversa();
}

async function excluirConversa(id) {
    try {
        const res = await fetch(`/api/web/chat/conversas/${id}`, { method: 'DELETE' });
        if (!res.ok) return;
        conversas = conversas.filter(c => c.id !== id);
        if (conversas.length === 0) await novaConversa();
        else {
            if (conversaAtivaId === id) conversaAtivaId = conversas[0].id;
            renderizarSidebarConversas();
            await carregarMensagensConversa(conversaAtivaId);
        }
    } catch (e) { console.error('Erro excluir conversa:', e); }
}

async function limparConversaAtual() {
    const conv = obterConversaAtiva();
    if (!conv) return;
    const res = await fetch('/api/web/chat/fechar-conversa', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ conversaId: conv.id })
    });
    if (res.ok) {
        conv.status = 'encerrada';
        renderizarSidebarConversas();
        renderizarMensagensConversa();
        showToast('Conversa encerrada.', 'info');
    }
}

async function registrarMensagemNoBanco(role, conteudo, orcamentoId = null, htmlSessao = null) {
    const conv = obterConversaAtiva();
    if (!conv || !conteudo || !conteudo.trim()) return { ok: false };
    const res = await fetch('/api/web/chat/mensagem', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ conversaId: conv.id, role, conteudo: conteudo.trim(), orcamentoId })
    });
    const d = await res.json().catch(() => ({}));
    if (!res.ok) {
        if (res.status === 409) {
            conv.status = 'encerrada';
            renderizarSidebarConversas();
            atualizarEstadoInputChat();
            showToast(d.erro || 'Limite de mensagens atingido.', 'warning');
        }
        return { ok: false, erro: d.erro };
    }
    if (d.conversa) {
        conv.titulo = d.conversa.titulo || conv.titulo;
        conv.status = d.conversa.status || conv.status;
        conv.totalMensagens = d.conversa.totalMensagens ?? (conv.totalMensagens + 1);
    }
    conv.mensagens.push({
        id: d.mensagem?.id || ('local_' + Date.now()),
        role, conteudo: d.mensagem?.conteudo || conteudo.trim(),
        orcamentoId: d.mensagem?.orcamentoId || orcamentoId || null,
        htmlSessao: htmlSessao || null
    });
    renderizarSidebarConversas();
    return { ok: true };
}

function handleChatKeyDown(e) {
    if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); enviarAssistente(); }
}

function onFileSelected(input) {
    if (input.files && input.files[0]) {
        arquivoAnexoSelecionado = input.files[0];
        document.getElementById('attachmentName').innerText = '📎 ' + arquivoAnexoSelecionado.name;
        document.getElementById('attachmentPreview').style.display = 'inline-flex';
    }
}
function limparAnexo() {
    arquivoAnexoSelecionado = null;
    const inp = document.getElementById('chatFileInput');
    if (inp) inp.value = '';
    document.getElementById('attachmentPreview').style.display = 'none';
}

async function toggleChatAudio() {
    const btn = document.getElementById('btnChatMic');
    const help = document.getElementById('chatStatusHelp');
    if (!gravando) {
        try {
            const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
            mediaRecorder = new MediaRecorder(stream);
            audioChunks = [];
            mediaRecorder.ondataavailable = e => audioChunks.push(e.data);
            mediaRecorder.onstop = () => {
                const audioBlob = new Blob(audioChunks, { type: 'audio/ogg' });
                arquivoAnexoSelecionado = new File([audioBlob], 'voz_marceneiro.ogg', { type: 'audio/ogg' });
                document.getElementById('attachmentName').innerText = '🎙️ Áudio Gravado';
                document.getElementById('attachmentPreview').style.display = 'inline-flex';
                if (help) help.innerText = 'Áudio pronto! Clique em ⚡ para enviar.';
            };
            mediaRecorder.start();
            gravando = true;
            btn.classList.add('recording');
            if (help) help.innerText = '🔴 Gravando áudio... Clique no microfone novamente para parar.';
        } catch { showToast('Permissão do microfone negada.', 'error'); }
    } else {
        mediaRecorder.stop();
        mediaRecorder.stream.getTracks().forEach(t => t.stop());
        gravando = false;
        btn.classList.remove('recording');
    }
}

async function enviarAssistente() {
    const conv = obterConversaAtiva();
    if (!conv) await novaConversa();
    const ativa = obterConversaAtiva();
    if (!ativa || ativa.status === 'encerrada' || ativa.totalMensagens >= ativa.limiteMensagens) {
        atualizarEstadoInputChat();
        showToast('Esta conversa está encerrada. Clique em "➕ Nova Conversa".', 'warning');
        return;
    }

    const txtInput = document.getElementById('chatInputText');
    const texto = txtInput.value.trim();
    const arquivo = arquivoAnexoSelecionado;
    if (!texto && !arquivo) return;

    const btnSend = document.getElementById('btnChatSend');
    btnSend.disabled = true;

    const historico = ativa.mensagens.slice(-6).map(m => `${m.role === 'user' ? 'Marceneiro' : 'Assistente'}: ${m.conteudo}`).join('\n');
    const msgUserTexto = texto || (arquivo ? `📎 Arquivo enviado: ${arquivo.name}` : '');
    const regUser = await registrarMensagemNoBanco('user', msgUserTexto);
    if (!regUser.ok) { btnSend.disabled = false; return; }

    renderizarMensagensConversa();
    txtInput.value = '';
    limparAnexo();
    document.getElementById('chatStatusHelp').innerText = '';

    const stream = document.getElementById('chatStream');
    const loadingDiv = document.createElement('div');
    loadingDiv.className = 'chat-msg assistant';
    loadingDiv.innerHTML = '<i>⚡ Consultando ERP e processando com IA...</i>';
    stream.appendChild(loadingDiv);
    stream.scrollTop = stream.scrollHeight;

    const form = new FormData();
    form.append('texto', texto);
    form.append('historico', historico);
    if (arquivo) form.append('arquivo', arquivo);

    try {
        const res = await fetch('/api/web/assistente', { method: 'POST', body: form });
        const data = await res.json().catch(() => ({}));
        loadingDiv.remove();

        if (!res.ok) {
            const msgErro = data.mensagem || data.erro || `Não foi possível processar sua solicitação (HTTP ${res.status}).`;
            showToast(msgErro, 'error');
            await registrarMensagemNoBanco('assistant', msgErro, null, `<span style="color:var(--danger);">${escapeHtml(msgErro)}</span>`);
            renderizarMensagensConversa();
            return;
        }

        let respConteudo = '';
        let respHtml = null;
        let orcamentoGeradoId = null;

        if (data.tipo === 'consulta_erp') {
            const toolsBadge = Array.isArray(data.ferramentas) && data.ferramentas.length > 0
                ? `<div style="margin-bottom:8px; display:flex; gap:6px; flex-wrap:wrap;">${data.ferramentas.map(f => `<span class="badge-primary">🔎 ${escapeHtml(f)}</span>`).join('')}</div>`
                : '';
            let wppAcoes = '';
            if (data.textoWhatsApp) {
                const wppId = 'wpp_' + Date.now();
                window._listasWhatsApp = window._listasWhatsApp || {};
                window._listasWhatsApp[wppId] = data.textoWhatsApp;
                wppAcoes = `<div style="display:flex; gap:8px; flex-wrap:wrap; margin-top:10px;">
                    <button type="button" class="btn-sm" style="background:var(--accent);" onclick="copiarTextoWhatsAppSalvo('${wppId}')">📋 Copiar WhatsApp Madeireira</button>
                    <button type="button" class="btn-sm" style="background:#25D366;" onclick="abrirTextoWhatsAppSalvo('${wppId}')">💬 Enviar no WhatsApp</button>
                </div>`;
            }
            respConteudo = data.mensagem || 'Consulta concluída.';
            respHtml = `${toolsBadge}<div style="white-space:pre-wrap;">${escapeHtml(respConteudo)}</div>${wppAcoes}`;
        } else if (data.tipo === 'orcamento_previa') {
            const prevId = 'orcprev_' + Date.now();
            window._previasOrcamento = window._previasOrcamento || {};
            window._previasOrcamento[prevId] = { pedido: data.pedido, pedidoOriginal: data.pedidoOriginal || texto || '', diasTrabalho: data.diasTrabalho || 1, cliente: data.cliente || 'Cliente' };
            const avisos = Array.isArray(data.avisos) ? data.avisos : [];
            const avisosHtml = avisos.length > 0 ? `<div style="font-size:12px; color:var(--warning); margin:8px 0;">⚠️ ${avisos.map(escapeHtml).join('<br>⚠️ ')}</div>` : '';
            respConteudo = `${data.mensagem}\n\n${data.resumo || ''}`;
            respHtml = `<div id="${prevId}">
                <div style="font-size:14.5px; font-weight:700; color:var(--primary); margin-bottom:8px;">${escapeHtml(data.mensagem)}</div>
                <div class="form-row-2" style="margin-bottom:8px;">
                    <div><label class="field-label">Cliente:</label><input type="text" class="prev-cliente" value="${escapeHtml(data.cliente || 'Cliente')}" style="margin:0; padding:6px 9px; font-size:12.5px;"></div>
                    <div><label class="field-label">Dias de Mão de Obra:</label><input type="number" class="prev-dias" step="0.5" min="0.5" value="${Number(data.diasTrabalho || 1)}" style="margin:0; padding:6px 9px; font-size:12.5px;"></div>
                </div>
                <div class="pre-wrap-box">${escapeHtml(data.resumo || '')}</div>${avisosHtml}
                <div style="display:flex; gap:8px; flex-wrap:wrap;" class="prev-actions">
                    <button type="button" class="btn-sm" style="background:var(--success); padding:8px 16px;" onclick="confirmarOrcamentoPrevia('${prevId}')">✅ Salvar na Esteira e Gerar PDF</button>
                    <button type="button" class="btn-danger-outline btn-sm" onclick="descartarOrcamentoPrevia('${prevId}')">❌ Descartar</button>
                </div>
            </div>`;
        } else if (data.tipo === 'estoque_movimentacao_previa') {
            const movId = 'estmov_' + Date.now();
            const ehSaida = data.tipoOperacao === 'saida';
            const itens = Array.isArray(data.itens) ? data.itens : [];
            const avisos = Array.isArray(data.avisos) ? data.avisos : [];
            respConteudo = `${data.mensagem || 'Prévia de estoque.'}`;
            const rowsMov = itens.map((it, idx) => `<tr data-mov-row="${idx}" data-insumo-id="${escapeHtml(it.insumoId || '')}" data-espessura="${it.espessuraMm ?? ''}">
                <td><input type="text" class="mov-nome" value="${escapeHtml(it.nome || '')}" ${ehSaida ? 'readonly' : ''} style="margin:0; padding:5px 7px; font-size:12px;"></td>
                <td><select class="mov-cat" ${ehSaida ? 'disabled' : ''} style="margin:0; padding:5px; font-size:12px;">${['chapa','fundo','fita','dobradica','corredica','puxador','outros'].map(c => `<option value="${c}" ${it.categoria===c?'selected':''}>${c}</option>`).join('')}</select></td>
                <td style="font-size:12px;">${Number(it.saldoAtual || 0)} → <b>${Number(it.saldoProjetado || 0)} ${escapeHtml(it.unidade)}</b></td>
                <td><input type="number" class="mov-qtd" step="0.1" min="0.1" value="${Number(it.quantidade || 1)}" style="margin:0; padding:5px; font-size:12px; width:74px;"></td>
                <td><select class="mov-un" ${ehSaida ? 'disabled' : ''} style="margin:0; padding:5px; font-size:12px; width:76px;">${['chapa','metro','un','par','rolo','kg','litro'].map(u => `<option value="${u}" ${it.unidade===u?'selected':''}>${u}</option>`).join('')}</select></td>
                <td><input type="number" class="mov-preco" step="0.01" min="0" value="${Number(it.precoUnitario || 0).toFixed(2)}" ${ehSaida ? 'readonly' : ''} style="margin:0; padding:5px; font-size:12px; width:86px;"></td>
                <td><button type="button" class="btn-danger-outline btn-sm" onclick="this.closest('tr').remove()">✕</button></td>
            </tr>`).join('');
            respHtml = `<div id="${movId}" data-tipo-op="${ehSaida ? 'saida' : 'entrada'}">
                <div style="font-size:14.5px; font-weight:700; color:var(--primary); margin-bottom:6px;">${escapeHtml(data.mensagem)}</div>
                <input type="text" class="mov-motivo" value="${escapeHtml(data.fornecedorOuMotivo || '')}" style="max-width:320px; margin-bottom:8px; padding:5px 9px; font-size:12.5px;">
                ${avisos.length > 0 ? `<div style="font-size:12px; color:var(--warning); margin-bottom:8px;">⚠️ ${avisos.map(escapeHtml).join('<br>⚠️ ')}</div>` : ''}
                <div style="overflow-x:auto; margin-bottom:10px;"><table style="font-size:12px;"><thead><tr><th>Insumo</th><th>Cat.</th><th>Saldo</th><th>Qtd</th><th>Unid.</th><th>Custo</th><th></th></tr></thead><tbody>${rowsMov}</tbody></table></div>
                <div style="display:flex; gap:8px; flex-wrap:wrap;" class="mov-actions">
                    <button type="button" class="btn-sm" style="background:var(--success); padding:8px 16px;" onclick="confirmarMovimentacaoEstoquePrevia('${movId}')">✅ Confirmar no Estoque</button>
                    <button type="button" class="btn-danger-outline btn-sm" onclick="descartarMovimentacaoEstoquePrevia('${movId}')">❌ Descartar</button>
                </div>
            </div>`;
        } else if (data.tipo === 'caixa_lancamento_previa' && data.previa) {
            const cxId = 'cxprev_' + Date.now();
            const p = data.previa;
            window._previasCaixa = window._previasCaixa || {};
            window._previasCaixa[cxId] = p;
            respConteudo = `${data.mensagem}\n• ${p.tipo.toUpperCase()}: R$ ${Number(p.valor || 0).toFixed(2)} — ${p.descricao}`;
            respHtml = `<div id="${cxId}">
                <div style="font-size:14.5px; font-weight:700; color:var(--primary); margin-bottom:8px;">${escapeHtml(data.mensagem)}</div>
                <div class="form-row-3" style="margin-bottom:6px;">
                    <div><label class="field-label">Tipo:</label><select class="cx-tipo" style="margin:0; padding:6px;"><option value="entrada" ${p.tipo==='entrada'?'selected':''}>📥 Entrada</option><option value="saida" ${p.tipo==='saida'?'selected':''}>📤 Saída</option></select></div>
                    <div><label class="field-label">Valor (R$):</label><input type="number" class="cx-valor" step="0.01" min="0.01" value="${Number(p.valor || 0).toFixed(2)}" style="margin:0; padding:6px;"></div>
                    <div><label class="field-label">Forma:</label><select class="cx-forma" style="margin:0; padding:6px;">${['pix','dinheiro','cartao','boleto','transferencia','outros'].map(f => `<option value="${f}" ${p.formaPagamento===f?'selected':''}>${f.toUpperCase()}</option>`).join('')}</select></div>
                </div>
                <div class="form-row-2" style="margin-bottom:8px;">
                    <div><label class="field-label">Descrição:</label><input type="text" class="cx-desc" value="${escapeHtml(p.descricao || '')}" style="margin:0; padding:6px;"></div>
                    <div><label class="field-label">Data:</label><input type="date" class="cx-data" value="${escapeHtml(p.dataMovimentacao || '')}" style="margin:0; padding:6px;"></div>
                </div>
                <div style="display:flex; gap:8px; flex-wrap:wrap;" class="cx-actions">
                    <button type="button" class="btn-sm" style="background:var(--success); padding:8px 16px;" onclick="confirmarCaixaPrevia('${cxId}')">✅ Confirmar e Lançar no Caixa</button>
                    <button type="button" class="btn-danger-outline btn-sm" onclick="descartarCaixaPrevia('${cxId}')">❌ Descartar</button>
                </div>
            </div>`;
        } else if (data.tipo === 'orcamento') {
            orcamentoGeradoId = data.orcamentoId || null;
            respConteudo = `${data.mensagem || ''}\n\n${data.resumo || ''}`;
            respHtml = `<div style="font-size:15px; font-weight:700; color:var(--primary); margin-bottom:8px;">${escapeHtml(data.mensagem)}</div>${montarHtmlOrcamentoSalvo(data.resumo, data.orcamentoId)}`;
            carregarDashboard();
        } else if (data.tipo === 'nota_fiscal_revisao' || data.tipo === 'nota_fiscal') {
            const revId = 'nfrev_' + Date.now();
            const itens = Array.isArray(data.itens) ? data.itens : [];
            respConteudo = data.mensagem || 'Nota fiscal lida.';
            const rowsHtml = itens.map(it => `<tr>
                <td><input type="text" class="nf-nome" value="${escapeHtml(it.nome || '')}" style="margin:0; padding:5px 7px; font-size:12px;"></td>
                <td><select class="nf-cat" style="margin:0; padding:5px; font-size:12px;">${['chapa','fundo','fita','dobradica','corredica','puxador','outros'].map(c => `<option value="${c}" ${it.categoria===c?'selected':''}>${c}</option>`).join('')}</select></td>
                <td><input type="number" class="nf-qtd" step="0.1" min="0" value="${Number(it.quantidade || 1)}" style="margin:0; padding:5px; font-size:12px; width:74px;"></td>
                <td><select class="nf-un" style="margin:0; padding:5px; font-size:12px; width:76px;">${['chapa','metro','un','par','rolo','kg','litro'].map(u => `<option value="${u}" ${it.unidade===u?'selected':''}>${u}</option>`).join('')}</select></td>
                <td><input type="number" class="nf-preco" step="0.01" min="0" value="${Number(it.precoUnitario || 0).toFixed(2)}" style="margin:0; padding:5px; font-size:12px; width:86px;"></td>
                <td><button type="button" class="btn-danger-outline btn-sm" onclick="this.closest('tr').remove()">✕</button></td>
            </tr>`).join('');
            respHtml = `<div id="${revId}" data-nf-id="${escapeHtml(data.notaFiscalId || '')}">
                <div style="font-size:14.5px; font-weight:700; color:var(--primary); margin-bottom:6px;">${escapeHtml(data.mensagem)}</div>
                <input type="text" class="nf-fornecedor" value="${escapeHtml(data.fornecedor || 'Fornecedor')}" style="max-width:260px; margin-bottom:8px; padding:5px 9px; font-size:12.5px;">
                <div style="overflow-x:auto; margin-bottom:10px;"><table style="font-size:12px;"><thead><tr><th>Insumo</th><th>Cat.</th><th>Qtd</th><th>Unid.</th><th>Unit.</th><th></th></tr></thead><tbody>${rowsHtml}</tbody></table></div>
                <div style="display:flex; gap:8px; flex-wrap:wrap;" class="nf-actions">
                    <button type="button" class="btn-sm" style="background:var(--success); padding:8px 16px;" onclick="confirmarNotaFiscalRevisada('${revId}')">✅ Confirmar e Dar Entrada</button>
                    <button type="button" class="btn-danger-outline btn-sm" onclick="descartarNotaFiscalRevisada('${revId}')">❌ Descartar</button>
                </div>
            </div>`;
        } else if (data.tipo === 'projeto_arquitetura') {
            const projJsonStr = JSON.stringify(data.projetoOriginal).replace(/"/g, '&quot;');
            respConteudo = `${data.mensagem}\n${data.resumoGeral || ''}`;
            const modsHtml = (data.modulos || []).map(m => `<li><b>${escapeHtml(m.ambiente)} - ${escapeHtml(m.nome)}</b>: ${m.larguraM}m × ${m.alturaM}m × ${m.profundidadeM}m (${m.portas}P, ${m.gavetas}G)</li>`).join('');
            respHtml = `<div style="font-size:15px; font-weight:700; color:var(--primary); margin-bottom:8px;">${escapeHtml(data.mensagem)}</div>
                <ul style="padding-left:20px; font-size:13px; margin-bottom:12px;">${modsHtml}</ul>
                <div style="display:flex; gap:8px; align-items:center; flex-wrap:wrap;">
                    <input type="text" id="projClienteNome" placeholder="Nome do Cliente" style="width:200px; margin:0; padding:7px 10px;">
                    <button class="btn-sm" style="background:var(--success); padding:9px 16px;" onclick="converterProjetoArq(this, ${projJsonStr})">⚡ Calcular & Salvar</button>
                </div>`;
        } else {
            respConteudo = data.mensagem || 'Não entendi.';
            respHtml = escapeHtml(respConteudo).replace(/\n/g, '<br>');
        }

        await registrarMensagemNoBanco('assistant', respConteudo, orcamentoGeradoId, respHtml);
        renderizarMensagensConversa();
    } catch (e) {
        loadingDiv.remove();
        showToast('Erro de comunicação: ' + e, 'error');
    } finally {
        btnSend.disabled = false;
    }
}

async function confirmarOrcamentoPrevia(prevId) {
    const box = document.getElementById(prevId);
    const prev = window._previasOrcamento ? window._previasOrcamento[prevId] : null;
    if (!box || !prev) return;
    const cliente = box.querySelector('.prev-cliente')?.value.trim() || prev.cliente || 'Cliente';
    const diasTrabalho = parseFloat(box.querySelector('.prev-dias')?.value) || prev.diasTrabalho || 1;
    const actions = box.querySelector('.prev-actions');
    if (actions) actions.innerHTML = '<i>⏳ Salvando orçamento na esteira...</i>';
    try {
        const res = await fetch('/api/web/orcamento/confirmar', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ pedido: prev.pedido, cliente, diasTrabalho, pedidoOriginal: prev.pedidoOriginal })
        });
        const d = await res.json();
        if (res.ok) {
            if (actions) actions.innerHTML = `<span class="badge">✅ Orçamento #${d.numero} salvo!</span>
                <button class="btn-sm" style="background:var(--success);" onclick="abrirPreviewPdf('${escapeHtml(d.orcamentoId)}', 'cliente')">📄 Prévia PDF</button>
                <button class="btn-sm" onclick="alterarStatus('${escapeHtml(d.orcamentoId)}', 'aprovado')" style="background:var(--purple);">✅ Aprovar</button>`;
            showToast(`Orçamento #${d.numero} salvo!`, 'success');
            await registrarMensagemNoBanco('assistant', d.resumo || d.mensagem, d.orcamentoId);
            await carregarDashboard();
            carregarClientes();
        } else {
            showToast(d.erro || 'Erro ao salvar orçamento.', 'error');
        }
    } catch (e) { showToast('Falha ao salvar orçamento: ' + e, 'error'); }
}

function descartarOrcamentoPrevia(prevId) {
    const box = document.getElementById(prevId);
    if (!box) return;
    const actions = box.querySelector('.prev-actions');
    if (actions) actions.innerHTML = '<span class="badge-danger">❌ Rascunho descartado.</span>';
}

async function confirmarMovimentacaoEstoquePrevia(movId) {
    const box = document.getElementById(movId);
    if (!box) return;
    const tipoOperacao = box.getAttribute('data-tipo-op') || 'entrada';
    const fornecedorOuMotivo = box.querySelector('.mov-motivo')?.value.trim() || '';
    const itens = [];
    box.querySelectorAll('tbody tr').forEach(tr => {
        const nome = tr.querySelector('.mov-nome')?.value.trim();
        const categoria = tr.querySelector('.mov-cat')?.value || 'outros';
        const quantidade = parseFloat(tr.querySelector('.mov-qtd')?.value) || 0;
        const unidade = tr.querySelector('.mov-un')?.value || 'un';
        const precoUnitario = parseFloat(tr.querySelector('.mov-preco')?.value) || 0;
        const insumoId = tr.getAttribute('data-insumo-id') || null;
        const espStr = tr.getAttribute('data-espessura');
        if (nome && quantidade > 0) itens.push({ insumoId: insumoId || null, nome, categoria, unidade, espessuraMm: espStr ? parseFloat(espStr) : null, quantidade, precoUnitario });
    });
    if (itens.length === 0) return showToast('Nenhum item válido.', 'warning');
    const actions = box.querySelector('.mov-actions');
    if (actions) actions.innerHTML = '<i>⏳ Atualizando estoque...</i>';
    const res = await fetch('/api/web/estoque/movimentacao/confirmar', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tipoOperacao, fornecedorOuMotivo, itens })
    });
    const d = await res.json();
    if (res.ok) {
        if (actions) actions.innerHTML = `<span class="badge">${escapeHtml(d.mensagem)}</span> <button onclick="switchTab('estoque')" class="btn-sm">🪵 Ver Estoque</button>`;
        showToast(d.mensagem, 'success');
        await registrarMensagemNoBanco('assistant', d.mensagem, null);
        carregarInsumos();
        carregarMovimentacoesEstoque();
    } else showToast(d.erro || 'Erro no estoque.', 'error');
}

function descartarMovimentacaoEstoquePrevia(movId) {
    const box = document.getElementById(movId);
    if (box?.querySelector('.mov-actions')) box.querySelector('.mov-actions').innerHTML = '<span class="badge-danger">❌ Movimentação descartada.</span>';
}

async function confirmarCaixaPrevia(cxId) {
    const box = document.getElementById(cxId);
    const base = window._previasCaixa ? window._previasCaixa[cxId] : null;
    if (!box || !base) return;
    const payload = {
        ...base,
        tipo: box.querySelector('.cx-tipo')?.value || base.tipo,
        valor: parseFloat(box.querySelector('.cx-valor')?.value) || base.valor,
        formaPagamento: box.querySelector('.cx-forma')?.value || base.formaPagamento,
        descricao: box.querySelector('.cx-desc')?.value.trim() || base.descricao,
        dataMovimentacao: box.querySelector('.cx-data')?.value || base.dataMovimentacao
    };
    const actions = box.querySelector('.cx-actions');
    if (actions) actions.innerHTML = '<i>⏳ Registrando no Caixa...</i>';
    const res = await fetch('/api/web/caixa/confirmar', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
    });
    const d = await res.json();
    if (res.ok) {
        if (actions) actions.innerHTML = `<span class="badge">${escapeHtml(d.mensagem)}</span> <button onclick="switchTab('caixa')" class="btn-sm">💰 Ver Caixa</button>`;
        showToast(d.mensagem, 'success');
        await registrarMensagemNoBanco('assistant', d.mensagem, null);
        carregarCaixa();
        carregarClientes();
    } else showToast(d.erro || 'Erro ao lançar no Caixa.', 'error');
}

function descartarCaixaPrevia(cxId) {
    const box = document.getElementById(cxId);
    if (box?.querySelector('.cx-actions')) box.querySelector('.cx-actions').innerHTML = '<span class="badge-danger">❌ Lançamento descartado.</span>';
}

async function confirmarNotaFiscalRevisada(revId) {
    const box = document.getElementById(revId);
    if (!box) return;
    const notaFiscalId = box.getAttribute('data-nf-id') || null;
    const fornecedor = box.querySelector('.nf-fornecedor')?.value.trim() || 'Fornecedor';
    const itens = [];
    box.querySelectorAll('tbody tr').forEach(tr => {
        const nome = tr.querySelector('.nf-nome')?.value.trim();
        const categoria = tr.querySelector('.nf-cat')?.value || 'outros';
        const quantidade = parseFloat(tr.querySelector('.nf-qtd')?.value) || 0;
        const unidade = tr.querySelector('.nf-un')?.value || 'un';
        const precoUnitario = parseFloat(tr.querySelector('.nf-preco')?.value) || 0;
        if (nome) itens.push({ nome, categoria, quantidade, unidade, precoUnitario });
    });
    if (itens.length === 0) return showToast('Nenhum item válido.', 'warning');
    const actions = box.querySelector('.nf-actions');
    if (actions) actions.innerHTML = '<i>⏳ Salvando preços e dando entrada...</i>';
    const res = await fetch('/api/web/nota-fiscal/confirmar', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ notaFiscalId, fornecedor, itens })
    });
    const d = await res.json();
    if (res.ok) {
        if (actions) actions.innerHTML = `<span class="badge">✅ ${d.mensagem}</span> <button onclick="switchTab('estoque')" class="btn-sm">🪵 Ver Estoque</button>`;
        showToast(d.mensagem, 'success');
        carregarInsumos();
    } else showToast(d.erro || 'Erro ao salvar nota.', 'error');
}

async function descartarNotaFiscalRevisada(revId) {
    const box = document.getElementById(revId);
    const notaFiscalId = box?.getAttribute('data-nf-id');
    if (notaFiscalId) {
        fetch(`/api/web/nota-fiscal/${notaFiscalId}/descartar`, { method: 'POST' }).catch(() => {});
    }
    if (box?.querySelector('.nf-actions')) box.querySelector('.nf-actions').innerHTML = '<span class="badge-danger">❌ Nota descartada.</span>';
}

async function converterProjetoArq(btn, projetoOriginal) {
    const cliente = document.getElementById('projClienteNome')?.value.trim() || 'Cliente do Projeto';
    btn.disabled = true; btn.innerText = 'Calculando...';
    const res = await fetch('/api/web/projeto-arquitetura/converter', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ cliente, projeto: projetoOriginal })
    });
    const d = await res.json();
    if (d.orcamentoId) {
        await registrarMensagemNoBanco('assistant', d.resumo || `Orçamento #${d.numero} gerado.`, d.orcamentoId);
        renderizarMensagensConversa();
        carregarDashboard();
        showToast(`Orçamento #${d.numero} salvo!`, 'success');
    } else { btn.disabled = false; btn.innerText = '⚡ Calcular & Salvar'; showToast('Erro ao converter projeto.', 'error'); }
}

async function copiarTextoWhatsAppSalvo(wppId) {
    const txt = window._listasWhatsApp ? window._listasWhatsApp[wppId] : '';
    if (!txt) return;
    await navigator.clipboard.writeText(txt);
    showToast('📋 Lista copiada!', 'success');
}
function abrirTextoWhatsAppSalvo(wppId) {
    const txt = window._listasWhatsApp ? window._listasWhatsApp[wppId] : '';
    if (txt) window.open(`https://wa.me/?text=${encodeURIComponent(txt)}`, '_blank');
}
