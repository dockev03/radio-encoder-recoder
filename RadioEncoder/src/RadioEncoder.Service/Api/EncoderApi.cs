using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Globalization;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Automation;
using RadioEncoder.Core.Backup;
using RadioEncoder.Core.Folders;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Processing;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Standby;
using RadioEncoder.Core.Streaming;

namespace RadioEncoder.Service.Api;

/// <summary>Routes de l'API locale.</summary>
public sealed class EncoderApi
{
    /// <summary>Compte à l'origine de la commande, encodé comme dans une URL ; fourni par le dashboard.</summary>
    public const string ActorHeader = "X-Encoder-Actor";

    private const int MaxJournalEntries = 1000;
    private const int MaxJournalMessage = 500;

    private readonly EncoderStatus _status;
    private readonly AudioMeter _meter;
    private readonly AntennaMeter _antennaMeter;
    private readonly ProcessingSwitch _processing;
    private readonly ILogger<EncoderApi> _logger;
    private readonly Recorder _recorder;
    private readonly StreamSwitch _streamSwitch;
    private readonly StreamCommands _streamCommands;
    private readonly AutomationSettings _automationSettings;
    private readonly AutomationService _automation;
    private readonly WebhookServer _webhooks;
    private readonly TrackList _tracks;
    private readonly EventJournal _journal;
    private readonly StreamOptions _stream;
    private readonly MeterOptions _meterOptions;
    private readonly RecordingOptions _recording;
    private readonly FolderGuard _guard;
    private readonly LegalStatus _legalStatus;
    private readonly LegalOptions _legal;
    private readonly BackupFileStatus _backupStatus;
    private readonly BackupFileOptions _backup;
    private readonly StandbyStatus _standbyStatus;
    private readonly StandbyOptions _standby;

    public EncoderApi(
        EncoderStatus status,
        AudioMeter meter,
        AntennaMeter antennaMeter,
        ProcessingSwitch processing,
        Recorder recorder,
        StreamSwitch streamSwitch,
        StreamCommands streamCommands,
        AutomationSettings automationSettings,
        AutomationService automation,
        WebhookServer webhooks,
        TrackList tracks,
        EventJournal journal,
        IOptions<ApiOptions> api,
        IOptions<StreamOptions> stream,
        IOptions<MeterOptions> meterOptions,
        IOptions<RecordingOptions> recording,
        LegalStatus legalStatus,
        IOptions<LegalOptions> legal,
        BackupFileStatus backupStatus,
        IOptions<BackupFileOptions> backup,
        StandbyStatus standbyStatus,
        IOptions<StandbyOptions> standby,
        ILogger<EncoderApi> logger)
    {
        _legalStatus = legalStatus;
        _legal = legal.Value;
        _backupStatus = backupStatus;
        _backup = backup.Value;
        _standbyStatus = standbyStatus;
        _standby = standby.Value;
        _status = status;
        _meter = meter;
        _antennaMeter = antennaMeter;
        _processing = processing;
        _logger = logger;
        _recorder = recorder;
        _streamSwitch = streamSwitch;
        _streamCommands = streamCommands;
        _automationSettings = automationSettings;
        _automation = automation;
        _webhooks = webhooks;
        _tracks = tracks;
        _journal = journal;
        _stream = stream.Value;
        _meterOptions = meterOptions.Value;
        _recording = recording.Value;

        string[] roots = api.Value.AllowedRoots.Length > 0 ? api.Value.AllowedRoots : [Home, "/media", "/mnt"];
        // Le dossier par défaut, choisi à l'installation, reste toujours utilisable.
        _guard = new([.. roots, _recording.EffectiveDirectory]);
    }

