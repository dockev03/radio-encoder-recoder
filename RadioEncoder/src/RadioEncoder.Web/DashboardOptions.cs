namespace RadioEncoder.Web;

public sealed class DashboardOptions
{
    /// <summary>Port distinct de la version Python (8080), qui reste en service jusqu'à la recette.</summary>
    public const string DefaultUrl = "http://0.0.0.0:8081";

    /// <summary>Socket Unix de l'API du service. Vide : même valeur par défaut que le service.</summary>
    public string Socket { get; set; } = "";

    /// <summary>Dossier du fichier des comptes. Vide : ~/.local/share/radio-encoder-web.</summary>
    public string DataDirectory { get; set; } = "";

    public string EffectiveDataDirectory => DataDirectory.Length > 0
        ? DataDirectory
        : Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "radio-encoder-web");

    public string EffectiveSocket
    {
        get
        {
            if (Socket.Length > 0)
            {
                return Socket;
            }

            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var parent = string.IsNullOrEmpty(runtime)
                ? Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
                : runtime;
            return Path.Combine(parent, "radio-encoder", "api.sock");
        }
    }
}

public sealed class StationOptions
{
    public const string Section = "Station";

    public string Name { get; set; } = "Radio";

    /// <summary>Image PNG, JPEG, WebP ou SVG ; vide : pas de logo.</summary>
    public string Logo { get; set; } = "";
}
