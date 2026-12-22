namespace RadioEncoder.Core.Streaming;

/// <summary>Qui a démarré : l'automatisation n'arrête que ce qu'elle a lancé.</summary>
public enum StartOrigin
{
    Manual,
    Webhook,

    /// <summary>PC de secours, à la place du principal.</summary>
    Standby,
}

/// <summary>Diffusion demandée ou non, conservée après un redémarrage par un fichier d'état.</summary>
public sealed class StreamSwitch
{
    private readonly Lock _lock = new();
    private readonly string _file;
    private TaskCompletionSource _started = New();
    private CancellationTokenSource _run = new();
    private StartOrigin? _origin;

    public StreamSwitch(bool autoStart, string stateDirectory)
    {
        // Pas de .json : ce dossier est aussi celui des suivis d'enregistrement.
        _file = Path.Combine(stateDirectory, "stream.on");
        var origin = Read() ?? (autoStart ? StartOrigin.Manual : null);
        if (origin is not null)
        {
            _origin = origin;
            _started.SetResult();
        }
    }

    /// <summary>null : diffusion non demandée.</summary>
    public StartOrigin? Origin
    {
        get
        {
            lock (_lock)
            {
                return _origin;
            }
        }
    }

    /// <returns>false si la diffusion était déjà demandée ; son origine ne change pas.</returns>
    public bool Start(StartOrigin origin)
    {
        lock (_lock)
        {
            if (_origin is not null)
            {
                return false;
            }

            _origin = origin;
            Save();
            _started.SetResult();
            return true;
        }
    }

    /// <param name="only">N'arrête que si la diffusion vient de cette origine ; null : toujours.</param>
    public bool Stop(StartOrigin? only = null)
    {
        CancellationTokenSource run;
        lock (_lock)
        {
            if (_origin is null || (only is not null && _origin != only))
            {
                return false;
            }

            _origin = null;
            Save();
            _started = New();
            run = _run;
            _run = new();
        }

        // Hors du verrou : les continuations s'exécutent ici.
        run.Cancel();
        return true;
    }

    /// <summary>Attend une demande de diffusion.</summary>
    /// <returns>Jeton annulé à son arrêt.</returns>
    public async Task<CancellationToken> WaitForStartAsync(CancellationToken cancellationToken)
    {
        Task started;
        CancellationToken stopped;
        lock (_lock)
        {
            started = _started.Task;
            stopped = _run.Token;
        }

        await started.WaitAsync(cancellationToken);
        return stopped;
    }

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private StartOrigin? Read()
    {
        try
        {
            return File.Exists(_file) && Enum.TryParse<StartOrigin>(File.ReadAllText(_file).Trim(), out var origin)
                ? origin
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Échec sans conséquence sur la diffusion en cours : seule la reprise après redémarrage est perdue.</summary>
    private void Save()
    {
        try
        {
            if (_origin is { } origin)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllText(_file, origin.ToString());
            }
            else if (File.Exists(_file))
            {
                File.Delete(_file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
