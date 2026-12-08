function lerCookie(nome) {
    const par = document.cookie.split('; ').find(c => c.startsWith(nome + '='));
    return par ? decodeURIComponent(par.split('=').slice(1).join('=')) : null;
}

function formatarMoeda(v) {
    return Number(v || 0).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
}

// Banner amigável caso o servidor no Render Free esteja acordando (> 3.5s) + injeção automática de X-CSRF-Token
const _origFetch = window.fetch.bind(window);
let _reqsLentos = 0;
window.fetch = async (input, init) => {
    const opts = init ? { ...init } : {};
    const metodo = (opts.method || 'GET').toUpperCase();
    const urlStr = typeof input === 'string' ? input : (input?.url || '');
    if (['POST', 'PUT', 'PATCH', 'DELETE'].includes(metodo) && urlStr.startsWith('/api/')) {
        const csrf = lerCookie('csrf_token');
        if (csrf) {
            const headers = new Headers(opts.headers || {});
            if (!headers.has('X-CSRF-Token')) headers.set('X-CSRF-Token', csrf);
            opts.headers = headers;
        }
    }

    const timer = setTimeout(() => {
        _reqsLentos++;
        const b = document.getElementById('coldStartBanner');
        if (b) b.style.display = 'block';
    }, 3500);
    try { return await _origFetch(input, opts); }
    finally {
        clearTimeout(timer);
        if (_reqsLentos > 0) _reqsLentos--;
        if (_reqsLentos === 0) {
            const b = document.getElementById('coldStartBanner');
            if (b) b.style.display = 'none';
        }
    }
};

// Estado global compartilhado
let arquivoAnexoSelecionado = null;
let gravando = false;
let mediaRecorder = null;
let audioChunks = [];
let padroesCarregados = [];
let insumosCarregados = [];
let orcamentosCarregados = [];
let clientesCarregados = [];
let confirmCallback = null;
let ultimoConviteGerado = null;
let usuarioLogadoAtual = null;
let conversas = [];
let conversaAtivaId = null;

// ================= TOAST & MODAIS =================
function showToast(msg, tipo = 'success') {
    const container = document.getElementById('toastContainer');
    if (!container) return;
    const div = document.createElement('div');
    div.className = `toast ${tipo}`;
    div.innerText = msg;
    container.appendChild(div);
    setTimeout(() => { div.style.opacity = '0'; setTimeout(() => div.remove(), 250); }, 4000);
}

function abrirModal(id) { document.getElementById(id)?.classList.add('open'); }
function fecharModal(id) { document.getElementById(id)?.classList.remove('open'); }

function pedirConfirmacao(titulo, msg, onConfirm) {
    document.getElementById('modalConfirmTitulo').innerText = titulo;
    document.getElementById('modalConfirmMsg').innerText = msg;
    confirmCallback = onConfirm;
    document.getElementById('modalConfirmBtn').onclick = async () => {
        fecharModal('modalConfirmar');
        if (confirmCallback) await confirmCallback();
    };
    abrirModal('modalConfirmar');
}

