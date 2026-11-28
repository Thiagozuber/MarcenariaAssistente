-- Adicionar colunas de estoque na tabela insumos
alter table public.insumos add column if not exists quantidade_estoque numeric(12,2) not null default 0;
alter table public.insumos add column if not exists estoque_minimo numeric(12,2) not null default 0;

-- Atualizar constraint de status em orcamentos
alter table public.orcamentos drop constraint if exists orcamentos_status_check;
alter table public.orcamentos add constraint orcamentos_status_check check (status in ('rascunho','enviado','gerado','aprovado','em_producao','pronto','entregue','cancelado'));

-- Tabela de histórico de movimentações de estoque
create table if not exists public.estoque_movimentacoes (
    id bigint generated always as identity primary key,
    oficina_id uuid not null references public.oficinas(id) on delete cascade,
    insumo_id uuid not null references public.insumos(id) on delete cascade,
    orcamento_id uuid references public.orcamentos(id) on delete set null,
    tipo text not null check (tipo in ('entrada','saida_projeto','ajuste_manual','estorno')),
    quantidade numeric(12,2) not null,
    quantidade_anterior numeric(12,2) not null,
    quantidade_atual numeric(12,2) not null,
    motivo text,
    registrado_em timestamptz not null default now()
);
create index if not exists ix_estoque_mov_oficina on public.estoque_movimentacoes (oficina_id, registrado_em desc);
alter table public.estoque_movimentacoes enable row level security;