namespace RadioEncoder.Core.Audio;

/// <summary>Format PCM interne : 16 bits signé, 48 kHz, stéréo.</summary>
public static class AudioFormat
{
    public const int SampleRate = 48_000;
    public const int Channels = 2;
    public const string FfmpegFormat = "s16le";

    /// <summary>Blocs de 20 ms : toujours un nombre entier d'échantillons stéréo.</summary>
    public const int ChunkBytes = SampleRate / 50 * Channels * sizeof(short);
    public const int ChunksPerSecond = 50;
}
