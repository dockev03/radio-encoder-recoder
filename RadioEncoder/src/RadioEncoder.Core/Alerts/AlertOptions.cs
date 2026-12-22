namespace RadioEncoder.Core.Alerts;

public sealed class AlertOptions
{
    public const string Section = "Alerts";

    /// <summary>Fichier contenant l'adresse du webhook, qui vaut mot de passe. Vide : aucune alerte envoyée.</summary>
    public string WebhookUrlFile { get; set; } = "";

    /// <summary>Durée sans direct, diffusion demandée, avant de la déclarer coupée.</summary>
    public int StreamDelaySeconds { get; set; } = 30;

    /// <summary>Adresse publique du flux diffusé, écoutée pendant le direct. Vide : pas d'écoute.</summary>
    public string ReturnUrl { get; set; } = "";

    /// <summary>Durée muette ou injoignable avant de signaler le retour antenne.</summary>
    public int ReturnDelaySeconds { get; set; } = 30;
}
