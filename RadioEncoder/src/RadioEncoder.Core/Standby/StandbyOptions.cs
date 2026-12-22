namespace RadioEncoder.Core.Standby;

/// <summary>Réglages du PC de secours, qui surveille le dashboard du PC principal.</summary>
public sealed class StandbyOptions
{
    public const string Section = "Standby";

    /// <summary>Adresse du dashboard du PC principal. Vide : ce PC n'est pas un secours.</summary>
    public string PrimaryUrl { get; set; } = "";

    /// <summary>Durée de panne du principal avant de prendre l'antenne.</summary>
    public int DelaySeconds { get; set; } = 15;

    public bool Enabled => PrimaryUrl.Length > 0;

    public Uri? HealthAddress =>
        Uri.TryCreate(PrimaryUrl.TrimEnd('/') + "/health", UriKind.Absolute, out var address)
        && address.Scheme is "http" or "https"
            ? address
            : null;
}