    private static string Home => Environment.GetFolderPath(
        Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/status", Status);
        routes.MapGet("/api/audio", Audio);
        routes.MapGet("/api/audio/waveform", Waveform);
        routes.MapPost("/api/processing", SetProcessing)
            .AddEndpointFilter(Audit<ProcessingBody>(JournalCategory.Settings,
                b => b.Enabled == true ? "Traitement du son activé" : "Traitement du son désactivé"));
        routes.MapPost("/api/stream/start", StartStream)
            .AddEndpointFilter(Audit(JournalCategory.Stream, "Démarrage de la diffusion demandé"));
        routes.MapPost("/api/stream/stop", StopStream)
            .AddEndpointFilter(Audit(JournalCategory.Stream, "Arrêt de la diffusion demandé"));
        routes.MapPost("/api/automation", SetAutomation)
            .AddEndpointFilter(Audit<AutomationBody>(JournalCategory.Settings, Describe));
        routes.MapGet("/api/recording/status", RecordingState);
        routes.MapPost("/api/recording/start", StartAsync)
            .AddEndpointFilter(Audit<StartBody>(JournalCategory.Recording,
                b => $"Enregistrement démarré : {b.Filename ?? "nom automatique"}"));
        routes.MapPost("/api/recording/pause", () => CommandAsync(_recorder.PauseAsync))
            .AddEndpointFilter(Audit(JournalCategory.Recording, "Enregistrement en pause"));
        routes.MapPost("/api/recording/resume", () => CommandAsync(_recorder.ResumeAsync))
            .AddEndpointFilter(Audit(JournalCategory.Recording, "Enregistrement repris"));
        routes.MapPost("/api/recording/stop", () => CommandAsync(_recorder.StopRecordingAsync))
            .AddEndpointFilter(Audit(JournalCategory.Recording, "Enregistrement terminé"));
        routes.MapGet("/api/filesystem/directories", ListDirectories);
        routes.MapPost("/api/filesystem/directories", CreateDirectory)
            .AddEndpointFilter(Audit<CreateDirectoryBody>(JournalCategory.Recording, b => $"Dossier créé : {b.Name}"));
        routes.MapGet("/api/journal", ReadJournal);
        routes.MapPost("/api/journal", AddToJournal);
    }

    // --- Journal ---

    private Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Audit(
        JournalCategory category, string message) => Audit(category, _ => message);

    private Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Audit<T>(
        JournalCategory category, Func<T, string> message) => Audit(category, context => message(context.GetArgument<T>(0)));

    /// <summary>Journalise une commande acceptée, avec son auteur.</summary>
    private Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Audit(
        JournalCategory category, Func<EndpointFilterInvocationContext, string> message) => async (context, next) =>
    {
        var result = await next(context);
        if (result is not IStatusCodeHttpResult { StatusCode: >= 400 })
        {
            _journal.Add(category, message(context), Actor(context.HttpContext));
        }

        return result;
    };

    private static string? Actor(HttpContext context) =>
        context.Request.Headers[ActorHeader].ToString() is { Length: > 0 } actor ? Uri.UnescapeDataString(actor) : null;

    private static string Describe(AutomationBody body)
    {
        static string State(bool enabled) => enabled ? "activé" : "désactivé";
        List<string> changes = [];
        if (body.AutoBroadcast is { } broadcast)
        {
            changes.Add($"démarrage automatique de la diffusion {State(broadcast)}");
        }

        if (body.AutoRecord is { } record)
        {
            changes.Add($"enregistrement automatique {State(record)}");
        }

        if (body.RecordProcessed is { } processed)
        {
            changes.Add($"son de l'enregistrement automatique : {(processed ? "antenne" : "brut")}");
        }

        return $"Automatisation : {string.Join(", ", changes)}";
    }

