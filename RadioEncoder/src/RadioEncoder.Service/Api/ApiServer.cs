using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace RadioEncoder.Service.Api;

/// <summary>
/// API locale sur socket Unix, lue par le dashboard. Serveur à part : son échec
/// n'arrête ni la diffusion ni l'enregistrement.
/// </summary>
public sealed class ApiServer(
    IOptions<ApiOptions> options,
    EncoderApi api,
    ILoggerFactory loggers,
    ILogger<ApiServer> logger) : IHostedService, IAsyncDisposable
{
    private WebApplication? _app;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        var socket = options.Value.EffectiveSocket;
        try
        {
            Prepare(socket);
            var builder = WebApplication.CreateEmptyBuilder(new());
            builder.Services.AddSingleton(loggers);
            builder.Services.AddRoutingCore();
            builder.Services.ConfigureHttpJsonOptions(
                o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            builder.WebHost.UseKestrelCore().ConfigureKestrel(k => k.ListenUnixSocket(socket));

            var app = builder.Build();
            api.Map(app);
            await app.StartAsync(cancellationToken);

            // Lecture et écriture réservées au propriétaire et à son groupe.
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(socket, UnixFileMode.UserRead | UnixFileMode.UserWrite
                    | UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
            }

            _app = app;
            logger.LogInformation("API locale sur {Socket}", socket);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError("API locale indisponible ({Socket}) : {Error}", socket, e.Message);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken);
        }
    }

    public ValueTask DisposeAsync() => _app?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>Crée le dossier et retire le socket laissé par un arrêt brutal.</summary>
    private static void Prepare(string socket)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(socket))!;
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite
                | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        }

        if (!File.Exists(socket))
        {
            return;
        }

        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(socket));
        }
        catch (SocketException)
        {
            File.Delete(socket);
            return;
        }

        throw new IOException("Un autre service écoute déjà sur ce socket.");
    }
}