function escapeHtml(txt) {
    return String(txt || '')
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;')
        .replace(/'/g, '&#39;');
}

// ================= TEMA & WHITE-LABEL =================
function aplicarCorMarca(hex) {
    if (!hex || !hex.startsWith('#')) return;
    document.documentElement.style.setProperty('--primary', hex);
    document.documentElement.style.setProperty('--primary-hover', hex);
    const r = parseInt(hex.slice(1, 3), 16), g = parseInt(hex.slice(3, 5), 16), b = parseInt(hex.slice(5, 7), 16);
    if (!isNaN(r)) {
        document.documentElement.style.setProperty('--primary-light', `rgba(${r}, ${g}, ${b}, 0.15)`);
        document.documentElement.style.setProperty('--chat-user-bg', `rgba(${r}, ${g}, ${b}, 0.16)`);
    }
    document.querySelectorAll('.swatch').forEach(s => s.classList.toggle('selected', s.style.backgroundColor === hex));
}

function selecionarCor(hex) {
    document.getElementById('cfgCorPrimaria').value = hex;
    aplicarCorMarca(hex);
}

function lerCookieTema() {
    const par = document.cookie.split('; ').find(c => c.startsWith('marcenaria_tema='));
    return par ? par.split('=')[1] : null;
}
function gravarCookieTema(valor) {
    document.cookie = `marcenaria_tema=${valor}; path=/; max-age=31536000; SameSite=Lax`;
}
function initTheme() {
    const saved = lerCookieTema();
    if (saved === 'dark' || (!saved && window.matchMedia('(prefers-color-scheme: dark)').matches)) {
        document.body.classList.add('dark-mode');
        const btn = document.getElementById('btnTheme');
        if (btn) btn.innerText = '☀️ Claro';
    }
}
function toggleTheme() {
    const isDark = document.body.classList.toggle('dark-mode');
    gravarCookieTema(isDark ? 'dark' : 'light');
    const btn = document.getElementById('btnTheme');
    if (btn) btn.innerText = isDark ? '☀️ Claro' : '🌙 Escuro';
}

// ================= NAVEGAÇÃO SAAS (SIDEBAR + BOTTOM BAR) =================
function toggleMobileDrawer(forceClose = false) {
    const sb = document.getElementById('saasSidebar');
    if (!sb) return;
    if (forceClose) sb.classList.remove('mobile-open');
    else sb.classList.toggle('mobile-open');
}

function switchTab(tab, btnEl) {
    toggleMobileDrawer(true);
    document.querySelectorAll('.nav-item').forEach(b => b.classList.remove('active'));
    document.querySelectorAll('.mnav-btn').forEach(b => b.classList.remove('active'));
    document.querySelectorAll('.tab-content').forEach(c => c.classList.remove('active'));

    const targetBtn = btnEl || document.querySelector(`.nav-item[data-tab="${tab}"]`);
    if (targetBtn) targetBtn.classList.add('active');
    const mBtn = document.querySelector(`.mnav-btn[data-tab="${tab}"]`);
    if (mBtn) mBtn.classList.add('active');

    document.getElementById('tab-' + tab)?.classList.add('active');

    if (tab === 'visao') renderizarVisaoGeral();
    if (tab === 'dashboard') carregarDashboard();
    if (tab === 'estoque') { carregarInsumos(); carregarMovimentacoesEstoque(); }
    if (tab === 'clientes') carregarClientes();
    if (tab === 'caixa') carregarCaixa();
    if (tab === 'config') { carregarConfigOficina(); simularChapa(); carregarPadroesCrud(); carregarCanaisStatus(); }
}

function switchConfigSubtab(subtab, btnEl) {
    document.querySelectorAll('.sub-tab-btn').forEach(b => b.classList.remove('active'));
    document.querySelectorAll('.sub-tab-panel').forEach(p => p.classList.remove('active'));
    const btn = btnEl || document.querySelector(`.sub-tab-btn[data-subtab="${subtab}"]`);
    if (btn) btn.classList.add('active');
    document.getElementById('subtab-' + subtab)?.classList.add('active');

    if (subtab === 'padroes') carregarPadroesCrud();
    if (subtab === 'canais') carregarCanaisStatus();
    if (subtab === 'convites') { carregarConvitesAdmin(); carregarOficinasSuperAdmin(); }
}

function irParaAssistenteAudio() {
    switchTab('assistente');
    setTimeout(() => {
        const inp = document.getElementById('chatInputText');
        if (inp) inp.focus();
    }, 100);
}

// ================= AUTENTICAÇÃO, RESET & CONVITES =================
async function fazerLogin() {
    const email = document.getElementById('login-email').value.trim();
    const senha = document.getElementById('login-senha').value;
    const erroEl = document.getElementById('login-erro');
    const btn = document.getElementById('btnLoginEntrar');
    erroEl.innerText = '';
    if (!email || !senha) { erroEl.innerText = 'Informe e-mail e senha.'; return; }
    if (btn) btn.disabled = true;
    try {
        const res = await fetch('/api/auth/login', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ email, senha })
        });
        if (res.ok) {
            document.getElementById('login-senha').value = '';
            await checkAuth();
        } else {
            erroEl.innerText = 'E-mail ou senha inválidos.';
        }
    } catch {
        erroEl.innerText = 'Falha de conexão ao autenticar.';
    } finally {
        if (btn) btn.disabled = false;
    }
}

