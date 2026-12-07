-- =====================================================================
-- Migration 009: Cadastro restrito por Código de Convite (Multi-tenant / SaaS)
-- =====================================================================
-- Garante a existência da tabela public.usuarios (caso não criada por script anterior)
-- e cria a tabela public.convites para controle de convites gerados pelo admin.
-- =====================================================================

create table if not exists public.usuarios (
    id            uuid primary key default gen_random_uuid(),
    oficina_id    uuid not null references public.oficinas(id) on delete cascade,
    nome          text not null,
    email         text not null unique,
    senha_hash    text not null,
    papel         text not null default 'operador' check (papel in ('super_admin', 'admin_master', 'admin_oficina', 'operador')),
    ativo         boolean not null default true,
    criado_em     timestamptz not null default now(),
    atualizado_em timestamptz not null default now()
);

create index if not exists ix_usuarios_oficina on public.usuarios (oficina_id);
alter table public.usuarios enable row level security;

-- ---------------------------------------------------------------------
-- Convites de cadastro emitidos por administradores
-- ---------------------------------------------------------------------
-- tipo_destino = 'mesma_oficina': cadastra o convidado na oficina_id do convite (equipe).
-- tipo_destino = 'nova_oficina' : cria uma nova oficina (tenant) para o convidado.
create table if not exists public.convites (
    id                 uuid primary key default gen_random_uuid(),
    codigo             text not null unique,
    oficina_id         uuid null references public.oficinas(id) on delete cascade,
    criado_por_id      uuid null references public.usuarios(id) on delete set null,
    email_destinatario text null,
    nome_destinatario  text null,
    papel              text not null default 'operador' check (papel in ('admin_oficina', 'operador')),
    tipo_destino       text not null default 'mesma_oficina' check (tipo_destino in ('mesma_oficina', 'nova_oficina')),
    status             text not null default 'pendente' check (status in ('pendente', 'usado', 'revogado')),
    expira_em          timestamptz not null default (now() + interval '7 days'),
    usado_em           timestamptz null,
    usado_por_id       uuid null references public.usuarios(id) on delete set null,
    criado_em          timestamptz not null default now()
);

create index if not exists ix_convites_oficina on public.convites (oficina_id, criado_em desc);
create index if not exists ix_convites_codigo on public.convites (codigo);

-- RLS habilitado (acesso restrito à chave service_role do backend)
alter table public.convites enable row level security;
