using System.Diagnostics;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Alerts;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Pendant le direct, écoute le flux diffusé et signale s'il est muet ou injoignable.</summary>
public sealed class ReturnWorker(
    IOptions<AlertOptions> options,
    IOptions<MeterOptions> meterOptions,
    IFfmpeg ffmpeg,
    EncoderStatus status,
    ReturnStatus returned,
    StreamTimings timings,
    EventJournal journal,
    ILogger<ReturnWorker> logger) : BackgroundService
{
    private ReturnFault _reported;

    private bool Live => status.Stream.State == StreamState.Live;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.ReturnUrl.Length == 0)
        {
            return;
        }

        try
        {
            while (true)
            {
                if (Live)
                {
                    await ListenAsync(stoppingToken);
                }

                returned.Fault = null;
                await Task.Delay(timings.AlertPoll, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Une exception non traitée arrêterait tout le service, donc la diffusion.
            logger.LogError(e, "Écoute du retour antenne arrêtée jusqu'au prochain lancement.");
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        var delay = options.Value.ReturnDelaySeconds;
        var meter = new AudioMeter(new() { SilenceDb = meterOptions.Value.SilenceDb, SilenceSeconds = delay });
        var received = Stopwatch.StartNew();
        while (Live)
        {
            try
            {
                using var process = ffmpeg.Start(FfmpegArguments.Listen(options.Value.ReturnUrl));
                var chunk = new byte[AudioFormat.ChunkBytes];
                while (Live)
                {
                    var read = await process.Output
                        .ReadAtLeastAsync(chunk, chunk.Length, false, cancellationToken)
                        .AsTask().WaitAsync(timings.CaptureStall, cancellationToken);
                    if (read < chunk.Length)
                    {
                        break;
                    }

                    received.Restart();
                    Measure(meter.Process(chunk));
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                // L'erreur de FFmpeg contient l'adresse : seul son type est journalisé.
                logger.LogDebug("Retour antenne interrompu : {Error}", e.GetType().Name);
            }

            if (!Live)
            {
                return;
            }

            meter.Interrupt();
            if (received.Elapsed >= TimeSpan.FromSeconds(delay))
            {
                Report(ReturnFault.Unreachable);
            }

            await Task.Delay(timings.ReturnRetry, cancellationToken);
        }
    }

    /// <summary>Entre le premier son muet et la fin du délai, le verdict précédent est conservé.</summary>
    private void Measure(MeterStatus levels)
    {
        if (levels.Alerts.HasFlag(AudioAlerts.Silence))
        {
            Report(ReturnFault.Silent);
        }
        else if (Math.Max(levels.LeftDb, levels.RightDb) >= meterOptions.Value.SilenceDb)
        {
            Report(ReturnFault.None);
        }
    }

    private void Report(ReturnFault fault)
    {
        returned.Fault = fault;
        if (fault == _reported)
        {
            return;
        }

        _reported = fault;
        var message = fault switch
        {
            ReturnFault.Silent => "Alerte : retour antenne muet",
            ReturnFault.Unreachable => "Alerte : retour antenne injoignable",
            _ => "Fin d'alerte : retour antenne",
        };
        logger.LogWarning("{Message}", message);
        journal.Add(JournalCategory.Audio, message);
    }
}
