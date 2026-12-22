namespace RadioEncoder.Core.Processing;

/// <summary>Choix de l'opérateur (traitement activé ou non), conservé après un redémarrage par la présence d'un fichier.</summary>
public sealed class ProcessingSwitch
{
    private readonly Lock _lock = new();
    private readonly string _file;
    private volatile bool _enabled;

    public ProcessingSwitch(ProcessingOptions options, string stateDirectory)
    {
        // Pas de .json : ce dossier est aussi celui des suivis d'enregistrement.
        _file = Path.Combine(stateDirectory, "processing.enabled");
        Available = options.Available;
        _enabled = Available && File.Exists(_file);
    }

    public bool Available { get; }

    public bool Enabled => _enabled;

    /// <summary>S'applique toujours ; retourne l'erreur si le choix n'a pas pu être conservé.</summary>
    public Exception? Set(bool enabled)
    {
        if (enabled && !Available)
        {
            throw new InvalidOperationException("Aucun filtre configuré (Processing:Filters).");
        }

        lock (_lock)
        {
            _enabled = enabled;
            try
            {
                if (enabled)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                    File.WriteAllBytes(_file, []);
                }
                else if (File.Exists(_file))
                {
                    File.Delete(_file);
                }

                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e;
            }
        }
    }
}
