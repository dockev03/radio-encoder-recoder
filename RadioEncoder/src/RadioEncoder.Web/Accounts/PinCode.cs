using System.Security.Cryptography;

namespace RadioEncoder.Web.Accounts;

/// <summary>Code à 6 chiffres.</summary>
public static class PinCode
{
    public const int Length = 6;

    /// <summary>
    /// Ralentit l'essai des codes si le fichier des comptes fuit, sans l'empêcher : un million de codes seulement.
    /// </summary>
    private const int Iterations = 600_000;

    public static bool IsValid(string? pin) => pin is { Length: Length } && pin.All(char.IsAsciiDigit);

    /// <summary>Suites (123456, 987654, 890123), répétitions (000000, 121212, 123123, 112233).</summary>
    public static bool IsTooSimple(string pin)
    {
        var steps = pin.Zip(pin.Skip(1), (a, b) => (b - a + 10) % 10).ToArray();
        return pin.Distinct().Count() < 3
            || steps.All(s => s == 1) || steps.All(s => s == 9)
            || pin[..3] == pin[3..]
            || (pin[0] == pin[1] && pin[2] == pin[3] && pin[4] == pin[5]);
    }

    public static string Random() => RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");

    public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(16);

    public static byte[] Hash(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, salt, Iterations, HashAlgorithmName.SHA256, 32);

    public static bool Matches(Account account, string pin) =>
        CryptographicOperations.FixedTimeEquals(Hash(pin, account.Salt), account.Hash);
}
