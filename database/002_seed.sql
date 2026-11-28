-- =====================================================================
-- Dados iniciais. AJUSTE os valores marcados com <<< antes de rodar.
-- =====================================================================

-- 1) Oficina (anote o id gerado -> vai para a config Oficina:Id)
insert into public.oficinas (nome, contato)
values ('Marcenaria Exemplo', 'WhatsApp (00) 00000-0000')   -- <<< nome e contato que aparecem no PDF
returning id;

-- 2) Operador autorizado no Telegram.
--    Mande /start para o bot: ele responde com o seu chat_id.
-- insert into public.operadores (oficina_id, nome, canal, identificador_externo)
-- values ('<OFICINA_ID>', 'Marceneiro', 'telegram', '<CHAT_ID>');

-- 3) Insumos de partida (preços de exemplo - a nota fiscal atualiza depois)
-- insert into public.insumos (oficina_id, nome, nome_normalizado, categoria, unidade, espessura_mm, preco_custo, padrao) values
--   ('<OFICINA_ID>', 'MDF Branco TX 15mm 2,75x1,85', 'mdf branco tx 15mm 2,75x1,85', 'chapa',     'chapa', 15, 280.00, true),
--   ('<OFICINA_ID>', 'MDF Branco TX 18mm 2,75x1,85', 'mdf branco tx 18mm 2,75x1,85', 'chapa',     'chapa', 18, 320.00, false),
--   ('<OFICINA_ID>', 'MDF Branco 6mm (fundo)',       'mdf branco 6mm (fundo)',       'fundo',     'chapa', 6,  130.00, true),
--   ('<OFICINA_ID>', 'Fita de borda branca 22mm',    'fita de borda branca 22mm',    'fita',      'metro', null, 1.20, true),
--   ('<OFICINA_ID>', 'Dobradiça 35mm com amortecedor','dobradica 35mm com amortecedor','dobradica','un',    null, 9.50, true),
--   ('<OFICINA_ID>', 'Corrediça telescópica 45cm',   'corredica telescopica 45cm',   'corredica', 'par',   null, 28.00, true),
--   ('<OFICINA_ID>', 'Puxador alumínio 128mm',       'puxador aluminio 128mm',       'puxador',   'un',    null, 12.00, true);