    private IResult ReadJournal(string? day, string? category)
    {
        var date = DateOnly.FromDateTime(DateTime.Now);
        if (!string.IsNullOrEmpty(day)
            && !DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return Error(400, "invalid_day");
        }

        if (!TryParse<JournalCategory>(category, default, out var parsed))
        {
            return Error(400, "invalid_category");
        }

        try
        {
            var entries = _journal.Store.Read(date, string.IsNullOrEmpty(category) ? null : parsed, MaxJournalEntries);
            return Results.Json(new
            {
                Success = true,
                Day = date,
                Entries = entries.Select(e => new { e.Time, Category = Name(e.Category), e.Actor, e.Message }),
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Error(500, "unreadable_journal", $"Journal illisible : {e.Message}");
        }
    }

    public sealed record JournalBody(string? Message);

    /// <summary>Événements des comptes, qui n'existent que côté dashboard.</summary>
    private IResult AddToJournal(JournalBody body, HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(body.Message) || body.Message.Length > MaxJournalMessage)
        {
            return Error(400, "invalid_request");
        }

        _journal.Add(JournalCategory.Account, body.Message, Actor(context));
        return Results.Json(new { Success = true });
    }

    private IResult Status()
    {
        var capture = _status.Capture;
        var stream = _status.Stream;
        return Results.Json(new
        {
            Capture = new { State = Name(capture.State), capture.Error },
            Stream = new
            {
                State = Name(stream.State),
                stream.Error,
                _stream.AutoStart,
                Requested = _streamSwitch.Origin is not null,
                Server = _stream.Host.Length > 0 ? $"{_stream.Host}:{_stream.Port}/{_stream.Mount.TrimStart('/')}" : null,
                Codec = _stream.Codec.ToString().ToUpperInvariant(),
                Bitrate = _stream.BitrateKbps,
            },
            Processing = Processing(),
            Automation = Automation(),
            Titles = _tracks.Latest(20).Select(t => new { t.Time, t.Artist, t.Title }),
            Recording = new { Directory = _recording.EffectiveDirectory },
            Legal = new { _legal.Enabled, _legalStatus.Recording, _legalStatus.Error, _legal.RetentionDays },
            Backup = new
            {
                _backup.Enabled,
                Active = _backupStatus.Active && capture.State == CaptureState.Running,
                _backupStatus.Error,
                _backup.SilenceSeconds,
            },
            Standby = Standby(),
        });
    }

    private object Processing()
    {
        // Le traitement ne suit le choix de l'opérateur qu'au bloc de son suivant.
        var current = _status.Processing;
        var state = !_processing.Enabled ? ProcessingState.Disabled
            : current.State == ProcessingState.Disabled ? ProcessingState.Starting
            : current.State;
        return new
        {
            _processing.Available,
            _processing.Enabled,
            State = Name(state),
            Error = state == ProcessingState.Fallback ? current.Error : null,
        };
    }

    private object Standby()
    {
        var view = _standbyStatus.View;
        return new
        {
            _standby.Enabled,
            Primary = view switch
            {
                null => null,
                { Primary: null } => "unreachable",
                { Primary.Live: true } => "live",
                { Primary.Requested: true } => "failing",
                _ => "stopped",
            },
            Armed = view?.Armed ?? false,
        };
    }

    private object Automation()
    {
        var choices = _automationSettings.Current;
        return new
        {
            Listening = _webhooks.Address is not null,
            _automation.Live,
            choices.AutoBroadcast,
            choices.AutoRecord,
            choices.RecordProcessed,
        };
    }

    private IResult StartStream()
    {
        var missing = _streamCommands.Start(StartOrigin.Manual);
        if (missing.Length > 0)
        {
            return Error(409, "not_configured", string.Join(' ', missing));
        }

        _logger.LogInformation("Diffusion démarrée depuis le dashboard.");
        return Results.Json(new { Success = true });
    }

    private IResult StopStream()
    {
        if (_streamSwitch.Stop())
        {
            _logger.LogInformation("Diffusion arrêtée depuis le dashboard.");
        }

        return Results.Json(new { Success = true });
    }

    public sealed record AutomationBody(bool? AutoBroadcast, bool? AutoRecord, bool? RecordProcessed);

    private IResult SetAutomation(AutomationBody body)
    {
        if (body is { AutoBroadcast: null, AutoRecord: null, RecordProcessed: null })
        {
            return Error(400, "invalid_request");
        }

        var error = _automationSettings.Update(current => new(
            body.AutoBroadcast ?? current.AutoBroadcast,
            body.AutoRecord ?? current.AutoRecord,
            body.RecordProcessed ?? current.RecordProcessed));
        _logger.LogInformation("Automatisation modifiée depuis le dashboard : {Choices}", _automationSettings.Current);
        if (error is not null)
        {
            _logger.LogWarning("Choix d'automatisation non conservés après un redémarrage : {Error}", error.Message);
        }

        return Results.Json(new { Success = true, Saved = error is null });
    }

    public sealed record ProcessingBody(bool? Enabled);

    private IResult SetProcessing(ProcessingBody body)
    {
        if (body.Enabled is not { } enabled)
        {
            return Error(400, "invalid_request");
        }

        if (enabled && !_processing.Available)
        {
            return Error(409, "not_configured", "Aucun preset configuré (Processing:Filters).");
        }

        var error = _processing.Set(enabled);
        _logger.LogInformation("Traitement {State} depuis le dashboard.", enabled ? "activé" : "désactivé");
        if (error is not null)
        {
            _logger.LogWarning("Choix du traitement non conservé après un redémarrage : {Error}", error.Message);
        }

        return Results.Json(new { Success = true, Saved = error is null });
    }

    private IResult Audio()
    {
        var meter = _meter.Status;
        var loudness = _antennaMeter.Status;
        var alerts = meter.Alerts;
        return Results.Json(new
        {
            SourceAvailable = meter.Receiving,
            Signal = meter.Receiving && Math.Max(meter.LeftDb, meter.RightDb) > _meterOptions.SilenceDb,
            meter.LeftDb,
            meter.RightDb,
            MomentaryLufs = loudness.Momentary,
            ShortTermLufs = loudness.ShortTerm,
            IntegratedLufs = loudness.Integrated,
            meter.Correlation,
            meter.Mono,
            Alerts = new
            {
                Silence = alerts.HasFlag(AudioAlerts.Silence),
                LeftLost = alerts.HasFlag(AudioAlerts.LeftLost),
                RightLost = alerts.HasFlag(AudioAlerts.RightLost),
                LeftClipping = alerts.HasFlag(AudioAlerts.LeftClipping),
                RightClipping = alerts.HasFlag(AudioAlerts.RightClipping),
                PhaseInverted = alerts.HasFlag(AudioAlerts.PhaseInverted),
                // Capture perdue : plus rien ne part à l'antenne, fichier compris.
                BackupActive = _backupStatus.Active && meter.Receiving,
                StandbyActive = _streamSwitch.Origin == StartOrigin.Standby && _status.Stream.State == StreamState.Live,
            },
        });
    }

    private IResult Waveform() => Results.Json(new
    {
        SourceAvailable = _meter.Status.Receiving,
        Points = _meter.Waveform(),
    });

    private IResult RecordingState()
    {
        var recording = _recorder.Status;
        return Results.Json(new
        {
            Status = Name(recording.State),
            Reconnecting = recording.SourceLost,
            recording.File,
            Format = recording.Format?.ToString().ToLowerInvariant(),
            recording.Processed,
            recording.Automatic,
            Duration = recording.Duration.TotalSeconds,
            recording.Dropouts,
            TotalSize = (long)(recording.Duration.TotalSeconds * AudioFormat.BytesPerSecond),
            DiskFree = FreeSpace(Path.GetDirectoryName(recording.File) ?? _recording.EffectiveDirectory),
            recording.Error,
        });
    }

    public sealed record StartBody(string? Directory, string? Filename, string? Format, string? Collision, bool? Processed);

    private async Task<IResult> StartAsync(StartBody body)
    {
        if (!TryParse(body.Format, RecordingFormat.Wav, out var format))
        {
            return Error(400, "unsupported_format");
        }

        if (!TryParse(body.Collision, CollisionMode.Error, out var collision))
        {
            return Error(400, "invalid_collision_mode");
        }

        var requested = string.IsNullOrWhiteSpace(body.Directory)
            ? _recording.EffectiveDirectory
            : Expand(body.Directory.Trim());
        if (_guard.Resolve(requested) is not { } directory)
        {
            return Error(403, "permission_denied");
        }

        var request = new RecordingRequest
        {
            Directory = directory,
            FileName = body.Filename,
            Format = format,
            Collision = collision,
            Processed = body.Processed ?? false,
        };
        try
        {
            var file = await _recorder.StartRecordingAsync(request);
            return Results.Json(new { Success = true, File = file });
        }
        catch (RecordingException e) when (e.Code == RecordingError.FileExists)
        {
            var file = RecordingPath.Build(directory, body.Filename, format, DateTime.Now);
            return Results.Json(new { Success = false, Error = "file_exists", File = file }, statusCode: 409);
        }
        catch (RecordingException e)
        {
            return Error(e);
        }
    }

    private static async Task<IResult> CommandAsync(Func<Task> command)
    {
        try
        {
            await command();
            return Results.Json(new { Success = true });
        }
        catch (RecordingException e)
        {
            return Error(e);
        }
        catch (OperationCanceledException)
        {
            return Error(503, "service_stopping");
        }
    }

    private IResult ListDirectories(string? path)
    {
        if (_guard.Resolve(string.IsNullOrWhiteSpace(path) ? Home : Expand(path.Trim())) is not { } directory)
        {
            return Error(403, "permission_denied");
        }

        // Dossier saisi mais pas encore créé : on remonte au premier parent existant.
        while (!Directory.Exists(directory)
            && Path.GetDirectoryName(directory) is { } parent && _guard.Resolve(parent) is not null)
        {
            directory = parent;
        }

        try
        {
            var directories = new DirectoryInfo(directory).EnumerateDirectories()
                .Where(d => !d.Name.StartsWith('.') && _guard.Resolve(d.FullName) is not null)
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new { d.Name, Path = d.FullName })
                .ToArray();
            var parent = Path.GetDirectoryName(directory);
            return Results.Json(new
            {
                Success = true,
                Path = directory,
                Parent = parent is not null && _guard.Resolve(parent) is not null ? parent : null,
                Writable = IsWritable(directory),
                Directories = directories,
                Shortcuts = Shortcuts(),
            });
        }
        catch (UnauthorizedAccessException)
        {
            return Error(403, "permission_denied");
        }
        catch (IOException)
        {
            return Error(500, "unreadable_directory");
        }
    }

