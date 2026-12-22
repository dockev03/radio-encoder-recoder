namespace RadioEncoder.Core.Automation;

/// <summary>Réception des webhooks d'AntennaLive. Désactivée tant que <see cref="Url"/> est vide.</summary>
public sealed class WebhookOptions
{
    public const string Section = "Webhook";

    /// <summary>Adresse d'écoute, par exemple http://0.0.0.0:8082.</summary>
    public string Url { get; set; } = "";

    /// <summary>Fichier contenant le jeton, relu à chaque appel.</summary>
    public string TokenFile { get; set; } = "";

    public bool Enabled => Url.Length > 0;

    public IEnumerable<string> Validate()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttp)
        {
            yield return "Webhook:Url doit être une adresse http://, par exemple http://0.0.0.0:8082.";
        }

        if (TokenFile.Length == 0)
        {
            yield return "Webhook:TokenFile est absent.";
        }
    }
}
