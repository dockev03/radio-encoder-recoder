namespace RadioEncoder.Core.Streaming;

public enum StreamCodec
{
    Mp3,
    Aac,
    Opus,
}

public sealed class StreamOptions
{
    public const string Section = "Stream";

    /// <summary>Diffuser dès le lancement du service.</summary>
    public bool AutoStart { get; set; }

    public string Host { get; set; } = "";

    public int Port { get; set; } = 8005;

    public bool Tls { get; set; }

    public string Mount { get; set; } = "/";

    public string Username { get; set; } = "source";

    /// <summary>Fichier contenant le mot de passe, relu à chaque connexion.</summary>
    public string PasswordFile { get; set; } = "";

    public string StationName { get; set; } = "Radio";

    public StreamCodec Codec { get; set; } = StreamCodec.Mp3;

    public int BitrateKbps { get; set; } = 192;

    /// <summary>Erreurs de configuration, en clair ; vide si tout est valide.</summary>
    public IEnumerable<string> Validate()
    {
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown)
        {
            yield return "Stream:Host est absent ou invalide (nom d'hôte seul, sans http://).";
        }

        if (Port is < 1 or > 65535)
        {
            yield return "Stream:Port doit être compris entre 1 et 65535.";
        }

        if (!Mount.StartsWith('/') || Mount.Any(c => c is <= ' ' or > '~'))
        {
            yield return "Stream:Mount doit commencer par « / », sans espace ni accent.";
        }

        if (Username.Length == 0 || Username.Contains(':') || Username.Any(char.IsControl))
        {
            yield return "Stream:Username est absent ou contient un caractère interdit.";
        }

        if (PasswordFile.Length == 0)
        {
            yield return "Stream:PasswordFile est absent.";
        }

        if (StationName.Any(char.IsControl))
        {
            yield return "Stream:StationName contient un caractère interdit.";
        }

        if (!Enum.IsDefined(Codec))
        {
            yield return "Stream:Codec doit valoir Mp3, Aac ou Opus.";
        }

        if (BitrateKbps is < 32 or > 320)
        {
            yield return "Stream:BitrateKbps doit être compris entre 32 et 320.";
        }
    }
}
