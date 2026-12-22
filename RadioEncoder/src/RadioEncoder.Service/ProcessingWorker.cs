using System.Diagnostics;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Backup;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Processing;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>
/// Relie la capture à l'antenne, en passant par le traitement s'il est activé.
/// Toute panne du traitement remet le son brut à l'antenne.
/// Pendant un blanc en entrée, le fichier de secours prend la place des deux.
/// </summary>
public sealed class ProcessingWorker(
    IOptions<ProcessingOptions> options,
    IOptions<BackupFileOptions> backupOptions,
    IOptions<MeterOptions> meterOptions,
    ProcessingSwitch processing,
    IFfmpeg ffmpeg,
    AudioHub hub,
    AntennaHub antenna,
    EncoderStatus status,
    BackupFileStatus backup,
    StreamSwitch stream,
    StreamTimings timings,
    EventJournal journal,
    ILogger<ProcessingWorker> logger) : BackgroundService
{
    private const int BufferedChunks = 2 * AudioFormat.ChunksPerSecond;

    /// <summary>Blocs envoyés sans réponse avant de soupçonner un blocage : écarte les pauses de la source.</summary>
    private const int SuspectChunks = AudioFormat.ChunksPerSecond / 2;

    private ProcessingChain? _chain;
    private bool _active;
    private int _failures;
    private int _unanswered;
    private long _lastProgress;
    private long _activeSince;
    private long _failedAt;
    private TimeSpan _retryDelay;

    private readonly BackupFileOptions _backupFile = backupOptions.Value;
    private readonly AudioMeter? _silence = backupOptions.Value.Enabled
        ? new(new() { SilenceDb = meterOptions.Value.SilenceDb, SilenceSeconds = backupOptions.Value.SilenceSeconds })
        : null;

    private BackupPlayer? _player;
    private int _playerFailures;
    private long _playerProgress;
    private long _playerFailedAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var audio = hub.Subscribe(BufferedChunks);
        try
        {
            await foreach (var chunk in audio.Reader.ReadAllAsync(stoppingToken))
            {
                Route(chunk);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            Disable();
            StopBackup();
        }
    }

    private void Route(ReadOnlyMemory<byte> chunk)
    {
        // Le traitement continue pendant le secours, pour être prêt au retour du son.
        var replaced = TryReadBackup(chunk, out var replacement);
        RouteInput(chunk, onAir: !replaced);
        if (replaced)
        {
            antenna.Publish(replacement);
        }
    }

    /// <summary>true : le fichier de secours remplace ce bloc.</summary>
    private bool TryReadBackup(ReadOnlyMemory<byte> chunk, out ReadOnlyMemory<byte> replacement)
    {
        replacement = default;
        if (_silence is null)
        {
            return false;
        }

        // Le premier bloc au-dessus du seuil suffit à rendre l'antenne à l'entrée.
        if (!_silence.Process(chunk.Span).Alerts.HasFlag(AudioAlerts.Silence) || stream.Origin is null)
        {
            StopBackup();
            return false;
        }

        if (_player is null)
        {
            if (_playerFailures > 0
                && Stopwatch.GetElapsedTime(_playerFailedAt) < timings.ProcessingRetry(_playerFailures))
            {
                return false;
            }

            _playerProgress = Stopwatch.GetTimestamp();
            try
            {
                _player = new(ffmpeg.Start(FfmpegArguments.Loop(_backupFile.Path)));
            }
            catch (Exception e)
            {
                FailBackup(e.Message);
                return false;
            }
        }

        if (_player.TryRead(out replacement))
        {
            _playerProgress = Stopwatch.GetTimestamp();
            _playerFailures = 0;
            backup.Error = null;
            if (!backup.Active)
            {
                backup.Active = true;
                logger.LogWarning("Blanc en entrée : fichier de secours à l'antenne.");
                journal.Add(JournalCategory.Audio, "Fichier de secours à l'antenne");
            }

            return true;
        }

        if (_player.Error is { } error)
        {
            FailBackup(error);
        }
        else if (Stopwatch.GetElapsedTime(_playerProgress) >= timings.ProcessingStall)
        {
            FailBackup("La lecture du fichier de secours ne répond plus.");
        }

        return false;
    }

    private void FailBackup(string error)
    {
        var failures = _playerFailures + 1;
        StopBackup();
        _playerFailures = failures;
        _playerFailedAt = Stopwatch.GetTimestamp();
        backup.Error = error;
        logger.LogWarning("Fichier de secours en panne : {Error}", error);
        if (failures == 1)
        {
            journal.Add(JournalCategory.Audio, $"Fichier de secours en panne : {error}");
        }
    }

    private void StopBackup()
    {
        _player?.Dispose();
        _player = null;
        _playerFailures = 0;
        if (backup.Active)
        {
            backup.Active = false;
            logger.LogInformation("Fin du fichier de secours.");
            journal.Add(JournalCategory.Audio, "Fin du fichier de secours");
        }
    }

    private void RouteInput(ReadOnlyMemory<byte> chunk, bool onAir)
    {
        if (!processing.Enabled)
        {
            Disable();
            Publish(chunk, onAir);
            return;
        }

        if (_chain is null && (_failures == 0 || Stopwatch.GetElapsedTime(_failedAt) >= _retryDelay))
        {
            Start();
        }

        if (_chain is null || !Process(_chain, chunk, onAir))
        {
            Publish(chunk, onAir);
        }
    }

    private void Publish(ReadOnlyMemory<byte> chunk, bool onAir)
    {
        if (onAir)
        {
            antenna.Publish(chunk);
        }
    }

    /// <summary>false : rien de traité à diffuser, le son brut doit passer.</summary>
    private bool Process(ProcessingChain chain, ReadOnlyMemory<byte> chunk, bool onAir)
    {
        chain.Write(chunk);
        _unanswered++;
        while (chain.TryRead(out var processed))
        {
            if (!_active)
            {
                _active = true;
                _activeSince = Stopwatch.GetTimestamp();
                status.Processing = new(ProcessingState.Active);
                logger.LogInformation("Traitement du son actif.");
            }

            _unanswered = 0;
            _lastProgress = Stopwatch.GetTimestamp();
            Publish(processed, onAir);
        }

        if (chain.Error is { } error)
        {
            Fail(error);
        }
        else if (_unanswered >= SuspectChunks
            && Stopwatch.GetElapsedTime(_lastProgress) >= (_active ? timings.ProcessingStall : timings.ProcessingStart))
        {
            Fail("Le traitement FFmpeg ne répond plus.");
        }

        return _active;
    }

    private void Start()
    {
        _unanswered = 0;
        _lastProgress = Stopwatch.GetTimestamp();
        if (_failures == 0)
        {
            // Après un échec, la panne reste affichée jusqu'au retour du son traité.
            status.Processing = new(ProcessingState.Starting);
        }

        try
        {
            _chain = new(ffmpeg.Start(FfmpegArguments.Process(options.Value.Filters)), BufferedChunks);
        }
        catch (Exception e)
        {
            Fail(e.Message);
        }
    }

    private void Fail(string error)
    {
        var stable = _active && Stopwatch.GetElapsedTime(_activeSince) >= timings.StableAfter;
        _failures = stable ? 1 : _failures + 1;
        Stop();
        _failedAt = Stopwatch.GetTimestamp();
        _retryDelay = timings.ProcessingRetry(_failures);
        status.Processing = new(ProcessingState.Fallback, error);
        logger.LogWarning(
            "Traitement en panne, son brut à l'antenne : {Error} (nouvel essai dans {Delay} s)",
            error, _retryDelay.TotalSeconds);
    }

    private void Disable()
    {
        if (status.Processing.State == ProcessingState.Disabled)
        {
            return;
        }

        Stop();
        _failures = 0;
        status.Processing = new(ProcessingState.Disabled);
    }

    private void Stop()
    {
        _chain?.Dispose();
        _chain = null;
        _active = false;
    }
}
