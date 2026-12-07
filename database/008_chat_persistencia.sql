-- =====================================================================
-- Migration 008: Persistência de Chat e Conversas (Multi-tenant)
-- =====================================================================
-- Armazena conversas e mensagens por oficina e usuário autenticado.
-- Cada conversa possui limite de mensagens; ao atingir o limite,
-- o trigger encerra automaticamente a conversa e bloqueia novos envios.
-- =====================================================================

-- ---------------------------------------------------------------------
-- Conversas por oficina e usuário
-- ---------------------------------------------------------------------
create table if not exists public.chat_conversas (
    id                 uuid primary key default gen_random_uuid(),
    oficina_id         uuid not null references public.oficinas(id) on delete cascade,
    usuario_id         uuid not null references public.usuarios(id) on delete cascade,
    titulo             text not null default 'Nova conversa',
    status             text not null default 'aberta' check (status in ('aberta', 'encerrada')),
    limite_mensagens   integer not null default 50 check (limite_mensagens > 0),
    total_mensagens    integer not null default 0 check (total_mensagens >= 0),
    criado_em          timestamptz not null default now(),
    atualizado_em      timestamptz not null default now()
);

create index if not exists ix_chat_conversas_oficina_usuario
    on public.chat_conversas (oficina_id, usuario_id, atualizado_em desc);

create index if not exists ix_chat_conversas_oficina_status
    on public.chat_conversas (oficina_id, status, criado_em desc);

-- ---------------------------------------------------------------------
-- Mensagens de cada conversa
-- ---------------------------------------------------------------------
create table if not exists public.chat_mensagens (
    id                 uuid primary key default gen_random_uuid(),
    conversa_id        uuid not null references public.chat_conversas(id) on delete cascade,
    oficina_id         uuid not null references public.oficinas(id) on delete cascade,
    role               text not null check (role in ('user', 'assistant', 'system')),
    conteudo           text not null,
    orcamento_id       uuid null references public.orcamentos(id) on delete set null,
    criado_em          timestamptz not null default now()
);

create index if not exists ix_chat_mensagens_conversa
    on public.chat_mensagens (conversa_id, criado_em asc);

create index if not exists ix_chat_mensagens_oficina
    on public.chat_mensagens (oficina_id, criado_em desc);

-- ---------------------------------------------------------------------
-- Trigger: validar conversa aberta/limite, incrementar contador e encerrar no limite
-- ---------------------------------------------------------------------
create or replace function public.fn_registrar_mensagem_chat()
returns trigger
language plpgsql
set search_path = public
as $$
declare
    v_status text;
    v_limite integer;
    v_total integer;
    v_oficina_id uuid;
begin
    select status, limite_mensagens, total_mensagens, oficina_id
      into v_status, v_limite, v_total, v_oficina_id
      from public.chat_conversas
     where id = new.conversa_id
       for update;

    if not found then
        raise exception 'Conversa % não encontrada.', new.conversa_id
            using errcode = 'P0002';
    end if;

    if v_oficina_id <> new.oficina_id then
        raise exception 'Conflito de oficina_id na conversa %.', new.conversa_id
            using errcode = 'P0001';
    end if;

    if v_status = 'encerrada' or v_total >= v_limite then
        raise exception 'Limite de mensagens atingido ou conversa encerrada.'
            using errcode = 'P0001';
    end if;

    v_total := v_total + 1;

    update public.chat_conversas
       set total_mensagens = v_total,
           status = case when v_total >= v_limite then 'encerrada' else status end,
           atualizado_em = now()
     where id = new.conversa_id;

    return new;
end;
$$;

drop trigger if exists trg_registrar_mensagem_chat on public.chat_mensagens;

create trigger trg_registrar_mensagem_chat
    before insert on public.chat_mensagens
    for each row
    execute function public.fn_registrar_mensagem_chat();

-- ---------------------------------------------------------------------
-- RLS habilitado (acesso restrito à chave service_role do backend)
-- ---------------------------------------------------------------------
alter table public.chat_conversas enable row level security;
alter table public.chat_mensagens enable row level security;