async function fazerLogout() {
    try { await fetch('/api/auth/logout', { method: 'POST' }); } catch {}
    conversas = [];
    conversaAtivaId = null;
    location.reload();
}

function alternarTelaConvite(mostrarConvite) {
    const loginView = document.getElementById('login-form-view');
    const inviteView = document.getElementById('invite-form-view');
    document.getElementById('forgot-form-view')?.classList.add('hidden');
    document.getElementById('reset-form-view')?.classList.add('hidden');
    document.getElementById('login-erro').innerText = '';
    document.getElementById('cad-erro').innerText = '';
    if (mostrarConvite) { loginView.classList.add('hidden'); inviteView.classList.remove('hidden'); }
    else { inviteView.classList.add('hidden'); loginView.classList.remove('hidden'); }
}

function alternarTelaEsqueciSenha(mostrar) {
    const loginView = document.getElementById('login-form-view');
    const forgotView = document.getElementById('forgot-form-view');
    document.getElementById('invite-form-view')?.classList.add('hidden');
    document.getElementById('reset-form-view')?.classList.add('hidden');
    document.getElementById('forgot-msg').innerText = '';
    if (mostrar) { loginView.classList.add('hidden'); forgotView.classList.remove('hidden'); }
    else { forgotView.classList.add('hidden'); loginView.classList.remove('hidden'); }
}

function voltarLoginDeReset() {
    if (window.location.search.includes('reset=')) {
        window.history.replaceState({}, document.title, window.location.pathname);
    }
    document.getElementById('reset-form-view').classList.add('hidden');
    document.getElementById('login-form-view').classList.remove('hidden');
}

async function solicitarResetSenha() {
    const email = document.getElementById('forgot-email').value.trim();
    const msgEl = document.getElementById('forgot-msg');
    const btn = document.getElementById('btnForgotEnviar');
    msgEl.innerText = '';
    if (!email) { msgEl.style.color = 'var(--danger)'; msgEl.innerText = 'Informe seu e-mail cadastrado.'; return; }
    if (btn) btn.disabled = true;
    try {
        const res = await fetch('/api/auth/esqueci-senha', {
            method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ email })
        });
        const d = await res.json().catch(() => ({}));
        msgEl.style.color = res.ok ? 'var(--success)' : 'var(--danger)';
        msgEl.innerText = d.mensagem || d.erro || 'Solicitação processada.';
    } catch {
        msgEl.style.color = 'var(--danger)'; msgEl.innerText = 'Falha de conexão.';
    } finally { if (btn) btn.disabled = false; }
}

async function confirmarRedefinicaoSenha() {
    const token = document.getElementById('reset-token').value.trim();
    const novaSenha = document.getElementById('reset-senha').value;
    const conf = document.getElementById('reset-senha-conf').value;
    const msgEl = document.getElementById('reset-msg');
    const btn = document.getElementById('btnResetSalvar');
    msgEl.innerText = '';
    if (!novaSenha || novaSenha.length < 6) { msgEl.style.color = 'var(--danger)'; msgEl.innerText = 'A senha deve ter pelo menos 6 caracteres.'; return; }
    if (novaSenha !== conf) { msgEl.style.color = 'var(--danger)'; msgEl.innerText = 'As senhas não conferem.'; return; }
    if (btn) btn.disabled = true;
    try {
        const res = await fetch('/api/auth/redefinir-senha', {
            method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ token, novaSenha })
        });
        const d = await res.json().catch(() => ({}));
        if (res.ok) { showToast('Senha redefinida com sucesso! Faça login.', 'success'); voltarLoginDeReset(); }
        else { msgEl.style.color = 'var(--danger)'; msgEl.innerText = d.erro || 'Não foi possível redefinir a senha.'; }
    } catch {
        msgEl.style.color = 'var(--danger)'; msgEl.innerText = 'Falha de conexão.';
    } finally { if (btn) btn.disabled = false; }
}

