using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service;
using Xunit;

namespace RadioEncoder.Tests;

public sealed class LegalRecordingTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("legal-tests-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly AntennaHub _antenna = new();
    private readonly LegalStatus _status = new();
    private readonly Clock _clock = new();

    private string Folder => Path.Combine(_root, "legal");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task NewHour_OpensANewFile()
    {
        using var recorder = Create(Folder);
        await recorder.StartAsync(default);
        await EmitUntilAsync(() => Files().Length == 1);
        _clock.Now = _clock.Now.AddHours(1);
        await EmitUntilAsync(() => Files().Length == 2);
        await recorder.StopAsync(default);

        Assert.Equal(
            ["legal_2026-12-22_14-00-00.mp3", "legal_2026-12-22_15-00-00.mp3"],
            Files().Select(Path.GetFileName));
        Assert.All(Files(), f => Assert.NotEqual(0, new FileInfo(f).Length));
    }

    [Fact]
    public async Task UnusableFolder_ReportsTheFault_ThenRecovers()
    {
        await File.WriteAllTextAsync(Folder, "occupé");
        using var recorder = Create(Folder);
        await recorder.StartAsync(default);
        await EmitUntilAsync(() => _status.Error is not null);

        File.Delete(Folder);
        await EmitUntilAsync(() => _status.Error is null && _status.Recording);
        await recorder.StopAsync(default);
        Assert.Single(Files());
    }

    [Fact]
    public void Purge_DeletesOnlyExpiredRecordings()
    {
        Directory.CreateDirectory(Folder);
        var now = new DateTime(2026, 12, 22, 14, 0, 0);
        string[] kept = ["legal_2026-09-23_14-00-00.mp3", "legal_notes.mp3", "emission.mp3"];
        string[] expired = ["legal_2026-09-23_12-00-00.mp3", "legal_2026-01-01_00-00-00_1.mp3"];
        foreach (var name in kept.Concat(expired))
        {
            File.WriteAllText(Path.Combine(Folder, name), "x");
        }

        Assert.Equal(2, LegalFiles.Purge(Folder, now, 90));
        Assert.Equal(kept.Order(), Files().Select(f => Path.GetFileName(f)).Order());
    }

    private LegalRecorder Create(string directory) => new(
        Options.Create(new LegalOptions { Enabled = true, Directory = directory }),
        _ffmpeg,
        _antenna,
        _status,
        new StreamTimings { CaptureRetry = _ => TimeSpan.FromMilliseconds(10), StableAfter = TimeSpan.Zero },
        new EventJournal(new JournalStore(Path.Combine(_root, "journal"), 1), NullLogger<EventJournal>.Instance),
        NullLogger<LegalRecorder>.Instance,
        _clock);

    private string[] Files() =>
        Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder).Order(StringComparer.Ordinal)] : [];

    /// <summary>L'abonnement au son se fait en tâche de fond : publier jusqu'à l'effet attendu.</summary>
    private Task EmitUntilAsync(Func<bool> done) => Wait.UntilAsync(() =>
    {
        _antenna.Publish(new byte[AudioFormat.ChunkBytes]);
        return done();
    });

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 14, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
