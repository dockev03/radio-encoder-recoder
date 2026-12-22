namespace RadioEncoder.Core.Alerts;

public sealed class AlertOptions
{
    public const string Section = "Alerts";

    /// <summary>Fichier contenant l'adresse du webhook, qui vaut mot de passe. Vide : aucune alerte envoyée.</summary>
    public string WebhookUrlFile { get; set; } = "";

    /// <summary>Durée sans direct, diffusion demandée, avant de la déclarer coupée.</summary>
    public int StreamDelaySeconds { get; set; } = 30;
}
