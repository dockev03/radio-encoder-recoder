using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Capture le son en continu, indépendamment du réseau, et relance FFmpeg s'il s'arrête.</summary>
public sealed class CaptureWorker(
    IOptions<CaptureOptions> options,
    IFfmpeg ffmpeg,
    AudioHub hub,
    EncoderStatus status,
    StreamTimings timings,
    EventJournal journal,
    ILogger<CaptureWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Source))
        {
            logger.LogWarning("Capture désactivée : Capture:Source n'est pas renseigné.");
            return;
        }

        status.Capture = new(CaptureState.Starting);
        var failures = 0;
        try
        {
            while (true)
            {
                try
                {
                    await CaptureAsync(() => failures = 0, stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    failures++;
                    status.Capture = new(CaptureState.Lost, e.Message);
                    if (failures == 1)
                    {
                        journal.Add(JournalCategory.Audio, $"Capture perdue : {e.Message}");
                    }

                    // Une carte débranchée longtemps ne doit pas remplir le journal.
                    logger.Log(failures == 1 ? LogLevel.Warning : LogLevel.Debug, "Capture perdue : {Error}", e.Message);
                }

                await Task.Delay(timings.CaptureRetry(failures), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            status.Capture = new(CaptureState.Stopped);
        }
    }

    private async Task CaptureAsync(Action onAudio, CancellationToken cancellationToken)
    {
        using var process = ffmpeg.Start(FfmpegArguments.Capture(options.Value));
        var running = false;
        while (true)
        {
            var chunk = new byte[AudioFormat.ChunkBytes];
            int read;
            try
            {
                // WaitAsync : la lecture d'un tube n'est pas toujours annulable.
                read = await process.Output.ReadAtLeastAsync(chunk, chunk.Length, false, cancellationToken)
                    .AsTask().WaitAsync(timings.CaptureStall, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException("La source audio n'envoie plus de données.");
            }

            if (read < chunk.Length)
            {
                throw new IOException(process.LastError ?? "FFmpeg s'est arrêté (capture).");
            }

            if (!running)
            {
                running = true;
                onAudio();
                status.Capture = new(CaptureState.Running);
                journal.Add(JournalCategory.Audio, "Capture démarrée");
                logger.LogInformation("Capture démarrée sur {Source}", options.Value.Source);
            }

            hub.Publish(chunk);
        }
    }
}
