-- =====================================================================
-- Migration 013: Transição Atômica de Status + Baixa/Estorno de Estoque
-- Idempotente (pode rodar mais de uma vez no SQL Editor do Supabase).
-- =====================================================================

create or replace function public.fn_transicionar_status_orcamento(
    p_oficina_id uuid,
    p_orcamento_id uuid,
    p_novo_status text,
    p_itens jsonb default '[]'::jsonb,
    p_forcar_sem_saldo boolean default false
)
returns jsonb
language plpgsql
security definer
set search_path = public
as $$
declare
    v_orc            public.orcamentos%rowtype;
    v_item           jsonb;
    v_insumo         public.insumos%rowtype;
    v_insumo_id      uuid;
    v_qtd            numeric(12,2);
    v_saldo_anterior numeric(12,2);
    v_saldo_atual    numeric(12,2);
    v_faltantes      jsonb := '[]'::jsonb;
    v_alertas        text[] := array[]::text[];
    v_novo_baixado   boolean;
    v_aviso          text := null;
    v_status_ok      text[] := array['rascunho','enviado','gerado','aprovado','em_producao','pronto','entregue','cancelado'];
begin
    if not (p_novo_status = any(v_status_ok)) then
        raise exception 'Status inválido: %', p_novo_status using errcode = 'P0400';
    end if;

    select *
      into v_orc
      from public.orcamentos
     where id = p_orcamento_id
       and oficina_id = p_oficina_id
       for update;

    if not found then
        raise exception 'Orçamento não encontrado nesta oficina.' using errcode = 'P0404';
    end if;

    v_novo_baixado := v_orc.estoque_baixado;

    -- 1) Entrada em produção / aprovação: baixa atômica se ainda não foi baixado
    if p_novo_status in ('aprovado', 'em_producao') and not v_orc.estoque_baixado then
        -- Primeiro passo: validar saldo de todos os itens com trava FOR UPDATE
        if not p_forcar_sem_saldo then
            for v_item in select * from jsonb_array_elements(coalesce(p_itens, '[]'::jsonb))
            loop
                v_insumo_id := nullif(v_item->>'insumo_id', '')::uuid;
                v_qtd := coalesce((v_item->>'quantidade')::numeric, 0);
                if v_insumo_id is null or v_qtd <= 0 then
                    continue;
                end if;

                select *
                  into v_insumo
                  from public.insumos
                 where id = v_insumo_id
                   and oficina_id = p_oficina_id
                   for update;

                if found and v_insumo.controlar_estoque and v_insumo.quantidade_estoque < v_qtd then
                    v_faltantes := v_faltantes || jsonb_build_object(
                        'insumo_id', v_insumo.id,
                        'nome', v_insumo.nome,
                        'unidade', v_insumo.unidade,
                        'saldo_atual', v_insumo.quantidade_estoque,
                        'necessario', v_qtd
                    );
                end if;
            end loop;

            if jsonb_array_length(v_faltantes) > 0 then
                return jsonb_build_object(
                    'ok', false,
                    'codigo', 'SALDO_INSUFICIENTE',
                    'status', v_orc.status,
                    'estoque_baixado', v_orc.estoque_baixado,
                    'aviso', 'Saldo insuficiente no estoque para os materiais do orçamento.',
                    'faltantes', v_faltantes
                );
            end if;
        end if;

        -- Segundo passo: efetivar baixa atômica e registrar movimentações
        for v_item in select * from jsonb_array_elements(coalesce(p_itens, '[]'::jsonb))
        loop
            v_insumo_id := nullif(v_item->>'insumo_id', '')::uuid;
            v_qtd := coalesce((v_item->>'quantidade')::numeric, 0);
            if v_insumo_id is null or v_qtd <= 0 then
                continue;
            end if;

            select *
              into v_insumo
              from public.insumos
             where id = v_insumo_id
               and oficina_id = p_oficina_id
               for update;

            if found then
                v_saldo_anterior := v_insumo.quantidade_estoque;
                v_saldo_atual := greatest(0, v_saldo_anterior - v_qtd);

                update public.insumos
                   set quantidade_estoque = v_saldo_atual,
                       atualizado_em = now()
                 where id = v_insumo.id
                   and oficina_id = p_oficina_id;

                insert into public.estoque_movimentacoes (
                    oficina_id, insumo_id, orcamento_id, tipo, quantidade, quantidade_anterior, quantidade_atual, motivo
                ) values (
                    p_oficina_id, v_insumo.id, v_orc.id, 'saida_projeto', v_qtd, v_saldo_anterior, v_saldo_atual,
                    format('Baixa automática - Orçamento #%s (%s)', v_orc.numero, v_orc.cliente_nome)
                );

                if v_insumo.controlar_estoque and v_insumo.estoque_minimo > 0 and v_saldo_atual <= v_insumo.estoque_minimo then
                    v_alertas := array_append(v_alertas, format('• %s (restam %s %s, mínimo: %s)', v_insumo.nome, v_saldo_atual, v_insumo.unidade, v_insumo.estoque_minimo));
                end if;
            end if;
        end loop;

        v_novo_baixado := true;
        if array_length(v_alertas, 1) > 0 then
            v_aviso := E'⚠️ Materiais abaixo do estoque mínimo após a baixa:\n' || array_to_string(v_alertas, E'\n');
        end if;

    -- 2) Cancelamento antes de concluir produção: estorna atomicamente
    elsif p_novo_status = 'cancelado' and v_orc.estoque_baixado and v_orc.status in ('aprovado', 'em_producao') then
        for v_item in select * from jsonb_array_elements(coalesce(p_itens, '[]'::jsonb))
        loop
            v_insumo_id := nullif(v_item->>'insumo_id', '')::uuid;
            v_qtd := coalesce((v_item->>'quantidade')::numeric, 0);
            if v_insumo_id is null or v_qtd <= 0 then
                continue;
            end if;

            select *
              into v_insumo
              from public.insumos
             where id = v_insumo_id
               and oficina_id = p_oficina_id
               for update;

            if found then
                v_saldo_anterior := v_insumo.quantidade_estoque;
                v_saldo_atual := v_saldo_anterior + v_qtd;

                update public.insumos
                   set quantidade_estoque = v_saldo_atual,
                       atualizado_em = now()
                 where id = v_insumo.id
                   and oficina_id = p_oficina_id;

                insert into public.estoque_movimentacoes (
                    oficina_id, insumo_id, orcamento_id, tipo, quantidade, quantidade_anterior, quantidade_atual, motivo
                ) values (
                    p_oficina_id, v_insumo.id, v_orc.id, 'estorno', v_qtd, v_saldo_anterior, v_saldo_atual,
                    format('Estorno por cancelamento - Orçamento #%s', v_orc.numero)
                );
            end if;
        end loop;

        v_novo_baixado := false;
        v_aviso := '↩️ Materiais estornados automaticamente para o estoque.';

    -- 3) Cancelamento após pronto/entregue: não estorna automaticamente
    elsif p_novo_status = 'cancelado' and v_orc.status in ('pronto', 'entregue') then
        v_aviso := 'ℹ️ Orçamento cancelado após produção/entrega: o estoque não foi estornado automaticamente (faça ajuste manual se houver reaproveitamento).';
    end if;

    update public.orcamentos
       set status = p_novo_status,
           estoque_baixado = v_novo_baixado
     where id = v_orc.id
       and oficina_id = p_oficina_id;

    return jsonb_build_object(
        'ok', true,
        'codigo', null,
        'status', p_novo_status,
        'estoque_baixado', v_novo_baixado,
        'aviso', v_aviso,
        'faltantes', '[]'::jsonb
    );
end;
$$;

revoke all on function public.fn_transicionar_status_orcamento from public, anon, authenticated;