    public sealed record CreateDirectoryBody(string? Parent, string? Name);

    private IResult CreateDirectory(CreateDirectoryBody body)
    {
        var name = body.Name?.Trim() ?? "";
        if (name is "" or "." or ".." || name.Contains('/') || name.Contains('\\') || name.Any(char.IsControl))
        {
            return Error(400, "invalid_name");
        }

        var parent = string.IsNullOrWhiteSpace(body.Parent) ? Home : Expand(body.Parent.Trim());
        if (_guard.Resolve(Path.Combine(parent, name)) is not { } target)
        {
            return Error(403, "permission_denied");
        }

        if (Path.Exists(target))
        {
            return Error(409, "already_exists");
        }

        if (!Directory.Exists(Path.GetDirectoryName(target)))
        {
            return Error(500, "create_failed");
        }

        try
        {
            Directory.CreateDirectory(target);
        }
        catch (UnauthorizedAccessException)
        {
            return Error(403, "permission_denied");
        }
        catch (IOException)
        {
            return Error(500, "create_failed");
        }

        return Results.Json(new { Success = true, Path = target }, statusCode: 201);
    }

    private object[] Shortcuts()
    {
        List<(string Label, string Path)> candidates =
        [
            ("Dossier personnel", Home),
            ("Enregistrements", _recording.EffectiveDirectory),
            ("Supports amovibles", "/media"),
            ("Disques montés", "/mnt"),
        ];

