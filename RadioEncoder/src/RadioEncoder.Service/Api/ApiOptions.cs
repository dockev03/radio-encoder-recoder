namespace RadioEncoder.Service.Api;

public sealed class ApiOptions
{
    public const string Section = "Api";

    public bool Enabled { get; set; } = true;

    /// <summary>Socket Unix de l'API locale. Vide : voir <see cref="DefaultSocket"/>.</summary>
    public string Socket { get; set; } = "";

    /// <summary>Dossiers utilisables pour enregistrer. Vide : dossier personnel, /media et /mnt.</summary>
    public string[] AllowedRoots { get; set; } = [];

    public string EffectiveSocket => Socket.Length > 0 ? Socket : DefaultSocket;

    public static string DefaultSocket
    {
        get
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var parent = string.IsNullOrEmpty(runtime)
                ? Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
                : runtime;
            return Path.Combine(parent, "radio-encoder", "api.sock");
        }
    }
}
