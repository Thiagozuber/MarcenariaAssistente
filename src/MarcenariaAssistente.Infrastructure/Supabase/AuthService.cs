using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MarcenariaAssistente.Application.Abstracoes;
using MarcenariaAssistente.Application.Modelos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MarcenariaAssistente.Infrastructure.Supabase;

public sealed class TenantContext
{
    public UsuarioSessao? Usuario { get; set; }
    public Guid OficinaId => Usuario?.OficinaId ?? Guid.Empty;
    public bool Autenticado => Usuario is not null && Usuario.Ativo;
}

public sealed class AuthService(IRepositorio repo, IConfiguration config, IHostEnvironment env, ILogger<AuthService> log)
{
    private readonly IConfiguration _config = config;
    private static readonly ConcurrentDictionary<Guid, (bool Ativo, DateTimeOffset ExpiraEm)> CacheStatusUsuario = new();

    public async Task<bool> UsuarioEstaAtivoAsync(Guid usuarioId, CancellationToken ct)
    {
        var agora = DateTimeOffset.UtcNow;
        if (CacheStatusUsuario.TryGetValue(usuarioId, out var cached) && cached.ExpiraEm > agora)
            return cached.Ativo;

        var usuario = await repo.ObterUsuarioPorIdAsync(usuarioId, ct);
        var ativo = usuario is { Ativo: true };
        CacheStatusUsuario[usuarioId] = (ativo, agora.AddSeconds(45));
        return ativo;
    }

    public void InvalidarCacheUsuario(Guid usuarioId) =>
        CacheStatusUsuario.TryRemove(usuarioId, out _);

    public string GerarTokenCsrf()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private byte[] ObterChaveSecreta()
    {
        var secret = _config["Auth:CookieSecret"] ?? Environment.GetEnvironmentVariable("AUTH_COOKIE_SECRET");
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
        {
            if (env.IsProduction())
                throw new InvalidOperationException("AUTH_COOKIE_SECRET não configurado ou curto demais em produção (mínimo 32 caracteres).");

            log.LogWarning("AUTH_COOKIE_SECRET não configurado; usando chave padrão apenas para ambiente de desenvolvimento.");
            secret = "marcenaria_assistente_dev_only_secret_key_2026_local";
        }
        return Encoding.UTF8.GetBytes(secret);
    }

    private async Task CriarOperadorSeNaoExistirAsync(Guid usuarioId, Guid oficinaId, CancellationToken ct)
    {
        var operador = await repo.ObterOperadorAsync("web", usuarioId.ToString(), ct);
        if (operador is null)
            await repo.CriarOperadorAsync(oficinaId, usuarioId, ct);
    }

    public async Task<UsuarioSessao?> ValidarCredenciaisAsync(string email, string senha, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(senha)) return null;
        var usuario = await repo.ObterUsuarioPorEmailAsync(email.Trim().ToLowerInvariant(), ct);
        if (usuario is null || !usuario.Ativo) return null;

        try
        {
            if (!BCrypt.Net.BCrypt.Verify(senha, usuario.SenhaHash)) return null;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Hash de senha inválido para o usuário {UsuarioId}", usuario.Id);
            return null;
        }

        await CriarOperadorSeNaoExistirAsync(usuario.Id, usuario.OficinaId, ct);
        return new UsuarioSessao(usuario.Id, usuario.OficinaId, usuario.Nome, usuario.Email, usuario.Papel, usuario.Ativo);
    }

    public string AssinarToken(UsuarioSessao usuario)
    {
        var nomeSeguro = (usuario.Nome ?? "").Replace('|', ' ').Trim();
        var exp = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        var payload = $"{usuario.Id}|{usuario.OficinaId}|{usuario.Email}|{usuario.Papel}|{exp}|{nomeSeguro}";
        var bytesPayload = Encoding.UTF8.GetBytes(payload);

        using var hmac = new HMACSHA256(ObterChaveSecreta());
        var hash = hmac.ComputeHash(bytesPayload);

        return Convert.ToBase64String(bytesPayload) + "." + Convert.ToBase64String(hash);
    }

    public UsuarioSessao? ValidarToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            token = Uri.UnescapeDataString(token);
            var partes = token.Split('.');
            if (partes.Length != 2) return null;

            var bytesPayload = Convert.FromBase64String(partes[0]);
            var hashEsperado = Convert.FromBase64String(partes[1]);

            using var hmac = new HMACSHA256(ObterChaveSecreta());
            var hashCalculado = hmac.ComputeHash(bytesPayload);

            if (!CryptographicOperations.FixedTimeEquals(hashEsperado, hashCalculado)) return null;

            var payload = Encoding.UTF8.GetString(bytesPayload);
            var campos = payload.Split('|');
            if (campos.Length is not (5 or 6)) return null;

            if (!Guid.TryParse(campos[0], out var id) ||
                !Guid.TryParse(campos[1], out var oficinaId) ||
                !long.TryParse(campos[4], out var exp)) return null;

            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return null;

            var email = campos[2];
            var papel = campos[3];
            var nome = campos.Length == 6 && !string.IsNullOrWhiteSpace(campos[5])
                ? campos[5]
                : email.Split('@')[0];

            return new UsuarioSessao(id, oficinaId, nome, email, papel, true);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            log.LogDebug(ex, "Token de sessão inválido ou malformado rejeitado.");
            return null;
        }
    }
}
