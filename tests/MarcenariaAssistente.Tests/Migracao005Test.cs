using Npgsql;
using Xunit;

namespace MarcenariaAssistente.Tests;

public class Migracao005Test
{
    [Fact]
    public async Task ExecutarMigracao005Async()
    {
        const string connStr = "Host=db.ybfsgnbokcwwkazaozun.supabase.co;Port=5432;Database=postgres;Username=postgres;Password=marcenaria123;Timeout=15;Ssl Mode=Require;";
        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
create table if not exists public.oficinas_padroes (
    id uuid primary key default gen_random_uuid(),
    oficina_id uuid not null references public.oficinas(id) on delete cascade,
    titulo text not null,
    categoria text not null default 'geral',
    conteudo text not null,
    ativo boolean not null default true,
    criado_em timestamptz not null default now(),
    atualizado_em timestamptz not null default now()
);
alter table public.oficinas_padroes enable row level security;
alter table public.oficinas add column if not exists cor_primaria text not null default '#1976D2';
alter table public.oficinas add column if not exists keepalive_ativo boolean not null default false;
alter table public.oficinas add column if not exists keepalive_inicio text not null default '09:00';
alter table public.oficinas add column if not exists keepalive_fim text not null default '17:00';
alter table public.oficinas add column if not exists keepalive_dias text not null default '1,2,3,4,5';
update public.oficinas_padroes set conteudo = replace(conteudo, 'DA OFICINA DANIEL SOB MEDIDA', 'DA OFICINA') where conteudo like '%DANIEL%';
";
        await cmd.ExecuteNonQueryAsync();

        // Seed inicial com as diretrizes reais do Daniel se estiver vazia
        cmd.CommandText = "select count(*) from public.oficinas_padroes;";
        var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        if (count == 0)
        {
            var oficinaId = Guid.Parse("613249d4-0a20-4e04-ad84-754d5eb2f9bf");
            cmd.CommandText = @"
insert into public.oficinas_padroes (oficina_id, titulo, categoria, conteudo, ativo)
values 
(@oficinaId, 'Padrão Geral Oficina (MDF 18/15 + Slow)', 'geral', 
'PADRÕES CONSTRUTIVOS DA OFICINA DANIEL SOB MEDIDA:
- Caixaria interna: MDF 15mm Branco TX para estrutura interna de armários, balcões e roupeiros.
- Frentes, portas e tamponamentos externos: MDF 18mm (Branco TX ou amadeirado/Freijó conforme projeto).
- Fundos de armários e gavetas: MDF 6mm Branco 1 face (sempre embutido/encaixado com canal, nunca usar 3mm).
- Fita de borda: PVC 22mm x 0,45mm na cor da chapa (considerar +10% de perda nos cortes).
- Dobradiças: 35mm caneco com amortecedor (2 un para portas até 90cm; 3 un de 91cm a 160cm; 4 un acima de 160cm).
- Corrediças: Telescópica reforçada 45cm (1 par por gaveta). Gavetões de panela usar reforçada 50cm.
- Puxadores: Perfil alumínio anodizado 128mm/160mm em todas as frentes.
- Insumos diversos: Verba fixa de R$ 45,00 por módulo ou 5% sobre o valor das chapas.
- Chapa padrão: 2,75m x 1,85m com 80% de aproveitamento real.
- Diária oficina: R$ 400,00 / dia.
- Margem de lucro: 30% líquida.
- Taxas e impostos: 5% sobre venda.', true),

(@oficinaId, 'Padrão Cozinha Gourmet & Ilha', 'cozinha', 
'PADRÃO COZINHA GOURMET & ILHA:
- Balcão inferior: altura 86cm a 90cm, profundidade 58cm a 60cm para bancadas de granito/quartzo.
- Aéreos superiores: altura 72cm a 90cm, profundidade 36cm. Portas basculantes com pistão a gás 80N e dobradiças com amortecimento.
- Vãos para cooktop e cuba: prever reforço de travessas duplas e vedação contra umidade com silicone neutro.
- Gavetões de panela: corrediças reforçadas de extração total com capacidade de 45kg.', true),

(@oficinaId, 'Padrão Roupeiros & Closets', 'dormitorio', 
'PADRÃO DORMITÓRIOS & CLOSETS:
- Profundidade livre interna mínima: 55cm para portas de abrir e 60cm para portas de correr.
- Divisórias verticais em MDF 15mm a cada 80cm para evitar envergamento de prateleiras.
- Cabideiros em tubo oblongo metálico cromado com suporte central em vãos maiores que 90cm.
- Gavetas internas com altura de 15cm e frente rebaixada tipo cava.', true);
";
            cmd.Parameters.AddWithValue("oficinaId", oficinaId);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
