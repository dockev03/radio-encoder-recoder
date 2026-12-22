using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Processing;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Service complet : le son brut vaut 1, le son traité 9.</summary>
public sealed class ProcessingTests : IAsyncLifetime
{
    private const byte Raw = 1;
    private const byte Processed = 9;

    private readonly string _base = Directory.CreateTempSubdirectory("processing-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();
    private IHost? _host;
    private AudioHub.Subscription? _antenna;

    private ProcessingSwitch Switch => _host!.Services.GetRequiredService<ProcessingSwitch>();

    private ProcessingStatus Status => _host!.Services.GetRequiredService<EncoderStatus>().Processing;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await StopAsync();
        Directory.Delete(_base, recursive: true);
    }

    [Fact]
    public async Task Disabled_SendsRawSound_WithoutFfmpeg()
    {
        await StartAsync();
        Assert.Equal(Raw, await PassAsync());
        Assert.Equal(ProcessingState.Disabled, Status.State);
        Assert.Empty(_ffmpeg.Processors);
    }

    [Fact]
    public async Task Enabled_KeepsRawSound_UntilProcessedSoundIsReady_ThenGoesBack()
    {
        await StartAsync();
        Switch.Set(true);
        Assert.Equal(Raw, await PassAsync());
        Assert.Equal(ProcessingState.Starting, Status.State);

        await ActivateAsync();
        Assert.Equal(ProcessingState.Active, Status.State);

        Switch.Set(false);
        Assert.Equal(Raw, await PassAsync());
        Assert.Equal(ProcessingState.Disabled, Status.State);
        await Wait.UntilAsync(() => _ffmpeg.Processors.Single().Disposed);
    }

    [Fact]
    public async Task Crash_FallsBackToRawSound_ThenRecovers()
    {
        var retry = TimeSpan.FromHours(1);
        await StartAsync(new() { ProcessingRetry = _ => retry });
        Switch.Set(true);
        await ActivateAsync();

        var crashed = _ffmpeg.Processors.Single();
        crashed.LastError = "filtre cassé";
        crashed.Kill();
        await PassUntilAsync(() => Status.State == ProcessingState.Fallback);
        Assert.Equal("filtre cassé", Status.Error);
        Assert.Equal(Raw, await PassAsync());
        Assert.Single(_ffmpeg.Processors);

        // L'opérateur relance sans attendre le prochain essai.
        Switch.Set(false);
        Assert.Equal(Raw, await PassAsync());
        Switch.Set(true);
        await ActivateAsync();
        Assert.Equal(new(ProcessingState.Active), Status);
        Assert.Equal(2, _ffmpeg.Processors.Count);
    }

