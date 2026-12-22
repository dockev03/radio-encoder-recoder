using System.Globalization;
using System.Text;
using RadioEncoder.Core.Automation;

namespace RadioEncoder.Core.Recording;

/// <summary>Liste horodatée des titres d'un enregistrement, lisible dans un tableur (CSV, « ; », UTF-8).</summary>
public static class TitleFile
{
    public const string WorkName = "titres.csv";

    public static void Append(string file, TimeSpan position, Track track)
    {
        var created = !File.Exists(file);
        using var writer = new StreamWriter(file, append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        if (created)
        {
            writer.WriteLine("Position;Heure;Artiste;Titre");
        }

        writer.WriteLine(string.Join(';',
            position.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
            track.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            Cell(track.Artist),
            Cell(track.Title)));
    }

    /// <summary>Un titre ne doit ni décaler les colonnes ni être exécuté comme formule par le tableur.</summary>
    private static string Cell(string value)
    {
        if (value.Length > 0 && "=+-@".Contains(value[0]))
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(';', '"') < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
