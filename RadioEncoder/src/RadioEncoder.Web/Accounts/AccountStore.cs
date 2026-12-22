using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace RadioEncoder.Web.Accounts;

/// <summary>Refus à afficher à l'utilisateur.</summary>
public sealed class AccountException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Comptes du dashboard, dans un fichier lisible par son seul propriétaire.</summary>
public sealed class AccountStore
{
    private const int MaxName = 30;
    private const int MaxAccounts = 50;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<Role>() },
    };

    private readonly Lock _lock = new();
    private readonly string _file;
    private volatile Account[] _accounts;

    public AccountStore(IOptions<DashboardOptions> options)
    {
        _file = Path.Combine(options.Value.EffectiveDataDirectory, "accounts.json");
        _accounts = Read();
    }

    public IReadOnlyList<Account> All => _accounts;

    public Account? Find(string? id) => Array.Find(_accounts, a => a.Id == id);

    /// <param name="onlyFirst">Refusé s'il existe déjà un compte (premier lancement).</param>
    public Account Create(string? name, Role role, string? pin, bool onlyFirst = false)
    {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > MaxName || name.Any(char.IsControl))
        {
            throw new AccountException("invalid_name", $"Le nom doit faire de 1 à {MaxName} caractères.");
        }

        var (salt, hash) = NewCode(pin);
        lock (_lock)
        {
            if (onlyFirst && _accounts.Length > 0)
            {
                throw new AccountException("already_configured", "Un compte existe déjà.");
            }

            if (_accounts.Length >= MaxAccounts)
            {
                throw new AccountException("too_many_accounts", $"{MaxAccounts} comptes au maximum.");
            }

            if (_accounts.Any(a => string.Equals(a.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            {
                throw new AccountException("name_exists", "Ce nom est déjà utilisé.");
            }

            var account = new Account(Guid.NewGuid().ToString("N"), name, role, salt, hash);
            Save([.. _accounts, account]);
            return account;
        }
    }

    public Account SetRole(string id, Role role) => Replace(id, a => a with { Role = role });

    public Account SetPin(string id, string? pin)
    {
        var (salt, hash) = NewCode(pin);
        return Replace(id, a => a with { Salt = salt, Hash = hash });
    }

    public Account Delete(string id) => Replace(id, _ => null);

    private Account Replace(string id, Func<Account, Account?> change)
    {
        lock (_lock)
        {
            var before = Find(id) ?? throw new AccountException("unknown_account", "Ce compte n'existe plus.");
            var after = change(before);
            Account[] accounts = [.. _accounts.Select(a => a.Id == id ? after : a).OfType<Account>()];
            if (!accounts.Any(a => a.Role == Role.Admin))
            {
                throw new AccountException("last_admin", "Il doit rester au moins un administrateur.");
            }

            Save(accounts);
            return after ?? before;
        }
    }

    private static (byte[] Salt, byte[] Hash) NewCode(string? pin)
    {
        if (!PinCode.IsValid(pin))
        {
            throw new AccountException("invalid_pin", $"Le code doit faire {PinCode.Length} chiffres.");
        }

        if (PinCode.IsTooSimple(pin!))
        {
            throw new AccountException("simple_pin", "Code trop simple : éviter les suites et les répétitions.");
        }

        var salt = PinCode.NewSalt();
        return (salt, PinCode.Hash(pin!, salt));
    }

    /// <summary>
    /// Un fichier illisible empêche le lancement : le prendre pour une absence de comptes rouvrirait la création
    /// du premier administrateur.
    /// </summary>
    private Account[] Read()
    {
        try
        {
            return File.Exists(_file)
                ? JsonSerializer.Deserialize<Account[]>(File.ReadAllText(_file), Json) ?? throw new JsonException("fichier vide")
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidOperationException($"Fichier des comptes illisible ({_file}) : {e.Message}", e);
        }
    }

    /// <summary>Remplacement en une fois : une coupure de courant laisse l'ancien fichier ou le nouveau.</summary>
    private void Save(Account[] accounts)
    {
        var temporary = _file + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.Delete(temporary);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var file = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(file, accounts, Json);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporary, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new AccountException("save_failed", $"Comptes non enregistrés : {e.Message}");
        }

        _accounts = accounts;
    }
}
