namespace RadioEncoder.Core.Streaming;

public enum CaptureState
{
    Stopped,
    Starting,
    Running,
    Lost,
}

public enum StreamState
{
    Stopped,
    WaitingForAudio,
    Connecting,
    Live,
    Reconnecting,
}

public sealed record CaptureStatus(CaptureState State, string? Error = null);

public sealed record StreamStatus(StreamState State, string? Error = null);

/// <summary>État courant : la panne de carte son y est distincte de la panne réseau.</summary>
public sealed class EncoderStatus
{
    private volatile CaptureStatus _capture = new(CaptureState.Stopped);
    private volatile StreamStatus _stream = new(StreamState.Stopped);

    public CaptureStatus Capture
    {
        get => _capture;
        set => _capture = value;
    }

    public StreamStatus Stream
    {
        get => _stream;
        set => _stream = value;
    }
}
