using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Mesure le son capturé et celui de l'antenne, et journalise les alertes, sans jamais gêner la diffusion ni l'enregistrement.</summary>
public sealed class MeterWorker(
    AudioHub hub,
    AudioMeter meter,
    AntennaHub antenna,
    AntennaMeter antennaMeter,
    StreamTimings timings,
    EventJournal journal,
    ILogger<MeterWorker> logger) : BackgroundService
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

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var alerts = AudioAlerts.None;
        return Task.WhenAll(
            RunAsync(
                hub,
                chunk =>
                {
                    var current = meter.Process(chunk.Span).Alerts;
                    Log(alerts, current);
                    alerts = current;
                },
                () =>
                {
                    meter.Interrupt();
                    alerts = AudioAlerts.None;
                    logger.LogWarning("Mesures audio interrompues : plus de son reçu, alertes en cours effacées.");
                },
                meter.Interrupt,
                stoppingToken),
            RunAsync(
                antenna,
                chunk => antennaMeter.Process(chunk.Span),
                antennaMeter.Interrupt,
                antennaMeter.Interrupt,
                stoppingToken));
    }

    private async Task RunAsync(
        AudioHub source, Action<ReadOnlyMemory<byte>> measure, Action onLoss, Action onStop,
        CancellationToken stoppingToken)
    {
        try
        {
            await MeasureAsync(source, measure, onLoss, stoppingToken);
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
            onStop();
        }
    }

    private async Task MeasureAsync(
        AudioHub source, Action<ReadOnlyMemory<byte>> measure, Action onLoss, CancellationToken cancellationToken)
    {
        using var audio = source.Subscribe(BufferedChunks);
        while (true)
        {
            // Sans limite de temps : l'absence de source est déjà signalée par la capture.
            await audio.Reader.WaitToReadAsync(cancellationToken);
            try
            {
                while (true)
                {
                    await audio.Reader.WaitToReadAsync(cancellationToken).AsTask()
                        .WaitAsync(timings.MeterLoss, cancellationToken);
                    while (audio.Reader.TryRead(out var chunk))
                    {
                        measure(chunk);
                    }
                }
            }
            catch (TimeoutException)
            {
                onLoss();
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
                journal.Add(JournalCategory.Audio, $"Alerte : {label}");
            }
            else if (previous.HasFlag(alert) && !current.HasFlag(alert))
            {
                logger.LogInformation("Fin d'alerte audio : {Alert}", label);
                journal.Add(JournalCategory.Audio, $"Fin d'alerte : {label}");
            }
        }
    }
}
