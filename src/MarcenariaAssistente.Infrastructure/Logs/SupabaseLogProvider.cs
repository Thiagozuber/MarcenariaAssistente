using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MarcenariaAssistente.Infrastructure.Logs;

/// <summary>
/// Grava logs Error/Critical na tabela system_logs do Supabase, de forma assíncrona e sem bloquear
/// a requisição. Fila limitada: se o Supabase cair, descarta em vez de consumir memória.
/// </summary>
public sealed class SupabaseLogProvider : ILoggerProvider
{
    internal readonly Channel<object> Fila = Channel.CreateBounded<object>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });

    public ILogger CreateLogger(string categoria) => new SupabaseLogger(categoria, Fila);
    public void Dispose() => Fila.Writer.TryComplete();

    private sealed class SupabaseLogger(string categoria, Channel<object> fila) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel nivel) =>
            nivel >= LogLevel.Error && !categoria.StartsWith("System.Net.Http", StringComparison.Ordinal)
                                    && !categoria.Contains(nameof(SupabaseLogWriter), StringComparison.Ordinal);

        public void Log<TState>(LogLevel nivel, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
        {
            if (!IsEnabled(nivel)) return;
            var excecao = ex?.ToString();
            fila.Writer.TryWrite(new
            {
                nivel = nivel.ToString(),
                categoria,
                mensagem = Limitar(fmt(state, ex), 2000),
                excecao = excecao is null ? null : Limitar(excecao, 4000),
            });
        }

        private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];
    }
}

public sealed class SupabaseLogWriter(SupabaseLogProvider provider, IHttpClientFactory httpFactory, ILogger<SupabaseLogWriter> log) : BackgroundService
{
    public const string NomeCliente = "supabase";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var item in provider.Fila.Reader.ReadAllAsync(ct))
        {
            try
            {
                using var http = httpFactory.CreateClient(NomeCliente);
                using var resp = await http.PostAsJsonAsync("system_logs", item, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not ObjectDisposedException && !ct.IsCancellationRequested)
            {
                try { log.LogWarning(ex, "Falha ao gravar log no Supabase"); } catch { }
            }
        }
    }
}
