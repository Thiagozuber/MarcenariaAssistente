-- Tabela de Diretrizes Construtivas / Perfil Mestre da Oficina (estilo ZFit)
alter table public.oficinas add column if not exists diretrizes_ia text default 
'PADRÕES CONSTRUTIVOS DA OFICINA:
- Caixaria padrão: MDF 15mm Branco TX ou Amadeirado conforme pedido.
- Fundo do móvel e fundo de gavetas: MDF 6mm Branco com canal de 6mm.
- Frentes de porta e gaveta: MDF 15mm ou 18mm com fita de borda de 1mm em todos os 4 lados.
- Gavetas: Corrediça telescópica 45cm com extração total; laterais e contra-fundo em MDF 15mm de 15cm de altura.
- Portas: Dobradiças 35mm com amortecedor integrado (sistema slow motion).
- Fixação: Parafusos 4,0x40 e 4,0x16 para ferragens, tampinhas plásticas adesivas na cor do MDF.

REGRAS DE TEMPO E DIÁRIAS (REFERÊNCIA DE ESTIMATIVA):
- Balcão inferior reto (até 2m): 1.5 a 2 dias de oficina + montagem.
- Cozinha completa (balcão + aéreo até 3m): 3.5 a 4 dias.
- Guarda-roupa / Roupeiro (2 a 3 portas): 4 a 5 dias.
- Painel de TV / Rack suspenso simples: 1 a 1.5 dias.

COBRANÇAS EXTRAS & CONDIÇÕES:
- Instalação em edifício sem elevador ou acima do 3º andar: adicionar R$ 150 a R$ 250 de taxa de içamento/transporte.
- Recortes especiais para encanamento/gás/coluna: adicionar 0.5 diária de acabamento fino.';

-- Armazena histórico de diretrizes para aprendizado contínuo
create table if not exists public.oficinas_diretrizes_historico (
    id bigint generated always as identity primary key,
    oficina_id uuid not null references public.oficinas(id) on delete cascade,
    diretrizes text not null,
    atualizado_em timestamptz not null default now()
);