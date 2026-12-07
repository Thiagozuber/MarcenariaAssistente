# Regras do Projeto MarcenariaAssistente

Este projeto é um SaaS multi-tenant desenvolvido em .NET 10 e hospedado no Render. Toda alteração deve seguir uma visão sistêmica de ponta a ponta.

## Regras Obrigatórias de Desenvolvimento

### 1. Visão Sistêmica e Integridade
- **Ponta a Ponta:** Sempre analise o impacto da mudança em: Banco de Dados (Supabase), Backend (.NET), Segurança, Integrações, Deploy e Frontend (UI/UX).
- **Verificação de Edições:** Antes de editar, verifique o contexto. Se uma edição falhar, releia o arquivo antes de tentar novamente.
- **Compilação Obrigatória:** Após qualquer alteração no backend, execute `dotnet build` e confirme o sucesso antes de concluir a interação.

### 2. Segurança e Multi-tenancy
- **Isolamento (Multi-tenant):** Nunca remova ou ignore o `oficina_id` nas queries ao Supabase. Todo acesso a dados deve ser filtrado pelo `oficina_id` injetado pelo `TenantContext`.
- **Autenticação:** As rotas de negócio (`/api/web/*`) devem ser protegidas pelo middleware de autenticação (Cookie `sessao` via `AuthService`).
- **Segurança de Dados:** Senhas devem ser armazenadas com `BCrypt`. Chaves de API de terceiros (Gemini/Groq) devem ser armazenadas de forma criptografada (AES-256).
- **Localhost vs. Produção:** A flag `Secure` do cookie de sessão deve ser condicional (`ctx.Request.IsHttps`) para funcionar em HTTP local e HTTPS no Render.

### 3. Tratamento de Erros
- **Amigabilidade:** Evite exceções não tratadas que derrubam o processo (500). Retorne respostas JSON (`400`, `409`, `401`) com mensagens de erro claras e amigáveis ao usuário final.
- **Feedback:** Sempre que uma operação falhar, explique o motivo técnico e o que deve ser feito (ex: "E-mail já cadastrado", "Falha de conexão com IA").

### 4. Limpeza e Organização
- **Arquivos Temporários:** Não deixe arquivos de script de teste (`.cs` soltos) na raiz.

# Regras Obrigatórias do Projeto — MarcenariaAssistente (SaaS)

## 1. Visão Sistêmica de Ponta a Ponta
- Antes de propor ou alterar qualquer código, analise o impacto completo na cadeia:
  **Banco de Dados (Supabase) ➔ Backend/Regras de Negócio (C#) ➔ Segurança/Autenticação/Tenant ➔ API/Rotas ➔ Frontend (HTML/JS) ➔ Experiência do Usuário**.
- Explique sempre o que muda em cada camada e o que pode quebrar ou exigir ajuste em outras partes do sistema.

## 2. Disciplina de Execução e Qualidade
- **Passos pequenos e incrementais:** nunca refatore várias áreas grandes de uma única vez sem aprovação.
- **Confirme que cada edição foi aplicada:** se qualquer edição de arquivo falhar (`Couldn't edit file`), leia o arquivo novamente e reaplique antes de concluir a tarefa.
- **Build obrigatório antes de encerrar:** sempre execute `dotnet build` após alterar código C# e só declare a tarefa concluída se compilar com 0 erros.
- **Limpeza do repositório:** nunca deixe arquivos temporários ou de teste soltos na raiz do projeto (ex.: geradores de hash avulsos).

## 3. Regras de Arquitetura SaaS & Segurança
- **Isolamento Multi-tenant:** toda consulta ou gravação de dados de negócio deve respeitar o `oficina_id` do usuário autenticado via `TenantContext` (nunca usar IDs fixos de oficina).
- **Segredos e Chaves de API:** senhas sempre com hash seguro (BCrypt) e chaves de API de clientes (Gemini, Groq, OpenAI) sempre criptografadas no banco (AES-256) e nunca exibidas em texto claro no frontend após salvas.
- **Compatibilidade Local vs. Produção (Render):** cookies e configurações HTTPS devem funcionar tanto em `http://localhost` (ambiente Development) quanto atrás de proxy reverso HTTPS no Render.
- **Tratamento de Erros Amigável:** erros esperados (e-mail duplicado, não autorizado, dados inválidos) devem retornar status HTTP adequado (`400`, `401`, `409`) com JSON claro (`{ "erro": "..." }`), sem estourar exceção `500` não tratada.

## 4. Roteiro de Teste Pós-Alteração
- Ao finalizar qualquer entrega, informe exatamente:
  1. Quais arquivos foram criados/alterados.
  2. Se o `dotnet build` passou sem erros.
  3. O passo a passo curto para testar na porta configurada (`launchSettings.json`) e o que observar se algo falhar.