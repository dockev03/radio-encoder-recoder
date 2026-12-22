using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RadioEncoder.Core.Journal;

public enum JournalCategory
{
    Account,
    Stream,
    Recording,
    Audio,
    Settings,
}

/// <param name="Actor">Compte ou automatisme à l'origine de l'événement ; null : le service lui-même.</param>
public sealed record JournalEntry(DateTimeOffset Time, JournalCategory Category, string? Actor, string Message);

/// <summary>Un fichier par jour (heure locale), une ligne JSON par événement.</summary>
public sealed class JournalStore(string directory, int retentionDays)
{
    private const string Extension = ".jsonl";
    private const string DayFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions Json = new()
    {
        // Fichier lu par un humain : garder les accents. L'affichage web n'utilise que textContent.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter<JournalCategory>() },
    };

    private DateOnly? _purged;

    public void Append(JournalEntry entry)
    {
        var day = DateOnly.FromDateTime(entry.Time.DateTime);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(
                directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.AppendAllText(PathOf(day), JsonSerializer.Serialize(entry, Json) + "\n");
        if (_purged != day)
        {
            _purged = day;
            Purge(day);
        }
    }

    /// <returns>Les événements du jour, du plus récent au plus ancien.</returns>
    public IReadOnlyList<JournalEntry> Read(DateOnly day, JournalCategory? category, int limit)
    {
        if (!File.Exists(PathOf(day)))
        {
            return [];
        }

        Queue<JournalEntry> latest = new();
        using var file = new FileStream(PathOf(day), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } line)
        {
            if (Parse(line) is { } entry && (category is null || entry.Category == category))
            {
                latest.Enqueue(entry);
                if (latest.Count > limit)
                {
                    latest.Dequeue();
                }
            }
        }

        return [.. latest.Reverse()];
    }

    /// <summary>Une ligne coupée par une panne de courant ne doit pas masquer les autres.</summary>
    private static JournalEntry? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<JournalEntry>(line, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Purge(DateOnly today)
    {
        var oldest = today.AddDays(1 - Math.Max(1, retentionDays));
        foreach (var file in Directory.GetFiles(directory, "*" + Extension))
        {
            // Seuls les fichiers du journal sont supprimés.
            if (DateOnly.TryParseExact(
                    Path.GetFileNameWithoutExtension(file), DayFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day)
                && day < oldest)
            {
                File.Delete(file);
            }
        }
    }

    private string PathOf(DateOnly day) =>
        Path.Combine(directory, day.ToString(DayFormat, CultureInfo.InvariantCulture) + Extension);
}
