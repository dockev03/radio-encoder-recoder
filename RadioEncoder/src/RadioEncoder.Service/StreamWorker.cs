using System.Diagnostics;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Tant que la diffusion est demandée : encode le son de l'antenne, l'envoie et se reconnecte sans limite.</summary>
public sealed class StreamWorker(
    IOptions<StreamOptions> options,
    IFfmpeg ffmpeg,
    AntennaHub hub,
    EncoderStatus status,
    StreamSwitch stream,
    AntennaMeter meter,
    StreamTimings timings,
    EventJournal journal,
    ILogger<StreamWorker> logger) : BackgroundService
{
    /// <summary>Absorbe les à-coups du réseau ; au-delà, le son le plus ancien est perdu.</summary>
    private const int BufferedChunks = 10 * AudioFormat.ChunksPerSecond;

    /// <summary>Déjà passé en direct depuis le démarrage de la diffusion : les reconnexions n'effacent pas le LUFS intégré.</summary>
    private bool _wasLive;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                var stopped = await stream.WaitForStartAsync(stoppingToken);
                using var run = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, stopped);
                _wasLive = false;
                try
                {
                    await BroadcastAsync(run.Token);
                }
                // Toute erreur provoquée par la coupure demandée : le service doit continuer.
                catch (Exception) when (stopped.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
                {
                    logger.LogInformation("Diffusion arrêtée.");
                }

                journal.Add(JournalCategory.Stream, "Diffusion arrêtée");
                status.Stream = new(StreamState.Stopped);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            status.Stream = new(StreamState.Stopped);
        }
    }

    private async Task BroadcastAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var live = new Stopwatch();
            try
            {
                await StreamAsync(live, cancellationToken);
            }
            catch (AudioLostException e)
            {
                // Pas une panne réseau : on se reconnecte dès le retour du son.
                logger.LogWarning("Diffusion interrompue : {Error}", e.Message);
                journal.Add(JournalCategory.Stream, $"Diffusion coupée : {e.Message}");
                failures = 0;
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                failures = live.Elapsed >= timings.StableAfter ? 1 : failures + 1;
                // Une panne longue ne doit pas remplir le journal : ses nouveaux essais n'y figurent pas.
                if (live.IsRunning)
                {
                    journal.Add(JournalCategory.Stream, $"Diffusion coupée : {e.Message}");
                }
                else if (failures == 1)
                {
                    journal.Add(JournalCategory.Stream, $"Connexion impossible : {e.Message}");
                }

                var delay = timings.StreamRetry(e, failures);
                status.Stream = new(StreamState.Reconnecting, e.Message);
                logger.LogWarning(
                    "Diffusion interrompue : {Error} (nouvel essai dans {Delay} s)", e.Message, delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    private async Task StreamAsync(Stopwatch live, CancellationToken cancellationToken)
    {
        using var audio = hub.Subscribe(BufferedChunks);

        // Sans son, inutile d'occuper le point de montage. L'erreur précédente reste visible.
        status.Stream = new(StreamState.WaitingForAudio, status.Stream.Error);
        await audio.Reader.WaitToReadAsync(cancellationToken);

        status.Stream = new(StreamState.Connecting, status.Stream.Error);
        using var connection = await IcecastConnection.ConnectAsync(options.Value, timings, cancellationToken);
        using var encoder = ffmpeg.Start(FfmpegArguments.Encode(options.Value));
        audio.Drain();

        if (!_wasLive)
        {
            _wasLive = true;
            meter.ResetIntegrated();
        }

        live.Start();
        status.Stream = new(StreamState.Live);
        journal.Add(JournalCategory.Stream, "En direct");
        logger.LogInformation(
            "En direct sur {Host}:{Port}{Mount}", options.Value.Host, options.Value.Port, options.Value.Mount);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var feed = FeedAsync(audio, encoder, stop.Token);
        var send = SendAsync(encoder, connection, stop.Token);
        var watch = connection.WatchAsync(stop.Token);
        var first = await Task.WhenAny(watch, feed, send);

        // Tuer FFmpeg débloque les autres tâches, dont les erreurs ne sont que des conséquences.
        await stop.CancelAsync();
        encoder.Kill();
        await Task.WhenAll(watch, feed, send).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await first;
    }

    private async Task FeedAsync(AudioHub.Subscription audio, IFfmpegProcess encoder, CancellationToken cancellationToken)
    {
        while (true)
        {
            ReadOnlyMemory<byte> chunk;
            try
            {
                chunk = await audio.Reader.ReadAsync(cancellationToken).AsTask()
                    .WaitAsync(timings.AudioLoss, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new AudioLostException();
            }

            try
            {
                await encoder.Input.WriteAsync(chunk, cancellationToken);
                await encoder.Input.FlushAsync(cancellationToken);
            }
            catch (IOException)
            {
                throw EncoderStopped(encoder);
            }
        }
    }

    private async Task SendAsync(IFfmpegProcess encoder, IcecastConnection connection, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        // Plus long que AudioLoss, pour ne pas accuser l'encodeur quand c'est le son qui manque.
        var encoderStall = timings.AudioLoss * 2;
        while (true)
        {
            int read;
            try
            {
                read = await encoder.Output.ReadAsync(buffer, cancellationToken).AsTask()
                    .WaitAsync(encoderStall, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException("L'encodeur FFmpeg ne répond plus.");
            }

            if (read == 0)
            {
                throw EncoderStopped(encoder);
            }

            await connection.SendAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private static IOException EncoderStopped(IFfmpegProcess encoder) =>
        new(encoder.LastError ?? "FFmpeg s'est arrêté (encodage).");

    private sealed class AudioLostException() : Exception("Plus de son en entrée.");
}
