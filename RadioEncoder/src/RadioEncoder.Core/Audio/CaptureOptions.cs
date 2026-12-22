namespace RadioEncoder.Core.Audio;

public sealed class CaptureOptions
{
    public const string Section = "Capture";

    public string FfmpegPath { get; set; } = "ffmpeg";

    /// <summary>Format d'entrée FFmpeg : « pulse » passe par pipewire-pulse.</summary>
    public string InputFormat { get; set; } = "pulse";

    /// <summary>Nom de la source audio. Vide : capture désactivée.</summary>
    public string Source { get; set; } = "";
}
