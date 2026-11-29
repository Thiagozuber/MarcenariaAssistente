-- Migration 007: Configuração opcional de Keep-Alive em horário comercial (padrão DESATIVADO)
alter table public.oficinas add column if not exists keepalive_ativo boolean not null default false;
alter table public.oficinas add column if not exists keepalive_inicio text not null default '09:00';
alter table public.oficinas add column if not exists keepalive_fim text not null default '17:00';
alter table public.oficinas add column if not exists keepalive_dias text not null default '1,2,3,4,5';