        // Les clés USB sont montées dans /media/<utilisateur>/<volume>.
        try
        {
            var media = new DirectoryInfo(Path.Combine("/media", Environment.UserName));
            if (media.Exists)
            {
                candidates.AddRange(media.EnumerateDirectories().Select(d => (d.Name, d.FullName)));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return [.. candidates
            .Where(c => Directory.Exists(c.Path) && _guard.Resolve(c.Path) is not null)
            .Select(c => new { c.Label, c.Path })];
    }

    private static string Expand(string path) =>
        path == "~" ? Home : path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(Home, path[2..]) : path;

    private static bool IsWritable(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, $".encoder-probe-{Guid.NewGuid():N}");
            using var file = new FileStream(
                probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static long? FreeSpace(string directory)
    {
        for (var current = directory; current is not null; current = Path.GetDirectoryName(current))
        {
            if (Directory.Exists(current))
            {
                try
                {
                    return new DriveInfo(current).AvailableFreeSpace;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    private static bool TryParse<T>(string? value, T fallback, out T result) where T : struct, Enum
    {
        result = fallback;
        return string.IsNullOrEmpty(value)
            || (!char.IsDigit(value[0]) && Enum.TryParse(value, ignoreCase: true, out result)
                && Enum.IsDefined(result));
    }

    private static string Name<T>(T value) where T : struct, Enum =>
        System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    private static IResult Error(int statusCode, string error, string? message = null) =>
        Results.Json(new { Success = false, Error = error, Message = message }, statusCode: statusCode);

    private static IResult Error(RecordingException e) => Error(
        e.Code switch
        {
            RecordingError.InvalidRequest => 400,
            RecordingError.Failed or RecordingError.Empty => 500,
            _ => 409,
        },
        Name(e.Code),
        e.Message);
}
