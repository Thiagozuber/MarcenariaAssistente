using System;
using Npgsql;

var connStr = "Host=db.ybfsgnbokcwwkazaozun.supabase.co;Port=5432;Database=postgres;Username=postgres;Password=marcenaria123;Timeout=15;Command Timeout=30;Ssl Mode=Require;";
try
{
    using var conn = new NpgsqlConnection(connStr);
    conn.Open();
    Console.WriteLine("Conectado ao Supabase PostgreSQL com sucesso!");

    var sql = System.IO.File.ReadAllText(@"C:\Projetos\MarcenariaAssistente\database\003_estoque_status.sql");
    using var cmd = new NpgsqlCommand(sql, conn);
    cmd.ExecuteNonQuery();
    Console.WriteLine("Migracao de estoque e status executada com sucesso!");
}
catch (Exception ex)
{
    Console.WriteLine("Erro: " + ex.Message);
}