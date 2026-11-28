-- Migration 005: CRUD de Padrões e Diretrizes da Oficina
create table if not exists public.oficinas_padroes (
    id uuid primary key default gen_random_uuid(),
    oficina_id uuid not null references public.oficinas(id) on delete cascade,
    titulo text not null,
    categoria text not null default 'geral',
    conteudo text not null,
    ativo boolean not null default true,
    criado_em timestamptz not null default now(),
    atualizado_em timestamptz not null default now()
);

-- Habilita RLS
alter table public.oficinas_padroes enable row level security;
