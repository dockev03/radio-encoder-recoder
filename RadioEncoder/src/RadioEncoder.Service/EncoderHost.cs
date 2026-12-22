using Microsoft.Extensions.Options;
using RadioEncoder.Core.Alerts;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Automation;
using RadioEncoder.Core.Backup;
using RadioEncoder.Core.Journal;
using RadioEncoder.Core.Metering;
using RadioEncoder.Core.Processing;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Standby;
using RadioEncoder.Core.Streaming;
using RadioEncoder.Service.Api;

namespace RadioEncoder.Service;

public static class EncoderHost
{
    public static HostApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddOptions<CaptureOptions>().BindConfiguration(CaptureOptions.Section);
        builder.Services.AddOptions<StreamOptions>().BindConfiguration(StreamOptions.Section).ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<StreamOptions>, StreamOptionsValidator>();

        builder.Services.AddOptions<RecordingOptions>().BindConfiguration(RecordingOptions.Section);

        builder.Services.AddOptions<ProcessingOptions>().BindConfiguration(ProcessingOptions.Section);
        builder.Services.AddSingleton(s => new ProcessingSwitch(
            s.GetRequiredService<IOptions<ProcessingOptions>>().Value,
            s.GetRequiredService<IOptions<RecordingOptions>>().Value.EffectiveStateDirectory));

        builder.Services.AddOptions<MeterOptions>().BindConfiguration(MeterOptions.Section).ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<MeterOptions>, MeterOptionsValidator>();

        // Démarré en premier, donc arrêté en dernier : les événements de l'arrêt sont écrits.
        builder.Services.AddOptions<JournalOptions>().BindConfiguration(JournalOptions.Section);
        builder.Services.AddSingleton(s =>
        {
            var journal = s.GetRequiredService<IOptions<JournalOptions>>().Value;
            return new JournalStore(
                journal.Directory.Length > 0
                    ? journal.Directory
                    : Path.Combine(s.GetRequiredService<IOptions<RecordingOptions>>().Value.EffectiveStateDirectory, "journal"),
                journal.RetentionDays);
        });
        builder.Services.AddSingleton<EventJournal>();
        builder.Services.AddHostedService(s => s.GetRequiredService<EventJournal>());

        builder.Services.AddSingleton<StreamTimings>();
        builder.Services.AddSingleton<EncoderStatus>();
        builder.Services.AddSingleton<AudioHub>();
        builder.Services.AddSingleton<AntennaHub>();
        builder.Services.AddSingleton<IFfmpeg>(
            s => new Ffmpeg(s.GetRequiredService<IOptions<CaptureOptions>>().Value.FfmpegPath));

        builder.Services.AddSingleton(s => new AudioMeter(s.GetRequiredService<IOptions<MeterOptions>>().Value));
        builder.Services.AddSingleton<AntennaMeter>();

        builder.Services.AddOptions<BackupFileOptions>().BindConfiguration(BackupFileOptions.Section)
            .Validate(o => !o.Enabled || Path.IsPathFullyQualified(o.Path),
                "BackupFile:Path doit être un chemin absolu.")
            .Validate(o => o.SilenceSeconds is >= 1 and <= 3600,
                "BackupFile:SilenceSeconds doit être compris entre 1 et 3600.")
            .ValidateOnStart();
        builder.Services.AddSingleton<BackupFileStatus>();
        builder.Services.AddHostedService<BackupFileChecker>();

        builder.Services.AddHostedService<ProcessingWorker>();
        builder.Services.AddHostedService<CaptureWorker>();
        builder.Services.AddHostedService<MeterWorker>();
        builder.Services.AddHostedService<StreamWorker>();
        builder.Services.AddSingleton<Recorder>();
        builder.Services.AddHostedService(s => s.GetRequiredService<Recorder>());

