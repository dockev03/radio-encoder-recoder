using System.Text.Json;
using System.Text.Json.Serialization;

namespace RadioEncoder.Core.Recording;

/// <summary>Tout ce qu'il faut pour reprendre ou finaliser un enregistrement après un crash.</summary>
public sealed record RecordingManifest
{
    public required string Id { get; init; }

    public required string File { get; init; }

    public required RecordingFormat Format { get; init; }

    /// <summary>Dossier des segments, sur le même disque que le fichier final.</summary>
    public required string WorkDirectory { get; init; }

    public bool Overwrite { get; init; }

    /// <summary>Son de l'antenne au lieu du son brut ; conservé pour reprendre avec la même source.</summary>
    public bool Processed { get; init; }

    /// <summary>Lancé par l'automatisation ; conservé pour qu'elle puisse l'arrêter après un redémarrage.</summary>
    public bool Automatic { get; init; }

    public RecordingState State { get; init; } = RecordingState.Recording;

    public int Dropouts { get; init; }

    /// <summary>Encodage terminé : il ne reste qu'à déplacer le fichier, si ce n'est déjà fait.</summary>
    public bool Encoded { get; init; }

    /// <summary>Résultat de l'encodage, avant son déplacement.</summary>
    [JsonIgnore]
    public string EncodedFile => Path.Combine(WorkDirectory, "final" + Path.GetExtension(File));

    /// <summary>Segments PCM, dans l'ordre.</summary>
    public string[] Segments() =>
        [.. Directory.GetFiles(WorkDirectory, "segment_*.pcm").Order(StringComparer.Ordinal)];

    public string NextSegment() => Path.Combine(WorkDirectory, $"segment_{Segments().Length + 1:D6}.pcm");
}

/// <summary>Enregistrements non terminés, un fichier JSON chacun.</summary>
public sealed class RecordingStore(string directory) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private FileStream? _lock;

    public bool Exists => Directory.Exists(directory);

    /// <summary>Interdit à deux services de gérer les mêmes enregistrements.</summary>
    public void Lock()
    {
        if (_lock is null)
        {
            Directory.CreateDirectory(directory);
            _lock = new FileStream(
                Path.Combine(directory, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
    }

    public string[] Files() => Directory.GetFiles(directory, "*.json");

    public static RecordingManifest Load(string file) =>
        JsonSerializer.Deserialize<RecordingManifest>(File.ReadAllBytes(file), Json)
        ?? throw new JsonException("Fichier de suivi vide.");

    /// <summary>Écriture atomique : un crash laisse l'ancienne version ou la nouvelle, jamais un mélange.</summary>
    public void Save(RecordingManifest manifest)
    {
        var temporary = PathOf(manifest) + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, manifest, Json);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, PathOf(manifest), overwrite: true);
    }

    /// <summary>Date la dernière activité, pour mesurer la durée d'une interruption.</summary>
    public void Touch(RecordingManifest manifest) => File.SetLastWriteTimeUtc(PathOf(manifest), DateTime.UtcNow);

    public void Delete(RecordingManifest manifest) => File.Delete(PathOf(manifest));

    public void Dispose() => _lock?.Dispose();

    private string PathOf(RecordingManifest manifest) => Path.Combine(directory, manifest.Id + ".json");
}
