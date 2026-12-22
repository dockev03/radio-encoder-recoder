namespace RadioEncoder.Core.Recording;

/// <summary>Enregistrement légal : le son de l'antenne en continu, un fichier MP3 par heure.</summary>
public sealed class LegalOptions
{
    public const string Section = "LegalRecording";

    public bool Enabled { get; set; }

    /// <summary>Vide : ~/recordings/legal.</summary>
    public string Directory { get; set; } = "";

    /// <summary>Au-delà, les fichiers sont supprimés.</summary>
    public int RetentionDays { get; set; } = 90;

    public int BitrateKbps { get; set; } = 128;

    public string EffectiveDirectory => Directory.Length > 0
        ? Directory
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            "recordings", "legal");
}
