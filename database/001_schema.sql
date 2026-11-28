-- =====================================================================
-- MarcenariaAssistente - schema inicial (Supabase / PostgreSQL)
-- Rode no SQL Editor do Supabase. Idempotente (pode rodar mais de uma vez).
-- Multi-tenant desde o início: tudo pertence a uma "oficina".
-- O backend usa a chave SECRET (service_role) e ignora RLS; RLS fica
-- ligado sem policies => chave publishable/anon NÃO acessa nada.
-- =====================================================================

create extension if not exists pgcrypto;

-- ---------------------------------------------------------------------
-- Oficinas (tenant) + parâmetros de precificação (todos ajustáveis)
-- ---------------------------------------------------------------------
create table if not exists public.oficinas (
    id                         uuid primary key default gen_random_uuid(),
    nome                       text not null,
    contato                    text,                         -- telefone / e-mail / endereço exibido no PDF
    logo_url                   text,
    valor_diaria_oficina       numeric(12,2) not null default 400 check (valor_diaria_oficina >= 0),
    margem_lucro_percentual    numeric(5,2)  not null default 30  check (margem_lucro_percentual between 0 and 300),
    taxas_percentual           numeric(5,2)  not null default 5   check (taxas_percentual between 0 and 50),  -- imposto + maquininha (sobre o preço final)
    aproveitamento_chapa_pct   numeric(5,2)  not null default 82  check (aproveitamento_chapa_pct between 50 and 100),
    perda_fita_percentual      numeric(5,2)  not null default 10  check (perda_fita_percentual between 0 and 100),
    insumos_diversos_pct       numeric(5,2)  not null default 5   check (insumos_diversos_pct between 0 and 50), -- parafusos, cola, cavilhas
    permitir_meia_chapa        boolean       not null default false,
    prazo_padrao_dias          int           not null default 20,
    condicoes_pagamento        text          not null default '50% de entrada e 50% na entrega. PIX, cartão (com taxa) ou boleto.',
    validade_orcamento_dias    int           not null default 15,
    criado_em                  timestamptz   not null default now(),
    atualizado_em              timestamptz   not null default now()
);

-- ---------------------------------------------------------------------
-- Operadores autorizados a usar o bot (allowlist por canal)
-- ---------------------------------------------------------------------
create table if not exists public.operadores (
    id                    uuid primary key default gen_random_uuid(),
    oficina_id            uuid not null references public.oficinas(id) on delete cascade,
    nome                  text not null,
    canal                 text not null check (canal in ('telegram','whatsapp','web')),
    identificador_externo text not null,       -- chat_id do Telegram, número do WhatsApp...
    ativo                 boolean not null default true,
    criado_em             timestamptz not null default now(),
    unique (canal, identificador_externo)
);

-- ---------------------------------------------------------------------
-- Insumos (catálogo de preços de custo) - atualizado via nota fiscal
-- ---------------------------------------------------------------------
create table if not exists public.insumos (
    id                uuid primary key default gen_random_uuid(),
    oficina_id        uuid not null references public.oficinas(id) on delete cascade,
    nome              text not null,
    nome_normalizado  text not null,           -- lower/sem acento: chave do upsert
    categoria         text not null check (categoria in ('chapa','fundo','fita','dobradica','corredica','puxador','outros')),
    unidade           text not null check (unidade in ('chapa','metro','un','par','kg','litro','rolo')),
    espessura_mm      numeric(5,1),
    preco_custo       numeric(12,2) not null check (preco_custo >= 0),
    padrao            boolean not null default false,   -- usado quando a IA não identificar o material
    fornecedor        text,
    atualizado_em     timestamptz not null default now(),
    unique (oficina_id, nome_normalizado)
);
create index if not exists ix_insumos_oficina_categoria on public.insumos (oficina_id, categoria);

-- Histórico de preços (auditoria / gráfico de inflação de insumos no futuro)
create table if not exists public.insumos_historico_preco (
    id           bigint generated always as identity primary key,
    insumo_id    uuid not null references public.insumos(id) on delete cascade,
    preco_custo  numeric(12,2) not null,
    origem       text not null,                -- 'nota_fiscal' | 'manual' | 'mcp'
    registrado_em timestamptz not null default now()
);

