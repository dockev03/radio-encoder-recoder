using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Backup;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Service complet : le silence vaut 0, le son d'entrée alterne 0 et 20, le fichier de secours vaut 7.</summary>
public sealed class BackupFileTests : IAsyncLifetime
{
    private const byte Backup = 7;

    /// <summary>Une seconde de blanc, réglage minimal.</summary>
    private const int SilentChunks = AudioFormat.ChunksPerSecond;

    private readonly string _base = Directory.CreateTempSubdirectory("backup-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();
    private IHost? _host;
    private AudioHub.Subscription? _antenna;

    private string BackupPath => Path.Combine(_base, "secours.mp3");

    private BackupFileStatus Status => _host!.Services.GetRequiredService<BackupFileStatus>();

    private StreamSwitch Stream => _host!.Services.GetRequiredService<StreamSwitch>();

    public Task InitializeAsync() => File.WriteAllTextAsync(BackupPath, "");

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        Directory.Delete(_base, recursive: true);
    }

    [Fact]
    public async Task Silence_PlaysTheFile_UntilSoundReturns()
    {
        await StartAsync();
        Stream.Start(StartOrigin.Manual);
        for (var i = 1; i < SilentChunks; i++)
        {
            Assert.Equal(0, await PassAsync(sound: false));
        }

        Assert.Single(_ffmpeg.Backups);
        await PlayAsync();

        // Un seul bloc de son suffit, et le fichier s'arrête.
        Assert.NotEqual(Backup, await PassAsync(sound: true));
        Assert.False(Status.Active);
        await Wait.UntilAsync(() => _ffmpeg.Backups.Last().Disposed);

        // Le décompte repart de zéro.
        Assert.Equal(0, await PassAsync(sound: false));
        Assert.Equal(2, _ffmpeg.Backups.Count);
    }

    [Fact]
    public async Task File_IsNotPlayed_WhenTheStreamIsStopped()
    {
        await StartAsync();
        for (var i = 0; i < 2 * SilentChunks; i++)
        {
            Assert.Equal(0, await PassAsync(sound: false));
        }

        Assert.Single(_ffmpeg.Backups);

        Stream.Start(StartOrigin.Manual);
        await PlayAsync();
        Stream.Stop();
        Assert.Equal(0, await PassAsync(sound: false));
        Assert.False(Status.Active);
    }

    [Fact]
    public async Task BrokenPlayback_LetsTheInputThrough_ThenRetries()
    {
        var retry = TimeSpan.FromHours(1);
        await StartAsync(new() { ProcessingRetry = _ => retry });
        Stream.Start(StartOrigin.Manual);
        await PlayAsync();

        var player = _ffmpeg.Backups.Last();
        player.LastError = "fichier abîmé";
        player.Kill();
        await PassUntilAsync(() => Status.Error is not null);
        Assert.Equal("fichier abîmé", Status.Error);
        Assert.False(Status.Active);
        Assert.Equal(0, await PassAsync(sound: false));
        Assert.Equal(2, _ffmpeg.Backups.Count);

        retry = TimeSpan.Zero;
        await PlayAsync();
        Assert.Null(Status.Error);
    }

    [Fact]
    public async Task MissingFile_IsReportedAtStartup_ThenClearedOnceFixed()
    {
        File.Delete(BackupPath);
        await StartAsync(new() { BackupCheck = TimeSpan.FromMilliseconds(10) }, check: false);
        await Wait.UntilAsync(() => Status.Error is not null);
        Assert.Contains("introuvable", Status.Error);
        Assert.Empty(_ffmpeg.Backups);

        await File.WriteAllTextAsync(BackupPath, "");
        await Wait.UntilAsync(() => !_ffmpeg.Backups.IsEmpty);
        await _ffmpeg.Backups.Single().EmitAsync(Backup);
        await Wait.UntilAsync(() => Status.Error is null);
    }

    [Theory]
    [InlineData("relatif.mp3", "5")]
    [InlineData("/secours.mp3", "0")]
    public async Task InvalidSettings_PreventStartup(string path, string seconds)
    {
        using var host = Build(new(), path, seconds);
        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    private IHost Build(StreamTimings timings, string path, string seconds)
    {
        var builder = EncoderHost.CreateBuilder([]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BackupFile:Path"] = path,
            ["BackupFile:SilenceSeconds"] = seconds,
            ["Recording:StateDirectory"] = Path.Combine(_base, "state"),
        });
        builder.Services.AddSingleton<IFfmpeg>(_ffmpeg);
        builder.Services.AddSingleton(timings);
        return builder.Build();
    }

    /// <param name="check">Fait réussir l'essai du fichier au lancement : c'est le premier FFmpeg de secours.</param>
    private async Task StartAsync(StreamTimings? timings = null, bool check = true)
    {
        _host = Build(timings ?? new(), BackupPath, "1");
        _antenna = _host.Services.GetRequiredService<AntennaHub>().Subscribe(1000);
        await _host.StartAsync();
        if (check)
        {
            await Wait.UntilAsync(() => !_ffmpeg.Backups.IsEmpty);
            await _ffmpeg.Backups.Single().EmitAsync(Backup);
            await Wait.UntilAsync(() => _ffmpeg.Backups.Single().Disposed);
        }

        // Le relais s'abonne en tâche de fond : le premier son n'arrive qu'ensuite.
        await Wait.UntilAsync(() =>
        {
            Publish(sound: true);
            return _antenna.Reader.TryPeek(out _);
        });
        await Task.Delay(50);
        _antenna.Drain();
    }

    private void Publish(bool sound)
    {
        var chunk = new byte[AudioFormat.ChunkBytes];
        if (sound)
        {
            // Une valeur constante serait vue comme un silence : la composante continue est retirée.
            for (var i = 1; i < chunk.Length; i += 2 * AudioFormat.FrameBytes)
            {
                chunk[i] = chunk[i + 2] = 20;
            }
        }

        _host!.Services.GetRequiredService<AudioHub>().Publish(chunk);
    }

    /// <summary>Capture un bloc et retourne le début de celui qui part à l'antenne.</summary>
    private async Task<byte> PassAsync(bool sound)
    {
        _antenna!.Drain();
        Publish(sound);
        using var timeout = new CancellationTokenSource(Wait.Limit);
        return (await _antenna.Reader.ReadAsync(timeout.Token)).Span[0];
    }

    private Task PassUntilAsync(Func<bool> condition) => Wait.UntilAsync(() =>
    {
        Publish(sound: false);
        return condition();
    });

    /// <summary>Maintient le blanc jusqu'à ce que le fichier soit à l'antenne.</summary>
    private async Task PlayAsync()
    {
        await PassUntilAsync(() => _ffmpeg.Backups.Count > 1 && !_ffmpeg.Backups.Last().Disposed);
        await _ffmpeg.Backups.Last().EmitAsync(Backup);
        await PassUntilAsync(() => Status.Active);
        await Wait.UntilAsync(() =>
        {
            while (_antenna!.Reader.TryRead(out var chunk))
            {
                if (chunk.Span[0] == Backup)
                {
                    return true;
                }
            }

            return false;
        });
        await Task.Delay(50);
    }
}
