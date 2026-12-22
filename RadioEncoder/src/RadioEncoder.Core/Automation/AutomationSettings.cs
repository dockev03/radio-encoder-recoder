namespace RadioEncoder.Core.Automation;

/// <summary>Choix de l'opérateur ; tout est désactivé par défaut.</summary>
public sealed record AutomationChoices(bool AutoBroadcast = false, bool AutoRecord = false, bool RecordProcessed = false);

/// <summary>Choix d'automatisation, conservés après un redémarrage.</summary>
public sealed class AutomationSettings
{
    private readonly Lock _lock = new();
    private readonly string _file;
    private volatile AutomationChoices _current;

    public AutomationSettings(string stateDirectory)
    {
        // Pas de .json : ce dossier est aussi celui des suivis d'enregistrement.
        _file = Path.Combine(stateDirectory, "automation.conf");
        _current = Read();
    }

    public AutomationChoices Current => _current;

    /// <summary>S'applique toujours ; retourne l'erreur si le choix n'a pas pu être conservé.</summary>
    public Exception? Update(Func<AutomationChoices, AutomationChoices> change)
    {
        lock (_lock)
        {
            _current = change(_current);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllLines(_file, Enabled(_current));
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e;
            }
        }
    }

    private static IEnumerable<string> Enabled(AutomationChoices choices)
    {
        if (choices.AutoBroadcast)
        {
            yield return nameof(choices.AutoBroadcast);
        }

        if (choices.AutoRecord)
        {
            yield return nameof(choices.AutoRecord);
        }

        if (choices.RecordProcessed)
        {
            yield return nameof(choices.RecordProcessed);
        }
    }

    private AutomationChoices Read()
    {
        try
        {
            if (!File.Exists(_file))
            {
                return new();
            }

            var lines = File.ReadAllLines(_file);
            return new(
                lines.Contains(nameof(AutomationChoices.AutoBroadcast)),
                lines.Contains(nameof(AutomationChoices.AutoRecord)),
                lines.Contains(nameof(AutomationChoices.RecordProcessed)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }
}
