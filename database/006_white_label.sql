-- Migration 006: Personalização White-Label da Marcenaria (cor primária)
alter table public.oficinas add column if not exists cor_primaria text not null default '#1976D2';
