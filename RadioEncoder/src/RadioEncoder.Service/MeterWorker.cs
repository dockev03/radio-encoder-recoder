using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Mesure le son capturé et journalise les alertes, sans jamais gêner la diffusion ni l'enregistrement.</summary>
public sealed class MeterWorker(AudioHub hub, AudioMeter meter, StreamTimings timings, ILogger<MeterWorker> logger)
    : BackgroundService
{
    private const int BufferedChunks = 2 * AudioFormat.ChunksPerSecond;

    private static readonly (AudioAlerts Alert, string Label)[] Labels =
    [
        (AudioAlerts.Silence, "blanc"),
        (AudioAlerts.LeftLost, "canal gauche perdu"),
        (AudioAlerts.RightLost, "canal droit perdu"),
        (AudioAlerts.LeftClipping, "saturation à gauche"),
        (AudioAlerts.RightClipping, "saturation à droite"),
        (AudioAlerts.PhaseInverted, "opposition de phase"),
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await MeasureAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Une exception non traitée arrêterait tout le service, donc la diffusion.
            logger.LogError(e, "Mesures audio arrêtées jusqu'au prochain lancement.");
        }
        finally
        {
            meter.Interrupt();
        }
    }

    private async Task MeasureAsync(CancellationToken cancellationToken)
    {
        using var audio = hub.Subscribe(BufferedChunks);
        while (true)
        {
            // Sans limite de temps : l'absence de source est déjà signalée par la capture.
            await audio.Reader.WaitToReadAsync(cancellationToken);
            var alerts = AudioAlerts.None;
            try
            {
                while (true)
                {
                    await audio.Reader.WaitToReadAsync(cancellationToken).AsTask()
                        .WaitAsync(timings.MeterLoss, cancellationToken);
                    while (audio.Reader.TryRead(out var chunk))
                    {
                        var current = meter.Process(chunk.Span).Alerts;
                        Log(alerts, current);
                        alerts = current;
                    }
                }
            }
            catch (TimeoutException)
            {
                meter.Interrupt();
                logger.LogWarning("Mesures audio interrompues : plus de son reçu, alertes en cours effacées.");
            }
        }
    }

    private void Log(AudioAlerts previous, AudioAlerts current)
    {
        if (previous == current)
        {
            return;
        }

        foreach (var (alert, label) in Labels)
        {
            if (current.HasFlag(alert) && !previous.HasFlag(alert))
            {
                logger.LogWarning("Alerte audio : {Alert}", label);
            }
            else if (previous.HasFlag(alert) && !current.HasFlag(alert))
            {
                logger.LogInformation("Fin d'alerte audio : {Alert}", label);
            }
        }
    }
}
