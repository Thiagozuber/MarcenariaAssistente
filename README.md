# MarcenariaAssistente 🪚🤖

Assistente com IA para pequenos e médios marceneiros no Brasil.
Calcula orçamentos completos a partir de mensagens de áudio ou texto e atualiza custos de insumos através de fotos de notas fiscais.

---

## 🚀 Arquitetura & Stack

- **Linguagem & Framework:** C# / .NET 10 (Web API Minimal)
- **Banco de Dados & Storage:** Supabase (PostgreSQL + PostgREST + RPC + Row Level Security)
- **IA Multimodal:** Google Gemini 2.5 Flash via REST API (visão de nota fiscal + entendimento de áudio + estruturação JSON)
- **Cálculo de Orçamento:** Motor determinístico em C# puro (evita alucinação de preços por IA)
- **Geração de PDF:** QuestPDF (C# nativo sem Chromium headless)
- **Canais:** Telegram Bot API (webhook em produção, polling local) + Protocolo MCP (Model Context Protocol) para integração com Claude/Antigravity
- **Hospedagem:** Docker no Render.com (Tier gratuito, 512 MB RAM com GC otimizado)

---

## 🗄️ Configuração do Banco (Supabase)

1. Acesse o **SQL Editor** do projeto Supabase (`https://ybfsgnbokcwwkazaozun.supabase.co`).
2. Execute o script contido em:
   [`database/001_schema.sql`](file:///C:/Projetos/MarcenariaAssistente/database/001_schema.sql)
3. Execute a carga inicial de oficina e insumos padrão com:
   [`database/002_seed.sql`](file:///C:/Projetos/MarcenariaAssistente/database/002_seed.sql)
4. Copie o `id` da oficina gerada para a variável `Oficina__Id`.

---

## 🔐 Configuração das Variáveis de Ambiente

### Para Desenvolvimento Local (User Secrets)
No terminal, dentro de `src/MarcenariaAssistente.Api`:

```bash
dotnet user-secrets set "Supabase:Url" "https://ybfsgnbokcwwkazaozun.supabase.co"
dotnet user-secrets set "Supabase:SecretKey" "<sua-chave-service-role-sb_secret_...>"
dotnet user-secrets set "Gemini:ApiKey" "<sua-chave-google-ai-studio>"
dotnet user-secrets set "Telegram:BotToken" "9216664832:AAHxPGRg_deVncDLl1tV7HUgLr3HcTlsztA"
dotnet user-secrets set "Telegram:WebhookSecret" "UmSegredoForteDeWebhookTelegram123"
dotnet user-secrets set "Oficina:Id" "<guid-da-oficina-criada>"
dotnet user-secrets set "Mcp:ApiKey" "<segredo-opcional-para-mcp>"
```

*(Com `Telegram:PublicUrl` vazio, o bot iniciará automaticamente em modo **Long Polling** para você testar no Telegram sem precisar de túnel ngrok).*

### Para Produção no Render.com
No painel do Render (Environment Variables):

| Variável | Valor |
| --- | --- |
| `Supabase__Url` | `https://ybfsgnbokcwwkazaozun.supabase.co` |
| `Supabase__SecretKey` | *[Sua chave service_role sb_secret_...]* |
| `Gemini__ApiKey` | *[Sua chave do Google AI Studio]* |
| `Telegram__BotToken` | `9216664832:AAHxPGRg_deVncDLl1tV7HUgLr3HcTlsztA` |
| `Telegram__WebhookSecret` | *[Token de segurança aleatório, mín 24 chars]* |
| `Telegram__PublicUrl` | `https://<seu-app>.onrender.com` |
| `Oficina__Id` | *[UUID gerado pelo script seed]* |
| `Mcp__ApiKey` | *[Token Bearer para agentes IA]* |

---

## 📲 Como Usar no Telegram

1. Inicie conversa com **`@MarcenariaAssistentbot`**.
2. Digite `/start` ou `/ajuda`. Se o bot responder com acesso não autorizado e exibir seu `identificador_externo`, insira-o na tabela `operadores` do Supabase para liberar o acesso.
3. **Enviar Nota Fiscal:** Envie foto ou PDF da nota fiscal da madeireira. A IA extrairá os itens e preços unitários e pedirá confirmação com botões `[✅ Salvar preços]` e `[❌ Descartar]`.
4. **Pedir Orçamento:** Mande áudio ou texto simples:
   > *"Orçamento pro Sr. Carlos de um balcão de cozinha de 2 metros por 85cm de altura e 55cm de profundidade, 2 portas e 3 gavetas, MDF branco 15mm, vai levar 2 dias pra fazer"*
5. O bot responde imediatamente com o **resumo interno de custos** (chapas, fitas, ferragens, mão de obra, margem) e um botão **`[📄 Gerar PDF do cliente]`**.
6. Ao clicar no botão, o bot gera e devolve o **PDF profissional estilizado** sem expor custos ou margem ao cliente final.
