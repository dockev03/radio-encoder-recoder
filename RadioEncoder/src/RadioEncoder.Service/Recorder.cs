using System.Diagnostics;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Automation;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service;

/// <summary>
/// Enregistre le son capturé ou celui de l'antenne, au choix : segments PCM pendant l'enregistrement, encodage à l'arrêt.
/// Aucune de ses pannes ne doit atteindre la diffusion.
/// </summary>
public sealed class Recorder(
    IOptions<RecordingOptions> options,
    IFfmpeg ffmpeg,
    AudioHub hub,
    AntennaHub antenna,
    EncoderStatus encoder,
    TrackList tracks,
    EventJournal journal,
    ILogger<Recorder> logger) : IHostedService, IDisposable
{
    /// <summary>Absorbe les lenteurs du disque ; au-delà, le son le plus ancien est perdu.</summary>
    private const int BufferedChunks = 30 * AudioFormat.ChunksPerSecond;

    /// <summary>Un titre annoncé juste avant le démarrage joue au début de l'enregistrement.</summary>
    private static readonly TimeSpan CurrentTrackAge = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan SourceGap = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DiskFlush = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private RecordingStore? _store;
    private volatile Session? _session;
    private Task _background = Task.CompletedTask;
    private Task _finalizing = Task.CompletedTask;

    public RecordingStatus Status => _session?.Status ?? new(RecordingState.Stopped);

    private RecordingStore Store => _store ??= new(options.Value.EffectiveStateDirectory);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        List<RecordingManifest> unfinished = [];
        try
        {
            unfinished = Recover();
        }
        catch (Exception e)
        {
            logger.LogError("Récupération des enregistrements impossible : {Error}", e.Message);
        }

        _background = Task.WhenAll(
            Task.Run(() => FinalizeUnfinishedAsync(unfinished), CancellationToken.None),
            HeartbeatAsync());
        return Task.CompletedTask;
    }

    /// <summary>Referme les fichiers sans finaliser : l'enregistrement reprendra au prochain lancement.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await _commands.WaitAsync(cancellationToken);
        try
        {
            if (_session is { } session)
            {
                await session.CloseSegmentAsync().WaitAsync(cancellationToken);
                if (session.State is RecordingState.Recording or RecordingState.Paused)
                {
                    Quietly(() => Store.Touch(session.Manifest));
                }
            }
        }
        finally
        {
            _commands.Release();
        }

        await Task.WhenAll(_background, _finalizing).WaitAsync(cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <returns>Le fichier qui sera créé à l'arrêt.</returns>
    public async Task<string> StartRecordingAsync(RecordingRequest request)
    {
        using var _ = await EnterAsync();
        if (_session is { State: not RecordingState.Error })
        {
            throw new RecordingException(RecordingError.AlreadyRecording, "Un enregistrement est déjà en cours.");
        }

        if (encoder.Capture.State != CaptureState.Running)
        {
            throw new RecordingException(RecordingError.SourceUnavailable, "La source audio n'est pas disponible.");
        }

        var now = DateTime.Now;
        var file = RecordingPath.Build(
            request.Directory ?? options.Value.EffectiveDirectory, request.FileName, request.Format, now);
        if (Path.Exists(file))
        {
            file = request.Collision switch
            {
                CollisionMode.Copy => RecordingPath.AvailableCopy(file),
                CollisionMode.Overwrite when !Directory.Exists(file) => file,
                _ => throw new RecordingException(RecordingError.FileExists, $"Le fichier existe déjà : {file}"),
            };
        }

        var id = $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24];
        var manifest = new RecordingManifest
        {
            Id = id,
            File = file,
            Format = request.Format,
            Overwrite = request.Collision == CollisionMode.Overwrite,
            Processed = request.Processed,
            Automatic = request.Automatic,
            WorkDirectory = Path.Combine(Path.GetDirectoryName(file)!, $".encoder-recording-{id}"),
        };

        var session = new Session(manifest, 0);
        try
        {
            Store.Lock();
            Directory.CreateDirectory(manifest.WorkDirectory);

            // Un nom refusé par le disque doit se voir maintenant, pas à la fin de l'émission.
            var probe = Path.Combine(manifest.WorkDirectory, Path.GetFileName(file));
            File.Create(probe).Dispose();
            File.Delete(probe);

            Store.Save(manifest);
            OpenSegment(session);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Quietly(() => Store.Delete(manifest));
            Quietly(() => DeleteWorkDirectory(manifest));
            throw new RecordingException(RecordingError.Failed, $"Enregistrement impossible : {e.Message}", e);
        }

        // Un éventuel enregistrement en erreur reste sur le disque ; il sera retenté au prochain lancement.
        _session = session;
        logger.LogInformation("Enregistrement démarré : {File}", file);
        if (tracks.Recent(CurrentTrackAge) is { } current)
        {
            AppendTitle(session, current);
        }

        return file;
    }

    public async Task PauseAsync()
    {
        using var _ = await EnterAsync();
        var session = Current();
        if (session.State != RecordingState.Recording)
        {
            throw new RecordingException(RecordingError.NotRecording, "L'enregistrement n'est pas en marche.");
        }

        await session.CloseSegmentAsync();
        if (session.State == RecordingState.Error)
        {
            throw new RecordingException(RecordingError.Failed, session.Error!);
        }

        SetState(session, RecordingState.Paused);
    }

    public async Task ResumeAsync()
    {
        using var _ = await EnterAsync();
        var session = Current();
        if (session.State != RecordingState.Paused)
        {
            throw new RecordingException(RecordingError.NotPaused, "L'enregistrement n'est pas en pause.");
        }

        try
        {
            OpenSegment(session);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RecordingException(RecordingError.Failed, $"Reprise impossible : {e.Message}", e);
        }

        Save(session);
    }

    /// <summary>
    /// Arrête et encode. En cas d'échec, le son est conservé et un nouvel appel retente l'encodage.
    /// </summary>
    /// <returns>Le fichier final.</returns>
    public async Task<string> StopRecordingAsync()
    {
        Session session;
        Task<string?> finalizing;
        using (await EnterAsync())
        {
            session = Current();
            if (session.State == RecordingState.Finalizing)
            {
                throw new RecordingException(RecordingError.NotRecording, "Finalisation déjà en cours.");
            }

            await session.CloseSegmentAsync();
            session.Error = null;
            SetState(session, RecordingState.Finalizing);

            // Hors du verrou : l'état reste consultable pendant l'encodage.
            _finalizing = finalizing = Task.Run(() => FinalizeAsync(session.Manifest), CancellationToken.None);
        }

        try
        {
            var file = await finalizing;
            _session = null;
            return file ?? throw new RecordingException(RecordingError.Empty, "Aucun son enregistré.");
        }
        catch (Exception e) when (e is not (RecordingException or OperationCanceledException))
        {
            session.Error = $"Finalisation impossible : {e.Message}";
            session.State = RecordingState.Error;
            journal.Add(JournalCategory.Recording, session.Error);
            logger.LogError(
                "Finalisation impossible : {Error} (son conservé dans {Directory})",
                e.Message, session.Manifest.WorkDirectory);
            throw new RecordingException(RecordingError.Failed, session.Error, e);
        }
    }

    /// <summary>Ajoute un titre à la liste de l'enregistrement en cours, s'il y en a un.</summary>
    public async Task AddTrackAsync(Track track)
    {
        using var _ = await EnterAsync();
        if (_session is { State: RecordingState.Recording or RecordingState.Paused } session)
        {
            AppendTitle(session, track);
        }
    }

    private void AppendTitle(Session session, Track track) => Quietly(() =>
        TitleFile.Append(Path.Combine(session.Manifest.WorkDirectory, TitleFile.WorkName), session.Status.Duration, track));

    public void Dispose()
    {
        _store?.Dispose();
        _stopping.Dispose();
        _commands.Dispose();
    }

    private Session Current() =>
        _session ?? throw new RecordingException(RecordingError.NoRecording, "Aucun enregistrement en cours.");

    private async Task<Releaser> EnterAsync()
    {
        await _commands.WaitAsync(_stopping.Token);
        return new(_commands);
    }

    private void SetState(Session session, RecordingState state)
    {
        session.State = state;
        Save(session);
    }

    private void Save(Session session)
    {
        session.Manifest = session.Manifest with { State = session.State, Dropouts = session.Dropouts };
        Quietly(() => Store.Save(session.Manifest));
    }

    /// <summary>Le suivi est secondaire : son échec ne doit pas interrompre l'enregistrement.</summary>
    private void Quietly(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Suivi de l'enregistrement : {Error}", e.Message);
        }
    }

    private static void DeleteWorkDirectory(RecordingManifest manifest)
    {
        if (Directory.Exists(manifest.WorkDirectory))
        {
            Directory.Delete(manifest.WorkDirectory, recursive: true);
        }
    }

    // --- Écriture ---

    private void OpenSegment(Session session)
    {
        // Sans tampon : le son écrit survit à un arrêt brutal du service.
        var file = new FileStream(
            session.Manifest.NextSegment(), FileMode.CreateNew, FileAccess.Write, FileShare.Read, bufferSize: 0);
        var audio = (session.Manifest.Processed ? antenna : hub).Subscribe(BufferedChunks);
        session.Audio = audio;
        session.State = RecordingState.Recording;
        session.Writer = Task.Run(() => WriteAsync(session, audio, file));
    }

    /// <summary>Écrit jusqu'à la fermeture de l'abonnement. Ne lève jamais d'exception.</summary>
    private async Task WriteAsync(Session session, AudioHub.Subscription audio, FileStream file)
    {
        try
        {
            await using (file)
            {
                await WriteSegmentAsync(session, audio, file);
            }
        }
        catch (Exception e)
        {
            audio.Dispose();
            session.Error = $"Écriture impossible : {e.Message}";
            session.State = RecordingState.Error;
            session.Manifest = session.Manifest with { State = RecordingState.Finalizing, Dropouts = session.Dropouts };
            Quietly(() => Store.Save(session.Manifest));
            logger.LogError("Enregistrement interrompu : {Error}", e.Message);
            journal.Add(JournalCategory.Recording, $"Enregistrement interrompu : {e.Message}");
        }
        finally
        {
            session.SourceLost = false;
        }
    }

    private async Task WriteSegmentAsync(Session session, AudioHub.Subscription audio, FileStream file)
    {
        var sinceFlush = Stopwatch.StartNew();
        var heard = false;
        long dropped = 0;
        while (true)
        {
            var waiting = audio.Reader.WaitToReadAsync().AsTask();
            try
            {
                await waiting.WaitAsync(SourceGap);
            }
            catch (TimeoutException)
            {
                file.Flush(flushToDisk: true);
                session.SourceLost = true;
                if (heard)
                {
                    session.Dropouts++;
                    logger.LogWarning("Enregistrement : source perdue, en attente de son retour.");
                    journal.Add(JournalCategory.Recording, "Source perdue pendant l'enregistrement");
                }
            }

            if (!await waiting)
            {
                file.Flush(flushToDisk: true);
                return;
            }

            heard = true;
            session.SourceLost = false;
            while (audio.Reader.TryRead(out var chunk))
            {
                await file.WriteAsync(chunk);
                session.AddBytes(chunk.Length);
                if (sinceFlush.Elapsed >= DiskFlush)
                {
                    file.Flush(flushToDisk: true);
                    sinceFlush.Restart();
                }
            }

            if (audio.DroppedBytes is var total && total > dropped)
            {
                session.AddLost(total - dropped);
                dropped = total;
                logger.LogWarning(
                    "Enregistrement : disque trop lent, {Lost:F1} s perdues au total.", session.Status.Lost.TotalSeconds);
            }
        }
    }

    private async Task HeartbeatAsync()
    {
        using var timer = new PeriodicTimer(Heartbeat);
        try
        {
            while (await timer.WaitForNextTickAsync(_stopping.Token))
            {
                if (_session is { State: RecordingState.Recording or RecordingState.Paused } session)
                {
                    try
                    {
                        Store.Touch(session.Manifest);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        logger.LogDebug("Suivi de l'enregistrement : {Error}", e.Message);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // --- Récupération ---

    /// <summary>Reprend l'enregistrement interrompu récemment ; retourne ceux à finaliser.</summary>
    private List<RecordingManifest> Recover()
    {
        List<RecordingManifest> unfinished = [];
        if (!Store.Exists)
        {
            return unfinished;
        }

        Store.Lock();
        foreach (var file in Store.Files())
        {
            try
            {
                var manifest = RecordingStore.Load(file);

                // Valeur absolue : l'horloge peut reculer un peu au redémarrage.
                var interruption = (DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).Duration();
                if (_session is null
                    && manifest.State is RecordingState.Recording or RecordingState.Paused
                    && interruption < TimeSpan.FromMinutes(options.Value.ResumeMinutes)
                    && Directory.Exists(manifest.WorkDirectory))
                {
                    Resume(manifest, interruption);
                }
                else
                {
                    unfinished.Add(manifest);
                }
            }
            catch (Exception e)
            {
                logger.LogError("Enregistrement non récupéré ({File}) : {Error}", file, e.Message);
            }
        }

        return unfinished;
    }

    private void Resume(RecordingManifest manifest, TimeSpan interruption)
    {
        var session = new Session(manifest, manifest.Segments().Sum(s => WholeFrames(new FileInfo(s).Length)));
        if (manifest.State == RecordingState.Recording)
        {
            session.Dropouts++;
            OpenSegment(session);
        }

        Save(session);
        _session = session;
        logger.LogWarning(
            "Enregistrement repris après {Seconds:F0} s d'interruption : {File}",
            interruption.TotalSeconds, manifest.File);
        journal.Add(
            JournalCategory.Recording,
            $"Enregistrement repris après {interruption.TotalSeconds:F0} s d'interruption : {manifest.File}");
    }

    private async Task FinalizeUnfinishedAsync(List<RecordingManifest> unfinished)
    {
        foreach (var manifest in unfinished)
        {
            try
            {
                if (await FinalizeAsync(manifest) is { } file)
                {
                    logger.LogWarning("Enregistrement interrompu récupéré : {File}", file);
                    journal.Add(JournalCategory.Recording, $"Enregistrement interrompu récupéré : {file}");
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(
                    "Enregistrement interrompu non finalisé : {Error} (nouvel essai au prochain lancement, son dans {Directory})",
                    e.Message, manifest.WorkDirectory);
            }
        }
    }

    // --- Finalisation ---

    /// <summary>Peut être rejouée après un crash à n'importe quelle étape.</summary>
    /// <returns>Le fichier final, ou null si rien n'a été enregistré.</returns>
    private async Task<string?> FinalizeAsync(RecordingManifest manifest)
    {
        if (!Directory.Exists(manifest.WorkDirectory))
        {
            if (manifest.Encoded && File.Exists(manifest.File))
            {
                Store.Delete(manifest);
                return manifest.File;
            }

            // Disque externe absent, par exemple.
            throw new DirectoryNotFoundException("Dossier de travail introuvable.");
        }

        if (!manifest.Encoded)
        {
            var segments = manifest.Segments();
            if (segments.All(s => WholeFrames(new FileInfo(s).Length) == 0))
            {
                Quietly(() => Store.Delete(manifest));
                Quietly(() => DeleteWorkDirectory(manifest));
                return null;
            }

            try
            {
                await EncodeAsync(manifest, segments);
            }
            catch
            {
                // Un fichier partiel est inutile, et le disque est peut-être plein.
                Quietly(() => File.Delete(manifest.EncodedFile));
                throw;
            }

            manifest = manifest with { State = RecordingState.Finalizing, Encoded = true };
            Store.Save(manifest);
        }

        if (File.Exists(manifest.EncodedFile))
        {
            manifest = MoveToDestination(manifest);
        }

        MoveTitles(manifest);
        Clean(manifest);
        logger.LogInformation("Enregistrement terminé : {File}", manifest.File);
        return manifest.File;
    }

    private async Task EncodeAsync(RecordingManifest manifest, string[] segments)
    {
        var cancellationToken = _stopping.Token;
        using var process = ffmpeg.Start(FfmpegArguments.Record(manifest.Format, manifest.EncodedFile));
        await using var kill = cancellationToken.Register(process.Kill);
        try
        {
            await using (var input = process.Input)
            {
                foreach (var segment in segments)
                {
                    await CopyWholeFramesAsync(segment, input, cancellationToken);
                }
            }
        }
        catch (IOException e)
        {
            // FFmpeg arrêté en route : sa propre erreur est plus parlante.
            cancellationToken.ThrowIfCancellationRequested();
            await process.WaitForExitAsync(cancellationToken);
            throw new IOException(process.LastError ?? e.Message, e);
        }

        var code = await process.WaitForExitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (code != 0)
        {
            throw new IOException(process.LastError ?? $"FFmpeg a échoué (code {code}).");
        }

        // Les segments vont être supprimés : le fichier final doit être réellement sur le disque.
        using var encoded = File.OpenHandle(manifest.EncodedFile, access: FileAccess.ReadWrite);
        RandomAccess.FlushToDisk(encoded);
    }

    /// <summary>Un crash peut couper un échantillon en deux ; le garder inverserait les canaux ensuite.</summary>
    private static async Task CopyWholeFramesAsync(string segment, Stream output, CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(segment);
        var remaining = WholeFrames(input.Length);
        var buffer = new byte[64 * 1024];
        while (remaining > 0)
        {
            var count = (int)Math.Min(buffer.Length, remaining);
            await input.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            remaining -= count;
        }
    }

    private RecordingManifest MoveToDestination(RecordingManifest manifest)
    {
        while (true)
        {
            // Fichier apparu pendant l'enregistrement : ne pas l'écraser sans accord.
            if (!manifest.Overwrite && Path.Exists(manifest.File))
            {
                manifest = manifest with { File = RecordingPath.AvailableCopy(manifest.File) };
                Store.Save(manifest);
            }

            try
            {
                File.Move(manifest.EncodedFile, manifest.File, manifest.Overwrite);
                return manifest;
            }
            catch (IOException) when (!manifest.Overwrite && Path.Exists(manifest.File))
            {
            }
        }
    }

    /// <summary>La liste des titres suit le fichier final, sous le même nom en .csv.</summary>
    private void MoveTitles(RecordingManifest manifest)
    {
        var titles = Path.Combine(manifest.WorkDirectory, TitleFile.WorkName);
        if (!File.Exists(titles))
        {
            return;
        }

        var target = Path.ChangeExtension(manifest.File, ".csv");
        Quietly(() => File.Move(
            titles,
            manifest.Overwrite || !Path.Exists(target) ? target : RecordingPath.AvailableCopy(target),
            manifest.Overwrite));
    }

    /// <summary>Le fichier final est en place : un nettoyage incomplet n'est pas un échec.</summary>
    private void Clean(RecordingManifest manifest)
    {
        Quietly(() => DeleteWorkDirectory(manifest));
        Quietly(() => Store.Delete(manifest));
    }

    private static long WholeFrames(long bytes) => bytes - bytes % AudioFormat.FrameBytes;

    private readonly struct Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }

    private sealed class Session(RecordingManifest manifest, long bytes)
    {
        private long _bytes = bytes;
        private long _lostBytes;
        private volatile RecordingManifest _manifest = manifest;
        private volatile RecordingState _state = manifest.State;
        private volatile string? _error;
        private volatile bool _sourceLost;
        private volatile int _dropouts = manifest.Dropouts;

        public RecordingManifest Manifest { get => _manifest; set => _manifest = value; }

        public RecordingState State { get => _state; set => _state = value; }

        public string? Error { get => _error; set => _error = value; }

        public bool SourceLost { get => _sourceLost; set => _sourceLost = value; }

        /// <summary>Modifié seulement par la tâche d'écriture, ou quand elle est arrêtée.</summary>
        public int Dropouts { get => _dropouts; set => _dropouts = value; }

        public AudioHub.Subscription? Audio { get; set; }

        public Task Writer { get; set; } = Task.CompletedTask;

        public RecordingStatus Status => new(State)
        {
            File = Manifest.File,
            Format = Manifest.Format,
            Processed = Manifest.Processed,
            Automatic = Manifest.Automatic,
            Duration = AudioFormat.Duration(Interlocked.Read(ref _bytes)),
            SourceLost = SourceLost,
            Dropouts = Dropouts,
            Lost = AudioFormat.Duration(Interlocked.Read(ref _lostBytes)),
            Error = Error,
        };

        public void AddBytes(long count) => Interlocked.Add(ref _bytes, count);

        public void AddLost(long count) => Interlocked.Add(ref _lostBytes, count);

        /// <summary>Écrit le son déjà reçu, puis referme le segment.</summary>
        public Task CloseSegmentAsync()
        {
            Audio?.Dispose();
            return Writer;
        }
    }
}
