using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Automation;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Demandes de diffusion, manuelles ou venant des webhooks.</summary>
public sealed class StreamCommands(StreamSwitch stream, IOptions<StreamOptions> options, IOptions<CaptureOptions> capture)
{
    /// <summary>Ce qui manque pour diffuser ; vide si tout est configuré.</summary>
    public string[] Missing() =>
    [
        .. options.Value.Validate(),
        .. string.IsNullOrWhiteSpace(capture.Value.Source) ? ["Capture:Source est absent."] : Array.Empty<string>(),
    ];

    /// <returns>Les réglages manquants ; vide si la diffusion est demandée.</returns>
    public string[] Start(StartOrigin origin)
    {
        var missing = Missing();
        if (missing.Length == 0)
        {
            stream.Start(origin);
        }

        return missing;
    }
}

/// <summary>
/// Applique les événements d'AntennaLive. La diffusion suit immédiatement ; l'enregistrement est piloté à part, pour
/// qu'un encodage long ne retarde ni la diffusion ni la réponse au webhook.
/// </summary>
public sealed class AutomationService(
    AutomationSettings settings,
    StreamCommands commands,
    StreamSwitch stream,
    Recorder recorder,
    TrackList tracks,
    EventJournal journal,
    ILogger<AutomationService> logger) : BackgroundService
{
    /// <summary>Au-delà, un événement « ancien » vient d'une horloge recalée, pas d'un envoi doublé.</summary>
    private static readonly TimeSpan Reordering = TimeSpan.FromMinutes(1);

    private const string Actor = "AntennaLive";

    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(2);

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _changed = new(0);
    private DateTimeOffset _lastLive = DateTimeOffset.MinValue;
    private volatile bool _wantRecording;

    /// <summary>Dernier état du direct annoncé ; null tant que rien n'a été reçu.</summary>
    public bool? Live { get; private set; }

    public async Task HandleAsync(WebhookEvent received)
    {
        switch (received.Event)
        {
            case WebhookEvent.LiveChanged:
                SetLive(received.Live!.Value, received.Time);
                break;
            case WebhookEvent.TrackStarted:
                var track = new Track(received.Time, received.Artist, received.Title);
                tracks.Add(track);
                await recorder.AddTrackAsync(track);
                break;
        }
    }

    private void SetLive(bool live, DateTimeOffset time)
    {
        lock (_lock)
        {
            if (time < _lastLive && _lastLive - time < Reordering)
            {
                logger.LogWarning("Webhook : événement du direct plus ancien que le précédent, ignoré.");
                return;
            }

            _lastLive = time;
            Live = live;
            var choices = settings.Current;
            logger.LogInformation("Webhook : direct {State}.", live ? "pris" : "rendu");
            journal.Add(JournalCategory.Stream, live ? "Prise d'antenne" : "Rendu d'antenne", Actor);
            if (!live)
            {
                stream.Stop(StartOrigin.Webhook);
            }
            else if (choices.AutoBroadcast && commands.Start(StartOrigin.Webhook) is { Length: > 0 } missing)
            {
                logger.LogError("Diffusion automatique impossible : {Errors}", string.Join(' ', missing));
                journal.Add(
                    JournalCategory.Stream, $"Diffusion automatique impossible : {string.Join(' ', missing)}", Actor);
            }

            _wantRecording = live && choices.AutoRecord;
        }

        _changed.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pending = false;
        string? reported = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Un démarrage impossible est retenté tant que le direct dure.
                var signalled = await _changed.WaitAsync(pending ? Retry : Timeout.InfiniteTimeSpan, stoppingToken);
                if (signalled)
                {
                    reported = null;
                }

                pending = false;
                var status = recorder.Status;
                if (_wantRecording && status.State is RecordingState.Stopped or RecordingState.Error or RecordingState.Finalizing)
                {
                    var file = await recorder.StartRecordingAsync(new()
                    {
                        FileName = $"direct_{DateTime.Now:ddMMyyyy-HHmmss}",
                        Collision = CollisionMode.Copy,
                        Processed = settings.Current.RecordProcessed,
                        Automatic = true,
                    });
                    journal.Add(JournalCategory.Recording, $"Enregistrement démarré : {file}", Actor);
                }
                else if (!_wantRecording && Live == false && status is { Automatic: true })
                {
                    var file = await recorder.StopRecordingAsync();
                    journal.Add(JournalCategory.Recording, $"Enregistrement terminé : {file}", Actor);
                }
            }
            catch (RecordingException e)
            {
                pending = _wantRecording
                    && e.Code is RecordingError.SourceUnavailable or RecordingError.AlreadyRecording or RecordingError.Failed;
                if (reported != e.Message)
                {
                    reported = e.Message;
                    logger.LogError("Enregistrement automatique : {Error}", e.Message);
                    journal.Add(JournalCategory.Recording, $"Enregistrement automatique : {e.Message}", Actor);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
    }

    public override void Dispose()
    {
        _changed.Dispose();
        base.Dispose();
    }
}
