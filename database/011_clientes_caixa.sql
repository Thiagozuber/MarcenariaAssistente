-- =====================================================================
-- Migration 011: Módulos Clientes e Caixa (Multi-tenant)
-- Idempotente (pode rodar mais de uma vez no SQL Editor do Supabase).
-- =====================================================================

-- 1. Cadastro de Clientes por Oficina
create table if not exists public.clientes (
    id                uuid primary key default gen_random_uuid(),
    oficina_id        uuid not null references public.oficinas(id) on delete cascade,
    nome              text not null,
    nome_normalizado  text not null,
    whatsapp          text null,
    email             text null,
    endereco          text null,
    observacoes       text null,
    ativo             boolean not null default true,
    criado_em         timestamptz not null default now(),
    atualizado_em     timestamptz not null default now(),
    unique (oficina_id, nome_normalizado)
);

create index if not exists ix_clientes_oficina
    on public.clientes (oficina_id, nome);

alter table public.clientes enable row level security;

-- 2. Vínculo opcional de Orçamentos ao Cliente cadastrado
alter table public.orcamentos
    add column if not exists cliente_id uuid null references public.clientes(id) on delete set null;

create index if not exists ix_orcamentos_cliente
    on public.orcamentos (oficina_id, cliente_id);

-- 3. Movimentações de Caixa (Entradas, Saídas e Recebimentos por Orçamento)
create table if not exists public.caixa_movimentacoes (
    id                  uuid primary key default gen_random_uuid(),
    oficina_id          uuid not null references public.oficinas(id) on delete cascade,
    orcamento_id        uuid null references public.orcamentos(id) on delete set null,
    cliente_id          uuid null references public.clientes(id) on delete set null,
    tipo                text not null check (tipo in ('entrada', 'saida')),
    categoria           text not null default 'outros' check (categoria in ('sinal_orcamento','parcela_orcamento','material','despesa_fixa','mao_de_obra','outros')),
    forma_pagamento     text not null default 'pix' check (forma_pagamento in ('pix','dinheiro','cartao','boleto','transferencia','outros')),
    descricao           text not null,
    valor               numeric(12,2) not null check (valor > 0),
    data_movimentacao   date not null default current_date,
    criado_em           timestamptz not null default now()
);

create index if not exists ix_caixa_oficina_data
    on public.caixa_movimentacoes (oficina_id, data_movimentacao desc);

create index if not exists ix_caixa_oficina_orcamento
    on public.caixa_movimentacoes (oficina_id, orcamento_id);

alter table public.caixa_movimentacoes enable row level security;
