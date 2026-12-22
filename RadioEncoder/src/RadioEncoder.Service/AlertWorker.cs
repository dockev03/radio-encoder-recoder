using System.Diagnostics;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Alerts;
using RadioEncoder.Core.Backup;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Envoie les alertes au webhook, sans jamais gêner la diffusion. L'adresse n'est jamais journalisée.</summary>
public sealed class AlertWorker(
    IOptions<AlertOptions> options,
    IOptions<StreamOptions> streamOptions,
    AudioMeter meter,
    EncoderStatus status,
    StreamSwitch streamSwitch,
    ReturnStatus returned,
    LegalStatus legal,
    BackupFileStatus backup,
    StreamTimings timings,
    ILogger<AlertWorker> logger,
    HttpMessageHandler? handler = null) : BackgroundService
{
    private const int MaxPending = 100;
    private const int Attempts = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.WebhookUrlFile.Length == 0)
        {
            return;
        }

        var pending = Channel.CreateBounded<AlertChange>(
            new BoundedChannelOptions(MaxPending) { FullMode = BoundedChannelFullMode.DropOldest });
        try
        {
            await Task.WhenAll(
                WatchAsync(pending.Writer, stoppingToken), SendAsync(pending.Reader, stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Une exception non traitée arrêterait tout le service, donc la diffusion.
            logger.LogError(e, "Alertes à distance arrêtées jusqu'au prochain lancement.");
        }
    }

    private async Task WatchAsync(ChannelWriter<AlertChange> writer, CancellationToken cancellationToken)
    {
        var tracker = new AlertTracker(TimeSpan.FromSeconds(options.Value.StreamDelaySeconds));
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var levels = meter.Status;
            var changes = tracker.Update(
                levels.Receiving ? levels.Alerts : null,
                streamSwitch.Origin is not null,
                status.Stream.State == StreamState.Live,
                clock.Elapsed,
                returned.Fault,
                legal.Error is not null,
                backup.Active && levels.Receiving,
                backup.Error is not null,
                streamSwitch.Origin == StartOrigin.Standby && status.Stream.State == StreamState.Live);
            foreach (var change in changes)
            {
                writer.TryWrite(change);
            }

            await Task.Delay(timings.AlertPoll, cancellationToken);
        }
    }

    private async Task SendAsync(ChannelReader<AlertChange> reader, CancellationToken cancellationToken)
    {
        using var http = new HttpClient(
            handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: handler is null)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        await foreach (var change in reader.ReadAllAsync(cancellationToken))
        {
            var station = streamOptions.Value.StationName;
            var message = $"{station} : {(change.Active ? "alerte" : "fin d'alerte")}, {change.Label}";
            var body = new
            {
                text = message,
                content = message,
                station,
                alert = change.Code,
                active = change.Active,
                time = DateTimeOffset.Now,
            };
            for (var attempt = 1; ; attempt++)
            {
                if (await TryPostAsync(http, body, cancellationToken) is not { } error)
                {
                    break;
                }

                if (attempt == Attempts)
                {
                    logger.LogWarning("Alerte « {Label} » non envoyée : {Error}", change.Label, error);
                    break;
                }

                await Task.Delay(timings.AlertRetry, cancellationToken);
            }
        }
    }

    /// <returns>null si envoyée ; sinon la cause, sans l'adresse.</returns>
    private async Task<string?> TryPostAsync(HttpClient http, object body, CancellationToken cancellationToken)
    {
        try
        {
            var url = (await File.ReadAllTextAsync(options.Value.WebhookUrlFile, cancellationToken)).Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
            {
                return "adresse invalide";
            }

            using var response = await http.PostAsJsonAsync(address, body, cancellationToken);
            return response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode}";
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            return e.GetType().Name;
        }
    }
}
