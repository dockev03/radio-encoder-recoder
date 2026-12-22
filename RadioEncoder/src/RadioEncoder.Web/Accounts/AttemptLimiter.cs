namespace RadioEncoder.Web.Accounts;

/// <summary>
/// Freine l'essai des codes, compte par compte : blocage de 30 s à la 5e erreur, doublé à chaque erreur suivante
/// jusqu'à 15 min. Les sessions déjà ouvertes ne sont pas touchées.
/// </summary>
public sealed class AttemptLimiter(TimeProvider time)
{
    private const int FreeAttempts = 5;
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(15);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (int Failures, long Since, TimeSpan Delay)> _attempts = [];

    /// <summary>
    /// Compte l'essai comme une erreur avant même sa vérification : des essais simultanés ne passent pas au travers.
    /// </summary>
    /// <returns>Attente restante ; null si l'essai est permis.</returns>
    public TimeSpan? TryBegin(string key)
    {
        lock (_lock)
        {
            var (failures, since, delay) = _attempts.GetValueOrDefault(key);
            if (delay > TimeSpan.Zero && delay - time.GetElapsedTime(since) is var left && left > TimeSpan.Zero)
            {
                return left;
            }

            failures++;
            delay = failures < FreeAttempts
                ? TimeSpan.Zero
                : FirstDelay * Math.Pow(2, Math.Min(failures - FreeAttempts, 10));
            _attempts[key] = (failures, time.GetTimestamp(), delay < MaxDelay ? delay : MaxDelay);
            return null;
        }
    }

    public void Reset(string key)
    {
        lock (_lock)
        {
            _attempts.Remove(key);
        }
    }
}
