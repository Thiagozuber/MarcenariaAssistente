# MarcenariaAssistente 🪚🤖

SaaS multi-tenant com IA para pequenos e médios marceneiros no Brasil.
Calcula orçamentos completos a partir de áudio, texto, fotos/PDFs de plantas ou notas fiscais, com gestão de estoque, clientes, fluxo de caixa e geração de PDFs sem expor custos internos ao cliente final.

---

## 🚀 Arquitetura & Stack

- **Linguagem & Framework:** C# / .NET 10 (Web API Minimal)
- **Banco de Dados:** Supabase (PostgreSQL + PostgREST + RPC + Row Level Security)
- **IA Multimodal:** Google Gemini + Groq (Whisper para áudio e LLM rápido para estruturação JSON)
- **Cálculo de Orçamento:** Motor determinístico em C# puro (evita alucinação de preços)
- **Geração de PDF:** QuestPDF (C# nativo sem Chromium headless)
- **Canais:** Web SaaS, Telegram Bot API (webhook em produção, polling local), WhatsApp Dual-API (Meta Cloud API + Evolution API) e Protocolo MCP
- **Hospedagem:** Docker no Render.com

---

## 🗄️ Configuração do Banco (Supabase)

Acesse o **SQL Editor** do seu projeto Supabase e execute os scripts **em ordem numérica**:

1. `database/001_schema.sql` — Schema inicial multi-tenant e RPC `upsert_insumo`
2. `database/002_seed.sql` — Carga inicial de exemplo (oficina e insumos padrão)
3. `database/003_estoque_status.sql` — Saldo, estoque mínimo, movimentações e status de orçamento
4. `database/004_diretrizes_mestre.sql` — Diretrizes construtivas da oficina
5. `database/005_padroes_crud.sql` — CRUD de padrões construtivos
6. `database/006_white_label.sql` — Cor primária white-label
7. `database/007_keepalive.sql` — Configuração opcional de keep-alive
8. `database/008_chat_persistencia.sql` — Persistência de conversas e mensagens do chat
9. `database/009_convites.sql` — Tabela `usuarios` e cadastro restrito por convite
10. `database/010_seguranca_base.sql` — Nicho, controle de estoque por item e reset de senha
11. `database/011_clientes_caixa.sql` — Módulos Clientes e Caixa
12. `database/012_hardening_atomicidade.sql` — Controle de `estoque_baixado` e RPC transacional `fn_cadastrar_por_convite`
13. `database/013_estoque_atomico.sql` — RPC transacional `fn_transicionar_status_orcamento` (baixa/estorno atômicos)
14. `database/014_mao_de_obra_config.sql` — Configuração `usar_dias_mao_de_obra` por oficina

---

## 🔐 Configuração das Variáveis de Ambiente

> **Importante:** Nunca coloque tokens ou senhas reais no repositório. Configure via `dotnet user-secrets` localmente ou no painel do Render em produção.

### Desenvolvimento Local (User Secrets)
No terminal, dentro de `src/MarcenariaAssistente.Api`:

```bash
dotnet user-secrets set "Supabase:Url" "https://<seu-projeto>.supabase.co"
dotnet user-secrets set "Supabase:SecretKey" "<sua-chave-service-role>"
dotnet user-secrets set "Auth:CookieSecret" "<segredo-aleatorio-min-32-caracteres>"
dotnet user-secrets set "Gemini:ApiKey" "<sua-chave-google-ai-studio>"
dotnet user-secrets set "Groq:ApiKey" "<sua-chave-groq>"
dotnet user-secrets set "Telegram:BotToken" "<seu-token-gerado-no-botfather>"
dotnet user-secrets set "Telegram:WebhookSecret" "<segredo-telegram-min-24-chars>"
dotnet user-secrets set "Bootstrap:SuperAdminEmail" "<email-do-primeiro-super-admin>"
dotnet user-secrets set "Bootstrap:SuperAdminPassword" "<senha-forte-min-6-chars>"
```

### Produção no Render.com (Environment Variables)

| Variável | Descrição |
| --- | --- |
| `Supabase__Url` | URL do projeto Supabase |
| `Supabase__SecretKey` | Chave `service_role` do Supabase |
| `AUTH_COOKIE_SECRET` | Segredo HMAC-SHA256 para assinar cookies de sessão (obrigatório, mín. 32 chars) |
| `Gemini__ApiKey` | Chave do Google AI Studio |
| `Groq__ApiKey` | Chave da API Groq (Whisper + texto rápido) |
| `Telegram__BotToken` | Token do BotFather *(opcional se `Telegram__Habilitado=false`)* |
| `Telegram__WebhookSecret` | Segredo aleatório do webhook Telegram (mín. 24 chars) |
| `Telegram__PublicUrl` | URL pública no Render (ex.: `https://<seu-app>.onrender.com`) |
| `Telegram__BotUsername` | Username público do bot sem `@` (exibição na aba Canais) |
| `WhatsApp__VerifyToken` | *(Opcional)* Token de verificação `GET /webhook/whatsapp` (Meta Cloud API) |
| `WhatsApp__AppSecret` | *(Opcional)* App Secret da Meta para validar `X-Hub-Signature-256` |
| `WhatsApp__WebhookSecret` | *(Opcional)* Segredo para validar header `apikey` / `X-Webhook-Secret` (Evolution API) |
| `Bootstrap__SuperAdminEmail` | *(Opcional)* Cria o primeiro `super_admin` automaticamente se ainda não existir |
| `Bootstrap__SuperAdminPassword` | *(Opcional)* Senha do primeiro `super_admin` |
| `Oficina__Id` / `Mcp__ApiKey` | *(Opcionais)* Habilitam o endpoint `/mcp` |