        builder.Services.AddOptions<LegalOptions>().BindConfiguration(LegalOptions.Section)
            .Validate(o => !o.Enabled || o.RetentionDays is >= 1 and <= 3650,
                "LegalRecording:RetentionDays doit être compris entre 1 et 3650.")
            .Validate(o => !o.Enabled || o.BitrateKbps is >= 32 and <= 320,
                "LegalRecording:BitrateKbps doit être compris entre 32 et 320.")
            .Validate(o => !o.Enabled || Path.IsPathFullyQualified(o.EffectiveDirectory),
                "LegalRecording:Directory doit être un chemin absolu.")
            .ValidateOnStart();
        builder.Services.AddSingleton<LegalStatus>();
        builder.Services.AddHostedService<LegalRecorder>();

        builder.Services.AddSingleton(s => new StreamSwitch(
            s.GetRequiredService<IOptions<StreamOptions>>().Value.AutoStart,
            s.GetRequiredService<IOptions<RecordingOptions>>().Value.EffectiveStateDirectory));
        builder.Services.AddSingleton<StreamCommands>();

        builder.Services.AddOptions<StandbyOptions>().BindConfiguration(StandbyOptions.Section)
            .Validate(o => !o.Enabled || o.HealthAddress is not null,
                "Standby:PrimaryUrl doit être une adresse http ou https.")
            .Validate(o => o.DelaySeconds is >= 5 and <= 3600,
                "Standby:DelaySeconds doit être compris entre 5 et 3600.")
            .Validate<IOptions<StreamOptions>>((o, stream) => !o.Enabled || !stream.Value.AutoStart,
                "Stream:AutoStart doit rester désactivé sur le PC de secours.")
            .ValidateOnStart();
        builder.Services.AddSingleton<StandbyStatus>();
        builder.Services.AddHostedService<StandbyWorker>();

        builder.Services.AddOptions<AlertOptions>().BindConfiguration(AlertOptions.Section)
            .Validate(o => o.StreamDelaySeconds is >= 1 and <= 3600,
                "Alerts:StreamDelaySeconds doit être compris entre 1 et 3600.")
            .Validate(o => o.ReturnDelaySeconds is >= 1 and <= 3600,
                "Alerts:ReturnDelaySeconds doit être compris entre 1 et 3600.")
            .Validate(o => o.ReturnUrl.Length == 0
                    || (Uri.TryCreate(o.ReturnUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"),
                "Alerts:ReturnUrl doit être une adresse http ou https.")
            .ValidateOnStart();
        builder.Services.AddSingleton<ReturnStatus>();
        builder.Services.AddHostedService<ReturnWorker>();
        builder.Services.AddHostedService<AlertWorker>();

        builder.Services.AddOptions<WebhookOptions>().BindConfiguration(WebhookOptions.Section);
        builder.Services.AddSingleton(s => new AutomationSettings(
            s.GetRequiredService<IOptions<RecordingOptions>>().Value.EffectiveStateDirectory));
        builder.Services.AddSingleton<TrackList>();
        builder.Services.AddSingleton<AutomationService>();
        builder.Services.AddHostedService(s => s.GetRequiredService<AutomationService>());
        builder.Services.AddSingleton<WebhookServer>();
        builder.Services.AddHostedService(s => s.GetRequiredService<WebhookServer>());

        builder.Services.AddOptions<ApiOptions>().BindConfiguration(ApiOptions.Section);
        builder.Services.AddSingleton<EncoderApi>();
        builder.Services.AddHostedService<ApiServer>();
        return builder;
    }

    private sealed class MeterOptionsValidator : IValidateOptions<MeterOptions>
    {
        public ValidateOptionsResult Validate(string? name, MeterOptions options)
        {
            var errors = options.Validate().ToList();
            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }

    /// <summary>Ne bloque le démarrage que si la diffusion est demandée.</summary>
    private sealed class StreamOptionsValidator(IOptions<CaptureOptions> capture) : IValidateOptions<StreamOptions>
    {
        public ValidateOptionsResult Validate(string? name, StreamOptions options)
        {
            if (!options.AutoStart)
            {
                return ValidateOptionsResult.Skip;
            }

            var errors = options.Validate().ToList();
            if (string.IsNullOrWhiteSpace(capture.Value.Source))
            {
                errors.Add("Capture:Source est absent.");
            }

            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
