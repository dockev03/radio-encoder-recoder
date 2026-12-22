using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace RadioEncoder.Web.Accounts;

/// <summary>
/// Sessions en mémoire : un redémarrage du dashboard verrouille tout le monde. Seule l'activité de l'utilisateur les
/// prolonge, pas le rafraîchissement automatique de la page.
/// </summary>
public sealed class SessionStore(AccountStore accounts, TimeProvider time)
{
    public const string Cookie = "encoder-session";
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, (string AccountId, long LastActivity)> _sessions = new();

    public void Open(HttpContext context, Account account)
    {
        Close(context);
        foreach (var (key, session) in _sessions)
        {
            if (Expired(session.LastActivity))
            {
                _sessions.TryRemove(key, out _);
            }
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _sessions[token] = (account.Id, time.GetTimestamp());
        context.Response.Cookies.Append(Cookie, token, new()
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = context.Request.IsHttps,
            Path = "/",
        });
    }

    /// <param name="renew">true pour une action de l'utilisateur.</param>
    public Account? Current(HttpContext context, bool renew = false)
    {
        if (context.Request.Cookies[Cookie] is not { } token || !_sessions.TryGetValue(token, out var session))
        {
            return null;
        }

        // Le compte est relu à chaque fois : un changement de rôle s'applique aussitôt.
        if (Expired(session.LastActivity) || accounts.Find(session.AccountId) is not { } account)
        {
            _sessions.TryRemove(token, out _);
            return null;
        }

        if (renew)
        {
            // Sans effet si la session vient d'être fermée ailleurs.
            _sessions.TryUpdate(token, session with { LastActivity = time.GetTimestamp() }, session);
        }

        return account;
    }

    public void Close(HttpContext context)
    {
        if (context.Request.Cookies[Cookie] is { } token)
        {
            _sessions.TryRemove(token, out _);
            context.Response.Cookies.Delete(Cookie);
        }
    }

    /// <summary>Ferme les sessions d'un compte, après un changement de code ou une suppression.</summary>
    public void CloseAll(string accountId)
    {
        foreach (var (token, session) in _sessions)
        {
            if (session.AccountId == accountId)
            {
                _sessions.TryRemove(token, out _);
            }
        }
    }

    private bool Expired(long lastActivity) => time.GetElapsedTime(lastActivity) >= IdleTimeout;
}
