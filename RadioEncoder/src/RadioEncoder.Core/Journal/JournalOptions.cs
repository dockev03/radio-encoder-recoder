namespace RadioEncoder.Core.Journal;

public sealed class JournalOptions
{
    public const string Section = "Journal";

    /// <summary>Vide : sous-dossier « journal » du dossier de suivi des enregistrements.</summary>
    public string Directory { get; set; } = "";

    /// <summary>Au-delà, les jours les plus anciens sont supprimés.</summary>
    public int RetentionDays { get; set; } = 90;
}