async function validarCodigoConviteInput(silencioso = false) {
    const codigo = document.getElementById('cad-codigo').value.trim().toUpperCase();
    const banner = document.getElementById('invite-info-banner');
    const erroEl = document.getElementById('cad-erro');
    const novaOficinaWrap = document.getElementById('campoNovaOficinaWrap');
    erroEl.innerText = '';
    if (!codigo) { if (!silencioso) erroEl.innerText = 'Digite o código de convite primeiro.'; return false; }

    try {
        const res = await fetch(`/api/auth/convite/validar?codigo=${encodeURIComponent(codigo)}`);
        const data = await res.json();
        if (!res.ok || !data.valido) {
            banner.innerText = 'Informe o código enviado pelo administrador para criar seu acesso.';
            banner.style.color = 'var(--text-muted)';
            novaOficinaWrap.classList.add('hidden');
            erroEl.innerText = data.erro || 'Código de convite inválido ou expirado.';
            return false;
        }
        if (data.nomeDestinatario && !document.getElementById('cad-nome').value) document.getElementById('cad-nome').value = data.nomeDestinatario;
        if (data.emailDestinatario) {
            const emailInput = document.getElementById('cad-email');
            emailInput.value = data.emailDestinatario;
            emailInput.readOnly = true;
        } else {
            document.getElementById('cad-email').readOnly = false;
        }
        if (data.tipoDestino === 'nova_oficina') {
            novaOficinaWrap.classList.remove('hidden');
            banner.innerHTML = '🏢 Convite válido para <b>abrir uma nova Marcenaria</b> no sistema!';
        } else {
            novaOficinaWrap.classList.add('hidden');
            banner.innerHTML = `✅ Convite válido para a equipe <b>${escapeHtml(data.nomeOficina || 'da Marcenaria')}</b> (${escapeHtml(data.papel)}).`;
        }
        banner.style.color = 'var(--success)';
        return true;
    } catch {
        if (!silencioso) erroEl.innerText = 'Erro de conexão ao validar convite.';
        return false;
    }
}

async function fazerCadastroComConvite() {
    const codigo = document.getElementById('cad-codigo').value.trim().toUpperCase();
    const nome = document.getElementById('cad-nome').value.trim();
    const email = document.getElementById('cad-email').value.trim();
    const senha = document.getElementById('cad-senha').value;
    const nomeOficina = document.getElementById('cad-nome-oficina').value.trim();
    const erroEl = document.getElementById('cad-erro');
    const btn = document.getElementById('btnCadastrarConvite');
    erroEl.innerText = '';
    if (!codigo) { erroEl.innerText = 'O código de convite é obrigatório.'; return; }
    if (!nome || !email || !senha) { erroEl.innerText = 'Preencha seu nome, e-mail e senha.'; return; }
    if (senha.length < 6) { erroEl.innerText = 'A senha deve ter no mínimo 6 caracteres.'; return; }

    if (btn) btn.disabled = true;
    try {
        const res = await fetch('/api/auth/cadastrar-convite', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ codigo, nome, email, senha, nomeOficina })
        });
        const data = await res.json();
        if (res.ok) {
            showToast('🎉 Conta criada com sucesso! Bem-vindo(a).', 'success');
            if (window.location.search.includes('convite=')) window.history.replaceState({}, document.title, window.location.pathname);
            document.getElementById('cad-senha').value = '';
            await checkAuth();
        } else {
            erroEl.innerText = data.erro || 'Não foi possível concluir o cadastro.';
        }
    } catch {
        erroEl.innerText = 'Falha de conexão ao realizar cadastro.';
    } finally { if (btn) btn.disabled = false; }
}

async function verificarConviteNaUrl() {
    const params = new URLSearchParams(window.location.search);
    const resetToken = params.get('reset');
    if (resetToken && resetToken.trim().length > 0) {
        document.getElementById('reset-token').value = resetToken.trim();
        document.getElementById('login-form-view').classList.add('hidden');
        document.getElementById('invite-form-view').classList.add('hidden');
        document.getElementById('forgot-form-view').classList.add('hidden');
        document.getElementById('reset-form-view').classList.remove('hidden');
        return;
    }
    const codigoUrl = params.get('convite');
    if (codigoUrl && codigoUrl.trim().length > 0) {
        document.getElementById('cad-codigo').value = codigoUrl.trim().toUpperCase();
        alternarTelaConvite(true);
        await validarCodigoConviteInput(true);
    }
}

