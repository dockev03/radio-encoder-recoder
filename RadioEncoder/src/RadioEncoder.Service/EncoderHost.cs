using Microsoft.Extensions.Options;
using RadioEncoder.Core.Audio;
using RadioEncoder.Core.Recording;
using RadioEncoder.Core.Streaming;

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

        builder.Services.AddSingleton<StreamTimings>();
        builder.Services.AddSingleton<EncoderStatus>();
        builder.Services.AddSingleton<AudioHub>();
        builder.Services.AddSingleton<IFfmpeg>(
            s => new Ffmpeg(s.GetRequiredService<IOptions<CaptureOptions>>().Value.FfmpegPath));

        builder.Services.AddHostedService<CaptureWorker>();
        builder.Services.AddHostedService<StreamWorker>();
        builder.Services.AddSingleton<Recorder>();
        builder.Services.AddHostedService(s => s.GetRequiredService<Recorder>());
        return builder;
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
