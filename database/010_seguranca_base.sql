-- =====================================================================
-- Migration 010: Segurança Base, Nicho, Controle de Estoque e Reset de Senha
-- Idempotente (pode rodar mais de uma vez no SQL Editor do Supabase).
-- =====================================================================

-- 1. Nicho do negócio (prepara motor replicável: marcenaria, padaria, etc.)
alter table public.oficinas
    add column if not exists nicho text not null default 'marcenaria';

-- 2. [FUTURO - Item 2] Colunas reservadas para chaves de IA por oficina (BYOK - ainda não ativado)
alter table public.oficinas
    add column if not exists gemini_api_key_enc text null;
alter table public.oficinas
    add column if not exists groq_api_key_enc text null;
alter table public.oficinas
    add column if not exists ia_provedor_preferido text not null default 'auto';

-- 3. Flag de controle de estoque por insumo (evita falso alerta de zerado em itens sob demanda)
alter table public.insumos
    add column if not exists controlar_estoque boolean not null default true;

-- 4. Tokens de redefinição de senha ("Esqueci a senha" e reset pelo Admin)
create table if not exists public.usuarios_reset_senha (
    id          uuid primary key default gen_random_uuid(),
    usuario_id  uuid not null references public.usuarios(id) on delete cascade,
    oficina_id  uuid not null references public.oficinas(id) on delete cascade,
    token_hash  text not null unique,
    expira_em   timestamptz not null,
    usado_em    timestamptz null,
    criado_em   timestamptz not null default now()
);

create index if not exists ix_usuarios_reset_token
    on public.usuarios_reset_senha (token_hash);

create index if not exists ix_usuarios_reset_usuario
    on public.usuarios_reset_senha (usuario_id, criado_em desc);

alter table public.usuarios_reset_senha enable row level security;
