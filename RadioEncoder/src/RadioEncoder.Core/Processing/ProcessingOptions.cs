namespace RadioEncoder.Core.Processing;

public sealed class ProcessingOptions
{
    public const string Section = "Processing";

    /// <summary>Chaîne de filtres FFmpeg (option -af). Vide : traitement indisponible.</summary>
    public string Filters { get; set; } = "";

    public bool Available => !string.IsNullOrWhiteSpace(Filters);
}
