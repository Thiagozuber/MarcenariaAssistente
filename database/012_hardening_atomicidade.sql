-- =====================================================================
-- Migration 012: Hardening de Atomicidade (Cadastro por Convite + Estoque Baixado)
-- Idempotente (pode rodar mais de uma vez no SQL Editor do Supabase).
-- =====================================================================

-- 1. Controle explícito de baixa de estoque no orçamento (evita baixa/estorno duplicado)
alter table public.orcamentos
    add column if not exists estoque_baixado boolean not null default false;

-- Backfill seguro para orçamentos existentes que tiveram saída sem estorno posterior
update public.orcamentos o
set estoque_baixado = true
where o.estoque_baixado = false
  and o.status in ('aprovado', 'em_producao', 'pronto', 'entregue')
  and exists (
      select 1 from public.estoque_movimentacoes m
      where m.orcamento_id = o.id and m.tipo = 'saida_projeto'
  );

-- 2. RPC Transacional de Cadastro por Convite (zero oficina ou usuário órfão)
create or replace function public.fn_cadastrar_por_convite(
    p_codigo text,
    p_nome text,
    p_email text,
    p_senha_hash text,
    p_nome_oficina_nova text default null
)
returns jsonb
language plpgsql
security definer
set search_path = public
as $$
declare
    v_convite         public.convites%rowtype;
    v_email_norm      text := lower(trim(coalesce(p_email, '')));
    v_nome_limpo      text := trim(coalesce(p_nome, ''));
    v_codigo_norm     text := upper(trim(coalesce(p_codigo, '')));
    v_oficina_id      uuid;
    v_papel_final     text;
    v_usuario_id      uuid;
    v_nome_oficina    text;
begin
    if v_codigo_norm = '' or v_nome_limpo = '' or v_email_norm = '' or coalesce(p_senha_hash, '') = '' then
        raise exception 'Código de convite, nome, e-mail e senha são obrigatórios.' using errcode = 'P0400';
    end if;

    select *
      into v_convite
      from public.convites
     where codigo = v_codigo_norm
       for update;

    if not found then
        raise exception 'Código de convite inválido ou não encontrado.' using errcode = 'P0404';
    end if;

    if v_convite.status <> 'pendente' then
        if v_convite.status = 'usado' then
            raise exception 'Este convite já foi utilizado.' using errcode = 'P0409';
        else
            raise exception 'Este convite foi revogado pelo administrador.' using errcode = 'P0409';
        end if;
    end if;

    if v_convite.expira_em <= now() then
        raise exception 'Este código de convite expirou. Peça um novo convite ao administrador.' using errcode = 'P0400';
    end if;

    if v_convite.email_destinatario is not null and trim(v_convite.email_destinatario) <> '' then
        if lower(trim(v_convite.email_destinatario)) <> v_email_norm then
            raise exception 'Este convite foi emitido exclusivamente para o e-mail %.', v_convite.email_destinatario using errcode = 'P0400';
        end if;
    end if;

    if exists (select 1 from public.usuarios where lower(email) = v_email_norm) then
        raise exception 'Este e-mail já possui conta cadastrada. Faça login.' using errcode = 'P0409';
    end if;

    if v_convite.tipo_destino = 'nova_oficina' then
        v_nome_oficina := nullif(trim(coalesce(p_nome_oficina_nova, '')), '');
        if v_nome_oficina is null then
            v_nome_oficina := 'Marcenaria ' || v_nome_limpo;
        end if;
        insert into public.oficinas (nome)
        values (v_nome_oficina)
        returning id into v_oficina_id;
        v_papel_final := 'admin_oficina';
    else
        if v_convite.oficina_id is null then
            raise exception 'Convite inválido: oficina de destino não identificada.' using errcode = 'P0400';
        end if;
        v_oficina_id := v_convite.oficina_id;
        if v_convite.papel in ('admin_oficina', 'operador') then
            v_papel_final := v_convite.papel;
        else
            v_papel_final := 'operador';
        end if;
    end if;

    insert into public.usuarios (oficina_id, nome, email, senha_hash, papel, ativo)
    values (v_oficina_id, v_nome_limpo, v_email_norm, p_senha_hash, v_papel_final, true)
    returning id into v_usuario_id;

    update public.convites
       set status = 'usado',
           usado_em = now(),
           usado_por_id = v_usuario_id
     where id = v_convite.id;

    insert into public.operadores (id, oficina_id, nome, canal, identificador_externo, ativo)
    values (v_usuario_id, v_oficina_id, 'Operador ' || left(v_usuario_id::text, 8), 'web', v_usuario_id::text, true)
    on conflict (canal, identificador_externo) do update
        set oficina_id = excluded.oficina_id,
            ativo = true;

    return jsonb_build_object(
        'id', v_usuario_id,
        'oficina_id', v_oficina_id,
        'nome', v_nome_limpo,
        'email', v_email_norm,
        'papel', v_papel_final,
        'ativo', true
    );
end;
$$;

revoke all on function public.fn_cadastrar_por_convite from public, anon, authenticated;
