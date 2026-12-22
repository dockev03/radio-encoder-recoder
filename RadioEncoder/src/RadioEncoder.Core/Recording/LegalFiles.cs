using System.Globalization;

namespace RadioEncoder.Core.Recording;

/// <summary>Noms et purge des fichiers de l'enregistrement légal.</summary>
public static class LegalFiles
{
    private const string Prefix = "legal_";
    private const string Extension = ".mp3";
    private const string Stamp = "yyyy-MM-dd_HH-mm-ss";

    /// <summary>Fichier à créer, sans jamais reprendre un nom existant.</summary>
    public static string Next(string directory, DateTime start)
    {
        var file = Path.Combine(directory, Prefix + start.ToString(Stamp, CultureInfo.InvariantCulture) + Extension);
        return Path.Exists(file) ? RecordingPath.AvailableCopy(file) : file;
    }

    /// <summary>Supprime les fichiers échus ; les autres fichiers du dossier ne sont jamais touchés.</summary>
    /// <returns>Le nombre de fichiers supprimés.</returns>
    public static int Purge(string directory, DateTime now, int retentionDays)
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        // Un fichier couvre une heure : son dernier son doit avoir dépassé la durée de conservation.
        var oldest = now.AddDays(-retentionDays).AddHours(-1);
        var deleted = 0;
        foreach (var file in Directory.GetFiles(directory, Prefix + "*" + Extension))
        {
            var name = Path.GetFileNameWithoutExtension(file)[Prefix.Length..];
            if (name.Length >= Stamp.Length
                && DateTime.TryParseExact(
                    name[..Stamp.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                && start < oldest)
            {
                File.Delete(file);
                deleted++;
            }
        }

        return deleted;
    }
}
