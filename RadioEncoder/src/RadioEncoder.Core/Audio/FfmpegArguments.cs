using System.Globalization;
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

    public static string[] Encode(StreamOptions options) =>
    [
        "-f", AudioFormat.FfmpegFormat, "-ar", SampleRate, "-ac", Channels, "-i", "pipe:0",
        "-b:a", string.Create(CultureInfo.InvariantCulture, $"{options.BitrateKbps}k"),
        .. CodecArguments(options.Codec),
        "-flush_packets", "1", "pipe:1",
    ];

    public static string ContentType(StreamCodec codec) => codec switch
    {
        StreamCodec.Mp3 => "audio/mpeg",
        StreamCodec.Aac => "audio/aac",
        StreamCodec.Opus => "application/ogg",
        _ => throw new ArgumentOutOfRangeException(nameof(codec)),
    };

    private static string[] CodecArguments(StreamCodec codec) => codec switch
    {
        StreamCodec.Mp3 => ["-c:a", "libmp3lame", "-id3v2_version", "0", "-write_xing", "0", "-f", "mp3"],
        StreamCodec.Aac => ["-c:a", "aac", "-f", "adts"],
        StreamCodec.Opus => ["-c:a", "libopus", "-page_duration", "200000", "-f", "ogg"],
        _ => throw new ArgumentOutOfRangeException(nameof(codec)),
    };
}