// ================= ADMIN CONVITES & SUPER ADMIN =================
function atualizarCamposFormConvite() {
    const tipo = document.getElementById('conviteTipoDestino').value;
    const papelWrap = document.getElementById('convitePapelWrap');
    if (tipo === 'nova_oficina') {
        document.getElementById('convitePapel').value = 'admin_oficina';
        papelWrap.style.opacity = '0.6';
        document.getElementById('convitePapel').disabled = true;
    } else {
        papelWrap.style.opacity = '1';
        document.getElementById('convitePapel').disabled = false;
    }
}

function montarMensagemConvite(codigo, link, nomeDest) {
    const saudacao = nomeDest ? `Olá ${nomeDest}! ` : 'Olá! ';
    return `${saudacao}Você recebeu um convite de acesso ao Marcenaria Pro ERP.\n\n🎟️ Código: ${codigo}\n🔗 Acesse para criar sua senha: ${link}`;
}

async function gerarNovoConvite() {
    const btn = document.getElementById('btnGerarConvite');
    const tipoDestino = document.getElementById('conviteTipoDestino').value;
    const papel = document.getElementById('convitePapel').value;
    const nomeDestinatario = document.getElementById('conviteNomeDest').value.trim();
    const emailDestinatario = document.getElementById('conviteEmailDest').value.trim();
    const whatsapp = document.getElementById('conviteWhatsappDest').value.replace(/\D/g, '');
    const validadeDias = parseInt(document.getElementById('conviteValidadeDias').value) || 7;

    if (btn) btn.disabled = true;
    try {
        const res = await fetch('/api/web/admin/convites', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ tipoDestino, papel, nomeDestinatario, emailDestinatario, validadeDias })
        });
        const data = await res.json();
        if (!res.ok) { showToast(data.erro || 'Não foi possível gerar o convite.', 'error'); return; }

        ultimoConviteGerado = { ...data, whatsapp };
        document.getElementById('conviteGeradoCodigo').innerText = data.codigo;
        document.getElementById('conviteGeradoLink').innerText = data.link;
        document.getElementById('conviteGeradoBox').classList.remove('hidden');
        showToast(`🎟️ Convite ${data.codigo} gerado!`, 'success');
        await carregarConvitesAdmin();
    } catch { showToast('Erro de conexão ao gerar convite.', 'error'); }
    finally { if (btn) btn.disabled = false; }
}

async function copiarLinkConviteAtual() {
    if (!ultimoConviteGerado) return;
    await navigator.clipboard.writeText(ultimoConviteGerado.link);
    showToast('📋 Link de convite copiado!', 'success');
}

function enviarConviteWhatsAppAtual() {
    if (!ultimoConviteGerado) return;
    const msg = montarMensagemConvite(ultimoConviteGerado.codigo, ultimoConviteGerado.link, ultimoConviteGerado.nomeDestinatario);
    const fone = (ultimoConviteGerado.whatsapp || '').replace(/\D/g, '');
    const destino = fone.length >= 10 ? (fone.startsWith('55') ? fone : '55' + fone) : '';
    window.open(`https://wa.me/${destino}?text=${encodeURIComponent(msg)}`, '_blank');
}

function enviarConviteEmailAtual() {
    if (!ultimoConviteGerado) return;
    const assunto = 'Seu convite de acesso — Marcenaria Pro ERP';
    const corpo = montarMensagemConvite(ultimoConviteGerado.codigo, ultimoConviteGerado.link, ultimoConviteGerado.nomeDestinatario);
    const dest = ultimoConviteGerado.emailDestinatario || '';
    window.location.href = `mailto:${encodeURIComponent(dest)}?subject=${encodeURIComponent(assunto)}&body=${encodeURIComponent(corpo)}`;
}

