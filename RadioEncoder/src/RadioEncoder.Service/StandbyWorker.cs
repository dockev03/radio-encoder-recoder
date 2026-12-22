using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Standby;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Sur le PC de secours : surveille le principal et prend l'antenne s'il tombe. Ne la rend jamais de lui-même.</summary>
public sealed class StandbyWorker(
    IOptions<StandbyOptions> options,
    IOptions<RecordingOptions> recording,
    StreamCommands commands,
    StreamSwitch stream,
    EncoderStatus encoder,
    StandbyStatus status,
    StreamTimings timings,
    EventJournal journal,
    ILogger<StandbyWorker> logger,
    HttpMessageHandler? handler = null) : BackgroundService
{
    private const string Actor = "PC de secours";

    // Pas de .json : ce dossier est aussi celui des suivis d'enregistrement.
    private readonly string _file = Path.Combine(recording.Value.EffectiveStateDirectory, "standby.armed");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.HealthAddress is not { } address)
        {
            return;
        }

        if (commands.Missing() is { Length: > 0 } missing)
        {
            logger.LogError("PC de secours : diffusion impossible. {Errors}", string.Join(' ', missing));
        }

        // UseProxy : le principal est sur le réseau de la régie.
        using var http = new HttpClient(
            handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false },
            disposeHandler: handler is null)
        {
            Timeout = TimeSpan.FromSeconds(3),
            MaxResponseContentBufferSize = 64 * 1024,
        };
        try
        {
            // Conservé : après une coupure de courant générale, le principal peut ne pas revenir.
            var tracker = new StandbyTracker(TimeSpan.FromSeconds(options.Value.DelaySeconds), File.Exists(_file));
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var primary = await ReadAsync(http, address, stoppingToken);
                var armed = tracker.Armed;
                var action = tracker.Update(
                    primary, stream.Origin, encoder.Stream.State == StreamState.Live, clock.Elapsed);
                if (tracker.Armed != armed)
                {
                    Save(tracker.Armed);
                }

                status.View = new(primary, tracker.Armed);
                Apply(action, primary);
                await Task.Delay(timings.StandbyPoll, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Une exception non traitée arrêterait tout le service, donc la diffusion.
            logger.LogError(e, "Surveillance du PC principal arrêtée jusqu'au prochain lancement.");
            status.View = null;
        }
    }

    private void Apply(StandbyAction action, PrimaryReport? primary)
    {
        // Réglages manquants : déjà signalés au lancement.
        if (action == StandbyAction.TakeOver && commands.Start(StartOrigin.Standby).Length == 0)
        {
            var cause = primary is null ? "principal injoignable" : "principal hors antenne";
            logger.LogWarning("Prise d'antenne : {Cause}.", cause);
            journal.Add(JournalCategory.Stream, $"Prise d'antenne : {cause}", Actor);
        }
        else if (action == StandbyAction.Release && stream.Stop(StartOrigin.Standby))
        {
            logger.LogInformation("Prise d'antenne abandonnée : le principal est en direct.");
            journal.Add(JournalCategory.Stream, "Prise d'antenne abandonnée : principal en direct", Actor);
        }
    }

    /// <returns>null si le principal ou son service ne répond pas.</returns>
    private static async Task<PrimaryReport?> ReadAsync(HttpClient http, Uri address, CancellationToken cancellationToken)
    {
        try
        {
            // Le code 503 accompagne aussi un état lisible (carte son perdue).
            using var response = await http.GetAsync(address, cancellationToken);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return body.RootElement.GetProperty("requested").ValueKind is JsonValueKind.True or JsonValueKind.False
                ? new(
                    body.RootElement.GetProperty("requested").GetBoolean(),
                    body.RootElement.GetProperty("stream").GetString() == "live")
                : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private void Save(bool armed)
    {
        try
        {
            if (armed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllBytes(_file, []);
            }
            else
            {
                File.Delete(_file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("État du PC de secours non conservé après un redémarrage : {Error}", e.Message);
        }
    }
}
