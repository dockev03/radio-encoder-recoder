namespace RadioEncoder.Core.Backup;

/// <summary>Fichier audio diffusé en boucle quand l'entrée est muette.</summary>
public sealed class BackupFileOptions
{
    public const string Section = "BackupFile";

    /// <summary>Chemin absolu. Vide : fonction désactivée.</summary>
    public string Path { get; set; } = "";

    /// <summary>Durée de blanc avant de lancer le fichier ; le seuil est Meter:SilenceDb.</summary>
    public double SilenceSeconds { get; set; } = 5;

    public bool Enabled => Path.Length > 0;
}
