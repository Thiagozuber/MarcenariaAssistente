# Plano de Ação SaaS — MarcenariaAssistente

Roadmap reorganizado em **5 etapas sequenciais por ordem de dependência e prioridade**, cobrindo os 21 pontos aprovados (com o item 2 — Chave de IA por oficina — reservado apenas como estrutura de banco e comentário para ativação futura).

> **Regra de validação:** Sem criação de arquivos de teste automatizado; os testes são realizados diretamente na aplicação após `dotnet build` com 0 erros.

---

## Etapa 1 (Crítica) — Segurança, Banco Base e Limpeza
*Itens: 1, 3, 4, 5, 6, 7, 8 (+ estrutura reservada/comentada do item 2)*

- [x] **Banco de Dados (`010_seguranca_base.sql` e `011_clientes_caixa.sql`):**
  - [x] Adicionar `nicho` (`'marcenaria'`) e colunas reservadas de chaves de IA em `oficinas` (item 1 e preparação do item 2).
  - [x] Adicionar `controlar_estoque` em `insumos` (item 3).
  - [x] Criar tabelas `usuarios_reset_senha`, `clientes` (com `cliente_id` em `orcamentos`) e `caixa_movimentacoes`.
- [x] **Blindagem e Acessos (`AuthService.cs`, `SupabaseRepositorio.cs`, `Program.cs`):**
  - [x] Exigir `oficina_id` na atualização de status de orçamento e nota fiscal, e remover fallback hardcoded de segredo de sessão em produção (item 7).
  - [x] Restringir convite `nova_oficina` apenas ao `super_admin` e criar rota de visualização global de oficinas para o Super Admin (itens 5 e 6).
  - [x] Implementar fluxo de "Esqueci a senha" / reset pelo administrador (item 4).
  - [x] Limpar placeholders (`@MarcenariaAssistentbot`, `SEU_MCP_API_KEY`), remover stub `/api/web/operador` e fazer entrada de áudio de insumo retornar prévia antes de gravar (item 8).
  - [x] Deixar estrutura de chaves de IA por oficina apenas comentada/marcada como *Em breve* (item 2).

---

## Etapa 2 (Alta) — Higiene de Estoque e Duplicados
*Itens: 10, 16*

- [x] Bloquear cadastro duplicado de insumo ou padrão construtivo com nome normalizado parecido na mesma oficina (HTTP `409`), sem confundir espessuras (`15mm` vs `18mm`), e criar endpoint/botão para **mesclar duplicados** (item 10).
- [x] Expor consulta do **histórico de movimentações de estoque** (entradas, saídas e orçamento de origem) e respeitar a flag `controlar_estoque` nos alertas de falta (itens 3 e 16).

---

## Etapa 3 (Alta) — Core de Negócio: Clientes e Caixa
*Itens: 11, 12, 13, 14, 15*

- [x] CRUD de **Clientes** (nome, WhatsApp, endereço, observações), vínculo automático ao salvar orçamento e consulta de histórico completo + saldo a receber por cliente (itens 11 e 12).
- [x] CRUD de **Caixa** (entradas, saídas, categoria, forma de pagamento, vínculo com orçamento) e cálculo do resumo mensal (recebido, despesas, saldo e a receber) (itens 13 e 14).
- [x] Na aprovação de orçamento, exibir confirmação na tela antes da baixa automática de estoque, oferecendo atalho para lançar o sinal/entrada no Caixa (item 15).

---

## Etapa 4 (Média-Alta) — IA Conectada a Clientes, Caixa e Canais
*Item: 9*

- [x] Adicionar ferramentas de leitura `consultar_cliente` (histórico + quanto falta pagar) e `resumo_do_caixa` (fluxo do mês + a receber).
- [x] Adicionar intenção de escrita `lancamento_caixa` sempre gerando cartão de prévia e exigindo confirmação antes de salvar.
- [x] Estender o fluxo obrigatório de prévia + aprovação para o canal do Telegram (`ConversaService`).

---

## Etapa 5 (Média) — Novo Layout SaaS, Mobile-First e Prévia de PDF
*Itens: 17, 18, 19, 20, 21, 22*

- [x] Separar o HTML monolítico em CSS e JS modulares sem build step/Node (item 17).
- [x] Substituir abas horizontais por **Sidebar fixa (desktop)** e **Bottom Bar (mobile)** sem rolagem lateral, organizando nas **7 telas**: *Visão Geral, Assistente IA, Orçamentos, Estoque, Clientes, Caixa e Configurações* (itens 18 e 19).
- [x] Criar tela inicial **Visão Geral** com 4 cards de KPIs + atalho de áudio (item 20).
- [x] Limpar a tabela de **Orçamentos** (corrigir seletor de status cortado e consolidar botões por linha) e abrir **Prévia de PDF em modal** (`?inline=true`) antes de baixar ou enviar no WhatsApp (itens 21 e 22).

---

## Etapa 6 (Prioridade 1 — Hardening) — Segurança, Multi-Tenant, CSRF, Sessão Ativa, Cadastro Atômico e Webhooks
- [x] **Banco de Dados (`012_hardening_atomicidade.sql`):** adicionar `estoque_baixado` em `orcamentos` e RPC transacional `fn_cadastrar_por_convite` (`FOR UPDATE`, zero órfãos).
- [x] **Sessão Ativa, CSRF e Escopo Admin (`AuthService.cs`, `Program.cs`, `app-core.js`):** revalidar `usuario.Ativo` com invalidação imediata ao bloquear; adicionar proteção CSRF (`csrf_token` + `X-CSRF-Token`) apenas em rotas autenticadas por cookie (`/api/web/*` e `/api/auth/logout`), sem afetar `/telegram/webhook`, `/webhook/whatsapp` ou `/health`.
- [x] **Bootstrap Super Admin & Webhooks:** criar bootstrap opcional do primeiro `super_admin` no startup; implementar WhatsApp Dual-API (`GET`/`POST /webhook/whatsapp` para Meta Cloud API + Evolution API) sem quebrar startup/Telegram se não configurado.
- [x] **Limpeza `README.md`:** remover token exposto do bot Telegram e documentar migrações (`001` a `012`) e variáveis de ambiente.

## Etapa 7 (Prioridade 2 — Hardening) — Ciclo Atômico de Estoque, Fabricação, Entrega e Entradas
- [x] Referência confiável de `InsumoId` em `LinhaCusto` (`MotorOrcamento.cs`).
- [x] RPC transacional `fn_transicionar_status_orcamento` para baixa/estorno atômicos, bloqueio por saldo insuficiente (com override explícito) e regras corretas de fabricação/entrega/cancelamento.
- [x] Persistência de `notas_fiscais` no web com validação `quantidade > 0` e `preco >= 0`, áudio de compra em fala comum e reconhecimento de foto de produto/insumo.

## Etapa 8 (Prioridade 3 — Hardening) — Onboarding, Tooltips, Erros HTTP, Diagnóstico Real de IA e PDF
- [x] Guia "Primeiros Passos" na Visão Geral + tooltips explicativos (`.help-tip`) nas 7 telas.
- [x] Padronizar retornos de erro HTTP (sem HTTP 200 com detalhe técnico de exceção em `/api/web/assistente`).
- [x] Diagnóstico real do Groq (`GroqOk` via ping HTTP real) e prévia de PDF sem alterar `rascunho` para `enviado` + estabilidade de fontes no Render.
