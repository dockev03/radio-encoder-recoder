using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>
/// Enregistre l'antenne en continu, un encodeur FFmpeg par heure, et purge les fichiers échus.
/// Aucune de ses pannes ne doit atteindre la diffusion.
/// </summary>
public sealed class LegalRecorder(
    IOptions<LegalOptions> options,
    IFfmpeg ffmpeg,
    AntennaHub antenna,
    LegalStatus status,
    StreamTimings timings,
    EventJournal journal,
    ILogger<LegalRecorder> logger,
    TimeProvider? clock = null) : BackgroundService
{
    private const int BufferedChunks = 30 * AudioFormat.ChunksPerSecond;

    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Stopwatch _opened = new();
    private IFfmpegProcess? _encoder;
    private string _hour = "";
    private int _failures;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var audio = antenna.Subscribe(BufferedChunks);
        Task<bool>? waiting = null;
        try
        {
            while (true)
            {
                try
                {
                    // Aussi sans son : l'heure écoulée est refermée et la purge a lieu.
                    await RotateAsync();
                    waiting ??= audio.Reader.WaitToReadAsync(stoppingToken).AsTask();
                    try
                    {
                        await waiting.WaitAsync(Tick, stoppingToken);
                    }
                    catch (TimeoutException)
                    {
                        continue;
                    }

                    waiting = null;
                    while (audio.Reader.TryRead(out var chunk))
                    {
                        await RotateAsync();
                        await WriteAsync(chunk, stoppingToken);
                    }
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    Fail(e.Message);
                    await Task.Delay(timings.CaptureRetry(_failures), stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            try
            {
                await CloseAsync();
            }
            catch (Exception e)
            {
                logger.LogError("Enregistrement légal : dernier fichier mal refermé : {Error}", e.Message);
            }
        }
    }

    private async Task WriteAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
    {
        var encoder = _encoder ?? Open();
        try
        {
            // Délai : un disque figé ne doit pas empêcher l'arrêt du service.
            await encoder.Input.WriteAsync(chunk, CancellationToken.None).AsTask()
                .WaitAsync(timings.SendStall, cancellationToken);
        }
        catch (IOException e)
        {
            // FFmpeg arrêté en route : sa propre erreur est plus parlante.
            throw new IOException(encoder.LastError ?? e.Message, e);
        }

        status.Recording = true;

        // Un disque plein ne se voit qu'après quelques secondes : attendre avant d'annoncer la reprise.
        if (status.Error is not null && _opened.Elapsed >= timings.StableAfter)
        {
            status.Error = null;
            _failures = 0;
            journal.Add(JournalCategory.Recording, "Enregistrement légal rétabli");
        }
    }

    private IFfmpegProcess Open()
    {
        var directory = options.Value.EffectiveDirectory;
        Directory.CreateDirectory(directory);
        var file = LegalFiles.Next(directory, _clock.GetLocalNow().DateTime);
        _encoder = ffmpeg.Start(FfmpegArguments.Legal(options.Value.BitrateKbps, file));
        _opened.Restart();
        return _encoder;
    }

    private async Task RotateAsync()
    {
        var now = _clock.GetLocalNow().DateTime;
        var hour = now.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
        if (hour == _hour)
        {
            return;
        }

        _hour = hour;
        Purge(now);
        await CloseAsync();
    }

    /// <summary>Une purge impossible ne doit pas arrêter l'enregistrement.</summary>
    private void Purge(DateTime now)
    {
        try
        {
            var deleted = LegalFiles.Purge(options.Value.EffectiveDirectory, now, options.Value.RetentionDays);
            if (deleted > 0)
            {
                journal.Add(JournalCategory.Recording, $"Enregistrement légal : {deleted} fichier(s) purgé(s)");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogError("Enregistrement légal : purge impossible : {Error}", e.Message);
            journal.Add(JournalCategory.Recording, $"Enregistrement légal : purge impossible : {e.Message}");
        }
    }

    private async Task CloseAsync()
    {
        if (_encoder is not { } encoder)
        {
            return;
        }

        _encoder = null;
        status.Recording = false;
        using (encoder)
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await encoder.Input.DisposeAsync();
            if (await encoder.WaitForExitAsync(timeout.Token) != 0)
            {
                throw new IOException(encoder.LastError ?? "FFmpeg a échoué.");
            }
        }
    }

    private void Fail(string error)
    {
        _encoder?.Dispose();
        _encoder = null;
        status.Recording = false;
        _failures++;

        // Une panne longue ne doit pas remplir le journal.
        if (status.Error is null)
        {
            journal.Add(JournalCategory.Recording, $"Enregistrement légal en panne : {error}");
            logger.LogError("Enregistrement légal en panne : {Error}", error);
        }

        status.Error = error;
    }
}
