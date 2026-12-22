using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

public class StreamConfigurationTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 5)]
    [InlineData(4, 10)]
    [InlineData(5, 30)]
    [InlineData(500, 30)]
    public void NetworkFailure_BacksOff(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), RetryPolicy.ForStream(new IOException(), failures));

    [Theory]
    [InlineData(401, 60)]
    [InlineData(403, 10)]
    [InlineData(500, 1)]
    public void Rejection_HasItsOwnDelay(int status, int seconds) =>
        Assert.Equal(
            TimeSpan.FromSeconds(seconds), RetryPolicy.ForStream(new IcecastRejectedException(status, ""), 1));

    [Theory]
    [InlineData(StreamCodec.Mp3, "libmp3lame", "audio/mpeg")]
    [InlineData(StreamCodec.Aac, "aac", "audio/aac")]
    [InlineData(StreamCodec.Opus, "libopus", "application/ogg")]
    public void Encoder_UsesConfiguredCodecAndBitrate(StreamCodec codec, string encoder, string contentType)
    {
        var arguments = FfmpegArguments.Encode(new StreamOptions { Codec = codec, BitrateKbps = 128 });
        Assert.Equal(encoder, arguments[Array.IndexOf(arguments, "-c:a") + 1]);
        Assert.Equal("128k", arguments[Array.IndexOf(arguments, "-b:a") + 1]);
        Assert.Equal(contentType, FfmpegArguments.ContentType(codec));
    }

    [Fact]
    public void Validate_AcceptsCompleteOptions() => Assert.Empty(Valid().Validate());

    [Fact]
    public void Validate_RejectsInvalidOptions()
    {
        Action<StreamOptions>[] mistakes =
        [
            o => o.Host = "",
            o => o.Host = "http://exemple.fr",
            o => o.Port = 0,
            o => o.Mount = "live",
            o => o.Mount = "/live\r\nX: y",
            o => o.Username = "a:b",
            o => o.PasswordFile = "",
            o => o.StationName = "Radio\r\nX: y",
            o => o.Codec = (StreamCodec)42,
            o => o.BitrateKbps = 1000,
        ];
        foreach (var mistake in mistakes)
        {
            var options = Valid();
            mistake(options);
            Assert.Single(options.Validate());
        }
    }

    [Fact]
    public async Task Host_StartsUnconfigured_WhenAutoStartIsOff()
    {
        using var host = EncoderHost.CreateBuilder([]).Build();
        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task Host_RefusesIncompleteConfiguration_WhenAutoStartIsOn()
    {
        using var host = EncoderHost.CreateBuilder(["--Stream:AutoStart=true"]).Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains(error.Failures, f => f.Contains("Stream:Host"));
        Assert.Contains(error.Failures, f => f.Contains("Capture:Source"));
    }

    private static StreamOptions Valid() => new() { Host = "exemple.fr", Mount = "/live", PasswordFile = "secret" };
}
