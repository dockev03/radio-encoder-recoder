using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Backup;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>Essaie le fichier de secours au lancement et à chaque modification, pour ne pas découvrir une panne pendant un blanc.</summary>
public sealed class BackupFileChecker(
    IOptions<BackupFileOptions> options,
    IFfmpeg ffmpeg,
    BackupFileStatus status,
    StreamTimings timings,
    EventJournal journal,
    ILogger<BackupFileChecker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        (bool, DateTime, long)? known = null;
        try
        {
            while (true)
            {
                var file = new FileInfo(options.Value.Path);
                (bool, DateTime, long) version = file.Exists ? (true, file.LastWriteTimeUtc, file.Length) : (false, default, 0);
                if (version != known)
                {
                    known = version;
                    status.Error = file.Exists ? await TryAsync(stoppingToken) : "Fichier de secours introuvable.";
                    if (status.Error is { } error)
                    {
                        logger.LogWarning("Fichier de secours inutilisable : {Error}", error);
                        journal.Add(JournalCategory.Audio, $"Fichier de secours inutilisable : {error}");
                    }
                }

                await Task.Delay(timings.BackupCheck, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Une exception non traitée arrêterait tout le service, donc la diffusion.
            logger.LogError(e, "Vérification du fichier de secours arrêtée jusqu'au prochain lancement.");
        }
    }

    /// <returns>null si FFmpeg en tire du son.</returns>
    private async Task<string?> TryAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var player = new BackupPlayer(ffmpeg.Start(FfmpegArguments.Loop(options.Value.Path)));
            return await player.WaitAsync(cancellationToken).AsTask().WaitAsync(timings.ProcessingStart, cancellationToken)
                ? null
                : player.Error;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            return e.Message;
        }
    }
}