    [Fact]
    public async Task Failure_IsRetriedAutomatically()
    {
        await StartAsync(new() { ProcessingRetry = _ => TimeSpan.Zero });
        _ffmpeg.ProcessorStartError = "FFmpeg absent";
        Switch.Set(true);
        Assert.Equal(Raw, await PassAsync());
        Assert.Equal(new(ProcessingState.Fallback, "FFmpeg absent"), Status);

        _ffmpeg.ProcessorStartError = null;
        await ActivateAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FrozenProcessing_FallsBackToRawSound(bool onceActive)
    {
        var limit = TimeSpan.FromMilliseconds(200);
        var never = TimeSpan.FromHours(1);
        await StartAsync(new()
        {
            ProcessingStart = onceActive ? never : limit,
            ProcessingStall = onceActive ? limit : never,
            ProcessingRetry = _ => never,
        });
        Switch.Set(true);
        if (onceActive)
        {
            await ActivateAsync();
        }

        await PassUntilAsync(() => Status.State == ProcessingState.Fallback);
        Assert.Contains("ne répond plus", Status.Error);
        Assert.Equal(Raw, await PassAsync());
    }

    [Fact]
    public async Task SourcePause_IsNotAFailure()
    {
        await StartAsync(new() { ProcessingStall = TimeSpan.FromMilliseconds(50) });
        Switch.Set(true);
        await ActivateAsync();
        await Task.Delay(200);
        await ActivateAsync();
        Assert.Equal(ProcessingState.Active, Status.State);
        Assert.Single(_ffmpeg.Processors);
    }

    [Fact]
    public async Task Choice_SurvivesRestart_UnlessPresetIsRemoved()
    {
        await StartAsync();
        Assert.Null(Switch.Set(true));
        await StopAsync();

        await StartAsync();
        Assert.True(Switch.Enabled);
        await StopAsync();

        await StartAsync(filters: "");
        Assert.False(Switch.Enabled);
        Assert.Throws<InvalidOperationException>(() => Switch.Set(true));
        Assert.Null(Switch.Set(false));
        await StopAsync();

        await StartAsync();
        Assert.False(Switch.Enabled);
    }

    [Fact]
    public void Choice_IsApplied_EvenIfItCannotBeSaved()
    {
        var file = Path.Combine(_base, "fichier");
        File.WriteAllText(file, "");
        var choice = new ProcessingSwitch(new() { Filters = "volume=1" }, Path.Combine(file, "impossible"));
        Assert.NotNull(choice.Set(true));
        Assert.True(choice.Enabled);
    }

    [Theory]
    [InlineData(false, Raw)]
    [InlineData(true, Processed)]
    public async Task Recording_KeepsChosenSound(bool processed, byte expected)
    {
        await StartAsync();
        Switch.Set(true);
        await ActivateAsync();

        _host!.Services.GetRequiredService<EncoderStatus>().Capture = new(CaptureState.Running);
        var recorder = _host!.Services.GetRequiredService<Recorder>();
        var file = await recorder.StartRecordingAsync(
            new() { Directory = _base, FileName = "brut", Format = RecordingFormat.Wav, Processed = processed });
        Assert.Equal(processed, recorder.Status.Processed);
        for (var i = 0; i < 5; i++)
        {
            await _ffmpeg.Processors.Last().EmitAsync(Processed);
            Publish();
        }

        // Le son traité n'avance qu'avec la capture ; il reste sous le seuil de blocage.
        await PassUntilAsync(() => recorder.Status.Duration >= TimeSpan.FromMilliseconds(100));
        Assert.Equal(ProcessingState.Active, Status.State);
        await recorder.StopRecordingAsync();
        Assert.All(await File.ReadAllBytesAsync(file), b => Assert.Equal(expected, b));
    }

    [Fact]
    public async Task RecordingOfAntenna_KeepsRawSound_WhenProcessingIsOff()
    {
        await StartAsync();
        _host!.Services.GetRequiredService<EncoderStatus>().Capture = new(CaptureState.Running);
        var recorder = _host.Services.GetRequiredService<Recorder>();
        var file = await recorder.StartRecordingAsync(new() { Directory = _base, FileName = "antenne", Processed = true });
        await PassUntilAsync(() => recorder.Status.Duration > TimeSpan.Zero);
        await recorder.StopRecordingAsync();
        Assert.All(await File.ReadAllBytesAsync(file), b => Assert.Equal(Raw, b));
    }

    [Fact]
    public async Task RecordingOfAntenna_ResumesWithSameSound_AfterRestart()
    {
        await StartAsync();
        _host!.Services.GetRequiredService<EncoderStatus>().Capture = new(CaptureState.Running);
        var recorder = _host.Services.GetRequiredService<Recorder>();
        await recorder.StartRecordingAsync(new() { Directory = _base, FileName = "reprise", Processed = true });
        await PassUntilAsync(() => recorder.Status.Duration > TimeSpan.Zero);
        await StopAsync();

        await StartAsync();
        var status = _host!.Services.GetRequiredService<Recorder>().Status;
        Assert.Equal(RecordingState.Recording, status.State);
        Assert.True(status.Processed);
    }

    private async Task StartAsync(StreamTimings? timings = null, string filters = "volume=1")
    {
        var builder = EncoderHost.CreateBuilder([]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Processing:Filters"] = filters,
            ["Recording:StateDirectory"] = Path.Combine(_base, "state"),
        });
        builder.Services.AddSingleton<IFfmpeg>(_ffmpeg);
        builder.Services.AddSingleton(timings ?? new());
        _host = builder.Build();
        _antenna = _host.Services.GetRequiredService<AntennaHub>().Subscribe(1000);
        await _host.StartAsync();

        // Le relais s'abonne en tâche de fond : le premier son n'arrive qu'ensuite.
        await Wait.UntilAsync(() =>
        {
            Publish();
            return _antenna.Reader.TryPeek(out _);
        });
        await Task.Delay(50);
        _antenna.Drain();
    }

    private async Task StopAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
            _host = null;
        }
    }

    private void Publish()
    {
        var chunk = new byte[AudioFormat.ChunkBytes];
        Array.Fill(chunk, Raw);
        _host!.Services.GetRequiredService<AudioHub>().Publish(chunk);
    }

    /// <summary>Capture un bloc et retourne celui qui part à l'antenne.</summary>
    private async Task<byte> PassAsync()
    {
        _antenna!.Drain();
        Publish();
        using var timeout = new CancellationTokenSource(Wait.Limit);
        return (await _antenna.Reader.ReadAsync(timeout.Token)).Span[0];
    }

    private Task PassUntilAsync(Func<bool> condition) => Wait.UntilAsync(() =>
    {
        Publish();
        return condition();
    });

    /// <summary>Fait produire du son traité jusqu'à ce qu'il soit à l'antenne.</summary>
    private async Task ActivateAsync()
    {
        _antenna!.Drain();
        await PassUntilAsync(() => _ffmpeg.Processors.Any(p => !p.Disposed));
        await _ffmpeg.Processors.Last().EmitAsync(Processed);
        await PassUntilAsync(() =>
        {
            while (_antenna.Reader.TryRead(out var chunk))
            {
                if (chunk.Span[0] == Processed)
                {
                    return true;
                }
            }

            return false;
        });

        // Une fois actif, le son brut ne doit plus passer.
        await Task.Delay(50);
        _antenna.Drain();
        Publish();
        await Task.Delay(50);
        Assert.False(_antenna.Reader.TryPeek(out _));
    }
}