-- ---------------------------------------------------------------------
-- Notas fiscais recebidas (itens extraídos aguardam confirmação)
-- ---------------------------------------------------------------------
create table if not exists public.notas_fiscais (
    id            uuid primary key default gen_random_uuid(),
    oficina_id    uuid not null references public.oficinas(id) on delete cascade,
    operador_id   uuid references public.operadores(id) on delete set null,
    fornecedor    text,
    itens         jsonb not null,
    status        text not null default 'pendente' check (status in ('pendente','aplicada','descartada')),
    criado_em     timestamptz not null default now()
);

-- ---------------------------------------------------------------------
-- Orçamentos (rascunho -> aprovado). Custos ficam só aqui (nunca no PDF).
-- ---------------------------------------------------------------------
create table if not exists public.orcamentos (
    id              uuid primary key default gen_random_uuid(),
    oficina_id      uuid not null references public.oficinas(id) on delete cascade,
    operador_id     uuid references public.operadores(id) on delete set null,
    numero          bigint generated always as identity,
    cliente_nome    text not null,
    pedido_original text not null,           -- texto/transcrição do que o marceneiro pediu
    projeto         jsonb not null,           -- interpretação estruturada (módulos, materiais)
    calculo         jsonb not null,           -- breakdown interno de custos
    custo_total     numeric(12,2) not null,
    preco_final     numeric(12,2) not null,
    status          text not null default 'rascunho' check (status in ('rascunho','gerado','cancelado','aceito')),
    criado_em       timestamptz not null default now()
);
create index if not exists ix_orcamentos_oficina_data on public.orcamentos (oficina_id, criado_em desc);

-- ---------------------------------------------------------------------
-- Logs críticos da aplicação
-- ---------------------------------------------------------------------
create table if not exists public.system_logs (
    id         bigint generated always as identity primary key,
    nivel      text not null,
    categoria  text,
    mensagem   text not null,
    excecao    text,
    criado_em  timestamptz not null default now()
);
create index if not exists ix_system_logs_data on public.system_logs (criado_em desc);

-- ---------------------------------------------------------------------
-- Sessão do WhatsApp (fase 2 - Baileys/Evolution persistindo no Postgres)
-- ---------------------------------------------------------------------
create table if not exists public.whatsapp_sessao (
    chave       text primary key,
    valor       jsonb not null,
    atualizado_em timestamptz not null default now()
);

-- ---------------------------------------------------------------------
-- Upsert atômico de insumo + histórico (chamado via RPC pelo backend)
-- ---------------------------------------------------------------------
create or replace function public.upsert_insumo(
    p_oficina_id uuid, p_nome text, p_nome_normalizado text, p_categoria text,
    p_unidade text, p_espessura_mm numeric, p_preco numeric, p_fornecedor text, p_origem text)
returns uuid
language plpgsql
security definer
set search_path = public
as $$
declare v_id uuid;
begin
    insert into insumos (oficina_id, nome, nome_normalizado, categoria, unidade, espessura_mm, preco_custo, fornecedor, atualizado_em)
    values (p_oficina_id, p_nome, p_nome_normalizado, p_categoria, p_unidade, p_espessura_mm, p_preco, p_fornecedor, now())
    on conflict (oficina_id, nome_normalizado) do update
        set preco_custo = excluded.preco_custo,
            categoria   = excluded.categoria,
            unidade     = excluded.unidade,
            espessura_mm = coalesce(excluded.espessura_mm, insumos.espessura_mm),
            fornecedor  = coalesce(excluded.fornecedor, insumos.fornecedor),
            atualizado_em = now()
    returning id into v_id;

    insert into insumos_historico_preco (insumo_id, preco_custo, origem) values (v_id, p_preco, p_origem);
    return v_id;
end;
$$;
revoke all on function public.upsert_insumo from public, anon, authenticated;

-- ---------------------------------------------------------------------
-- RLS: ligado em tudo, sem policies => só a service_role (backend) acessa
-- ---------------------------------------------------------------------
alter table public.oficinas                enable row level security;
alter table public.operadores              enable row level security;
alter table public.insumos                 enable row level security;
alter table public.insumos_historico_preco enable row level security;
alter table public.notas_fiscais           enable row level security;
alter table public.orcamentos              enable row level security;
alter table public.system_logs             enable row level security;
alter table public.whatsapp_sessao         enable row level security;
