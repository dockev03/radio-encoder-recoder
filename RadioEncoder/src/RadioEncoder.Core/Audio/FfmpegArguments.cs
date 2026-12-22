using System.Globalization;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Core.Audio;

public static class FfmpegArguments
{
    private static readonly string SampleRate = AudioFormat.SampleRate.ToString(CultureInfo.InvariantCulture);
    private static readonly string Channels = AudioFormat.Channels.ToString(CultureInfo.InvariantCulture);

    public static string[] Capture(CaptureOptions options) =>
    [
        "-nostdin",
        "-f", options.InputFormat, "-i", options.Source,
        "-ar", SampleRate, "-ac", Channels,
        "-f", AudioFormat.FfmpegFormat, "-flush_packets", "1", "pipe:1",
    ];

    /// <summary>Décode un flux réseau, avec abandon après 10 s sans donnée.</summary>
    public static string[] Listen(string url) =>
    [
        "-nostdin",
        "-protocol_whitelist", "http,https,tcp,tls", "-rw_timeout", "10000000", "-i", url,
        "-vn", "-ar", SampleRate, "-ac", Channels,
        "-f", AudioFormat.FfmpegFormat, "-flush_packets", "1", "pipe:1",
    ];

    /// <summary>Lit un fichier local en boucle, au rythme de la lecture du tube.</summary>
    public static string[] Loop(string file) =>
    [
        "-nostdin",
        "-protocol_whitelist", "file", "-stream_loop", "-1", "-i", file,
        "-vn", "-ar", SampleRate, "-ac", Channels,
        "-f", AudioFormat.FfmpegFormat, "-flush_packets", "1", "pipe:1",
    ];

    /// <summary>Filtre le son en continu. Les options d'entrée évitent l'analyse initiale, qui retarderait le son d'une seconde.</summary>
    public static string[] Process(string filters) =>
    [
        "-probesize", "32", "-analyzeduration", "0", "-fflags", "nobuffer",
        "-f", AudioFormat.FfmpegFormat, "-ar", SampleRate, "-ac", Channels, "-i", "pipe:0",
        "-af", filters,
        "-ar", SampleRate, "-ac", Channels,
        "-f", AudioFormat.FfmpegFormat, "-flush_packets", "1", "pipe:1",
    ];

    public static string[] Encode(StreamOptions options) =>
    [
        "-f", AudioFormat.FfmpegFormat, "-ar", SampleRate, "-ac", Channels, "-i", "pipe:0",
        "-b:a", string.Create(CultureInfo.InvariantCulture, $"{options.BitrateKbps}k"),
        .. CodecArguments(options.Codec),
        "-flush_packets", "1", "pipe:1",
    ];

    /// <summary>Encode un enregistrement terminé, reçu en PCM sur l'entrée standard, vers un fichier.</summary>
    public static string[] Record(RecordingFormat format, string file) =>
    [
        "-f", AudioFormat.FfmpegFormat, "-ar", SampleRate, "-ac", Channels, "-i", "pipe:0",
        .. RecordingCodecArguments(format),
        "-y", file,
    ];

    /// <summary>Enregistrement légal : écrit au fil de l'eau, le fichier reste lisible après un arrêt brutal.</summary>
    public static string[] Legal(int bitrateKbps, string file) =>
    [
        "-f", AudioFormat.FfmpegFormat, "-ar", SampleRate, "-ac", Channels, "-i", "pipe:0",
        "-c:a", "libmp3lame", "-b:a", string.Create(CultureInfo.InvariantCulture, $"{bitrateKbps}k"),
        "-f", "mp3", "-flush_packets", "1", "-n", file,
    ];

    public static string ContentType(StreamCodec codec) => codec switch
    {
        StreamCodec.Mp3 => "audio/mpeg",
        StreamCodec.Aac => "audio/aac",
        StreamCodec.Opus => "application/ogg",
        _ => throw new ArgumentOutOfRangeException(nameof(codec)),
    };

    private static string[] RecordingCodecArguments(RecordingFormat format) => format switch
    {
        // RF64 : au-delà de 4 Go, un WAV classique est illisible.
        RecordingFormat.Wav => ["-c:a", "pcm_s16le", "-rf64", "auto", "-f", "wav"],
        RecordingFormat.Flac => ["-c:a", "flac", "-compression_level", "5", "-f", "flac"],
        RecordingFormat.Mp3 => ["-c:a", "libmp3lame", "-b:a", "320k", "-f", "mp3"],
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    private static string[] CodecArguments(StreamCodec codec) => codec switch
    {
        StreamCodec.Mp3 => ["-c:a", "libmp3lame", "-id3v2_version", "0", "-write_xing", "0", "-f", "mp3"],
        StreamCodec.Aac => ["-c:a", "aac", "-f", "adts"],
        StreamCodec.Opus => ["-c:a", "libopus", "-page_duration", "200000", "-f", "ogg"],
        _ => throw new ArgumentOutOfRangeException(nameof(codec)),
    };
}