async function copiarTextoConvite(texto, msgToast) {
    await navigator.clipboard.writeText(texto);
    showToast(msgToast || 'Copiado!', 'success');
}

function abrirWhatsAppConvite(codigo, link, nomeDest) {
    const msg = montarMensagemConvite(codigo, link, nomeDest);
    window.open(`https://wa.me/?text=${encodeURIComponent(msg)}`, '_blank');
}

async function carregarConvitesAdmin() {
    const tbConvites = document.querySelector('#tabelaConvitesAdmin tbody');
    const tbUsuarios = document.querySelector('#tabelaUsuariosOficina tbody');
    if (!tbConvites || !tbUsuarios) return;
    try {
        const res = await fetch('/api/web/admin/convites');
        if (!res.ok) return;
        const data = await res.json();
        const convites = data.convites || [];
        const usuarios = data.usuarios || [];

        tbUsuarios.innerHTML = usuarios.length === 0
            ? '<tr><td colspan="4" style="text-align:center; color:var(--text-muted);">Nenhum usuário encontrado.</td></tr>'
            : usuarios.map(u => {
                const ehProprio = usuarioLogadoAtual && usuarioLogadoAtual.id === u.id;
                const statusBadge = u.ativo ? '<span class="badge">Ativo</span>' : '<span class="badge-danger">Bloqueado</span>';
                const papelBadge = ['admin_oficina', 'admin_master', 'super_admin'].includes(u.papel)
                    ? `<span class="badge-purple">${escapeHtml(u.papel)}</span>`
                    : `<span class="badge-primary">${escapeHtml(u.papel)}</span>`;
                const btnAcao = ehProprio
                    ? '<span style="font-size:11.5px; color:var(--text-muted);">Você</span>'
                    : `<div style="display:flex; gap:6px; flex-wrap:wrap;">
                           <button class="btn-sm btn-outline" onclick="gerarLinkResetUsuario('${u.id}')">🔑 Resetar</button>
                           <button class="btn-sm ${u.ativo ? 'btn-danger-outline' : 'btn-outline'}" onclick="alternarAtivoUsuario('${u.id}', ${!u.ativo})">${u.ativo ? 'Bloquear' : 'Reativar'}</button>
                       </div>`;
                return `<tr><td><b>${escapeHtml(u.nome)}</b><br><span style="font-size:11.5px; color:var(--text-muted);">${escapeHtml(u.email)}</span></td><td>${papelBadge}</td><td>${statusBadge}</td><td>${btnAcao}</td></tr>`;
            }).join('');

        tbConvites.innerHTML = convites.length === 0
            ? '<tr><td colspan="6" style="text-align:center; color:var(--text-muted);">Nenhum convite emitido ainda.</td></tr>'
            : convites.map(c => {
                const link = `${window.location.origin}/?convite=${encodeURIComponent(c.codigo)}`;
                const dest = (c.nomeDestinatario || c.emailDestinatario)
                    ? `${escapeHtml(c.nomeDestinatario || '')}${c.emailDestinatario ? `<br><span style="font-size:11px; color:var(--text-muted);">${escapeHtml(c.emailDestinatario)}</span>` : ''}`
                    : '<span style="color:var(--text-muted);">Qualquer convidado</span>';
                const tipoLabel = c.tipoDestino === 'nova_oficina' ? '🏢 Nova Marcenaria' : '👥 Mesma Oficina';
                const expiraData = c.expiraEm ? new Date(c.expiraEm).toLocaleDateString('pt-BR') : '-';
                let badgeStatus = '<span class="badge">Pendente</span>';
                if (c.status === 'usado') badgeStatus = '<span class="badge-primary">Utilizado</span>';
                else if (c.status === 'revogado') badgeStatus = '<span class="badge-danger">Revogado</span>';
                else if (c.status === 'expirado') badgeStatus = '<span class="badge-warning">Expirado</span>';
                const codigoSafe = escapeHtml(c.codigo);
                const nomeSafe = escapeHtml(c.nomeDestinatario || '').replace(/'/g, "\\'");
                const linkSafe = escapeHtml(link).replace(/'/g, "\\'");
                const acoes = c.status === 'pendente'
                    ? `<div style="display:flex; gap:6px; flex-wrap:wrap;">
                           <button class="btn-sm btn-outline" onclick="copiarTextoConvite('${linkSafe}', '📋 Link copiado!')">📋 Link</button>
                           <button class="btn-sm" style="background:#10B981;" onclick="abrirWhatsAppConvite('${codigoSafe}', '${linkSafe}', '${nomeSafe}')">📲 WhatsApp</button>
                           <button class="btn-sm btn-danger-outline" onclick="revogarConviteAdmin('${c.id}', '${codigoSafe}')">Revogar</button>
                       </div>`
                    : '<span style="font-size:11.5px; color:var(--text-muted);">—</span>';
                return `<tr><td style="font-family:monospace; font-weight:700;">${codigoSafe}</td><td>${dest}</td><td>${tipoLabel}<br><span style="font-size:11px; color:var(--text-muted);">${escapeHtml(c.papel)}</span></td><td>${expiraData}</td><td>${badgeStatus}</td><td>${acoes}</td></tr>`;
            }).join('');
    } catch (e) { console.error('Erro convites:', e); }
}

function revogarConviteAdmin(id, codigo) {
    pedirConfirmacao('Revogar Convite', `Deseja cancelar o convite "${codigo}"?`, async () => {
        const res = await fetch(`/api/web/admin/convites/${id}`, { method: 'DELETE' });
        if (res.ok) { showToast('Convite revogado.', 'success'); carregarConvitesAdmin(); }
        else showToast('Não foi possível revogar o convite.', 'error');
    });
}

async function gerarLinkResetUsuario(id) {
    const res = await fetch(`/api/web/admin/usuarios/${id}/reset-senha`, { method: 'POST' });
    const d = await res.json().catch(() => ({}));
    if (!res.ok) { showToast(d.erro || 'Erro ao gerar link de redefinição.', 'error'); return; }
    if (navigator.clipboard && d.link) await navigator.clipboard.writeText(d.link).catch(() => {});
    showToast(`🔑 Link de reset para ${d.nome} copiado (válido por 1h)!`, 'success');
}

async function carregarOficinasSuperAdmin() {
    const card = document.getElementById('superAdminOficinasCard');
    const tbody = document.querySelector('#tabelaSuperAdminOficinas tbody');
    if (!card || !tbody) return;
    const ehSuper = usuarioLogadoAtual && (usuarioLogadoAtual.papel === 'super_admin' || usuarioLogadoAtual.papel === 'admin_master');
    card.classList.toggle('hidden', !ehSuper);
    if (!ehSuper) return;
    try {
        const res = await fetch('/api/web/superadmin/oficinas');
        if (!res.ok) return;
        const lista = await res.json();
        tbody.innerHTML = !Array.isArray(lista) || lista.length === 0
            ? '<tr><td colspan="4" style="text-align:center; color:var(--text-muted);">Nenhuma oficina encontrada.</td></tr>'
            : lista.map(o => `<tr><td><b>${escapeHtml(o.nome)}</b><br><span style="font-size:10.5px; font-family:monospace; color:var(--text-muted);">${escapeHtml(o.id)}</span></td><td><span class="badge-primary">${escapeHtml(o.nicho || 'marcenaria')}</span></td><td>${escapeHtml(o.contato || '—')}</td><td>${o.criadoEm ? new Date(o.criadoEm).toLocaleDateString('pt-BR') : '—'}</td></tr>`).join('');
    } catch (e) { console.error('Erro superadmin:', e); }
}

async function carregarCanaisStatus() {
    const origin = window.location.origin;
    const webhookEl = document.getElementById('webhookUrlPreview');
    if (webhookEl) webhookEl.innerText = `${origin}/webhook/whatsapp`;
    try {
        const res = await fetch('/api/web/canais/status');
        if (!res.ok) return;
        const d = await res.json();
        const tgBox = document.getElementById('telegramCanalInfo');
        if (tgBox) {
            if (d.telegramHabilitado && d.telegramBotUsername) {
                const bot = escapeHtml(d.telegramBotUsername);
                tgBox.innerHTML = `<b>Bot:</b> <a href="https://t.me/${bot}" target="_blank" style="color:var(--primary); font-weight:600;">@${bot}</a><br><b>Status:</b> <span class="badge">Ativo</span>`;
            } else if (d.telegramHabilitado) {
                tgBox.innerHTML = `<b>Status:</b> <span class="badge">Ativo</span><br><span style="font-size:12px; color:var(--text-muted);">Username público não configurado em Telegram:BotUsername.</span>`;
            } else {
                tgBox.innerHTML = `<b>Status:</b> <span class="badge-warning">Desativado neste ambiente</span>`;
            }
        }
        const mcpBox = document.getElementById('mcpSnippet');
        if (mcpBox) {
            mcpBox.innerText = d.mcpHabilitado
                ? `URL: ${origin}/mcp\nHeader: Authorization: Bearer <sua_chave_mcp_configurada>\nFerramentas: criar_orcamento, listar_insumos, ajustar_estoque_insumo, alterar_status_orcamento, obter_pedido_madeireira, consultar_estoque, consultar_padroes, listar_orcamentos, consultar_cliente, resumo_do_caixa`
                : 'Servidor MCP desativado neste ambiente (configure Mcp:ApiKey e Oficina:Id no servidor para habilitar).';
        }
    } catch (e) { console.error('Erro canais:', e); }
}

async function alternarAtivoUsuario(id, ativo) {
    const res = await fetch(`/api/web/admin/usuarios/${id}/ativo`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ativo })
    });
    if (res.ok) { showToast(ativo ? 'Usuário reativado.' : 'Usuário bloqueado.', 'success'); carregarConvitesAdmin(); }
    else { const d = await res.json().catch(() => ({})); showToast(d.erro || 'Erro ao atualizar usuário.', 'error'); }
}

