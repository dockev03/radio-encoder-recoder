using System.Security.Cryptography;
using RadioEncoder.Core.Standby;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Setup;

/// <summary>Réglages à écrire, et secrets (nom de fichier, contenu) à déposer à côté.</summary>
public sealed record SetupResult(SortedDictionary<string, string> Values, Dictionary<string, string> Secrets)
{
    public bool Secondary => Values.ContainsKey("Standby__PrimaryUrl");
}

/// <summary>Les questions. N'écrit rien : voir <see cref="Store"/>.</summary>
public sealed class Wizard(
    Prompter prompt,
    string directory,
    IReadOnlyList<string> sources,
    Func<Uri, bool> reachable)
{
    private const string PasswordName = "stream.pass";
    private const string TokenName = "webhook.token";
    private const string AlertName = "alertes.url";

    private static readonly string[] LogoExtensions = [".png", ".jpg", ".jpeg", ".webp", ".svg"];

    private readonly SortedDictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _secrets = [];

    public SetupResult Run(IReadOnlyDictionary<string, string> current)
    {
        // Les réglages ajoutés à la main (Processing__Filters…) sont conservés.
        foreach (var (key, value) in current)
        {
            _values[key] = value;
        }

        var secondary = prompt.Confirm("Ce PC est-il le PC de SECOURS ?", current.ContainsKey("Standby__PrimaryUrl"));
        Station();
        Source();
        Stream();
        if (secondary)
        {
            Standby();
        }
        else
        {
            Principal();
        }

        if (prompt.Confirm("Configurer les options avancées ?", false))
        {
            Advanced(secondary);
        }

        return new(_values, _secrets);
    }

    private void Station()
    {
        prompt.Say("\n== Station ==");
        var name = prompt.Ask("Nom de la station", Get("Station__Name", "Radio"));
        Set("Station__Name", name);
        Set("Stream__StationName", name);
        Set("Station__Logo", prompt.AskOptional("Logo (chemin absolu)", Get("Station__Logo"), path =>
            Path.IsPathFullyQualified(path) && File.Exists(path)
                && LogoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                    ? null
                    : "Fichier PNG, JPEG, WebP ou SVG existant attendu."));
    }

    private void Source()
    {
        prompt.Say("\n== Audio ==");
        for (var i = 0; i < sources.Count; i++)
        {
            prompt.Say($"  {i + 1}. {sources[i]}");
        }

        if (sources.Count == 0)
        {
            prompt.Say("Aucune source détectée (pactl list short sources) : saisir son nom.");
        }

        var answer = prompt.Ask("Source audio (numéro ou nom)", Get("Capture__Source"), value =>
            value.Length == 0 || (int.TryParse(value, out var n) && (n < 1 || n > sources.Count))
                ? "Choisir une source."
                : null);
        Set("Capture__Source", int.TryParse(answer, out var index) ? sources[index - 1] : answer);
    }

    private void Stream()
    {
        prompt.Say("\n== Diffusion ==");
        while (true)
        {
            var options = new StreamOptions
            {
                Host = prompt.Ask("Serveur (nom d'hôte seul)", Get("Stream__Host")),
                Port = prompt.AskNumber("Port", Number("Stream__Port", 8005), 1, 65535),
                Tls = prompt.Confirm("Connexion chiffrée (TLS) ?", Flag("Stream__Tls")),
                Mount = prompt.Ask("Point de montage", Get("Stream__Mount", "/")),
                Username = prompt.Ask("Identifiant", Get("Stream__Username", "source")),
                PasswordFile = Path.Combine(directory, PasswordName),
                Codec = Enum.Parse<StreamCodec>(prompt.Ask("Codec (Mp3, Aac, Opus)", Get("Stream__Codec", "Mp3"),
                    value => Enum.TryParse<StreamCodec>(value, true, out var c) && Enum.IsDefined(c)
                        ? null
                        : "Mp3, Aac ou Opus."), true),
                BitrateKbps = prompt.AskNumber("Débit (kb/s)", Number("Stream__BitrateKbps", 192), 32, 320),
            };

            var errors = options.Validate().ToList();
            if (errors.Count > 0)
            {
                errors.ForEach(prompt.Say);
                continue;
            }

            Set("Stream__Host", options.Host);
            Set("Stream__Port", options.Port.ToString());
            Set("Stream__Tls", Text(options.Tls));
            Set("Stream__Mount", options.Mount);
            Set("Stream__Username", options.Username);
            Set("Stream__PasswordFile", options.PasswordFile);
            Set("Stream__Codec", options.Codec.ToString());
            Set("Stream__BitrateKbps", options.BitrateKbps.ToString());
            Secret("Mot de passe de diffusion", PasswordName);
            return;
        }
    }

    private void Principal()
    {
        prompt.Say("\n== PC principal ==");
        Set("Standby__PrimaryUrl", "");
        Set("Standby__DelaySeconds", "");
        Set("Stream__AutoStart", Text(prompt.Confirm(
            "Diffuser dès le lancement du service ?", Flag("Stream__AutoStart"))));
        var legal = prompt.Confirm("Activer l'enregistrement légal ?", Flag("LegalRecording__Enabled"));
        Set("LegalRecording__Enabled", Text(legal));
        if (legal)
        {
            Set("LegalRecording__RetentionDays", prompt.AskNumber(
                "Conservation en jours (voir la convention Arcom)",
                Number("LegalRecording__RetentionDays", 90), 1, 3650).ToString());
        }
    }

    private void Standby()
    {
        prompt.Say("\n== PC de secours ==");
        Set("Stream__AutoStart", "false");
        Set("LegalRecording__Enabled", "false");
        Set("Webhook__Url", "");
        Set("Webhook__TokenFile", "");

        while (true)
        {
            var options = new StandbyOptions
            {
                PrimaryUrl = prompt.Ask("Dashboard du principal (ex. http://192.168.1.10:8081)",
                    Get("Standby__PrimaryUrl"),
                    value => new StandbyOptions { PrimaryUrl = value }.HealthAddress is null
                        ? "Adresse http ou https attendue."
                        : null),
            };
            if (reachable(options.HealthAddress!)
                || prompt.Confirm("Le principal ne répond pas. Garder cette adresse ?", false))
            {
                Set("Standby__PrimaryUrl", options.PrimaryUrl);
                break;
            }
        }

        Set("Standby__DelaySeconds", prompt.AskNumber(
            "Durée de panne avant de prendre l'antenne (s)",
            Number("Standby__DelaySeconds", 15), 5, 3600).ToString());
    }

    private void Advanced(bool secondary)
    {
        prompt.Say("\n== AzuraCast (auditeurs, prochaine émission) ==");
        var azura = prompt.AskOptional("Adresse d'AzuraCast", Get("AzuraCast__Url"), CheckHttp);
        Set("AzuraCast__Url", azura);
        Set("AzuraCast__Station", azura.Length == 0 ? "" : prompt.Ask(
            "Nom court ou numéro de la station", Get("AzuraCast__Station"),
            value => value.Length > 0 ? null : "Valeur obligatoire."));

        prompt.Say("\n== Alertes et retour antenne ==");
        if (prompt.Confirm("Envoyer les alertes à un webhook ?", Get("Alerts__WebhookUrlFile").Length > 0))
        {
            Set("Alerts__WebhookUrlFile", Path.Combine(directory, AlertName));
            Secret("Adresse du webhook (masquée)", AlertName);
        }
        else
        {
            Set("Alerts__WebhookUrlFile", "");
        }

        Set("Alerts__ReturnUrl", prompt.AskOptional(
            "Flux public à écouter pendant le direct", Get("Alerts__ReturnUrl"), CheckHttp));

        if (secondary)
        {
            return;
        }

        prompt.Say("\n== Webhooks AntennaLive ==");
        if (!prompt.Confirm("Recevoir les webhooks (port 8082) ?", Get("Webhook__Url").Length > 0))
        {
            Set("Webhook__Url", "");
            Set("Webhook__TokenFile", "");
            return;
        }

        Set("Webhook__Url", Get("Webhook__Url", "http://0.0.0.0:8082"));
        var token = Path.Combine(directory, TokenName);
        Set("Webhook__TokenFile", token);
        if (!File.Exists(token))
        {
            _secrets[TokenName] = RandomNumberGenerator.GetHexString(64, lowercase: true);
        }

        prompt.Say($"Jeton à recopier dans AntennaLive : cat {token}");
    }

    private void Secret(string question, string file)
    {
        var secret = prompt.Secret(question, File.Exists(Path.Combine(directory, file)));
        if (secret.Length > 0)
        {
            _secrets[file] = secret;
        }
    }

    private static string? CheckHttp(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
            ? null
            : "Adresse http ou https attendue.";

    private string Get(string key, string fallback = "") => _values.GetValueOrDefault(key, fallback);

    private int Number(string key, int fallback) => int.TryParse(Get(key), out var n) ? n : fallback;

    private bool Flag(string key) => bool.TryParse(Get(key), out var flag) && flag;

    private static string Text(bool value) => value ? "true" : "false";

    private void Set(string key, string value)
    {
        if (value.Length == 0)
        {
            _values.Remove(key);
        }
        else
        {
            _values[key] = value;
        }
    }
}
