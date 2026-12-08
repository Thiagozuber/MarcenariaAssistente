-- 014: Permite configurar se a oficina inclui dias de trabalho no cálculo de mão de obra
alter table public.oficinas
  add column if not exists usar_dias_mao_de_obra boolean not null default true;
