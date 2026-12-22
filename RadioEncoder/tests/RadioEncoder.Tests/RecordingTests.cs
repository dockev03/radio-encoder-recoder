using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

/// <summary>Service complet, avec un FFmpeg simulé : le fichier final contient le PCM reçu.</summary>
public sealed class RecordingTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("recording-tests-").FullName;
    private FakeFfmpeg _ffmpeg = new();
    private IHost? _host;

    private string Recordings => Path.Combine(_root, "recordings");

    private string State => Path.Combine(_root, "state");

    private Recorder Recorder => _host!.Services.GetRequiredService<Recorder>();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await ShutdownAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Pause_ExcludesSound_AndStopLeavesOnlyTheFinalFile()
    {
        await LaunchAsync();
        var announced = await Recorder.StartRecordingAsync(new() { FileName = "emission" });
        Assert.Equal(RecordingState.Recording, Recorder.Status.State);
        await EmitAsync(1, chunks: 50);
        await Recorder.PauseAsync();
        Assert.Equal(RecordingState.Paused, Recorder.Status.State);
        Assert.Equal(TimeSpan.FromSeconds(1), Recorder.Status.Duration);

        await EmitAsync(2, chunks: 5);
        await Recorder.ResumeAsync();
        await EmitAsync(3, chunks: 1);
        var file = await Recorder.StopRecordingAsync();

        Assert.Equal(Path.Combine(Recordings, "emission.wav"), file);
        Assert.Equal(announced, file);
        await AssertContentAsync(file, Sound(1, 50), Sound(3, 1));
        Assert.Equal(new RecordingStatus(RecordingState.Stopped), Recorder.Status);
        AssertNothingLeftBut(file);
    }

    [Fact]
    public async Task ServiceRestart_ResumesSameFile()
    {
        await LaunchAsync();
        await Recorder.StartRecordingAsync(new() { FileName = "emission" });
        await EmitAsync(1, chunks: 2);
        await RelaunchAsync();

        Assert.Equal(RecordingState.Recording, Recorder.Status.State);
        Assert.Equal(1, Recorder.Status.Dropouts);
        await EmitAsync(2, chunks: 2);
        var file = await Recorder.StopRecordingAsync();
        await AssertContentAsync(file, Sound(1, 2), Sound(2, 2));
        AssertNothingLeftBut(file);
    }

    [Fact]
    public async Task Crash_InTheMiddleOfASample_KeepsChannelsAligned()
    {
        WriteCrashed(RecordingState.Recording, TimeSpan.FromMinutes(5), [.. Sound(1, 1), 9, 9, 9]);
        await LaunchAsync();
        await EmitAsync(2, chunks: 1);
        var file = await Recorder.StopRecordingAsync();
        await AssertContentAsync(file, Sound(1, 1), Sound(2, 1));
    }

    [Fact]
    public async Task PausedRecording_StaysPausedAfterRestart()
    {
        await LaunchAsync();
        await Recorder.StartRecordingAsync(new() { FileName = "emission" });
        await EmitAsync(1, chunks: 1);
        await Recorder.PauseAsync();
        await RelaunchAsync();

        Assert.Equal(RecordingState.Paused, Recorder.Status.State);
        await EmitAsync(2, chunks: 3);
        var file = await Recorder.StopRecordingAsync();
        Assert.Equal(Sound(1, 1), await File.ReadAllBytesAsync(file));
    }

    [Theory]
    [InlineData(RecordingState.Recording)]
    [InlineData(RecordingState.Paused)]
    public async Task LongInterruption_FinalizesInsteadOfResuming(RecordingState state)
    {
        var file = WriteCrashed(state, TimeSpan.FromMinutes(11), Sound(1, 1));
        await LaunchAsync();
        await Wait.UntilAsync(() => ManifestCount() == 0);
        Assert.Equal(RecordingState.Stopped, Recorder.Status.State);
        Assert.Equal(Sound(1, 1), await File.ReadAllBytesAsync(file));
        AssertNothingLeftBut(file);
    }

    [Fact]
    public async Task CrashWhileFinalizing_IsFinishedAtRestart()
    {
        var file = WriteCrashed(RecordingState.Finalizing, TimeSpan.Zero, Sound(1, 1));
        await LaunchAsync();
        await Wait.UntilAsync(() => ManifestCount() == 0);
        Assert.Equal(Sound(1, 1), await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task CrashAfterTheFinalMove_DoesNotDuplicateTheFile()
    {
        var file = WriteCrashed(RecordingState.Finalizing, TimeSpan.Zero, Sound(1, 1), encoded: true);
        await File.WriteAllTextAsync(file, "final");
        await LaunchAsync();
        await Wait.UntilAsync(() => ManifestCount() == 0);
        AssertNothingLeftBut(file);
        Assert.Equal("final", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task MissingDisk_KeepsTheRecordingForLater()
    {
        WriteCrashed(RecordingState.Recording, TimeSpan.Zero, Sound(1, 1));
        Directory.Move(Recordings, Recordings + "-absent");
        await LaunchAsync();
        await ShutdownAsync();
        Assert.Equal(1, ManifestCount());

        Directory.Move(Recordings + "-absent", Recordings);
        await LaunchAsync();
        Assert.Equal(RecordingState.Recording, Recorder.Status.State);
    }

    [Fact]
    public async Task UnreadableManifest_BlocksNeitherServiceNorRecording()
    {
        Directory.CreateDirectory(State);
        await File.WriteAllTextAsync(Path.Combine(State, "bad.json"), "{");
        await LaunchAsync();
        await Recorder.StartRecordingAsync(new());
        Assert.Equal(RecordingState.Recording, Recorder.Status.State);
    }

    [Fact]
    public async Task SecondService_DoesNotTouchTheFirstOnesRecording()
    {
        await LaunchAsync();
        await Recorder.StartRecordingAsync(new());
        using var second = Build(new FakeFfmpeg());
        await second.StartAsync();
        Assert.Equal(RecordingState.Stopped, second.Services.GetRequiredService<Recorder>().Status.State);
        await second.StopAsync();
        Assert.Equal(RecordingState.Recording, Recorder.Status.State);
    }

    [Fact]
    public async Task EncodingFailure_KeepsSound_AndCanBeRetried()
    {
        await LaunchAsync();
        await Recorder.StartRecordingAsync(new() { FileName = "emission" });
        await EmitAsync(1, chunks: 1);
        _ffmpeg.RecordError = "No space left on device";
        await AssertFailsAsync(RecordingError.Failed, Recorder.StopRecordingAsync);
        Assert.Equal(RecordingState.Error, Recorder.Status.State);
        Assert.Contains("No space left", Recorder.Status.Error);
        Assert.Empty(Directory.GetFiles(Recordings, "*.wav", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.None,
        }));

        _ffmpeg.RecordError = null;
        var file = await Recorder.StopRecordingAsync();
        Assert.Equal(Sound(1, 1), await File.ReadAllBytesAsync(file));
        AssertNothingLeftBut(file);
    }

    [Fact]
    public async Task FailedRecording_DoesNotPreventANewOne()
    {
        await LaunchAsync();
        await Recorder.StartRecordingAsync(new() { FileName = "un" });
        await EmitAsync(1, chunks: 1);
        _ffmpeg.RecordError = "panne";
        await AssertFailsAsync(RecordingError.Failed, Recorder.StopRecordingAsync);
        _ffmpeg.RecordError = null;

        await Recorder.StartRecordingAsync(new() { FileName = "deux" });
        await EmitAsync(2, chunks: 1);
        await Recorder.StopRecordingAsync();

        await RelaunchAsync();
        await Wait.UntilAsync(() => ManifestCount() == 0);
        Assert.Equal(Sound(1, 1), await File.ReadAllBytesAsync(Path.Combine(Recordings, "un.wav")));
        Assert.Equal(Sound(2, 1), await File.ReadAllBytesAsync(Path.Combine(Recordings, "deux.wav")));
    }

    [Fact]
    public async Task LostSource_IsCounted_ThenRecordingContinues()
    {
        await LaunchAsync();
        await Recorder.StartRecordingAsync(new());
        await EmitAsync(1, chunks: 1);
        await Wait.UntilAsync(() => Recorder.Status.SourceLost);
        await EmitAsync(2, chunks: 1);
        await Wait.UntilAsync(() => !Recorder.Status.SourceLost);
        Assert.Equal(1, Recorder.Status.Dropouts);
        var file = await Recorder.StopRecordingAsync();
        await AssertContentAsync(file, Sound(1, 1), Sound(2, 1));
    }

    [Fact]
    public async Task ExistingFile_FollowsCollisionMode()
    {
        Directory.CreateDirectory(Recordings);
        var existing = Path.Combine(Recordings, "emission.wav");
        await File.WriteAllTextAsync(existing, "ancien");
        await LaunchAsync();

        await AssertFailsAsync(
            RecordingError.FileExists, () => Recorder.StartRecordingAsync(new() { FileName = "emission" }));
        var copy = await RecordAsync(CollisionMode.Copy);
        Assert.Equal(Path.Combine(Recordings, "emission_1.wav"), copy);
        Assert.Equal("ancien", await File.ReadAllTextAsync(existing));

        Assert.Equal(existing, await RecordAsync(CollisionMode.Overwrite));
        Assert.Equal(Sound(1, 1), await File.ReadAllBytesAsync(existing));
    }

    [Fact]
    public async Task FileCreatedMeanwhile_IsNotOverwritten()
    {
        await LaunchAsync();
        var requested = await Recorder.StartRecordingAsync(new() { FileName = "emission" });
        await EmitAsync(1, chunks: 1);
        await File.WriteAllTextAsync(requested, "autre");
        Assert.Equal(Path.Combine(Recordings, "emission_1.wav"), await Recorder.StopRecordingAsync());
        Assert.Equal("autre", await File.ReadAllTextAsync(requested));
    }

    [Fact]
    public async Task Commands_AreRefused_InTheWrongState()
    {
        await LaunchAsync();
        await AssertFailsAsync(RecordingError.NoRecording, Recorder.PauseAsync);
        await AssertFailsAsync(RecordingError.NoRecording, Recorder.StopRecordingAsync);
        await AssertFailsAsync(
            RecordingError.InvalidRequest, () => Recorder.StartRecordingAsync(new() { Directory = "relatif" }));
        await AssertFailsAsync(
            RecordingError.Failed, () => Recorder.StartRecordingAsync(new() { FileName = new string('a', 300) }));
        Assert.Equal(0, ManifestCount());

        await Recorder.StartRecordingAsync(new());
        await AssertFailsAsync(RecordingError.AlreadyRecording, () => Recorder.StartRecordingAsync(new()));
        await AssertFailsAsync(RecordingError.NotPaused, Recorder.ResumeAsync);
        await AssertFailsAsync(RecordingError.Empty, Recorder.StopRecordingAsync);
        Assert.Equal(RecordingState.Stopped, Recorder.Status.State);
        AssertNothingLeftBut();
    }

    [Fact]
    public async Task Start_IsRefused_WithoutSource()
    {
        _host = Build(_ffmpeg);
        await _host.StartAsync();
        await AssertFailsAsync(RecordingError.SourceUnavailable, () => Recorder.StartRecordingAsync(new()));
    }

    [Theory]
    [InlineData("emission", RecordingFormat.Flac, "/r/emission.flac")]
    [InlineData("emission.MP3", RecordingFormat.Wav, "/r/emission.wav")]
    [InlineData("../../etc/passwd", RecordingFormat.Mp3, "/r/passwd.mp3")]
    [InlineData(" ", RecordingFormat.Wav, "/r/enregistrement_03022026-040506.wav")]
    public void FileName_IsNormalized(string name, RecordingFormat format, string expected) =>
        Assert.Equal(expected, RecordingPath.Build("/r", name, format, new DateTime(2026, 2, 3, 4, 5, 6)));

    [Fact]
    public void SlowSubscriber_ReportsLostSound()
    {
        var hub = new AudioHub();
        using var slow = hub.Subscribe(1);
        hub.Publish(new byte[4]);
        hub.Publish(new byte[4]);
        Assert.Equal(4, slow.DroppedBytes);
    }

    private static byte[] Sound(byte value, int chunks)
    {
        var sound = new byte[chunks * AudioFormat.ChunkBytes];
        Array.Fill(sound, value);
        return sound;
    }

    private static async Task AssertContentAsync(string file, params byte[][] sounds) =>
        Assert.Equal(sounds.SelectMany(s => s).ToArray(), await File.ReadAllBytesAsync(file));

    private static async Task AssertFailsAsync(RecordingError code, Func<Task> command) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<RecordingException>(command)).Code);

    private IHost Build(FakeFfmpeg ffmpeg)
    {
        var builder = EncoderHost.CreateBuilder(
        [
            "--Capture:Source=test",
            $"--Recording:Directory={Recordings}",
            $"--Recording:StateDirectory={State}",
        ]);
        builder.Services.AddSingleton<IFfmpeg>(ffmpeg);
        // Le son n'arrive que sur ordre du test : ne pas relancer la capture entre-temps.
        builder.Services.AddSingleton(new StreamTimings { CaptureStall = TimeSpan.FromMinutes(1) });
        return builder.Build();
    }

    private async Task LaunchAsync()
    {
        _ffmpeg = new FakeFfmpeg();
        _host = Build(_ffmpeg);
        await _host.StartAsync();

        // Capture déclarée active sans émettre de son, qui fausserait le contenu attendu.
        await Wait.UntilAsync(() => !_ffmpeg.Captures.IsEmpty);
        _host.Services.GetRequiredService<EncoderStatus>().Capture = new(CaptureState.Running);
    }

    private async Task ShutdownAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync().WaitAsync(Wait.Limit);
            _host.Dispose();
            _host = null;
        }
    }

    private async Task RelaunchAsync()
    {
        await ShutdownAsync();
        await LaunchAsync();
    }

    /// <summary>Publie du son et attend que la capture l'ait distribué.</summary>
    private async Task EmitAsync(byte value, int chunks)
    {
        using var probe = _host!.Services.GetRequiredService<AudioHub>().Subscribe(chunks);
        for (var i = 0; i < chunks; i++)
        {
            await _ffmpeg.Captures.Last().EmitAsync(value);
        }

        for (var i = 0; i < chunks; i++)
        {
            await probe.Reader.ReadAsync().AsTask().WaitAsync(Wait.Limit);
        }
    }

    private async Task<string> RecordAsync(CollisionMode collision)
    {
        await Recorder.StartRecordingAsync(new() { FileName = "emission", Collision = collision });
        await EmitAsync(1, chunks: 1);
        return await Recorder.StopRecordingAsync();
    }

    /// <summary>Reproduit ce qu'un arrêt brutal laisse sur le disque.</summary>
    private string WriteCrashed(RecordingState state, TimeSpan age, byte[] sound, bool encoded = false)
    {
        var file = Path.Combine(Recordings, "emission.wav");
        var work = Path.Combine(Recordings, ".encoder-recording-x");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(State);
        File.WriteAllBytes(Path.Combine(work, "segment_000001.pcm"), sound);
        var manifest = Path.Combine(State, "x.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            Id = "x",
            File = file,
            Format = "Wav",
            WorkDirectory = work,
            State = state.ToString(),
            Encoded = encoded,
        }));
        File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow - age);
        return file;
    }

    private int ManifestCount() => Directory.Exists(State) ? Directory.GetFiles(State, "*.json").Length : 0;

    private void AssertNothingLeftBut(params string[] files)
    {
        Assert.Equal(0, ManifestCount());
        Assert.Equal(files, Directory.GetFileSystemEntries(Recordings));
    }
}
