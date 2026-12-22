namespace RadioEncoder.Core.Recording;

public sealed class RecordingOptions
{
    public const string Section = "Recording";

    /// <summary>Dossier par défaut des enregistrements. Vide : ~/recordings/manual.</summary>
    public string Directory { get; set; } = "";

    /// <summary>Dossier de suivi des enregistrements en cours. Vide : ~/.local/share/radio-encoder.</summary>
    public string StateDirectory { get; set; } = "";

    /// <summary>Après une interruption plus longue, l'enregistrement est finalisé au lieu de reprendre.</summary>
    public int ResumeMinutes { get; set; } = 10;

    public string EffectiveDirectory => Directory.Length > 0
        ? Directory
        : Path.Combine(Folder(Environment.SpecialFolder.UserProfile), "recordings", "manual");

    public string EffectiveStateDirectory => StateDirectory.Length > 0
        ? StateDirectory
        : Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "radio-encoder");

    private static string Folder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
}
