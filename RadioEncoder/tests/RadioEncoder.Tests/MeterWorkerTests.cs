using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Service complet ; le son est publié directement, sans passer par la capture.</summary>
public sealed class MeterWorkerTests : IAsyncLifetime
{
    private readonly string _passwordFile = Path.GetTempFileName();
    private readonly FakeIcecast _server = new();
    private IHost? _host;

    private AudioMeter Meter => _host!.Services.GetRequiredService<AudioMeter>();

    private AntennaMeter AntennaMeter => _host!.Services.GetRequiredService<AntennaMeter>();

    public Task InitializeAsync() => File.WriteAllTextAsync(_passwordFile, "secret");

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        _server.Dispose();
        File.Delete(_passwordFile);
    }

    [Fact]
    public async Task Measures_ThenClears_WhenSoundStops_ThenResumes()
    {
        await StartAsync(new StreamTimings { MeterLoss = TimeSpan.FromMilliseconds(200) });
        for (var i = 0; i < 2; i++)
        {
            await PublishUntilAsync(1.5, () => Meter.Status.Alerts == (AudioAlerts.LeftClipping | AudioAlerts.RightClipping));
            await Wait.UntilAsync(() => Meter.Status is { Receiving: false, Alerts: AudioAlerts.None });
        }
    }

    [Fact]
    public async Task IntegratedLoudness_RestartsWithTheStream_ButNotOnReconnection()
    {
        await StartAsync(
            new StreamTimings { StreamRetry = (_, _) => TimeSpan.Zero },
            "--Capture:Source=test",
            "--Stream:AutoStart=true",
            "--Stream:Host=127.0.0.1",
            $"--Stream:Port={_server.Port}",
            $"--Stream:PasswordFile={_passwordFile}");
        var status = _host!.Services.GetRequiredService<EncoderStatus>();

        await PublishUntilAsync(0.5, () => AntennaMeter.Status.Integrated is not null);
        using (await _server.AcceptAsync(FakeIcecast.Accept))
        {
            await Wait.UntilAsync(() => status.Stream.State == StreamState.Live);
            Assert.Null(AntennaMeter.Status.Integrated);
            await PublishUntilAsync(0.5, () => AntennaMeter.Status.Integrated is not null);
        }

        // La coupure n'est vue qu'en envoyant du son, qui sert aussi à se reconnecter.
        await PublishUntilAsync(0.5, () => status.Stream.State != StreamState.Live);
        var publishing = PublishUntilAsync(0.5, () => status.Stream.State == StreamState.Live);
        using var second = await _server.AcceptAsync(FakeIcecast.Accept);
        await publishing;
        Assert.NotNull(AntennaMeter.Status.Integrated);
    }

    [Fact]
    public async Task Host_RefusesInvalidThresholds()
    {
        using var host = EncoderHost.CreateBuilder(["--Meter:SilenceDb=5"]).Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains("Meter:SilenceDb", Assert.Single(error.Failures));
    }

    private async Task StartAsync(StreamTimings timings, params string[] arguments)
    {
        var builder = EncoderHost.CreateBuilder(arguments);
        builder.Services.AddSingleton<IFfmpeg>(new FakeFfmpeg());
        builder.Services.AddSingleton(timings);
        _host = builder.Build();
        await _host.StartAsync();
    }

    private async Task PublishUntilAsync(double amplitude, Func<bool> condition)
    {
        var hub = _host!.Services.GetRequiredService<AudioHub>();
        var chunk = Signal.Sine(0.02, amplitude, amplitude).Single();
        await Wait.UntilAsync(() =>
        {
            hub.Publish(chunk);
            return condition();
        });
    }
}
