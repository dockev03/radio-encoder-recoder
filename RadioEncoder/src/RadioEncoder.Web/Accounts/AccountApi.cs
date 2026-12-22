using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RadioEncoder.Web.Accounts;

/// <summary>Droit nécessaire pour appeler une route ; null : route ouverte à tous.</summary>
public sealed record Access(Role? Role);

/// <summary>Déverrouillage, premier lancement et gestion des comptes.</summary>
public sealed class AccountApi(
    AccountStore accounts,
    SessionStore sessions,
    AttemptLimiter limiter,
    ServiceClient service,
    ILogger<AccountApi> logger)
{
    private const string SetupKey = "setup";

    private readonly string _setupCode = PinCode.Random();

    public void Map(WebApplication app)
    {
        app.MapGet("/api/session", State);
        app.MapPost("/api/session/unlock", UnlockAsync).WithMetadata(new Access(null));
        app.MapPost("/api/session/lock", (Delegate)LockAsync).WithMetadata(new Access(null));
        // Le contrôle d'accès prolonge déjà la session.
        app.MapPost("/api/session/activity", () => Success()).WithMetadata(new Access(Role.Viewer));
        app.MapPost("/api/setup", SetupAsync).WithMetadata(new Access(null));

        app.MapGet("/api/accounts", List).WithMetadata(new Access(Role.Admin));
        app.MapPost("/api/accounts", CreateAsync).WithMetadata(new Access(Role.Admin));
        app.MapPost("/api/accounts/{id}/role", SetRoleAsync).WithMetadata(new Access(Role.Admin));
        app.MapPost("/api/accounts/{id}/pin", SetPinAsync).WithMetadata(new Access(Role.Admin));
        app.MapPost("/api/accounts/{id}/delete", DeleteAsync).WithMetadata(new Access(Role.Admin));

        if (accounts.All.Count == 0)
        {
            logger.LogWarning("Premier lancement : code d'installation {Code}, à saisir dans le dashboard.", _setupCode);
        }
    }

    public static object? Describe(Account? account) =>
        account is null ? null : new { id = account.Id, name = account.Name, role = Name(account.Role) };

    private IResult State(HttpContext context) => Results.Json(new
    {
        setup_required = accounts.All.Count == 0,
        // Visible sans session : ni les rôles ni rien d'autre que les noms.
        accounts = accounts.All.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new { id = a.Id, name = a.Name }),
        user = Describe(sessions.Current(context)),
    });

    public sealed record UnlockBody(string? Id, string? Pin);

    private async Task<IResult> UnlockAsync(UnlockBody body, HttpContext context)
    {
        if (accounts.Find(body.Id) is not { } account || !PinCode.IsValid(body.Pin))
        {
            return Error(401, "wrong_pin", "Code incorrect.");
        }

        if (limiter.TryBegin(account.Id) is { } wait)
        {
            return TooManyAttempts(context, wait);
        }

        if (!PinCode.Matches(account, body.Pin!))
        {
            await JournalAsync(account.Name, $"Code refusé ({context.Connection.RemoteIpAddress})");
            return Error(401, "wrong_pin", "Code incorrect.");
        }

        limiter.Reset(account.Id);
        sessions.Open(context, account);
        await JournalAsync(account.Name, $"Déverrouillage ({context.Connection.RemoteIpAddress})");
        return Results.Json(new { success = true, user = Describe(account) });
    }

    private async Task<IResult> LockAsync(HttpContext context)
    {
        var account = sessions.Current(context);
        sessions.Close(context);
        if (account is not null)
        {
            await JournalAsync(account.Name, "Verrouillage");
        }

        return Success();
    }

    public sealed record SetupBody(string? Code, string? Name, string? Pin);

    private async Task<IResult> SetupAsync(SetupBody body, HttpContext context)
    {
        if (accounts.All.Count > 0)
        {
            return Error(409, "already_configured", "Un compte existe déjà.");
        }

        if (limiter.TryBegin(SetupKey) is { } wait)
        {
            return TooManyAttempts(context, wait);
        }

        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(body.Code ?? ""), Encoding.UTF8.GetBytes(_setupCode)))
        {
            logger.LogWarning("Code d'installation refusé ({Address}).", context.Connection.RemoteIpAddress);
            return Error(401, "wrong_code", "Code d'installation incorrect.");
        }

        limiter.Reset(SetupKey);
        return await ChangeAsync(async () =>
        {
            var account = accounts.Create(body.Name, Role.Admin, body.Pin, onlyFirst: true);
            sessions.Open(context, account);
            await JournalAsync(account.Name, "Premier administrateur créé");
            return Results.Json(new { success = true, user = Describe(account) });
        });
    }

    private IResult List() => Results.Json(new
    {
        accounts = accounts.All.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Select(Describe),
    });

    public sealed record AccountBody(string? Name, string? Role, string? Pin);

    private async Task<IResult> CreateAsync(AccountBody body, HttpContext context) => await ChangeAsync(async () =>
    {
        var account = accounts.Create(body.Name, Parse(body.Role), body.Pin);
        await JournalAsync(Actor(context), $"Compte créé : {account.Name} ({Label(account.Role)})");
        return Results.Json(new { success = true, account = Describe(account) }, statusCode: 201);
    });

    private async Task<IResult> SetRoleAsync(string id, AccountBody body, HttpContext context) => await ChangeAsync(async () =>
    {
        // Lu avant : un administrateur peut retirer ses propres droits.
        var actor = Actor(context);
        var account = accounts.SetRole(id, Parse(body.Role));
        await JournalAsync(actor, $"Rôle modifié : {account.Name} ({Label(account.Role)})");
        return Success();
    });

    private async Task<IResult> SetPinAsync(string id, AccountBody body, HttpContext context) => await ChangeAsync(async () =>
    {
        var actor = Actor(context);
        var account = accounts.SetPin(id, body.Pin);
        limiter.Reset(id);
        sessions.CloseAll(id);
        await JournalAsync(actor, $"Code modifié : {account.Name}");
        return Success();
    });

    private async Task<IResult> DeleteAsync(string id, HttpContext context) => await ChangeAsync(async () =>
    {
        var actor = Actor(context);
        var account = accounts.Delete(id);
        limiter.Reset(id);
        sessions.CloseAll(id);
        await JournalAsync(actor, $"Compte supprimé : {account.Name}");
        return Success();
    });

    private static async Task<IResult> ChangeAsync(Func<Task<IResult>> change)
    {
        try
        {
            return await change();
        }
        catch (AccountException e)
        {
            return Error(
                e.Code switch
                {
                    "unknown_account" => 404,
                    "name_exists" or "last_admin" or "already_configured" or "too_many_accounts" => 409,
                    "save_failed" => 500,
                    _ => 400,
                },
                e.Code, e.Message);
        }
    }

    private string? Actor(HttpContext context) => sessions.Current(context)?.Name;

    /// <summary>Le journal est tenu par le service ; s'il est arrêté, il reste une trace dans les logs du dashboard.</summary>
    private async Task JournalAsync(string? actor, string message)
    {
        logger.LogInformation("{Actor} : {Message}", actor, message);
        var response = await service.SendAsync(
            HttpMethod.Post, "/api/journal", JsonSerializer.Serialize(new { message }), actor: actor);
        if (response is not { Status: 200 })
        {
            logger.LogWarning("Événement absent du journal : service injoignable.");
        }
    }

    private static Role Parse(string? role) => role switch
    {
        "viewer" => Role.Viewer,
        "operator" => Role.Operator,
        "admin" => Role.Admin,
        _ => throw new AccountException("invalid_role", "Rôle inconnu."),
    };

    private static string Name(Role role) => role.ToString().ToLowerInvariant();

    private static string Label(Role role) => role switch
    {
        Role.Admin => "admin",
        Role.Operator => "opérateur",
        _ => "lecture",
    };

    private static IResult TooManyAttempts(HttpContext context, TimeSpan wait)
    {
        var seconds = (int)Math.Ceiling(wait.TotalSeconds);
        context.Response.Headers.RetryAfter = seconds.ToString();
        var delay = seconds < 60 ? $"{seconds} s" : $"{(seconds + 59) / 60} min";
        return Error(429, "too_many_attempts", $"Trop d'essais. Réessayer dans {delay}.");
    }

    private static IResult Success() => Results.Json(new { success = true });

    public static IResult Error(int status, string error, string message) =>
        Results.Json(new { success = false, error, message }, statusCode: status);
}