async function checkAuth() {
    try {
        const res = await fetch('/api/auth/me');
        if (res.ok) {
            const user = await res.json();
            usuarioLogadoAtual = user;
            const nomeExibicao = user.nome || user.email || 'Operador';
            document.getElementById('user-info').innerText = `${nomeExibicao} · ${user.papel}`;
            document.getElementById('login-screen').classList.add('hidden');
            document.getElementById('main-app').classList.remove('hidden');

            const ehAdmin = ['admin_oficina', 'admin_master', 'super_admin'].includes(user.papel);
            const ehSuper = ['super_admin', 'admin_master'].includes(user.papel);
            const subBtnConvites = document.getElementById('subBtnConvites');
            if (subBtnConvites) subBtnConvites.classList.toggle('hidden', !ehAdmin);

            const optNovaOficina = document.getElementById('optNovaOficina');
            if (optNovaOficina) {
                optNovaOficina.classList.toggle('hidden', !ehSuper);
                optNovaOficina.disabled = !ehSuper;
                if (!ehSuper && document.getElementById('conviteTipoDestino')) {
                    document.getElementById('conviteTipoDestino').value = 'mesma_oficina';
                }
            }

            await carregarConfigOficina();
            await carregarConversas();
            ['buscaOrcamentos', 'buscaInsumos', 'buscaClientes'].forEach(id => {
                const el = document.getElementById(id);
                if (el) el.value = '';
            });
            await Promise.all([carregarInsumos(), carregarDashboard(), carregarClientes(), carregarCaixa()]);
            renderizarVisaoGeral();
            carregarPadroesCrud();
            carregarCanaisStatus();
            if (ehAdmin) carregarConvitesAdmin();
            if (ehSuper) carregarOficinasSuperAdmin();
            testarConexaoIa(false);
        } else {
            usuarioLogadoAtual = null;
            conversas = [];
            conversaAtivaId = null;
            document.getElementById('main-app').classList.add('hidden');
            document.getElementById('login-screen').classList.remove('hidden');
            await verificarConviteNaUrl();
        }
    } catch (e) {
        console.error('Erro checkAuth:', e);
        document.getElementById('main-app').classList.add('hidden');
        document.getElementById('login-screen').classList.remove('hidden');
    }
}

window.onload = async () => {
    initTheme();
    await checkAuth();
};
