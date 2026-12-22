namespace RadioEncoder.Core.Automation;

public sealed record Track(DateTimeOffset Time, string Artist, string Title);

/// <summary>Titres annoncés par AntennaLive depuis le lancement du service.</summary>
public sealed class TrackList
{
    private const int Capacity = 200;

    private readonly Lock _lock = new();
    private readonly LinkedList<(Track Track, long Received)> _tracks = new();

    public void Add(Track track)
    {
        lock (_lock)
        {
            _tracks.AddFirst((track, Environment.TickCount64));
            if (_tracks.Count > Capacity)
            {
                _tracks.RemoveLast();
            }
        }
    }

    /// <summary>Le plus récent d'abord.</summary>
    public Track[] Latest(int count)
    {
        lock (_lock)
        {
            return [.. _tracks.Take(count).Select(t => t.Track)];
        }
    }

    /// <summary>Dernier titre s'il vient d'arriver : il joue au démarrage de l'enregistrement.</summary>
    public Track? Recent(TimeSpan age)
    {
        lock (_lock)
        {
            return _tracks.First is { } first && Environment.TickCount64 - first.Value.Received <= age.TotalMilliseconds
                ? first.Value.Track
                : null;
        }
    }
}
