using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using RadioEncoder.Core.Automation;

namespace RadioEncoder.Service.Api;

/// <summary>
/// Seul port réseau du service, fermé tant que <c>Webhook:Url</c> est vide. Serveur à part : son échec n'arrête ni la
/// diffusion ni l'enregistrement. Ni le jeton ni les corps reçus ne sont journalisés.
/// </summary>
public sealed class WebhookServer(
    IOptions<WebhookOptions> options,
    AutomationService automation,
    ILoggerFactory loggers,
    ILogger<WebhookServer> logger) : IHostedService, IAsyncDisposable
{
    public const string Route = "/api/webhooks/antennalive";
    private const int MaxBody = 16 * 1024;
    private const int MinToken = 16;

    private WebApplication? _app;

    /// <summary>Adresse réellement écoutée ; null si la réception est désactivée ou en échec.</summary>
    public string? Address => _app?.Urls.FirstOrDefault();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        var errors = options.Value.Validate().ToList();
        if (errors.Count > 0)
        {
            logger.LogError("Webhooks non reçus : {Errors}", string.Join(' ', errors));
            return;
        }

        try
        {
            var builder = WebApplication.CreateEmptyBuilder(new());
            builder.Services.AddSingleton(loggers);
            builder.Services.AddRoutingCore();
            builder.WebHost.UseKestrelCore().ConfigureKestrel(k => k.Limits.MaxRequestBodySize = MaxBody);

            var app = builder.Build();
            app.Urls.Add(options.Value.Url);
            app.MapPost(Route, ReceiveAsync);
            await app.StartAsync(cancellationToken);
            _app = app;
            logger.LogInformation("Webhooks AntennaLive reçus sur {Url}{Route}", Address, Route);
            if (await ReadTokenAsync() is null)
            {
                logger.LogError("Webhooks refusés : jeton absent ou de moins de {Length} caractères.", MinToken);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError("Webhooks non reçus ({Url}) : {Error}", options.Value.Url, e.Message);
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

    private async Task<IResult> ReceiveAsync(HttpRequest request)
    {
        if (await ReadTokenAsync() is not { } token)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (!Matches(request.Headers.Authorization.ToString(), token))
        {
            logger.LogWarning("Webhook refusé : jeton incorrect ({Address}).", request.HttpContext.Connection.RemoteIpAddress);
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        using var body = new MemoryStream();
        try
        {
            await request.Body.CopyToAsync(body, request.HttpContext.RequestAborted);
        }
        catch (BadHttpRequestException e)
        {
            return Results.StatusCode(e.StatusCode);
        }

        if (WebhookEvent.Parse(body.ToArray(), DateTimeOffset.UtcNow) is not { } received)
        {
            logger.LogWarning("Webhook refusé : corps inexploitable.");
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }

        await automation.HandleAsync(received);
        return Results.Ok();
    }

    private async Task<string?> ReadTokenAsync()
    {
        try
        {
            var token = (await File.ReadAllTextAsync(options.Value.TokenFile)).Trim();
            return token.Length >= MinToken ? token : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Comparaison à durée constante, sur des empreintes de même longueur.</summary>
    private static bool Matches(string header, string token) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(header)),
        SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token)));
}
