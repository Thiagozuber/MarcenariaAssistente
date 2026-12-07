using MarcenariaAssistente.Application;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Infrastructure.Configuracao;
using MarcenariaAssistente.Infrastructure.Ia;
using MarcenariaAssistente.Infrastructure.Logs;
using MarcenariaAssistente.Infrastructure.Pdf;
using MarcenariaAssistente.Infrastructure.Supabase;
using MarcenariaAssistente.Infrastructure.Telegram;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarcenariaAssistente.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddMarcenariaInfra(this IServiceCollection services, IConfiguration config, bool habilitarTelegram = true)
    {
        services.AddOptions<SupabaseOptions>().Bind(config.GetSection(SupabaseOptions.Secao)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<GeminiOptions>().Bind(config.GetSection(GeminiOptions.Secao)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<GroqOptions>().Bind(config.GetSection(GroqOptions.Secao));
        services.AddOptions<OficinaOptions>().Bind(config.GetSection(OficinaOptions.Secao));
        services.AddOptions<McpOptions>().Bind(config.GetSection(McpOptions.Secao));

        services.AddHttpClient<ITranscritorAudio, GroqTranscritor>((sp, http) =>
        {
            http.BaseAddress = new Uri("https://api.groq.com/");
            http.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<GroqOptions>>().Value.TimeoutSegundos);
            http.DefaultRequestVersion = System.Net.HttpVersion.Version11;
            http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        });

        services.AddHttpClient<IRepositorio, SupabaseRepositorio>((sp, http) =>
        {
            var o = sp.GetRequiredService<IOptions<SupabaseOptions>>().Value;
            SupabaseRepositorio.Configurar(http, o.Url, o.SecretKey);
        });
        services.AddHttpClient(SupabaseLogWriter.NomeCliente, (sp, http) =>
        {
            var o = sp.GetRequiredService<IOptions<SupabaseOptions>>().Value;
            SupabaseRepositorio.Configurar(http, o.Url, o.SecretKey);
        });
        services.AddHttpClient<IAssistenteIa, GeminiAssistente>((sp, http) =>
        {
            http.BaseAddress = new Uri("https://generativelanguage.googleapis.com/");
            http.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<GeminiOptions>>().Value.TimeoutSegundos);
            http.DefaultRequestVersion = System.Net.HttpVersion.Version11;
            http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        });
        services.AddHttpClient<IBaixadorLogo, BaixadorLogo>(http => http.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<IGeradorPdf, QuestPdfGerador>();

        services.AddScoped<OrcamentoService>();
        services.AddScoped<AssistenteErpService>();
        services.AddScoped<ConversaService>();
        services.AddScoped<AuthService>();
        services.AddScoped<TenantContext>();

        // Logs críticos -> Supabase
        services.AddSingleton<SupabaseLogProvider>();
        services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<SupabaseLogProvider>());
        services.AddHostedService<SupabaseLogWriter>();

        if (habilitarTelegram)
        {
            services.AddOptions<TelegramOptions>().Bind(config.GetSection(TelegramOptions.Secao)).ValidateDataAnnotations().ValidateOnStart();
            services.AddHttpClient<TelegramClient>(http => http.Timeout = TimeSpan.FromSeconds(40));
            services.AddSingleton<FilaTelegram>();
            services.AddHostedService<TelegramWorker>();
            services.AddHostedService<TelegramInicializador>();
        }
        return services;
    }
}
