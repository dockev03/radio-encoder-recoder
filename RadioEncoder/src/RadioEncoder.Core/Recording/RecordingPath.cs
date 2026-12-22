namespace RadioEncoder.Core.Recording;

public static class RecordingPath
{
    /// <summary>Fichier final demandé, extension comprise. Ne touche pas au disque.</summary>
    public static string Build(string directory, string? fileName, RecordingFormat format, DateTime now)
    {
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new RecordingException(
                RecordingError.InvalidRequest, "Le dossier d'enregistrement doit être un chemin absolu.");
        }

        // Empêche d'injecter un chemin dans le nom du fichier.
        var name = Path.GetFileName((fileName ?? "").Trim());
        foreach (var known in Enum.GetValues<RecordingFormat>())
        {
            if (name.EndsWith(Extension(known), StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^Extension(known).Length];
                break;
            }
        }

        if (name.Length == 0)
        {
            name = $"enregistrement_{now:ddMMyyyy-HHmmss}";
        }

        if (name.Any(char.IsControl))
        {
            throw new RecordingException(RecordingError.InvalidRequest, "Nom de fichier invalide.");
        }

        return Path.Combine(Path.GetFullPath(directory), name + Extension(format));
    }

    /// <summary>Première copie numérotée libre : nom_1, nom_2…</summary>
    public static string AvailableCopy(string file)
    {
        var stem = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file));
        for (var number = 1; ; number++)
        {
            var candidate = $"{stem}_{number}{Path.GetExtension(file)}";
            if (!Path.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string Extension(RecordingFormat format) => format switch
    {
        RecordingFormat.Wav => ".wav",
        RecordingFormat.Flac => ".flac",
        RecordingFormat.Mp3 => ".mp3",
        _ => throw new RecordingException(RecordingError.InvalidRequest, "Format d'enregistrement inconnu."),
    };
}
