using System.Diagnostics;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Processing;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>
/// Relie la capture à l'antenne, en passant par le traitement s'il est activé.
/// Toute panne du traitement remet le son brut à l'antenne.
/// </summary>
public sealed class ProcessingWorker(
    IOptions<ProcessingOptions> options,
    ProcessingSwitch processing,
    IFfmpeg ffmpeg,
    AudioHub hub,
    AntennaHub antenna,
    EncoderStatus status,
    StreamTimings timings,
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
        }
    }

    private void Route(ReadOnlyMemory<byte> chunk)
    {
        if (!processing.Enabled)
        {
            Disable();
            antenna.Publish(chunk);
            return;
        }

        if (_chain is null && (_failures == 0 || Stopwatch.GetElapsedTime(_failedAt) >= _retryDelay))
        {
            Start();
        }

        if (_chain is null || !Process(_chain, chunk))
        {
            antenna.Publish(chunk);
        }
    }

    /// <summary>false : rien de traité à diffuser, le son brut doit passer.</summary>
    private bool Process(ProcessingChain chain, ReadOnlyMemory<byte> chunk)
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
            antenna.Publish(processed);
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
